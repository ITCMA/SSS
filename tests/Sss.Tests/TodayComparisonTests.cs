using Sss.Web.Citrix;
using Sss.Web.Services;

namespace Sss.Tests;

/// <summary>"What is different today than usual?": like is compared with like, and nothing is claimed without enough data.</summary>
public class TodayComparisonTests
{
    // a Wednesday, 12:00; the working days before are Tuesday, Monday, Friday and Thursday
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly int[] Workdays = [1, 2, 5, 6];
    private static readonly Dictionary<string, string> Names = new() { ["m1"] = "vda-01.demo.local" };

    private static MonitorSession Logon(int daysAgo, int seconds, string machine = "vda-01", string group = "DG", int hour = 9) =>
        new(Guid.NewGuid().ToString(), machine, group, true, Now.Date.AddDays(-daysAgo).AddHours(hour) is var d ? new DateTimeOffset(d, TimeSpan.Zero) : null, null, seconds, "PC", null, null);

    private static IEnumerable<MonitorSession> Week(int perDay = 8, int seconds = 30, string machine = "vda-01", string group = "DG") =>
        Workdays.SelectMany(d => Enumerable.Range(0, perDay).Select(_ => Logon(d, seconds, machine, group)));

    private static FaultRecord Record(int daysAgo, string name = "app.exe", string? machine = null, int hour = 9) => new(name, machine, new DateTimeOffset(Now.Date.AddDays(-daysAgo).AddHours(hour), TimeSpan.Zero));

    private static TodayView Compare(IEnumerable<MonitorSession> s, IReadOnlyList<FaultRecord>? faults = null, IReadOnlyList<FaultRecord>? failures = null, DateTimeOffset? now = null, TimeZoneInfo? zone = null, IReadOnlyDictionary<DateOnly, int?[]>? hours = null) =>
        TodayComparison.Compare(s.ToList(), faults, failures, Names, now ?? Now, zone ?? TimeZoneInfo.Utc, hours);

    private static IEnumerable<MonitorSession> Today(int n, int seconds, string machine = "vda-01", string group = "DG") => Enumerable.Range(0, n).Select(_ => Logon(0, seconds, machine, group));

    [Fact]
    public void A_normal_day_has_no_difference()
    {
        var t = Compare(Week().Concat(Today(8, 32)));
        Assert.Empty(t.Changes);
        Assert.Equal((4, 8), (t.Days, t.Logons));
        Assert.Equal(["logonTime", "logons"], t.Checked);
    }

    [Fact]
    public void Slower_logons_everywhere_name_no_machine()
    {
        var c = Assert.Single(Compare(Week(4).Concat(Week(4, machine: "vda-02")).Concat(Today(4, 45)).Concat(Today(4, 45, "vda-02"))).Changes);
        Assert.Equal(("logonTime", "warn", 45, 30, null, null), (c.Kind, c.Severity, c.Now, c.Usual, c.Machine, c.Group));
    }

    [Fact]
    public void The_machine_that_makes_the_difference_is_named()
    {
        var c = Assert.Single(Compare(Week(4).Concat(Week(4, machine: "vda-02")).Concat(Today(5, 90)).Concat(Today(3, 30, "vda-02"))).Changes);
        Assert.Equal("vda-01", c.Machine);
    }

    [Fact]
    public void One_slow_group_is_found_although_the_whole_looks_normal()
    {
        var c = Assert.Single(Compare(Week(20).Concat(Week(5, machine: "vda-09", group: "CAD")).Concat(Today(20, 30)).Concat(Today(5, 80, "vda-09", "CAD"))).Changes);
        Assert.Equal(("CAD", 80, 30), (c.Group, c.Now, c.Usual));
    }

    [Fact]
    public void One_very_long_logon_does_not_decide() => Assert.Empty(Compare(Week().Concat(Today(7, 30)).Append(Logon(0, 900))).Changes);

    [Fact]
    public void Only_the_same_time_of_day_counts()
    {
        // the evenings before had many more logons; at noon today is normal
        var evenings = Workdays.SelectMany(d => Enumerable.Range(0, 40).Select(_ => Logon(d, 90, hour: 18)));
        Assert.Empty(Compare(Week().Concat(evenings).Concat(Today(8, 30))).Changes);
    }

    [Fact]
    public void Working_days_are_not_compared_with_the_weekend()
    {
        var weekend = new[] { 3, 4 }.SelectMany(d => Enumerable.Range(0, 8).Select(_ => Logon(d, 5)));
        Assert.Equal(4, Compare(Week().Concat(weekend).Concat(Today(8, 30))).Days);
        // a Sunday has only one weekend day before it within the week
        var sunday = Compare(Week().Concat(weekend), now: new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        Assert.Equal(1, sunday.Days);
        Assert.Empty(sunday.Checked);
    }

    [Fact]
    public void Fewer_logons_than_usual_are_noticed_and_few_logons_say_nothing_about_the_time()
    {
        var t = Compare(Week(20).Concat(Today(4, 200)));
        var c = Assert.Single(t.Changes);
        Assert.Equal(("logons", "info", 4, 20), (c.Kind, c.Severity, c.Now, c.Usual));
        Assert.DoesNotContain("logonTime", t.Checked);
    }

    [Fact]
    public void More_crashes_name_the_application_and_the_machine()
    {
        var faults = Enumerable.Range(0, 5).Select(_ => Record(0, "outlook.exe", "m1")).Append(Record(0, "excel.exe", "m2")).Append(Record(6)).ToList();
        var c = Assert.Single(Compare(Week().Concat(Today(8, 30)), faults).Changes);
        Assert.Equal(("faults", 6, 0, "outlook.exe", "vda-01.demo.local"), (c.Kind, c.Now, c.Usual, c.Name, c.Machine));
    }

    [Fact]
    public void Crashes_the_monitor_has_deleted_are_not_taken_for_quiet_days()
    {
        // the Monitor keeps crashes for a day by default: only today's and yesterday's are left, and "usually 0" would be wrong
        var faults = Enumerable.Range(0, 6).Select(_ => Record(0)).Concat(Enumerable.Range(0, 6).Select(_ => Record(1))).ToList();
        var logons = Week().Concat(Today(8, 30)).ToList();
        var t = Compare(logons, faults);
        Assert.Empty(t.Changes);
        Assert.DoesNotContain("faults", t.Checked);
        // what SSS counted itself fills the gap: six crashes until noon are normal here, against none they are not
        Dictionary<DateOnly, int?[]> Hours(int at9) => new[] { 1, 2 }.ToDictionary(d => DateOnly.FromDateTime(Now.Date.AddDays(-d)), _ => Enumerable.Range(0, 24).Select(h => (int?)(h == 9 ? at9 : h == 20 ? 50 : 0)).ToArray());
        t = Compare(logons, faults, hours: Hours(6));
        Assert.Empty(t.Changes);
        Assert.Contains("faults", t.Checked);
        Assert.Equal(("faults", 6, 0), Assert.Single(Compare(logons, faults, hours: Hours(0)).Changes) is var c ? (c.Kind, c.Now, c.Usual) : default);
        // an hour SSS did not see makes the day unusable
        var gap = Hours(0);
        foreach (var h in gap.Values) h[3] = null;
        Assert.DoesNotContain("faults", Compare(logons, faults, hours: gap).Checked);
    }

    [Fact]
    public void Without_an_answer_or_without_records_nothing_is_claimed_about_crashes_and_failures()
    {
        Assert.Equal(["logonTime", "logons"], Compare(Week().Concat(Today(8, 30)), null, []).Checked);
        Assert.Contains("failures", Compare(Week().Concat(Today(8, 30)), null, [Record(1)]).Checked);
    }

    [Fact]
    public void A_list_that_was_cut_off_is_not_taken_for_quiet_days()
    {
        // 100 records are a full page: Monday is the oldest day in it and may be incomplete, so only Tuesday is left and that is too little
        var failures = Enumerable.Range(0, 60).Select(_ => Record(0, "x")).Concat(Enumerable.Range(0, 30).Select(_ => Record(1, "x"))).Concat(Enumerable.Range(0, 10).Select(_ => Record(2, "x"))).ToList();
        var t = Compare(Week().Concat(Today(8, 30)), null, failures);
        Assert.DoesNotContain("failures", t.Checked);
        Assert.Empty(t.Changes);
    }

    [Fact]
    public void The_day_begins_at_midnight_of_the_server()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
        // 23:00 UTC yesterday is already 01:00 today there
        var night = Enumerable.Range(0, 6).Select(_ => Logon(1, 30, hour: 23));
        Assert.Equal(6, Compare(Week().Concat(night), zone: zone).Logons);
    }

    [Fact]
    public void Nothing_at_all_gives_an_empty_comparison()
    {
        var t = Compare([], [], []);
        Assert.Equal((0, 0, 0, 0), (t.Changes.Count, t.Days, t.Logons, t.Checked.Count));
    }
}
