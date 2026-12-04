using System.Text.RegularExpressions;
using TrayLight.UITests.Infrastructure;
using Xunit;

namespace TrayLight.UITests;

/// <summary>
/// Network tile with InfoItems\NetworkInfo\ShowSsid = 0 (#29): the value and
/// every tooltip line show only the localized medium label, never a network
/// name. On a machine without Wi-Fi this still checks that nothing is appended
/// to the label; the SSID itself is covered by the unit tests.
/// </summary>
[Collection(UICollection.Name)]
public sealed class NetworkTileTests(UISessionFixture session)
{
    [UITheory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void HiddenSsid_ShowsPlainMediumLabel(string culture)
    {
        var popup = session.OpenPopup("UITest-HideSsid", culture, out _);
        var strings = popup.Strings;

        var network = popup.Tiles.Single(t => t.Title == strings["TileNetwork"]);
        var labels = new[] { strings["NetworkEthernet"], strings["NetworkWifi"], strings["NetworkVpn"] };

        Assert.Contains(network.Value, labels.Append(strings["StatusOffline"]));

        if (network.Value == strings["StatusOffline"])
            return;

        // "WiFi: 10.0.0.4 (active)" - label, colon, IPv4, optional marker.
        var label = string.Join("|", labels.Select(Regex.Escape));
        var line = new Regex(
            $@"^(?:{label}): \d{{1,3}}(?:\.\d{{1,3}}){{3}}(?: \({Regex.Escape(strings["NetworkActiveMarker"])}\))?$");
        var lines = network.TileTooltip.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.Matches(line, l.TrimEnd('\r')));
    }
}
