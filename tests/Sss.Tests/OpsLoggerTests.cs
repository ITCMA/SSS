using Microsoft.Extensions.Logging;
using Sss.Web.Audit;

namespace Sss.Tests;

public class OpsLoggerTests
{
    [Fact]
    public void ExcludesOnlyMonitorStartupWarningFromOps()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var stream = new JsonlStream(dir.FullName, "ops", TimeProvider.System, false);
            using var provider = new OpsLoggerProvider(stream, TimeProvider.System);
            var log = provider.CreateLogger("Sss.Web");
            var id = OpsLoggerProvider.MonitorHttpStartup;
            log.LogWarning(id, "Monitor startup");
            Assert.Empty(dir.GetFiles());
            log.LogWarning(new EventId(id.Id, "Other"), "Other warning");
            log.LogError(id, "Monitor failure");
            var entries = dir.GetFiles().SelectMany(f => File.ReadAllLines(f.FullName)).ToArray();
            Assert.Equal(2, entries.Length);
            Assert.Contains(entries, e => e.Contains("Other warning"));
            Assert.Contains(entries, e => e.Contains("Monitor failure"));
        }
        finally { dir.Delete(true); }
    }
}
