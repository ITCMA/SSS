using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sss.Web.Services;

public record ConfigEdit(string Revision, Dictionary<string, JsonElement>? Changes, string? Reason, string? Snapshot = null);
public record EditField(string Path, string Target, JsonElement Value, JsonElement Schema, JsonElement Default, bool Explicit);
public record EditorState(string Revision, bool Pending, bool Writable, DateTime? BackupUtc, List<EditField> Fields, string Status, Dictionary<string, string> Resources, IReadOnlyList<ConfigVersion> History);
public record ConfigVersion(string Id, DateTime At, string Target, string? Actor, string[] Fields, bool Current);
public class EditFailure(string message) : Exception(message);

public sealed class ConfigEditor
{
    private readonly string root, store, stage, active;
    private readonly string? auditDirectory;
    private readonly int historyLimit, retentionDays;
    private readonly bool development;
    private readonly IConfigurationRoot configuration;
    private readonly IDataProtector protector;
    private readonly List<EditField> fields = [];
    private readonly object gate = new();
    private readonly string[] files;
    private readonly string? managedPath;
    private const string SharedFile = "sss.config.json", LocalFile = "sss.local.json";
    private string PathFor(string file) => file == ManagedConfiguration.FileName ? managedPath! : Path.Combine(root, file);
    private bool EditableTarget(string file) => managedPath is null ? files.Contains(file) : file == ManagedConfiguration.FileName;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public ConfigEditor(string directory, bool dev, SssOptions options, IConfigurationRoot config, IDataProtectionProvider protection, string? auditDirectory = null)
    {
        root = directory;
        this.auditDirectory = auditDirectory;
        managedPath = options.ManagedConfigEditor ? ManagedConfiguration.PathFor(root, options.DataDirectory) : null;
        files = managedPath is null ? [SharedFile, LocalFile] : [SharedFile, LocalFile, ManagedConfiguration.FileName];
        historyLimit = Math.Clamp(options.ConfigHistoryLimit, 1, 50);
        retentionDays = Math.Clamp(options.ConfigBackupRetentionDays, 1, 365);
        store = Path.Combine(Path.GetFullPath(options.DataDirectory, root), options.ManagedConfigEditor ? "config-editor-managed" : "config-editor");
        stage = Path.GetPathRoot(store)!.Equals(Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
            ? store : Path.TrimEndingDirectorySeparator(root) + ".editor-stage";
        protector = protection.CreateProtector("Sss.ConfigEditor.v1", root);
        development = dev;
        configuration = config;
        active = Revision();
        using var schema = JsonDocument.Parse(typeof(ConfigEditor).Assembly.GetManifestResourceStream("Sss.Schema")!);
        Collect("", schema.RootElement.GetProperty("properties").GetProperty("Sss"), JsonSerializer.SerializeToElement(options, Json), JsonSerializer.SerializeToElement(new SssOptions(), Json));
    }

    private void Collect(string path, JsonElement schema, JsonElement value, JsonElement defaults)
    {
        if (schema.TryGetProperty("properties", out var props))
        {
            foreach (var p in props.EnumerateObject())
                if (value.TryGetProperty(p.Name, out var item) && defaults.TryGetProperty(p.Name, out var fallback))
                    Collect(path == "" ? p.Name : path + ":" + p.Name, p.Value, item, fallback);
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
            or "Reports:Enabled" or "Reports:MaxPerUserPerDay" or "Reports:RetentionDays"
            or "Privacy:UserNamesInInsights" or "Privacy:UserNamesOnMap" or "Privacy:UserNamesInTrend" or "Privacy:TrendUserDays" or "Privacy:TrendMinPeople"
            or "Audit:RetentionDays" or "ConfigHistoryLimit" or "ConfigBackupRetentionDays"
            or "Trend:Enabled" or "Trend:RetentionDays" or "Trend:FailuresWarn"
            or "Alerts:Enabled" or "Alerts:CheckSeconds" or "Alerts:ConfirmMinutes" or "Alerts:Kinds" or "Alerts:MinLogons" or "Alerts:FailuresPerHour")) return;
        if (managedPath is not null)
        {
            if (!ManagedConfiguration.Allows(path)) return;
            var explicitValue = configuration.Providers.OfType<ManagedConfiguration.Provider>().Any(p => p.TryGet("Sss:" + path, out _));
            var fieldSchema = JsonNode.Parse(schema.GetRawText())!.AsObject();
            if (ManagedConfiguration.Bounds(path) is { } bounds)
            {
                fieldSchema["minimum"] = bounds.Min;
                fieldSchema["maximum"] = bounds.Max;
            }
            fields.Add(new(path, ManagedConfiguration.FileName, value, JsonSerializer.SerializeToElement(fieldSchema), defaults, explicitValue));
            return;
        }
        var key = "Sss:" + path;
        var sources = configuration.Providers.Where(p => p.TryGet(key, out _) || p.GetChildKeys([], key).Any()).ToList();
        var last = sources.LastOrDefault();
        if (last != null && last is not FileConfigurationProvider) return;
        if (value.ValueKind == JsonValueKind.Array && sources.Count > 1) return;
        var source = last is FileConfigurationProvider fp ? Path.GetFileName(fp.Source.Path) : null;
        if (source is not null && !files.Contains(source) && source is not ("appsettings.json" or "appsettings.Development.json")) return;
        fields.Add(new(path, source == LocalFile ? LocalFile : SharedFile, value, schema.Clone(), defaults, files.Contains(source)));
    }

    private string Revision() => string.Join("-", files.Select(PathFor).Select(p =>
        File.Exists(p) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "none"));
    private string Backup => Path.Combine(store, "previous.bin");
    private static bool Redirected(string path) => new FileInfo(path).LinkTarget is not null ||
        (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static bool ProbeDirectory(string path)
    {
        if (!Directory.Exists(path) || Redirected(path)) return false;
        try
        {
            using var probe = new FileStream(Path.Combine(path, Path.GetRandomFileName()), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string FileStatus(string path)
    {
        try
        {
            if (Redirected(path)) return "readonly";
            if (!File.Exists(path)) return "missing";
            using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            if (OperatingSystem.IsWindows())
            {
                // Check DELETE access as File.Replace also needs it. Opening the handle changes no contents.
                using var handle = OpenForDelete(path, 0x00010000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle.IsInvalid) return "readonly";
            }
            return "ready";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "readonly"; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW",
        ExactSpelling = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle OpenForDelete(string path, uint access,
        uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    private static bool BadFile(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or
        InvalidOperationException or FormatException or CryptographicException or ArgumentException or EditFailure;

    private Snapshot ReadSnapshot(string path)
    {
        if (Redirected(path)) throw new EditFailure("readonly");
        return JsonSerializer.Deserialize<Snapshot>(protector.Unprotect(File.ReadAllBytes(path))) ?? throw new EditFailure("backup");
    }

    private IEnumerable<FileInfo> Archives() => Directory.Exists(store) && !Redirected(store)
        ? new DirectoryInfo(store).EnumerateFiles("history-*.bin")
            .Where(f => Guid.TryParseExact(f.Name[8..^4], "N", out _) && !Redirected(f.FullName))
            .OrderByDescending(f => f.LastWriteTimeUtc)
        : [];

    public object Security()
    {
        var resources = State().Resources;
        return new
        {
            mode = managedPath is null ? "legacy" : "managed", resources,
            backupAcl = AdminSecurity.ConfigurationAccess(store, directory: true),
            fileAcls = files.ToDictionary(file => file, file => AdminSecurity.ConfigurationAccess(PathFor(file)))
        };
    }

    public EditorState State()
    {
        lock (gate)
        {
            var resources = files.ToDictionary(file => file, file => FileStatus(PathFor(file)));
            resources["backup"] = ProbeDirectory(store) && !Redirected(Backup) &&
                (!File.Exists(Backup) || FileStatus(Backup) == "ready") ? "ready" : "readonly";
            if (managedPath is null && stage != store) resources["stage"] = ProbeDirectory(stage) ? "ready" : "readonly";
            resources["audit"] = auditDirectory is null || ProbeDirectory(auditDirectory) ? "ready" : "readonly";
            try { protector.Unprotect(protector.Protect(new byte[] { 1 })); resources["keys"] = "ready"; }
            catch (Exception ex) when (BadFile(ex)) { resources["keys"] = "readonly"; }
            var rev = "";
            var status = "invalid";
            DateTime? backupUtc = null;
            List<ConfigVersion> history = [];
            try
            {
                rev = Revision();
                status = rev == active ? "active" : "external";
                if (rev != active) ValidateCandidate(null, null);
                foreach (var file in new[] { new FileInfo(Backup) }.Concat(Archives().Take(historyLimit - 1)))
                {
                    if (!file.Exists || (file.FullName != Backup && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-retentionDays))) continue;
                    try
                    {
                        var snapshot = ReadSnapshot(file.FullName);
                        var current = file.FullName == Backup && snapshot.Revision == rev;
                        if (current)
                        {
                            backupUtc = file.LastWriteTimeUtc;
                            if (status == "external") status = "saved";
                        }
                        if (snapshot.Id is { } id && snapshot.Keys is { } keys && !history.Any(h => h.Id == id))
                            history.Add(new(id, file.LastWriteTimeUtc, snapshot.Target, snapshot.Actor, keys, current));
                    }
                    catch (Exception ex) when (BadFile(ex))
                    {
                        if (file.FullName == Backup) resources["backup"] = "readonly";
                    }
                }
            }
            catch (Exception ex) when (BadFile(ex)) { status = "invalid"; }
            return new(rev, rev != active, resources.Values.Skip(files.Length).All(x => x == "ready") &&
                files.Any(x => EditableTarget(x) && resources[x] == "ready"), backupUtc, fields, status, resources, history);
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
        if (!Directory.Exists(store) || Redirected(store)) throw new EditFailure("readonly");
        var path = Path.Combine(store, "editor.lock");
        foreach (var item in files.Select(PathFor).Append(store).Append(Backup).Append(path))
        {
            var attributes = new FileInfo(item).Attributes;
            if (attributes != (FileAttributes)(-1) && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new EditFailure("readonly");
        }
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new EditFailure("conflict"); }
    }

    private record Snapshot(string Revision, string Target, byte[] Previous, string? Id = null, string? Actor = null, string[]? Keys = null);
    private void Replace(string destination, byte[] bytes, string revision)
    {
        var tempDir = destination == managedPath ? Path.GetDirectoryName(destination)! : files.Contains(Path.GetFileName(destination)) ? stage : store;
        if (Redirected(tempDir)) throw new EditFailure("readonly");
        var temp = Path.Combine(tempDir, Path.GetRandomFileName());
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
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static JsonObject Document(byte[] bytes) =>
        JsonNode.Parse(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? bytes.AsSpan(3) : bytes,
            new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
            }) as JsonObject ?? throw new EditFailure("invalid");

    private static JsonNode? ValueAt(JsonNode? node, string key)
    {
        foreach (var part in ("Sss:" + key).Split(':')) node = node?[part];
        return node;
    }

    private static void SetValue(JsonObject doc, string key, JsonNode? value)
    {
        var parts = ("Sss:" + key).Split(':');
        var node = doc;
        foreach (var part in parts.SkipLast(1))
        {
            if (node[part] is null && value is null) return;
            node = (node[part] ??= new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true })).AsObject();
        }
        if (value is null) node.Remove(parts[^1]);
        else node[parts[^1]] = value;
    }

    private void ValidateCandidate(string? target, byte[]? candidate)
    {
        var builder = new ConfigurationBuilder();
        var loaded = new HashSet<string>();
        foreach (var provider in configuration.Providers)
        {
            var name = provider is FileConfigurationProvider fp ? Path.GetFileName(fp.Source.Path) : null;
            if (provider is ManagedConfiguration.Provider) continue;
            if (files.Contains(name))
            {
                AddFile(name!);
                continue;
            }
            builder.AddInMemoryCollection(configuration.GetSection("Sss").AsEnumerable()
                .Select(x => x.Key).Where(k => provider.TryGet(k, out _)).Select(k =>
                {
                    provider.TryGet(k, out var value);
                    return KeyValuePair.Create(k, value);
                }));
        }
        foreach (var name in files) AddFile(name);
        using var config = (ConfigurationRoot)builder.Build();
        var section = config.GetSection("Sss");
        var options = section.Get<SssOptions>() ?? new SssOptions();
        var error = ConfigValidator.Validate(options, section, development).FirstOrDefault(f => f.Level == "error");
        if (error != null) throw new EditFailure(error.Message.StartsWith("Sss:") ? error.Message.Split(' ')[0] : "invalid");

        void AddFile(string name)
        {
            if (!loaded.Add(name)) return;
            var path = PathFor(name);
            if (name == ManagedConfiguration.FileName)
            {
                builder.Add(ManagedConfiguration.ValidatedSource(name == target ? candidate! : ManagedConfiguration.Read(path)));
                return;
            }
            if (Redirected(path)) throw new EditFailure("readonly");
            if (name == target) builder.AddJsonStream(new MemoryStream(candidate!));
            else if (File.Exists(path)) builder.AddJsonStream(new MemoryStream(File.ReadAllBytes(path)));
        }
    }

    public object Compare(string id, string revision, string? otherId = null)
    {
        lock (gate)
        {
            if (Revision() != revision) throw new EditFailure("conflict");
            var snapshot = FindSnapshot(id);
            if (!EditableTarget(snapshot.Target)) throw new EditFailure("backup");
            var before = Document(snapshot.Previous);
            var other = otherId is null ? null : FindSnapshot(otherId);
            if (other is not null && other.Target != snapshot.Target) throw new EditFailure("mixed");
            var current = Document(other?.Previous ?? File.ReadAllBytes(PathFor(snapshot.Target)));
            return (snapshot.Keys ?? []).Concat(other?.Keys ?? []).Distinct().Where(k => fields.Any(f => f.Path == k)).Select(k =>
            {
                var old = ValueAt(before, k);
                var now = ValueAt(current, k);
                return new { path = k, current = now, previous = old, changed = !JsonNode.DeepEquals(old, now) };
            }).ToArray();
        }
    }

    public void CleanHistory()
    {
        if (!Directory.Exists(store) || Redirected(store)) return;
        lock (gate)
        {
            using var lease = LockFiles();
            foreach (var file in Archives().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-retentionDays))
                .Concat(Archives().Skip(historyLimit - 1)).DistinctBy(f => f.FullName)) file.Delete();
            if (File.Exists(Backup) && File.GetLastWriteTimeUtc(Backup) < DateTime.UtcNow.AddDays(-retentionDays) &&
                ReadSnapshot(Backup).Revision != Revision()) File.Delete(Backup);
        }
    }

    private Snapshot FindSnapshot(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new EditFailure("backup");
        foreach (var file in new[] { Backup, Path.Combine(store, "history-" + id + ".bin") })
        {
            if (!File.Exists(file) || (file != Backup && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-retentionDays))) continue;
            var snapshot = ReadSnapshot(file);
            if (snapshot.Id == id) return snapshot;
        }
        throw new EditFailure("backup");
    }

    private static object? SafeAuditValue(string path, JsonNode? value) =>
        value?.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False ||
        path is "Citrix:Balancing:Strategy" or "Notify:Language" ? value : value is null ? null : "••••••";

    public string Apply(string action, ConfigEdit edit, string? operation = null, string? actor = null,
        Action<string, string>? intent = null)
    {
        lock (gate)
        {
            using var lease = action is "validate" or "validate-external" ? null : LockFiles();
            var rev = Revision();
            if (edit.Revision != rev) throw new EditFailure("conflict");
            if (action == "validate-external")
            {
                ValidateCandidate(null, null);
                return string.Join(", ", files);
            }

            string target;
            byte[] candidate;
            byte[] previous;
            string[] keys;
            if (action is "restore" or "activate")
            {
                if (!File.Exists(Backup)) throw new EditFailure("backup");
                var backup = edit.Snapshot is { } id && action == "restore" ? FindSnapshot(id) : ReadSnapshot(Backup);
                if (!EditableTarget(backup.Target)) throw new EditFailure("backup");
                if (edit.Snapshot is null && backup.Revision != rev) throw new EditFailure("conflict");
                target = backup.Target;
                previous = File.ReadAllBytes(PathFor(target));
                keys = backup.Keys ?? [];
                candidate = previous;
                if (action == "activate" && active == rev) throw new EditFailure("conflict");
                if (action == "restore")
                {
                    if (backup.Revision == rev) candidate = backup.Previous;
                    else
                    {
                        if (rev != active) throw new EditFailure("conflict");
                        var doc = Document(previous);
                        var before = Document(backup.Previous);
                        keys = keys.Where(k => fields.Any(f => f.Path == k && f.Target == target)).ToArray();
                        if (keys.Length == 0) throw new EditFailure("field");
                        foreach (var key in keys) SetValue(doc, key, ValueAt(before, key)?.DeepClone());
                        candidate = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
                    }
                }
            }
            else
            {
                if (action is not ("validate" or "save") || rev != active || edit.Changes is not { Count: > 0 } changes) throw new EditFailure("conflict");
                keys = changes.Keys.ToArray();
                var targets = keys.Select(k => fields.Find(f => f.Path == k)?.Target ?? throw new EditFailure("field")).Distinct().ToList();
                if (targets.Count != 1) throw new EditFailure("mixed");
                target = targets[0];
                var file = PathFor(target);
                if (Redirected(file)) throw new EditFailure("readonly");
                if (!File.Exists(file)) throw new EditFailure("missing");
                previous = File.ReadAllBytes(file);
                var doc = Document(previous);
                foreach (var (key, value) in changes)
                {
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        SetValue(doc, key, null);
                        continue;
                    }
                    Check(value, fields.First(f => f.Path == key).Schema, key);
                    if (key == "Citrix:Controllers" && value.EnumerateArray().Any(v =>
                        !System.Text.RegularExpressions.Regex.IsMatch(v.GetString()!, @"^[a-zA-Z0-9._-]{1,253}$"))) throw new EditFailure(key);
                    if (key == "Citrix:Workers" && value.GetInt32() is < 1 or > 16 ||
                        key == "RefreshSeconds" && value.GetInt32() < 5) throw new EditFailure(key);
                    SetValue(doc, key, JsonNode.Parse(value.GetRawText()));
                }
                candidate = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
            }

            ValidateCandidate(target, candidate);
            if (action == "validate") return target;
            var oldDoc = Document(previous);
            var newDoc = Document(candidate);
            var diff = keys.Select(key => (Key: key, Before: ValueAt(oldDoc, key), After: ValueAt(newDoc, key)))
                .Where(x => !JsonNode.DeepEquals(x.Before, x.After)).Select(x => new
                {
                    field = x.Key, before = SafeAuditValue(x.Key, x.Before), after = SafeAuditValue(x.Key, x.After)
                });
            intent?.Invoke(target, JsonSerializer.Serialize(diff));
            if (action is "save" or "restore")
            {
                var file = PathFor(target);
                if (FileStatus(file) != "ready") throw new EditFailure("readonly");
                var parts = rev.Split('-');
                parts[Array.IndexOf(files, target)] = Convert.ToHexString(SHA256.HashData(candidate));
                var snapshot = new Snapshot(string.Join("-", parts), target, previous,
                    operation ?? Guid.NewGuid().ToString("N"), actor, keys);
                var previousBackup = File.Exists(Backup) ? File.ReadAllBytes(Backup) : null;
                if (previousBackup is not null && ReadSnapshot(Backup) is { Id: { } oldId } && Guid.TryParseExact(oldId, "N", out _))
                {
                    var archive = Path.Combine(store, "history-" + oldId + ".bin");
                    if (Redirected(archive)) throw new EditFailure("readonly");
                    if (!File.Exists(archive))
                    {
                        Replace(archive, previousBackup, rev);
                        File.SetLastWriteTimeUtc(archive, File.GetLastWriteTimeUtc(Backup));
                    }
                }
                foreach (var expired in Archives().Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-retentionDays))
                    .Concat(Archives().Skip(historyLimit - 1)).DistinctBy(f => f.FullName)) expired.Delete();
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
