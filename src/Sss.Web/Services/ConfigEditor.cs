using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sss.Web.Services;

public record ConfigEdit(string Revision, Dictionary<string, JsonElement>? Changes, string? Reason);
public record EditField(string Path, string Target, JsonElement Value, JsonElement Schema);
public record EditorState(string Revision, bool Pending, bool Writable, DateTime? BackupUtc, List<EditField> Fields);
public class EditFailure(string message) : Exception(message);

public sealed class ConfigEditor
{
    private readonly string root, store, active;
    private readonly bool development;
    private readonly IConfigurationRoot configuration;
    private readonly IDataProtector protector;
    private readonly List<EditField> fields = [];
    private readonly object gate = new();
    private static readonly string[] Files = ["sss.config.json", "sss.local.json"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public ConfigEditor(string directory, bool dev, SssOptions options, IConfigurationRoot config, IDataProtectionProvider protection)
    {
        root = directory;
        store = Path.Combine(Path.GetFullPath(options.DataDirectory, root), "config-editor");
        protector = protection.CreateProtector("Sss.ConfigEditor.v1", root);
        development = dev;
        configuration = config;
        active = Revision();
        using var schema = JsonDocument.Parse(typeof(ConfigEditor).Assembly.GetManifestResourceStream("Sss.Schema")!);
        Collect("", schema.RootElement.GetProperty("properties").GetProperty("Sss"), JsonSerializer.SerializeToElement(options, Json));
    }

    private void Collect(string path, JsonElement schema, JsonElement value)
    {
        if (schema.TryGetProperty("properties", out var props))
        {
            foreach (var p in props.EnumerateObject())
                if (value.TryGetProperty(p.Name, out var item)) Collect(path == "" ? p.Name : path + ":" + p.Name, p.Value, item);
            return;
        }
        if (!(path is "RefreshSeconds" or "Citrix:Controllers" or "Citrix:Workers" or "Citrix:RequestTimeoutSeconds"
            or "Citrix:Balancing:Strategy" or "Citrix:Monitor:UseHttps" or "Citrix:Processes:Audience"
            or "Helpdesk:MessageTitle" or "Helpdesk:BulkAlertThreshold" or "Helpdesk:MaxSessions" or "Notify:Language"
            or "Environment:OfflineGeoIp" or "Environment:PreferOfflineGeoIp" or "Environment:Locations"
            or "Environment:MinClientVersion" or "Environment:HintOutdatedClient" or "Environment:LocationHistoryDays"
            or "Quality:RttWarnMs" or "Quality:RttCritMs" or "Quality:BandwidthWarnKbps" or "Quality:BandwidthCritKbps"
            or "Quality:LogonWarnSeconds" or "Quality:LogonCritSeconds" or "Quality:LoadWarn" or "Quality:LoadCrit"
            or "Overlap:Enabled" or "Overlap:Days" or "Overlap:MinMinutes" or "Overlap:SameDeliveryGroupOnly" or "Overlap:IgnoreDeliveryGroups"
            or "Trend:Enabled" or "Trend:RetentionDays" or "Trend:FailuresWarn"
            or "Alerts:Enabled" or "Alerts:CheckSeconds" or "Alerts:ConfirmMinutes" or "Alerts:Kinds" or "Alerts:MinLogons" or "Alerts:FailuresPerHour")) return;
        var key = "Sss:" + path;
        var sources = configuration.Providers.Where(p => p.TryGet(key, out _) || p.GetChildKeys([], key).Any()).ToList();
        var last = sources.LastOrDefault();
        if (last != null && last is not FileConfigurationProvider) return;
        if (value.ValueKind == JsonValueKind.Array && sources.Count > 1) return;
        fields.Add(new(path, last is FileConfigurationProvider fp && Path.GetFileName(fp.Source.Path) == Files[1] ? Files[1] : Files[0], value, schema.Clone()));
    }

    private string Revision() => string.Join("-", Files.Select(f => Path.Combine(root, f)).Select(p =>
        File.Exists(p) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "none"));
    private string Backup => Path.Combine(store, "previous.bin");
    public EditorState State()
    {
        lock (gate)
        {
            var rev = Revision();
            return new(rev, rev != active, Directory.Exists(store), File.Exists(Backup) ? File.GetLastWriteTimeUtc(Backup) : null, fields);
        }
    }

    private static void Check(JsonElement v, JsonElement schema, string path)
    {
        bool ok = schema.GetProperty("type").GetString() switch
        {
            "string" => v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= 512 && !v.GetString()!.Any(char.IsControl)
                && (!schema.TryGetProperty("enum", out var choices) || choices.EnumerateArray().Any(c => c.GetString() == v.GetString())),
            "boolean" => v.ValueKind is JsonValueKind.False or JsonValueKind.True,
            "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n >= 0 && n <= 10000000,
            "number" => v.ValueKind == JsonValueKind.Number && double.IsFinite(v.GetDouble()),
            "array" => v.ValueKind == JsonValueKind.Array && v.GetArrayLength() <= 1024,
            "object" => v.ValueKind == JsonValueKind.Object,
            _ => false
        };
        if (!ok) throw new EditFailure(path);
        if (v.ValueKind == JsonValueKind.Array)
            foreach (var item in v.EnumerateArray()) Check(item, schema.GetProperty("items"), path);
        if (v.ValueKind == JsonValueKind.Object)
            foreach (var item in v.EnumerateObject())
            {
                if (!schema.GetProperty("properties").TryGetProperty(item.Name, out var sub)) throw new EditFailure(path);
                Check(item.Value, sub, path);
            }
    }

    // IIS can run two workers during an overlapping recycle. Serialize updates across both.
    private FileStream LockFiles()
    {
        if (!Directory.Exists(store)) throw new EditFailure("readonly");
        var path = Path.Combine(store, "editor.lock");
        foreach (var item in Files.Select(f => Path.Combine(root, f)).Append(store).Append(Backup).Append(path))
        {
            var attributes = new FileInfo(item).Attributes;
            if (attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new EditFailure("readonly");
        }
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new EditFailure("conflict"); }
    }

    private record Snapshot(string Revision, string Target, byte[] Previous);
    private void Replace(string destination, byte[] bytes, string revision)
    {
        var temp = Path.Combine(store, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            if (Revision() != revision) throw new EditFailure("conflict");
            if (File.Exists(destination)) File.Replace(temp, destination, null);
            else File.Move(temp, destination);
        }
        finally { File.Delete(temp); }
    }

    public string Apply(string action, ConfigEdit edit)
    {
        lock (gate)
        {
            using var lease = action == "validate" ? null : LockFiles();
            var rev = Revision();
            if (edit.Revision != rev) throw new EditFailure("conflict");
            string target;
            byte[] candidate;
            if (action is "restore" or "activate")
            {
                if (!File.Exists(Backup)) throw new EditFailure("backup");
                var backup = JsonSerializer.Deserialize<Snapshot>(protector.Unprotect(File.ReadAllBytes(Backup)))!;
                if (backup.Revision != rev || !Files.Contains(backup.Target)) throw new EditFailure("conflict");
                target = backup.Target;
                candidate = action == "restore" ? backup.Previous : File.ReadAllBytes(Path.Combine(root, target));
                if (action == "activate" && active == rev) throw new EditFailure("conflict");
            }
            else
            {
                if (action is not ("validate" or "save") || rev != active || edit.Changes is not { Count: > 0 } changes) throw new EditFailure("conflict");
                var targets = changes.Keys.Select(k => fields.Find(f => f.Path == k)?.Target ?? throw new EditFailure("field")).Distinct().ToList();
                if (targets.Count != 1) throw new EditFailure("mixed");
                target = targets[0];
                var file = Path.Combine(root, target);
                if (!File.Exists(file)) throw new EditFailure("missing");
                var parsed = JsonNode.Parse(File.ReadAllText(file), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
                    new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (parsed is not JsonObject doc) throw new EditFailure("invalid");
                foreach (var (key, value) in changes)
                {
                    Check(value, fields.First(f => f.Path == key).Schema, key);
                    if (key == "Citrix:Controllers" && value.EnumerateArray().Any(v =>
                        !System.Text.RegularExpressions.Regex.IsMatch(v.GetString()!, @"^[a-zA-Z0-9._-]{1,253}$"))) throw new EditFailure(key);
                    if (key == "Citrix:Workers" && value.GetInt32() is < 1 or > 16 ||
                        key == "RefreshSeconds" && value.GetInt32() < 5) throw new EditFailure(key);
                    var keys = ("Sss:" + key).Split(':');
                    var node = doc;
                    foreach (var part in keys.SkipLast(1)) node = (node[part] ??= new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })).AsObject();
                    node[keys.Last()] = JsonNode.Parse(value.GetRawText());
                }
                candidate = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
            }
            var builder = new ConfigurationBuilder();
            var defaults = configuration.Providers.Where(p => p is not FileConfigurationProvider fp || !Files.Contains(Path.GetFileName(fp.Source.Path))).Reverse().ToArray();
            var values = new Dictionary<string, string?>();
            foreach (var entry in configuration.GetSection("Sss").AsEnumerable())
                foreach (var provider in defaults)
                    if (provider.TryGet(entry.Key, out var value)) { values[entry.Key] = value; break; }
            builder.AddInMemoryCollection(values);
            foreach (var fileName in Files)
            {
                var path = Path.Combine(root, fileName);
                if (fileName == target) builder.AddJsonStream(new MemoryStream(candidate));
                else if (File.Exists(path)) builder.AddJsonStream(new MemoryStream(File.ReadAllBytes(path)));
            }
            using var config = (ConfigurationRoot)builder.Build();
            var section = config.GetSection("Sss");
            var opts = section.Get<SssOptions>() ?? throw new EditFailure("invalid");
            var error = ConfigValidator.Validate(opts, section, development).FirstOrDefault(f => f.Level == "error");
            if (error != null) throw new EditFailure(error.Message.StartsWith("Sss:") ? error.Message.Split(' ')[0] : "invalid");
            if (action is "save" or "restore")
            {
                var file = Path.Combine(root, target);
                var parts = rev.Split('-');
                parts[Array.IndexOf(Files, target)] = Convert.ToHexString(SHA256.HashData(candidate));
                var snapshot = new Snapshot(string.Join("-", parts), target, File.ReadAllBytes(file));
                var previousBackup = File.Exists(Backup) ? File.ReadAllBytes(Backup) : null;
                Replace(Backup, protector.Protect(JsonSerializer.SerializeToUtf8Bytes(snapshot)), rev);
                try { Replace(file, candidate, rev); }
                catch
                {
                    if (Revision() == rev)
                    {
                        if (previousBackup == null) File.Delete(Backup);
                        else Replace(Backup, previousBackup, rev);
                    }
                    throw;
                }
            }
            return target;
        }
    }
}
