using TrayLight.UITests.Infrastructure;
using Xunit;

namespace TrayLight.UITests;

/// <summary>Tile grid layout: seven tiles and long localized titles.</summary>
[Collection(UICollection.Name)]
public sealed class TileLayoutTests(UISessionFixture session)
{
    [UIFact]
    public void SevenTiles_FillFourRowsWithoutScrollbar()
    {
        var popup = session.OpenPopup("UITest-SevenTiles", "en-US", out var policy);
        var strings = popup.Strings;

        var tiles = popup.Tiles;
        Assert.Equal(7, tiles.Count);
        Assert.Equal(policy.ExpectedTileTitles(strings), tiles.Select(t => t.Title).ToList());

        // 2 + 2 + 2 + 1, the single last tile sits in the left column.
        var rows = LayoutAssert.Rows(popup);
        Assert.Equal(new[] { 2, 2, 2, 1 }, rows.Select(r => r.Count).ToArray());
        Assert.InRange(rows[^1][0].Bounds.Left, rows[0][0].Bounds.Left - 2, rows[0][0].Bounds.Left + 2);

        LayoutAssert.RowsShareHeight(popup);
        LayoutAssert.NoTitleTooltips(popup);
        Assert.False(popup.TileAreaScrollable, "Seven tiles must fit without a tile scrollbar.");
        LayoutAssert.FitsOnScreen(session, popup);

        // No shortcuts configured: the default IT Support shortcut is shown.
        var shortcut = Assert.Single(popup.Shortcuts);
        Assert.Equal(strings["DefaultShortcutTitle"], shortcut.Label);
        Assert.Equal(strings["DefaultShortcutSubtitle"], shortcut.Tooltip);

        // No Footer\Text configured: the line is hidden, last refreshed stays.
        Assert.Null(popup.FooterText);
        Assert.NotNull(popup.LastRefreshed);
    }

    [UITheory]
    [InlineData("de-DE", "UITest-LongTitles-de")]
    [InlineData("nl-NL", "UITest-LongTitles-nl")]
    public void LongTitles_WrapWithoutTrimmingOrScrollbar(string culture, string policySetName)
    {
        var popup = session.OpenPopup(policySetName, culture, out var policy);

        var tiles = popup.Tiles;
        Assert.Equal(policy.ExpectedTileTitles(popup.Strings), tiles.Select(t => t.Title).ToList());

        // The shortest title is a single line; every long custom title must
        // wrap onto at least a second line and stay fully visible.
        var singleLine = tiles.Min(t => t.TitleBounds.Height);
        foreach (var title in policy.CustomTileTitles(popup.Strings))
        {
            var tile = tiles.Single(t => t.Title == title);
            Assert.True(
                tile.TitleBounds.Height >= singleLine * 1.8,
                $"Title '{title}' did not wrap (height {tile.TitleBounds.Height}px, one line is {singleLine}px).");
        }

        LayoutAssert.NoTitleTooltips(popup);
        LayoutAssert.RowsShareHeight(popup);
        Assert.False(popup.TileAreaScrollable, "Long titles must grow their row, not add a tile scrollbar.");
        LayoutAssert.FitsOnScreen(session, popup);
    }
}
