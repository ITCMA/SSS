using Sss.Web.Models;

namespace Sss.Web.Services;

/// <summary>Run even when collection or reporting is switched off. Each store has its own failure boundary.</summary>
public sealed class RetentionService(ReportService reports, TrendService trend, TimeProvider clock, ILogger<RetentionService> log) : BackgroundService
{
    private volatile StatusCheck[] _checks = [];
    public IReadOnlyList<StatusCheck> Checks => _checks;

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
    }

    private StatusCheck Run(string store, Action clean)
    {
        try
        {
            clean();
            return new("retention", true, clock.GetUtcNow().ToString("u"), store);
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
