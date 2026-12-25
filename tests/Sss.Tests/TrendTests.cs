using Microsoft.Extensions.Logging.Abstractions;
using Sss.Web;
using Sss.Web.Citrix;
using Sss.Web.Models;
using Sss.Web.Providers;
using Sss.Web.Services;

namespace Sss.Tests;

/// <summary>"Overall view and trend": the figures per day are collected without gaps being taken for zeros, nothing personal is stored, and only real changes are called one.</summary>
public sealed class TrendTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 23);
    private readonly string _dir = Directory.CreateTempSubdirectory("sss-trend").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Fake : IMonitorClient
    {
        public List<MonitorSession> Sessions = [];
        public List<FaultRecord> Faults = [];
        public List<MachineOutage> Outages = [];
        public List<FaultRecord> Failures = [];
        public List<ConnectionRecord>? Connections = [];
        public bool SessionsByKeyBroken;
        public Task<IReadOnlyList<ConnectionRecord>?> GetConnectionsBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectionRecord>?>(Connections?.Where(c => c.At >= from && c.At < to).ToList());
        public Task<IReadOnlyList<MonitorSession>> GetSessionsByKeyAsync(IEnumerable<string> keys, CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>(SessionsByKeyBroken ? [] : Sessions.Where(s => keys.Contains(s.SessionKey)).ToList());
        public bool FailuresBroken;
        public List<string> Broken = [];
        public IReadOnlyCollection<string> Failing => Broken;
        public Task<IReadOnlyList<MonitorSession>> GetRecentAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>(Sessions.Where(s => s.Start >= since).ToList());
        public Task<IReadOnlyList<FaultRecord>> GetFaultsAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<FaultRecord>>(Faults.Where(f => f.At >= since).ToList());
        public Task<IReadOnlyList<FaultRecord>?> GetFailuresBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => FailuresBroken ? throw new ProviderUnavailableException("x") : Task.FromResult<IReadOnlyList<FaultRecord>?>(Failures.Where(f => f.At >= from && f.At < to).ToList());
        public Task<IReadOnlyList<MachineOutage>?> GetMachineOutagesBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => Task.FromResult<IReadOnlyList<MachineOutage>?>(Outages.Where(o => o.Start < to && (o.End is null || o.End >= from)).ToList());
        public Task<IReadOnlyList<MachineInfo>> GetMachinesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MachineInfo>>(
            [new("rds-01", "DG", "", "", 1, 3, false, 5, null, null, "m1"), new("pc-01", "PCs", "", "", 1, 3, false, 1, null, null, "m2"), new("gone", "", "", "", 0, 1, false, 0, null, null, "m3")]);
        public Task<IReadOnlyList<MonitorSession>> GetLiveAsync(string sid, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<MonitorSession>> GetEndedAsync(string sid, DateTimeOffset since, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<MonitorUser>> FindUsersAsync(string query, int max, CancellationToken ct) => throw new NotSupportedException();
        public Task<SessionDetails?> GetDetailsAsync(string userSid, string sessionKey, bool full, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<long, MonitorUser>> GetUsersByIdAsync(IEnumerable<long> ids, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<long, MonitorUser>>(ids.Distinct().ToDictionary(i => i, i => new MonitorUser($"user{i}", $"S-1-5-21-1-1-1-{i}")));
        public Task PingAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private TrendService Service(Fake m, Clock c, PrivacyOptions? privacy = null) => new(new SssOptions { Privacy = privacy ?? new() }, m, null, _dir, c, NullLogger<TrendService>.Instance);

    private static MonitorSession Session(DateTimeOffset start, long user, string machine, string group, int seconds = 30, double hours = 4) =>
        new(Guid.NewGuid().ToString(), machine, group, true, start, start.AddHours(hours), seconds, "PC", null, null) { UserId = user };

    private static void Fill(Fake m, int days)
    {
        for (var d = 1; d <= days; d++)
        {
            for (var u = 1; u <= 4; u++) m.Sessions.Add(Session(Now.AddDays(-d), u, "rds-01", "DG"));
            m.Sessions.Add(Session(Now.AddDays(-d), 9, "pc-01", "PCs"));
        }
    }

    [Fact]
    public async Task Days_are_read_back_until_the_monitor_has_nothing_older()
    {
        var m = new Fake();
        Fill(m, 10);
        // a session that has been running for weeks: the rest of that day is long deleted
        m.Sessions.Add(Session(Now.AddDays(-20), 1, "rds-01", "DG", hours: 24 * 19));
        var s = Service(m, new Clock(Now));
        var n = 0;
        while (await s.ReadNextDayAsync(default)) Assert.True(++n < 60);
        Assert.Equal(24, n);   // ten days with data and two weeks without
        Assert.Equal(10, s.View(7).Stored);
        Assert.False(await Service(m, new Clock(Now)).ReadNextDayAsync(default));   // not again after a restart
    }

    [Fact]
    public async Task Retention_removes_names_with_collection_disabled_and_no_monitor()
    {
        var m = new Fake();
        Fill(m, 3);
        var clock = new Clock(Now);
        Assert.True(await Service(m, clock).ReadNextDayAsync(default));
        string Text() => string.Concat(Directory.GetFiles(Path.Combine(_dir, "trend")).Select(File.ReadAllText));
        Assert.Contains("user9", Text());
        var settings = new SssOptions { Trend = new() { Enabled = false }, Privacy = new() { UserNamesInTrend = false } };
        var disabled = new TrendService(settings, null, null, _dir, clock, NullLogger<TrendService>.Instance);
        Assert.True(disabled.OwnsRetention);
        disabled.Clean();
        Assert.DoesNotContain("user9", Text());
    }

    [Fact]
    public async Task Nothing_shows_when_the_owner_of_a_personal_pc_worked()
    {
        var m = new Fake();
        Fill(m, 3);
        m.Faults = [new("a.exe", "m2", Now.AddHours(-2)), new("a.exe", "m1", Now.AddHours(-2))];
        m.Outages = [new("m2", Now.AddDays(-2), null, 4)];
        string Text() => string.Concat(Directory.GetFiles(Path.Combine(_dir, "trend")).Select(File.ReadAllText));
        async Task Run(TrendService s) { while (await s.ReadNextDayAsync(default)) { } await s.RecordFaultsAsync(default); s.Clean(); }
        var strict = new PrivacyOptions { UserNamesInTrend = false, TrendMinPeople = 3 };
        void Strict() { Assert.Contains("rds-01", Text()); Assert.DoesNotContain("pc-01", Text()); Assert.DoesNotContain("PCs", Text()); Assert.DoesNotContain("user", Text()); }

        await Run(Service(m, new Clock(Now), strict));
        Strict();
        // by default everything is kept, also for days that were read with the strict settings before
        await Run(Service(m, new Clock(Now)));
        Assert.Contains("pc-01", Text());
        Assert.Contains("user9", Text());
        // and a stricter setting applies to what is already there: at once in the view, and with the next cleaning on disk
        var again = Service(m, new Clock(Now), strict);
        Assert.Null(again.View(7).People);
        again.Clean();
        Strict();
    }

    [Fact]
    public async Task Users_with_problems_on_several_days_are_named()
    {
        var m = new Fake();
        Fill(m, 5);
        m.Sessions.Add(Session(Now.AddDays(-2), 7, "rds-01", "DG", seconds: 80));
        m.Sessions.Add(Session(Now.AddDays(-3), 7, "rds-01", "DG", seconds: 95));
        m.Sessions.Add(Session(Now.AddDays(-3), 8, "rds-01", "DG", seconds: 95));   // only once
        var s = Service(m, new Clock(Now));
        while (await s.ReadNextDayAsync(default)) { }
        var p = Assert.Single(s.View(7).People!);
        Assert.Equal(("user7", "S-1-5-21-1-1-1-7", 2, 2, 95), (p.Name, p.Sid, p.Days, p.SlowDays, p.SlowestSeconds));
        Assert.Equal(90, s.View(7).UserDays);
    }

    [Fact]
    public async Task Crashes_are_counted_for_the_user_of_the_session()
    {
        var m = new Fake();
        Fill(m, 2);
        var session = m.Sessions.First(x => x.UserId == 3 && x.Start == Now.AddDays(-1));
        m.Faults = [new("a.exe", "m1", session.Start!.Value.AddMinutes(5), session.SessionKey), new("a.exe", "m1", session.Start.Value.AddMinutes(9), session.SessionKey)];
        var s = Service(m, new Clock(Now));
        await s.RecordFaultsAsync(default);
        await s.RecordFaultsAsync(default);   // a second look does not count twice
        Assert.Contains("\"faultUsers\":{\"S-1-5-21-1-1-1-3\":{\"name\":\"user3\",\"count\":2}}", File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-22.json")));
    }

    [Fact]
    public async Task Figures_of_users_are_deleted_earlier_than_the_rest()
    {
        var m = new Fake();
        Fill(m, 20);
        await Drain(Service(m, new Clock(Now)));
        var s = Service(m, new Clock(Now), new PrivacyOptions { TrendUserDays = 7 });
        s.Clean();
        Assert.DoesNotContain("user", File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-10.json")));
        Assert.Contains("user", File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-20.json")));
        Assert.Contains("rds-01", File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-10.json")));
        static async Task Drain(TrendService t) { while (await t.ReadNextDayAsync(default)) { } }
    }

    [Fact]
    public void A_personal_pc_that_is_off_at_night_is_no_machine_that_got_worse()
    {
        var days = Days(14, _ => new(100, 30, 0, 0)).Select((d, i) => d with { MinPeople = 1, Shared = new(StringComparer.OrdinalIgnoreCase) { ["pc-01"] = new(1, 30, 0, i < 7 ? 900 : 0, People: 1) } });
        Assert.Empty(Compare(days).Movers);
    }

    [Fact]
    public async Task Outages_count_once_and_a_full_machine_or_a_leftover_is_no_outage()
    {
        var m = new Fake();
        Fill(m, 2);
        var day = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
        m.Outages = [new("m1", day.AddHours(1), day.AddHours(3), 4), new("m1", day.AddHours(2), day.AddHours(4), 2), new("m1", day.AddHours(10), day.AddHours(20), 5), new("m3", day.AddYears(-1), null, 4)];
        var s = Service(m, new Clock(Now));
        await s.ReadNextDayAsync(default);
        var text = File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-22.json"));
        Assert.Contains("\"outageMinutes\":180", text);
        Assert.Contains("\"machines\":2", text);
    }

    [Fact]
    public async Task Crashes_are_kept_although_the_monitor_deletes_them()
    {
        var m = new Fake();
        var clock = new Clock(new DateTimeOffset(2026, 12, 22, 0, 30, 0, TimeSpan.Zero));
        var s = Service(m, clock);
        for (var h = 0; h < 30; h++)
        {
            m.Faults.Add(new("a.exe", "m1", clock.Now.AddMinutes(-10)));
            m.Faults.RemoveAll(f => f.At < clock.Now.AddHours(-24));
            await s.RecordFaultsAsync(default);
            clock.Now = clock.Now.AddHours(1);
        }
        var hours = s.FaultHours()[new DateOnly(2026, 12, 22)];
        Assert.Equal(24, hours.Sum());
        // the hour that is still running is not complete
        Assert.Null(s.FaultHours()[Today][5]);
        Assert.Equal(1, s.FaultHours()[Today][4]);
    }

    [Fact]
    public async Task Crashes_that_could_not_be_read_stay_unknown()
    {
        var m = new Fake { Broken = ["faults"] };
        var s = Service(m, new Clock(Now));
        await s.RecordFaultsAsync(default);
        Assert.Empty(s.FaultHours());
        // after a long pause the hours in between are unknown, not 0
        m.Broken = [];
        await s.RecordFaultsAsync(default);
        Assert.Null(s.FaultHours()[Today.AddDays(-1)][11]);
        Assert.Equal(0, s.FaultHours()[Today.AddDays(-1)][12]);
    }

    [Fact]
    public async Task A_part_that_failed_is_unknown_and_tried_again()
    {
        var m = new Fake { FailuresBroken = true };
        Fill(m, 1);
        var clock = new Clock(Now);
        var s = Service(m, clock);
        await s.ReadNextDayAsync(default);
        var file = Path.Combine(_dir, "trend", "2026-12-22.json");
        Assert.DoesNotContain("\"failures\"", File.ReadAllText(file));
        m.FailuresBroken = false;
        clock.Now = Now.AddHours(1);
        await s.ReadNextDayAsync(default);
        Assert.Contains("\"failures\":0", File.ReadAllText(file));
        Assert.Contains("\"final\":true", File.ReadAllText(file));
    }

    [Fact]
    public void A_broken_or_foreign_file_does_no_harm()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "trend")).FullName;
        File.WriteAllText(Path.Combine(folder, "2026-12-20.json"), "{ half");
        File.WriteAllText(Path.Combine(folder, "other.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "2026-12-19.json"), "{\"date\":\"2026-12-19\",\"faultHours\":[1]}");
        Assert.Equal("few", Service(new Fake(), new Clock(Now)).View(7).Verdict);
    }

    // ---- comparing

    private static List<TrendDay> Days(int n, Func<int, TrendStat> stat, Func<int, int>? faults = null) => Enumerable.Range(1, n).Select(i => new TrendDay(Today.AddDays(-i), true, 1, true, 10, stat(i) is var s ? s with { Blocked = s.Failures } : null,
        FaultHours: faults is null ? null : Enumerable.Range(0, 24).Select(h => (int?)(h == 9 ? faults(i) : 0)).ToArray())).ToList();
    private static TrendView Compare(IEnumerable<TrendDay> d, int n = 7) => TrendService.Compare(d, n, Today, new QualityThresholds());
    private static TrendRow Row(TrendView v, string kind) => v.Rows.Single(r => r.Kind == kind);

    [Fact]
    public void A_steady_site_is_stable()
    {
        var v = Compare(Days(20, _ => new(100, 30, 1, 0, 40, 50), _ => 2));
        Assert.Equal("good", v.Verdict);
        Assert.All(v.Rows, r => Assert.Equal("same", r.Direction));
        Assert.Equal((7, 7, 20), (v.DaysNow, v.DaysBefore, v.Stored));
        Assert.Equal(new DateOnly(2026, 12, 16), v.From);
        Assert.Equal(7, Row(v, "logon").Daily.Count);
    }

    [Fact]
    public void Slower_logons_and_fewer_crashes_are_told_apart()
    {
        var v = Compare(Days(14, i => new(100, i <= 7 ? 40 : 30, 0, 0), i => i <= 7 ? 1 : 6));
        Assert.Equal(("worse", "warn", 40.0, 30.0), Row(v, "logon") is var l ? (l.Direction, l.State, l.Now, l.Before) : default);
        Assert.Equal(("better", "good"), Row(v, "faults") is var f ? (f.Direction, f.State) : default);
        Assert.Equal("warn", v.Verdict);
    }

    [Fact]
    public void Quiet_days_do_not_look_better()
    {
        // a quarter of the logons and a quarter of the failures: nothing changed but the number of people
        var v = Compare(Days(14, i => i <= 7 ? new(50, 30, 2, 0) : new(200, 30, 8, 0)));
        Assert.Equal("same", Row(v, "failures").Direction);
        Assert.Equal(("less", "none"), Row(v, "logons") is var r ? (r.Direction, r.State) : default);
        Assert.Equal("good", v.Verdict);
    }

    [Fact]
    public void Without_an_earlier_period_there_is_no_comparison()
    {
        var v = Compare(Days(8, _ => new(100, 30, 1, 0)));
        Assert.Equal("unknown", Row(v, "logon").Direction);
        Assert.Null(Row(v, "logon").Before);
        Assert.Null(Row(v, "faults").Now);   // SSS has not counted any yet
        Assert.Empty(v.Movers);
    }

    [Fact]
    public void Days_the_monitor_had_partly_deleted_are_left_out()
    {
        var days = Days(14, i => new(i <= 7 ? 100 : 2, 30, 0, 0)).Select(d => d.Date < Today.AddDays(-7) ? d with { Sure = false } : d);
        Assert.Equal("unknown", Row(Compare(days), "logons").Direction);
    }

    [Fact]
    public void Without_an_earlier_period_only_limits_are_rated()
    {
        // failures have a limit of their own, crashes do not: nothing is called fine that was not compared
        var v = Compare(Days(8, _ => new(100, 30, 3, 0), _ => 4));
        Assert.Equal(("good", "none"), (Row(v, "failures").State, Row(v, "faults").State));
        Assert.Equal("warn", Row(Compare(Days(8, _ => new(100, 30, 5, 0))), "failures").State);
        Assert.Equal("none", Row(TrendService.Compare(Days(8, _ => new(100, 30, 50, 0)), 7, Today, new QualityThresholds(), 0), "failures").State);
        // failures that kept nobody out are none, and that is known
        Assert.Equal(0.0, Row(Compare(Days(8, _ => new(100, 30, 3, 0)).Select(d => d with { Total = d.Total! with { Blocked = 0 } })), "failures").Now);
    }

    [Fact]
    public void A_machine_that_fails_far_more_often_is_named_although_the_site_is_fine()
    {
        var days = Days(7, _ => new(200, 30, 2, 0)).Select(d => d with { Shared = new(StringComparer.OrdinalIgnoreCase) { ["rds-01"] = new(190, 30, Blocked: 1), ["vdi-09"] = new(4, 30, Blocked: 1), ["vdi-10"] = new(1, 30, Blocked: 0) }, Causes = new() { ["Code 4"] = 2 } });
        var v = Compare(days);
        Assert.Equal("good", Row(v, "failures").State);
        Assert.Equal(("vdi-09", 7, 28, 25.0), Assert.Single(v.Spots!) is var s ? (s.Machine, s.Failures, s.Logons, s.Rate) : default);
        Assert.Equal(("Code 4", 14), Assert.Single(v.Causes!) is var c ? (c.Name, c.Count) : default);
    }

    // four sessions a day; failures of the day before today at noon
    private static readonly DateTimeOffset Noon = Now.AddDays(-1);
    private static ConnectionRecord Connected(string key, double minutes) => new(key, Noon.AddMinutes(minutes), null, null, null, null, null, null, null);

    private async Task<TrendDay> ReadAsync(Fake m)
    {
        await Service(m, new Clock(Now)).ReadNextDayAsync(default);
        return System.Text.Json.JsonSerializer.Deserialize<TrendDay>(File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-22.json")), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public async Task Only_failures_that_kept_the_user_out_count()
    {
        var m = new Fake();
        Fill(m, 1);
        m.Sessions.Add(Session(Noon.AddDays(-9), 6, "rds-01", "DG", hours: 24 * 9.5));
        m.Sessions.Add(Session(Noon.AddDays(-9), 5, "rds-01", "DG", hours: 24 * 9.5));
        string Key(long user) => m.Sessions.Last(s => s.UserId == user).SessionKey;
        FaultRecord Failed(long user, int code, string machine = "m1") => new($"Code {code}", machine, Noon, Key(user), null, null, code);
        m.Failures = [Failed(1, 4), Failed(2, 7), Failed(3, 7), Failed(4, 9), Failed(5, 4), Failed(6, 4), Failed(9, 4, "m2")];
        m.Connections = [Connected(Key(2), -1), Connected(Key(3), -1), Connected(Key(3), 6), Connected(Key(5), 14), Connected(Key(6), 16), Connected("other", 1)];
        // user 1: never; 2: only the connection that broke off; 3: again in the same session; 4: maintenance; 5: back in an old session after 14 minutes; 6: too late; 9: never, own PC
        var d = await ReadAsync(m);
        Assert.Equal((7, 4), (d.Total!.Failures, d.Total.Blocked));
        Assert.Equal(3, d.Shared!["rds-01"].Blocked);
        Assert.Equal(1, d.Shared["pc-01"].Blocked);
        Assert.Equal(new Dictionary<string, int> { ["Code 4"] = 3, ["Code 7"] = 1 }, d.Causes);
        Assert.Equal(1, d.Users!["S-1-5-21-1-1-1-2"].Causes!["Code 7"]);
        Assert.Null(d.Users["S-1-5-21-1-1-1-3"].Causes);
        Assert.Equal(1, d.Users["S-1-5-21-1-1-1-3"].Failures);
    }

    [Fact]
    public async Task Without_connections_a_new_session_with_a_logon_counts()
    {
        var m = new Fake { Connections = null };
        Fill(m, 1);
        m.Sessions.Add(Session(Noon.AddMinutes(5), 1, "rds-01", "DG"));
        m.Failures = [new("x", "m1", Noon, m.Sessions[0].SessionKey, 1, null, 4), new("x", "m1", Noon, m.Sessions[1].SessionKey, 2, null, 4)];
        Assert.Equal((2, 1), await ReadAsync(m) is var d ? (d.Total!.Failures, d.Total.Blocked) : default);
    }

    [Fact]
    public async Task Sessions_that_could_not_be_read_leave_the_outcome_unknown()
    {
        var m = new Fake { SessionsByKeyBroken = true };
        Fill(m, 1);
        m.Sessions.Add(Session(Noon.AddDays(-9), 5, "rds-01", "DG", hours: 24 * 9.5));
        m.Failures = [new("x", "m1", Noon, m.Sessions[^1].SessionKey, 5, null, 4)];
        m.Connections = [Connected(m.Sessions[^1].SessionKey, 2)];
        var d = await ReadAsync(m);
        Assert.Equal((1, null, false), (d.Total!.Failures, d.Total.Blocked, d.Final));
        var s = Service(m, new Clock(Now));
        await s.ReadNextDayAsync(default);
        Assert.Equal((1, true), (s.View(7).Pending, s.View(7).Stuck));
        m.SessionsByKeyBroken = false;
        Assert.Equal((1, 0), await ReadAsync(m) is var e ? (e.Total!.Failures, e.Total.Blocked) : default);
    }

    [Fact]
    public async Task Days_kept_by_the_version_before_are_read_again()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "trend")).FullName;
        File.WriteAllText(Path.Combine(folder, "2026-12-22.json"), """{"date":"2026-12-22","final":true,"tries":3,"sure":true,"machines":2,"minPeople":1,"total":{"logons":5,"failures":2,"people":5},"users":{},"faultHours":[1,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0]}""");
        var m = new Fake();
        Fill(m, 1);
        m.Failures = [new("x", "m1", Noon, m.Sessions[0].SessionKey, null, null, 4)];
        var s = Service(m, new Clock(Now));
        Assert.Equal((1, false), (s.View(7).Pending, s.View(7).Stuck));   // and until then the page says so
        await s.ReadNextDayAsync(default);
        Assert.Equal(0, s.View(7).Pending);
        var d = await ReadAsync(m);
        Assert.Equal((1, 1), (d.Total!.Blocked, d.Faults));
    }

    [Fact]
    public void The_causes_have_the_same_words_on_the_page_and_in_messages()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src"))) root = Path.GetDirectoryName(root)!;
        foreach (var (lang, german) in new[] { ("en", false), ("de", true) })
        {
            var texts = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(root, "src", "Sss.Web", "wwwroot", "i18n", lang + ".json")))!;
            Assert.All(FailureCause.Codes, c => Assert.Equal(texts[$"cause_{c}"], FailureCause.Text($"Code {c}", german)));
        }
        Assert.Equal("Session limit reached", FailureCause.Text("Session limit reached", true));
        Assert.Equal("Code 77", FailureCause.Text("Code 77", true));
    }

    [Fact]
    public void The_machine_that_changed_is_named()
    {
        var days = Days(14, _ => new(100, 30, 0, 0)).Select((d, i) => d with { Shared = new(StringComparer.OrdinalIgnoreCase) { ["rds-01"] = new(20, i < 7 ? 60 : 30, 0, 0, People: 5), ["rds-02"] = new(20, 30, 0, i < 7 ? 0 : 240, People: 5) } });
        var m = Compare(days).Movers;
        Assert.Equal(("logon", "rds-01", false), (m[0].Kind, m[0].Machine, m[0].Better));
        Assert.Equal(("away", "rds-02", true, 4.0), (m[1].Kind, m[1].Machine, m[1].Better, m[1].Before));
        Assert.Equal(2, m.Count);
    }

    [Fact]
    public void Demo_has_all_areas_in_every_period()
    {
        foreach (var n in TrendService.Periods)
        {
            var v = Compare(TrendService.DemoDays(Today), n);
            Assert.All(v.Rows, r => Assert.NotNull(r.Before));
            Assert.NotEmpty(v.Causes!);
        }
        Assert.NotEmpty(Compare(TrendService.DemoDays(Today), 30).Movers);
        Assert.Equal("vdi-02.demo.local", Assert.Single(Compare(TrendService.DemoDays(Today), 30).Spots!).Machine);
    }

    [Fact]
    public void The_list_of_users_has_the_most_affected_first_and_says_how_many_there_are()
    {
        // users 1 to 60: user n had a failure on the last n / 5 + 2 days
        var days = Days(30, _ => new(100, 30, 1, 0)).Select((d, i) => d with { Users = Enumerable.Range(1, 60).Where(u => i < u / 5 + 2).ToDictionary(u => $"S-{u}", u => new TrendUser($"user{u}", 1, 20, 1, new() { ["Code 4"] = 1 })) }).ToList();
        var month = Compare(days, 30);
        Assert.Equal((50, 60), (month.People!.Count, month.PeopleTotal));
        Assert.Equal(("user60", 14, "Code 4"), (month.People[0].Name, month.People[0].Days, month.People[0].Cause));
        Assert.Equal(7, Compare(days).People![0].Days);
    }

    [Fact]
    public void The_day_of_the_first_comparison_is_the_day_it_works()
    {
        var days = Days(89, _ => new(100, 30, 1, 0));
        var from = Compare(days, 90).CompareFrom!.Value;
        Assert.Equal(new DateOnly(2027, 1, 17), from);
        TrendView At(DateOnly day) => TrendService.Compare(days.Concat(Enumerable.Range(0, day.DayNumber - Today.DayNumber).Select(i => days[0] with { Date = Today.AddDays(i) })), 90, day, new QualityThresholds());
        Assert.Equal("unknown", Row(At(from.AddDays(-1)), "logon").Direction);
        Assert.Equal(("same", (DateOnly?)null), At(from) is var v ? (Row(v, "logon").Direction, v.CompareFrom) : default);
        Assert.Null(Compare(days, 30).CompareFrom);
    }

    [Fact]
    public void A_group_with_one_machine_is_not_named_twice()
    {
        var days = Days(14, _ => new(100, 30, 0, 0)).Select((d, i) => d with
        {
            Shared = new(StringComparer.OrdinalIgnoreCase) { ["rds-01"] = new(20, i < 7 ? 60 : 30, 0, 0) },
            Groups = new(StringComparer.OrdinalIgnoreCase) { ["Single"] = new(20, i < 7 ? 60 : 30, 0, 0) },
        });
        Assert.Equal("rds-01", Assert.Single(Compare(days).Movers).Machine);
    }

    /// <summary>Answers like a real Monitor: pages, filters by the time and by the keys, and upper case GUIDs in one table only.</summary>
    private sealed class Farm : HttpMessageHandler
    {
        public bool ConnectionsBroken;
        private static string Id(int n) => $"0000000a-0000-0000-0000-{n:000000000000}";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var set = request.RequestUri!.AbsolutePath.Split('/')[^1];
            var q = Uri.UnescapeDataString(request.RequestUri.Query);
            static string Type(string n, params string[] p) => $"<EntityType Name=\"{n}\">{string.Concat(p.Select(x => $"<Property Name=\"{x}\" Type=\"Edm.String\"/>"))}</EntityType>";
            string Row(int n, string start) => $$$"""{"SessionKey":"{{{Id(n)}}}","SessionType":0,"StartDate":"{{{start}}}","EndDate":"2026-12-22T18:00:00Z","LogOnDuration":20000,"UserId":{{{n}}},"MachineId":"m1","Machine":{"DnsName":"rds-01.demo.local","DesktopGroup":{"Name":"DG"} } }""";
            string Rows(params string[] r) => $$"""{"value":[{{string.Join(',', r)}}]}""";
            if (set == "Connections" && ConnectionsBroken) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
            var body = set switch
            {
                "$metadata" => $"<edmx:Edmx Version=\"4.0\" xmlns:edmx=\"http://docs.oasis-open.org/odata/ns/edmx\"><edmx:DataServices><Schema Namespace=\"M\" xmlns=\"http://docs.oasis-open.org/odata/ns/edm\">{Type("ConnectionFailureLog", "Id", "FailureDate", "ConnectionFailureEnumValue", "UserId", "SessionKey", "MachineId")}{Type("Connection", "SessionKey", "EstablishmentDate", "ClientName")}</Schema></edmx:DataServices></edmx:Edmx>",
                "Machines" => Rows("""{"Id":"m1","DnsName":"rds-01.demo.local","CurrentRegistrationState":1,"CurrentPowerState":3,"LifecycleState":0,"DesktopGroup":{"Name":"DG"}}"""),
                "Users" => Rows("""{"Id":1,"UserName":"anna","Domain":"DEMO","Sid":"S-1-5-21-1-1-1-1"}""", """{"Id":2,"UserName":"ben","Domain":"DEMO","Sid":"S-1-5-21-1-1-1-2"}"""),
                "ConnectionFailureLogs" when q.Contains("ge 2026-12-22") => Rows(Enumerable.Range(1, 2).Select(n => $$"""{"Id":{{n}},"SessionKey":"{{Id(n)}}","UserId":{{n}},"MachineId":"m1","FailureDate":"2026-12-22T09:00:00.123Z","ConnectionFailureEnumValue":4}""").ToArray()),
                "Sessions" when q.Contains("StartDate ge 2026-12-22") => Rows(Row(1, "2026-12-22T08:57:00Z"), Row(2, "2026-12-22T08:57:00Z")),
                "Sessions" when q.Contains("SessionKey eq") => Rows(Row(2, "2026-12-20T07:00:00Z").Replace(Id(2), Id(77))),
                "Connections" when q.Contains("ge 2026-12-21T23:56:00Z and EstablishmentDate lt 2026-12-23T00:15:00Z") => Rows($$"""{"SessionKey":"{{Id(77).ToUpperInvariant()}}","EstablishmentDate":"2026-12-22T09:03:00Z","ClientName":"PC"}"""),
                _ => Rows(),
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task The_outcome_of_failures_is_read_from_a_real_monitor_answer()
    {
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        var farm = new Farm { ConnectionsBroken = true };
        var client = new ODataMonitorClient(new HttpClient(farm) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);
        var clock = new Clock(Now);
        var s = new TrendService(new SssOptions(), client, null, _dir, clock, NullLogger<TrendService>.Instance);
        await s.ReadNextDayAsync(default);
        Assert.Equal((1, true), (s.View(7).Pending, s.View(7).Stuck));
        farm.ConnectionsBroken = false;
        clock.Now = Now.AddHours(1);
        await s.ReadNextDayAsync(default);
        Assert.Equal((0, false, 2, 1), s.View(7) is var v ? (v.Pending, v.Stuck, v.Failures, v.Blocked) : default);
        var text = File.ReadAllText(Path.Combine(_dir, "trend", "2026-12-22.json"));
        Assert.DoesNotMatch("S-1-5-21-1-1-1-2\":[^}]*\"causes\"", text);   // got in after three minutes
        Assert.Matches("S-1-5-21-1-1-1-1\":.{0,90}\"causes\"", text);
    }

    // ---- the queries

    private sealed class Http(List<string> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            seen.Add(path.Split('/')[^1] + query);
            static string Type(string n, params string[] p) => $"<EntityType Name=\"{n}\">{string.Concat(p.Select(x => $"<Property Name=\"{x}\" Type=\"Edm.String\"/>"))}</EntityType>";
            var body = path.EndsWith("$metadata")
                ? $"<edmx:Edmx Version=\"4.0\" xmlns:edmx=\"http://docs.oasis-open.org/odata/ns/edmx\"><edmx:DataServices><Schema Namespace=\"M\" xmlns=\"http://docs.oasis-open.org/odata/ns/edm\">{Type("ConnectionFailureLog", "Id", "FailureDate")}{Type("Connection", "SessionKey", "EstablishmentDate")}{Type("MachineFailureLog", "Id", "FailureStartDate", "FailureEndDate")}{Type("ResourceUtilizationSummary", "Id", "AvgPercentCpu")}</Schema></edmx:DataServices></edmx:Edmx>"
                : path.EndsWith("ResourceUtilizationSummary") ? """{"value":[{"MachineId":"m1","AvgPercentCpu":12.5,"AvgUsedMemory":4,"AvgTotalMemory":16,"SummaryDate":"2026-12-22T00:00:00Z"}]}""" : """{"value":[]}""";
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Each_day_is_asked_for_on_its_own()
    {
        var seen = new List<string>();
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        IMonitorClient c = new ODataMonitorClient(new HttpClient(new Http(seen)) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);
        DateTimeOffset from = new(2026, 12, 21, 23, 0, 0, TimeSpan.Zero), to = from.AddDays(1);
        Assert.Empty(await c.GetSessionsStartedAsync(from, to, default));
        Assert.Empty((await c.GetFailuresBetweenAsync(from, to, default))!);
        Assert.Empty((await c.GetMachineOutagesBetweenAsync(from, to, default))!);
        Assert.Empty((await c.GetConnectionsBetweenAsync(from, to, default))!);
        Assert.Contains(seen, q => q.StartsWith("Connections") && q.Contains("EstablishmentDate ge 2026-12-21T23:00:00Z and EstablishmentDate lt 2026-12-22T23:00:00Z"));
        Assert.Equal((12.5, 25.0), Assert.Single((await c.GetDailyUsageAsync(new(2026, 12, 22), default))!) is var u ? (u.Cpu, u.Memory) : default);
        Assert.Contains(seen, q => q.StartsWith("Sessions") && q.Contains("StartDate ge 2026-12-21T23:00:00Z and StartDate lt 2026-12-22T23:00:00Z"));
        Assert.Contains(seen, q => q.Contains("FailureDate ge 2026-12-21T23:00:00Z and FailureDate lt 2026-12-22T23:00:00Z"));
        Assert.Contains(seen, q => q.Contains("FailureStartDate lt 2026-12-22T23:00:00Z and (FailureEndDate ge 2026-12-21T23:00:00Z or FailureEndDate eq null)"));
        Assert.Contains(seen, q => q.Contains("SummaryDate ge 2026-12-22T00:00:00Z and SummaryDate lt 2026-12-23T00:00:00Z and Granularity eq 1440"));
    }
}
