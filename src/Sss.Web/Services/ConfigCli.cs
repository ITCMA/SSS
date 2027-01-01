using System.Text.Json;

namespace Sss.Web.Services;

/// <summary><c>Sss.Web.exe --check-config [file]</c>: validates the configuration like the startup does, lists warnings too, and exits.
/// Without a file the installed <c>sss.config.json</c> and <c>sss.local.json</c> next to the program and the environment variables are
/// checked, i.e. what SSS would run with. With a file only that file (plus <c>sss.local.json</c> next to it) is checked on top of the
/// defaults, so a new configuration can be validated before it is rolled out. Exit code 0 = no errors, 1 = errors, 2 = file unreadable.</summary>
public static class ConfigCli
{
    public static int Run(string[] args, TextWriter output, string? baseDirectory = null)
    {
        var rollout = args[0] == "--rollout-check";
        var modeOnly = args[0] == "--config-editor-mode";
        var dataOnly = args[0] == "--config-data-directory" || modeOnly;
        var dir = baseDirectory ?? (dataOnly && args.Length > 1 ? Path.GetFullPath(args[1]) : AppContext.BaseDirectory);
        var file = !dataOnly && args.Length > 1 ? args[1] : null;
        if (rollout && file is null) return 2;
        IConfigurationRoot config;
        try
        {
            var b = new ConfigurationBuilder().SetBasePath(dir).AddJsonFile("appsettings.json", optional: true);
            if (file is null)
            {
                b.AddEnvironmentVariables().AddJsonFile("sss.config.json", optional: true).AddJsonFile("sss.local.json", optional: true);
                if (!dataOnly) output.WriteLine($"Checking the configuration in {dir}");
            }
            else
            {
                var full = Path.GetFullPath(file);
                if (!File.Exists(full)) { output.WriteLine($"[ERROR] File not found: {full}"); return 2; }
                if (rollout) CheckSchema(full);
                if (rollout) b.AddEnvironmentVariables();
                b.AddJsonFile(full, optional: false, reloadOnChange: false);
                if (rollout)
                {
                    var local = Path.Combine(dir, "sss.local.json");
                    if (File.Exists(local)) CheckSchema(local);
                    b.AddJsonFile(local, optional: true, reloadOnChange: false);
                }
                else if (File.Exists(Path.Combine(Path.GetDirectoryName(full)!, "sss.local.json")) && !Path.GetFileName(full).Equals("sss.local.json", StringComparison.OrdinalIgnoreCase))
                    b.AddJsonFile(new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetDirectoryName(full)!), "sss.local.json", optional: true, reloadOnChange: false);
                output.WriteLine($"Checking {full}");
            }
            config = b.Build();
            if (!dataOnly && (file is null || rollout) && config.GetValue<bool>("Sss:ManagedConfigEditor"))
            {
                b.Add(ManagedConfiguration.ValidatedSource(ManagedConfiguration.Read(ManagedConfiguration.PathFor(dir, config["Sss:DataDirectory"] ?? "data"))));
                config = b.Build();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or FormatException or UnauthorizedAccessException or InvalidOperationException)
        {
            output.WriteLine("[ERROR] The file is not valid JSON: " + (ex.InnerException?.Message ?? ex.Message));
            return 1;
        }

        var sss = config.GetSection("Sss");
        SssOptions options;
        try { options = sss.Get<SssOptions>() ?? new SssOptions(); }
        catch (InvalidOperationException ex) { output.WriteLine("[ERROR] A value has the wrong type: " + (ex.InnerException?.Message ?? ex.Message)); return 1; }

        var development = string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);
        if (dataOnly)
        {
            if (string.IsNullOrWhiteSpace(options.DataDirectory)) return 1;
            output.WriteLine(modeOnly ? options.ManagedConfigEditor ? "managed" : "legacy" : Path.GetFullPath(options.DataDirectory, dir));
            return 0;
        }
        var findings = ConfigValidator.Validate(options, sss, development);
        foreach (var f in findings.OrderBy(f => f.Level == "error" ? 0 : 1)) output.WriteLine($"[{(f.Level == "error" ? "ERROR" : "WARN ")}] {f.Message}");
        var errors = findings.Count(f => f.Level == "error");
        var warnings = findings.Count - errors;
        output.WriteLine(errors > 0 ? $"The configuration has {errors} error(s) and {warnings} warning(s); SSS would not start."
            : warnings > 0 ? $"OK: no errors, {warnings} warning(s)." : "OK: the configuration is valid.");
        return errors > 0 ? 1 : 0;
    }

    private static void CheckSchema(string path)
    {
        var settings = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false
        };
        using var input = JsonDocument.Parse(File.ReadAllText(path), settings);
        using var schema = JsonDocument.Parse(typeof(ConfigCli).Assembly.GetManifestResourceStream("Sss.Schema")!);
        if (input.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("Expected a JSON object.");
        var section = input.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("Sss", StringComparison.OrdinalIgnoreCase));
        if (section.Value.ValueKind != JsonValueKind.Undefined)
            ValidateShape(section.Value, schema.RootElement.GetProperty("properties").GetProperty("Sss"), "Sss");
        else throw new FormatException("Missing Sss section.");
    }

    private static void ValidateShape(JsonElement value, JsonElement schema, string path)
    {
        if (!schema.TryGetProperty("type", out var type)) return;
        var valid = type.GetString() switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            "number" => value.ValueKind == JsonValueKind.Number && double.IsFinite(value.GetDouble()),
            "string" => value.ValueKind == JsonValueKind.String,
            _ => true
        };
        if (!valid) throw new FormatException($"Wrong type at {path}.");
        if (schema.TryGetProperty("enum", out var choices) &&
            !choices.EnumerateArray().Any(c => string.Equals(c.GetString(), value.GetString(), StringComparison.OrdinalIgnoreCase)))
            throw new FormatException($"Unrecognized value at {path}.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in value.EnumerateObject())
            {
                if (!names.Add(item.Name)) throw new FormatException($"Duplicate key at {path}.");
                var property = schema.TryGetProperty("properties", out var properties)
                    ? properties.EnumerateObject().FirstOrDefault(p => p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)).Value
                    : default;
                if (property.ValueKind == JsonValueKind.Undefined && schema.TryGetProperty("additionalProperties", out var extra))
                    property = extra;
                if (property.ValueKind == JsonValueKind.False) throw new FormatException($"Unknown setting in {path}.");
                if (property.ValueKind == JsonValueKind.Object) ValidateShape(item.Value, property, path + ":" + item.Name);
            }
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
            foreach (var item in value.EnumerateArray()) ValidateShape(item, items, path);
    }
}
