using TrayLight.Models;

namespace TrayLight.Services.Configuration;

/// <summary>
/// Reads <see cref="AppConfiguration"/> values from a flat registry layout
/// rooted at <c>HKLM\SOFTWARE\Policies\TrayLight</c>. Missing values are
/// silently filled in from <see cref="AppConfiguration.CreateDefault"/>.
/// Admin texts are resolved to the UI language here (see <see cref="LocalizedText"/>).
/// </summary>
internal static class RegistryConfigurationReader
{
    private const string Branding   = "Branding";
    private const string Footer     = "Footer";
    private const string Behavior   = "Behavior";
    private const string Logging    = "Logging";
    private const string InfoItems  = "InfoItems";
    private const string Shortcuts  = "Shortcuts";

    public static AppConfiguration Read(IRegistryConfigurationSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var defaults = AppConfiguration.CreateDefault();

        return new AppConfiguration
        {
            Branding  = ReadBranding(source, defaults.Branding),
            Footer    = ReadFooter(source, defaults.Footer),
            Behavior  = ReadBehavior(source, defaults.Behavior),
            Logging   = ReadLogging(source, defaults.Logging),
            InfoItems = ReadInfoItems(source),
            Shortcuts = ReadShortcuts(source),
        };
    }

    private static BrandingConfig ReadBranding(IRegistryConfigurationSource s, BrandingConfig d) => new()
    {
        Title           = Text(s, Branding, "Title")             ?? d.Title,
        Logo            = s.GetString(Branding, "Logo")        ?? d.Logo,
        AccentColor     = s.GetString(Branding, "AccentColor") ?? d.AccentColor,
        TrayIcon        = s.GetString(Branding, "TrayIcon")    ?? d.TrayIcon,
        TrayIconWarning = s.GetString(Branding, "TrayIconWarning") ?? d.TrayIconWarning,
        CompanyName     = Text(s, Branding, "CompanyName")       ?? d.CompanyName,
        HideAttribution = s.GetInt(Branding, "HideAttribution") is { } h ? h != 0 : d.HideAttribution,
    };

    private static FooterConfig ReadFooter(IRegistryConfigurationSource s, FooterConfig d) => new()
    {
        Text         = Text(s, Footer, "Text") ?? d.Text,
        ShowLastSync = s.GetInt(Footer, "ShowLastSync") is { } b ? b != 0 : d.ShowLastSync,
        InfoText     = Text(s, Footer, "InfoText") ?? d.InfoText,
    };

    private static BehaviorConfig ReadBehavior(IRegistryConfigurationSource s, BehaviorConfig d) => new()
    {
        AutoStart              = s.GetInt(Behavior, "AutoStart") is { } a              ? a != 0 : d.AutoStart,
        RefreshIntervalMinutes = s.GetInt(Behavior, "RefreshIntervalMinutes")          ?? d.RefreshIntervalMinutes,
        ShowWelcomeScreen      = s.GetInt(Behavior, "ShowWelcomeScreen") is { } w      ? w != 0 : d.ShowWelcomeScreen,
        NotifyOnUpdates        = s.GetInt(Behavior, "NotifyOnUpdates") is { } n        ? n != 0 : d.NotifyOnUpdates,
        RebootWarningDays      = s.GetInt(Behavior, "RebootWarningDays")               ?? d.RebootWarningDays,
    };

    private static LoggingConfig ReadLogging(IRegistryConfigurationSource s, LoggingConfig d) => new()
    {
        EnableEventLog   = s.GetInt(Logging, "EnableEventLog")   is { } e ? e != 0 : d.EnableEventLog,
        EnableFileLog    = s.GetInt(Logging, "EnableFileLog")    is { } f ? f != 0 : d.EnableFileLog,
        LogRetentionDays = s.GetInt(Logging, "LogRetentionDays") ?? d.LogRetentionDays,
        MinimumLevel     = s.GetString(Logging, "MinimumLevel")  ?? d.MinimumLevel,
    };

    private static List<InfoItemConfig> ReadInfoItems(IRegistryConfigurationSource s)
    {
        var list = new List<InfoItemConfig>();
        foreach (var typeName in s.GetSubKeyNames(InfoItems))
        {
            if (!Enum.TryParse<InfoItemType>(typeName, ignoreCase: true, out var type) ||
                type == InfoItemType.Unknown)
                continue;

            var sub = $"{InfoItems}\\{typeName}";
            list.Add(new InfoItemConfig
            {
                Type                  = type,
                Position              = s.GetInt(sub, "Position") ?? -1,
                // Presence of the per-tile subkey means the policy is "Enabled"
                // (Group Policy removes the values when set to Disabled / Not
                // Configured). Legacy "Enabled" REG_DWORD is still honored if
                // explicitly set to 0 to preserve backward compatibility.
                Enabled               = s.GetInt(sub, "Enabled") is { } e ? e != 0 : true,
                Title                 = Text(s, sub, "Title"),
                Icon                  = s.GetString(sub, "Icon"),
                ActionType            = ParseInfoItemActionType(s.GetString(sub, "ActionType")),
                Action                = Text(s, sub, "Action"),
                RequiresConfirmation  = s.GetInt(sub, "RequiresConfirmation") is { } r && r != 0,
                ConfirmationMessage   = Text(s, sub, "ConfirmationMessage"),
                ShowNotificationBadge = s.GetInt(sub, "ShowNotificationBadge") is { } b ? b != 0 : null,
                UptimeDaysLimit       = s.GetInt(sub, "UptimeDaysLimit"),
                StorageLimit          = s.GetInt(sub, "StorageLimit"),
                ShowSsid              = s.GetInt(sub, "ShowSsid") is { } ssid ? ssid != 0 : null,
            });
        }
        return list;
    }

    private static List<ShortcutConfig> ReadShortcuts(IRegistryConfigurationSource s)
    {
        // Shortcuts use ordered numeric subkeys (\0, \1, \2 ...). Out-of-range
        // or non-numeric subkeys are read in alphabetical order after numeric ones.
        var keys  = s.GetSubKeyNames(Shortcuts);
        var sorted = keys
            .Select(k => (Key: k, IsNumber: int.TryParse(k, out var n), Number: int.TryParse(k, out var m) ? m : int.MaxValue))
            .OrderBy(t => t.IsNumber ? 0 : 1)
            .ThenBy(t => t.Number)
            .ThenBy(t => t.Key, StringComparer.OrdinalIgnoreCase);

        var list = new List<ShortcutConfig>();
        foreach (var (key, _, _) in sorted)
        {
            var sub = $"{Shortcuts}\\{key}";
            var actionType = ParseActionType(s.GetString(sub, "ActionType"));
            list.Add(new ShortcutConfig
            {
                Title                = Text(s, sub, "Title")    ?? string.Empty,
                Subtitle             = Text(s, sub, "Subtitle") ?? string.Empty,
                Icon                 = s.GetString(sub, "Icon")     ?? string.Empty,
                ActionType           = actionType,
                Action               = Text(s, sub, "Action")   ?? string.Empty,
                Position             = s.GetInt(sub, "Position")    ?? -1,
                RequiresConfirmation = s.GetInt(sub, "RequiresConfirmation") is { } r && r != 0,
                ConfirmationMessage  = Text(s, sub, "ConfirmationMessage"),
                SuccessMessage       = Text(s, sub, "SuccessMessage"),
            });
        }
        return list;
    }

    /// <summary>
    /// Reads an admin-configured text and resolves its language tags
    /// (<c>[en]...[de]...</c>) for the UI culture. Every user-visible text goes
    /// through here, before any markup or placeholder processing.
    /// </summary>
    private static string? Text(IRegistryConfigurationSource s, string subPath, string valueName) =>
        LocalizedText.Resolve(s.GetString(subPath, valueName));

    private static ShortcutActionType ParseActionType(string? value) =>
        Enum.TryParse<ShortcutActionType>(value, ignoreCase: true, out var t) ? t : ShortcutActionType.Unknown;

    private static ShortcutActionType? ParseInfoItemActionType(string? value) =>
        string.IsNullOrWhiteSpace(value) || string.Equals(value, "default", StringComparison.OrdinalIgnoreCase)
            ? null
            : ParseActionType(value);
}
