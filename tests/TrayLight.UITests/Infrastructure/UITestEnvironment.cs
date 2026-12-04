using System.Security.Principal;
using Xunit;

namespace TrayLight.UITests.Infrastructure;

/// <summary>
/// Decides whether the local UI tests may run. They change machine policy,
/// restart TrayLight and click the taskbar, so they are opt-in: set
/// TRAYLIGHT_UI_TESTS=1 in an elevated shell on an unlocked desktop.
/// </summary>
internal static class UITestEnvironment
{
    public const string EnableVariable = "TRAYLIGHT_UI_TESTS";

    public static string? SkipReason
    {
        get
        {
            if (!string.Equals(Environment.GetEnvironmentVariable(EnableVariable), "1", StringComparison.Ordinal))
                return $"Local UI test. Set {EnableVariable}=1 to run it (elevated shell, unlocked desktop).";

            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return "UI tests need an elevated shell because they write HKLM\\SOFTWARE\\Policies\\TrayLight.";

            return null;
        }
    }
}

/// <summary>Fact that is skipped unless the UI test environment is enabled.</summary>
public sealed class UIFactAttribute : FactAttribute
{
    public UIFactAttribute()
    {
        if (UITestEnvironment.SkipReason is { } reason) Skip = reason;
    }
}

/// <summary>Theory that is skipped unless the UI test environment is enabled.</summary>
public sealed class UITheoryAttribute : TheoryAttribute
{
    public UITheoryAttribute()
    {
        if (UITestEnvironment.SkipReason is { } reason) Skip = reason;
    }
}
