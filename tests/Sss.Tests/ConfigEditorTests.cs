using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Sss.Web;
using Sss.Web.Services;
using System.Text.Json;

namespace Sss.Tests;

[Collection("Api")]
public class ConfigEditorTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly EphemeralDataProtectionProvider keys = new();
    private const string Original = """{"Sss":{"RefreshSeconds":30,"Secret":"hidden"}}""";
    private string FileName => Path.Combine(root, "sss.config.json");
    public ConfigEditorTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "data", "config-editor"));
        File.WriteAllText(FileName, Original);
        File.WriteAllText(Path.Combine(root, "sss.local.json"), """{"Sss":{"Helpdesk":{"MessageTitle":"Before"}}}""");
    }
    private ConfigEditor Open()
    {
        var config = new ConfigurationBuilder().SetBasePath(root).AddJsonFile("sss.config.json").AddJsonFile("sss.local.json").Build();
        return new(root, true, config.GetSection("Sss").Get<SssOptions>()!, config, keys);
    }
    private static ConfigEdit Edit(ConfigEditor editor, string changes = "{}") =>
        new(editor.State().Revision, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(changes), "test");

    [Fact]
    public void SaveAndRestoreAcrossRestart()
    {
        var editor = Open();
        Assert.DoesNotContain("hidden", JsonSerializer.Serialize(editor.State()));
        var edit = Edit(editor, """{"RefreshSeconds":45,"Environment:Locations":[{"Name":"Site","Networks":["192.0.2.0/24"],"Kind":"Office"}]}""");
        editor.Apply("validate", edit);
        Assert.Equal(Original, File.ReadAllText(FileName));
        editor.Apply("save", edit);
        Assert.True(editor.State().Pending);
        Assert.Contains("hidden", File.ReadAllText(FileName));
        Assert.Throws<EditFailure>(() => editor.Apply("save", edit));
        editor.Apply("activate", Edit(editor));
        var restarted = Open();
        Assert.False(restarted.State().Pending);
        restarted.Apply("restore", Edit(restarted));
        Assert.Equal(Original, File.ReadAllText(FileName));
    }

    [Fact]
    public void LocalOverrideAndExternalConflict()
    {
        var editor = Open();
        var edit = Edit(editor, """{"Helpdesk:MessageTitle":"After"}""");
        Assert.Equal("sss.local.json", editor.Apply("save", edit));
        Assert.Equal(Original, File.ReadAllText(FileName));
        File.AppendAllText(FileName, " ");
        Assert.Throws<EditFailure>(() => editor.Apply("restore", Edit(editor)));
    }

    [Theory]
    [InlineData("""{"Roles:AdminGroup":"x"}""")]
    [InlineData("""{"Citrix:Workers":17}""")]
    [InlineData("""{"RefreshSeconds":"abc"}""")]
    [InlineData("""{"Helpdesk:MessageTitle":"x","RefreshSeconds":50}""")]
    [InlineData("""{"Environment:Locations":[{"Name":"A","Networks":["bad"]}]}""")]
    [InlineData("""{"Environment:Locations":[{"Name":"A","Networks":["192.0.2.0/24"],"Latitude":91}]}""")]
    [InlineData("""{"Citrix:Balancing:Strategy":"bad"}""")]
    public void RejectsInvalidChange(string patch)
    {
        var editor = Open();
        Assert.Throws<EditFailure>(() => editor.Apply("save", Edit(editor, patch)));
        Assert.Equal(Original, File.ReadAllText(FileName));
    }

    [Fact]
    public async Task LegacyHelpdeskCannotWrite()
    {
        using var factory = new HelpdeskOnFactory();
        using var c = factory.NewClient();
        var result = await c.PostJson("/api/helpdesk/config/save", new { revision = "test", reason = "test" });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, result.StatusCode);
    }
    private sealed class AdminFactory() : SssFactory(false, "Admin");

    [Fact]
    public async Task InstalledReleaseNotesAreServedFromTheApplicationAssembly()
    {
        using var factory = new AdminFactory();
        using var client = factory.NewClient();
        using var response = await client.GetAsync("/api/helpdesk/release-notes");
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var version = typeof(AppInfo).Assembly.GetName().Version!.ToString(3);
        Assert.Contains("# SSS " + version, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AdminReadsSchemaButNeedsReasonAndCsrf()
    {
        const string key = "Sss__Roles__AdminGroup";
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, @"EXAMPLE\Admins");
            using var factory = new AdminFactory();
            using var c = factory.NewClient();
            var response = await c.GetAsync("/api/helpdesk/config/editor");
            response.EnsureSuccessStatusCode();
            var data = await response.Json();
            Assert.Contains(data.GetProperty("fields").EnumerateArray(), f => f.GetProperty("path").GetString() == "Environment:Locations");
            var body = new { revision = data.GetProperty("revision").GetString() };
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await c.PostJson("/api/helpdesk/config/save", body)).StatusCode);
            Assert.False((await c.PostJson("/api/helpdesk/config/activate", body, false)).IsSuccessStatusCode);
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }

    [Fact]
    public void TamperedBackupIsRejected()
    {
        var editor = Open();
        editor.Apply("save", Edit(editor, """{"RefreshSeconds":60}"""));
        var saved = File.ReadAllText(FileName);
        var file = Path.Combine(root, "data", "config-editor", "previous.bin");
        Assert.DoesNotContain("hidden", File.ReadAllText(file));
        File.WriteAllText(file, "{}");
        Assert.Throws<System.Security.Cryptography.CryptographicException>(() => editor.Apply("restore", Edit(editor)));
        Assert.Equal(saved, File.ReadAllText(FileName));
    }

    [Fact]
    public void ReadOnlyAllowsValidationOnly()
    {
        Directory.Delete(Path.Combine(root, "data", "config-editor"));
        var editor = Open();
        var edit = Edit(editor, """{"Citrix:Controllers":["controller.example.org"],"Environment:OfflineGeoIp":true}""");
        editor.Apply("validate", edit);
        Assert.Throws<EditFailure>(() => editor.Apply("save", edit));
        Assert.Equal(Original, File.ReadAllText(FileName));
    }

    [Fact]
    public void SecondWorkerCannotOverwriteDuringSave()
    {
        var editor = Open();
        using var lease = File.Open(Path.Combine(root, "data", "config-editor", "editor.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var edit = Edit(editor, """{"RefreshSeconds":60}""");
        Assert.Equal("conflict", Assert.Throws<EditFailure>(() => editor.Apply("save", edit)).Message);
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.Null(editor.State().BackupUtc);
    }

    [Fact]
    public void RefusesRedirectedConfiguration()
    {
        if (OperatingSystem.IsWindows()) return; // Windows test workers may not have symlink privileges.
        var target = Path.Combine(root, "other.json");
        File.Move(FileName, target);
        File.CreateSymbolicLink(FileName, target);
        var editor = Open();
        Assert.Throws<EditFailure>(() => editor.Apply("save", Edit(editor, """{"RefreshSeconds":45}""")));
        Assert.Equal(Original, File.ReadAllText(target));
        Assert.NotNull(new FileInfo(FileName).LinkTarget);
    }

    [Fact]
    public void AddAndRemoveFieldsPreserveUnmanagedContentAndAllowJsonComments()
    {
        File.WriteAllText(FileName, """{"Sss":{/* comment */"RefreshSeconds":30,"Secret":"hidden",}}""");
        var editor = Open();
        editor.Apply("save", Edit(editor, """{"RefreshSeconds":null,"Citrix:Controllers":["controller.example"]}"""));
        Assert.Equal("saved", editor.State().Status);
        using var doc = JsonDocument.Parse(File.ReadAllText(FileName));
        var sss = doc.RootElement.GetProperty("Sss");
        Assert.False(sss.TryGetProperty("RefreshSeconds", out _));
        Assert.Equal("hidden", sss.GetProperty("Secret").GetString());
        Assert.Equal("controller.example", sss.GetProperty("Citrix").GetProperty("Controllers")[0].GetString());
    }

    [Fact]
    public void ExternalChangesCanBeValidatedAndAreNeverOfferedForEditorRestart()
    {
        var editor = Open();
        File.WriteAllText(FileName, """{"Sss":{"RefreshSeconds":20}}""");
        Assert.Equal("external", editor.State().Status);
        Assert.Null(editor.State().BackupUtc);
        editor.Apply("validate-external", Edit(editor));
        Assert.Throws<EditFailure>(() => editor.Apply("activate", Edit(editor)));
        File.WriteAllText(FileName, "{");
        Assert.Equal("invalid", editor.State().Status);
    }

    [Fact]
    public void IntentIsAuditedBeforeWritingAndHistoricalRestoreChangesOnlyItsFields()
    {
        var editor = Open();
        var initial = Edit(editor, """{"RefreshSeconds":35}""");
        Assert.Throws<EditFailure>(() => editor.Apply("save", initial, intent: (_, _) => throw new EditFailure("audit")));
        Assert.Equal(Original, File.ReadAllText(FileName));
        Assert.Empty(editor.State().History);
        editor.Apply("save", initial, actor: "Admin", intent: (_, diff) =>
        {
            Assert.Contains("\"before\":30", diff);
            Assert.DoesNotContain("hidden", diff);
        });
        var first = Assert.Single(editor.State().History);
        File.WriteAllText(FileName, """{"Sss":{"RefreshSeconds":35,"Secret":"changed outside"}}""");
        editor = Open();
        editor.Apply("save", Edit(editor, """{"RefreshSeconds":40}"""));
        editor = Open();
        Assert.Contains(editor.State().History, version => version.Id == first.Id);
        editor.Apply("restore", Edit(editor) with { Snapshot = first.Id });
        Assert.Contains("changed outside", File.ReadAllText(FileName));
        Assert.Equal(30, JsonDocument.Parse(File.ReadAllText(FileName)).RootElement.GetProperty("Sss").GetProperty("RefreshSeconds").GetInt32());
    }

    [Fact]
    public void FarmValidationRejectsSchemaErrorsAndChecksTargetOverrides()
    {
        var candidate = Path.Combine(root, "candidate.json");
        var local = Path.Combine(root, "sss.local.json");
        File.WriteAllText(candidate, """{"Sss":{"RefreshSeconds":50,}}""");
        Assert.Equal(0, ConfigCli.Run(["--rollout-check", candidate], TextWriter.Null, root));
        File.WriteAllText(candidate, """{"Sss":{"RefreshSeconds":"50"}}""");
        Assert.NotEqual(0, ConfigCli.Run(["--rollout-check", candidate], TextWriter.Null, root));
        File.WriteAllText(candidate, """{"Sss":{"RefreshSeconds":50}}""");
        File.WriteAllText(local, """{"Sss":{"RefreshSecods":50}}""");
        Assert.NotEqual(0, ConfigCli.Run(["--rollout-check", candidate], TextWriter.Null, root));
    }

    public void Dispose() => Directory.Delete(root, true);
}
