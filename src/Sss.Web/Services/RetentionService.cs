using Sss.Web.Models;

namespace Sss.Web.Services;

/// <summary>Run even when collection or reporting is switched off. Each store has its own failure boundary.</summary>
public sealed class RetentionService(ReportService reports, TrendService trend, TimeProvider clock, ILogger<RetentionService> log, ConfigEditor? editor = null) : BackgroundService
{
    private volatile StatusCheck[] _checks = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> successes = new();
    public IReadOnlyList<StatusCheck> Checks => _checks;

    public object[] Summary() => Checks.Select(check => (object)new
    {
        store = check.Label, check.Ok,
        lastSuccess = check.Label is { } label && successes.TryGetValue(label, out var value) ? value : (DateTimeOffset?)null
    }).ToArray();

    public void Sweep()
    {
        var reportCheck = Run("Reports", reports.CleanExpired);
        try
        {
            _checks = trend.OwnsRetention ? [reportCheck, Run("Trend", trend.Clean)] : [reportCheck];
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Could not determine the trend retention owner");
            _checks = [reportCheck, new("retention", false, ex.GetType().Name, "Trend")];
        }
        if (editor is not null) _checks = [.. _checks, Run("Config", editor.CleanHistory)];
    }

    private StatusCheck Run(string store, Action clean)
    {
        try
        {
            clean();
            var now = clock.GetUtcNow();
            successes[store] = now;
            return new("retention", true, now.ToString("u"), store);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Retention failed for {Store}", store);
            return new("retention", false, ex.GetType().Name, store);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Sweep();
            await Task.Delay(TimeSpan.FromHours(1), clock, ct);
        }
    }
}
