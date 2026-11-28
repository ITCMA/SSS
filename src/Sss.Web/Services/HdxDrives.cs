using System.Text.RegularExpressions;
using Sss.Web.Models;

namespace Sss.Web.Services;

/// <summary>Turns the drive lines of the VDA into one entry per drive. The VDA reads them from several places (the logon sessions of the user,
/// the persistent connections in the user's registry, the folders the user opened), so one network drive can arrive up to three times: with its
/// letter from the session, with the same letter from the profile and as a bare path. Drives of the endpoint that Citrix itself reports arrive as
/// "client|name on the client|type|label". Pure function, no I/O.</summary>
public static partial class HdxDrives
{
    [GeneratedRegex(@"^(?<letter>[A-Za-z]):? -> (?<path>.+?)(?: \((?<source>[^()]*profile)\))?$")] private static partial Regex Mapped();
    [GeneratedRegex(@"^(?<path>\\\\.+?)(?: \((?<source>[^()]*profile)\))?$")] private static partial Regex Bare();

    [GeneratedRegex(@"^client\|(?<name>[^|]+)\|(?<type>[^|]*)\|(?<label>.*)$")] private static partial Regex Endpoint();

    private static readonly string[] Types = ["fixed", "removable", "cdrom", "floppy", "network"];

    public static IReadOnlyList<HdxDrive> Parse(IEnumerable<string> lines)
    {
        var found = new List<HdxDrive>();
        var endpoint = new List<(string Name, HdxDrive Drive)>();
        foreach (var line in lines)
        {
            var text = line.Trim();
            var c = Endpoint().Match(text);
            if (c.Success)
            {
                var name = c.Groups["name"].Value.Trim();
                var label = c.Groups["label"].Value.Trim();
                var type = c.Groups["type"].Value.Replace("-", "").Trim().ToLowerInvariant();
                if (type == "removeable") type = "removable";   // Citrix spells it both ways
                if (endpoint.All(e => !string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
                    endpoint.Add((name, new HdxDrive(null, label.Length > 0 ? label : name, "client", false, Types.Contains(type) ? type : null)));
                continue;
            }
            var m = Mapped().Match(text);
            if (!m.Success) m = Bare().Match(text);
            if (!m.Success) continue;
            var path = m.Groups["path"].Value.TrimEnd('\\');
            var letter = m.Groups["letter"].Success ? m.Groups["letter"].Value.ToUpperInvariant() + ":" : null;
            var client = path.StartsWith(@"\\client\", StringComparison.OrdinalIgnoreCase);
            found.Add(new HdxDrive(letter, path, client ? "client" : "network", m.Groups["source"].Success));
        }

        var result = new List<HdxDrive>();
        // what the running session reports comes first: it wins over what the profile remembers
        foreach (var d in found.OrderBy(d => d.FromProfile).ThenBy(d => d.Letter is null))
        {
            var same = result.FindIndex(r => string.Equals(r.Path, d.Path, StringComparison.OrdinalIgnoreCase) && (r.Letter is null || d.Letter is null || r.Letter == d.Letter));
            if (same >= 0) { if (result[same].Letter is null && d.Letter is not null) result[same] = result[same] with { Letter = d.Letter }; continue; }
            if (d.Letter is not null && result.Any(r => r.Letter == d.Letter)) continue;   // an old mapping of a letter that is in use for something else
            result.Add(d);
        }
        // what Citrix reports about a drive of the endpoint replaces the bare \\Client path of the same drive and takes over its session letter
        for (var i = 0; i < endpoint.Count; i++)
        {
            var share = @"\\client\" + endpoint[i].Name.TrimEnd('\\', ':') + "$";
            var path = result.FindIndex(r => string.Equals(r.Path, share, StringComparison.OrdinalIgnoreCase));
            if (path < 0) continue;
            endpoint[i] = (endpoint[i].Name, endpoint[i].Drive with { Letter = result[path].Letter });
            result.RemoveAt(path);
        }
        result.AddRange(endpoint.Select(e => e.Drive));
        // a network path the user once opened, without a drive letter, is history and not a drive of the session
        return result.Where(d => d.Letter is not null || d.Kind == "client" || !d.FromProfile)
            .OrderBy(d => d.Letter is null).ThenBy(d => d.Letter).ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
