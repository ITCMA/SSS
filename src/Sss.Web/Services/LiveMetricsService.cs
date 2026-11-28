using System.Collections.Concurrent;
using Sss.Web.Models;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>Live latency and bandwidth of one open session, read on its VDA while somebody looks at it. Every read costs a call to the VDA and
/// occupies a Citrix worker, so a session is read at most once per interval (everybody gets that reading), only a limited number of reads run at
/// the same time (one worker always stays free for lists and log-offs) and a failure is remembered for a while. The first read of a viewer is
/// audited, further ones within the audit window are not: a refreshing page would otherwise fill the audit trail.</summary>
public sealed class LiveMetricsService(IProcessProvider provider, SessionService sessions, ProcessService processes, AuditLog audit, SssOptions options, TimeProvider clock)
{
    private static readonly TimeSpan AuditWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);
    private const int Remembered = 2000;

    private readonly ConcurrentDictionary<(string Sid, string Uid), (DateTimeOffset At, LiveResult Result)> _cache = new();
    private readonly ConcurrentDictionary<(string Actor, string Sid, string Uid), DateTimeOffset> _audited = new();
    private readonly SemaphoreSlim _gate = new(Math.Max(1, options.Citrix.Workers - 1));

    /// <summary>How long a read waits for a free slot before it answers "busy".</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(5);

    public int IntervalSeconds => Math.Clamp(options.Citrix.Processes.LiveSeconds, 10, 300);

    public bool Available(bool isHelpdesk) =>
        processes.Available(isHelpdesk) && (options.Citrix.Processes.LiveMetrics || options.Provider.Equals("Mock", StringComparison.OrdinalIgnoreCase));

    /// <summary>Null when the session is not one of the target's active sessions.</summary>
    public async Task<LiveResult?> ReadAsync(UserIdentity target, string uid, UserIdentity? actor, string? reason, string? ip, CancellationToken ct)
    {
        var live = (await sessions.GetAsync(target, TimeSpan.Zero, ct)).Live.FirstOrDefault(s => s.Uid == uid && s.State == SessionState.Active);
        if (live is null) return null;
        Record(target, uid, actor, reason, ip);
        var key = (target.Sid, uid);
        if (Fresh(key) is { } cached) return cached;
        if (!await _gate.WaitAsync(Patience, ct)) return new LiveResult("busy", null, IntervalSeconds);
        try
        {
            if (Fresh(key) is { } meanwhile) return meanwhile;   // somebody else read it while this call waited
            LiveResult result;
            try { result = Evaluate(await provider.GetHdxAsync(target.Sid, uid, ct, liveOnly: true), live.StartTime); }
            catch (Exception ex) when (ex is not OperationCanceledException) { result = new LiveResult("unavailable", null, (int)RetryAfterFailure.TotalSeconds); }
            if (_cache.Count > Remembered) _cache.Clear();
            _cache[key] = (clock.GetUtcNow(), result);
            return result;
        }
        finally { _gate.Release(); }
    }

    // a second less than the interval: a page that asks exactly once per interval gets a new reading each time
    private LiveResult? Fresh((string, string) key) =>
        _cache.TryGetValue(key, out var c) && clock.GetUtcNow() - c.At < TimeSpan.FromSeconds(c.Result.NextSeconds - 1) ? c.Result : null;

    private LiveResult Evaluate(BrokerHdx found, DateTimeOffset brokerStart)
    {
        if (found.Sessions.Count == 0) return new LiveResult("notfound", null, IntervalSeconds);
        if (ProcessService.PickSession(found, brokerStart) is not { } one) return new LiveResult("ambiguous", null, IntervalSeconds);
        var sample = Sample(one.Counters, clock.GetUtcNow());
        return sample is null ? new LiveResult("nocounters", null, IntervalSeconds) : new LiveResult("ok", sample, IntervalSeconds);
    }

    /// <summary>The values of the "ICA Session" counters: latency in ms (the last recorded one, else the session average; 0 = not measured),
    /// bandwidth and line speed read as bits per second. Null when none of them is there.</summary>
    public static LiveSample? Sample(IReadOnlyList<HdxCounter> counters, DateTimeOffset at)
    {
        double? Value(string name) => counters.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
        int? Positive(double? v) => v is > 0 ? (int)Math.Min(Math.Round(v.Value), int.MaxValue) : null;
        int? Kbps(double? bps) => bps is >= 0 ? (int)Math.Min(Math.Round(bps.Value / 1000), int.MaxValue) : null;
        var rtt = Positive(Value("Latency - Last Recorded")) ?? Positive(Value("Latency - Session Average"));
        var output = Kbps(Value("Output Session Bandwidth"));
        var input = Kbps(Value("Input Session Bandwidth"));
        var line = Value("Output Session Line Speed") is > 0 and var speed ? Kbps(speed) : null;
        return rtt is null && output is null && input is null && line is null ? null : new LiveSample(at, rtt, output, input, line);
    }

    private void Record(UserIdentity target, string uid, UserIdentity? actor, string? reason, string? ip)
    {
        var now = clock.GetUtcNow();
        var key = (actor?.Sid ?? target.Sid, target.Sid, uid);
        if (_audited.TryGetValue(key, out var last) && now - last < AuditWindow) return;
        if (_audited.Count > Remembered) _audited.Clear();
        _audited[key] = now;
        audit.Write(new AuditEntry("live-info", target, uid, "success", ip, actor, reason));
    }
}
