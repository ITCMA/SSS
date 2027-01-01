using Sss.Web.Models;

namespace Sss.Web.Services;

/// <summary>Allowlisted support data. Status details, arbitrary labels, configuration keys and individual records never enter the export.</summary>
public static class DiagnosticExport
{
    private static readonly HashSet<string> CheckIds =
    [
        "version", "provider", "uptime", "identity", "audit", "config", "helpdesk", "processes-role",
        "broker", "monitor", "monitor-https", "monitor-data", "controllers", "controller", "sink",
        "notify", "instances", "instance", "retention", "geoip", "https", "windows-auth", "admin-role",
        "production", "config-editor"
    ];

    public static object Create(SssOptions options, IEnumerable<StatusCheck> checks, DateTimeOffset now,
        bool https, OfflineCity db, CitrixRequestMetrics metrics)
    {
        var requests = metrics.Snapshot()
            .Where(item => item.Key is "broker" or "monitor")
            .ToDictionary(item => item.Key, item => new
            {
                item.Value.Samples, item.Value.Errors, item.Value.Timeouts,
                item.Value.MeanMs, item.Value.MaxMs, item.Value.P95Ms
            });
        return new
        {
            format = 2,
            version = AppInfo.Version,
            dateUtc = now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            runtime = Environment.Version.ToString(),
            windows = OperatingSystem.IsWindows(),
            https,
            checks = checks.Where(c => CheckIds.Contains(c.Id)).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => new
            {
                ok = g.Count(c => c.Ok == true), warning = g.Count(c => c.Ok == null), failed = g.Count(c => c.Ok == false)
            }),
            configuration = new
            {
                provider = options.Provider.Equals("Mock", StringComparison.OrdinalIgnoreCase) ? "Mock" : "Citrix",
                options.RefreshSeconds, options.Citrix.Workers, options.Citrix.RequestTimeoutSeconds,
                options.Citrix.Monitor.UseHttps, options.Environment.OfflineGeoIp, options.ManagedConfigEditor,
                trendRetentionDays = options.Trend.RetentionDays, reportRetentionDays = options.Reports.RetentionDays
            },
            geo = new { db.Status, db.Lookups, db.Hits },
            requests
        };
    }
}
