using System.Drawing;
using FlaUI.Core.AutomationElements;

namespace TrayLight.UITests.Infrastructure;

/// <summary>One info tile as seen through UI Automation.</summary>
internal sealed record TileInfo(
    string Title,
    string TitleTooltip,
    string Value,
    string ValueTooltip,
    string TileTooltip,
    Rectangle Bounds,
    Rectangle TitleBounds);

/// <summary>One quick action button as seen through UI Automation.</summary>
internal sealed record ShortcutInfo(string Label, string LabelTooltip, string Tooltip, Rectangle Bounds);

/// <summary>
/// Page object for the TrayLight popup. Elements are located through the
/// AutomationIds set in TrayPopupWindow.xaml, InfoItemControl.xaml and
/// ShortcutButton.xaml. A WPF ToolTip that is a plain string is exposed as the
/// element's UIA HelpText, which is how tooltips are asserted.
/// </summary>
internal sealed class PopupPage
{
    private static readonly TimeSpan ValueTimeout = TimeSpan.FromSeconds(15);

    private readonly AutomationElement _window;

    private PopupPage(AutomationElement window, LanguageStrings strings)
    {
        _window = window;
        Strings = strings;
    }

    public LanguageStrings Strings { get; }

    public Rectangle Bounds => _window.BoundingRectangle;

    public string Title => Text("PopupTitle");

    public string QuickActionsLabel => Text("QuickActionsLabel");

    /// <summary>Footer\Text line, or null when it is hidden.</summary>
    public string? FooterText => TryText("FooterText");

    /// <summary>"Last refreshed" line, or null when it is hidden.</summary>
    public string? LastRefreshed => TryText("LastRefreshed");

    /// <summary>"Powered by headsinthecloud.blog" line, or null when it is hidden.</summary>
    public string? PoweredBy => TryText("PoweredBy");

    /// <summary>Text runs of the Footer\InfoText block in order (empty when hidden).</summary>
    public IReadOnlyList<string> InfoTextRuns =>
        _window.FindFirstDescendant(cf => cf.ByAutomationId("InfoText")) is { } block
            ? block.FindAllDescendants(cf => cf.ByAutomationId("InfoTextRun")).Select(r => r.Name).ToList()
            : Array.Empty<string>();

    public Rectangle TileAreaBounds => Required("TileScroll").BoundingRectangle;

    /// <summary>True when the tile area shows a vertical scrollbar.</summary>
    public bool TileAreaScrollable
    {
        get
        {
            var scroll = Required("TileScroll").Patterns.Scroll;
            return scroll.IsSupported && scroll.Pattern.VerticallyScrollable.Value;
        }
    }

    /// <summary>Tiles in reading order (row by row, left to right).</summary>
    public IReadOnlyList<TileInfo> Tiles =>
        _window.FindAllDescendants(cf => cf.ByAutomationId("InfoTile"))
            .Select(ReadTile)
            .OrderBy(t => t.Bounds.Top / 4)
            .ThenBy(t => t.Bounds.Left)
            .ToList();

    /// <summary>Quick action buttons in reading order.</summary>
    public IReadOnlyList<ShortcutInfo> Shortcuts =>
        _window.FindAllDescendants(cf => cf.ByAutomationId("ShortcutButton"))
            .Select(b =>
            {
                var label = b.FindFirstDescendant(cf => cf.ByAutomationId("ShortcutLabel"));
                return new ShortcutInfo(
                    label?.Name ?? string.Empty,
                    HelpText(label),
                    HelpText(b),
                    b.BoundingRectangle);
            })
            .OrderBy(s => s.Bounds.Top / 4)
            .ThenBy(s => s.Bounds.Left)
            .ToList();

    public static PopupPage Create(AutomationElement window, LanguageStrings strings)
    {
        var page = new PopupPage(window, strings);
        page.WaitForTileValues();
        return page;
    }

    /// <summary>Tiles load their values asynchronously; wait until every tile shows one.</summary>
    private void WaitForTileValues()
    {
        Poll.Until(
            () => Tiles is { Count: > 0 } tiles && tiles.All(t => t.Value.Length > 0 && t.TileTooltip.Length > 0),
            ValueTimeout);
    }

    private static TileInfo ReadTile(AutomationElement tile)
    {
        var title = tile.FindFirstDescendant(cf => cf.ByAutomationId("TileTitle"));
        var value = tile.FindFirstDescendant(cf => cf.ByAutomationId("TileValue"));
        return new TileInfo(
            title?.Name ?? string.Empty,
            HelpText(title),
            value?.Name ?? string.Empty,
            HelpText(value),
            HelpText(tile),
            tile.BoundingRectangle,
            title?.BoundingRectangle ?? Rectangle.Empty);
    }

    private static string HelpText(AutomationElement? element) =>
        element?.Properties.HelpText.ValueOrDefault ?? string.Empty;

    private AutomationElement Required(string automationId) =>
        _window.FindFirstDescendant(cf => cf.ByAutomationId(automationId))
        ?? throw new InvalidOperationException($"Popup element '{automationId}' not found.");

    private string Text(string automationId) => Required(automationId).Name;

    private string? TryText(string automationId)
    {
        var element = _window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        return element is null || element.Properties.IsOffscreen.ValueOrDefault ? null : element.Name;
    }
}
