using Xunit;

namespace TrayLight.UITests.Infrastructure;

/// <summary>Layout assertions shared by the popup UI tests.</summary>
internal static class LayoutAssert
{
    private const int Tolerance = 2;

    /// <summary>The popup sits fully on screen above the taskbar and no tile is cut off.</summary>
    public static void FitsOnScreen(UISessionFixture session, PopupPage popup)
    {
        var desktop = session.DesktopBounds;
        var taskbar = session.TaskbarBounds;
        var bounds = popup.Bounds;

        Assert.True(bounds.Top >= desktop.Top, $"Popup top {bounds.Top} is above the screen top {desktop.Top}.");
        if (!taskbar.IsEmpty && taskbar.Top > desktop.Top + (desktop.Height / 2))
            Assert.True(bounds.Bottom <= taskbar.Top + Tolerance, $"Popup bottom {bounds.Bottom} overlaps the taskbar at {taskbar.Top}.");

        var area = popup.TileAreaBounds;
        Assert.All(popup.Tiles, t => Assert.True(
            t.Bounds.Top >= area.Top - Tolerance && t.Bounds.Bottom <= area.Bottom + Tolerance,
            $"Tile '{t.Title}' ({t.Bounds}) is not fully visible in the tile area ({area})."));
    }

    /// <summary>Tiles in the same row have the same height (the row grows as a whole).</summary>
    public static void RowsShareHeight(PopupPage popup)
    {
        foreach (var row in Rows(popup))
        {
            var heights = row.Select(t => t.Bounds.Height).ToList();
            Assert.True(heights.Max() - heights.Min() <= Tolerance,
                $"Tiles in one row differ in height: {string.Join(", ", row.Select(t => $"'{t.Title}'={t.Bounds.Height}px"))}.");
        }
    }

    /// <summary>No tile title carries a tooltip, i.e. none of them is trimmed.</summary>
    public static void NoTitleTooltips(PopupPage popup) =>
        Assert.All(popup.Tiles, t => Assert.True(
            t.TitleTooltip.Length == 0,
            $"Title '{t.Title}' has the tooltip '{t.TitleTooltip}' although its text is fully visible."));

    public static IReadOnlyList<IReadOnlyList<TileInfo>> Rows(PopupPage popup) =>
        popup.Tiles
            .GroupBy(t => t.Bounds.Top)
            .OrderBy(g => g.Key)
            .Select(g => (IReadOnlyList<TileInfo>)g.OrderBy(t => t.Bounds.Left).ToList())
            .ToList();
}
