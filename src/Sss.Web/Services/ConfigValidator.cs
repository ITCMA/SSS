using System.Net;
using System.Text.RegularExpressions;
using Sss.Web.Audit;
using Sss.Web.Citrix;

namespace Sss.Web.Services;

public sealed record ConfigFinding(string Level, string Message);

/// <summary>All checks of the configuration in one place. SSS runs them at startup (the first error stops the application with a clear
/// message instead of running in an unsafe or unusable state); <c>Sss.Web.exe --check-config</c> and <c>Test-SssConfig.ps1</c> run them
/// without starting it and also list the warnings.</summary>
public static partial class ConfigValidator
{
    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")] private static partial Regex ConfigNameRegex();
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,253}$")] private static partial Regex HostRegex();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,63}$")] private static partial Regex FieldRegex();

    public static IReadOnlyList<ConfigFinding> Validate(SssOptions o, IConfigurationSection sss, bool development)
    {
        var f = new List<ConfigFinding>();
        void Error(string m) => f.Add(new("error", m));
        void Warn(string m) => f.Add(new("warning", m));

        var dev = o.Auth.Mode.Equals("Dev", StringComparison.OrdinalIgnoreCase);
        if (dev && !development) Error("Sss:Auth:Mode=Dev is only allowed when ASPNETCORE_ENVIRONMENT=Development.");
        if (!dev && !o.Auth.Mode.Equals("Iis", StringComparison.OrdinalIgnoreCase)) Error($"Unknown Sss:Auth:Mode '{o.Auth.Mode}'. Use 'Iis' or 'Dev'.");

        var mock = o.Provider.Equals("Mock", StringComparison.OrdinalIgnoreCase);
        if (!mock && !o.Provider.Equals("Citrix", StringComparison.OrdinalIgnoreCase)) Error($"Unknown Sss:Provider '{o.Provider}'. Use 'Citrix' or 'Mock'.");
        if (mock && !development) Warn("Sss:Provider is 'Mock': SSS shows demo data. Set it to 'Citrix' for a real site.");

        // The snap-in override dot-sources a script named in the configuration: a test hook, never for production.
        if (!mock && !string.IsNullOrWhiteSpace(o.Citrix.SnapinOverride) && !development)
            Error("Sss:Citrix:SnapinOverride is a test hook and only allowed when ASPNETCORE_ENVIRONMENT=Development.");

        if (!o.Citrix.Processes.Audience.Equals("All", StringComparison.OrdinalIgnoreCase) && !o.Citrix.Processes.Audience.Equals("Helpdesk", StringComparison.OrdinalIgnoreCase))
            Error($"Unknown Sss:Citrix:Processes:Audience '{o.Citrix.Processes.Audience}'. Use 'All' or 'Helpdesk'.");
        if (o.Citrix.Processes.LiveSeconds is < 10 or > 300)
            Warn("Sss:Citrix:Processes:LiveSeconds is used between 10 and 300 seconds.");
        if (!ConfigNameRegex().IsMatch(o.Citrix.Processes.Configuration))
            Error("Sss:Citrix:Processes:Configuration may only contain letters, digits, '.', '_' and '-'.");

        // The link is rendered as an href, so only absolute http(s) addresses are accepted.
        if (!string.IsNullOrWhiteSpace(o.StoreFrontUrl) && !(Uri.TryCreate(o.StoreFrontUrl, UriKind.Absolute, out var sf) && sf.Scheme is "http" or "https"))
            Error("Sss:StoreFrontUrl must be an absolute http:// or https:// address.");

        if (o.RefreshSeconds < 5) Warn("Sss:RefreshSeconds below 5 loads the Delivery Controller needlessly.");

        var q = o.Quality;
        if (q.RttWarnMs >= q.RttCritMs) Error("Sss:Quality: RttWarnMs must be lower than RttCritMs.");
        if (q.BandwidthWarnKbps <= q.BandwidthCritKbps) Error("Sss:Quality: BandwidthWarnKbps must be higher than BandwidthCritKbps (less bandwidth is worse).");
        if (q.LogonWarnSeconds >= q.LogonCritSeconds) Error("Sss:Quality: LogonWarnSeconds must be lower than LogonCritSeconds.");
        if (q.LoadWarn >= q.LoadCrit) Error("Sss:Quality: LoadWarn must be lower than LoadCrit.");

        var r = o.RateLimit;
        if (r.LogoffRequestsPerMinute < 1 || r.ReadRequestsPerMinute < 1 || r.HelpdeskRequestsPerMinute < 1) Error("Sss:RateLimit: every limit must be at least 1.");

        var h = o.Helpdesk;
        if (h.MaxSessions < 1) Error("Sss:Helpdesk:MaxSessions must be at least 1.");
        if (h.BulkAlertThreshold < 0) Error("Sss:Helpdesk:BulkAlertThreshold must not be negative (0 = off).");

        foreach (var (key, value) in new[]
                 {
                     ("Sss:Helpdesk:Group", h.Group), ("Sss:Roles:Level1Group", o.Roles.Level1Group), ("Sss:Roles:Level2Group", o.Roles.Level2Group),
                     ("Sss:Roles:Level3Group", o.Roles.Level3Group), ("Sss:Roles:AuditorGroup", o.Roles.AuditorGroup), ("Sss:Roles:AdminGroup", o.Roles.AdminGroup),
                 })
            if (value.Length > 0 && !value.Contains('\\') && !value.Contains('@'))
                Warn($"{key} '{value}' has no domain: write it as DOMAIN\\Group.");
        var roles = o.Roles;
        var anyHelpdesk = new[] { h.Group, roles.Level1Group, roles.Level2Group, roles.Level3Group }.Any(g => g.Length > 0);
        if (!anyHelpdesk && !dev) Warn("No helpdesk group is set (Sss:Helpdesk:Group or Sss:Roles): the helpdesk feature is off.");
        if (roles.AuditorGroup.Length == 0 && !dev) Warn("Sss:Roles:AuditorGroup is empty: the audit trail is written but nobody can read it in the Audit tab.");

        if (o.Audit.RetentionDays < 0) Error("Sss:Audit:RetentionDays must not be negative (0 = keep).");
        if (o.Audit.Directory.StartsWith(@"\\", StringComparison.Ordinal) && !o.Audit.PerServerFiles)
            Warn("Sss:Audit:Directory is a network share but PerServerFiles is false: several servers would write into the same files. Set PerServerFiles to true.");
        try { AuditSinkFactory.Create(o.Audit.Sinks, "check"); }
        catch (InvalidOperationException ex) { Error(ex.Message); }
        var sinks = o.Audit.Sinks;
        foreach (var st in sinks.Unc.Cast<SinkOptionsBase>().Concat(sinks.Syslog).Concat(sinks.Http).Concat(sinks.Snmp).SelectMany(s => s.Streams))
            if (!(st.Equals("audit", StringComparison.OrdinalIgnoreCase) || st.Equals("ops", StringComparison.OrdinalIgnoreCase)))
                Warn($"Sss:Audit:Sinks: unknown stream '{st}' in Streams; only \"audit\" and \"ops\" are sent.");

        var i = o.Instances;
        if (i.HeartbeatSeconds < 10) Warn("Sss:Instances:HeartbeatSeconds below 10 is raised to 10.");
        if (i.StaleSeconds <= i.HeartbeatSeconds) Error("Sss:Instances:StaleSeconds must be longer than HeartbeatSeconds.");
        foreach (var name in i.Expected)
            if (!HostRegex().IsMatch(name)) Error($"Sss:Instances:Expected contains an invalid computer name '{name}'.");
        if (i.Directory.Length > 0 && i.Expected.Length == 0) Warn("Sss:Instances:Expected is empty: a server that never reports cannot be noticed. List all SSS servers.");
        if (i.Directory.Length > 0 && o.DataProtection.KeyDirectory.Length == 0)
            Warn("Several servers are configured (Sss:Instances) but Sss:DataProtection:KeyDirectory is empty: a CSRF token of one server is rejected by the others unless the load balancer is sticky.");

        if (o.Environment.PreferOfflineGeoIp && !o.Environment.OfflineGeoIp)
            Warn("Sss:Environment:PreferOfflineGeoIp needs OfflineGeoIp enabled.");
        foreach (var loc in o.Environment.Locations)
        {
            if (string.IsNullOrWhiteSpace(loc.Name) || loc.Name.Length > 60 || loc.Name.Any(char.IsControl)) Error("Sss:Environment:Locations: every location needs a name of up to 60 plain characters.");
            if (loc.Latitude.HasValue != loc.Longitude.HasValue ||
                loc.Latitude is double lat && !(lat >= -90 && lat <= 90) ||
                loc.Longitude is double lon && !(lon >= -180 && lon <= 180))
                Error("Sss:Environment:Locations needs both Latitude (-90..90) and Longitude (-180..180), or neither.");
            if (loc.Networks.Length == 0) Error($"Sss:Environment:Locations '{loc.Name}' lists no networks.");
            foreach (var n in loc.Networks)
                if (EnvironmentService.ParseNetwork(n) is null) Error($"Sss:Environment:Locations '{loc.Name}': '{n}' is not a network like 10.20.0.0/16 or an address.");
        }
        foreach (var loc in o.Environment.Locations.Where(l => l.Kind.Length > 0 && !new[] { "office", "home", "vpn", "other" }.Contains(l.Kind, StringComparer.OrdinalIgnoreCase)))
            Error($"Sss:Environment:Locations '{loc.Name}': unknown Kind '{loc.Kind}'. Use Office, Home, Vpn or Other.");
        foreach (var loc in o.Environment.Locations.Where(l => l.City.Length > 0 && l.Country.Length == 0))
            Warn($"Sss:Environment:Locations '{loc.Name}' has a City but no Country: it is not shown on the map.");
        if (o.Environment.LocationHistoryDays is < 0 or > 30) Warn("Sss:Environment:LocationHistoryDays is used between 0 and 30 days.");

        ValidateNotify(o, Error, Warn);

        foreach (var (platform, min) in o.Environment.MinClientVersion)
            if (platform.Length == 0 || ClientVersions.Parse(min) is null) Error($"Sss:Environment:MinClientVersion '{platform}': '{min}' is not a version like 26.3.0.");

        foreach (var a in o.Metrics.AllowedIps)
        {
            var ok = a.Contains('/') ? IPNetwork.TryParse(a, out _) : IPAddress.TryParse(a, out _);
            if (!ok) Error($"Sss:Metrics:AllowedIps contains '{a}', which is not an address or a network like 10.0.5.0/24.");
        }
        if (o.Metrics.Enabled && o.Metrics.AllowedIps.Length == 0) Warn("Sss:Metrics is on but AllowedIps is empty: only the server itself can read /metrics.");

        if (!mock) ValidateCitrix(o, Error, Warn);

        foreach (var key in ConfigCheck.UnknownKeys(sss)) Warn($"Unknown configuration key {key} is ignored.");
        return f;
    }

    private static void ValidateNotify(SssOptions o, Action<string> error, Action<string> warn)
    {
        var n = o.Notify;
        static bool Topic(string t) => t.Equals("Alerts", StringComparison.OrdinalIgnoreCase) || t.Equals("Reports", StringComparison.OrdinalIgnoreCase);
        if (!n.Language.Equals("en", StringComparison.OrdinalIgnoreCase) && !n.Language.Equals("de", StringComparison.OrdinalIgnoreCase)) error($"Unknown Sss:Notify:Language '{n.Language}'. Use 'en' or 'de'.");
        foreach (var w in n.Webhooks)
        {
            // the address itself is a secret and never part of a message
            if (!(Uri.TryCreate(w.Url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")) error($"Sss:Notify:Webhooks '{w.Name}': Url must be an absolute https:// address.");
            else if (u.Scheme == "http") warn($"Sss:Notify:Webhooks '{w.Name}' uses http://: names of users and machines are sent without encryption.");
            if (!w.Format.Equals("Teams", StringComparison.OrdinalIgnoreCase) && !w.Format.Equals("Text", StringComparison.OrdinalIgnoreCase)) error($"Sss:Notify:Webhooks '{w.Name}': unknown Format '{w.Format}'. Use 'Teams' or 'Text'.");
        }
        foreach (var t in n.Webhooks.SelectMany(w => w.Topics).Concat(n.Mail.Topics).Where(t => !Topic(t))) error($"Sss:Notify: unknown topic '{t}'. Use 'Alerts' or 'Reports'.");
        if (n.Mail.Host.Length > 0)
        {
            if (!HostRegex().IsMatch(n.Mail.Host)) error("Sss:Notify:Mail:Host is not a valid server name.");
            if (n.Mail.Port is < 1 or > 65535) error("Sss:Notify:Mail:Port must be between 1 and 65535.");
            if (n.Mail.Port == 465) warn("Sss:Notify:Mail:Port 465 expects TLS from the first byte, which is not supported. Use 587 or 25 with StartTls.");
            if (!System.Net.Mail.MailAddress.TryCreate(n.Mail.From, out _)) error("Sss:Notify:Mail:From is not a valid e-mail address.");
            if (n.Mail.To.Length == 0) error("Sss:Notify:Mail:To lists no recipient.");
            foreach (var to in n.Mail.To.Where(t => !System.Net.Mail.MailAddress.TryCreate(t, out _))) error($"Sss:Notify:Mail:To contains '{to}', which is not a valid e-mail address.");
            if (!n.Mail.StartTls) warn("Sss:Notify:Mail:StartTls is off: messages with names of users and machines are sent without encryption.");
            if (n.Mail.UserName.Length > 0 && n.Mail.PasswordFile.Length == 0) error("Sss:Notify:Mail:UserName is set but PasswordFile is empty.");
        }
        foreach (var k in o.Alerts.Kinds.Where(k => !AlertService.AllKinds.Contains(k, StringComparer.OrdinalIgnoreCase))) error($"Sss:Alerts:Kinds: unknown kind '{k}'. Use Registration, Logon, Load, Failures or Citrix.");
        if (o.Alerts.CheckSeconds is < 60 or > 3600) warn("Sss:Alerts:CheckSeconds is used between 60 and 3600 seconds.");
        if (o.Alerts.Enabled && n.Webhooks.Length == 0 && n.Mail.Host.Length == 0) warn("Sss:Alerts is on but Sss:Notify has no destination: alerts only go to the operations log.");
        if (o.Privacy.TrendUserDays is < 7 or > 400) warn("Sss:Privacy:TrendUserDays is used between 7 and 400 days.");
        if (o.Privacy.TrendMinPeople is < 1 or > 100) warn("Sss:Privacy:TrendMinPeople is used between 1 and 100.");
        if (o.Trend.FailuresWarn is not 0 and (< 0.5 or > 100)) warn("Sss:Trend:FailuresWarn is used between 0.5 and 100 failures per 100 logons (0 = no limit).");
        if (o.Trend.RetentionDays is < 30 or > 1100) warn("Sss:Trend:RetentionDays is used between 30 and 1100 days.");
        if (o.Reports.RetentionDays is < 1 or > 365) warn("Sss:Reports:RetentionDays is used between 1 and 365 days.");
        if (o.Reports.Enabled && o.Instances.Directory.Length > 0 && o.Reports.Directory.Length == 0) warn("Several servers are configured (Sss:Instances) but Sss:Reports:Directory is empty: every server shows only the reports made on it.");
    }

    private static void ValidateCitrix(SssOptions o, Action<string> error, Action<string> warn)
    {
        var c = o.Citrix;
        try { _ = new ControllerDirectory(c, Path.Combine(Path.GetTempPath(), "sss-check-unused"), TimeProvider.System); }
        catch (InvalidOperationException ex) { error(ex.Message); }
        if (c.Workers is < 1 or > 16) warn("Sss:Citrix:Workers is limited to 1-16.");
        if (c.RequestTimeoutSeconds < 1) error("Sss:Citrix:RequestTimeoutSeconds must be at least 1.");
        if (c.Discovery.RefreshMinutes < 1) error("Sss:Citrix:Discovery:RefreshMinutes must be at least 1.");
        if (c.Discovery.Enabled && c.Discovery.AllowedSuffixes.Length == 0 && !(c.Discovery.Bootstrap.Length > 0 ? c.Discovery.Bootstrap : c.Controllers.FirstOrDefault() ?? "").Contains('.'))
            warn("Sss:Citrix:Discovery: the bootstrap controller has no domain part, so the allowed domain cannot be derived. Set AllowedSuffixes.");
        if (c.Balancing.FailureThreshold < 1) error("Sss:Citrix:Balancing:FailureThreshold must be at least 1.");
        if (c.Monitor.Enabled)
        {
            foreach (var field in new[] { c.Monitor.MetricsDateField, c.Monitor.IcaRttField, c.Monitor.BandwidthField, c.Monitor.ClientVersionField, c.Monitor.ClientPlatformField })
                if (!FieldRegex().IsMatch(field)) error($"Sss:Citrix:Monitor field name '{field}' is not a valid OData property name.");
            foreach (var u in c.Monitor.BaseUrls.Append(c.Monitor.BaseUrl ?? "").Where(u => u.Length > 0))
                if (!(Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")) error("Sss:Citrix:Monitor:BaseUrl(s) must be http:// or https:// addresses.");
            var plainHttp = !c.Monitor.UseHttps;
            try { plainHttp |= ODataMonitorClient.BuildBaseAddresses(c).Any(u => u.Scheme == Uri.UriSchemeHttp); }
            catch (UriFormatException) { /* an invalid controller name is reported above */ }
            if (plainHttp)
                warn("Monitor OData is accessed over HTTP (Windows authentication without transport encryption). Use HTTPS where the controller supports it.");
        }
        if (c.Processes.Enabled && c.Processes.TimeoutSeconds < 5) warn("Sss:Citrix:Processes:TimeoutSeconds below 5 is likely too short for a VDA connection.");
    }
}
