using Sss.Web.Citrix;

namespace Sss.Web.Services;

/// <summary>One thing that is different today. Kind: "logonTime" (seconds), "logons", "faults" or "failures" (counts). Severity: "warn", "info" or "good".
/// Machine or Group is set when the difference comes mainly from there; Name is the application or reason behind most of the records.</summary>
public sealed record TodayChange(string Kind, string Severity, int Now, int Usual, string? Machine = null, string? Group = null, string? Name = null);

/// <summary>What is different today. Days = the number of earlier days compared with; Checked = the kinds for which there was enough to compare.</summary>
public sealed record TodayView(IReadOnlyList<TodayChange> Changes, int Days, int Logons, IReadOnlyList<string> Checked);

/// <summary>Compares today with the days before, always up to the same time of day, and working days only with working days. It works on what the Monitor delivered for
/// the last 7 days; nothing is stored. Medians are used, so one very long logon or one holiday does not decide the result.</summary>
public static class TodayComparison
{
    /// <summary>With fewer logons today (or in a group or on a machine) the logon time says nothing.</summary>
    public const int MinLogons = 5, MinUsualLogons = 10, MinDays = 2;
    private const int MinOnMachine = 3;

    public static TodayView Compare(IReadOnlyList<MonitorSession> sessions, IReadOnlyList<FaultRecord>? faults, IReadOnlyList<FaultRecord>? failures,
        IReadOnlyDictionary<string, string> machineNames, DateTimeOffset now, TimeZoneInfo zone, IReadOnlyDictionary<DateOnly, int?[]>? faultHours = null)
    {
        var changes = new List<TodayChange>();
        var check = new List<string>();
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var started = sessions.Where(s => s.Start is not null && s.Start <= now).ToList();
        var logonDays = Days(started.Select(s => s.Start!.Value).ToList(), local, zone);

        // how long the logons take
        var timed = started.Where(s => s.LogonSeconds is > 0).ToList();
        var today = timed.Where(s => DayOf(s.Start!.Value, zone) == local.Date).ToList();
        var before = timed.Where(s => logonDays.Contains(DayOf(s.Start!.Value, zone)) && SameTime(s.Start!.Value, local, zone)).ToList();
        if (logonDays.Count >= MinDays && today.Count >= MinLogons && before.Count >= MinUsualLogons)
        {
            check.Add("logonTime");
            if (Slower(today, before) is { } all) changes.Add(Locate(all, today, before));
            else
            {
                // the whole can hide one delivery group
                changes.AddRange(today.Where(s => s.DesktopGroup is not null).GroupBy(s => s.DesktopGroup!)
                    .Select(g => (Name: g.Key, Now: g.ToList(), Then: before.Where(s => s.DesktopGroup == g.Key).ToList()))
                    .Where(g => g.Now.Count >= MinLogons && g.Then.Count >= MinUsualLogons)
                    .Select(g => Slower(g.Now, g.Then) is { Severity: "warn" } c ? c with { Group = g.Name } : null)
                    .OfType<TodayChange>().OrderByDescending(c => (double)c.Now / c.Usual).Take(2));
                if (changes.Count == 0 && Faster(today, before) is { } better) changes.Add(better);
            }
        }

        // how many log on
        var logons = started.Count(s => DayOf(s.Start!.Value, zone) == local.Date);
        if (logonDays.Count >= MinDays)
        {
            var usual = Usual(started.Select(s => s.Start!.Value), logonDays, local, zone);
            if (usual >= MinLogons)
            {
                check.Add("logons");
                if (Math.Abs(logons - usual) >= Math.Max(5, 2 * Math.Sqrt(usual)) && Math.Abs(logons - usual) >= 0.3 * usual) changes.Add(new("logons", "info", logons, usual));
            }
        }

        // more crashes or failures than usual (null = the Monitor did not answer, empty = none in a week or not recorded by this site: then nothing is said about them)
        foreach (var (kind, list) in new[] { ("faults", faults), ("failures", failures) })
        {
            if (list is null) continue;
            var dated = list.Where(r => r.At is not null && r.At <= now).ToList();
            if (kind == "faults")
            {
                // The Monitor deletes crashes after a day by default. A day counts only when it certainly has them all: after the oldest record still there, or counted by SSS itself.
                var oldest = dated.Count > 0 ? DayOf(dated.Min(r => r.At!.Value), zone) : local.Date;
                var counts = logonDays.Select(d => d > oldest && d >= CompleteFrom(dated.Select(r => r.At!.Value).ToList(), zone)
                    ? dated.Count(r => DayOf(r.At!.Value, zone) == d && SameTime(r.At!.Value, local, zone))
                    : faultHours?.GetValueOrDefault(DateOnly.FromDateTime(d)) is { } h && h.Take(local.Hour + 1).Count(x => x is null) == 0 ? h.Take(local.Hour + 1).Sum() : null).OfType<int>().ToList();
                if (counts.Count >= MinDays) More(kind, dated, Median(counts));
                continue;
            }
            if (list.Count == 0) continue;
            // a day without a record counts as 0, so the days are those of the logons; only a list that was cut off has fewer
            var days = logonDays.Where(d => d >= CompleteFrom(dated.Select(r => r.At!.Value).ToList(), zone)).ToList();
            if (days.Count < MinDays) continue;
            More(kind, dated, Usual(dated.Select(r => r.At!.Value), days, local, zone));
        }
        return new TodayView(changes.OrderBy(c => c.Severity switch { "warn" => 0, "info" => 1, _ => 2 }).ToList(), logonDays.Count, logons, check);

        void More(string kind, List<FaultRecord> dated, int usual)
        {
            check.Add(kind);
            var nowRows = dated.Where(r => DayOf(r.At!.Value, zone) == local.Date).ToList();
            if (nowRows.Count - usual < 3 || nowRows.Count < 2 * usual) return;
            var name = nowRows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count())!;
            var machine = nowRows.Where(r => r.MachineId is not null).GroupBy(r => r.MachineId!, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count());
            changes.Add(new(kind, "warn", nowRows.Count, usual, machine is not null && machine.Count() * 3 >= nowRows.Count * 2 ? machineNames.GetValueOrDefault(machine.Key) : null, null,
                name.Count() * 2 > nowRows.Count ? name.First().Name : null));
        }
    }

    private static DateTime DayOf(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).Date;
    private static bool SameTime(DateTimeOffset at, DateTimeOffset local, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).TimeOfDay <= local.TimeOfDay;
    private static bool Weekend(DateTime d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    /// <summary>The Monitor delivers the newest rows first, in pages of 100. A list that ends exactly with a page may have been cut off, then its oldest day is not complete.</summary>
    private static DateTime CompleteFrom(IReadOnlyList<DateTimeOffset> times, TimeZoneInfo zone) =>
        times.Count >= 100 && times.Count % 100 == 0 ? DayOf(times.Min(), zone).AddDays(1) : DateTime.MinValue;

    /// <summary>The earlier days that can be compared with: complete, of the same kind (working day or weekend) and with at least one logon.</summary>
    private static List<DateTime> Days(IReadOnlyList<DateTimeOffset> times, DateTimeOffset local, TimeZoneInfo zone)
    {
        var from = CompleteFrom(times, zone);
        var seen = times.Select(t => DayOf(t, zone)).ToHashSet();
        return Enumerable.Range(1, 6).Select(i => local.Date.AddDays(-i)).Where(d => d >= from && Weekend(d) == Weekend(local.Date) && seen.Contains(d)).ToList();
    }

    private static int Usual(IEnumerable<DateTimeOffset> times, IReadOnlyList<DateTime> days, DateTimeOffset local, TimeZoneInfo zone)
    {
        var count = times.Where(t => SameTime(t, local, zone)).GroupBy(t => DayOf(t, zone)).ToDictionary(g => g.Key, g => g.Count());
        return Median(days.Select(d => count.GetValueOrDefault(d)));
    }

    private static int Median(IEnumerable<int> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? 0 : v.Length % 2 == 1 ? v[v.Length / 2] : (int)Math.Round((v[v.Length / 2 - 1] + v[v.Length / 2]) / 2.0, MidpointRounding.AwayFromZero);
    }

    private static int Typical(IEnumerable<MonitorSession> s) => Median(s.Select(x => x.LogonSeconds!.Value));

    // noticeable for people: a quarter longer and at least 5 seconds
    private static bool IsSlower(int now, int usual) => now >= usual * 1.25 && now - usual >= 5;

    private static TodayChange? Slower(IEnumerable<MonitorSession> today, IEnumerable<MonitorSession> before) =>
        (Typical(today), Typical(before)) is var (n, u) && IsSlower(n, u) ? new("logonTime", "warn", n, u) : null;

    private static TodayChange? Faster(IEnumerable<MonitorSession> today, IEnumerable<MonitorSession> before) =>
        (Typical(today), Typical(before)) is var (n, u) && n <= u * 0.8 && u - n >= 5 ? new("logonTime", "good", n, u) : null;

    /// <summary>Names the machine, otherwise the delivery group, without which the logons would be as fast as usual.</summary>
    private static TodayChange Locate(TodayChange all, IReadOnlyList<MonitorSession> today, IReadOnlyList<MonitorSession> before)
    {
        string? Culprit(Func<MonitorSession, string?> by) => today.Where(s => by(s) is not null).GroupBy(s => by(s)!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= MinOnMachine && Typical(g) > all.Usual)
            .Where(g =>
            {
                var rest = today.Where(s => !string.Equals(by(s), g.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                return rest.Count >= MinOnMachine && !IsSlower(Typical(rest), Typical(before.Where(s => !string.Equals(by(s), g.Key, StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(before[0])));
            })
            .OrderByDescending(g => Typical(g)).FirstOrDefault()?.Key;
        return Culprit(s => s.Machine) is { } m ? all with { Machine = m } : Culprit(s => s.DesktopGroup) is { } d ? all with { Group = d } : all;
    }
}
