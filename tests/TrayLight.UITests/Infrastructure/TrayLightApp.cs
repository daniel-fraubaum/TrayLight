using System.Diagnostics;
using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.UIA3;
using Microsoft.Win32;

namespace TrayLight.UITests.Infrastructure;

/// <summary>
/// One running TrayLight.exe under test: started with the test startup hook so
/// the UI culture can be chosen, located in the notification area and driven
/// through its tray icon.
/// </summary>
internal sealed class TrayLightApp : IDisposable
{
    public const string ExecutableVariable = "TRAYLIGHT_EXE";
    private const string CultureVariable = "TRAYLIGHT_TEST_UI_CULTURE";
    private const string NotifyIconSettingsPath = @"Control Panel\NotifyIconSettings";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PopupTimeout = TimeSpan.FromSeconds(10);

    private readonly UIA3Automation _automation;

    private TrayLightApp(UIA3Automation automation, Process process, string executablePath, string culture)
    {
        _automation = automation;
        Process = process;
        ExecutablePath = executablePath;
        Culture = culture;
        Strings = LanguageStrings.Load(executablePath, culture);
    }

    public Process Process { get; }

    public string ExecutablePath { get; }

    public string Culture { get; }

    public LanguageStrings Strings { get; }

    /// <summary>
    /// TrayLight.exe to test: %TRAYLIGHT_EXE%, else the installed copy, else
    /// the publish output of the last installer build in this repo.
    /// </summary>
    public static string ResolveExecutable()
    {
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable(ExecutableVariable) is { Length: > 0 } fromEnv)
            candidates.Add(fromEnv);
        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TrayLight", "TrayLight.exe"));
        if (FindRepoRoot() is { } repo)
            candidates.Add(Path.Combine(repo, "src", "TrayLight.Installer", "obj", "Release", "publish", "TrayLight.exe"));

        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                "TrayLight.exe not found. Install the MSI, build the installer, or set " +
                $"{ExecutableVariable}. Looked in: {string.Join("; ", candidates)}");
    }

    public static string HookPath => Path.Combine(AppContext.BaseDirectory, "TrayLight.TestHooks.dll");

    /// <summary>Starts TrayLight with the given UI culture and waits for its tray icon.</summary>
    public static TrayLightApp Start(UIA3Automation automation, string executablePath, string culture)
    {
        StopAll();

        var psi = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
        };
        psi.Environment["DOTNET_STARTUP_HOOKS"] = HookPath;
        psi.Environment[CultureVariable] = culture;

        var process = Process.Start(psi) ?? throw new InvalidOperationException("TrayLight.exe did not start.");
        var app = new TrayLightApp(automation, process, executablePath, culture);
        app.FindTrayIcon(StartTimeout);
        return app;
    }

    /// <summary>Closes every running TrayLight (tests need exclusive access).</summary>
    public static void StopAll()
    {
        foreach (var process in Process.GetProcessesByName("TrayLight"))
        {
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(5000);
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }
            }
        }
    }

    /// <summary>Left-clicks the tray icon and returns the visible popup.</summary>
    public PopupPage OpenPopup()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (FindPopupWindow() is { } open)
                return PopupPage.Create(open, Strings);

            Click(FindTrayIcon(StartTimeout), right: false);
            var popup = Poll.Until(FindPopupWindow, PopupTimeout);
            if (popup is not null)
                return PopupPage.Create(popup, Strings);
        }
        throw new TimeoutException("The TrayLight popup did not open after clicking the tray icon.");
    }

    /// <summary>Quits through the tray menu so the icon is removed cleanly; kills as a fallback.</summary>
    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
            {
                Click(FindTrayIcon(TimeSpan.FromSeconds(5)), right: true);
                var quitName = Strings["MenuQuit"];
                var quit = Poll.Until(
                    () => _automation.GetDesktop()
                        .FindAllChildren(cf => cf.ByProcessId(Process.Id))
                        .SelectMany(w => w.FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem)))
                        .FirstOrDefault(m => string.Equals(m.Name, quitName, StringComparison.Ordinal)),
                    TimeSpan.FromSeconds(5));
                quit?.Patterns.Invoke.Pattern.Invoke();
                Process.WaitForExit(5000);
            }
        }
        catch (Exception)
        {
            // Fall through to Kill.
        }
        finally
        {
            if (!Process.HasExited)
            {
                Process.Kill();
                Process.WaitForExit(5000);
            }
            Process.Dispose();
        }
    }

    private AutomationElement? FindPopupWindow() =>
        _automation.GetDesktop().FindFirstChild(cf =>
            cf.ByProcessId(Process.Id)
              .And(cf.ByControlType(ControlType.Window))
              .And(cf.ByName("TrayLight")));

    private AutomationElement FindTrayIcon(TimeSpan timeout)
    {
        var icon = Poll.Until(() =>
        {
            if (Process.HasExited)
                throw new InvalidOperationException($"TrayLight exited with code {Process.ExitCode} during startup.");

            // New icons land in the overflow flyout on Windows 11. Promoting
            // the icon (same as Settings > Taskbar > Other system tray icons)
            // moves it next to the clock, where it can be clicked directly.
            NotifyIconPromotion.Promote();
            var taskbar = _automation.GetDesktop().FindFirstChild(cf => cf.ByClassName("Shell_TrayWnd"));
            return taskbar?.FindAllDescendants(cf => cf.ByAutomationId("NotifyItemIcon"))
                .FirstOrDefault(IsTrayLightIcon);
        }, timeout);

        return icon ?? throw new TimeoutException(
            "TrayLight tray icon not found in the taskbar. Is the desktop unlocked and Explorer running?");
    }

    // The icon's accessible name is its tooltip: "TrayLight" right after start,
    // then the multi-line summary that begins with the computer name.
    private static bool IsTrayLightIcon(AutomationElement element)
    {
        var name = element.Properties.Name.ValueOrDefault ?? string.Empty;
        return name.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            || name.Contains("TrayLight", StringComparison.OrdinalIgnoreCase);
    }

    private static void Click(AutomationElement element, bool right)
    {
        var r = element.BoundingRectangle;
        var center = new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2));
        if (right)
            Mouse.RightClick(center);
        else
            Mouse.LeftClick(center);
    }

    private static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TrayLight.sln")))
                return dir.FullName;
        }
        return null;
    }

    /// <summary>
    /// Pins TrayLight's notification icon to the taskbar via
    /// HKCU\Control Panel\NotifyIconSettings\*\IsPromoted and restores the
    /// previous values afterwards.
    /// </summary>
    internal static class NotifyIconPromotion
    {
        private static readonly Dictionary<string, int?> Original = new(StringComparer.OrdinalIgnoreCase);

        public static void Promote()
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsPath);
            if (root is null) return;

            foreach (var name in root.GetSubKeyNames())
            {
                using var entry = Registry.CurrentUser.OpenSubKey($@"{NotifyIconSettingsPath}\{name}", writable: true);
                if (entry?.GetValue("ExecutablePath") is not string exe ||
                    !exe.EndsWith(@"\TrayLight.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                var current = entry.GetValue("IsPromoted") as int?;
                if (current == 1) continue;

                lock (Original)
                    Original.TryAdd(name, current);
                entry.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
            }
        }

        public static void Restore()
        {
            lock (Original)
            {
                foreach (var (name, value) in Original)
                {
                    using var entry = Registry.CurrentUser.OpenSubKey($@"{NotifyIconSettingsPath}\{name}", writable: true);
                    if (entry is null) continue;
                    if (value is null)
                        entry.DeleteValue("IsPromoted", throwOnMissingValue: false);
                    else
                        entry.SetValue("IsPromoted", value.Value, RegistryValueKind.DWord);
                }
                Original.Clear();
            }
        }
    }
}

/// <summary>Simple polling helper for UI state that settles asynchronously.</summary>
internal static class Poll
{
    public static T? Until<T>(Func<T?> probe, TimeSpan timeout, TimeSpan? interval = null)
        where T : class
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var result = probe();
            if (result is not null || DateTime.UtcNow >= deadline) return result;
            Thread.Sleep(interval ?? TimeSpan.FromMilliseconds(250));
        }
    }

    public static bool Until(Func<bool> condition, TimeSpan timeout) =>
        Until(() => condition() ? (object?)true : null, timeout) is not null;
}
