using System.Text.Json;
using System.Text.Json.Serialization;
using Sss.Web.Citrix;
using Sss.Web.Providers;

namespace Sss.Web.Services;

/// <summary>The figures of one day for the site, one delivery group or one shared machine. Null = not known, which is something else than 0. Failures = all of them,
/// Blocked = those after which the user did not get in within a quarter of an hour (maintenance mode left out).</summary>
public sealed record TrendStat(int Logons = 0, int? LogonSeconds = null, int? Failures = null, int? OutageMinutes = null, double? Cpu = null, double? Memory = null, int People = 0, int? Blocked = null);

/// <summary>The day of one user: logons, typical logon time, connection failures, and the causes of those that kept the user out (see <see cref="TrendStat"/>).</summary>
public sealed record TrendUser(string Name, int Logons = 0, int? LogonSeconds = null, int Failures = 0, Dictionary<string, int>? Causes = null);

/// <summary>The crashes a user had on one day.</summary>
public sealed record TrendCrashes(string Name, int Count);

/// <summary>One day as it is kept on disk. Users (by SID) and small machines and groups are kept as Sss:Privacy says; MinPeople = the limit the day was read with (0 = 3, an earlier version). FaultHours has 24 values (local hours; null = SSS did not see that hour). Sure = a session ended on or right after that
/// day, so the Monitor still had the whole day when it was read.</summary>
public sealed record TrendDay(DateOnly Date, bool Final = false, int Tries = 0, bool Sure = false, int Machines = 0, TrendStat? Total = null, Dictionary<string, TrendStat>? Groups = null,
    Dictionary<string, TrendStat>? Shared = null, int?[]? FaultHours = null, Dictionary<string, int>? FaultGroups = null, Dictionary<string, int>? FaultMachines = null,
    int MinPeople = 0, Dictionary<string, TrendUser>? Users = null, Dictionary<string, TrendCrashes>? FaultUsers = null,
    Dictionary<string, int>? Causes = null)
{
    /// <summary>The crashes of the day, or null when not every hour was seen (one missing hour is allowed: the clock change).</summary>
    [JsonIgnore] public int? Faults => FaultHours is { } h && h.Count(x => x is null) <= 1 ? h.Sum(x => x ?? 0) : null;
}

/// <summary>One figure compared over two periods. State: "good", "warn", "crit" or "none" (not rated). Direction: "better", "worse", "same", "more", "less" or "unknown" (nothing to compare with).</summary>
public sealed record TrendRow(string Kind, string State, string Direction, double? Now, double? Before, IReadOnlyList<double?> Daily);

/// <summary>A machine or delivery group that changed most.</summary>
public sealed record TrendMover(string Kind, string? Machine, string? Group, double Now, double Before, bool Better);

/// <summary>Why users did not get in, as a code of the Monitor ("Code 4") or its text, and how often.</summary>
public sealed record TrendCause(string Name, int Count);

/// <summary>A machine on which connections fail clearly more often than elsewhere: failures and logons of the period.</summary>
public sealed record TrendSpot(string Machine, int Failures, int Logons, double Rate);

/// <summary>A user with problems on several days of the period: how many days in all, days with slow logons, failures (with the most frequent cause) and crashes, and the logon time on the slowest day.</summary>
public sealed record TrendPerson(string Name, string Sid, int Days, int SlowDays, int Failures, int Crashes, int? SlowestSeconds, string? Cause = null);

/// <summary>CompareFrom = the day from which there is an earlier period to compare with, while there is none. Pending = days of the period whose connection failures still have to be read again; Stuck = the last attempt at one of them failed. People has at most 50 of PeopleTotal users.
/// The site over a period against the period of the same length before it. Verdict: "good", "warn", "crit" or "few". Stored = days known in all; DaysBefore = days known in the earlier period.</summary>
public sealed record TrendView(int Days, DateOnly From, DateOnly To, string Verdict, IReadOnlyList<TrendRow> Rows, IReadOnlyList<TrendMover> Movers, int DaysNow, int DaysBefore, int Stored, bool Demo = false,
    IReadOnlyList<TrendPerson>? People = null, int UserDays = 0, IReadOnlyList<TrendCause>? Causes = null, int Blocked = 0, int Failures = 0, IReadOnlyList<TrendSpot>? Spots = null,
    int PeopleTotal = 0, int Pending = 0, bool Stuck = false, DateOnly? CompareFrom = null);

/// <summary>Keeps a few figures per day, because the Citrix Monitor forgets (application crashes after a day by default), and compares periods with them.
/// What the Monitor still has is read back once, one day at a time. With several servers one of them writes into the shared folder.</summary>
public sealed class TrendService(SssOptions options, IMonitorClient? monitor, InstanceRegistry? instances, string dataDirectory, TimeProvider clock, ILogger<TrendService> log, bool demo = false) : BackgroundService
{
    public static readonly int[] Periods = [7, 30, 90];
    /// <summary>The Monitor keeps sessions for 90 days at most by default.</summary>
    private const int BackfillDays = 89, MaxTries = 12, MaxUpgrades = 40;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    private readonly object _gate = new();
    private readonly Dictionary<DateOnly, (DateTime Written, TrendDay Day)> _read = [];

    public bool Enabled => options.Trend.Enabled;
    private string Folder => Path.Combine(options.Instances.Directory.Length > 0 ? options.Instances.Directory : dataDirectory, "trend");
    private bool WithUsers => options.Privacy.UserNamesInTrend;
    private int UserDays => Math.Min(Keep, Math.Clamp(options.Privacy.TrendUserDays, 7, 400));
    private int MinPeople => Math.Clamp(options.Privacy.TrendMinPeople, 1, 100);
    private int Keep => Math.Clamp(options.Trend.RetentionDays, 30, 1100);
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).DateTime);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Enabled || demo || monitor is null) return;
        var wait = TimeSpan.FromMinutes(2);   // the start of the application comes first
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(wait, clock, ct); } catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromHours(1);
            try
            {
                if (instances is not null && !instances.IsFirst()) continue;
                await RecordFaultsAsync(ct);
                // one day after the other with a pause, so that nobody notices it on the controller
                while (await ReadNextDayAsync(ct)) await Task.Delay(TimeSpan.FromSeconds(2), clock, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning("The figures for the trend could not be collected, next try in an hour: {Error}", ex.Message); }
        }
    }

    // ---- collecting ------------------------------------------------------------------------------------

    private DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, clock.LocalTimeZone.GetUtcOffset(local));
    }

    /// <summary>Counts the crashes hour by hour while the Monitor still has them. A later look can only add to an hour: records disappear, they do not come back.</summary>
    public async Task RecordFaultsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var yesterday = Today.AddDays(-1);
        var records = (await monitor!.GetFaultsAsync(StartOf(yesterday), ct)).Where(r => r.At is not null && r.At <= now).ToList();
        if (monitor.Failing.Contains("faults")) return;
        // seen for sure: the last 24 hours (the shortest time the Monitor keeps them), and everything after the oldest record it still has
        var seen = now.AddHours(-24);
        var oldest = records.Count > 0 ? records.Min(r => r.At!.Value) : now;
        if (records.Count >= 100 && records.Count % 100 == 0) seen = oldest;   // full pages: older ones may have been cut off
        else if (oldest < seen) seen = oldest;
        var machines = (await monitor.GetMachinesAsync(ct)).Where(m => m.Id is not null).ToDictionary(m => m.Id!, StringComparer.OrdinalIgnoreCase);
        var users = new Dictionary<FaultRecord, MonitorUser>(ReferenceEqualityComparer.Instance);
        if (WithUsers && records.Count > 0)
            try
            {
                var sessions = new Dictionary<string, MonitorSession>(StringComparer.OrdinalIgnoreCase);
                foreach (var s in await monitor.GetRecentAsync(StartOf(yesterday), ct)) sessions[s.SessionKey] = s;
                var (byId, fallback) = await InsightsService.UsersOfAsync(monitor, records, sessions, true, StartOf(yesterday).AddDays(-7), ct);
                foreach (var r in records)
                    if (((r.UserId ?? InsightsService.SessionOf(r, sessions)?.UserId) is { } id && byId.TryGetValue(id, out var u) ? u : fallback?.Invoke(r)) is { Sid.Length: > 0 } user) users[r] = user;
            }
            catch (ProviderUnavailableException) { /* the numbers matter more; the names come with the next look */ }
        lock (_gate)
        {
            var known = Load();
            var shared = SharedNames(known);
            foreach (var date in new[] { yesterday, Today })
            {
                var day = known.GetValueOrDefault(date) ?? new TrendDay(date);
                var hours = day.FaultHours ?? new int?[24];
                var mine = records.Where(r => LocalDay(r.At!.Value) == date).ToList();
                var count = mine.GroupBy(r => TimeZoneInfo.ConvertTime(r.At!.Value, clock.LocalTimeZone).Hour).ToDictionary(g => g.Key, g => g.Count());
                for (var h = 0; h < 24; h++)
                {
                    var start = StartOf(date).AddHours(h);
                    if (start < seen || start.AddHours(1) > now) continue;
                    hours[h] = Math.Max(hours[h] ?? 0, count.GetValueOrDefault(h));
                }
                var byMachine = mine.Where(r => r.MachineId is not null && machines.ContainsKey(r.MachineId)).Select(r => machines[r.MachineId!]).ToList();
                Save(day with
                {
                    FaultHours = hours,
                    FaultGroups = Most(day.FaultGroups, byMachine.Where(m => m.Group.Length > 0 && (MinPeople == 1 || shared.Groups.Contains(m.Group))).GroupBy(m => m.Group)),
                    FaultMachines = Most(day.FaultMachines, byMachine.Where(m => MinPeople == 1 || shared.Machines.Contains(m.Name)).GroupBy(m => m.Name)),
                    FaultUsers = !WithUsers ? null : mine.Where(users.ContainsKey).GroupBy(r => users[r].Sid).Select(g => (Sid: g.Key, users[g.First()].Name, Count: g.Count()))
                        .Aggregate(new Dictionary<string, TrendCrashes>(day.FaultUsers ?? []), (d, x) => { d[x.Sid] = new(x.Name, Math.Max(d.GetValueOrDefault(x.Sid)?.Count ?? 0, x.Count)); return d; }),
                });
            }
        }
    }

    private static Dictionary<string, int> Most(Dictionary<string, int>? before, IEnumerable<IGrouping<string, MachineInfo>> now)
    {
        var result = new Dictionary<string, int>(before ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var g in now) result[g.Key] = Math.Max(result.GetValueOrDefault(g.Key), g.Count());
        return result;
    }

    private DateOnly LocalDay(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).DateTime);

    // figures of an earlier version have no number of people, but were kept only from three on
    private static bool Used(TrendStat s, TrendDay d, int min) => s.Logons > 0 && (s.People > 0 ? s.People : d.MinPeople == 0 ? 3 : 0) >= min;

    /// <summary>The groups and machines that enough people used on at least one day.</summary>
    private (HashSet<string> Groups, HashSet<string> Machines) SharedNames(IReadOnlyDictionary<DateOnly, TrendDay> days)
    {
        HashSet<string> Names(Func<TrendDay, Dictionary<string, TrendStat>?> of) =>
            days.Values.SelectMany(d => (of(d) ?? []).Where(x => Used(x.Value, d, MinPeople)).Select(x => x.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (Names(d => d.Groups), Names(d => d.Shared));
    }

    /// <summary>What the settings allow of a day: applied before anything is shown, and to the files by <see cref="Clean"/>.</summary>
    private TrendDay Allowed(TrendDay d, (HashSet<string> Groups, HashSet<string> Machines) shared)
    {
        var users = WithUsers && d.Date >= Today.AddDays(-UserDays);
        if (!users && (d.Users ?? (object?)d.FaultUsers) is not null) d = d with { Users = null, FaultUsers = null };
        if (MinPeople == 1) return d;
        Dictionary<string, TrendStat>? Stats(Dictionary<string, TrendStat>? of, HashSet<string> names) =>
            of?.Where(x => Used(x.Value, d, MinPeople) || (x.Value.Logons == 0 && names.Contains(x.Key))).ToDictionary(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int>? Counts(Dictionary<string, int>? of, HashSet<string> names) => of?.Where(x => names.Contains(x.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        return d with { Groups = Stats(d.Groups, shared.Groups), Shared = Stats(d.Shared, shared.Machines), FaultGroups = Counts(d.FaultGroups, shared.Groups), FaultMachines = Counts(d.FaultMachines, shared.Machines) };
    }

    /// <summary>A day that was read with stricter settings, or by a version that kept less: read again while the Monitor still has it.</summary>
    private bool Upgrade(TrendDay d) => d.Tries < MaxUpgrades && (Unread(d) || (d.MinPeople == 0 ? 3 : d.MinPeople) > MinPeople || (WithUsers && d.Users is null && d.Date >= Today.AddDays(-UserDays)));

    /// <summary>Reads the latest day that is still missing. False when there is none left, or when the Monitor has nothing older.</summary>
    public async Task<bool> ReadNextDayAsync(CancellationToken ct)
    {
        IReadOnlyDictionary<DateOnly, TrendDay> known;
        lock (_gate) known = Load();
        var today = Today;
        var empty = 0;
        for (var i = 1; i <= Math.Min(BackfillDays, Keep); i++)
        {
            var date = today.AddDays(-i);
            var day = known.GetValueOrDefault(date);
            if (day?.Total is not null && ((day.Final && !Upgrade(day)) || _triedAt.GetValueOrDefault(date) > clock.GetUtcNow().AddMinutes(-50)))
            {
                empty = day.Sure ? 0 : empty + 1;
                if (empty >= 14) return false;   // two weeks without a complete day: the Monitor does not go back any further
                continue;
            }
            var read = await ReadDayAsync(date, day, SharedNames(known), ct);
            _triedAt[date] = clock.GetUtcNow();
            // the Monitor has begun to delete that day: the figures read earlier are the better ones
            if (day is { Total: not null, Sure: true } && !read.Sure) read = day with { MinPeople = MinPeople, Users = day.Users ?? (WithUsers ? [] : null), Final = true, Tries = MaxUpgrades };
            lock (_gate) Save(read with { FaultHours = Load().GetValueOrDefault(date)?.FaultHours ?? read.FaultHours });
            return true;
        }
        return false;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<DateOnly, DateTimeOffset> _triedAt = [];
    private volatile string? _problem;

    // failures counted by an earlier version: whether the user got in is not known yet, but can still be read
    private static bool Unread(TrendDay d) => d.Tries < MaxUpgrades && d.Total is { Failures: not null, Blocked: null };

    private async Task<TrendDay> ReadDayAsync(DateOnly date, TrendDay? before, (HashSet<string> Groups, HashSet<string> Machines) shared, CancellationToken ct)
    {
        DateTimeOffset from = StartOf(date), to = StartOf(date.AddDays(1)), now = clock.GetUtcNow();
        var sessions = await monitor!.GetSessionsStartedAsync(from, to, ct);   // without them there is no day: an error ends this round
        var missing = false;
        string? problem = null;
        void Missed(string what, ProviderUnavailableException ex) { missing = true; problem ??= $"{what}: {ex.Message}"; }
        async Task<IReadOnlyList<T>?> Optional<T>(string what, Func<Task<IReadOnlyList<T>?>> read)
        {
            try { return await read(); } catch (ProviderUnavailableException ex) { Missed(what, ex); return null; }
        }
        var failures = await Optional("connection failures", () => monitor.GetFailuresBetweenAsync(from, to, ct));
        var outages = await Optional("outages", () => monitor.GetMachineOutagesBetweenAsync(from, to, ct));
        var usage = await Optional("load", () => monitor.GetDailyUsageAsync(date, ct));
        var machines = (await monitor.GetMachinesAsync(ct)).Where(m => m.Id is not null && !m.IsLeftover(now)).ToDictionary(m => m.Id!, StringComparer.OrdinalIgnoreCase);
        if (machines.Count == 0) { missing = true; outages = null; }

        var minutes = outages is null ? null : outages.Where(o => machines.ContainsKey(o.MachineId) && o.FaultState is not (1 or 5))   // 1 = none, 5 = full, both are no outage
            .GroupBy(o => o.MachineId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => machines[g.Key], g => Covered(g, from, to));
        var bySession = sessions.GroupBy(s => s.SessionKey, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        List<FaultRecord>? blocked = null;
        if (failures is not null)
        {
            var counted = failures.Where(f => f.Code != FailureCause.Maintenance).ToList();
            var gap = missing;
            missing = false;
            var connections = counted.Count == 0 ? [] : await Optional("connections", () => monitor.GetConnectionsBetweenAsync(from - Late, to + Soon, ct));
            if (!missing)
                try { blocked = await BlockedAsync(counted, connections, bySession, (before?.Tries ?? 0) < 20, ct); } catch (ProviderUnavailableException ex) { Missed("sessions of the connections", ex); }
            missing |= gap;
        }
        MachineInfo? MachineOf(FaultRecord f) => f.MachineId is { } id && machines.TryGetValue(id, out var m) ? m
            : f.SessionKey is { } k && bySession.GetValueOrDefault(k)?.Machine is { } name ? machines.Values.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null;
        var failed = failures?.Select(MachineOf).OfType<MachineInfo>().ToList();
        var blockedOn = blocked?.Select(MachineOf).OfType<MachineInfo>().ToList();
        var used = usage?.Where(u => machines.ContainsKey(u.MachineId)).Select(u => (M: machines[u.MachineId], U: u)).ToList();

        Dictionary<string, TrendUser>? people = null;
        if (WithUsers && date >= Today.AddDays(-UserDays))
        {
            var causesOf = (blocked ?? []).Where(f => UserOf(f, bySession) is not null).ToLookup(f => UserOf(f, bySession)!.Value);
            var failedOf = (failures ?? []).Select(f => UserOf(f, bySession)).OfType<long>().GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            var mine = sessions.Where(s => s.UserId is not null).ToLookup(s => s.UserId!.Value);
            var ids = mine.Select(g => g.Key).Union(failedOf.Keys).ToList();
            try
            {
                var names = await monitor.GetUsersByIdAsync(ids, ct);
                people = ids.Where(names.ContainsKey).GroupBy(id => names[id].Sid).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => new TrendUser(names[g.First()].Name, g.Sum(id => mine[id].Count()),
                    Median(g.SelectMany(id => mine[id]).Where(s => s.LogonSeconds is > 0).Select(s => s.LogonSeconds!.Value)), g.Sum(id => failedOf.GetValueOrDefault(id)),
                    g.SelectMany(id => causesOf[id]).ToList() is { Count: > 0 } c ? CausesOf(c) : null));
            }
            catch (ProviderUnavailableException ex) { Missed("user names", ex); }
        }

        TrendStat Stat(IEnumerable<MonitorSession> s, Func<MachineInfo, bool>? of)
        {
            var list = s.ToList();
            var u = used?.Where(x => of is null || of(x.M)).ToList();
            double? Avg(Func<UsageSample, double?> v) => u?.Select(x => v(x.U)).Average() is { } a ? Math.Round(a, 1) : null;
            return new TrendStat(list.Count, Median(list.Where(x => x.LogonSeconds is > 0).Select(x => x.LogonSeconds!.Value)),
                of is null ? failures?.Count : failed?.Count(of), minutes?.Where(x => of is null || of(x.Key)).Sum(x => x.Value), Avg(x => x.Cpu), Avg(x => x.Memory), list.Select(x => x.UserId).OfType<long>().Distinct().Count(),
                of is null ? blocked?.Count : blockedOn?.Count(of));
        }
        Dictionary<string, TrendStat> PerName(Func<MonitorSession, string?> name, Func<MachineInfo, string> of, HashSet<string> always)
        {
            var result = new Dictionary<string, TrendStat>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in sessions.Where(s => !string.IsNullOrEmpty(name(s))).GroupBy(s => name(s)!, StringComparer.OrdinalIgnoreCase))
                if (g.Select(s => s.UserId).OfType<long>().Distinct().Count() >= MinPeople) result[g.Key] = Stat(g, m => of(m).Equals(g.Key, StringComparison.OrdinalIgnoreCase));
            // a shared machine that was away all day has no logons, and that is just what should be seen
            foreach (var (m, min) in minutes ?? [])
                if (min > 0 && of(m).Length > 0 && (MinPeople == 1 || always.Contains(of(m))) && !result.ContainsKey(of(m))) result[of(m)] = new TrendStat(OutageMinutes: minutes!.Where(x => of(x.Key) == of(m)).Sum(x => x.Value));
            return result;
        }
        var tries = (before?.Tries ?? 0) + 1;
        // said once per round, not for every single day
        if (problem is not null && _problem != problem) log.LogWarning("The trend could not read a part of {Date}, it is tried again every hour: {Problem}", date, problem);
        _problem = problem;
        return (before ?? new TrendDay(date)) with
        {
            Tries = tries,
            // the daily summaries of the Monitor come some hours after midnight; until then the day is read again
            Final = now >= to.AddHours(6) && (!missing || tries >= MaxTries),
            Sure = sessions.Any(s => s.End is { } e && e <= to.AddDays(1)),
            Machines = machines.Count,
            Total = Stat(sessions, null),
            Groups = PerName(s => s.DesktopGroup, m => m.Group, shared.Groups),
            Shared = PerName(s => s.Machine, m => m.Name, shared.Machines),
            MinPeople = MinPeople,
            Users = people,
            Causes = blocked is { Count: > 0 } ? CausesOf(blocked) : null,
        };
    }

    // a timeout is recorded some minutes after the attempt; whoever got in up to a quarter of an hour later was only delayed
    private static readonly TimeSpan Late = TimeSpan.FromMinutes(4), Soon = TimeSpan.FromMinutes(15);

    private static long? UserOf(FaultRecord f, Dictionary<string, MonitorSession> sessions) => f.UserId ?? (f.SessionKey is { } k ? sessions.GetValueOrDefault(k)?.UserId : null);

    private static Dictionary<string, int> CausesOf(IEnumerable<FaultRecord> f) => f.GroupBy(x => x.Code is { } c && FailureCause.Known(c) ? $"Code {c}" : x.Name.Length > 0 ? x.Name : "Code 0").ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The failures after which the user did not get in: no other connection of the user from shortly before the record until a quarter of an hour later.
    /// Without a list of connections (null) a new session with a completed logon counts as one.</summary>
    private async Task<List<FaultRecord>> BlockedAsync(List<FaultRecord> failures, IReadOnlyList<ConnectionRecord>? connections, Dictionary<string, MonitorSession> sessions, bool strict, CancellationToken ct)
    {
        bool Near(FaultRecord f, DateTimeOffset at) => at >= f.At - Late && at <= f.At + Soon;
        var near = (connections ?? []).Where(c => failures.Any(f => Near(f, c.At))).ToList();
        // reconnects belong to sessions of earlier days
        var unknown = near.Select(c => c.SessionKey).Concat(failures.Select(f => f.SessionKey).OfType<string>()).Where(k => !sessions.ContainsKey(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
        {
            var found = await monitor!.GetSessionsByKeyAsync(unknown, ct);
            // none at all: the query failed, and everybody would look as if they had not got in
            if (found.Count == 0 && strict) throw new ProviderUnavailableException("The sessions of the connections could not be read.");
            foreach (var s in found) sessions[s.SessionKey] = s;
        }
        var entered = (connections is null ? sessions.Values.Where(s => s.LogonSeconds is > 0 && s.Start is not null).Select(s => (User: s.UserId, Key: s.SessionKey, At: s.Start!.Value))
            : near.Select(c => (User: sessions.GetValueOrDefault(c.SessionKey)?.UserId, Key: c.SessionKey, c.At))).Where(x => x.User is not null).ToLookup(x => x.User!.Value);
        return failures.Where(f => !(UserOf(f, sessions) is { } user && entered[user].Any(x => Near(f, x.At)
            && !(x.Key.Equals(f.SessionKey, StringComparison.OrdinalIgnoreCase) && (connections is null || x.At <= f.At))))).ToList();   // not the failed connection itself
    }

    // the minutes of a day covered by outages; overlapping entries count once
    private static int Covered(IEnumerable<MachineOutage> outages, DateTimeOffset from, DateTimeOffset to)
    {
        double sum = 0;
        var at = from;
        foreach (var o in outages.OrderBy(o => o.Start))
        {
            var s = o.Start > at ? o.Start : at;
            var e = o.End is { } x && x < to ? x : to;
            if (e <= s) continue;
            sum += (e - s).TotalMinutes;
            at = e;
        }
        return (int)Math.Round(sum);
    }

    private static int? Median(IEnumerable<int> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? null : v.Length % 2 == 1 ? v[v.Length / 2] : (int)Math.Round((v[v.Length / 2 - 1] + v[v.Length / 2]) / 2.0, MidpointRounding.AwayFromZero);
    }

    // ---- the files --------------------------------------------------------------------------------------

    private void Save(TrendDay day)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, $"{day.Date:yyyy-MM-dd}.json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(day, Json));
        File.Move(path + ".tmp", path, overwrite: true);
        _read.Remove(day.Date);
    }

    private static DateOnly? DateOf(string file) => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", out var d) ? d : null;

    /// <summary>All days on disk. A file is read again only when it was written since.</summary>
    private Dictionary<DateOnly, TrendDay> Load()
    {
        var result = new Dictionary<DateOnly, TrendDay>();
        if (!Directory.Exists(Folder)) return result;
        foreach (var f in new DirectoryInfo(Folder).GetFiles("*.json"))
        {
            if (DateOf(f.Name) is not { } date) continue;
            if (!_read.TryGetValue(date, out var hit) || hit.Written != f.LastWriteTimeUtc)
                try
                {
                    if (f.Length > 4 * 1024 * 1024 || JsonSerializer.Deserialize<TrendDay>(File.ReadAllText(f.FullName), Json) is not { } day || day.Date != date || day.FaultHours is { Length: not 24 }) continue;
                    _read[date] = hit = (f.LastWriteTimeUtc, day);
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { continue; }   // half-written or foreign: next time
            result[date] = hit.Day;
        }
        return result;
    }

    public bool OwnsRetention => !demo && (instances is null || instances.IsFirst());

    public void Clean()
    {
        var oldest = Today.AddDays(-Keep);
        lock (_gate)
        {
            // settings that became stricter also apply to what is already kept
            var known = Load();
            var shared = SharedNames(known);
            foreach (var d in known.Values)
                if (Allowed(d, shared) is var a && JsonSerializer.Serialize(a, Json) != JsonSerializer.Serialize(d, Json)) Save(a);
            if (Directory.Exists(Folder))
                foreach (var f in Directory.GetFiles(Folder, "*.json"))
                    if (DateOf(f) is { } d && d < oldest) { File.Delete(f); _read.Remove(d); }
        }
    }

    /// <summary>The crashes per local hour of the days SSS has counted itself.</summary>
    public IReadOnlyDictionary<DateOnly, int?[]> FaultHours()
    {
        if (!Enabled || demo) return new Dictionary<DateOnly, int?[]>();
        try { lock (_gate) return Load().Values.Where(d => d.FaultHours is not null).ToDictionary(d => d.Date, d => d.FaultHours!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Dictionary<DateOnly, int?[]>(); }
    }

    // ---- comparing --------------------------------------------------------------------------------------

    public TrendView View(int days)
    {
        if (!Periods.Contains(days)) throw new ArgumentException("Unknown period.");
        IReadOnlyDictionary<DateOnly, TrendDay> all;
        if (demo) all = DemoDays(Today).ToDictionary(d => d.Date); else lock (_gate) all = Load();
        var shared = SharedNames(all);
        var unread = all.Values.Where(d => d.Date >= Today.AddDays(-days) && d.Date < Today && Unread(d)).Select(d => d.Date).ToList();
        return Compare(all.Values.Select(d => Allowed(d, shared)), days, Today, options.Quality, options.Trend.FailuresWarn) with { Pending = unread.Count, Stuck = unread.Any(_triedAt.ContainsKey), Demo = demo, UserDays = WithUsers ? UserDays : 0 };
    }

    /// <summary>The last <paramref name="n"/> complete days against the n days before. Crashes and failures are counted per 100 logons, so quiet days do not look better than
    /// busy ones. A change counts only when it is big enough to mean something.</summary>
    public static TrendView Compare(IEnumerable<TrendDay> all, int n, DateOnly today, QualityThresholds q, double failuresWarn = 5)
    {
        var known = all.Where(d => d.Total is not null && d.Date < today).OrderBy(d => d.Date).ToList();
        // before the first complete day the Monitor had already dropped sessions: those days would look too quiet
        var first = known.FirstOrDefault(d => d.Sure)?.Date ?? today;
        known = known.Where(d => d.Date >= first).ToList();
        DateOnly from = today.AddDays(-n), earlier = today.AddDays(-2 * n);
        var now = known.Where(d => d.Date >= from).ToList();
        var before = known.Where(d => d.Date >= earlier && d.Date < from).ToList();
        var min = n switch { 7 => 3, 30 => 8, _ => 24 };
        var byDate = now.ToDictionary(d => d.Date);
        IReadOnlyList<double?> Daily(Func<TrendDay, double?> v) => Enumerable.Range(0, n).Select(i => byDate.TryGetValue(from.AddDays(i), out var d) ? v(d) : null).ToList();
        static bool Work(TrendDay d) => d.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

        var rows = new List<TrendRow>();
        // v = the value of a period (null = cannot be told); better/worse decide with both values
        void Row(string kind, Func<List<TrendDay>, double?> v, Func<TrendDay, double?> daily, Func<double, string> state, Func<double, double, string> change)
        {
            double? a = v(now), b = v(before);
            if (a is null) { rows.Add(new(kind, "none", "unknown", null, null, [])); return; }
            var dir = b is null ? "unknown" : change(a.Value, b.Value);
            var s = state(a.Value);
            rows.Add(new(kind, s == "good" && dir == "worse" ? "warn" : s, dir, a, b, Daily(daily)));
        }
        static string Dir(bool worse, bool better) => worse ? "worse" : better ? "better" : "same";

        Row("logon", d => Logon(d.Select(x => x.Total), min), d => d.Total!.LogonSeconds, v => v >= q.LogonCritSeconds ? "crit" : v >= q.LogonWarnSeconds ? "warn" : "good",
            (a, b) => Dir(a >= b * 1.1 && a - b >= 3, a <= b * 0.9 && b - a >= 3));

        // limit = the rate that needs attention; without one only a change can be rated, and nothing at all while there is no earlier period
        void Rate(string kind, Func<TrendDay, int?> count, Func<TrendDay, int?> recorded, double limit)
        {
            // nothing recorded in both periods can also mean that the site does not record it: then no praise
            var any = now.Concat(before).Any(d => recorded(d) > 0);
            Row(kind, d => any ? Per100(d.Select(x => (count(x), x.Total!.Logons)), min)?.Rate : null, d => d.Total!.Logons >= 10 && count(d) is { } c ? Math.Round(100.0 * c / d.Total.Logons, 1) : null, v => limit > 0 && v >= limit ? "warn" : "good", (a, b) =>
            {
                var logons = Per100(now.Select(x => (count(x), x.Total!.Logons)), min)!.Value.Logons;
                var difference = Math.Abs(a - b) * logons / 100;   // as a number of events
                return Dir(a >= b * 1.25 && difference >= 5, a <= b * 0.75 && difference >= 5);
            });
            if (limit <= 0 && rows[^1] is { Direction: "unknown" } r) rows[^1] = r with { State = "none" };
        }
        var warnFrom = failuresWarn > 0 ? Math.Clamp(failuresWarn, 0.5, 100) : 0;
        Rate("faults", d => d.Faults, d => d.Faults, 0);
        Rate("failures", d => d.Total!.Blocked, d => d.Total!.Failures, warnFrom);

        static double? Up(TrendDay d) => d.Machines > 0 && d.Total!.OutageMinutes is { } o ? Math.Max(0, 100 - 100.0 * o / (d.Machines * 1440.0)) : null;
        double? Mean(IEnumerable<double?> v) => v.OfType<double>().ToList() is var l && l.Count >= min ? Math.Round(l.Average(), 1) : null;
        Row("availability", d => Mean(d.Select(Up)), d => Up(d) is { } u ? Math.Round(u, 1) : null, v => v < 95 ? "warn" : "good", (a, b) => Dir(b - a >= 0.5, a - b >= 0.5));
        foreach (var (kind, get, warn) in new (string, Func<TrendStat, double?>, double)[] { ("cpu", s => s.Cpu, 65), ("memory", s => s.Memory, 85) })
            Row(kind, d => Mean(d.Where(Work).Select(x => get(x.Total!))), d => get(d.Total!), v => v >= warn ? "warn" : "good", (a, b) => Dir(a - b >= 5, b - a >= 5));
        // how busy it was: neither good nor bad
        Row("logons", d => Mean(d.Where(Work).Select(x => (double?)x.Total!.Logons)) is { } m ? Math.Round(m) : null, d => d.Total!.Logons, _ => "none", (a, b) => Math.Abs(a - b) < Math.Max(5, 0.2 * b) ? "same" : a > b ? "more" : "less");

        var rated = rows.Where(r => r.State != "none").ToList();
        var verdict = rated.Count == 0 ? "few" : rated.Any(r => r.State == "crit") ? "crit" : rated.Any(r => r.State == "warn") ? "warn" : "good";
        var people = People(now, q);
        // the first day the earlier period has enough days, if none is missing from now on
        DateOnly? compareFrom = known.Count > 0 && before.Count < min && known[0].Date.AddDays(n + min) is var day && day > today ? day : null;
        return new TrendView(n, from, today.AddDays(-1), verdict, rows, now.Count >= min && before.Count >= min ? Movers(now, before, min) : [], now.Count, before.Count, known.Count, People: people?.Take(50).ToList(), PeopleTotal: people?.Count ?? 0, CompareFrom: compareFrom,
            Causes: now.SelectMany(d => d.Causes ?? []).GroupBy(c => c.Key).Select(g => new TrendCause(g.Key, g.Sum(c => c.Value))).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).Take(4).ToList(),
            Blocked: now.Sum(d => d.Total!.Blocked ?? 0), Failures: now.Where(d => d.Total!.Blocked is not null).Sum(d => d.Total!.Failures ?? 0), Spots: Spots(now, warnFrom));
    }

    /// <summary>Machines on which connections fail at least twice as often as in the whole site, however good its figure is.</summary>
    private static List<TrendSpot> Spots(List<TrendDay> days, double limit)
    {
        var known = days.Where(d => d.Total!.Blocked is not null).ToList();
        var logons = known.Sum(d => d.Total!.Logons);
        if (logons == 0) return [];
        var from = Math.Max(limit > 0 ? limit : 5, 200.0 * known.Sum(d => d.Total!.Blocked!.Value) / logons);
        return known.SelectMany(d => d.Shared ?? []).Where(x => x.Value.Blocked is not null).GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Failures: g.Sum(x => x.Value.Blocked!.Value), Logons: g.Sum(x => x.Value.Logons))).Where(x => x.Failures >= 5 && x.Logons > 0)
            .Select(x => new TrendSpot(x.Key, x.Failures, x.Logons, Math.Round(100.0 * x.Failures / x.Logons, 1))).Where(x => x.Rate >= from)
            .OrderByDescending(x => x.Rate).ThenBy(x => x.Machine, StringComparer.OrdinalIgnoreCase).Take(5).ToList();
    }

    /// <summary>Who had problems on at least two days: a slow logon, a failed connection or a crash. Null when nothing is kept about users.</summary>
    private static List<TrendPerson>? People(List<TrendDay> days, QualityThresholds q)
    {
        if (days.All(d => d.Users is null && d.FaultUsers is null)) return null;
        return days.SelectMany(d => (d.Users ?? []).Select(u => (Sid: u.Key, u.Value.Name, d.Date, Slow: u.Value.LogonSeconds >= q.LogonWarnSeconds ? u.Value.LogonSeconds : null, Failures: d.Total!.Blocked is null ? u.Value.Failures : u.Value.Causes?.Values.Sum() ?? 0, Crashes: 0, u.Value.Causes))
                .Concat((d.FaultUsers ?? []).Select(u => (Sid: u.Key, u.Value.Name, d.Date, Slow: (int?)null, Failures: 0, Crashes: u.Value.Count, Causes: (Dictionary<string, int>?)null))))
            .Where(x => x.Slow is not null || x.Failures + x.Crashes > 0)
            .GroupBy(x => x.Sid, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TrendPerson(g.MaxBy(x => x.Date).Name, g.Key, g.Select(x => x.Date).Distinct().Count(), g.Count(x => x.Slow is not null), g.Sum(x => x.Failures), g.Sum(x => x.Crashes), g.Max(x => x.Slow),
                g.SelectMany(x => x.Causes ?? []).GroupBy(c => c.Key).OrderByDescending(c => c.Sum(x => x.Value)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault()?.Key))
            .Where(p => p.Days >= 2).OrderByDescending(p => p.Days).ThenByDescending(p => p.Failures + p.Crashes + p.SlowDays).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // the typical logon time of a period: the medians of the days, a busy day counts more than a quiet one
    private static double? Logon(IEnumerable<TrendStat?> stats, int minDays, int minLogons = 20)
    {
        var l = stats.Where(s => s?.LogonSeconds is not null).ToList();
        var logons = l.Sum(s => s!.Logons);
        return l.Count < minDays || logons < minLogons ? null : Math.Round(l.Sum(s => (double)s!.LogonSeconds!.Value * s.Logons) / logons);
    }

    private static (double Rate, int Logons)? Per100(IEnumerable<(int? Count, int Logons)> days, int minDays)
    {
        var l = days.Where(d => d.Count is not null).ToList();
        var logons = l.Sum(d => d.Logons);
        return l.Count < minDays || logons < 20 ? null : (Math.Round(100.0 * l.Sum(d => d.Count!.Value) / logons, 1), logons);
    }

    /// <summary>The machines and groups that changed most, at most three to each side.</summary>
    private static List<TrendMover> Movers(List<TrendDay> now, List<TrendDay> before, int min)
    {
        var found = new List<(TrendMover Mover, double Weight)>();
        void Look(Func<TrendDay, Dictionary<string, TrendStat>?> of, Func<TrendDay, Dictionary<string, int>?> faults, bool machine)
        {
            foreach (var name in now.SelectMany(d => of(d)?.Keys ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                TrendStat? S(TrendDay d) => of(d) is { } x && x.TryGetValue(name, out var s) ? s : null;
                void Add(string kind, double a, double b, double weight) => found.Add((new(kind, machine ? name : null, machine ? null : name, a, b, a < b), weight));
                if (Logon(now.Select(S), min) is { } la && Logon(before.Select(S), min) is { } lb && Math.Abs(la - lb) >= 5 && Math.Max(la, lb) >= Math.Min(la, lb) * 1.2)
                    Add("logon", la, lb, Math.Max(la, lb) / Math.Max(1, Math.Min(la, lb)));
                void Rate(string kind, Func<TrendDay, int?> count)
                {
                    if (Per100(now.Where(d => S(d) is not null).Select(d => (count(d), S(d)!.Logons)), min) is not { } a || Per100(before.Where(d => S(d) is not null).Select(d => (count(d), S(d)!.Logons)), min) is not { } b) return;
                    if (Math.Abs(a.Rate - b.Rate) * Math.Min(a.Logons, b.Logons) / 100 >= 5 && Math.Max(a.Rate, b.Rate) >= Math.Min(a.Rate, b.Rate) * 1.5)
                        Add(kind, a.Rate, b.Rate, Math.Min(5, Math.Max(a.Rate, b.Rate) / Math.Max(0.1, Math.Min(a.Rate, b.Rate))));
                }
                Rate("faults", d => d.Faults is null ? null : faults(d)?.GetValueOrDefault(name) ?? 0);
                Rate("failures", d => S(d)!.Blocked);
                // a personal PC that is switched off after work is no outage: only machines several people use
                if (machine && now.Concat(before).Any(d => S(d) is { } s && Used(s, d, 3)) && now.Count(d => S(d) is not null) >= min && before.Count(d => S(d) is not null) >= min)
                {
                    // hours away per day
                    double Away(List<TrendDay> p) => Math.Round(p.Average(d => (S(d)?.OutageMinutes ?? 0) / 60.0), 1);
                    double a = Away(now), b = Away(before);
                    if (Math.Abs(a - b) >= 1) Add("away", a, b, 1 + Math.Abs(a - b));
                }
            }
        }
        Look(d => d.Shared, d => d.FaultMachines, true);
        Look(d => d.Groups, d => d.FaultGroups, false);
        // a delivery group with a single machine says nothing more than the machine
        found.RemoveAll(f => f.Mover.Group is not null && found.Any(m => m.Mover.Machine is not null && m.Mover with { Machine = null } == f.Mover with { Group = null }));
        return found.Where(f => !f.Mover.Better).OrderByDescending(f => f.Weight).Take(3).Concat(found.Where(f => f.Mover.Better).OrderByDescending(f => f.Weight).Take(3)).Select(f => f.Mover).ToList();
    }

    /// <summary>Invented days for the demo mode: logons on one machine get slower, crashes become fewer.</summary>
    public static IReadOnlyList<TrendDay> DemoDays(DateOnly today) => Enumerable.Range(1, 200).Select(i =>
    {
        var date = today.AddDays(-i);
        var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        int wave = i * 7 % 5, logons = weekend ? 12 + wave : 150 + i * 13 % 30, crashes = weekend ? 0 : i <= 30 ? 2 + wave % 2 : 5 + wave % 3;
        int slow = Math.Max(0, 26 - i / 2);
        var hours = new int?[24];
        for (var h = 0; h < 24; h++) hours[h] = h == 10 ? crashes : 0;
        TrendStat Stat(double share, int seconds, double cpu, double memory, int away = 0) => new((int)(logons * share), seconds + wave, weekend ? 0 : (int)Math.Round(3 * share), away, cpu + wave, memory + wave / 2.0, 12, weekend ? 0 : (int)Math.Round(2 * share));
        return new TrendDay(date, true, 1, true, 5, Stat(1, 31 + slow / 3, weekend ? 12 : 41, 58, 20 + wave * 6),
            new(StringComparer.OrdinalIgnoreCase) { ["DG-Apps"] = Stat(0.6, 33 + slow / 2, 52, 66), ["DG-Desktops"] = Stat(0.4, 28, 31, 48) },
            new(StringComparer.OrdinalIgnoreCase) { ["rds-01.demo.local"] = Stat(0.35, 34 + slow, 61, 72), ["rds-02.demo.local"] = Stat(0.25, 32, 43, 60, 20 + wave * 6),
                ["vdi-02.demo.local"] = new(weekend ? 0 : 2, 29, 0, 0, 18, 35, 1, i % 3 == 0 && !weekend ? 1 : 0) },
            hours, new(StringComparer.OrdinalIgnoreCase) { ["DG-Apps"] = crashes }, new(StringComparer.OrdinalIgnoreCase) { ["rds-02.demo.local"] = crashes }, 1,
            weekend || i > 90 ? [] : new() { ["S-1-5-21-1-1-1-1102"] = new("demo.ben", 2, 38 + i * 11 % 40, i % 9 == 0 ? 1 : 0, i % 9 == 0 ? new() { ["Code 7"] = 1 } : null), ["S-1-5-21-1-1-1-1101"] = new("demo.anna", 1, 31, i % 3 == 0 ? 2 : 0, i % 3 == 0 ? new() { ["Code 4"] = 1 } : null) },
            weekend || i > 90 || i % 4 != 0 ? [] : new() { ["S-1-5-21-1-1-1-1103"] = new("demo.carla", 1 + wave % 2) },
            weekend ? null : new() { [i % 3 == 0 ? "Code 4" : "Code 7"] = 1, [i % 5 == 0 ? "Code 101" : "Code 4"] = i % 3 == 0 && i % 5 != 0 ? 2 : 1 });
    }).ToList();
}
