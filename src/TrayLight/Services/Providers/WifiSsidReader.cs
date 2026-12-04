using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;

namespace TrayLight.Services.Providers;

/// <summary>
/// Reads the SSID of the current Wi-Fi connection from the
/// <c>Microsoft-Windows-WLAN-AutoConfig/Operational</c> event log: the newest
/// event 8001 (connected) or 8003 (disconnected) for the interface decides.
/// When it is an 8001 its SSID is the current network, otherwise there is none.
///
/// This replaces the WLAN API, which Windows 11 24H2 and later treats as
/// location access (location icon and a "using your location" notification on
/// every refresh). The Network List Manager profile name is deliberately not
/// used either: on AD or hybrid joined devices it returns the domain name.
///
/// Every failure (log missing, access denied, empty log) yields <c>null</c>,
/// so the tile simply shows "WiFi" without an SSID.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WifiSsidReader
{
    public const string LogName = "Microsoft-Windows-WLAN-AutoConfig/Operational";
    public const int ConnectedEventId = 8001;
    public const int DisconnectedEventId = 8003;

    // The newest matching event decides, so only the head of the log matters.
    // The cap bounds the work when other interfaces fill the log.
    private const int MaxEventsScanned = 50;

    private const string Query =
        "*[System[(EventID=8001 or EventID=8003)]]";

    /// <summary>One WLAN-AutoConfig connect or disconnect event.</summary>
    public sealed record WlanEvent(int EventId, string? InterfaceGuid, string? Ssid);

    /// <summary>
    /// Current SSID of the wireless interface <paramref name="interfaceId"/>
    /// (the adapter GUID), or <c>null</c> when it is not known.
    /// </summary>
    public static string? TryGetSsid(string? interfaceId) => TryGetSsid(interfaceId, ReadNewestFirst);

    /// <summary>Test seam: <paramref name="source"/> yields events newest first.</summary>
    internal static string? TryGetSsid(string? interfaceId, Func<IEnumerable<WlanEvent>> source)
    {
        try
        {
            return Resolve(source(), interfaceId);
        }
        catch
        {
            // UnauthorizedAccessException, EventLogNotFoundException (no WLAN
            // service, e.g. Server Core) or any other read error: no SSID.
            return null;
        }
    }

    /// <summary>
    /// Picks the SSID from events ordered newest first. Events of other
    /// interfaces are skipped when both GUIDs are known.
    /// </summary>
    internal static string? Resolve(IEnumerable<WlanEvent> newestFirst, string? interfaceId)
    {
        Guid? wanted = Guid.TryParse(interfaceId, out var g) ? g : null;

        foreach (var e in newestFirst.Take(MaxEventsScanned))
        {
            if (e.EventId is not (ConnectedEventId or DisconnectedEventId))
                continue;

            if (wanted is { } w && Guid.TryParse(e.InterfaceGuid, out var eventGuid) && eventGuid != w)
                continue;

            if (e.EventId == DisconnectedEventId)
                return null;

            var ssid = e.Ssid?.Trim();
            return string.IsNullOrEmpty(ssid) ? null : ssid;
        }

        return null;
    }

    private static IEnumerable<WlanEvent> ReadNewestFirst()
    {
        var query = new EventLogQuery(LogName, PathType.LogName, Query) { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        using var selector = new EventLogPropertySelector(new[]
        {
            "Event/EventData/Data[@Name='InterfaceGuid']",
            "Event/EventData/Data[@Name='SSID']",
        });

        for (var record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
        {
            using (record)
            {
                var values = record is EventLogRecord r ? r.GetPropertyValues(selector) : null;
                yield return new WlanEvent(
                    record.Id,
                    values is { Count: > 0 } ? values[0]?.ToString() : null,
                    values is { Count: > 1 } ? values[1] as string : null);
            }
        }
    }
}
