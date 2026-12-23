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
        public bool FailuresBroken;
        public List<string> Broken = [];
        public IReadOnlyCollection<string> Failing => Broken;
        public Task<IReadOnlyList<MonitorSession>> GetRecentAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<MonitorSession>>(Sessions.Where(s => s.Start >= since).ToList());
        public Task<IReadOnlyList<FaultRecord>> GetFaultsAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<FaultRecord>>(Faults.Where(f => f.At >= since).ToList());
        public Task<IReadOnlyList<FaultRecord>?> GetFailuresBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) => FailuresBroken ? throw new ProviderUnavailableException("x") : Task.FromResult<IReadOnlyList<FaultRecord>?>([]);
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

    private static List<TrendDay> Days(int n, Func<int, TrendStat> stat, Func<int, int>? faults = null) => Enumerable.Range(1, n).Select(i => new TrendDay(Today.AddDays(-i), true, 1, true, 10, stat(i),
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
        }
        Assert.NotEmpty(Compare(TrendService.DemoDays(Today), 30).Movers);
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
                ? $"<edmx:Edmx Version=\"4.0\" xmlns:edmx=\"http://docs.oasis-open.org/odata/ns/edmx\"><edmx:DataServices><Schema Namespace=\"M\" xmlns=\"http://docs.oasis-open.org/odata/ns/edm\">{Type("ConnectionFailureLog", "Id", "FailureDate")}{Type("MachineFailureLog", "Id", "FailureStartDate", "FailureEndDate")}{Type("ResourceUtilizationSummary", "Id", "AvgPercentCpu")}</Schema></edmx:DataServices></edmx:Edmx>"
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
        Assert.Equal((12.5, 25.0), Assert.Single((await c.GetDailyUsageAsync(new(2026, 12, 22), default))!) is var u ? (u.Cpu, u.Memory) : default);
        Assert.Contains(seen, q => q.StartsWith("Sessions") && q.Contains("StartDate ge 2026-12-21T23:00:00Z and StartDate lt 2026-12-22T23:00:00Z"));
        Assert.Contains(seen, q => q.Contains("FailureDate ge 2026-12-21T23:00:00Z and FailureDate lt 2026-12-22T23:00:00Z"));
        Assert.Contains(seen, q => q.Contains("FailureStartDate lt 2026-12-22T23:00:00Z and (FailureEndDate ge 2026-12-21T23:00:00Z or FailureEndDate eq null)"));
        Assert.Contains(seen, q => q.Contains("SummaryDate ge 2026-12-22T00:00:00Z and SummaryDate lt 2026-12-23T00:00:00Z and Granularity eq 1440"));
    }
}
