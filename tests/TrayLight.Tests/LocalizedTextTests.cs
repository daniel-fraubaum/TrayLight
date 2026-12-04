using System.Globalization;
using TrayLight.Models;
using TrayLight.Services;
using TrayLight.Services.Actions;
using TrayLight.Services.Configuration;
using Xunit;

namespace TrayLight.Tests;

/// <summary>
/// Multi-language admin texts (#30): [en]IT Support[de]IT-Support[nl]ICT-ondersteuning.
/// Resolution: exact culture, then language, then English, then the first entry.
/// </summary>
public class LocalizedTextTests
{
    private const string Title = "[en]IT Support[de]IT-Support[nl]ICT-ondersteuning";

    private static string? Resolve(string? value, string culture) =>
        LocalizedText.Resolve(value, CultureInfo.GetCultureInfo(culture));

    [Theory]
    [InlineData("en-US", "IT Support")]
    [InlineData("de-DE", "IT-Support")]
    [InlineData("nl-NL", "ICT-ondersteuning")]
    public void Picks_the_segment_for_the_ui_language(string culture, string expected)
    {
        Assert.Equal(expected, Resolve(Title, culture));
    }

    [Fact]
    public void Exact_culture_wins_over_language()
    {
        const string value = "[de]Hilfe[de-AT]Servus Hilfe[en]Help";

        Assert.Equal("Servus Hilfe", Resolve(value, "de-AT"));
        Assert.Equal("Hilfe", Resolve(value, "de-DE"));
    }

    [Fact]
    public void Language_is_used_when_the_exact_culture_is_missing()
    {
        Assert.Equal("IT-Support", Resolve(Title, "de-AT"));
        Assert.Equal("IT-Support", Resolve(Title, "de-CH"));
        Assert.Equal("ICT-ondersteuning", Resolve(Title, "nl-BE"));
    }

    [Fact]
    public void English_is_used_when_the_language_is_missing()
    {
        Assert.Equal("IT Support", Resolve("[de]IT-Support[en]IT Support[nl]ICT-ondersteuning", "fr-FR"));
        Assert.Equal("Help desk", Resolve("[de]Hilfe[en-GB]Help desk", "fr-FR"));
    }

    [Fact]
    public void First_entry_is_used_without_english()
    {
        Assert.Equal("IT-Support", Resolve("[de]IT-Support[nl]ICT-ondersteuning", "fr-FR"));
    }

    [Fact]
    public void Sibling_region_is_not_used()
    {
        // Same rule as the UI languages: zh-TW never takes zh-CN.
        Assert.Equal("Support", Resolve("[zh-CN]技术支持[en]Support", "zh-TW"));
    }

    [Fact]
    public void Empty_segment_falls_through()
    {
        Assert.Equal("IT-Support", Resolve("[en][de]IT-Support", "en-US"));
    }

    [Fact]
    public void Tags_are_matched_case_insensitive_per_culture_and_trimmed()
    {
        Assert.Equal("IT-Support", Resolve("  [en] IT Support [de] IT-Support ", "de-DE"));
    }

    [Theory]
    [InlineData("IT Support")]
    [InlineData("Contoso [Info] Desk")]
    [InlineData("[Info] Call us")]
    [InlineData("[1] First step")]
    [InlineData("Call [en] now")]
    [InlineData("[x]Not a language")]
    [InlineData("")]
    public void Values_without_a_leading_language_tag_are_unchanged(string value)
    {
        Assert.Equal(value, Resolve(value, "de-DE"));
    }

    [Fact]
    public void Null_stays_null()
    {
        Assert.Null(Resolve(null, "de-DE"));
    }

    [Fact]
    public void Brackets_inside_a_segment_stay_part_of_the_text()
    {
        const string value = "[en]Room [1] [Info] Desk [24/7][de]Raum [1] [Info] Desk [24/7]";

        Assert.Equal("Room [1] [Info] Desk [24/7]", Resolve(value, "en-US"));
        Assert.Equal("Raum [1] [Info] Desk [24/7]", Resolve(value, "de-DE"));
    }

    [Fact]
    public void InfoText_markup_works_inside_each_segment()
    {
        const string value =
            "[en]*Office Hours* | Mon-Fri 8-17 || *Hotline* | 123" +
            "[de]*Bürozeiten* | Mo-Fr 8-17 || *Hotline* | 123";

        var lines = InfoTextParser.Parse(Resolve(value, "de-DE"));

        Assert.Equal(5, lines.Count);
        Assert.Equal("Bürozeiten", Assert.Single(lines[0].Runs).Text);
        Assert.True(lines[0].Runs[0].IsBold);
        Assert.Equal("Mo-Fr 8-17", lines[1].Runs[0].Text);
        Assert.True(lines[2].IsBlank);
        Assert.True(lines[3].Runs[0].IsBold);
    }

    [Fact]
    public void Placeholders_work_inside_each_segment()
    {
        const string value =
            "[en]mailto:it@example.com?subject=Help for {{ComputerName}}" +
            "[de]mailto:it@example.com?subject=Hilfe für {{ComputerName}}";

        var resolved = Resolve(value, "de-DE")!;
        var expanded = ShortcutPlaceholders.Expand(resolved,
            new Dictionary<string, string?> { ["ComputerName"] = "PC-042" });

        Assert.Equal("mailto:it@example.com?subject=Hilfe für {{ComputerName}}", resolved);
        Assert.Contains("PC-042", expanded);
        Assert.StartsWith("mailto:it@example.com?subject=Hilfe", expanded);
    }

    [Fact]
    public void Registry_reader_resolves_every_admin_text()
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-AT");
            var src = new InMemoryRegistrySource()
                .Set("Branding", "Title", Title)
                .Set("Branding", "CompanyName", "[en]Contoso Ltd.[de]Contoso GmbH")
                .Set("Footer", "Text", "[en]Call us[de]Rufen Sie uns an")
                .Set("Footer", "InfoText", "[en]*Hours*[de]*Zeiten*")
                .Set(@"InfoItems\ComputerName", "Position", 0)
                .Set(@"InfoItems\ComputerName", "Title", "[en]Device[de]Gerät")
                .Set(@"Shortcuts\0", "Title", "[en]Service Desk[de]Servicedesk")
                .Set(@"Shortcuts\0", "Subtitle", "[en]Open a ticket[de]Ticket erstellen")
                .Set(@"Shortcuts\0", "ActionType", "url")
                .Set(@"Shortcuts\0", "Action", "[en]https://help.example.com/en[de]https://help.example.com/de")
                .Set(@"Shortcuts\0", "Position", 0);
            using var svc = new ConfigurationService(src);

            svc.Load();
            var c = svc.Current;

            Assert.Equal("IT-Support", c.Branding.Title);
            Assert.Equal("Contoso GmbH", c.Branding.CompanyName);
            Assert.Equal("Rufen Sie uns an", c.Footer.Text);
            Assert.Equal("*Zeiten*", c.Footer.InfoText);
            Assert.Equal("Gerät", c.InfoItems.Single(i => i.Type == InfoItemType.ComputerName).Title);
            var shortcut = Assert.Single(c.Shortcuts);
            Assert.Equal("Servicedesk", shortcut.Title);
            Assert.Equal("Ticket erstellen", shortcut.Subtitle);
            Assert.Equal("https://help.example.com/de", shortcut.Action);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public void Registry_reader_keeps_untagged_texts_as_before()
    {
        var src = new InMemoryRegistrySource()
            .Set("Branding", "Title", "Contoso [IT] Help")
            .Set("Footer", "InfoText", "*Hours* | Mon-Fri");
        using var svc = new ConfigurationService(src);

        svc.Load();

        Assert.Equal("Contoso [IT] Help", svc.Current.Branding.Title);
        Assert.Equal("*Hours* | Mon-Fri", svc.Current.Footer.InfoText);
    }
}
