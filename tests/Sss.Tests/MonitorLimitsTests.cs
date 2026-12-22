using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Sss.Web.Citrix;

namespace Sss.Tests;

/// <summary>What a real Monitor does and a friendly stub does not: it refuses long filters, and it keeps records of machines that are gone.</summary>
public class MonitorLimitsTests
{
    /// <summary>Answers like the OData service: 400 for a filter with more than 20 "eq" terms, else one row per listed id.</summary>
    private sealed class Monitor(Func<string, string, string> rows) : HttpMessageHandler
    {
        public List<int> Terms { get; } = [];
        public int Refused;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("$metadata")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            var terms = Regex.Matches(query, @" eq ").Count;
            Terms.Add(terms);
            if (terms > 20) { Refused++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)); }
            var set = request.RequestUri.AbsolutePath.Split('/')[^1];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"value":[{{rows(set, query)}}]}""", Encoding.UTF8, "application/json") });
        }
    }

    private static (ODataMonitorClient, Monitor) Make(Func<string, string, string> rows)
    {
        var o = new CitrixOptions { Controllers = ["ddc.demo.local"] };
        var h = new Monitor(rows);
        return (new ODataMonitorClient(new HttpClient(h) { BaseAddress = ODataMonitorClient.BuildBaseAddress(o) }, o), h);
    }

    [Fact]
    public async Task Many_users_are_asked_for_in_groups_the_service_accepts()
    {
        var (client, monitor) = Make((_, query) => string.Join(',', Regex.Matches(query, @"Id eq (\d+)").Select(m =>
            $$"""{"Id":{{m.Groups[1].Value}},"Sid":"S-1-5-21-1-1-1-{{m.Groups[1].Value}}","UserName":"user{{m.Groups[1].Value}}","Domain":"DEMO"}""")));

        var users = await client.GetUsersByIdAsync(Enumerable.Range(1, 100).Select(i => (long)i), default);

        Assert.Equal(100, users.Count);
        Assert.Equal(@"DEMO\user77", users[77].Name);
        Assert.Equal(0, monitor.Refused);
    }

    [Fact]
    public async Task Records_of_many_sessions_are_counted_in_groups_the_service_accepts()
    {
        var (client, monitor) = Make((_, _) => "");
        var keys = Enumerable.Range(1, 60).Select(_ => Guid.NewGuid().ToString()).ToList();

        await client.GetSessionsByKeyAsync(keys, default);

        Assert.Equal(60, monitor.Terms.Sum());
        Assert.Equal(0, monitor.Refused);
    }

    [Fact]
    public async Task Machines_that_are_gone_are_not_listed()
    {
        var (client, _) = Make((set, _) => set != "Machines" ? "" : """
            {"Id":"11111111-0000-0000-0000-000000000001","DnsName":"vda-01.demo.local","LifecycleState":0},
            {"Id":"22222222-0000-0000-0000-000000000002","LifecycleState":3,"IsInMaintenanceMode":true},
            {"Id":"33333333-0000-0000-0000-000000000003","DnsName":"old.demo.local","LifecycleState":1},
            {"Id":"44444444-0000-0000-0000-000000000004","LifecycleState":0},
            {"Id":"55555555-0000-0000-0000-000000000005","HostedMachineName":"vda-05"}
            """);

        var machines = await client.GetMachinesAsync(default);

        Assert.Equal(["vda-01.demo.local", "vda-05"], machines.Select(m => m.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // a site that refuses to expand the application still gets the times
    public async Task Published_applications_of_a_session_are_named(bool expands)
    {
        var (client, _) = Make((set, query) => set switch
        {
            "Users" => """{"Id":4320}""",
            "Sessions" => """{"SessionKey":"11111111-1111-1111-1111-111111111111","StartDate":"2026-12-22T12:00:00Z"}""",
            "ApplicationInstances" when query.Contains("$expand=Application") && !expands => throw new HttpRequestException("refused"),
            // without $expand the service sends the ids only
            "ApplicationInstances" when !query.Contains("$expand=Application") => """{"ApplicationId":"aaaaaaaa-0000-0000-0000-000000000001","StartDate":"2026-12-22T12:10:00Z"}""",
            "ApplicationInstances" => """
                {"ApplicationId":"aaaaaaaa-0000-0000-0000-000000000001","StartDate":"2026-12-22T12:10:00Z","EndDate":"2026-12-22T12:12:00Z","CreatedDate":"2026-12-22T12:10:00Z","Application":{"PublishedName":"Mail","Name":"Mail (internal)"}},
                {"ApplicationId":"aaaaaaaa-0000-0000-0000-000000000002","StartDate":"2026-12-22T12:20:00Z","Application":{"Name":"Editor"}}
                """,
            _ => "",
        });

        var details = await client.GetDetailsAsync("S-1-5-21-1-1-1-1001", "11111111-1111-1111-1111-111111111111", true, default);

        var rows = details!.Tables.Single(t => t.Id == "applications").Rows;
        var first = rows[0].ToDictionary(i => i.Key, i => i.Value);
        Assert.Equal(expands ? ["Application", "StartDate"] : ["StartDate"], first.Keys);
        if (expands) Assert.Equal(["Editor", "Mail"], rows.Select(r => r[0].Value));
    }
}
