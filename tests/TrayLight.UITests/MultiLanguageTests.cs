using TrayLight.UITests.Infrastructure;
using Xunit;

namespace TrayLight.UITests;

/// <summary>
/// Admin texts with language tags (#30): [en]IT Support[de]IT-Support[nl]...
/// The popup must show the segment for the UI language (exact culture, then
/// language, then English, then the first entry), keep untagged texts with
/// normal brackets unchanged and apply the InfoText markup per language.
/// </summary>
[Collection(UICollection.Name)]
public sealed class MultiLanguageTests(UISessionFixture session)
{
    [UITheory]
    //          culture   header               LastReboot (no [en])   InfoText header
    [InlineData("en-US", "IT Support",        "Letzter Neustart",    "Office Hours")]
    [InlineData("de-DE", "IT-Support",        "Letzter Neustart",    "Bürozeiten")]
    [InlineData("nl-NL", "ICT-ondersteuning", "Laatste herstart",    "Kantooruren")]
    [InlineData("de-AT", "IT-Support",        "Letzter Neustart",    "Bürozeiten")]   // language fallback
    [InlineData("fr-FR", "IT Support",        "Letzter Neustart",    "Office Hours")] // English, then first entry
    public void TaggedAdminTexts_ShowTheUiLanguage(string culture, string header, string lastReboot, string infoHeader)
    {
        var popup = session.OpenPopup("MultiLanguage", culture, out var policy);
        var strings = popup.Strings;

        // Header and footer: fixed expectations plus the shared resolver.
        Assert.Equal(header, popup.Title);
        Assert.Equal(policy.GetText("Footer", "Text", strings), popup.FooterText);

        // Tiles: tagged titles resolved, untagged "Storage [C:]" unchanged,
        // OsVersion without a policy title keeps its localized default.
        var titles = popup.Tiles.Select(t => t.Title).ToList();
        Assert.Equal(policy.ExpectedTileTitles(strings), titles);
        Assert.Equal(lastReboot, titles[2]);
        Assert.Equal("Storage [C:]", titles[3]);
        Assert.Equal(strings["TileOsVersion"], titles[1]);

        // Shortcuts: tagged title and subtitle, untagged "Wiki [IT]".
        var shortcuts = popup.Shortcuts;
        var expected = policy.ExpectedShortcuts(strings);
        Assert.Equal(expected.Select(s => s.Title).ToList(), shortcuts.Select(s => s.Label).ToList());
        Assert.Equal(expected.Select(s => s.Subtitle).ToList(), shortcuts.Select(s => s.Tooltip).ToList());
        Assert.Equal("Wiki [IT]", shortcuts[1].Label);

        // InfoText: markup applied inside the chosen segment, no tags visible.
        var runs = popup.InfoTextRuns;
        Assert.NotEmpty(runs);
        Assert.Equal(infoHeader, runs[0]);
        Assert.Contains("Hotline", runs);
        Assert.DoesNotContain(runs, r => r.Contains('*') || r.Contains('|') || r.Contains("[en]") || r.Contains("[de]") || r.Contains("[nl]"));

        // Every visible text is free of language tags.
        Assert.DoesNotContain(titles.Concat(shortcuts.Select(s => s.Label)).Append(popup.Title).Append(popup.FooterText ?? ""),
            t => t.Contains("[en]") || t.Contains("[de]") || t.Contains("[nl]"));

        LayoutAssert.NoTitleTooltips(popup);
        Assert.False(popup.TileAreaScrollable, "The tile area shows a scrollbar.");
        LayoutAssert.FitsOnScreen(session, popup);
    }
}
