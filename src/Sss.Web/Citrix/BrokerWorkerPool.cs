using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Sss.Web.Models;
using System.Text.RegularExpressions;
using Sss.Web.Providers;
using Sss.Web.Services;

namespace Sss.Web.Citrix;

/// <summary>Broker client backed by a small pool of warm Windows PowerShell workers.</summary>
public sealed partial class BrokerWorkerPool : IBrokerClient, IHostedService, IDisposable
{
    [GeneratedRegex(@"^S-1-\d+(-\d+)+$")] private static partial Regex SidRegex();
    [GeneratedRegex(@"^\d{1,18}$")] private static partial Regex UidRegex();
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,253}$")] private static partial Regex ControllerRegex();
    [GeneratedRegex(@"^[\p{L}\p{N} ._@\\-]{0,64}$")] private static partial Regex FilterRegex();
    [GeneratedRegex(@"^[^\p{Cc}]{1,300}$")] private static partial Regex MessageRegex();

    private readonly ConcurrentQueue<PowerShellWorker> _free = new();
    private readonly List<PowerShellWorker> _all = [];
    private readonly SemaphoreSlim _slots;
    private readonly ILogger<BrokerWorkerPool> _log;

    private readonly CitrixOptions _options;

    private readonly ControllerDirectory _controllers;

    private readonly CitrixRequestMetrics? _requests;

    public BrokerWorkerPool(CitrixOptions options, ILogger<BrokerWorkerPool> log, ControllerDirectory? controllers = null, CitrixRequestMetrics? requests = null)
    {
        _requests = requests;
        _options = options;
        _log = log;
        // The names end up on the PowerShell command line; the directory and the worker validate them again.
        _controllers = controllers ?? new ControllerDirectory(options, Path.Combine(Path.GetTempPath(), "sss-unused"), TimeProvider.System);
        var script = options.WorkerScript ?? Path.Combine(AppContext.BaseDirectory, "Citrix", "sss-broker-worker.ps1");
        var n = Math.Clamp(options.Workers, 1, 16);
        _slots = new SemaphoreSlim(n, n);
        for (var i = 0; i < n; i++)
        {
            var w = new PowerShellWorker(options, script, log, () => _controllers.Names);
            _all.Add(w);
            _free.Enqueue(w);
        }
    }

    /// <summary>Starts every worker once so the first user does not pay the snap-in load time.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        try { await Task.WhenAll(_all.Select(w => w.RequestAsync(new() { ["op"] = "ping" }, ct))); }
        catch (Exception ex) { _log.LogWarning(ex, "Citrix worker warm-up failed; it will be retried on the first request."); }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    // Operations whose duration says something about the controller (not the ones that wait for a VDA).
    private static readonly HashSet<string> TimedOps = ["ping", "list", "listall", "controllers"];

    private async Task<JsonElement> RunAsync(Dictionary<string, object?> request, CancellationToken ct, int? timeoutSeconds = null)
    {
        await _slots.WaitAsync(ct);
        _free.TryDequeue(out var worker);
        request["controllers"] = _controllers.Order();   // the order decides which controller is asked first (load balancing)
        var timed = TimedOps.Contains(request["op"] as string ?? "");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var record = request["op"] is "list" or "listall";
        try
        {
            var result = await worker!.RequestAsync(request, ct, timeoutSeconds, root => Observe(root, timed ? sw.Elapsed.TotalMilliseconds : null));
            if (record) _requests?.Record("broker", sw, true);
            return result;
        }
        catch (ProviderUnavailableException ex) when (record)
        {
            _requests?.Record("broker", sw, false, ex.InnerException is TimeoutException);
            throw;
        }
        finally { _free.Enqueue(worker!); _slots.Release(); }
    }

    private void Observe(JsonElement root, double? ms)
    {
        foreach (var failed in Strings(root, "failed")) _controllers.RecordFailure(failed);
        if (Str(root, "controller") is { Length: > 0 } used) _controllers.RecordSuccess(used, ms);
    }

    public async Task<IReadOnlyList<DiscoveredController>> DiscoverAsync(string via, CancellationToken ct)
    {
        if (!ControllerRegex().IsMatch(via)) throw new ArgumentException("Invalid controller name.", nameof(via));
        var res = await RunAsync(new() { ["op"] = "controllers", ["via"] = via }, ct);
        var list = new List<DiscoveredController>();
        if (res.TryGetProperty("controllers", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var c in arr.EnumerateArray())
                if (Str(c, "name") is { Length: > 0 } name)
                    list.Add(new DiscoveredController(name, Str(c, "state"), Str(c, "version"), Str(c, "zone")));
        return list;
    }

    public async Task<IReadOnlyList<BrokerSession>> ListAsync(string userSid, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        var res = await RunAsync(new() { ["op"] = "list", ["sid"] = userSid }, ct);
        return ParseSessions(res);
    }

    public async Task<(IReadOnlyList<BrokerSession> Sessions, bool Truncated)> ListAllAsync(string? userFilter, int max, CancellationToken ct)
    {
        userFilter ??= "";
        if (!FilterRegex().IsMatch(userFilter)) throw new ArgumentException("Invalid filter.", nameof(userFilter));
        var res = await RunAsync(new() { ["op"] = "listall", ["q"] = userFilter, ["max"] = Math.Clamp(max, 1, 2000) }, ct);
        var truncated = res.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True;
        return (ParseSessions(res), truncated);
    }

    private static List<BrokerSession> ParseSessions(JsonElement res)
    {
        var list = new List<BrokerSession>();
        foreach (var s in res.GetProperty("sessions").EnumerateArray())
        {
            var apps = s.TryGetProperty("apps", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : [];
            list.Add(new BrokerSession(
                Str(s, "uid") ?? "", Str(s, "sessionKey"), Str(s, "state") ?? "", Str(s, "type") ?? "",
                Str(s, "desktopGroup"), Str(s, "machine"), Date(s, "startTime"), Int(s, "idleSeconds"),
                Str(s, "clientName"), Str(s, "clientAddress"), apps, Str(s, "userName"), Str(s, "userSid"), Date(s, "stateChange")));
        }
        return list;
    }

    public async Task<BrokerLogoffResult> LogoffAsync(string userSid, IReadOnlyCollection<string> uids, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        var rejected = uids.Where(u => !UidRegex().IsMatch(u)).ToList();
        var valid = uids.Where(u => UidRegex().IsMatch(u)).ToList();
        if (valid.Count == 0) return new BrokerLogoffResult([], rejected);

        var res = await RunAsync(new() { ["op"] = "logoff", ["sid"] = userSid, ["uids"] = valid }, ct);
        var accepted = Strings(res, "accepted");
        rejected.AddRange(Strings(res, "rejected"));
        return new BrokerLogoffResult(accepted, rejected);
    }

    public async Task<IReadOnlyList<string>> MessageAsync(string userSid, IReadOnlyCollection<string> uids, string title, string text, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!MessageRegex().IsMatch(title) || !MessageRegex().IsMatch(text)) throw new ArgumentException("Invalid message.", nameof(text));
        var valid = uids.Where(u => UidRegex().IsMatch(u)).ToList();
        if (valid.Count == 0) return [];
        var res = await RunAsync(new() { ["op"] = "message", ["sid"] = userSid, ["uids"] = valid, ["title"] = title, ["text"] = text }, ct);
        return Strings(res, "accepted");
    }

    public async Task<BrokerProcessList> ProcessesAsync(string userSid, string uid, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!UidRegex().IsMatch(uid)) throw new ArgumentException("Invalid session id.", nameof(uid));
        var res = await RunAsync(new() { ["op"] = "processes", ["sid"] = userSid, ["uid"] = uid }, ct, Math.Max(_options.RequestTimeoutSeconds, _options.Processes.TimeoutSeconds));
        var list = new List<BrokerProcess>();
        if (res.TryGetProperty("processes", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var p in arr.EnumerateArray())
                list.Add(new BrokerProcess(
                    p.TryGetProperty("id", out var id) ? id.GetInt32() : 0,
                    Str(p, "name") ?? "",
                    p.TryGetProperty("sessionId", out var sid) ? sid.GetInt32() : 0,
                    DateTimeOffset.TryParse(Str(p, "started"), out var st) ? st : null,
                    p.TryGetProperty("memoryMb", out var mem) ? mem.GetInt32() : 0,
                    Str(p, "window") is { Length: > 0 } w ? w : null,
                    p.TryGetProperty("isApp", out var ia) && ia.ValueKind == JsonValueKind.True,
                    Str(p, "path") is { Length: > 0 } pa ? pa : null,
                    Str(p, "description") is { Length: > 0 } de ? de : null));
        return new BrokerProcessList(Str(res, "machine"), list);
    }

    public async Task<BrokerPolicies> PoliciesAsync(string userSid, string uid, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!UidRegex().IsMatch(uid)) throw new ArgumentException("Invalid session id.", nameof(uid));
        var res = await RunAsync(new() { ["op"] = "policies", ["sid"] = userSid, ["uid"] = uid }, ct, Math.Max(_options.RequestTimeoutSeconds, _options.Processes.TimeoutSeconds));
        var list = new List<PolicyEntry>();
        if (res.TryGetProperty("policies", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var p in arr.EnumerateArray())
                list.Add(new PolicyEntry(Int(p, "sessionId") ?? 0, Str(p, "path") ?? "", Str(p, "name") ?? "", Str(p, "value") ?? ""));
        return new BrokerPolicies(Str(res, "machine"), list);
    }

    public async Task<BrokerHdx> HdxAsync(string userSid, string uid, CancellationToken ct, bool idsOnly = false, bool liveOnly = false)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!UidRegex().IsMatch(uid)) throw new ArgumentException("Invalid session id.", nameof(uid));
        var res = await RunAsync(new() { ["op"] = "hdx", ["sid"] = userSid, ["uid"] = uid, ["idsOnly"] = idsOnly, ["liveOnly"] = liveOnly }, ct, Math.Max(_options.RequestTimeoutSeconds, _options.Processes.TimeoutSeconds));
        var list = new List<HdxLive>();
        if (res.TryGetProperty("sessions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var s in arr.EnumerateArray())
            {
                static List<T> Each<T>(JsonElement e, string name, Func<JsonElement, T> map) =>
                    e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(map).ToList() : [];
                list.Add(new HdxLive(Int(s, "sessionId") ?? 0, Str(s, "instance"),
                    Each(s, "counters", c => new HdxCounter(Str(c, "name") ?? "", c.TryGetProperty("value", out var v) && v.TryGetDouble(out var d) ? d : 0)),
                    Each(s, "printers", p => new HdxPrinter(Str(p, "name") ?? "", Str(p, "driver"), p.TryGetProperty("default", out var b) && b.ValueKind == JsonValueKind.True)),
                    Each(s, "drives", d => d.GetString() ?? ""), Each(s, "notes", n => n.GetString() ?? ""), Date(s, "started"),
                    Each(s, "devices", d => new HdxDevice(Str(d, "kind") ?? "", Str(d, "name") ?? "", Str(d, "detail")))));
            }
        return new BrokerHdx(Str(res, "machine"), list);
    }

    public async Task<ProfileInfo> ProfileAsync(string userSid, string uid, int scanSeconds, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!UidRegex().IsMatch(uid)) throw new ArgumentException("Invalid session id.", nameof(uid));
        scanSeconds = Math.Clamp(scanSeconds, 0, 120);
        var res = await RunAsync(new() { ["op"] = "profile", ["sid"] = userSid, ["uid"] = uid, ["scanSeconds"] = scanSeconds }, ct,
            Math.Max(_options.RequestTimeoutSeconds, _options.Processes.TimeoutSeconds) + scanSeconds);
        int? Mb(string name) => res.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
        bool Flag(string name) => res.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
        string? Text(string name) => Str(res, name) is { Length: > 0 } s ? s : null;
        List<T> Rows<T>(string name, Func<JsonElement, T> map) =>
            res.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().Select(map).ToList() : [];
        ProfileNode Node(JsonElement e) => new(Str(e, "path") ?? "", e.TryGetProperty("mb", out var mb) && mb.ValueKind == JsonValueKind.Number ? mb.GetInt32() : 0);
        return new ProfileInfo(Text("machine"), Text("type") ?? "Local", Flag("loaded"), Text("localPath"), Text("storePath"), Text("container"), Mb("containerMb"), Mb("containerMaxMb"),
            Flag("roaming"), Flag("temporary"), Flag("mandatory"), Mb("sizeMb"), Flag("sizePartial"), Mb("scanSeconds") ?? 0, Strings(res, "notes"),
            Rows("tree", Node), Rows("files", Node),
            Rows("redirected", e => new ProfileRedirect(Str(e, "name") ?? "", Str(e, "target") ?? "")),
            Rows("settings", e => new ProfileSetting(Str(e, "source") ?? "", Str(e, "name") ?? "", Str(e, "value") ?? "")),
            Rows("exclusions", e => new ProfileExclusion(Str(e, "source") ?? "", Str(e, "item") ?? "")),
            Mb("localProfiles"), []);
    }

    public async Task<string> EndProcessAsync(string userSid, string uid, int processId, bool force, CancellationToken ct)
    {
        if (!SidRegex().IsMatch(userSid)) throw new ArgumentException("Invalid SID.", nameof(userSid));
        if (!UidRegex().IsMatch(uid)) throw new ArgumentException("Invalid session id.", nameof(uid));
        if (processId < 1) throw new ArgumentException("Invalid process id.", nameof(processId));
        var res = await RunAsync(new() { ["op"] = "endprocess", ["sid"] = userSid, ["uid"] = uid, ["pid"] = processId, ["force"] = force }, ct,
            Math.Max(_options.RequestTimeoutSeconds, _options.Processes.TimeoutSeconds));
        return Str(res, "result") ?? "failed";
    }

    public async Task PingAsync(CancellationToken ct) => await RunAsync(new() { ["op"] = "ping", ["deep"] = true }, ct);

    private static List<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : [];

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : null;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    public void Dispose()
    {
        foreach (var w in _all) w.Dispose();
        _slots.Dispose();
    }
}
