using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sss.Tests;

public class I18nTests
{
    private static string Web([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Sss.Web", "wwwroot");

    private static List<(string Key, string Text)> Read(string language)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Web(), "i18n", language + ".json")));
        return doc.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : "")).ToList();
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("fr"), InlineData("es"), InlineData("zh")]
    public void Every_text_key_exists_once_and_in_every_language(string language)
    {
        var keys = Read(language).Select(t => t.Key).ToList();
        // a second key of the same name silently replaces the first one in the browser
        Assert.Empty(keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Equal(Read("en").Select(t => t.Key).Order(), keys.Order());
    }

    [Theory]
    [InlineData("en"), InlineData("de"), InlineData("fr"), InlineData("es"), InlineData("zh")]
    public void Titles_of_the_property_groups_have_no_placeholders(string language)
    {
        var titles = Regex.Match(File.ReadAllText(Path.Combine(Web(), "app.js")), @"const GROUP_TITLE = \{(?<body>[^}]*)\}").Groups["body"].Value;
        var keys = Regex.Matches(titles, "'(?<key>[A-Za-z]+)'").Select(m => m.Groups["key"].Value).ToList();
        Assert.NotEmpty(keys);
        var texts = Read(language).ToDictionary(t => t.Key, t => t.Text);
        Assert.All(keys, k => Assert.DoesNotContain("{", texts[k]));
    }
}
