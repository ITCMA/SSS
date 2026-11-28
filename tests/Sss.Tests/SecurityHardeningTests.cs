using System.Net;
using Sss.Web.Audit;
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
