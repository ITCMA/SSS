using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Sss.Web;
using Sss.Web.Audit;
using Sss.Web.Models;
using Sss.Web.Services;

namespace Sss.Tests;

public sealed class NextReleaseAdminTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly EphemeralDataProtectionProvider keys = new();

    [Theory]
    [InlineData("""{"Sss":{"Roles":{"AdminGroup":"owned"}}}""")]
    [InlineData("""{"Sss":{"Citrix":{"Controllers":["redirect.example"]}}}""")]
    [InlineData("""{"Sss":{"OnlineReleaseCheck":true}}""")]
    [InlineData("""{"Sss":{"DataDirectory":"elsewhere"}}""")]
    [InlineData("""{"Sss":{"RefreshSeconds":9,"refreshseconds":5}}""")]
    [InlineData("""{"Sss":{"Quality:RttWarnMs":40}}""")]
    [InlineData("""{"Sss":{"RefreshSeconds":1}}""")]
    [InlineData("""{"Sss":{"RefreshSeconds":"30"}}""")]
    [InlineData("""{"Sss":{"Overlap":[]}}""")]
    [InlineData("""{"Sss":{"Overlap":{"Days":30}},"Logging":{}}""")]
    public void Managed_source_rejects_non_allowlisted_paths_and_values(string content)
    {
        var failure = Record.Exception(() => ManagedConfiguration.ValidatedSource(Encoding.UTF8.GetBytes(content)));
        Assert.True(failure is FormatException or JsonException, failure?.ToString());
    }

    [Fact]
    public void Managed_mode_edits_and_restores_only_the_managed_file()
    {
        const string baseline = """{"Sss":{"ManagedConfigEditor":true,"RefreshSeconds":20}}""";
        var primary = Path.Combine(root.FullName, "sss.config.json");
        var managed = ManagedConfiguration.PathFor(root.FullName, "data");
        root.CreateSubdirectory("data/config");
        root.CreateSubdirectory("data/config-editor-managed");
        File.WriteAllText(primary, baseline);
        File.WriteAllText(managed, """{"Sss":{"RefreshSeconds":30}}""");

        ConfigEditor Open()
        {
            var configuration = new ConfigurationManager();
            configuration.SetBasePath(root.FullName);
            configuration.AddJsonFile("sss.config.json");
            ManagedConfiguration.Add(configuration, root.FullName);
            var options = configuration.GetSection("Sss").Get<SssOptions>()!;
            var effective = EffectiveConfig.Build(options, configuration).Single(row => row.Path == "RefreshSeconds");
            Assert.Equal(ManagedConfiguration.FileName, effective.Source);
            return new ConfigEditor(root.FullName, true, options, configuration, keys);
        }

        var editor = Open();
        var state = editor.State();
        Assert.All(state.Fields, field => Assert.Equal(ManagedConfiguration.FileName, field.Target));
        Assert.DoesNotContain(state.Fields, field => field.Path == "Citrix:Controllers");
        var changes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"RefreshSeconds":45}""");
        Assert.Equal(ManagedConfiguration.FileName, editor.Apply("save", new(state.Revision, changes, "test")));
        Assert.Equal("saved", editor.State().Status);
        Assert.Equal(baseline, File.ReadAllText(primary));
        Assert.Contains("45", File.ReadAllText(managed));

        editor = Open();
        editor.Apply("restore", new(editor.State().Revision, null, "test"));
        Assert.Equal("""{"Sss":{"RefreshSeconds":30}}""", File.ReadAllText(managed));
        Assert.Equal(baseline, File.ReadAllText(primary));
    }

    [Fact]
    public void Diagnostic_export_does_not_consume_free_form_check_metadata()
    {
        using var db = new OfflineCity(false, root.FullName, NullLogger<OfflineCity>.Instance);
        const string marker = @"EXAMPLE\alice internal.example 192.0.2.19 C:\internal\secret";
        var checks = new[]
        {
            new StatusCheck("controller", true, marker, marker),
            new StatusCheck(marker, false, marker, marker),
            new StatusCheck("retention", false, marker, marker)
        };
        var options = new SssOptions { DataDirectory = marker, Provider = marker };
        options.Citrix.Controllers = [marker];
        options.Environment.Locations = [new LocationOptions { Name = marker }];
        var export = DiagnosticExport.Create(options, checks, DateTimeOffset.UtcNow, true, db, new(TimeProvider.System));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(export));
        Assert.DoesNotContain("alice", json.RootElement.GetRawText());
        Assert.DoesNotContain("internal", json.RootElement.GetRawText());
        Assert.DoesNotContain("192.0.2.19", json.RootElement.GetRawText());
        Assert.Equal(2, json.RootElement.GetProperty("checks").EnumerateObject().Count());
    }

    [Fact]
    public void Audit_integrity_summary_contains_only_counts()
    {
        var clock = TimeProvider.System;
        var stream = new JsonlStream(root.FullName, "audit", clock, false);
        stream.Append("""{"message":"private test entry"}""");
        var time = clock.GetUtcNow();
        var summary = JsonSerializer.SerializeToElement(AdminSecurity.AuditIntegrity(stream, time));
        Assert.Equal(1, summary.GetProperty("checkedFiles").GetInt32());
        Assert.Equal(0, summary.GetProperty("failed").GetInt32());
        Assert.DoesNotContain("private", summary.GetRawText());
    }

    [Theory]
    [InlineData("1.0.6", "v1.0.7", true)]
    [InlineData("1.0.7-test1", "v1.0.7", true)]
    [InlineData("1.0.7", "v1.0.7", false)]
    [InlineData("1.0.8", "v1.0.7", false)]
    public void Checks_stable_release_order(string installed, string tag, bool expected) =>
        Assert.Equal(expected, ReleaseCheck.Compare(installed, tag).UpdateAvailable);

    [Fact]
    public void Regular_query_summary_counts_errors_and_uses_successful_query_latency()
    {
        var metrics = new CitrixRequestMetrics(TimeProvider.System);
        var timer = Stopwatch.StartNew();
        metrics.Record("broker", timer, true);
        metrics.Record("broker", timer, false, true);
        var broker = metrics.Snapshot()["broker"];
        Assert.Equal(2, broker.Samples);
        Assert.Equal(1, broker.Errors);
        Assert.Equal(1, broker.Timeouts);
        Assert.Equal(broker.MeanMs, broker.P95Ms);
    }

    [Fact]
    public async Task Release_check_ignores_nonstable_entries_and_caches_external_failures()
    {
        using var handler = new ReleaseResponse();
        using var http = new HttpClient(handler);
        var releases = new ReleaseCheck(http, TimeProvider.System);
        Assert.Null(await releases.LatestAsync(default));
        Assert.Null(await releases.LatestAsync(default));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class ReleaseResponse : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(new Uri("https://api.github.com/repos/ITCMA/SSS/releases/latest"), request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"tag_name":"v9.0.0","draft":false,"prerelease":true}""", Encoding.UTF8, "application/json")
            });
        }
    }

    public void Dispose() => root.Delete(true);
}


[Collection("Api")]
public sealed class NextReleaseApiTests
{
    private sealed class AdminFactory() : SssFactory(false, "Admin");

    [Fact]
    public async Task Admin_panels_return_summaries_and_online_checks_are_off_by_default()
    {
        using var factory = new AdminFactory();
        using var client = factory.NewClient();

        foreach (var endpoint in new[] { "security", "operations-summary", "connectivity/requests" })
        {
            using var response = await client.GetAsync("/api/helpdesk/" + endpoint);
            response.EnsureSuccessStatusCode();
        }
        using var diagnostic = await client.GetAsync("/api/helpdesk/diagnostics");
        diagnostic.EnsureSuccessStatusCode();
        Assert.Equal(2, (await diagnostic.Json()).GetProperty("format").GetInt32());
        using var updates = await client.GetAsync("/api/helpdesk/updates");
        Assert.False((await updates.Json()).GetProperty("online").GetBoolean());
        using var checkedVersion = await client.PostJson("/api/helpdesk/updates/check", new { });
        Assert.Equal(System.Net.HttpStatusCode.NotFound, checkedVersion.StatusCode);
    }
}
