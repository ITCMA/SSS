using Microsoft.Extensions.Configuration.Json;
using System.Text.Json;

namespace Sss.Web.Services;

/// <summary>Loads the optional service-writable layer only after validating the exact bytes that will be bound.</summary>
public static class ManagedConfiguration
{
    public const string FileName = "sss.managed.json";
    private const int MaxBytes = 64 * 1024;
    private static readonly Dictionary<string, (int Min, int Max)> Integers = new(StringComparer.Ordinal)
    {
        ["RefreshSeconds"] = (5, 600), ["Helpdesk:MaxSessions"] = (1, 2000),
        ["Helpdesk:BulkAlertThreshold"] = (0, 2000), ["Quality:RttWarnMs"] = (0, 60000),
        ["Quality:RttCritMs"] = (0, 60000), ["Quality:BandwidthWarnKbps"] = (0, 10000000),
        ["Quality:BandwidthCritKbps"] = (0, 10000000), ["Quality:LogonWarnSeconds"] = (0, 3600),
        ["Quality:LogonCritSeconds"] = (0, 3600), ["Quality:LoadWarn"] = (0, 10000),
        ["Quality:LoadCrit"] = (0, 10000), ["Overlap:Days"] = (1, 90), ["Overlap:MinMinutes"] = (0, 1440)
    };

    private static bool Boolean(string key) => key is "Environment:HintOutdatedClient" or "Overlap:Enabled" or "Overlap:SameDeliveryGroupOnly";
    internal static bool Allows(string key) => Integers.ContainsKey(key) || Boolean(key);
    internal static (int Min, int Max)? Bounds(string key) => Integers.TryGetValue(key, out var bounds) ? bounds : null;

    internal static string PathFor(string root, string data) => Path.Combine(Path.GetFullPath(data, root), "config", FileName);

    internal static byte[] Read(string path)
    {
        if (Redirected(path) || Redirected(Path.GetDirectoryName(path)!)) throw new FormatException("Managed configuration uses a redirected path.");
        if (!File.Exists(path)) return """{"Sss":{}}"""u8.ToArray();
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = input.Length;
        if (length > MaxBytes) throw new FormatException("Managed configuration exceeds the size limit.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new FormatException("Managed configuration changed during read.");
        return bytes;
    }

    private static bool Redirected(string path) => new FileInfo(path).LinkTarget is not null ||
        (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    public static void Add(ConfigurationManager config, string root)
    {
        if (!config.GetValue<bool>("Sss:ManagedConfigEditor")) return;
        var path = PathFor(root, config["Sss:DataDirectory"] ?? "data");
        config.Sources.Add(ValidatedSource(Read(path)));
    }

    internal static IConfigurationSource ValidatedSource(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new FormatException("Managed configuration exceeds the size limit.");
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 5, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 || !root.TryGetProperty("Sss", out var section))
            throw new FormatException("Managed configuration must contain only an Sss object.");
        Walk(section, "");
        return new Source { Stream = new MemoryStream(bytes, writable: false) };
    }

    private static void Walk(JsonElement section, string prefix)
    {
        if (section.ValueKind != JsonValueKind.Object) throw new FormatException("Invalid managed configuration section.");
        foreach (var item in section.EnumerateObject())
        {
            if (item.Name.Contains(':')) throw new FormatException("Managed paths must use nested JSON objects.");
            var key = prefix + item.Name;
            if (Integers.TryGetValue(key, out var bounds) && item.Value.ValueKind == JsonValueKind.Number &&
                item.Value.TryGetInt32(out var number) && number >= bounds.Min && number <= bounds.Max) continue;
            if (Boolean(key) && item.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) continue;
            if (prefix == "" && item.Name is "Helpdesk" or "Quality" or "Environment" or "Overlap" && item.Value.ValueKind == JsonValueKind.Object)
            {
                Walk(item.Value, key + ":");
                continue;
            }
            throw new FormatException("A managed setting or its value is not permitted.");
        }
    }

    private sealed class Source : JsonStreamConfigurationSource
    {
        public override IConfigurationProvider Build(IConfigurationBuilder builder) => new Provider(this);
    }

    internal sealed class Provider(JsonStreamConfigurationSource source) : JsonStreamConfigurationProvider(source);
}
