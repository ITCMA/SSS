// SSS – Session Self Service
// Composition root: configuration, security pipeline and the (small) HTTP API.
// All business rules live in Services/SessionService; all Citrix access lives behind ISessionProvider.

using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Sss.Web;
using Sss.Web.Audit;
using Sss.Web.Citrix;
using Sss.Web.Models;
using Sss.Web.Providers;
using Sss.Web.Services;

// "Sss.Web.exe --check-config [file]" validates the configuration and exits without starting the web server.
if (args.Length > 0 && args[0] is "--check-config" or "--rollout-check" or "--config-data-directory" or "--config-editor-mode") Environment.Exit(ConfigCli.Run(args, Console.Out));

var builder = WebApplication.CreateBuilder(args);

// Defaults come from appsettings.json; administrators override them in sss.config.json next to the app.
builder.Configuration.AddJsonFile("sss.config.json", optional: true, reloadOnChange: false);
// Settings that belong to one server only (paths, a local bootstrap controller ...); sss.config.json stays identical on all servers.
builder.Configuration.AddJsonFile("sss.local.json", optional: true, reloadOnChange: false);
ManagedConfiguration.Add(builder.Configuration, builder.Environment.ContentRootPath);

// ---------------------------------------------------------------------------------------------
// Configuration checks: fail at startup instead of running in an unsafe or unusable state
// ---------------------------------------------------------------------------------------------
var options = builder.Configuration.GetSection("Sss").Get<SssOptions>() ?? new SssOptions();

var unknownConfigKeys = ConfigCheck.UnknownKeys(builder.Configuration.GetSection("Sss"));
var validation = ConfigValidator.Validate(options, builder.Configuration.GetSection("Sss"), builder.Environment.IsDevelopment());
if (validation.FirstOrDefault(f => f.Level == "error") is { } firstError) throw new InvalidOperationException(firstError.Message);

var devAuth = options.Auth.Mode.Equals("Dev", StringComparison.OrdinalIgnoreCase);
var mockProvider = options.Provider.Equals("Mock", StringComparison.OrdinalIgnoreCase);

builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false);

// ---------------------------------------------------------------------------------------------
// Services
// ---------------------------------------------------------------------------------------------
var auditDir = Path.GetFullPath(options.Audit.Directory, builder.Environment.ContentRootPath);
var dataDir = Path.GetFullPath(options.DataDirectory, builder.Environment.ContentRootPath);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<IConfigurationRoot>(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CitrixRequestMetrics>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(sp => new ReleaseCheck(new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10)
})
{
    Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 2 * 1024 * 1024
}, sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(new QualityEvaluator(options.Quality));

if (mockProvider)
{
    builder.Services.AddSingleton<MockSessionProvider>();
    builder.Services.AddSingleton<ISessionProvider>(sp => sp.GetRequiredService<MockSessionProvider>());
    builder.Services.AddSingleton<IHelpdeskProvider>(sp => sp.GetRequiredService<MockSessionProvider>());
    builder.Services.AddSingleton<ISessionDetailsProvider>(sp => sp.GetRequiredService<MockSessionProvider>());
    builder.Services.AddSingleton<IProcessProvider>(sp => sp.GetRequiredService<MockSessionProvider>());
    builder.Services.AddSingleton<IUserDirectory, MockUserDirectory>();
}
else
{
    var citrix = options.Citrix;
    builder.Services.AddSingleton(citrix);

    var cloud = citrix.Cloud;
    if (cloud.Problem() is { } cloudProblem) throw new InvalidOperationException(cloudProblem);
    if (cloud.Enabled)
    {
        citrix.Monitor.BaseUrl = cloud.MonitorBase.AbsoluteUri;   // the only address that is ever asked (and signed)
        citrix.Monitor.BaseUrls = [];
        citrix.Monitor.Enabled = true;
        citrix.Processes.Enabled = false;
    }
    // The Delivery Controllers: configured and discovered ones, their health, and the order requests try them in.
    var controllerDirectory = new ControllerDirectory(citrix, dataDir, TimeProvider.System);
    builder.Services.AddSingleton(controllerDirectory);
    if (cloud.Enabled)
    {
        // Citrix Cloud (DaaS): read-only through the Monitor service in the cloud; there is no Broker snap-in and no controller to discover.
        builder.Services.AddSingleton<IMonitorClient>(sp => new ODataMonitorClient(
            new HttpClient(new CloudAuthHandler(cloud, new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, TimeProvider.System))
            {
                BaseAddress = cloud.MonitorBase,
                Timeout = TimeSpan.FromSeconds(Math.Max(citrix.RequestTimeoutSeconds, 30)),
            }, citrix, null, sp.GetRequiredService<CitrixRequestMetrics>()));
        builder.Services.AddSingleton<IBrokerClient>(sp => new CloudBrokerClient(sp.GetRequiredService<IMonitorClient>()));
    }
    else
    {
        builder.Services.AddSingleton(controllerDirectory);
        builder.Services.AddSingleton<ControllerDiscoveryService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ControllerDiscoveryService>());

        // Live sessions and log-off: warm PowerShell workers (also a hosted service so they start with the app).
        builder.Services.AddSingleton<BrokerWorkerPool>();
        builder.Services.AddSingleton<IBrokerClient>(sp => sp.GetRequiredService<BrokerWorkerPool>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BrokerWorkerPool>());

        // History and quality metrics: Monitor OData, authenticated as the app pool identity (Windows auth).
        if (citrix.Monitor.Enabled)
        {
            builder.Services.AddSingleton<IMonitorClient>(sp => new ODataMonitorClient(
                new HttpClient(new SocketsHttpHandler
                {
                    Credentials = System.Net.CredentialCache.DefaultCredentials,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                })
                {
                    BaseAddress = ODataMonitorClient.BuildBaseAddress(citrix),
                    Timeout = TimeSpan.FromSeconds(citrix.RequestTimeoutSeconds),
                }, citrix, controllerDirectory, sp.GetRequiredService<CitrixRequestMetrics>()));
        }
    }

    builder.Services.AddSingleton(sp => new CitrixSessionProvider(
        sp.GetRequiredService<IBrokerClient>(),
        sp.GetService<IMonitorClient>(),
        sp.GetRequiredService<QualityEvaluator>(),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<CitrixSessionProvider>>(),
        options.Environment));
    builder.Services.AddSingleton<ISessionProvider>(sp => sp.GetRequiredService<CitrixSessionProvider>());
    builder.Services.AddSingleton<IHelpdeskProvider>(sp => sp.GetRequiredService<CitrixSessionProvider>());
    builder.Services.AddSingleton<ISessionDetailsProvider>(sp => sp.GetRequiredService<CitrixSessionProvider>());
    builder.Services.AddSingleton<IProcessProvider>(sp => sp.GetRequiredService<CitrixSessionProvider>());
    builder.Services.AddSingleton<IUserDirectory, WindowsUserDirectory>();
}

// Audit trail: local hash-chained file first, then a copy to every configured central sink (see docs/AUDIT.md).
var auditStream = new JsonlStream(auditDir, "audit", TimeProvider.System, options.Audit.PerServerFiles);
var opsStream = new JsonlStream(auditDir, "ops", TimeProvider.System, options.Audit.PerServerFiles);
if (options.Audit.OpsStream) builder.Logging.AddProvider(new OpsLoggerProvider(opsStream, TimeProvider.System));
var auditSinks = AuditSinkFactory.Create(options.Audit.Sinks, AppInfo.Version);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(sp => new AuditLog(auditStream, sp.GetRequiredService<TimeProvider>(), () =>
{
    var h = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
    return h is null ? (null, null) : (h.TraceIdentifier, sp.GetRequiredService<HelpdeskAccess>().RoleName(h));
}));
builder.Services.AddSingleton(new AuditReader([auditDir, .. options.Audit.Sinks.Unc.Where(u => u.Enabled && u.Path.Length > 0).Select(u => u.Path)]));
builder.Services.AddSingleton(sp => new AuditForwarder(options.Audit.OpsStream ? [auditStream, opsStream] : [auditStream], auditSinks, dataDir,
    options.Audit.RetentionDays, options.Audit.PerServerFiles, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AuditForwarder>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<AuditForwarder>());
builder.Services.AddSingleton(sp => new EnvironmentService(options, sp.GetService<IMonitorClient>(), sp.GetRequiredService<TimeProvider>(), mockProvider));
builder.Services.AddSingleton(sp => new InsightsService(options, sp.GetService<IMonitorClient>(), sp.GetService<IHelpdeskProvider>(), sp.GetRequiredService<TimeProvider>(), mockProvider, sp.GetRequiredService<TrendService>()));
builder.Services.AddSingleton(sp => new TrendService(options, sp.GetService<IMonitorClient>(), sp.GetRequiredService<InstanceRegistry>(), dataDir, sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<TrendService>>(), mockProvider));
builder.Services.AddHostedService(sp => sp.GetRequiredService<TrendService>());
builder.Services.AddSingleton<SessionService>();
builder.Services.AddSingleton<DetailsService>();
builder.Services.AddSingleton<ProcessService>();
builder.Services.AddSingleton<LiveMetricsService>();
builder.Services.AddSingleton<StatusService>(sp => new StatusService(
    options, sp.GetRequiredService<HelpdeskAccess>(), sp.GetRequiredService<TimeProvider>(),
    sp.GetService<IBrokerClient>(), sp.GetService<IMonitorClient>(), unknownConfigKeys,
    sp.GetService<ControllerDirectory>(), sp.GetService<ControllerDiscoveryService>(), sp.GetRequiredService<AuditForwarder>(), auditDir,
    sp.GetRequiredService<InstanceRegistry>(), sp.GetRequiredService<Notifier>()));
builder.Services.AddSingleton(sp => new OfflineCity(options.Environment.OfflineGeoIp, dataDir, sp.GetRequiredService<ILogger<OfflineCity>>()));
builder.Services.AddSingleton(sp => new LocationService(options, sp.GetService<IMonitorClient>(), sp.GetService<IHelpdeskProvider>(), sp.GetRequiredService<TimeProvider>(), mockProvider, sp.GetRequiredService<OfflineCity>()));
builder.Services.AddSingleton(sp => new Notifier(options.Notify, sp.GetRequiredService<ILogger<Notifier>>()));
builder.Services.AddSingleton(sp => new ConfigEditor(builder.Environment.ContentRootPath, builder.Environment.IsDevelopment(),
    options, builder.Configuration, sp.GetRequiredService<IDataProtectionProvider>(), auditDir));
builder.Services.AddSingleton<RetentionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ReportService>());
builder.Services.AddSingleton(sp => new ReportService(options, sp.GetRequiredService<SessionService>(), sp.GetRequiredService<Notifier>(), sp.GetRequiredService<AuditLog>(),
    sp.GetRequiredService<TimeProvider>(), dataDir, sp.GetRequiredService<ILogger<ReportService>>()));
builder.Services.AddHostedService(sp => new AlertService(options, sp.GetService<IBrokerClient>(), sp.GetService<IMonitorClient>(), sp.GetRequiredService<InsightsService>(),
    sp.GetRequiredService<InstanceRegistry>(), sp.GetRequiredService<Notifier>(), dataDir, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<AlertService>>()));
builder.Services.AddSingleton(sp => new InstanceRegistry(options, builder.Environment.ContentRootPath, dataDir, sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<ILogger<InstanceRegistry>>(), () => sp.GetRequiredService<StatusService>().LastStatus));
builder.Services.AddHostedService(sp => sp.GetRequiredService<InstanceRegistry>());
builder.Services.AddSingleton<HelpdeskAccess>();
builder.Services.AddSingleton<HelpdeskService>();

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

// Several servers behind one name need the same key ring, otherwise a CSRF token issued by one server is rejected by another.
var dp = builder.Services.AddDataProtection().SetApplicationName("SSS");
if (options.DataProtection.KeyDirectory is { Length: > 0 } keyDir)
{
    dp.PersistKeysToFileSystem(new DirectoryInfo(keyDir));
    if (options.DataProtection.ProtectToSid is { Length: > 0 } sid)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Sss:DataProtection:ProtectToSid needs Windows.");
        dp.ProtectKeysWithDpapiNG($"SID={sid}", Microsoft.AspNetCore.DataProtection.XmlEncryption.DpapiNGProtectionDescriptorFlags.None);
    }
}
else if (OperatingSystem.IsWindows())
{
    // Keys of a single server: in the data folder and encrypted for the account of the app pool (DPAPI). Without an encryptor ASP.NET Core writes
    // the keys in clear text and logs a warning to the Windows event log at every start of the app pool (event 35).
    dp.PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
    dp.ProtectKeysWithDpapi(protectToLocalMachine: true);   // machine scope: works whether or not the app pool loads a user profile
}

// CSRF: the token travels in a header, the matching secret in a SameSite=Strict, HttpOnly cookie.
builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "X-CSRF-TOKEN";
    o.Cookie.Name = "sss.csrf";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});

// Authentication is done by IIS (Windows authentication, anonymous access off); ASP.NET Core only
// surfaces the result. Every endpoint requires an authenticated user. In Dev mode a fixed demo user is used.
if (!devAuth)
{
    builder.Services.AddAuthentication("Windows") /* = IISServerDefaults.AuthenticationScheme; literal keeps the project buildable off Windows */;
    builder.Services.AddAuthorizationBuilder()
        .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().Build());
}

// Rate limits are per user (per IP if no user is known). Reads are limited too because every read
// triggers Citrix queries and the PowerShell workers are a shared, small resource.
builder.Services.AddRateLimiter(rl =>
{
    rl.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    rl.OnRejected = (ctx, _) =>
    {
        ctx.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
    rl.AddPolicy("logoff", http => PerUserPerMinute(http, options, options.RateLimit.LogoffRequestsPerMinute));
    rl.AddPolicy("read", http => PerUserPerMinute(http, options, options.RateLimit.ReadRequestsPerMinute));
    // per caller address: one anonymous caller must not use up the budget of the load balancer probe
    rl.AddPolicy("health", http => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(http.Connection.RemoteIpAddress?.ToString() ?? "",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    rl.AddPolicy("report", http => PerUserPerMinute(http, options, 3));
    rl.AddPolicy("helpdesk", http => PerUserPerMinute(http, options, options.RateLimit.HelpdeskRequestsPerMinute));
});

var app = builder.Build();
var configEditor = app.Services.GetRequiredService<ConfigEditor>();

foreach (var key in unknownConfigKeys)
    app.Logger.LogWarning("Unknown configuration key {Key} is ignored.", key);

if (!mockProvider && options.Citrix.Monitor.Enabled && ODataMonitorClient.BuildBaseAddresses(options.Citrix).Any(u => u.Scheme == Uri.UriSchemeHttp))
    app.Logger.LogWarning(OpsLoggerProvider.MonitorHttpStartup, "Monitor OData is accessed over HTTP (Windows authentication without transport encryption). Remove Sss:Citrix:Monitor:UseHttps=false or set Sss:Citrix:Monitor:BaseUrl to an https:// address.");

// ---------------------------------------------------------------------------------------------
// Pipeline (order matters)
// ---------------------------------------------------------------------------------------------

// Behind IIS the application lives below a path such as /sss (set by the ASP.NET Core Module).
// Sss:PathBase does the same for local runs, e.g. to test the IIS layout on a Mac.
if (builder.Configuration["Sss:PathBase"] is { Length: > 0 } pathBase) app.UsePathBase(pathBase);

// The UI uses relative URLs, so /sss must become /sss/.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.PathBase.HasValue && !ctx.Request.Path.HasValue && HttpMethods.IsGet(ctx.Request.Method))
    {
        ctx.Response.Redirect(ctx.Request.PathBase + "/" + ctx.Request.QueryString);
        return;
    }
    await next();
});

if (!app.Environment.IsDevelopment()) app.UseHsts();

// Backend failures never leak details to the browser: only a status code (503 = Citrix side, 500 = bug).
// The exception itself is logged once by the exception handler middleware.
app.UseExceptionHandler(errorApp => errorApp.Run(ctx =>
{
    var ex = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    ctx.Response.StatusCode = ex is ProviderUnavailableException ? StatusCodes.Status503ServiceUnavailable : ex is ActionNotSupportedException ? StatusCodes.Status501NotImplemented : StatusCodes.Status500InternalServerError;
    return Task.CompletedTask;
}));

// Browser hardening: no inline script/style, no framing, no referrer, no sniffing, no cross-origin embedding.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    h.XContentTypeOptions = "nosniff";
    h["X-DNS-Prefetch-Control"] = "off";
    h.XFrameOptions = "DENY";
    h.Append("Referrer-Policy", "no-referrer");
    h.Append("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    h.Append("Cross-Origin-Opener-Policy", "same-origin");
    h.Append("Cross-Origin-Resource-Policy", "same-origin");
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        h.CacheControl = "no-store";
        // The API serves only the page of SSS itself. A foreign website could otherwise make the browser of a signed-in person send
        // requests: it cannot read the answers, but reads are audited under that person's name. Browsers send this header over HTTPS.
        if (ctx.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site")
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});

if (!devAuth)
{
    app.UseAuthentication();
    app.UseAuthorization();
}
app.UseRateLimiter(); // after authentication so the limiter can partition by user

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
});

// ---------------------------------------------------------------------------------------------
// API. Every handler resolves the caller with ResolveUser (never from parameters).
// ---------------------------------------------------------------------------------------------
var uidPattern = new Regex(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.Compiled);

// Load balancer probe: no details, no identity. 503 only when the Broker (needed to list and log off sessions) fails.
if (options.Health.Enabled)
    app.MapGet("/healthz", async (StatusService svc, CancellationToken ct) =>
    {
        var h = await svc.HealthAsync(ct);
        return Results.Json(new { status = h.Status }, statusCode: h.Ok ? 200 : 503);
    }).AllowAnonymous().RequireRateLimiting("health");

// Prometheus metrics: off by default, read only from the configured addresses.
if (options.Metrics.Enabled)
{
    var allowed = options.Metrics.AllowedIps.Select(a => a.Contains('/') ? System.Net.IPNetwork.Parse(a) : new System.Net.IPNetwork(System.Net.IPAddress.Parse(a), a.Contains(':') ? 128 : 32)).ToArray();
    app.MapGet("/metrics", (HttpContext http, StatusService status, InstanceRegistry instances, AuditForwarder forwarder, IServiceProvider sp) =>
    {
        var ip = http.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();   // dual-stack sockets report IPv4 clients as ::ffff:a.b.c.d
        if (ip is null || !(System.Net.IPAddress.IsLoopback(ip) || allowed.Any(n => n.Contains(ip)))) return Results.StatusCode(StatusCodes.Status403Forbidden);
        Metrics.Set("sss_up", 1);
        Metrics.Set("sss_build_info", 1, "version", AppInfo.Version);
        Metrics.Set("sss_draining", instances.Draining ? 1 : 0);
        if (sp.GetService<ControllerDirectory>() is { } dir)
            foreach (var c in dir.All)
            {
                var h = dir.HealthOf(c.Name);
                Metrics.Set("sss_controller_up", h.OpenUntil is { } u && u > DateTimeOffset.UtcNow ? 0 : 1, "controller", c.Name);
                if (h.EwmaMs is { } ms) Metrics.Set("sss_controller_latency_ms", ms, "controller", c.Name);
                Metrics.Set("sss_controller_requests_total", h.Ok, "controller", c.Name);
                Metrics.Set("sss_controller_failures_total", h.Failed, "controller", c.Name);
            }
        foreach (var (sink, st) in forwarder.States)
        {
            Metrics.Set("sss_audit_sink_pending_bytes", st.PendingBytes, "sink", sink.Name);
            Metrics.Set("sss_audit_sink_sent_total", st.Sent, "sink", sink.Name);
            Metrics.Set("sss_audit_sink_failing", st.Error is not null && (st.LastSuccess is null || st.LastError > st.LastSuccess) ? 1 : 0, "sink", sink.Name);
        }
        if (instances.Enabled)
        {
            var views = instances.View();
            Metrics.Set("sss_instances_online", views.Count(v => v.State is "online" or "draining"));
            Metrics.Set("sss_instances_missing", views.Count(v => v.State is "missing" or "stale"));
            Metrics.Set("sss_instances_config_drift", views.Count(v => v.InSync == false));
        }
        return Results.Text(Metrics.Render(), "text/plain; version=0.0.4; charset=utf-8");
    }).AllowAnonymous().RequireRateLimiting("health");
}

var api = app.MapGroup("/api");

// CSRF validation for every state-changing request.
api.AddEndpointFilter(async (ctx, next) =>
{
    var http = ctx.HttpContext;
    if (HttpMethods.IsPost(http.Request.Method))
    {
        try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.StatusCode(StatusCodes.Status400BadRequest); }
    }
    return await next(ctx);
});

api.MapGet("/csrf", (HttpContext http, IAntiforgery af) =>
    Results.Ok(new { token = af.GetAndStoreTokens(http).RequestToken }));

// Who am I, plus the few settings the UI needs.
api.MapGet("/me", (HttpContext http, HelpdeskAccess helpdesk, ProcessService processes, LiveMetricsService live, ReportService reports, LocationService places) =>
{
    var user = ResolveUser(http, options);
    return user is null
        ? Results.Unauthorized()
        : Results.Ok(new
        {
            name = user.Name,
            refreshSeconds = options.RefreshSeconds,
            ranges = SessionService.Ranges.Keys,
            demo = mockProvider,
            cloud = !mockProvider && options.Citrix.Cloud.Enabled,
            helpdesk = helpdesk.IsHelpdesk(http),
            caps = new
            {
                act = helpdesk.Has(http, Cap.Act),
                deep = helpdesk.Has(http, Cap.Deep),
                audit = helpdesk.Has(http, Cap.Audit),
                admin = helpdesk.Has(http, Cap.Admin),
            },
            role = helpdesk.RoleName(http),
            reasonRequired = options.Helpdesk.ReasonRequired,
            storeFrontUrl = options.StoreFrontUrl,
            shadow = processes.ShadowState(helpdesk.Level(http)) == "ok",
            shadowState = helpdesk.IsHelpdesk(http) ? processes.ShadowState(helpdesk.Level(http)) : null,
            rttWarnMs = options.Quality.RttWarnMs,
            loadWarn = options.Quality.LoadWarn,
            quality = options.Quality,
            processes = processes.Available(helpdesk.IsHelpdesk(http)),
            profile = processes.ProfileAvailable(helpdesk.IsHelpdesk(http)),
            liveSeconds = live.Available(helpdesk.IsHelpdesk(http)) ? live.IntervalSeconds : 0,
            reports = reports.Enabled,
            mapPeriods = helpdesk.Has(http, Cap.View) ? LocationService.Periods.Keys.Where(places.Allowed) : null,
            deepProcesses = processes.Available(true) && helpdesk.Has(http, Cap.Deep),
        });
});

// Own live sessions plus own history for the chosen range (1h, 24h, 7d, 30d).
api.MapGet("/sessions", async (HttpContext http, string? range, SessionService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!SessionService.Ranges.TryGetValue(range ?? "24h", out var window)) return Results.BadRequest("Unknown range.");
    return Results.Ok(await svc.GetAsync(user, window, ct));
}).RequireRateLimiting("read");

api.MapGet("/sessions.csv", async (HttpContext http, string? range, SessionService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    var key = range ?? "24h";
    if (!SessionService.Ranges.TryGetValue(key, out var window)) return Results.BadRequest("Unknown range.");
    var data = await svc.GetAsync(user, window, ct);
    var csv = "﻿" + CsvWriter.Write(data.Live.Concat(data.History)); // BOM: Excel detects UTF-8
    return Results.File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"sss-sessions-{key}.csv");
}).RequireRateLimiting("read");

// Expert view: everything Monitor collected about one session of the caller (404 for anybody else's).
api.MapGet("/sessions/{key}/details", async (HttpContext http, string key, DetailsService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!Guid.TryParse(key, out _)) return Results.BadRequest("Invalid session key.");
    return await svc.GetAsync(user, key, full: false, ct) is { } d ? Results.Ok(d) : Results.NotFound();
}).RequireRateLimiting("read");

// Processes of an own session (needs the JEA endpoint on the VDAs). Ownership is checked in ProcessService and again in the worker.
api.MapGet("/sessions/{uid}/processes", async (HttpContext http, string uid, ProcessService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.Available(false)) return Results.NotFound();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    return await svc.ListAsync(user, uid, null, null, RemoteIp(http), ct) is { } list ? Results.Ok(list) : Results.NotFound();
}).RequireRateLimiting("read");

api.MapGet("/sessions/{uid}/profile", async (HttpContext http, string uid, ProcessService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.ProfileAvailable(false)) return Results.NotFound();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    return await svc.ProfileAsync(user, uid, null, null, RemoteIp(http), ct) is { } info ? Results.Ok(info) : Results.NotFound();
}).RequireRateLimiting("read");

api.MapGet("/sessions/{uid}/hdx", async (HttpContext http, string uid, ProcessService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.Available(false)) return Results.NotFound();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    if (await svc.HdxAsync(user, uid, null, null, RemoteIp(http), ct) is not { } v) return Results.NotFound();
    // the raw policy names and the technical notes of the VDA stay with the helpdesk; a user gets the rated groups and the live values
    return Results.Ok(v with { Channels = v.Channels.Select(c => c with { Policies = [] }).ToList(), Live = v.Live is { } l ? l with { Instance = null, Notes = [], Drives = [] } : null });
}).RequireRateLimiting("read");

// Live latency and bandwidth of an own active session, read on its VDA (cached, so asking often costs nothing extra).
api.MapGet("/sessions/{uid}/live", async (HttpContext http, string uid, LiveMetricsService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.Available(false)) return Results.NotFound();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    return await svc.ReadAsync(user, uid, null, null, RemoteIp(http), ct) is { } r ? Results.Ok(r) : Results.NotFound();
}).RequireRateLimiting("read");

api.MapPost("/sessions/{uid}/processes/{pid:int}/end", async (HttpContext http, string uid, int pid, EndProcessRequest? body, ProcessService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.Available(false)) return Results.NotFound();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    return await svc.EndAsync(user, uid, pid, body?.Force == true, null, null, RemoteIp(http), ct) is { } r ? Results.Ok(new EndProcessResult(r)) : Results.NotFound();
}).RequireRateLimiting("logoff");

// Log-off endpoints: ownership is re-verified in SessionService before anything reaches Citrix.
api.MapPost("/sessions/{uid}/logoff", async (HttpContext http, string uid, SessionService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    return Results.Ok(await svc.LogoffAsync(user, LogoffScope.Selected, [uid], RemoteIp(http), ct));
}).RequireRateLimiting("logoff");

api.MapPost("/sessions/logoff-disconnected", async (HttpContext http, SessionService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    return user is null
        ? Results.Unauthorized()
        : Results.Ok(await svc.LogoffAsync(user, LogoffScope.Disconnected, null, RemoteIp(http), ct));
}).RequireRateLimiting("logoff");

api.MapPost("/sessions/logoff-all", async (HttpContext http, SessionService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    return user is null
        ? Results.Unauthorized()
        : Results.Ok(await svc.LogoffAsync(user, LogoffScope.All, null, RemoteIp(http), ct));
}).RequireRateLimiting("logoff");

// "Report a problem": the helpdesk gets it with the data of the session (which has to be the caller's own).
api.MapPost("/reports", async (HttpContext http, ReportRequest body, ReportService svc, CancellationToken ct) =>
{
    var user = ResolveUser(http, options);
    if (user is null) return Results.Unauthorized();
    if (!svc.Enabled) return Results.NotFound();
    if (body.Uid is not null && !uidPattern.IsMatch(body.Uid)) return Results.BadRequest("Invalid session id.");
    if (!ReportService.Categories.Contains(body.Category)) return Results.BadRequest("Unknown category.");
    return await svc.CreateAsync(user, body.Uid, body.Category!, body.Text, RemoteIp(http), ct) is { } r
        ? Results.Ok(new { number = r.Id[..8] }) : Results.StatusCode(StatusCodes.Status429TooManyRequests);
}).RequireRateLimiting("report");

// ---------------------------------------------------------------------------------------------
// Helpdesk: members of Sss:Helpdesk:Group may find users, see their sessions and log them off.
// Separate endpoints so the "own sessions only" rules above never get mixed up with these. The group check
// runs before anything else; every action is audited with actor, target and (optional) reason.
// The target user is identified by SID taken from the helpdesk's own search results.
// ---------------------------------------------------------------------------------------------
var hd = api.MapGroup("/helpdesk");
hd.AddEndpointFilter(async (ctx, next) =>
    ctx.HttpContext.RequestServices.GetRequiredService<HelpdeskAccess>().Caps(ctx.HttpContext) != Cap.None
        ? await next(ctx)
        : Results.StatusCode(StatusCodes.Status403Forbidden));
hd.RequireRateLimiting("helpdesk");

hd.MapGet("/users", async (HttpContext http, string? q, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (q is null || q.Trim().Length < 2 || !HelpdeskService.IsValidQuery(q.Trim())) return Results.BadRequest("Search text must have 2-64 plain characters.");
    return Results.Ok(await svc.FindUsersAsync(actor, q.Trim(), RemoteIp(http), ct));
}).RequireCap(Cap.View);

hd.MapGet("/live", async (HttpContext http, string? q, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    q = q?.Trim() ?? "";
    if (!HelpdeskService.IsValidQuery(q)) return Results.BadRequest("Invalid filter.");
    return Results.Ok(await svc.ListLiveAsync(actor, q, RemoteIp(http), ct));
}).RequireCap(Cap.View);

hd.MapGet("/sessions", async (HttpContext http, string? sid, string? range, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!SessionService.Ranges.TryGetValue(range ?? "24h", out var window)) return Results.BadRequest("Unknown range.");
    var view = await svc.GetUserAsync(actor, sid, window, RemoteIp(http), ct);
    return Results.Ok(new { user = new { name = view.User.Name, sid = view.User.Sid }, view.Sessions.Live, view.Sessions.History, view.Sessions.GeneratedAt, view.Sessions.Warnings, view.Sessions.Overlap });
}).RequireCap(Cap.View);

hd.MapGet("/sessions/{key}/details", async (HttpContext http, string key, string? sid, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!Guid.TryParse(key, out _)) return Results.BadRequest("Invalid session key.");
    return await svc.GetDetailsAsync(actor, sid, key, RemoteIp(http), ct) is { } d ? Results.Ok(d) : Results.NotFound();
}).RequireCap(Cap.View);

hd.MapGet("/sessions/{uid}/processes", async (HttpContext http, string uid, string? sid, string? reason, ProcessService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.Available(true)) return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.ListAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct) is { } list ? Results.Ok(list) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapPost("/sessions/{uid}/shadow", async (HttpContext http, string uid, string? sid, string? reason, ProcessService svc, HelpdeskAccess helpdesk, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    var state = svc.ShadowState(helpdesk.Level(http));
    if (state == "level-off") return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (state != "ok") return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    var r = await svc.ShadowAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct);
    if (r is null) return Results.NotFound();
    return r.Problem is null ? Results.Ok(new { url = r.Url, machine = r.Machine, sessionId = r.SessionId }) : Results.Json(new { problem = r.Problem }, statusCode: StatusCodes.Status409Conflict);
}).RequireCap(Cap.View);
hd.MapGet("/sessions/{uid}/policies", async (HttpContext http, string uid, string? sid, string? reason, ProcessService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.ProfileAvailable(true)) return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.PoliciesAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct) is { } list ? Results.Ok(list) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapGet("/sessions/{uid}/profile", async (HttpContext http, string uid, string? sid, string? reason, ProcessService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.ProfileAvailable(true)) return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.ProfileAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct) is { } info ? Results.Ok(info) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapGet("/sessions/{uid}/hdx", async (HttpContext http, string uid, string? sid, string? reason, ProcessService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.Available(true)) return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.HdxAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct) is { } v ? Results.Ok(v) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapGet("/sessions/{uid}/live", async (HttpContext http, string uid, string? sid, string? reason, LiveMetricsService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.Available(true)) return Results.NotFound();
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.ReadAsync(new UserIdentity(sid, directory.NameOf(sid)), uid, actor, why, RemoteIp(http), ct) is { } r ? Results.Ok(r) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapPost("/sessions/{uid}/processes/{pid:int}/end", async (HttpContext http, string uid, int pid, HelpdeskEndProcessRequest body, ProcessService svc, IUserDirectory directory, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (!svc.Available(true)) return Results.NotFound();
    if (body.Sid is null || !HelpdeskService.SidRegex().IsMatch(body.Sid) || body.Sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!uidPattern.IsMatch(uid)) return Results.BadRequest("Invalid session id.");
    var why = HelpdeskService.NormalizeReason(body.Reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return await svc.EndAsync(new UserIdentity(body.Sid, directory.NameOf(body.Sid)), uid, pid, body.Force == true, actor, why, RemoteIp(http), ct) is { } r
        ? Results.Ok(new EndProcessResult(r)) : Results.NotFound();
}).RequireCap(Cap.Deep);
hd.MapPost("/message", async (HttpContext http, HelpdeskMessageRequest body, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (body.Sid is null || !HelpdeskService.SidRegex().IsMatch(body.Sid) || body.Sid.Length > 184) return Results.BadRequest("Invalid user.");
    var uids = body.Uids ?? [];
    if (uids.Length is 0 or > 100 || uids.Any(u => string.IsNullOrEmpty(u) || !uidPattern.IsMatch(u))) return Results.BadRequest("Invalid session id.");
    var text = HelpdeskService.NormalizeMessage(body.Text);
    if (text is null) return Results.BadRequest("A message is required.");
    var why = HelpdeskService.NormalizeReason(body.Reason);
    if (options.Helpdesk.ReasonRequired && why is null) return Results.BadRequest("A reason is required.");
    return Results.Ok(await svc.SendMessageAsync(actor, body.Sid, uids, text, why, RemoteIp(http), ct));
}).RequireCap(Cap.Act);

// Health checks for the status page; technical details are for helpdesk eyes only.
// Effective settings are masked. Editing requires an explicit admin group.
hd.MapGet("/geo/status", (OfflineCity db) => Results.Ok(new { path = Path.Combine(dataDir, "geo", "city.mmdb"), database = db.Status, db.FileFound, db.DatabaseType, db.BuiltUtc, db.Lookups, db.Hits })).RequireCap(Cap.Admin);
hd.MapPost("/geo/diagnose", (GeoDiagnosis query, OfflineCity db) =>
{
    if (query.Address is not { Length: > 0 and <= 64 } || !System.Net.IPAddress.TryParse(query.Address, out var ip))
        return Results.BadRequest();
    var own = new NetworkPlaces(options.Environment.Locations);
    var matches = own.Matches(ip.ToString());
    var location = matches.FirstOrDefault();
    var kind = NetworkPlaces.IsPrivate(ip.ToString()) ? "private" : OfflineCity.Public(ip) ? "public" : "reserved";
    var result = location is null && kind == "public" ? db.Find(ip.ToString(), false) : null;
    return Results.Ok(new { kind, matches = matches.Select(x => x.Name), place = location?.Name, database = db.Status,
        reason = location is not null ? "network" : kind != "public" ? "non-public" : result is not null ? "geoip" : db.Status == "ready" ? "no-city" : db.Status,
        city = result?.City ?? location?.City, country = result?.Country ?? location?.Country,
        latitude = result?.Latitude ?? location?.Latitude, longitude = result?.Longitude ?? location?.Longitude });
}).RequireCap(Cap.Admin);
hd.MapGet("/geo/statistics", async (LocationService locations, OfflineCity db, CancellationToken ct) =>
{
    var map = await locations.MapAsync("live", false, ct);
    var sources = map.Points.GroupBy(p => p.Source ?? (p.Network is not null ? "network" : "unknown"))
        .ToDictionary(g => g.Key, g => g.Sum(p => p.Connections));
    var total = sources.Values.Sum();
    return Results.Ok(new { total, sources, percent = total == 0 ? 0 : (total - sources.GetValueOrDefault("unknown")) * 100.0 / total,
        discrepancies = map.Points.Count(p => p.Source == "geoip" && !string.IsNullOrEmpty(p.ReportedCity) &&
            !p.City.Equals(p.ReportedCity, StringComparison.OrdinalIgnoreCase)), db.BuiltUtc });
}).RequireCap(Cap.Admin);
hd.MapPost("/geo/import", async (HttpContext http, bool install, string? revision, OfflineCity db, AuditLog audit, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(options.Roles.AdminGroup) || ResolveUser(http, options) is not { } actor)
        return Results.StatusCode(403);
    if (http.Request.ContentLength is > OfflineCity.ImportLimit) return Results.StatusCode(413);
    var entry = new AuditEntry("geo:import", actor, null, "intent", RemoteIp(http), actor, Operation: Guid.NewGuid().ToString("N"));
    if (install && !audit.TryWrite(entry, app.Logger)) return Results.StatusCode(503);
    try
    {
        var result = await db.ImportAsync(http.Request.Body, install, revision, ct);
        return Results.Ok(new { result, audited = !install || audit.TryWrite(entry with { Result = "success" }, app.Logger) });
    }
    catch (Exception ex) when (ex is EditFailure or IOException or UnauthorizedAccessException or MaxMind.Db.InvalidDatabaseException or ArgumentException)
    {
        if (install) audit.TryWrite(entry with { Result = "failed" }, app.Logger);
        return Results.BadRequest(new { error = ex is EditFailure e ? e.Message : "invalid" });
    }
}).RequireCap(Cap.Admin).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(OfflineCity.ImportLimit));
hd.MapGet("/config/editor", () => string.IsNullOrWhiteSpace(options.Roles.AdminGroup)
    ? Results.StatusCode(StatusCodes.Status403Forbidden) : Results.Ok(configEditor.State())).RequireCap(Cap.Admin);
hd.MapGet("/config/history/{id}", (string id, string revision, string? other) =>
{
    if (string.IsNullOrWhiteSpace(options.Roles.AdminGroup)) return Results.Forbid();
    try { return Results.Ok(configEditor.Compare(id, revision, other)); }
    catch (Exception ex) when (ex is EditFailure or IOException or UnauthorizedAccessException or JsonException or
        System.Security.Cryptography.CryptographicException or InvalidOperationException) { return Results.Conflict(); }
}).RequireCap(Cap.Admin);
hd.MapPost("/config/{action}", (string action, ConfigEdit edit, HttpContext http, AuditLog log) =>
{
    var actor = ResolveUser(http, options);
    if (actor == null || string.IsNullOrWhiteSpace(options.Roles.AdminGroup)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    if (action is not ("validate" or "save" or "restore" or "activate" or "validate-external")) return Results.NotFound();
    var reason = edit.Reason?.Trim();
    if (reason?.Length > 256 || reason?.Any(char.IsControl) == true || (action is not ("validate" or "validate-external") && options.Helpdesk.ReasonRequired && string.IsNullOrEmpty(reason)))
        return Results.BadRequest(new { error = "reason" });
    var operation = Guid.NewGuid().ToString("N");
    var audit = new AuditEntry("config:" + action, actor, null, "intent", RemoteIp(http), actor, reason, Operation: operation);
    string file;
    try
    {
        file = configEditor.Apply(action, edit, operation, actor.Name, (target, diff) =>
        {
            if (!log.TryWrite(audit with { Detail = target + " " + diff }, app.Logger))
                throw new EditFailure("audit");
        });
    }
    catch (Exception ex) when (ex is EditFailure or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
        or FormatException or System.Security.Cryptography.CryptographicException or ArgumentException)
    {
        var error = ex is EditFailure ? ex.Message : ex is IOException or UnauthorizedAccessException ? "readonly" : "invalid";
        if (error != "audit") log.TryWrite(audit with { Result = "failed", Detail = error }, app.Logger);
        return Results.Json(new { error, operation }, statusCode: error == "audit" ? 503 : 400);
    }
    var audited = action is "validate" or "validate-external" || log.TryWrite(audit with
    {
        Result = "success", Detail = file + (action is "save" or "restore" ? " · backup saved · activation pending" : " · restart requested")
    }, app.Logger);
    if (action == "activate") http.Response.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
    return Results.Ok(new { file, operation, audited });
}).RequireCap(Cap.Admin).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024 * 1024));

hd.MapGet("/config", (IConfigurationRoot root) => Results.Ok(EffectiveConfig.Build(options, root))).RequireCap(Cap.Admin);
// Environment tab: Workspace app versions and locations of all live sessions (counts only).
// Insights: what is conspicuous right now, the logon time of each delivery group and a short history of one user (counts and times only).
// These views name users, so opening them is recorded like the other helpdesk views.
void Viewed(HttpContext http, HelpdeskService svc, string view, string? note = null, string? targetSid = null)
{
    if (ResolveUser(http, options) is { } actor) svc.RecordView(actor, targetSid, "helpdesk:" + view, RemoteIp(http), note);
}
hd.MapGet("/insights", async (HttpContext http, bool? fresh, InsightsService svc, HelpdeskService desk, CancellationToken ct) => { Viewed(http, desk, "insights"); var v = await svc.GetAsync(ct, fresh == true); return Results.Ok(options.Privacy.UserNamesInInsights ? v : Mask.Of(v)); }).RequireCap(Cap.View);
hd.MapGet("/insights/map", async (HttpContext http, string? period, bool? fresh, LocationService svc, HelpdeskService desk, HelpdeskAccess access, CancellationToken ct) =>
{
    period ??= "live";
    if (!svc.Allowed(period)) return Results.BadRequest("Unknown period.");
    Viewed(http, desk, "map", period == "live" ? null : period);
    var map = await svc.MapAsync(period, fresh == true, ct);
    if (!options.Privacy.UserNamesOnMap) map = Mask.Of(map);
    return Results.Ok(access.Has(http, Cap.Admin) ? map : map with { Unnamed = null, Points = map.Points.Select(p => p with { ReportedCity = null, ReportedCountry = null }).ToList() });   // network addresses only for those who configure SSS
}).RequireCap(Cap.View);
hd.MapGet("/users/places", async (HttpContext http, string? sid, LocationService svc, HelpdeskService desk, CancellationToken ct) =>
{
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (svc.HistoryDays == 0) return Results.NotFound();
    Viewed(http, desk, "user-places", targetSid: sid);
    return await svc.UserAsync(sid, ct) is { } p ? Results.Ok(p) : Results.NotFound();
}).RequireCap(Cap.View);
hd.MapGet("/reports", (HttpContext http, ReportService svc, HelpdeskService desk, int? page, string? number, string? sort) =>
{
    if (!svc.Enabled) return Results.NotFound();
    if (page is < 1 or > 1000000 || number is { Length: > 8 } || number?.Any(c => !char.IsAsciiHexDigit(c)) == true ||
        sort is not (null or "new" or "old" or "category")) return Results.BadRequest();
    Viewed(http, desk, "reports");
    var all = svc.List();
    static object Row(ProblemReport r) => new { r.Id, r.At, r.User, r.Sid, r.Category, r.Text, r.Facts, r.Server, r.DoneAt, r.DoneBy, r.Queued, r.DeliverySummary };
    // Preserve the array response for clients that predate pagination.
    if (page is null) return Results.Ok(all.Take(Math.Max(200, all.Count(r => r.DoneAt is null))).Select(Row));
    const int size = 25;
    var matches = all.Where(r => r.Id.StartsWith(number ?? "", StringComparison.OrdinalIgnoreCase)).ToList();
    var ordered = matches.OrderBy(r => r.DoneAt is not null);
    var rows = sort switch
    {
        "old" => ordered.ThenBy(r => r.At),
        "category" => ordered.ThenBy(r => r.Category),
        _ => ordered
    };
    var pages = Math.Max(1, (matches.Count + size - 1) / size);
    var current = Math.Min(page.Value, pages);
    return Results.Ok(new { open = all.Count(r => r.DoneAt is null), total = matches.Count, pages, page = current,
        items = rows.Skip((current - 1) * size).Take(size).Select(Row) });
}).RequireCap(Cap.View);
hd.MapPost("/reports/{id}/done", (HttpContext http, string id, CloseReportRequest? body, ReportService svc) =>
{
    if (ResolveUser(http, options) is not { } actor) return Results.Unauthorized();
    if (!svc.Enabled) return Results.NotFound();
    var reason = HelpdeskService.NormalizeReason(body?.Reason);
    if (options.Helpdesk.ReasonRequired && reason is null) return Results.BadRequest("A reason is required.");
    try
    {
        var result = svc.CloseAudited(id, actor, RemoteIp(http), reason);
        return result.Found ? Results.Ok(new { result.Audited, result.Operation }) : Results.NotFound();
    }
    catch (EditFailure) { return Results.Json(new { error = "audit" }, statusCode: 503); }
}).RequireCap(Cap.Act);
hd.MapPost("/reports/{id}/cancel-delivery", (HttpContext http, string id, ReportService svc) =>
{
    if (ResolveUser(http, options) is not { } actor) return Results.Unauthorized();
    if (!svc.Enabled) return Results.NotFound();
    try { return svc.CancelDelivery(id, actor, RemoteIp(http)) ? Results.Ok() : Results.NotFound(); }
    catch (EditFailure) { return Results.StatusCode(503); }
    catch (IOException) { return Results.Conflict(); }
}).RequireCap(Cap.Act);
hd.MapGet("/insights/more", async (HttpContext http, InsightsService svc, HelpdeskService desk, AuditReader reader, HelpdeskAccess access, CancellationToken ct) =>
{
    Viewed(http, desk, "insights");
    var more = await svc.MoreAsync(ct);
    // Keep the named audit trail in the audit area when Insights is masked, including free-text reasons.
    if (!options.Privacy.UserNamesInInsights) return Results.Ok(Mask.Of(more));
    if (!access.Has(http, Cap.Audit)) return Results.Ok(more);
    // administrative actions of the last 7 days (only for the auditor: the audit trail names people)
    var now = TimeProvider.System.GetUtcNow();
    var audit = reader.Query(new AuditQuery(now.AddDays(-7), now.AddMinutes(1), null, null, null, "success", null, null, "audit", 400)).Events
        .Where(e => e.Action.Contains("logoff", StringComparison.OrdinalIgnoreCase) || e.Action is "helpdesk-message" or "end-process")
        .Select(e => new TimelineEvent(e.Time, e.Action.Contains("logoff", StringComparison.OrdinalIgnoreCase) ? "logoff" : e.Action, e.User ?? "", e.Reason, e.Actor)).Take(100);
    return Results.Ok(more with { Timeline = more.Timeline.Concat(audit).OrderByDescending(e => e.At).Take(150).ToList() });
}).RequireCap(Cap.View);
hd.MapGet("/insights/trend", (HttpContext http, int? days, TrendService svc, HelpdeskService desk) =>
{
    if (!TrendService.Periods.Contains(days ?? 7)) return Results.BadRequest("Unknown period.");
    if (!svc.Enabled) return Results.NotFound();
    Viewed(http, desk, "insights");
    var v = svc.View(days ?? 7);
    return Results.Ok(options.Privacy.UserNamesInInsights ? v : Mask.Of(v));
}).RequireCap(Cap.View);
hd.MapGet("/insights/machine", async (HttpContext http, string? name, InsightsService svc, HelpdeskService desk, CancellationToken ct) =>
{
    if (name is null || name.Length is 0 or > 120 || !name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) return Results.BadRequest("Invalid machine.");
    Viewed(http, desk, "machine", name);
    return await svc.MachineAsync(name, ct) is { } m ? Results.Ok(options.Privacy.UserNamesInInsights ? m : Mask.Of(m)) : Results.NotFound();
}).RequireCap(Cap.View);
hd.MapGet("/insights/records", async (HttpContext http, string? kind, int? hours, InsightsService svc, HelpdeskService desk, CancellationToken ct) =>
{
    if (kind is not ("faults" or "failures") || !InsightsService.Periods.Contains(hours ?? 24)) return Results.BadRequest("Unknown kind or period.");
    Viewed(http, desk, "records", kind);
    var r = await svc.RecordsAsync(kind, hours ?? 24, ct);
    return Results.Ok(options.Privacy.UserNamesInInsights ? r : Mask.Of(r));
}).RequireCap(Cap.View);
hd.MapGet("/insights/group", async (string? name, InsightsService svc, CancellationToken ct) =>
    name is null || name.Length is 0 or > 80 ? Results.BadRequest("Invalid group.") : await svc.GroupAsync(name, ct) is { } g ? Results.Ok(g) : Results.NotFound()).RequireCap(Cap.View);
hd.MapGet("/users/summary", async (HttpContext http, string? sid, int? days, InsightsService svc, HelpdeskService desk, CancellationToken ct) =>
{
    if (sid is null || !HelpdeskService.SidRegex().IsMatch(sid) || sid.Length > 184) return Results.BadRequest("Invalid user.");
    Viewed(http, desk, "user-summary", targetSid: sid);
    return await svc.UserSummaryAsync(sid, days ?? 30, ct) is { } u ? Results.Ok(u) : Results.NotFound();
}).RequireCap(Cap.View);

hd.MapGet("/environment", async (bool? fresh, EnvironmentService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct, fresh == true))).RequireCap(Cap.Admin);
hd.MapGet("/instances", (InstanceRegistry registry) => Results.Ok(registry.View())).RequireCap(Cap.Admin);
async Task<StatusCheck[]> AdminChecks(HttpContext http, StatusService svc, RetentionService retention, OfflineCity db, CancellationToken ct)
{
    var checks = (await svc.RunAsync(ct)).Concat(retention.Checks).Append(db.Check()).ToList();
    checks.Add(new("https", http.Request.IsHttps ? true : null, http.Request.Scheme));
    checks.Add(new("windows-auth", devAuth ? null : http.User.Identity?.IsAuthenticated == true, options.Auth.Mode));
    checks.Add(new("admin-role", string.IsNullOrWhiteSpace(options.Roles.AdminGroup) ? null : true,
        string.IsNullOrWhiteSpace(options.Roles.AdminGroup) ? "legacy access" : "configured"));
    checks.Add(new("production", !app.Environment.IsDevelopment(), app.Environment.EnvironmentName));
    if (!string.IsNullOrWhiteSpace(options.Roles.AdminGroup))
    {
        var editor = configEditor.State();
        checks.Add(new("config-editor", editor.Status == "invalid" ? false : editor.Pending ? null : true, editor.Status));
    }
    return checks.ToArray();
}

hd.MapGet("/status", AdminChecks).RequireCap(Cap.Admin);
hd.MapGet("/connectivity", (StatusService status) => Results.Ok(status.Connectivity())).RequireCap(Cap.Admin);
hd.MapGet("/connectivity/requests", (CitrixRequestMetrics metrics) => Results.Ok(metrics.Snapshot())).RequireCap(Cap.Admin);
hd.MapGet("/operations-summary", (StatusService status, ReportService reports, RetentionService retention,
    Microsoft.Extensions.Caching.Memory.IMemoryCache cache) =>
{
    var delivery = cache.GetOrCreate("queued-report-count", entry =>
    {
        entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
        return reports.Enabled ? reports.List().Count(report => report.Queued) : (int?)null;
    });
    return Results.Ok(new { controllers = status.ControllerAvailability(), pendingReports = delivery,
        retention = retention.Summary() });
}).RequireCap(Cap.Admin);
hd.MapGet("/security", (AuditLog log) => Results.Ok(new
{
    configuration = configEditor.Security(),
    audit = AdminSecurity.AuditIntegrity(log.Stream, TimeProvider.System.GetUtcNow())
})).RequireCap(Cap.Admin);
hd.MapGet("/updates", () => Results.Ok(new { online = options.OnlineReleaseCheck && !string.IsNullOrWhiteSpace(options.Roles.AdminGroup) })).RequireCap(Cap.Admin);
hd.MapPost("/updates/check", async (ReleaseCheck releases, CancellationToken ct) =>
{
    if (!options.OnlineReleaseCheck || string.IsNullOrWhiteSpace(options.Roles.AdminGroup)) return Results.NotFound();
    return await releases.LatestAsync(ct) is { } current ? Results.Ok(current) : Results.StatusCode(503);
}).RequireCap(Cap.Admin);
hd.MapGet("/diagnostics", async (HttpContext http, StatusService status, RetentionService retention,
    OfflineCity db, CitrixRequestMetrics metrics, CancellationToken ct) =>
{
    var checks = await AdminChecks(http, status, retention, db, ct);
    return Results.Ok(DiagnosticExport.Create(options, checks, TimeProvider.System.GetUtcNow(), http.Request.IsHttps, db, metrics));
}).RequireCap(Cap.Admin);
hd.MapGet("/release-notes", () =>
{
    var notes = typeof(AppInfo).Assembly.GetManifestResourceStream("Sss.ReleaseNotes");
    return notes is not null ? Results.Stream(notes, "text/plain; charset=utf-8") : Results.NotFound();
}).RequireCap(Cap.Admin);

hd.MapPost("/logoff", async (HttpContext http, HelpdeskLogoffRequest body, HelpdeskService svc, CancellationToken ct) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (body.Sid is null || !HelpdeskService.SidRegex().IsMatch(body.Sid) || body.Sid.Length > 184) return Results.BadRequest("Invalid user.");
    if (!Enum.TryParse<LogoffScope>(body.Scope, ignoreCase: true, out var scope) || !Enum.IsDefined(scope)) return Results.BadRequest("Invalid scope.");
    var uids = body.Uids ?? [];
    if ((scope == LogoffScope.Selected && uids.Length == 0) || uids.Length > 100 || uids.Any(u => string.IsNullOrEmpty(u) || !uidPattern.IsMatch(u))) return Results.BadRequest("Invalid session id.");
    var reason = HelpdeskService.NormalizeReason(body.Reason);
    if (options.Helpdesk.ReasonRequired && reason is null) return Results.BadRequest("A reason is required.");
    return Results.Ok(await svc.LogoffAsync(actor, body.Sid, scope, uids, reason, RemoteIp(http), ct));
}).RequireCap(Cap.Act);


// ---------------------------------------------------------------------------------------------
// Audit trail: only for the Auditor role. Reads the local and central folders, evaluates, exports. Reading it is audited too.
// ---------------------------------------------------------------------------------------------
var auditApi = api.MapGroup("/audit");
auditApi.AddEndpointFilter(async (ctx, next) =>
    ctx.HttpContext.RequestServices.GetRequiredService<HelpdeskAccess>().Has(ctx.HttpContext, Cap.Audit)
        ? await next(ctx)
        : Results.StatusCode(StatusCodes.Status403Forbidden));
auditApi.RequireRateLimiting("helpdesk");
var auditViews = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset>();

AuditQuery? ParseAuditQuery(IQueryCollection q)
{
    var now = TimeProvider.System.GetUtcNow();
    var days = int.TryParse(q["days"], out var d) ? Math.Clamp(d, 1, 365) : 7;
    var from = DateTimeOffset.TryParse(q["from"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var f) ? f : now.AddDays(-days);
    var to = DateTimeOffset.TryParse(q["to"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : now.AddMinutes(1);
    if (to < from || to - from > TimeSpan.FromDays(366)) return null;
    string? V(string n) => q[n].ToString() is { Length: > 0 and <= 100 } v && !v.Any(char.IsControl) ? v : null;
    var stream = V("stream");
    if (stream is not (null or "audit" or "ops")) return null;
    return new AuditQuery(from, to, V("actor"), V("target"), V("action"), V("result"), V("server"), V("q"), stream,
        int.TryParse(q["limit"], out var l) ? Math.Clamp(l, 1, 5000) : 300);
}

auditApi.MapGet("", (HttpContext http, AuditReader reader, AuditLog log) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (ParseAuditQuery(http.Request.Query) is not { } query) return Results.BadRequest("Invalid filter.");
    var key = actor.Sid;
    var now = TimeProvider.System.GetUtcNow();
    if (!auditViews.TryGetValue(key, out var last) || now - last > TimeSpan.FromMinutes(5))
    {
        auditViews[key] = now;
        log.Write(new AuditEntry("audit:view", actor, null, "success", RemoteIp(http), actor));
    }
    return Results.Ok(reader.Query(query));
});

auditApi.MapGet("/export.csv", (HttpContext http, AuditReader reader, AuditLog log) =>
{
    var actor = ResolveUser(http, options);
    if (actor is null) return Results.Unauthorized();
    if (ParseAuditQuery(http.Request.Query) is not { } query) return Results.BadRequest("Invalid filter.");
    var res = reader.Query(query with { Limit = 5000 });
    log.Write(new AuditEntry("audit:export", actor, null, $"{res.Events.Count} rows", RemoteIp(http), actor));
    var sb = new System.Text.StringBuilder("Time,Stream,Server,Actor,Role,Action,User,Session,Result,Ip,Reason,Detail,RequestId\r\n");
    foreach (var r in res.Events)
        sb.Append(string.Join(',', new[] { r.Time.ToString("o"), r.Stream, r.Server ?? "", r.Actor ?? "", r.Role ?? "", r.Action, r.User ?? "", r.Session ?? "", r.Result, r.Ip ?? "", r.Reason ?? "", r.Detail ?? "", r.RequestId ?? "" }.Select(CsvWriter.Escape))).Append("\r\n");
    return Results.File(System.Text.Encoding.UTF8.GetBytes("\uFEFF" + sb), "text/csv; charset=utf-8", "sss-audit.csv");
});

// Integrity of this server's local files: a changed, removed or inserted line in the middle breaks the hash chain.
auditApi.MapGet("/verify", (int? days) =>
{
    var from = TimeProvider.System.GetUtcNow().AddDays(-Math.Clamp(days ?? 7, 1, 90)).UtcDateTime.ToString("yyyyMMdd");
    var files = Directory.Exists(auditDir) ? Directory.GetFiles(auditDir, "*.jsonl").Order(StringComparer.Ordinal).ToArray() : [];
    var result = new List<object>();
    foreach (var f in files)
    {
        var name = Path.GetFileName(f);
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(audit|ops)-(\d{8})");
        if (!m.Success || string.CompareOrdinal(m.Groups[2].Value, from) < 0) continue;
        if (options.Audit.PerServerFiles && !name.EndsWith($"-{Environment.MachineName}.jsonl", StringComparison.OrdinalIgnoreCase)) continue;
        try { var (lines, bad) = JsonlStream.Verify(f); result.Add(new { file = name, lines, ok = bad == 0, firstBad = bad }); }
        catch (IOException) { result.Add(new { file = name, lines = 0, ok = false, firstBad = -1 }); }
    }
    return Results.Ok(result);
});

auditApi.MapGet("/sinks", (AuditForwarder fw) => Results.Ok(fw.States.Select(x => new
{
    name = x.Sink.Name, kind = x.Sink.Kind, target = x.Sink.Target, streams = x.Sink.Options.ActiveStreams(),
    lastSuccess = x.State.LastSuccess, lastError = x.State.LastError, error = x.State.Error, sent = x.State.Sent, pendingBytes = x.State.PendingBytes,
})));

app.Run();

// ---------------------------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------------------------
static string? RemoteIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();

// The only place that decides who the caller is. Never reads identity from request parameters.
static UserIdentity? ResolveUser(HttpContext http, SssOptions o)
{
    if (o.Auth.Mode.Equals("Dev", StringComparison.OrdinalIgnoreCase))
        return new UserIdentity(o.Auth.DevUserSid, o.Auth.DevUserName);
    return OperatingSystem.IsWindows() && http.User.Identity is WindowsIdentity { IsAuthenticated: true, User: { } sid } wi
        ? new UserIdentity(sid.Value, wi.Name)
        : null;
}

// Fixed one-minute window per user SID (falls back to the client IP).
static RateLimitPartition<string> PerUserPerMinute(HttpContext http, SssOptions o, int permits) =>
    RateLimitPartition.GetFixedWindowLimiter(
        ResolveUser(http, o)?.Sid ?? http.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

/// <summary>Body of <c>POST api/reports</c>. Uid: the session the problem is about, or null.</summary>
public sealed record ReportRequest(string? Uid, string? Category, string? Text);

public sealed record CloseReportRequest(string? Reason);
public sealed record EndProcessRequest(bool? Force);
public sealed record HelpdeskEndProcessRequest(string? Sid, bool? Force, string? Reason);
/// <summary>Body of <c>POST api/helpdesk/message</c>.</summary>
public sealed record HelpdeskMessageRequest(string? Sid, string[]? Uids, string? Text, string? Reason);

/// <summary>Body of <c>POST api/helpdesk/logoff</c>. Scope: selected, disconnected or all.</summary>
public sealed record HelpdeskLogoffRequest(string? Sid, string? Scope, string[]? Uids, string? Reason);

public partial class Program;

public sealed record GeoDiagnosis(string? Address);
