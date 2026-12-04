using System.Reflection;

namespace TrayLight.Helpers;

/// <summary>
/// Version shown to users. Uses the informational version so prerelease
/// builds show "2.3.0-beta.1"; the "+commit" suffix the SDK appends is
/// dropped. Falls back to the three-part assembly version.
/// </summary>
public static class AppVersion
{
    public static string Display => Format(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(AppVersion).Assembly.GetName().Version);

    public static string Format(string? informationalVersion, Version? assemblyVersion)
    {
        var text = informationalVersion?.Split('+', 2)[0].Trim();
        if (!string.IsNullOrEmpty(text)) return text;
        return assemblyVersion?.ToString(3) ?? "0.0.0";
    }
}
