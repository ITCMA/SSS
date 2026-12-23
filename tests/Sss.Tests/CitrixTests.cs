using System.Diagnostics;
using System.Net;
using System.Text;
using Sss.Web;
using Sss.Web.Citrix;
using Sss.Web.Models;
using Sss.Web.Providers;
using Sss.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sss.Tests;

public class CitrixSessionProviderTests
{
    private static readonly UserIdentity Me = new("S-1-5-21-1-1-1-1001", "DEMO\\alice");

    private sealed class FakeBroker(params BrokerSession[] sessions) : IBrokerClient
    {
        public Task<IReadOnlyList<DiscoveredController>> DiscoverAsync(string via, CancellationToken ct) => Task.FromResult<IReadOnlyList<DiscoveredController>>([]);
        public List<string> LoggedOff { get; } = [];
        public Task<IReadOnlyList<BrokerSession>> ListAsync(string sid, CancellationToken ct) => Task.FromResult<IReadOnlyList<BrokerSession>>(sessions);
        public Task<(IReadOnlyList<BrokerSession> Sessions, bool Truncated)> ListAllAsync(string? userFilter, int max, CancellationToken ct) =>
            Task.FromResult<(IReadOnlyList<BrokerSession>, bool)>((sessions.Where(s => string.IsNullOrEmpty(userFilter) || (s.UserName ?? "").Contains(userFilter, StringComparison.OrdinalIgnoreCase)).Take(max).ToList(), sessions.Length > max));
        public List<string> Messaged { get; } = [];
        public Task<IReadOnlyList<string>> MessageAsync(string sid, IReadOnlyCollection<string> uids, string title, string text, CancellationToken ct)
        {
            Messaged.AddRange(uids);
            return Task.FromResult<IReadOnlyList<string>>(uids.ToList());
        }
        public Task<BrokerProcessList> ProcessesAsync(string sid, string uid, CancellationToken ct) => Task.FromResult(new BrokerProcessList("vdi-01", [new BrokerProcess(1, "calc", 2, null, 5, "Calculator")]));
        public Task<string> EndProcessAsync(string sid, string uid, int processId, bool force, CancellationToken ct) => Task.FromResult("closed");
        public Task<ProfileInfo> ProfileAsync(string sid, string uid, int scanSeconds, CancellationToken ct) => Task.FromResult(new ProfileInfo("vdi-01", "Local", true, null, null, null, null, null, false, false, false, null, false, 0, [], [], [], [], [], [], null, []));
        public Task PingAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<BrokerLogoffResult> LogoffAsync(string sid, IReadOnlyCollection<string> uids, CancellationToken ct)
        {
            LoggedOff.AddRange(uids);
            return Task.FromResult(new BrokerLogoffResult(uids.ToList(), []));
        }
    }

    private sealed class FakeMonitor(IReadOnlyList<MonitorSession>? live = null, IReadOnlyList<MonitorSession>? ended = null, bool fail = false) : IMonitorClient
    {
        public int Calls;
        public Task<IReadOnlyList<MonitorSession>> GetLiveAsync(string sid, CancellationToken ct)
        {
            Calls++;
            return fail ? throw new ProviderUnavailableException("down") : Task.FromResult(live ?? []);
        }
        public Task<IReadOnlyList<MonitorUser>> FindUsersAsync(string query, int max, CancellationToken ct) =>
            fail ? throw new ProviderUnavailableException("down") : Task.FromResult<IReadOnlyList<MonitorUser>>(Users);
        public List<MonitorUser> Users { get; } = [];
        public Task<SessionDetails?> GetDetailsAsync(string sid, string sessionKey, bool full, CancellationToken ct) => Task.FromResult<SessionDetails?>(null);
        public Task PingAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<MonitorSession>> GetEndedAsync(string sid, DateTimeOffset since, CancellationToken ct)
        {
            Calls++;
            return fail ? throw new ProviderUnavailableException("down") : Task.FromResult(ended ?? []);
        }
    }

    private static readonly BrokerSession Desktop = new("101", "11111111-1111-1111-1111-111111111111", "Active", "Desktop", "DG-Desktops",
        "vdi-01", DateTimeOffset.UtcNow.AddHours(-3), 90, "LAPTOP-A", "10.0.0.5", []);
    private static readonly BrokerSession Apps = new("102", null, "Disconnected", "Application", "DG-Apps",
        "rds-01", DateTimeOffset.UtcNow.AddHours(-20), null, "", "", ["Excel", "Word"]);

    private static CitrixSessionProvider Make(IBrokerClient b, IMonitorClient? m) =>
        new(b, m, new QualityEvaluator(new QualityThresholds()), TimeProvider.System, NullLogger<CitrixSessionProvider>.Instance);

    [Fact]
    public async Task Maps_live_sessions_and_enriches_with_monitor_metrics()
    {
        var mon = new FakeMonitor(live: [new MonitorSession("11111111-1111-1111-1111-111111111111", "vdi-01", "DG", true, null, null, 25, null, null, 170)]);
        var r = await Make(new FakeBroker(Desktop, Apps), mon).GetSessionsAsync(Me, TimeSpan.FromHours(24), default);

        var d = r.Sessions.Single(s => s.Uid == "101");
        Assert.Equal(SessionState.Active, d.State);
        Assert.Equal("Desktop", d.ResourceType);
        Assert.Equal(170, d.Quality.IcaRttMs);
        Assert.Equal(Health.Critical, d.Quality.Frontend);
        Assert.Equal(Health.Good, d.Quality.Backend);

        var a = r.Sessions.Single(s => s.Uid == "102");
        Assert.Equal(SessionState.Disconnected, a.State);
        Assert.Equal("Excel, Word", a.ResourceName);
        Assert.Equal("App", a.ResourceType);
        Assert.Null(a.ClientName);
        Assert.Equal(Health.Unknown, a.Quality.Frontend);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task Ended_sessions_come_from_monitor()
    {
        var ended = new MonitorSession("k1", "vdi-09", "DG-Desktops", true, DateTimeOffset.UtcNow.AddHours(-9), DateTimeOffset.UtcNow.AddHours(-2), 40, "PC", "1.2.3.4", null);
        var r = await Make(new FakeBroker(), new FakeMonitor(ended: [ended])).GetSessionsAsync(Me, TimeSpan.FromDays(1), default);

        var s = Assert.Single(r.Sessions);
        Assert.Equal(SessionState.Ended, s.State);
        Assert.Equal("k1", s.Uid);
    }

    [Fact]
    public async Task Monitor_failure_degrades_to_warnings_but_keeps_live_sessions()
    {
        var r = await Make(new FakeBroker(Desktop), new FakeMonitor(fail: true)).GetSessionsAsync(Me, TimeSpan.FromDays(1), default);

        Assert.Single(r.Sessions);
        Assert.Contains(CitrixSessionProvider.WarnHistory, r.Warnings);
        Assert.Contains(CitrixSessionProvider.WarnQuality, r.Warnings);
    }

    [Fact]
    public async Task Zero_window_never_touches_monitor()
    {
        var mon = new FakeMonitor();
        await Make(new FakeBroker(Desktop), mon).GetSessionsAsync(Me, TimeSpan.Zero, default);
        Assert.Equal(0, mon.Calls);
    }

    [Fact]
    public async Task Works_without_monitor()
    {
        var r = await Make(new FakeBroker(Desktop), null).GetSessionsAsync(Me, TimeSpan.FromDays(1), default);
        Assert.Single(r.Sessions);
        Assert.Empty(r.Warnings);
    }
}

public class ODataMonitorClientTests
{
    private const string Sid = "S-1-5-21-1-1-1-1001";

    private sealed class StubHandler(Func<HttpRequestMessage, string> respond, string? metadata = null) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // the client probes $metadata once for optional fields; these tests are about the data queries
            if (request.RequestUri!.AbsolutePath.EndsWith("$metadata")) return Task.FromResult(metadata is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(metadata, Encoding.UTF8, "application/xml") });
            Requests.Add(request.RequestUri!);
            var body = respond(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static (ODataMonitorClient Client, StubHandler Handler) Make(Func<HttpRequestMessage, string> respond, string? metadata = null)
    {
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        var h = new StubHandler(respond, metadata);
        return (new ODataMonitorClient(new HttpClient(h) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o), h);
    }

    private static string Decoded(Uri u) => Uri.UnescapeDataString(u.Query);

    private const string Key = "11111111-1111-1111-1111-111111111111";

    private static string DetailsBody(Uri u) => u.AbsolutePath switch
    {
        var p when p.EndsWith("/Users") => """{"value":[{"Id":4320}]}""",
        var p when p.EndsWith("/Sessions") => """
            {"value":[{"SessionKey":"11111111-1111-1111-1111-111111111111","Id":"x","StartDate":"2026-10-29T08:00:00Z","LogOnDuration":38000,"ProfileLoadDuration":4200,"EndDate":null,
              "Machine":{"DnsName":"vdi-01.demo.local","OSType":"Windows 11","HypervisorConnectionName":"secret-hv","DesktopGroup":{"Name":"DG","DeliveryType":"DesktopsOnly","Uid":7}},
              "CurrentConnection":{"ClientName":"LAPTOP-A","ClientVersion":"2507.1"},
              "SessionMetrics":[{"CollectedDate":"2026-10-29T08:01:00Z","IcaRttMS":300,"OutputBandwidthAvailable":2000000,"DcLatency":0},
                                {"CollectedDate":"2026-10-29T08:03:00Z","IcaRttMS":42,"OutputBandwidthAvailable":105379594,"DcLatency":0}]}]}
            """,
        var p when p.EndsWith("/Connections") => """{"value":[{"Id":1,"ClientName":"LAPTOP-A","BrokeringDuration":850}]}""",
        _ => """{"value":[]}""",
    };

    [Fact]
    public async Task Details_are_looked_up_by_user_id_and_session_key_and_grouped()
    {
        var (c, h) = Make(r => DetailsBody(r.RequestUri!));

        var d = (await c.GetDetailsAsync(Sid, Key, full: false, default))!;

        var sessionQuery = Decoded(h.Requests.First(u => u.AbsolutePath.EndsWith("/Sessions")));
        Assert.Contains("UserId eq 4320 and SessionKey eq " + Key, sessionQuery);
        Assert.Contains(d.Groups, g => g.Id == "logon" && g.Items.Any(i => i.Key == "LogOnDuration"));
        Assert.Contains(d.Groups, g => g.Id == "client" && g.Items.Any(i => i.Key == "ClientVersion"));
        Assert.Contains(d.Groups, g => g.Id == "technical" && g.Items.Any(i => i.Key == "SessionKey"));
        Assert.Equal("42", d.Groups.Single(g => g.Id == "network").Items.Single(i => i.Key == "IcaRttMS").Value);   // latest sample
        Assert.Equal("105379", d.Groups.Single(g => g.Id == "network").Items.Single(i => i.Key == "OutputBandwidthAvailable").Value);
        Assert.Equal("connections", Assert.Single(d.Tables).Id);
    }

    [Fact]
    public async Task Details_series_are_ascending_converted_and_skip_all_zero_columns()
    {
        var (c, _) = Make(r => DetailsBody(r.RequestUri!));
        var d = (await c.GetDetailsAsync(Sid, Key, false, default))!;

        var rtt = d.Series.Single(x => x.Name == "IcaRttMS");
        Assert.Equal([300d, 42d], rtt.Points.Select(p => p[1]).ToArray());
        Assert.True(rtt.Points[0][0] < rtt.Points[1][0]);
        Assert.Equal("kbit/s", d.Series.Single(x => x.Name == "OutputBandwidthAvailable").Unit);
        Assert.DoesNotContain(d.Series, x => x.Name == "DcLatency");
    }

    [Fact]
    public async Task Details_hide_infrastructure_properties_unless_full()
    {
        var (c, _) = Make(r => DetailsBody(r.RequestUri!));
        string[] Keys(SessionDetails d) => d.Groups.Single(g => g.Id == "machine").Items.Select(i => i.Key).ToArray();

        Assert.DoesNotContain("HypervisorConnectionName", Keys((await c.GetDetailsAsync(Sid, Key, false, default))!));
        Assert.Contains("HypervisorConnectionName", Keys((await c.GetDetailsAsync(Sid, Key, true, default))!));
    }

    [Fact]
    public async Task Details_of_an_unknown_session_are_null_and_bad_keys_are_rejected()
    {
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users") ? """{"value":[{"Id":4320}]}""" : """{"value":[]}""");
        Assert.Null(await c.GetDetailsAsync(Sid, Key, false, default));
        await Assert.ThrowsAsync<ArgumentException>(() => c.GetDetailsAsync(Sid, "1 or 1 eq 1", false, default));
    }

    private sealed class PartsMissingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var optional = request.RequestUri!.AbsolutePath.EndsWith("/ConnectionFailureLogs");
            return Task.FromResult(new HttpResponseMessage(optional ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            { Content = new StringContent(DetailsBody(request.RequestUri!), Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task A_missing_optional_part_is_reported_but_does_not_fail_the_details()
    {
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        var c = new ODataMonitorClient(new HttpClient(new PartsMissingHandler()) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);
        var d = (await c.GetDetailsAsync(Sid, Key, false, default))!;
        Assert.Equal(["failures"], d.Unavailable);
        Assert.NotEmpty(d.Groups);
    }

    [Fact]
    public async Task Live_metrics_use_the_newest_sample_that_has_a_value_and_zero_means_not_measured()
    {
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users")
            ? """{"value":[{"Id":4320}]}"""
            : """
              {"value":[{"SessionKey":"AAAA-1","StartDate":"2026-10-29T08:00:00Z","EndDate":null,"SessionType":0,
                "SessionMetrics":[{"CollectedDate":"2026-10-29T09:30:00Z","IcaRttMS":0,"OutputBandwidthAvailable":0},
                                  {"CollectedDate":"2026-10-29T09:28:00Z","IcaRttMS":51,"OutputBandwidthAvailable":0},
                                  {"CollectedDate":"2026-10-29T09:20:00Z","IcaRttMS":300,"OutputBandwidthAvailable":2000000}]}]}
              """);

        var s = Assert.Single(await c.GetLiveAsync(Sid, default));

        Assert.Equal(51, s.IcaRttMs);          // not the 0 of the newest row, not the older 300
        Assert.Equal(2000, s.BandwidthKbps);   // the newest row that has one
        Assert.Equal(DateTimeOffset.Parse("2026-10-29T09:28:00Z"), s.MeasuredAt);
    }

    [Fact]
    public async Task The_latest_record_of_a_session_fills_what_the_samples_do_not_carry()
    {
        const string key = "22222222-2222-2222-2222-222222222222";
        const string meta = """<Edmx><EntityType Name="SessionMetricsLatest"><Property Name="SessionKey" Type="Edm.Guid"/><Property Name="IcaRttMS" Type="Edm.Int32"/><Property Name="OutputBandwidthAvailable" Type="Edm.Int64"/><Property Name="ModifiedDate" Type="Edm.DateTimeOffset"/></EntityType></Edmx>""";
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users") ? """{"value":[{"Id":4320}]}"""
            : r.RequestUri.AbsolutePath.EndsWith("/SessionMetricsLatest")
                ? """{"value":[{"SessionKey":"@KEY@","IcaRttMS":0,"OutputBandwidthAvailable":84502024,"ModifiedDate":"2026-10-29T09:31:00Z"}]}""".Replace("@KEY@", key)
                : """{"value":[{"SessionKey":"@KEY@","SessionMetrics":[{"CollectedDate":"2026-10-29T09:30:00Z","IcaRttMS":0}]}]}""".Replace("@KEY@", key), meta);

        var s = Assert.Single(await c.GetLiveAsync(Sid, default));

        Assert.Null(s.IcaRttMs);                    // 0 stays "not measured"
        Assert.Equal(84502, s.BandwidthKbps);
        Assert.Equal(DateTimeOffset.Parse("2026-10-29T09:31:00Z"), s.MeasuredAt);
    }

    [Fact]
    public async Task Live_metrics_stay_unknown_when_every_sample_is_zero()
    {
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users")
            ? """{"value":[{"Id":4320}]}"""
            : """{"value":[{"SessionKey":"AAAA-1","SessionMetrics":[{"CollectedDate":"2026-10-29T09:30:00Z","IcaRttMS":0,"OutputBandwidthAvailable":0}]}]}""");

        var s = Assert.Single(await c.GetLiveAsync(Sid, default));

        Assert.Null(s.IcaRttMs);
        Assert.Null(s.BandwidthKbps);
        Assert.Null(s.MeasuredAt);
    }

    [Fact]
    public async Task Details_series_leave_out_samples_where_latency_was_not_measured()
    {
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath switch
        {
            var p when p.EndsWith("/Users") => """{"value":[{"Id":4320}]}""",
            var p when p.EndsWith("/Sessions") => """
                {"value":[{"SessionKey":"11111111-1111-1111-1111-111111111111",
                  "SessionMetrics":[{"CollectedDate":"2026-10-29T08:01:00Z","IcaRttMS":40,"InputFps":0},
                                    {"CollectedDate":"2026-10-29T08:02:00Z","IcaRttMS":0,"InputFps":2},
                                    {"CollectedDate":"2026-10-29T08:03:00Z","IcaRttMS":44,"InputFps":0}]}]}
                """,
            _ => """{"value":[]}""",
        });

        var d = (await c.GetDetailsAsync(Sid, Key, false, default))!;

        Assert.Equal([40d, 44d], d.Series.Single(x => x.Name == "IcaRttMS").Points.Select(p => p[1]).ToArray());
        Assert.Equal(3, d.Series.Single(x => x.Name == "InputFps").Points.Count);   // 0 is a real value for other metrics
    }

    [Fact]
    public async Task Live_query_filters_by_resolved_user_id_and_picks_latest_rtt()
    {
        var (c, h) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users")
            ? """{"value":[{"Id":4320}]}"""
            : """
              {"value":[{"SessionKey":"AAAA-1","StartDate":"2026-10-29T08:00:00Z","EndDate":null,"LogOnDuration":38000,"SessionType":0,
                "Machine":{"DnsName":"vdi-01.demo.local","DesktopGroup":{"Name":"DG-Desktops"}},
                "CurrentConnection":{"ClientName":"LAPTOP-A","ClientAddress":"10.0.0.5"},
                "SessionMetrics":[{"CollectedDate":"2026-10-29T08:01:00Z","IcaRttMS":300},{"CollectedDate":"2026-10-29T09:30:00Z","IcaRttMS":42,"OutputBandwidthAvailable":105379594}]}]}
              """);

        var s = Assert.Single(await c.GetLiveAsync(Sid, default));

        Assert.Equal("AAAA-1", s.SessionKey);
        Assert.Equal(42, s.IcaRttMs);
        Assert.Equal(105379, s.BandwidthKbps);   // bit/s -> kbit/s
        Assert.Equal(38, s.LogonSeconds);
        Assert.True(s.IsDesktop);
        Assert.Equal("DG-Desktops", s.DesktopGroup);
        Assert.Equal("LAPTOP-A", s.ClientName);
        Assert.Contains($"Sid eq '{Sid}'", Decoded(h.Requests[0]));
        Assert.Contains("UserId eq 4320 and EndDate eq null", Decoded(h.Requests[1]));
    }

    [Fact]
    public async Task Unknown_user_yields_no_sessions_and_no_second_query()
    {
        var (c, h) = Make(_ => """{"value":[]}""");
        Assert.Empty(await c.GetEndedAsync(Sid, DateTimeOffset.UtcNow.AddDays(-1), default));
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task Rejects_malformed_sid_before_any_request()
    {
        var (c, h) = Make(_ => "{}");
        await Assert.ThrowsAsync<ArgumentException>(() => c.GetLiveAsync("S-1-5' or 1 eq 1 or Sid eq '", default));
        Assert.Empty(h.Requests);
    }

    [Fact]
    public async Task Five_thousand_sessions_in_one_monitor_page_are_parsed_quickly()
    {
        var rows = Enumerable.Range(1, 5000).Select(n => new Dictionary<string, object?>
        {
            ["SessionKey"] = Guid.CreateVersion7(), ["StartDate"] = "2026-10-29T08:00:00Z", ["EndDate"] = null, ["LogOnDuration"] = 38000, ["SessionType"] = 0,
            ["Machine"] = new { DnsName = $"vdi-{n % 200}.demo.local", DesktopGroup = new { Name = "DG" } },
            ["CurrentConnection"] = new { ClientName = $"PC-{n}", ClientAddress = $"10.0.{n % 250}.5" },
            ["SessionMetrics"] = new[] { new { CollectedDate = "2026-10-29T09:30:00Z", IcaRttMS = 42, OutputBandwidthAvailable = 105379594 } },
        }).ToList();
        var page = System.Text.Json.JsonSerializer.Serialize(new { value = rows });
        var (c, _) = Make(r => r.RequestUri!.AbsolutePath.EndsWith("/Users") ? """{"value":[{"Id":1}]}""" : page);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = await c.GetLiveAsync(Sid, default);
        sw.Stop();

        Assert.Equal(5000, list.Count);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"parsing took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Follows_next_link_only_on_the_same_host()
    {
        var page = 0;
        var (c, h) = Make(r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/Users")) return """{"value":[{"Id":1}]}""";
            page++;
            return page == 1
                ? """{"value":[{"SessionKey":"a"}],"@odata.nextLink":"http://ddc.demo.local/Citrix/Monitor/OData/v4/Data/Sessions?$skip=1"}"""
                : """{"value":[{"SessionKey":"b"}],"@odata.nextLink":"http://evil.example/steal"}""";
        });

        var list = await c.GetLiveAsync(Sid, default);

        Assert.Equal(["a", "b"], list.Select(s => s.SessionKey).ToArray());
        Assert.DoesNotContain(h.Requests, u => u.Host == "evil.example");
    }

    [Fact]
    public async Task Http_error_becomes_provider_unavailable()
    {
        var o = new CitrixOptions { Controllers = ["ddc"] };
        var client = new ODataMonitorClient(new HttpClient(new FailHandler()) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => client.GetLiveAsync(Sid, default));
    }

    private sealed class FailHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }
}

/// <summary>Runs the real sss-broker-worker.ps1 under PowerShell 7 (pwsh) against fake Broker cmdlets.
/// Silently returns when pwsh is not installed; CI images ship it.</summary>
public class BrokerWorkerPoolTests
{
    private const string Alice = "S-1-5-21-1-1-1-1001";
    private const string Bob = "S-1-5-21-1-1-1-2002";

    private static bool PwshAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("pwsh", "-NoLogo -NoProfile -Command exit") { UseShellExecute = false, CreateNoWindow = true });
            p!.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static BrokerWorkerPool Pool() => new(new CitrixOptions
    {
        Controllers = ["ddc1.demo.local", "ddc2.demo.local"],
        PowerShellPath = "pwsh",
        WorkerScript = Path.Combine(AppContext.BaseDirectory, "Citrix", "sss-broker-worker.ps1"),
        SnapinOverride = Path.Combine(AppContext.BaseDirectory, "Fixtures", "FakeBroker.ps1"),
        Processes = new ProcessOptions { Enabled = true },
        Workers = 1,
        RequestTimeoutSeconds = 30,
    }, NullLogger<BrokerWorkerPool>.Instance);

    [Fact]
    public async Task Lists_only_the_users_own_sessions_and_maps_fields()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var list = await pool.ListAsync(Alice, default);

        Assert.Equal(["101", "102"], list.Select(s => s.Uid).Order().ToArray());
        var d = list.Single(s => s.Uid == "101");
        Assert.Equal("Active", d.State);
        Assert.Equal("Desktop", d.Type);
        Assert.Equal("vdi-01.demo.local", d.Machine);
        Assert.Equal(90, d.IdleSeconds);
        Assert.Equal("11111111-1111-1111-1111-111111111111", d.SessionKey);
        var a = list.Single(s => s.Uid == "102");
        Assert.Equal(["Excel", "Word"], a.Apps);
        Assert.Equal("Zürich-PC", a.ClientName); // non-ASCII survives the ASCII-escaped stream
    }

    [Fact]
    public async Task Worker_rejects_logoff_of_foreign_and_malformed_uids()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var res = await pool.LogoffAsync(Alice, ["101", "201", "1; Remove-Item *"], default);

        Assert.Equal(["101"], res.Accepted);
        Assert.Contains("201", res.Rejected);
        Assert.Contains("1; Remove-Item *", res.Rejected);
    }

    [Theory]
    [InlineData("101", "102")]   // the failing one first: the other is still ended and reported
    [InlineData("102", "101")]
    public async Task A_session_that_cannot_be_ended_does_not_hide_the_others(string first, string second)
    {
        if (!PwshAvailable()) return;
        Environment.SetEnvironmentVariable("SSS_FAKE_STOP_FAILS", "102");
        try
        {
            using var pool = Pool();
            var res = await pool.LogoffAsync(Alice, [first, second], default);
            Assert.Equal(["101"], res.Accepted);
            Assert.Equal(["102"], res.Rejected);
            await Assert.ThrowsAsync<ProviderUnavailableException>(() => pool.LogoffAsync(Alice, ["102"], default));
        }
        finally { Environment.SetEnvironmentVariable("SSS_FAKE_STOP_FAILS", null); }
    }

    [Fact]
    public async Task Processes_come_from_the_machine_of_the_users_own_session()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var list = await pool.ProcessesAsync(Alice, "101", default);

        Assert.Equal("vdi-01.demo.local", list.Machine);
        Assert.Equal([4120, 5304], list.Processes.Select(p => p.Id).ToArray());
        Assert.Equal("Wiki - Chrome", list.Processes[1].Window);
        Assert.Null(list.Processes[0].Window);
        Assert.True(list.Processes[0].IsApp);
        Assert.Equal(600, list.Processes[1].MemoryMb);
    }

    [Fact]
    public async Task Processes_of_somebody_elses_session_are_refused_by_the_worker()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => pool.ProcessesAsync(Alice, "201", default));
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => pool.EndProcessAsync(Alice, "201", 5304, false, default));
    }

    [Fact]
    public async Task Ending_a_process_reports_the_outcome_of_the_endpoint()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        Assert.Equal("closed", await pool.EndProcessAsync(Alice, "101", 5304, false, default));
        Assert.Equal("killed", await pool.EndProcessAsync(Alice, "101", 5304, true, default));
        Assert.Equal("not-owned", await pool.EndProcessAsync(Alice, "101", 4120, false, default));
    }

    [Fact]
    public async Task Profile_info_comes_from_the_jea_endpoint_of_the_users_own_session()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var p = await pool.ProfileAsync(Alice, "101", 20, default);

        Assert.Equal("FSLogix", p.Type);
        Assert.Equal(6480, p.SizeMb);
        Assert.Equal(9120, p.ContainerMb);
        Assert.Equal(30720, p.ContainerMaxMb);
        Assert.False(p.SizePartial);
        Assert.Equal(["AppData", "Documents"], p.Tree.Select(f => f.Path).ToArray());
        Assert.Equal("Documents\\b.bin", p.Files[0].Path);
        Assert.Equal("Desktop", p.Redirected[0].Name);
        Assert.Contains(p.Settings, s => s.Name == "SizeInMBs" && s.Value == "30720");
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => pool.ProfileAsync(Alice, "201", 20, default));
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ProfileAsync(Alice, "1; calc", 20, default));
    }

    [Fact]
    public async Task Process_requests_are_validated_before_they_reach_the_worker()
    {
        using var pool = Pool();
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ProcessesAsync("not-a-sid", "101", default));
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ProcessesAsync(Alice, "1; calc", default));
        await Assert.ThrowsAsync<ArgumentException>(() => pool.EndProcessAsync(Alice, "101", 0, false, default));
    }

    [Fact]
    public async Task Message_reaches_only_the_users_own_sessions()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var sent = await pool.MessageAsync(Alice, ["101", "201", "1; calc"], "IT Helpdesk", "Please save your work", default);

        Assert.Equal(["101"], sent);
    }

    [Theory]
    [InlineData("line1\nline2")]
    [InlineData("")]
    public async Task Message_text_with_control_characters_or_empty_is_refused(string text)
    {
        using var pool = Pool();
        await Assert.ThrowsAsync<ArgumentException>(() => pool.MessageAsync(Alice, ["101"], "IT Helpdesk", text, default));
    }

    [Fact]
    public async Task ListAll_returns_every_users_sessions_filters_by_name_part_and_reports_truncation()
    {
        if (!PwshAvailable()) return;
        using var pool = Pool();

        var (all, truncated) = await pool.ListAllAsync(null, 100, default);
        Assert.Equal(3, all.Count);
        Assert.False(truncated);
        Assert.Contains(all, s => s.UserSid == Bob && s.UserName == "DEMO\\bob");

        var (bobOnly, _) = await pool.ListAllAsync("BOB", 100, default);   // case-insensitive part of the name
        Assert.Equal("201", Assert.Single(bobOnly).Uid);

        var (capped, wasTruncated) = await pool.ListAllAsync(null, 2, default);
        Assert.Equal(2, capped.Count);
        Assert.True(wasTruncated);
    }

    [Theory]
    [InlineData("x'; Remove-Item *")]
    [InlineData("a|b")]
    public async Task ListAll_rejects_filters_with_special_characters(string filter)
    {
        using var pool = Pool();
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ListAllAsync(filter, 10, default));
    }

    [Fact]
    public async Task Invalid_sid_is_rejected_on_the_dotnet_side()
    {
        using var pool = Pool();
        await Assert.ThrowsAsync<ArgumentException>(() => pool.ListAsync("not-a-sid", default));
    }
}

public class ConfigValidationTests
{
    [Theory]
    [InlineData("ddc; calc")]
    [InlineData("ddc01 -Foo")]
    [InlineData("")]
    public void Controller_names_that_are_not_host_names_are_rejected(string name) =>
        Assert.Throws<InvalidOperationException>(() =>
            new BrokerWorkerPool(new CitrixOptions { Controllers = [name] }, NullLogger<BrokerWorkerPool>.Instance));

    [Fact]
    public void Monitor_field_names_must_be_plain_identifiers()
    {
        var o = new CitrixOptions { Controllers = ["ddc"], Monitor = new MonitorOptions { MetricsDateField = "x desc;$top=1" } };
        Assert.Throws<InvalidOperationException>(() =>
            new ODataMonitorClient(new HttpClient { BaseAddress = new Uri("http://ddc/") }, o));
    }

    [Fact]
    public void Monitor_base_url_must_be_http_or_https()
    {
        var o = new CitrixOptions { Controllers = ["ddc"], Monitor = new MonitorOptions { BaseUrl = "file:///etc/passwd" } };
        Assert.Throws<InvalidOperationException>(() =>
            new ODataMonitorClient(new HttpClient { BaseAddress = new Uri("http://ddc/") }, o));
    }

    [Fact]
    public void Monitor_address_defaults_to_https_and_http_is_an_option()
    {
        var o = new CitrixOptions { Controllers = ["ddc"] };
        Assert.Equal("https://ddc/Citrix/Monitor/OData/v4/Data/", ODataMonitorClient.BuildBaseAddress(o).ToString());
        o.Monitor.UseHttps = false;
        Assert.Equal("http://ddc/Citrix/Monitor/OData/v4/Data/", ODataMonitorClient.BuildBaseAddress(o).ToString());
        o.Monitor.BaseUrl = "https://other/odata";
        Assert.Equal("https://other/odata/", ODataMonitorClient.BuildBaseAddress(o).ToString());
    }

    [Fact]
    public void One_monitor_address_per_controller_unless_configured()
    {
        var o = new CitrixOptions { Controllers = ["ddc1", "ddc2"] };
        Assert.Equal(["https://ddc1/Citrix/Monitor/OData/v4/Data/", "https://ddc2/Citrix/Monitor/OData/v4/Data/"],
            ODataMonitorClient.BuildBaseAddresses(o).Select(u => u.ToString()).ToArray());
        o.Monitor.BaseUrls = ["https://a/odata", "https://b/odata/"];
        Assert.Equal(["https://a/odata/", "https://b/odata/"], ODataMonitorClient.BuildBaseAddresses(o).Select(u => u.ToString()).ToArray());
    }

    [Fact]
    public async Task Monitor_fails_over_to_the_next_controller_and_remembers_it()
    {
        var o = new CitrixOptions { Controllers = ["ddc1", "ddc2"], Monitor = new MonitorOptions { UseHttps = false } };
        var seen = new List<string>();
        var c = new ODataMonitorClient(new HttpClient(new HostHandler(seen, down: "ddc1")) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o);

        await c.PingAsync(default);
        await c.PingAsync(default);

        Assert.Equal(["ddc1", "ddc2", "ddc2"], seen);
    }

    private sealed class HostHandler(List<string> seen, string down) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            seen.Add(r.RequestUri!.Host);
            return Task.FromResult(r.RequestUri.Host == down
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage { Content = new StringContent("""{"value":[]}""", System.Text.Encoding.UTF8, "application/json") });
        }
    }

    private static Dictionary<string, object?> Conn(string json) => LogonWaterfallBuilder.Flatten(System.Text.Json.JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void Logon_waterfall_is_built_from_start_end_pairs_and_durations()
    {
        var c = Conn("""
            {"IsReconnect":false,"LogOnStartDate":"2026-10-30T08:00:00Z","LogOnEndDate":"2026-10-30T08:00:30Z","BrokeringDuration":1500,"AuthenticationDuration":2000,
             "HdxStartDate":"2026-10-30T08:00:00Z","HdxEndDate":"2026-10-30T08:00:03Z","GpoStartDate":"2026-10-30T08:00:03Z","GpoEndDate":"2026-10-30T08:00:09Z",
             "ProfileLoadStartDate":"2026-10-30T08:00:09Z","ProfileLoadEndDate":"2026-10-30T08:00:24Z","InteractiveStartDate":"2026-10-30T08:00:24Z","InteractiveEndDate":"2026-10-30T08:00:30Z"}
            """);

        var w = LogonWaterfallBuilder.Build([c], 31000)!;

        Assert.Equal(["Brokering", "Hdx", "Authentication", "Gpo", "ProfileLoad", "Interactive"], w.Steps.Select(s => s.Id).ToArray());
        var profile = w.Steps.Single(s => s.Id == "ProfileLoad");
        Assert.Equal(15000, profile.DurationMs);
        Assert.False(profile.Estimated);
        Assert.True(w.Steps.Single(s => s.Id == "Brokering").Estimated);
        Assert.Equal(0, w.Steps[0].StartMs);                 // brokering comes first, the axis starts there
        Assert.Equal(31500, w.TotalMs);   // axis length: brokering (1.5 s) plus the 30 s logon window, larger than the reported 31 s
        Assert.Equal(1500 + 3000, w.Steps.Single(s => s.Id == "Gpo").StartMs);   // 3 s after the logon start, shifted by the 1.5 s of brokering before it
    }

    [Fact]
    public void Logon_waterfall_prefers_the_original_logon_over_a_reconnect_and_is_null_without_steps()
    {
        var reconnect = Conn("""{"IsReconnect":true,"LogOnStartDate":"2026-10-31T19:34:00Z","LogOnEndDate":"2026-10-31T19:34:02Z","ProfileLoadStartDate":"2026-10-31T19:34:00Z","ProfileLoadEndDate":"2026-10-31T19:34:01Z"}""");
        var original = Conn("""{"IsReconnect":false,"LogOnStartDate":"2026-10-31T07:59:00Z","LogOnEndDate":"2026-10-31T07:59:20Z","ProfileLoadStartDate":"2026-10-31T07:59:05Z","ProfileLoadEndDate":"2026-10-31T07:59:15Z"}""");

        var w = LogonWaterfallBuilder.Build([reconnect, original], null)!;

        Assert.Equal(10000, w.Steps.Single(s => s.Id == "ProfileLoad").DurationMs);
        // 0-5 s before the profile load and 15-20 s after it are not explained by any measured step
        Assert.Equal([5000, 5000], w.Steps.Where(s => s.Id == "Unaccounted").Select(s => s.DurationMs).ToArray());
        Assert.Null(LogonWaterfallBuilder.Build([Conn("""{"IsReconnect":true,"LogOnStartDate":"2026-10-31T19:34:00Z","LogOnEndDate":"2026-10-31T19:34:02Z"}""")], 2000));
    }
}

public class ControllerWorkerTests
{
    private static bool PwshAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("pwsh", "-NoLogo -NoProfile -Command exit") { UseShellExecute = false, CreateNoWindow = true });
            p!.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static BrokerWorkerPool Pool(CitrixOptions o, ControllerDirectory dir)
    {
        o.PowerShellPath = "pwsh";
        o.WorkerScript = Path.Combine(AppContext.BaseDirectory, "Citrix", "sss-broker-worker.ps1");
        o.SnapinOverride = Path.Combine(AppContext.BaseDirectory, "Fixtures", "FakeBroker.ps1");
        o.Workers = 1;
        o.RequestTimeoutSeconds = 30;
        return new BrokerWorkerPool(o, NullLogger<BrokerWorkerPool>.Instance, dir);
    }

    [Fact]
    public async Task A_dead_controller_is_skipped_and_remembered_by_the_health_statistics()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["dead1.demo.local", "ddc2.demo.local"] };
        var dir = new ControllerDirectory(o, d.Sub("data"), TimeProvider.System);
        using var pool = Pool(o, dir);

        var list = await pool.ListAsync("S-1-5-21-1-1-1-1001", default);

        Assert.Equal(2, list.Count);
        Assert.Equal(1, dir.HealthOf("dead1.demo.local").Failed);
        Assert.Equal(1, dir.HealthOf("ddc2.demo.local").Ok);
        Assert.Equal("ddc2.demo.local", dir.Order()[0]);   // the controller that answered goes first next time
    }

    [Fact]
    public async Task The_request_order_decides_which_controller_is_asked_first()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["ddc1.demo.local", "ddc2.demo.local"], Balancing = new BalancingOptions { Strategy = "RoundRobin" } };
        var dir = new ControllerDirectory(o, d.Sub("data"), TimeProvider.System);
        using var pool = Pool(o, dir);

        for (var i = 0; i < 4; i++) await pool.ListAsync("S-1-5-21-1-1-1-1001", default);

        Assert.True(dir.HealthOf("ddc1.demo.local").Ok >= 2);
        Assert.True(dir.HealthOf("ddc2.demo.local").Ok >= 2);
    }

    [Fact]
    public async Task Discovery_reads_the_site_controllers_and_filters_foreign_names()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["ddc1.demo.local"], Discovery = new DiscoveryOptions { Enabled = true } };
        var dir = new ControllerDirectory(o, d.Sub("data"), TimeProvider.System);
        using var pool = Pool(o, dir);

        var svc = new ControllerDiscoveryService(dir, pool, o, NullLogger<ControllerDiscoveryService>.Instance);
        await svc.RefreshAsync(default);

        Assert.Null(svc.LastError);
        Assert.Equal(["ddc1.demo.local", "ddc2.demo.local"], dir.Names);   // evil.example.com is outside .demo.local, ddc3 is Failed
        Assert.Equal("Primary", dir.All[1].Zone);
    }

    [Fact]
    public async Task Hdx_values_are_read_through_the_endpoint_of_the_vda_and_only_for_the_owner()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["ddc1.demo.local"], Processes = new ProcessOptions { Enabled = true } };
        using var pool = Pool(o, new ControllerDirectory(o, d.Sub("data"), TimeProvider.System));

        var hdx = await pool.HdxAsync("S-1-5-21-1-1-1-1001", "101", default);
        var s = Assert.Single(hdx.Sessions);
        Assert.Equal(2, s.SessionId);
        Assert.Contains(s.Counters, c => c.Name == "Output Session Bandwidth" && c.Value == 1840.5);
        Assert.Contains(s.Printers, p => p.Default);
        Assert.Single(s.Drives);
        var measured = Assert.Single((await pool.HdxAsync("S-1-5-21-1-1-1-1001", "101", default, liveOnly: true)).Sessions);
        Assert.Equal(31, Assert.Single(measured.Counters).Value);
        Assert.Empty(measured.Printers);
        await Assert.ThrowsAnyAsync<Exception>(() => pool.HdxAsync("S-1-5-21-1-1-1-2002", "101", default));
    }

    [Fact]
    public async Task Policies_and_program_descriptions_are_read_through_the_endpoint_of_the_vda()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["ddc1.demo.local"], Processes = new ProcessOptions { Enabled = true } };
        using var pool = Pool(o, new ControllerDirectory(o, d.Sub("data"), TimeProvider.System));

        var policies = await pool.PoliciesAsync("S-1-5-21-1-1-1-1001", "101", default);
        Assert.Equal("vdi-01.demo.local", policies.Machine);
        Assert.Contains(policies.Entries, e => e.Name == "ClipboardRedirection" && e.Value == "1" && e.Path == "User");

        var processes = await pool.ProcessesAsync("S-1-5-21-1-1-1-1001", "101", default);
        Assert.Contains(processes.Processes, p => p.Name == "chrome" && p.Description == "Google Chrome");
        await Assert.ThrowsAnyAsync<Exception>(() => pool.PoliciesAsync("S-1-5-21-1-1-1-2002", "101", default));   // not the owner of that session
    }

    [Fact]
    public async Task The_status_ping_really_asks_a_controller()
    {
        if (!PwshAvailable()) return;
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["dead1.demo.local"] };
        using var pool = Pool(o, new ControllerDirectory(o, d.Sub("data"), TimeProvider.System));
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => pool.PingAsync(default));
    }
}

public class ControllerDirectoryTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ControllerDirectory Make(CitrixOptions o, TempDir d, Clock? clock = null, Func<int, int>? random = null) =>
        new(o, d.Sub("data"), clock ?? new Clock(), null, random);

    [Fact]
    public void Failover_keeps_the_last_answering_controller_first()
    {
        using var d = new TempDir();
        var dir = Make(new CitrixOptions { Controllers = ["a.corp.local", "b.corp.local", "c.corp.local"] }, d);
        Assert.Equal(["a.corp.local", "b.corp.local", "c.corp.local"], dir.Order());
        dir.RecordSuccess("b.corp.local", 20);
        Assert.Equal(["b.corp.local", "a.corp.local", "c.corp.local"], dir.Order());
    }

    [Fact]
    public void Round_robin_rotates_the_first_choice()
    {
        using var d = new TempDir();
        var dir = Make(new CitrixOptions { Controllers = ["a", "b", "c"], Balancing = new BalancingOptions { Strategy = "RoundRobin" } }, d);
        var firsts = Enumerable.Range(0, 6).Select(_ => dir.Order()[0]).ToArray();
        Assert.Equal(3, firsts.Distinct().Count());
    }

    [Fact]
    public void Least_latency_prefers_the_faster_of_two_candidates_and_slow_ones_come_last()
    {
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["slow", "fast", "mid"], Balancing = new BalancingOptions { Strategy = "LeastLatency" } };
        var dir = Make(o, d, random: n => 0);   // always picks the first candidate twice: deterministic
        dir.RecordSuccess("slow", 400);
        dir.RecordSuccess("fast", 20);
        dir.RecordSuccess("mid", 90);
        var order = dir.Order();
        Assert.Equal("slow", order[0]);                      // the random draw picked "slow" twice
        Assert.Equal(["fast", "mid"], order.Skip(1));        // fallbacks are sorted by latency
        var picks = new Queue<int>([1, 2]);                  // fast against mid
        var dir2 = Make(o, d, random: _ => picks.Dequeue());
        dir2.RecordSuccess("slow", 400);
        dir2.RecordSuccess("fast", 20);
        dir2.RecordSuccess("mid", 90);
        Assert.Equal("fast", dir2.Order()[0]);
    }

    [Fact]
    public void A_controller_that_keeps_failing_is_skipped_for_a_while_and_comes_back()
    {
        using var d = new TempDir();
        var clock = new Clock();
        var dir = Make(new CitrixOptions { Controllers = ["a", "b"], Balancing = new BalancingOptions { FailureThreshold = 2, OpenSeconds = 30 } }, d, clock);
        dir.RecordFailure("a");
        Assert.Equal(["a", "b"], dir.Order());               // one failure is tolerated
        dir.RecordFailure("a");
        Assert.Equal(["b", "a"], dir.Order());               // skipped, but still listed as the last resort
        clock.Now = clock.Now.AddSeconds(31);
        Assert.Equal("a", dir.Order()[0]);                   // back after the pause
    }

    [Fact]
    public void Preferred_controllers_or_zones_come_first_while_they_are_healthy()
    {
        using var d = new TempDir();
        var dir = Make(new CitrixOptions { Controllers = ["far.corp.local", "near.corp.local"], Balancing = new BalancingOptions { Preferred = ["DC1"] } }, d);
        dir.SetDiscovered([new("far.corp.local", "Active", "1", "DC2"), new("near.corp.local", "Active", "1", "DC1")]);
        Assert.Equal("near.corp.local", dir.Order()[0]);
    }

    [Fact]
    public void Discovery_adds_controllers_inside_the_allowed_domain_only_and_survives_a_restart()
    {
        using var d = new TempDir();
        var o = new CitrixOptions { Controllers = ["ddc1.corp.local"], Discovery = new DiscoveryOptions { Enabled = true } };
        var dir = Make(o, d);
        var (added, removed, rejected) = dir.SetDiscovered(
        [
            new("ddc1.corp.local", "Active", "10.2507", "Z1"), new("ddc2.corp.local", "Active", "10.2507", "Z1"),
            new("evil.example.com", "Active", "1", null), new("ddc3.corp.local", "Failed", "1", null), new("bad name!.corp.local", "Active", null, null),
        ]);
        Assert.Equal((1, 0, 3), (added, removed, rejected));
        Assert.Equal(["ddc1.corp.local", "ddc2.corp.local"], dir.Names);
        Assert.Equal("config", dir.All[0].Source);
        Assert.Equal("discovered", dir.All[1].Source);

        var restarted = Make(o, d);                          // cache in the data folder
        Assert.Equal(["ddc1.corp.local", "ddc2.corp.local"], restarted.Names);

        Assert.Equal((0, 0, 0), restarted.SetDiscovered([]));   // an empty answer changes nothing
        Assert.Equal(2, restarted.Names.Count);
        var (a2, r2, _) = restarted.SetDiscovered([new("ddc1.corp.local", "Active", "10.2507", "Z1")]);
        Assert.Equal((0, 1, 1), (a2, r2, 1));                // ddc2 left the site
    }

    [Fact]
    public void Bad_settings_are_rejected()
    {
        using var d = new TempDir();
        Assert.Throws<InvalidOperationException>(() => Make(new CitrixOptions { Controllers = ["a b"] }, d));
        Assert.Throws<InvalidOperationException>(() => Make(new CitrixOptions { Controllers = ["a"], Balancing = new BalancingOptions { Strategy = "Random" } }, d));
        Assert.Throws<InvalidOperationException>(() => Make(new CitrixOptions(), d));
        Assert.Equal(["boot"], Make(new CitrixOptions { Discovery = new DiscoveryOptions { Enabled = true, Bootstrap = "boot" } }, d).Names);
    }
}
