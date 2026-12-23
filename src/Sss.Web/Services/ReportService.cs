using System.Text.Json;
using System.Text.RegularExpressions;
using Sss.Web.Models;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>A problem a user reported from the own session list, with what SSS knew about the session at that moment.</summary>
public sealed record ProblemReport(string Id, DateTimeOffset At, string User, string Sid, string Category, string Text, IReadOnlyList<KeyValuePair<string, string>> Facts, string Server,
    DateTimeOffset? DoneAt = null, string? DoneBy = null);

/// <summary>"Report a problem": the user picks a kind of problem and may add a sentence; the helpdesk gets it with the diagnosis data of the session, in the
/// helpdesk view and through the configured notifications. One small file per report, removed after the retention time.</summary>
public sealed partial class ReportService(SssOptions options, SessionService sessions, Notifier notifier, AuditLog audit, TimeProvider clock, string dataDirectory, ILogger<ReportService> log)
{
    public static readonly string[] Categories = ["slow", "disconnect", "app", "print", "sound", "other"];
    public const int MaxText = 500;
    private const int MaxOpen = 500;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly object _gate = new();

    [GeneratedRegex("^[0-9a-f]{32}$")] public static partial Regex IdRegex();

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

        var report = new ProblemReport(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), user.Name, user.Sid, category, Clean(text), facts, Environment.MachineName);
        lock (_gate)
        {
            var all = Read();
            if (all.Count(r => r.Sid == user.Sid && r.At > report.At.AddDays(-1)) >= Math.Max(1, options.Reports.MaxPerUserPerDay) || all.Count(r => r.DoneAt is null) >= MaxOpen) return null;
            Save(report);
        }
        audit.Write(new AuditEntry("problem-report", user, s?.Uid, "success", ip, Detail: category));
        if (notifier.Has("reports")) _ = Task.Run(() => TellAsync(report), CancellationToken.None);   // the user does not wait for a mail server
        return report;
    }

    private async Task TellAsync(ProblemReport r)
    {
        try
        {
            var german = options.Notify.Language.Equals("de", StringComparison.OrdinalIgnoreCase);
            List<KeyValuePair<string, string>> facts = [new(german ? "Art" : "Kind", CategoryName(r.Category, german)), .. r.Facts];
            await notifier.SendAsync(new Notice("reports", "warn", german ? $"Problem gemeldet von {r.User}" : $"Problem reported by {r.User}", r.Text.Length > 0 ? [r.Text] : [], facts), CancellationToken.None);
        }
        catch (Exception ex) { log.LogWarning(ex, "A problem report could not be sent; it is in the helpdesk view."); }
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
        lock (_gate) return Read().OrderBy(r => r.DoneAt is not null).ThenByDescending(r => r.At).Take(200).ToList();
    }

    /// <summary>Marks a report as done. False when it does not exist (any more).</summary>
    public bool Close(string id, UserIdentity actor, string? ip)
    {
        if (!IdRegex().IsMatch(id)) return false;
        lock (_gate)
        {
            if (Read().FirstOrDefault(r => r.Id == id) is not { } r) return false;
            if (r.DoneAt is not null) return true;
            Save(r with { DoneAt = clock.GetUtcNow(), DoneBy = actor.Name });
            audit.Write(new AuditEntry("problem-report:done", new UserIdentity(r.Sid, r.User), null, "success", ip, actor, Detail: r.Category));
        }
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
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(r, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // Reads the reports and removes the ones that are too old. Only files named like a report are touched.
    private List<ProblemReport> Read()
    {
        var list = new List<ProblemReport>();
        if (!Directory.Exists(Folder)) return list;
        var oldest = clock.GetUtcNow().AddDays(-Math.Clamp(options.Reports.RetentionDays, 1, 365));
        foreach (var f in Directory.GetFiles(Folder, "*.json").Where(f => IdRegex().IsMatch(Path.GetFileNameWithoutExtension(f))))
            try
            {
                if (new FileInfo(f).Length > 64 * 1024 || JsonSerializer.Deserialize<ProblemReport>(File.ReadAllText(f), Json) is not { } r) continue;
                if (r.At < oldest) File.Delete(f); else list.Add(r);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { /* half-written or locked: next time */ }
        return list;
    }
}
