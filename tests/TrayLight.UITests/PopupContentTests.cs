using TrayLight.UITests.Infrastructure;
using Xunit;

namespace TrayLight.UITests;

/// <summary>Content of the popup: tiles, value tooltips, shortcuts and footer.</summary>
[Collection(UICollection.Name)]
public sealed class PopupContentTests(UISessionFixture session)
{
    [UIFact]
    public void Popup_ShowsConfiguredTilesShortcutsAndFooter()
    {
        var popup = session.OpenPopup("UITest-Standard", "en-US", out var policy);
        var strings = popup.Strings;

        Assert.Equal((string)policy.GetValue("Branding", "Title")!, popup.Title);

        // Tiles: order and titles, every tile has a value and a value tooltip.
        var tiles = popup.Tiles;
        Assert.Equal(policy.ExpectedTileTitles(strings), tiles.Select(t => t.Title).ToList());
        Assert.All(tiles, t =>
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Value), $"Tile '{t.Title}' shows no value.");
            Assert.False(string.IsNullOrWhiteSpace(t.TileTooltip), $"Tile '{t.Title}' has no value tooltip.");
            Assert.Equal(t.TileTooltip, t.ValueTooltip);
        });

        var computer = tiles.Single(t => t.Title == strings["TileComputerName"]);
        Assert.Equal(Environment.MachineName, computer.Value, ignoreCase: true);
        Assert.Contains(Environment.MachineName, computer.TileTooltip, StringComparison.OrdinalIgnoreCase);

        // Quick actions: labels in policy order, subtitle as tooltip.
        Assert.Equal(strings["QuickActions"], popup.QuickActionsLabel);
        var expectedShortcuts = policy.ExpectedShortcuts(strings);
        var shortcuts = popup.Shortcuts;
        Assert.Equal(expectedShortcuts.Select(s => s.Title).ToList(), shortcuts.Select(s => s.Label).ToList());
        Assert.Equal(expectedShortcuts.Select(s => s.Subtitle).ToList(), shortcuts.Select(s => s.Tooltip).ToList());

        // Footer: policy text, last refreshed line and attribution.
        Assert.Equal((string)policy.GetValue("Footer", "Text")!, popup.FooterText);
        Assert.NotNull(popup.LastRefreshed);
        Assert.StartsWith(strings.FormatPrefix("LastRefreshedFormat"), popup.LastRefreshed);
        Assert.NotNull(popup.PoweredBy);
        Assert.StartsWith(strings["PoweredBy"].Trim(), popup.PoweredBy);
        Assert.EndsWith("headsinthecloud.blog", popup.PoweredBy);
    }

    [UITheory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("nl-NL")]
    public void LocalizedDefaultTitles_FitWithoutTooltipOrScrollbar(string culture)
    {
        var popup = session.OpenPopup("UITest-Standard", culture, out var policy);

        Assert.Equal(policy.ExpectedTileTitles(popup.Strings), popup.Tiles.Select(t => t.Title).ToList());
        Assert.Equal(popup.Strings["QuickActions"], popup.QuickActionsLabel);
        Assert.StartsWith(popup.Strings.FormatPrefix("LastRefreshedFormat"), popup.LastRefreshed);

        // Fitting text gets no title tooltip; the value tooltip shows instead.
        LayoutAssert.NoTitleTooltips(popup);
        Assert.All(popup.Shortcuts, s => Assert.True(
            s.LabelTooltip.Length == 0,
            $"Shortcut label '{s.Label}' has the tooltip '{s.LabelTooltip}' although it fits."));

        Assert.False(popup.TileAreaScrollable, "The tile area shows a scrollbar.");
        LayoutAssert.RowsShareHeight(popup);
        LayoutAssert.FitsOnScreen(session, popup);
    }
}
