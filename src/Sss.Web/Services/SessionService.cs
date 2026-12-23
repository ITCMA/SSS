using Sss.Web.Models;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>Business rules: a user only ever sees and affects their own sessions, and every
/// log-off target is re-verified against the user's own live sessions before the provider is called.</summary>
public sealed class SessionService(ISessionProvider provider, AuditLog audit, TimeProvider clock, SssOptions? options = null)
{
    public static readonly IReadOnlyDictionary<string, TimeSpan> Ranges = new Dictionary<string, TimeSpan>
    {
        ["1h"] = TimeSpan.FromHours(1),
        ["24h"] = TimeSpan.FromHours(24),
        ["7d"] = TimeSpan.FromDays(7),
        ["30d"] = TimeSpan.FromDays(30),
    };

    /// <summary>Audit detail when Citrix gave no answer: the action was requested, whether it took effect is not known.</summary>
    public const string NotConfirmed = "no confirmation from Citrix; the action may have taken effect";

    public async Task<SessionsResponse> GetAsync(UserIdentity user, TimeSpan window, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // The overlap check needs a few days of history even when a short range is shown; a zero window (live sessions only) never asks for more.
        var o = options?.Overlap;
        var ask = window > TimeSpan.Zero && o is { Enabled: true } ? TimeSpan.FromDays(Math.Clamp(o.Days, 1, 30)) : TimeSpan.Zero;
        var result = await provider.GetSessionsAsync(user, window > ask ? window : ask, ct);
        var live = result.Sessions.Where(s => s.State != SessionState.Ended).OrderByDescending(s => s.StartTime).ToList();
        var history = result.Sessions.Where(s => s.State == SessionState.Ended && s.EndTime >= now - window)
            .OrderByDescending(s => s.EndTime).ToList();
        var overlap = o is { Enabled: true } && window > TimeSpan.Zero ? OverlapDetector.Detect(result.Sessions.Select(OverlapDetector.Of), now, o) : null;
        return new SessionsResponse(live, history, now, result.Warnings, overlap);
    }

    public async Task<LogoffResult> LogoffAsync(UserIdentity user, LogoffScope scope,
        IReadOnlyCollection<string>? requested, string? remoteIp, CancellationToken ct,
        UserIdentity? actor = null, string? reason = null)
    {
        var prefix = actor is null ? "logoff" : "helpdesk-logoff";
        var live = (await provider.GetSessionsAsync(user, TimeSpan.Zero, ct)).Sessions
            .Where(s => s.State != SessionState.Ended).ToList();

        List<string> targets;
        var rejected = new List<string>();
        switch (scope)
        {
            case LogoffScope.Selected:
                var liveIds = live.Select(s => s.Uid).ToHashSet();
                targets = (requested ?? []).Distinct().Where(liveIds.Contains).ToList();
                rejected = (requested ?? []).Distinct().Where(u => !liveIds.Contains(u)).ToList();
                break;
            case LogoffScope.Disconnected:
                targets = live.Where(s => s.State == SessionState.Disconnected).Select(s => s.Uid).ToList();
                break;
            default:
                targets = live.Select(s => s.Uid).ToList();
                break;
        }

        foreach (var uid in rejected)
            audit.Write(new AuditEntry($"{prefix}:selected", user, uid, "rejected-not-owned-or-not-live", remoteIp, actor, reason));

        // From here on the action counts, whether the browser still waits or not: a closed tab must neither stop it halfway nor cost the record.
        IReadOnlyList<string> done;
        try { done = targets.Count == 0 ? [] : await provider.LogoffAsync(user, targets, CancellationToken.None); }
        catch
        {
            foreach (var uid in targets)
                audit.Write(new AuditEntry($"{prefix}:{scope.ToString().ToLowerInvariant()}", user, uid, "failed", remoteIp, actor, reason, NotConfirmed));
            throw;
        }

        foreach (var uid in targets)
            audit.Write(new AuditEntry($"{prefix}:{scope.ToString().ToLowerInvariant()}", user, uid,
                done.Contains(uid) ? "success" : "failed", remoteIp, actor, reason));

        // One helpdesk request that ends many sessions at once is reported separately, so a sink can notify someone.
        if (actor is not null && options is not null && options.Helpdesk.BulkAlertThreshold > 0 && done.Count >= options.Helpdesk.BulkAlertThreshold)
            audit.Write(new AuditEntry("alert:bulk-logoff", user, null, $"{done.Count} sessions", remoteIp, actor, reason));

        return new LogoffResult(targets.Count + rejected.Count, done, rejected);
    }
}
