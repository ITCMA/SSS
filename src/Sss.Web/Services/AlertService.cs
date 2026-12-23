using System.Text.Json;
using Sss.Web.Citrix;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>Something that is wrong right now. Key identifies it over several checks (kind and subject).</summary>
public sealed record AlertCondition(string Kind, string Subject, string Severity, string Text)
{
    [System.Text.Json.Serialization.JsonIgnore] public string Key => $"{Kind}|{Subject}".ToLowerInvariant();
}

/// <summary>A condition as it is remembered: since when it holds, whether it was reported, and since when it is gone.</summary>
public sealed record AlertState(AlertCondition Condition, DateTimeOffset Since, bool Sent = false, DateTimeOffset? GoneSince = null);

/// <summary>Watches the site and tells the people in charge when something goes wrong, and when it is fine again: a switched-on machine loses its registration,
/// logons get slow, a machine is overloaded, connections fail, Citrix does not answer. Everything has to last a few minutes before it is reported, and is
/// reported once. With several SSS servers only one of them sends.</summary>
public sealed class AlertService(SssOptions options, IBrokerClient? broker, IMonitorClient? monitor, InsightsService insights, InstanceRegistry instances, Notifier notifier, string dataDirectory,
    TimeProvider clock, ILogger<AlertService> log) : BackgroundService
{
    public static readonly string[] AllKinds = ["registration", "logon", "load", "failures", "citrix"];
    private static readonly string[] MonitorKinds = ["registration", "logon", "load", "failures"];
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private AlertOptions O => options.Alerts;
    private bool German => options.Notify.Language.Equals("de", StringComparison.OrdinalIgnoreCase);
    private bool Wants(string kind) => O.Kinds.Length == 0 || O.Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase);
    private string StateFile => Path.Combine(options.Instances.Directory.Length > 0 ? options.Instances.Directory : dataDirectory, "alerts.json");

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!O.Enabled) return;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(O.CheckSeconds, 60, 3600)), clock, ct); }
            catch (OperationCanceledException) { return; }
            try { if (IsSender()) await CheckAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning(ex, "The check for alerts failed."); }   // the next check comes; the application must not stop because of it
        }
    }

    /// <summary>Of several servers the first one (by name) that is online sends.</summary>
    public bool IsSender() => instances.IsFirst();

    public async Task CheckAsync(CancellationToken ct)
    {
        var (conditions, unknown) = await ConditionsAsync(ct);
        var (states, fired, gone) = Next(Load(), conditions, unknown, clock.GetUtcNow(), TimeSpan.FromMinutes(Math.Clamp(O.ConfirmMinutes, 0, 120)));
        foreach (var f in fired) log.LogWarning("Alert: {Alert}", f.Text);   // also reaches the central log destinations
        if (fired.Count + gone.Count > 0 && notifier.Has("alerts") && !await notifier.SendAsync(Message(fired, gone), ct))
        {
            // nobody was told: both stay open and are tried again with the next check
            var again = fired.Select(f => f.Key).ToHashSet();
            states = states.Select(s => again.Contains(s.Condition.Key) ? s with { Sent = false } : s).Concat(gone).ToList();
        }
        Save(states);
    }

    /// <summary>What is new and what is over. A condition is reported when it has lasted for <paramref name="confirm"/>, and as over when it has been gone as long.
    /// Kinds in <paramref name="unknown"/> could not be checked this time: their conditions stay as they are.</summary>
    public static (List<AlertState> States, List<AlertCondition> Fired, List<AlertState> Gone) Next(IReadOnlyList<AlertState> before, IReadOnlyList<AlertCondition> now, IReadOnlySet<string> unknown, DateTimeOffset at, TimeSpan confirm)
    {
        var states = new List<AlertState>();
        var fired = new List<AlertCondition>();
        var gone = new List<AlertState>();
        var current = now.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        foreach (var s in before)
        {
            if (current.Remove(s.Condition.Key, out var c))
            {
                var send = !s.Sent && at - s.Since >= confirm;
                if (send) fired.Add(c);
                states.Add(s with { Condition = c, Sent = s.Sent || send, GoneSince = null });
            }
            else if (unknown.Contains(s.Condition.Kind)) states.Add(s);
            else if (s.Sent)
            {
                var since = s.GoneSince ?? at;
                if (at - since >= confirm) gone.Add(s with { GoneSince = since }); else states.Add(s with { GoneSince = since });
            }
        }
        foreach (var c in current.Values)
        {
            var send = confirm <= TimeSpan.Zero;
            if (send) fired.Add(c);
            states.Add(new AlertState(c, at, send));
        }
        return (states, fired, gone);
    }

    private string Text(string german, string english) => German ? german : english;

    public async Task<(List<AlertCondition> Conditions, HashSet<string> Unknown)> ConditionsAsync(CancellationToken ct)
    {
        var list = new List<AlertCondition>();
        var unknown = new HashSet<string>();
        async Task<bool> Answers(string name, Func<Task> ping)
        {
            try { await ping(); return true; }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (Wants("citrix")) list.Add(new("citrix", name, "crit", Text($"{name} antwortet nicht.", $"{name} does not answer.")));
                return false;
            }
        }
        if (broker is not null) await Answers("Broker", () => broker.PingAsync(ct));
        if (monitor is null) return (list, unknown);
        if (!await Answers("Monitor", () => monitor.PingAsync(ct))) { unknown.UnionWith(MonitorKinds); return (list, unknown); }

        try
        {
            var view = await insights.GetAsync(ct);
            if (monitor.Failing.Contains("machines")) unknown.UnionWith(["registration", "load"]);
            foreach (var m in view.Machines.Where(m => !m.Maintenance && m.Power == 3))
            {
                if (m.Registration != 1 && Wants("registration"))
                    list.Add(new("registration", m.Name, "crit", Text($"{m.Name} ({m.Group}) ist eingeschaltet, aber nicht registriert.", $"{m.Name} ({m.Group}) is switched on but not registered.")));
                else if (m.Registration == 1 && m.LoadIndex >= options.Quality.LoadCrit && Wants("load"))
                    list.Add(new("load", m.Name, "warn", Text($"{m.Name} ({m.Group}) ist überlastet.", $"{m.Name} ({m.Group}) is overloaded.")));
            }
            var hour = clock.GetUtcNow().AddHours(-1);
            if (Wants("logon"))
                foreach (var g in SlowGroups(await monitor.GetRecentAsync(hour, ct), view.Groups, options.Quality, O.MinLogons))
                    list.Add(new("logon", g.Group, "warn", Text($"Anmeldungen in {g.Group} sind langsam: Ø {g.Average} s in der letzten Stunde ({g.Count} Anmeldungen{(g.Usual is { } u ? $", üblich sind {u} s" : "")}).",
                        $"Logons in {g.Group} are slow: Ø {g.Average} s in the last hour ({g.Count} logons{(g.Usual is { } v ? $", usual are {v} s" : "")}).")));
            if (Wants("failures") && O.FailuresPerHour > 0)
            {
                var failures = await monitor.GetFailuresAsync(hour, ct);
                if (monitor.Failing.Contains("failures")) unknown.Add("failures");
                else if (failures.Count >= O.FailuresPerHour)
                {
                    var top = failures.GroupBy(x => x.Name).OrderByDescending(g => g.Count()).First().Key;
                    list.Add(new("failures", "site", "warn", Text($"{failures.Count} Verbindungsfehler in der letzten Stunde, am häufigsten: {FailureCause.Text(top, true)}.", $"{failures.Count} connection failures in the last hour, most often: {FailureCause.Text(top, false)}.")));
                }
            }
        }
        catch (ProviderUnavailableException) { unknown.UnionWith(MonitorKinds); }
        return (list, unknown);
    }

    /// <summary>Delivery groups whose logons of the last hour are above the warning limit and at least 1.5 times as long as usual (or above the critical limit).</summary>
    public static IReadOnlyList<(string Group, int Average, int Count, int? Usual)> SlowGroups(IReadOnlyList<MonitorSession> lastHour, IReadOnlyList<GroupLogon> usual, QualityThresholds q, int minLogons) => lastHour
        .Where(s => s.LogonSeconds is > 0 && !string.IsNullOrWhiteSpace(s.DesktopGroup)).GroupBy(s => s.DesktopGroup!, StringComparer.OrdinalIgnoreCase)
        .Where(g => g.Count() >= Math.Max(1, minLogons))
        .Select(g => (Group: g.Key, Average: (int)Math.Round(g.Average(s => s.LogonSeconds!.Value)), Count: g.Count(), Usual: usual.FirstOrDefault(u => u.Group.Equals(g.Key, StringComparison.OrdinalIgnoreCase))?.MedianSeconds))
        .Where(g => g.Average >= q.LogonCritSeconds || (g.Average >= q.LogonWarnSeconds && (g.Usual is not { } u || g.Average >= u * 1.5))).ToList();

    public Notice Message(IReadOnlyList<AlertCondition> fired, IReadOnlyList<AlertState> gone)
    {
        var lines = fired.Take(15).Select(f => (f.Severity == "crit" ? "🔴 " : "🟠 ") + f.Text).ToList();
        if (fired.Count > 15) lines.Add($"+ {fired.Count - 15}");
        lines.AddRange(gone.Take(15).Select(g => "🟢 " + Text("Behoben: ", "Solved: ") + g.Condition.Text));
        if (gone.Count > 15) lines.Add($"+ {gone.Count - 15}");
        var title = fired.Count == 0 ? Text($"Citrix: behobene Probleme: {gone.Count}", $"Citrix: solved problems: {gone.Count}") : Text($"Citrix: neue Probleme: {fired.Count}", $"Citrix: new problems: {fired.Count}");
        return new Notice("alerts", fired.Count == 0 ? "ok" : fired.Any(f => f.Severity == "crit") ? "crit" : "warn", title, lines, []);
    }

    private List<AlertState> Load()
    {
        try { return File.Exists(StateFile) ? JsonSerializer.Deserialize<List<AlertState>>(File.ReadAllText(StateFile), Json) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private void Save(List<AlertState> states)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            File.WriteAllText(StateFile + ".tmp", JsonSerializer.Serialize(states, Json));
            File.Move(StateFile + ".tmp", StateFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning("The state of the alerts could not be saved ({File}): {Error}", StateFile, ex.Message); }
    }
}
