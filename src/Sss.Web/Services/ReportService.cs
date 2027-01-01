using System.Text.Json;
using System.Text.RegularExpressions;
using Sss.Web.Models;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>A problem a user reported from the own session list, with what SSS knew about the session at that moment.</summary>
public sealed record ProblemReport(string Id, DateTimeOffset At, string User, string Sid, string Category, string Text, IReadOnlyList<KeyValuePair<string, string>> Facts, string Server,
    DateTimeOffset? DoneAt = null, string? DoneBy = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Pending { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Delivery { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, int> DeliverySummary =>
        (Delivery?.Values ?? Enumerable.Empty<string>()).Concat((Pending ?? []).Select(id =>
            Delivery?.ContainsKey(id) == true ? null : "pending").OfType<string>())
        .GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
    public bool Queued => Pending is { Length: > 0 };
}

/// <summary>"Report a problem": the user picks a kind of problem and may add a sentence; the helpdesk gets it with the diagnosis data of the session, in the
/// helpdesk view and through the configured notifications. One small file per report, removed after the retention time.</summary>
public sealed partial class ReportService(SssOptions options, SessionService sessions, Notifier notifier, AuditLog audit, TimeProvider clock, string dataDirectory, ILogger<ReportService> log) : BackgroundService
{
    public static readonly string[] Categories = ["slow", "disconnect", "app", "print", "sound", "other"];
    public const int MaxText = 500;
    private const int MaxOpen = 500;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly SemaphoreSlim _wake = new(0, 1);

    // All IIS workers sharing this directory serialize read/modify/write operations. Never hold this across network delivery.
    private FileStream Enter()
    {
        Directory.CreateDirectory(Folder);
        for (var attempt = 0; ; attempt++)
        {
            try { return File.Open(Path.Combine(Folder, ".reports.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 100) { Thread.Sleep(20); }
        }
    }

    [GeneratedRegex(@"^[0-9a-f]{32}\z")] public static partial Regex IdRegex();

    public bool Enabled => options.Reports.Enabled;
    private string Folder => options.Reports.Directory.Length > 0 ? options.Reports.Directory : Path.Combine(dataDirectory, "reports");

    /// <summary>Null when the user has reported too often today or too many reports are open. Data is only taken from the user's own sessions.</summary>
    public async Task<ProblemReport?> CreateAsync(UserIdentity user, string? uid, string category, string? text, string? ip, CancellationToken ct)
    {
        SessionInfo? s = null;
        string? note = null;
        if (uid is not null)
            try
            {
                s = (await sessions.GetAsync(user, TimeSpan.FromHours(24), ct)).Live.FirstOrDefault(x => x.Uid == uid);
                if (s is null) note = "The session is no longer listed.";
            }
            catch (ProviderUnavailableException) { note = "Citrix did not answer when the problem was reported."; }   // then the report matters most

        var facts = new List<KeyValuePair<string, string>>();
        void Fact(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) facts.Add(new(k, v)); }
        static string Join(params string?[] parts) => string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
        if (s is not null)
        {
            var q = s.Quality;
            Fact("Session", s.ResourceName);
            Fact("Machine", s.Machine);
            Fact("Delivery group", s.DeliveryGroup);
            Fact("State", s.State.ToString());
            Fact("Started", s.StartTime.UtcDateTime.ToString("yyyy-MM-dd HH:mm") + " UTC");
            Fact("Client", Join(s.ClientName, s.ClientPlatform, s.ClientVersion));
            Fact("Quality", $"device and network: {q.Frontend.ToString().ToLowerInvariant()}, data center: {q.Backend.ToString().ToLowerInvariant()}");
            Fact("Values", Join(q.IcaRttMs is { } r ? $"ICA RTT {r} ms" : null, q.BandwidthKbps is { } b ? FormattableString.Invariant($"{b / 1000.0:0.0} Mbit/s") : null,
                q.LogonSeconds is { } l ? $"logon {l} s" : null, q.LoadIndex is { } i ? $"load index {i}" : null));
        }
        Fact("Note", note);

        var report = new ProblemReport(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), user.Name, user.Sid, category, Clean(text), facts, Environment.MachineName) { Pending = notifier.ReportTargets() };
        using (Enter())
        {
            var all = Read();
            if (all.Count(r => r.Sid == user.Sid && r.At > report.At.AddDays(-1)) >= Math.Max(1, options.Reports.MaxPerUserPerDay) || all.Count(r => r.DoneAt is null) >= MaxOpen) return null;
            Save(report);
        }
        audit.Write(new AuditEntry("problem-report", user, s?.Uid, "success", ip, Detail: category));
        if (report.Queued && _wake.CurrentCount == 0)
            try { _wake.Release(); } catch (SemaphoreFullException) { } // another request already woke the worker
        return report;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled) return;
        while (!ct.IsCancellationRequested)
        {
            try { await DeliverAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning(ex, "Report delivery interrupted. Will retry."); }
            await _wake.WaitAsync(TimeSpan.FromMinutes(1), ct);
        }
    }

    public async Task DeliverAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Folder)) return;
        FileStream sender;
        try { sender = File.Open(Path.Combine(Folder, ".sender.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (File.Exists(Path.Combine(Folder, ".sender.lock"))) { return; }
        using (sender)
        {
            List<ProblemReport> queue;
            using (Enter()) queue = Read().Where(r => r.Queued).OrderBy(r => r.At).ToList();
            foreach (var r in queue)
            {
                ct.ThrowIfCancellationRequested();
                if (Expired(r)) continue;
                var german = options.Notify.Language.Equals("de", StringComparison.OrdinalIgnoreCase);
                List<KeyValuePair<string, string>> facts = [new(german ? "Art" : "Kind", CategoryName(r.Category, german)), .. r.Facts];
                var title = german ? $"Problem gemeldet von {r.User}" : $"Problem reported by {r.User}";
                var results = await notifier.RetryReportsAsync(new Notice("reports", "warn", $"{title} #{r.Id[..8]}", r.Text.Length > 0 ? [r.Text] : [], facts), r.Pending!, ct);
                using (Enter())
                {
                    // Preserve a concurrent close and never recreate a deleted report.
                    if (ReadFile(Path.Combine(Folder, r.Id + ".json")) is { } current)
                    {
                        var delivery = current.Delivery ?? [];
                        foreach (var (id, status) in results) delivery[id] = status;
                        var pending = results.Where(p => p.Value == "failed").Select(p => p.Key).ToArray();
                        Save(current with { Pending = pending.Length == 0 ? null : pending, Delivery = delivery });
                    }
                }
            }
        }
    }

    public static string CategoryName(string category, bool german) => category switch
    {
        "slow" => german ? "Langsam" : "Slow",
        "disconnect" => german ? "Verbindung bricht ab" : "Connection drops",
        "app" => german ? "Anwendung" : "Application",
        "print" => german ? "Drucken" : "Printing",
        "sound" => german ? "Ton oder Kamera" : "Sound or camera",
        _ => german ? "Sonstiges" : "Other",
    };

    /// <summary>Open reports first, then the closed ones, the latest first.</summary>
    public IReadOnlyList<ProblemReport> List()
    {
        if (!Directory.Exists(Folder)) return [];
        List<ProblemReport> reports;
        using (Enter()) reports = Read();
        return reports.OrderBy(r => r.DoneAt is not null).ThenByDescending(r => r.At).ThenBy(r => r.Id).ToList();
    }

    /// <summary>Marks a report as done. False when it does not exist (any more).</summary>
    public bool Close(string id, UserIdentity actor, string? ip, string? reason = null) =>
        CloseAudited(id, actor, ip, reason).Found;

    public (bool Found, bool Audited, string? Operation) CloseAudited(string id, UserIdentity actor, string? ip, string? reason = null)
    {
        if (!IdRegex().IsMatch(id)) return (false, true, null);
        using (Enter())
        {
            if (ReadFile(Path.Combine(Folder, id + ".json")) is not { } r) return (false, true, null);
            if (r.DoneAt is not null) return (true, true, null);
            var operation = Guid.NewGuid().ToString("N");
            var entry = new AuditEntry("problem-report:done", new UserIdentity(r.Sid, r.User), null, "intent", ip, actor,
                reason, Detail: id, Operation: operation);
            if (!audit.TryWrite(entry, log)) throw new EditFailure("audit");
            try { Save(r with { DoneAt = clock.GetUtcNow(), DoneBy = actor.Name }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                audit.TryWrite(entry with { Result = "failed" }, log);
                throw;
            }
            return (true, audit.TryWrite(entry with { Result = "success" }, log), operation);
        }
    }

    public bool CancelDelivery(string id, UserIdentity actor, string? ip)
    {
        if (!IdRegex().IsMatch(id) || !Directory.Exists(Folder)) return false;
        using var sender = File.Open(Path.Combine(Folder, ".sender.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var lease = Enter();
        if (ReadFile(Path.Combine(Folder, id + ".json")) is not { } report) return false;
        if (!report.Queued) return true;
        var operation = Guid.NewGuid().ToString("N");
        var entry = new AuditEntry("problem-report:cancel-delivery", new(report.Sid, report.User), null, "intent", ip,
            actor, Detail: id, Operation: operation);
        if (!audit.TryWrite(entry, log)) throw new EditFailure("audit");
        var delivery = report.Delivery ?? [];
        foreach (var target in report.Pending!) delivery[target] = "cancelled";
        Save(report with { Pending = null, Delivery = delivery });
        audit.TryWrite(entry with { Result = "success" }, log);
        return true;
    }

    public static string Clean(string? text)
    {
        var s = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return s[..Math.Min(s.Length, MaxText)];
    }

    private void Save(ProblemReport r)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, r.Id + ".json");
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(r, Json));
            File.Move(tmp, path, overwrite: true);
        }
        finally { File.Delete(tmp); }
    }

    public void CleanExpired()
    {
        if (!Directory.Exists(Folder)) return;
        using (Enter())
        {
            Read();
            foreach (var tmp in Directory.EnumerateFiles(Folder, "*.tmp"))
            {
                var parts = Path.GetFileName(tmp).Split('.');
                if (parts.Length is 3 or 4 && IdRegex().IsMatch(parts[0]) && parts[1] == "json" &&
                    (parts.Length == 3 || IdRegex().IsMatch(parts[2]))) File.Delete(tmp);
            }
        }
    }

    private bool Expired(ProblemReport r) => r.At < clock.GetUtcNow().AddDays(-Math.Clamp(options.Reports.RetentionDays, 1, 365));

    private ProblemReport? ReadFile(string f)
    {
        if (!File.Exists(f)) return null;
        try
        {
            if (new FileInfo(f).Length > 64 * 1024 || JsonSerializer.Deserialize<ProblemReport>(File.ReadAllText(f), Json) is not { } r ||
                r.Id != Path.GetFileNameWithoutExtension(f)) return null;
            if (!Expired(r)) return r;
            File.Delete(f);
        }
        catch (JsonException ex) { log.LogWarning(ex, "Invalid report file {File}", f); }
        return null;
    }

    private List<ProblemReport> Read() => Directory.EnumerateFiles(Folder, "*.json")
        .Where(f => IdRegex().IsMatch(Path.GetFileNameWithoutExtension(f))).Select(ReadFile).OfType<ProblemReport>().ToList();
}
