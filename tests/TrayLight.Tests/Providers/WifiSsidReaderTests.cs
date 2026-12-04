using System.Diagnostics.Eventing.Reader;
using TrayLight.Services.Providers;
using Xunit;

namespace TrayLight.Tests.Providers;

/// <summary>
/// The SSID comes from the WLAN-AutoConfig event log instead of the WLAN API,
/// which Windows 11 24H2 treats as location access (#29). The newest 8001
/// (connected) or 8003 (disconnected) event decides; any failure means no SSID.
/// </summary>
public class WifiSsidReaderTests
{
    private const string WifiGuid = "{6B1F2C1E-0A3B-4D52-9C1A-2E7F00C0FFEE}";
    private const string OtherGuid = "{11111111-2222-3333-4444-555555555555}";

    private static WifiSsidReader.WlanEvent Connected(string ssid, string guid = WifiGuid) =>
        new(WifiSsidReader.ConnectedEventId, guid.Trim('{', '}'), ssid);

    private static WifiSsidReader.WlanEvent Disconnected(string ssid, string guid = WifiGuid) =>
        new(WifiSsidReader.DisconnectedEventId, guid.Trim('{', '}'), ssid);

    [Fact]
    public void Newest_8001_returns_its_ssid()
    {
        var ssid = WifiSsidReader.TryGetSsid(WifiGuid, () => new[]
        {
            Connected("Contoso-Corp"),
            Disconnected("Contoso-Guest"),
            Connected("Contoso-Guest"),
        });

        Assert.Equal("Contoso-Corp", ssid);
    }

    [Fact]
    public void Newest_8003_means_no_ssid()
    {
        var ssid = WifiSsidReader.TryGetSsid(WifiGuid, () => new[]
        {
            Disconnected("Contoso-Corp"),
            Connected("Contoso-Corp"),
        });

        Assert.Null(ssid);
    }

    [Fact]
    public void Empty_log_means_no_ssid()
    {
        Assert.Null(WifiSsidReader.TryGetSsid(WifiGuid, () => Array.Empty<WifiSsidReader.WlanEvent>()));
    }

    [Fact]
    public void Access_denied_means_no_ssid()
    {
        Assert.Null(WifiSsidReader.TryGetSsid(WifiGuid, () => throw new UnauthorizedAccessException()));
    }

    [Fact]
    public void Access_denied_while_reading_means_no_ssid()
    {
        // EventLogReader fails on the first ReadEvent, i.e. during enumeration.
        static IEnumerable<WifiSsidReader.WlanEvent> Denied()
        {
            throw new UnauthorizedAccessException("Attempted to perform an unauthorized operation.");
#pragma warning disable CS0162 // Unreachable code: makes this an iterator.
            yield break;
#pragma warning restore CS0162
        }

        Assert.Null(WifiSsidReader.TryGetSsid(WifiGuid, Denied));
    }

    [Fact]
    public void Missing_log_means_no_ssid()
    {
        Assert.Null(WifiSsidReader.TryGetSsid(WifiGuid, () => throw new EventLogNotFoundException()));
    }

    [Fact]
    public void Events_of_other_interfaces_are_skipped()
    {
        var ssid = WifiSsidReader.TryGetSsid(WifiGuid, () => new[]
        {
            Disconnected("Neighbour", OtherGuid),
            Connected("Contoso-Corp"),
        });

        Assert.Equal("Contoso-Corp", ssid);
    }

    [Fact]
    public void Disconnect_of_another_interface_does_not_hide_the_ssid()
    {
        var ssid = WifiSsidReader.TryGetSsid(WifiGuid, () => new[]
        {
            Connected("Neighbour", OtherGuid),
            Connected("Contoso-Corp"),
        });

        Assert.Equal("Contoso-Corp", ssid);
    }

    [Fact]
    public void Blank_ssid_means_no_ssid()
    {
        Assert.Null(WifiSsidReader.TryGetSsid(WifiGuid, () => new[] { Connected("  ") }));
    }

    [Fact]
    public void Unknown_interface_id_uses_the_newest_event()
    {
        var ssid = WifiSsidReader.TryGetSsid(string.Empty, () => new[]
        {
            Connected("Contoso-Corp", OtherGuid),
        });

        Assert.Equal("Contoso-Corp", ssid);
    }
}
