using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using TrayLight.Models;
using TrayLight.Services;
using TrayLight.Services.Actions;
using TrayLight.Services.Configuration;
using TrayLight.Services.Providers;
using Xunit;

namespace TrayLight.Tests.Providers;

/// <summary>
/// InfoItems\NetworkInfo\ShowSsid (#29): 0 hides the SSID in the tile, its
/// tooltip, the {{Network}} placeholder and the system info dump, and the
/// event log is not read at all. Not configured means shown.
/// </summary>
public class ShowSsidTests : IDisposable
{
    private const string WifiGuid = "{6B1F2C1E-0A3B-4D52-9C1A-2E7F00C0FFEE}";
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentUICulture;
    private int _lookups;

    public ShowSsidTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
    }

    public void Dispose() => CultureInfo.CurrentUICulture = _originalCulture;

    private string? Resolver(string nicId)
    {
        _lookups++;
        return nicId == WifiGuid ? "CorpNet" : null;
    }

    private static NetworkAdapterSelector.ActiveAdapter Wifi(bool active = true) => new(
        new NetworkAdapterSelector.AdapterInfo("Wi-Fi", "Intel Wi-Fi 6", NetworkInterfaceType.Wireless80211,
            IsUp: true, HasGateway: true, IPv4Addresses: new[] { "10.0.0.4" }, Id: WifiGuid, InterfaceIndex: 5),
        "10.0.0.4", NetworkAdapterSelector.ConnectionKind.WiFi, IsActive: active);

    private static NetworkAdapterSelector.ActiveAdapter Ethernet(bool active) => new(
        new NetworkAdapterSelector.AdapterInfo("Ethernet", "Intel NIC", NetworkInterfaceType.Ethernet,
            IsUp: true, HasGateway: true, IPv4Addresses: new[] { "192.168.1.50" }, Id: "{0E0E0E0E-0000-0000-0000-000000000001}", InterfaceIndex: 6),
        "192.168.1.50", NetworkAdapterSelector.ConnectionKind.Ethernet, IsActive: active);

    // ----- Tile ---------------------------------------------------------------

    [Fact]
    public void Tile_shows_ssid_by_default()
    {
        var summary = NetworkDisplay.Build(new[] { Wifi() }, showSsid: true, Resolver);

        Assert.Equal("WiFi CorpNet", summary.Label);
    }

    [Fact]
    public void Tile_hides_ssid_and_skips_the_lookup_when_ShowSsid_is_0()
    {
        var summary = NetworkDisplay.Build(new[] { Wifi() }, showSsid: false, Resolver);

        Assert.Equal("WiFi", summary.Label);
        Assert.Equal(0, _lookups);
    }

    [Fact]
    public void Tile_shows_plain_wifi_when_the_ssid_is_unknown()
    {
        var summary = NetworkDisplay.Build(new[] { Wifi() }, showSsid: true, _ => null);

        Assert.Equal("WiFi", summary.Label);
    }

    [Fact]
    public void No_lookup_when_the_routing_active_adapter_is_not_wireless()
    {
        var summary = NetworkDisplay.Build(new[] { Ethernet(active: true), Wifi(active: false) }, showSsid: true, Resolver);

        Assert.Equal("Ethernet", summary.Label);
        Assert.Equal("Ethernet: 192.168.1.50 (active)\nWiFi: 10.0.0.4", summary.Tooltip);
        Assert.Equal(0, _lookups);
    }

    // ----- Tooltip ------------------------------------------------------------

    [Fact]
    public void Tooltip_shows_ssid_on_the_active_wifi_entry()
    {
        var summary = NetworkDisplay.Build(new[] { Wifi(), Ethernet(active: false) }, showSsid: true, Resolver);

        Assert.Equal("WiFi CorpNet: 10.0.0.4 (active)\nEthernet: 192.168.1.50", summary.Tooltip);
        Assert.Equal(1, _lookups);
    }

    [Fact]
    public void Tooltip_hides_ssid_when_ShowSsid_is_0()
    {
        var summary = NetworkDisplay.Build(new[] { Wifi(), Ethernet(active: false) }, showSsid: false, Resolver);

        Assert.Equal("WiFi: 10.0.0.4 (active)\nEthernet: 192.168.1.50", summary.Tooltip);
        Assert.DoesNotContain("CorpNet", summary.Tooltip);
    }

    // ----- {{Network}} placeholder -------------------------------------------

    private ShortcutPlaceholderResolver PlaceholderResolver(bool showSsid)
    {
        // Real provider + real display formatting; only the adapter list and
        // the event log lookup are faked.
        var provider = new NetworkInfoProvider(
            show => NetworkInfoProvider.FromSummary(NetworkDisplay.Build(new[] { Wifi() }, show, Resolver)),
            () => showSsid);
        return new ShortcutPlaceholderResolver(new IInfoItemProvider[] { provider });
    }

    [Fact]
    public async Task Network_placeholder_includes_ssid_by_default()
    {
        Assert.Equal("WiFi CorpNet - 10.0.0.4", await PlaceholderResolver(showSsid: true).ExpandAsync("{{Network}}"));
    }

    [Fact]
    public async Task Network_placeholder_hides_ssid_when_ShowSsid_is_0()
    {
        Assert.Equal("WiFi - 10.0.0.4", await PlaceholderResolver(showSsid: false).ExpandAsync("{{Network}}"));
        Assert.Equal(0, _lookups);
    }

    // ----- System info dump ---------------------------------------------------

    [Fact]
    public void Dump_lists_the_ssid_by_default()
    {
        var sb = new StringBuilder();
        SystemInfoDumpService.AppendSsid(sb, WifiGuid, showSsid: true, Resolver);

        Assert.Contains("SSID:    CorpNet", sb.ToString());
    }

    [Fact]
    public void Dump_omits_the_ssid_when_ShowSsid_is_0()
    {
        var sb = new StringBuilder();
        SystemInfoDumpService.AppendSsid(sb, WifiGuid, showSsid: false, Resolver);

        Assert.Equal(string.Empty, sb.ToString());
        Assert.Equal(0, _lookups);
    }

    [Fact]
    public void Dump_omits_the_line_when_the_ssid_is_unknown()
    {
        var sb = new StringBuilder();
        SystemInfoDumpService.AppendSsid(sb, WifiGuid, showSsid: true, _ => null);

        Assert.Equal(string.Empty, sb.ToString());
    }

    // ----- Policy -------------------------------------------------------------

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void Registry_value_maps_to_the_policy(int? showSsid, bool expected)
    {
        var src = new InMemoryRegistrySource()
            .Set(@"InfoItems\NetworkInfo", "Position", 4)
            .Set(@"InfoItems\NetworkInfo", "ShowSsid", showSsid);
        using var svc = new ConfigurationService(src);

        svc.Load();

        Assert.Equal(expected, SsidPolicy.IsEnabled(svc.Current));
    }

    [Fact]
    public void Missing_network_tile_or_config_means_shown()
    {
        Assert.True(SsidPolicy.IsEnabled((AppConfiguration?)null));
        Assert.True(SsidPolicy.IsEnabled(new AppConfiguration { InfoItems = new List<InfoItemConfig>() }));
    }
}
