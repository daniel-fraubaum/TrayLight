using TrayLight.Models;

namespace TrayLight.Services.Providers;

/// <summary>
/// <c>InfoItems\NetworkInfo\ShowSsid</c>: whether the Wi-Fi SSID is shown in
/// the network tile, its tooltip, the <c>{{Network}}</c> placeholder and the
/// system info dump. Not configured means shown. When hidden the SSID is not
/// looked up at all.
/// </summary>
public static class SsidPolicy
{
    public static bool IsEnabled(InfoItemConfig? networkTile) => networkTile?.ShowSsid ?? true;

    public static bool IsEnabled(AppConfiguration? config) =>
        IsEnabled(config?.InfoItems.FirstOrDefault(i => i.Type == InfoItemType.NetworkInfo));
}
