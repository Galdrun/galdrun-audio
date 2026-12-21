using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Multiroom.App.Tests;

public sealed class LanguageTests
{
    private static Dictionary<string, string> Texts(string code)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"Lang/{code}.json")!;
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "");
    }
    private static string[] Placeholders(string text) => [.. Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Distinct().Order()];

    [Fact]
    public void Every_language_has_each_English_text_with_its_placeholders()
    {
        Assert.Equal(["en", "de"], Loc.Languages.Select(l => l.Code));
        var english = Texts(Loc.English);
        foreach (var language in Loc.Languages.Where(l => l.Code != Loc.English))
        {
            var texts = Texts(language.Code);
            Assert.Empty(english.Keys.Except(texts.Keys));
            Assert.Empty(texts.Keys.Except(english.Keys));
            Assert.All(english, e => Assert.Equal(Placeholders(e.Value), Placeholders(texts[e.Key])));
        }
    }

    [Fact]
    public void The_phones_language_is_used_where_there_is_a_file_for_it()
    {
        Assert.Equal("de", Loc.SystemLanguage(CultureInfo.GetCultureInfo("de-AT")));
        Assert.Equal("en", Loc.SystemLanguage(CultureInfo.GetCultureInfo("en-GB")));
        Assert.Equal("en", Loc.SystemLanguage(CultureInfo.GetCultureInfo("fr-FR")));
    }
}
