using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Sss.Web;
using Sss.Web.Services;

namespace Sss.Tests;

/// <summary>Every key of the published schema, one by one: written into a configuration it must arrive in the options exactly as written,
/// must not be reported as unknown, and must appear in the English and German documentation.</summary>
public class ConfigKeysTests
{
    private static string Docs(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "docs", "sss.config.schema.json"))) return Path.Combine(d.FullName, "docs", name);
        throw new InvalidOperationException("docs folder not found");
    }

    /// <summary>Leaf keys of the schema as configuration paths below "Sss"; the first element of every list of sections is "0".</summary>
    private static IEnumerable<(string Path, JsonElement Node)> Leaves()
    {
        var root = JsonDocument.Parse(File.ReadAllText(Docs("sss.config.schema.json"))).RootElement.Clone();
        return Walk(root.GetProperty("properties").GetProperty("Sss"), "");

        static IEnumerable<(string, JsonElement)> Walk(JsonElement node, string path)
        {
            if (node.TryGetProperty("properties", out var props))
                return props.EnumerateObject().SelectMany(p => Walk(p.Value, path.Length == 0 ? p.Name : path + ":" + p.Name));
            if (node.TryGetProperty("items", out var items) && items.TryGetProperty("properties", out _))
                return Walk(items, path + ":0");
            return [(path, node)];
        }
    }

    /// <summary>A value that differs from the default, matching the type the schema promises.</summary>
    private static string[] Sample(JsonElement node)
    {
        var type = node.GetProperty("type").GetString();
        var def = node.TryGetProperty("default", out var d) ? d : default;
        string Other(JsonElement holder, string fallback) => holder.TryGetProperty("enum", out var e)
            ? e.EnumerateArray().Select(x => x.GetString()!).Last(x => def.ValueKind != JsonValueKind.String || x != def.GetString())
            : fallback;
        return type switch
        {
            "boolean" => [def.ValueKind == JsonValueKind.True ? "false" : "true"],
            "number" => [((def.ValueKind == JsonValueKind.Number ? def.GetDouble() : 0) + 7.5).ToString(System.Globalization.CultureInfo.InvariantCulture)],
            "integer" => [((def.ValueKind == JsonValueKind.Number ? def.GetInt32() : 0) + 7).ToString()],
            "array" => [Other(node.GetProperty("items"), "sample-value")],
            _ => [Other(node, "sample-value")],
        };
    }

    private static object? Read(object? target, string[] path)
    {
        foreach (var part in path)
        {
            if (target is null) return null;
            if (int.TryParse(part, out var index)) { target = ((IList)target).Count > index ? ((IList)target)[index] : null; continue; }
            if (target is IDictionary map) { target = map[part]; continue; }
            var p = target.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            Assert.True(p is not null, $"no property for '{part}'");
            target = p!.GetValue(target);
        }
        return target;
    }

    [Fact]
    public void Every_documented_key_arrives_in_the_options_as_written()
    {
        var problems = new List<string>();
        var count = 0;
        foreach (var (path, node) in Leaves())
        {
            if (path == "PathBase") continue;   // read directly from the configuration, not part of the options classes
            count++;
            var type = node.GetProperty("type").GetString();
            var values = Sample(node);
            var key = "Sss:" + path;
            var entries = new Dictionary<string, string?> { [type switch { "array" => key + ":0", "object" => key + ":sample-key", _ => key }] = values[0] };
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(entries).Build();

            var options = cfg.GetSection("Sss").Get<SssOptions>() ?? new SssOptions();
            var read = Read(options, type == "object" ? [.. path.Split(':'), "sample-key"] : path.Split(':'));
            var got = read is IEnumerable list and not string ? string.Join(",", list.Cast<object>()) : Convert.ToString(read, System.Globalization.CultureInfo.InvariantCulture);

            if (!string.Equals(got, values[0], StringComparison.OrdinalIgnoreCase)) problems.Add($"{path}: wrote '{values[0]}', options hold '{got}'");
            var unknown = ConfigCheck.UnknownKeys(cfg.GetSection("Sss"));
            if (unknown.Count > 0) problems.Add($"{path}: reported as unknown ({unknown[0]})");
        }
        Assert.True(count > 120, $"only {count} keys found in the schema");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData(null, "audit,ops")]
    [InlineData("audit", "audit")]
    [InlineData("ops", "ops")]
    public void A_destination_receives_only_the_streams_that_are_configured(string? configured, string expected)
    {
        var entries = new Dictionary<string, string?> { ["Sss:Audit:Sinks:Unc:0:Path"] = @"\\server\share" };
        if (configured is not null) entries["Sss:Audit:Sinks:Unc:0:Streams:0"] = configured;
        var options = new ConfigurationBuilder().AddInMemoryCollection(entries).Build().GetSection("Sss").Get<SssOptions>()!;
        Assert.Equal(expected, string.Join(",", options.Audit.Sinks.Unc[0].ActiveStreams()));
    }

    [Fact]
    public void A_misspelled_stream_is_a_warning()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Sss:Audit:Sinks:Unc:0:Path"] = @"\\server\share", ["Sss:Audit:Sinks:Unc:0:Streams:0"] = "operations",
        }).Build().GetSection("Sss");
        Assert.Contains(ConfigValidator.Validate(cfg.Get<SssOptions>()!, cfg, development: true), f => f.Level == "warning" && f.Message.Contains("'operations'"));
    }

    [Theory]
    [InlineData(".md")]
    [InlineData(".de.md")]
    public void Every_key_is_named_in_the_documentation(string language)
    {
        var folder = Path.GetDirectoryName(Docs("sss.config.schema.json"))!;
        var text = string.Join("\n", Directory.GetFiles(folder, "*.md")
            .Where(f => f.EndsWith(".de.md", StringComparison.Ordinal) == (language == ".de.md")).Select(File.ReadAllText));
        var missing = Leaves().Select(l => l.Path).Where(p => !text.Contains(p.Split(':')[^1], StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "not documented: " + string.Join(", ", missing));
    }
}
