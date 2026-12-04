using System.Runtime.Versioning;
using TrayLight.Resources;

namespace TrayLight.Services.Providers;

/// <summary>
/// Builds the localized network tile display (value label + IPv4) and the
/// all-adapters hover tooltip from a route-based adapter query. Shared by the
/// popup tile and the <see cref="NetworkInfoProvider"/> so both show the same,
/// routing-active connection.
/// </summary>
public static class NetworkDisplay
{
    /// <summary>Localized network display: value label, active IPv4 and the tooltip listing every active adapter.</summary>
    public sealed record Summary(
        bool Online,
        NetworkAdapterSelector.ConnectionKind Kind,
        string Label,
        string IPv4,
        string Tooltip);

    /// <summary>
    /// Queries live adapters, picks the routing-active one and formats the
    /// display + tooltip. Returns an offline summary when nothing has a usable
    /// non-APIPA IPv4. <paramref name="showSsid"/> is the ShowSsid policy.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static Summary Describe(bool showSsid)
    {
        var adapters = NetworkAdapterSelector.EnumerateLiveAdapters();
        var routeIndex = NetworkAdapterSelector.GetRouteInterfaceIndex();
        var active = NetworkAdapterSelector.DescribeActiveAdapters(adapters, routeIndex);
        return Build(active, showSsid, WifiSsidReader.TryGetSsid);
    }

    /// <summary>
    /// Formats the summary for already classified adapters. The SSID is looked
    /// up only when ShowSsid allows it and the routing-active adapter is
    /// wireless: one event log read per refresh at most, none otherwise.
    /// <paramref name="ssidResolver"/> maps an adapter GUID to its SSID.
    /// </summary>
    public static Summary Build(
        IReadOnlyList<NetworkAdapterSelector.ActiveAdapter> active,
        bool showSsid,
        Func<string, string?> ssidResolver)
    {
        if (active.Count == 0)
            return new Summary(false, NetworkAdapterSelector.ConnectionKind.Ethernet,
                string.Empty, string.Empty, string.Empty);

        var primary = active[0];
        var ssid = showSsid && primary.IsActive && primary.Kind == NetworkAdapterSelector.ConnectionKind.WiFi
            ? ssidResolver(primary.Adapter.Id)
            : null;

        return new Summary(
            Online: true,
            Kind: primary.Kind,
            Label: Label(primary, ssid),
            IPv4: primary.IPv4,
            Tooltip: BuildTooltip(active, ssid));
    }

    /// <summary>
    /// One line per active adapter ("WiFi CorpNet: 10.0.0.4 (active)"), the
    /// routing-active one first and flagged with the localized "(active)" marker.
    /// <paramref name="activeSsid"/> is appended to the routing-active entry
    /// when it is wireless; other wireless entries show "WiFi" only.
    /// </summary>
    public static string BuildTooltip(
        IReadOnlyList<NetworkAdapterSelector.ActiveAdapter> active,
        string? activeSsid = null) =>
        string.Join("\n", active.Select(a =>
        {
            var line = $"{Label(a, a.IsActive ? activeSsid : null)}: {a.IPv4}";
            return a.IsActive ? $"{line} ({Strings.NetworkActiveMarker})" : line;
        }));

    /// <summary>
    /// Localized medium label: "VPN", "WiFi {SSID}" (plain "WiFi" when
    /// <paramref name="ssid"/> is empty) or "Ethernet".
    /// </summary>
    public static string Label(NetworkAdapterSelector.ActiveAdapter a, string? ssid) => a.Kind switch
    {
        NetworkAdapterSelector.ConnectionKind.Vpn  => Strings.NetworkVpn,
        NetworkAdapterSelector.ConnectionKind.WiFi => string.IsNullOrEmpty(ssid)
            ? Strings.NetworkWifi
            : $"{Strings.NetworkWifi} {ssid}",
        _                                          => Strings.NetworkEthernet,
    };
}
