using System.Globalization;

/// <summary>
/// .NET startup hook used only by the local test harness. The runtime calls
/// <see cref="Initialize"/> on the main thread before TrayLight's Main runs
/// when DOTNET_STARTUP_HOOKS points at this assembly. If the
/// TRAYLIGHT_TEST_UI_CULTURE environment variable holds a culture name
/// (for example de-DE or nl-NL), it becomes the process UI culture, which
/// LocalizationService then picks up exactly as it would pick up the Windows
/// display language.
/// </summary>
/// <remarks>
/// The runtime requires this type to be named StartupHook and to live in the
/// global namespace.
/// </remarks>
internal static class StartupHook
{
    public const string CultureVariable = "TRAYLIGHT_TEST_UI_CULTURE";

    public static void Initialize()
    {
        var name = Environment.GetEnvironmentVariable(CultureVariable);
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var culture = CultureInfo.GetCultureInfo(name.Trim());
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
        catch (CultureNotFoundException)
        {
            // Unknown culture name: keep the Windows display language.
        }
    }
}
