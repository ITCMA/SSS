using System.Net;
using Sss.Web.Audit;
using Sss.Web.Citrix;
using Sss.Web.Services;
using Sss.Web.Providers;

namespace Sss.Tests;

public class PublicAddressTests
{
    [Theory]
    [InlineData("https://hooks.demo.local/services/T000/B000/secretkey", "https://hooks.demo.local/…")]
    [InlineData("https://user:password@siem.demo.local:8088/in?token=abc", "https://siem.demo.local:8088/…")]
    [InlineData("https://siem.demo.local", "https://siem.demo.local")]
    [InlineData("not an address", "…")]
    public void A_webhook_address_is_shown_without_its_keys(string url, string shown) => Assert.Equal(shown, HttpSink.PublicAddress(url));
}

[Collection("Api")]
public class HardeningApiTests : IClassFixture<HelpdeskOnFactory>
{
    private readonly HelpdeskOnFactory _f;
    private readonly HttpClient _c;
    public HardeningApiTests(HelpdeskOnFactory f) { _f = f; _c = f.NewClient(); }

    [Theory]
    [InlineData("/api/helpdesk/insights", "helpdesk:insights")]
    [InlineData("/api/helpdesk/insights/map", "helpdesk:map")]
    [InlineData("/api/helpdesk/insights/records?kind=faults", "helpdesk:records")]
    [InlineData("/api/helpdesk/insights/machine?name=rds-01", "helpdesk:machine")]
    public async Task Helpdesk_views_that_name_users_are_audited(string url, string action)
    {
        await _c.GetAsync(url);
        Assert.Contains($"\"action\":\"{action}\"", string.Concat(Directory.GetFiles(_f.AuditDir).Select(File.ReadAllText)));
    }

    [Fact]
    public async Task The_summary_of_a_user_is_audited_with_that_user()
    {
        var r = await _c.GetAsync($"/api/helpdesk/users/summary?sid={MockSessionProvider.OtherSid}");
        Assert.NotEqual(HttpStatusCode.BadRequest, r.StatusCode);
        var lines = Directory.GetFiles(_f.AuditDir).SelectMany(File.ReadAllLines);
        Assert.Contains(lines, l => l.Contains("\"action\":\"helpdesk:user-summary\"") && l.Contains(MockSessionProvider.OtherSid));
    }

    [Theory]
    [InlineData("cross-site", HttpStatusCode.Forbidden)]
    [InlineData("same-site", HttpStatusCode.Forbidden)]
    [InlineData("same-origin", HttpStatusCode.OK)]
    [InlineData("none", HttpStatusCode.OK)]
    public async Task The_api_answers_no_request_a_foreign_website_started(string site, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/helpdesk/live");
        request.Headers.Add("Sec-Fetch-Site", site);
        Assert.Equal(expected, (await _c.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("DEMO\\o'neil")]
    [InlineData("DEMO\\x")]
    public async Task A_launch_user_the_search_does_not_take_stays_in_the_list_by_name(string name)
    {
        var monitor = new ODataMonitorClient(new HttpClient(), new CitrixOptions { Controllers = ["ddc01.demo.local"] });
        var user = await InsightsService.LaunchUserAsync(monitor, name, default);
        Assert.Equal((name, ""), (user.Name, user.Sid));
    }

    [Fact]
    public async Task A_user_gets_no_technical_notes_of_the_vda_in_the_hdx_view()
    {
        var sessions = await (await _c.GetAsync("/api/sessions?range=24h")).Json();
        var uid = sessions.GetProperty("live").EnumerateArray().First().GetProperty("uid").GetString()!;
        var live = (await (await _c.GetAsync($"/api/sessions/{uid}/hdx")).Json()).GetProperty("live");
        Assert.Equal(0, live.GetProperty("notes").GetArrayLength());
        Assert.Equal(0, live.GetProperty("drives").GetArrayLength());
    }
}
