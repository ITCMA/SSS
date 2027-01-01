using System.Diagnostics;

namespace Sss.Web.Services;

public sealed class CitrixRequestMetrics(TimeProvider clock)
{
    private readonly Dictionary<string, Queue<Sample>> history = new();
    private const int Capacity = 4096;
    private sealed record Sample(DateTimeOffset At, double Milliseconds, bool Ok, bool TimedOut);
    public sealed record Summary(int Samples, int Errors, int Timeouts, double? CurrentMs, double? MeanMs,
        double? MaxMs, double? P95Ms, DateTimeOffset? LastSuccess, DateTimeOffset? LastError);

    internal void Record(string source, Stopwatch timer, bool ok, bool timeout = false)
    {
        var now = clock.GetUtcNow();
        lock (history)
        {
            if (!history.TryGetValue(source, out var queue)) history.Add(source, queue = new());
            queue.Enqueue(new(now, Math.Round(timer.Elapsed.TotalMilliseconds, 1), ok, timeout));
            while (queue.Count > Capacity) queue.Dequeue();
        }
    }

    public IReadOnlyDictionary<string, Summary> Snapshot()
    {
        lock (history)
        {
            var since = clock.GetUtcNow().AddMinutes(-5);
            return history.ToDictionary(x => x.Key, x =>
            {
                var recent = x.Value.Where(o => o.At >= since).ToArray();
                var times = recent.Where(o => o.Ok).Select(o => o.Milliseconds).Order().ToArray();
                return new Summary(recent.Length, recent.Count(o => !o.Ok), recent.Count(o => o.TimedOut),
                    recent.LastOrDefault()?.Milliseconds, times.Length == 0 ? null : Math.Round(times.Average(), 1),
                    times.Length == 0 ? null : times[^1], times.Length == 0 ? null : times[(int)Math.Ceiling(.95 * times.Length) - 1],
                    x.Value.LastOrDefault(o => o.Ok)?.At, x.Value.LastOrDefault(o => !o.Ok)?.At);
            });
        }
    }
}
