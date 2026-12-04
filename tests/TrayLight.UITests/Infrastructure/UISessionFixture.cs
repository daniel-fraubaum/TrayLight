using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.UIA3;
using Xunit;

namespace TrayLight.UITests.Infrastructure;

/// <summary>
/// Shared state for all UI tests: one UIA3 automation instance, a backup of
/// the existing TrayLight policies (restored at the end), and a record of any
/// TrayLight that was running before, so it can be started again afterwards.
/// </summary>
public sealed class UISessionFixture : IDisposable
{
    private readonly RegistrySnapshot? _policyBackup;
    private readonly List<string> _previouslyRunning = new();
    private readonly bool _active;
    private TrayLightApp? _current;

    public UISessionFixture()
    {
        if (UITestEnvironment.SkipReason is not null) return;
        _active = true;

        // Physical pixel coordinates for UIA bounds and mouse clicks on
        // scaled displays (this test VM runs at 200%).
        _ = SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2

        Automation = new UIA3Automation();
        ExecutablePath = TrayLightApp.ResolveExecutable();
        _policyBackup = PolicyRegistry.Snapshot();

        foreach (var process in Process.GetProcessesByName("TrayLight"))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path)
                        _previouslyRunning.Add(path);
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Not accessible; it will be stopped but not restarted.
                }
            }
        }
        TrayLightApp.StopAll();
    }

    internal UIA3Automation Automation { get; } = null!;

    internal string ExecutablePath { get; } = string.Empty;

    /// <summary>
    /// Applies a policy set from tests/Policies, (re)starts TrayLight in the
    /// given UI culture and opens the popup.
    /// </summary>
    internal PopupPage OpenPopup(string policySetName, string culture, out PolicySet policy)
    {
        _current?.Dispose();
        _current = null;

        policy = PolicySet.LoadNamed(policySetName);
        PolicyRegistry.Apply(policy);

        _current = TrayLightApp.Start(Automation, ExecutablePath, culture);
        return _current.OpenPopup();
    }

    /// <summary>Bounds of the taskbar, in the same coordinates as the popup.</summary>
    internal Rectangle TaskbarBounds =>
        Automation.GetDesktop().FindFirstChild(cf => cf.ByClassName("Shell_TrayWnd"))?.BoundingRectangle
        ?? Rectangle.Empty;

    internal Rectangle DesktopBounds => Automation.GetDesktop().BoundingRectangle;

    public void Dispose()
    {
        if (!_active) return;

        try
        {
            _current?.Dispose();
        }
        finally
        {
            PolicyRegistry.Restore(_policyBackup);
            TrayLightApp.NotifyIconPromotion.Restore();
            Automation.Dispose();

            // Start a previously running TrayLight again through Explorer so it
            // runs with the normal (non-elevated) user token, like at logon.
            foreach (var path in _previouslyRunning.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose();
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}

[CollectionDefinition(Name)]
public sealed class UICollection : ICollectionFixture<UISessionFixture>
{
    public const string Name = "TrayLight UI";
}
