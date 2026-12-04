# TrayLight tests

| Folder / file | What it is | Runs in CI |
|---|---|---|
| `TrayLight.Tests` | Unit tests (xUnit) | Yes |
| `TrayLight.UITests` | FlaUI UI tests for the tray popup | No, local only |
| `SmokeTest.ps1` | Install, policy and event log smoke test | No, local only |
| `Update-IntuneAdmx.ps1` | Re-imports the ADMX into an Intune test tenant and rebuilds the profiles | No, local only |
| `TrayLight.TestHooks` | Startup hook that switches the UI language for tests | Built only, never shipped |
| `Policies/*.json` | Policy sets shared by the smoke test and the UI tests | |

The UI tests and the smoke test change machine state (HKLM policies, the
installed app, the running TrayLight). Run them on a test machine or VM from
an **elevated** PowerShell on an unlocked desktop.

## Unit tests

```pwsh
dotnet test tests/TrayLight.Tests/TrayLight.Tests.csproj -p:Platform=x64
```

On Windows on ARM the tests run as x64 under emulation, so the x64 .NET 10
Desktop Runtime has to be installed.

## Smoke test

Build the MSI first, then:

```pwsh
.\tests\SmokeTest.ps1
.\tests\SmokeTest.ps1 -UiLanguage de-DE
.\tests\SmokeTest.ps1 -PolicyFile .\tests\Policies\UITest-SevenTiles.json -UiLanguage nl-NL -KeepRunning
.\tests\SmokeTest.ps1 -PolicyFile .\tests\Policies\Smoke-HideSsid.json -RefreshCycles 2
```

The script installs the MSI silently as an upgrade, backs up and applies the
policy set, starts TrayLight, waits for the first refresh (or
`-RefreshCycles` refreshes) and reports every TrayLight entry from the
Application event log. Errors fail the run, warnings are listed. It then
checks the location privacy store
(`HKCU\...\CapabilityAccessManager\ConsentStore\location\NonPackaged`):
TrayLight must not appear there or get a newer `LastUsedTimeStart`. At the end
it stops the test instance and restores the original policies
(`-KeepRunning` and `-KeepPolicies` skip that). Exit code 0 means passed.

`Smoke-HideSsid.json` sets `ShowSsid = 0` and a one minute refresh interval,
so two refresh cycles take about a minute and a half. `MultiLanguage.json`
uses language tags (`[en]...[de]...[nl]...`) in every admin text; run it with
`-UiLanguage en-US`, `de-DE` and `nl-NL`. The resolved texts are checked by the
UI tests, since the event log does not contain them.

## UI tests

The UI tests are skipped unless `TRAYLIGHT_UI_TESTS=1` is set:

```pwsh
$env:TRAYLIGHT_UI_TESTS = '1'
dotnet test tests/TrayLight.UITests/TrayLight.UITests.csproj -p:Platform=x64
```

They test the installed `C:\Program Files\TrayLight\TrayLight.exe` (or the
path in `TRAYLIGHT_EXE`, or the last installer build). Each test applies a
policy set, starts TrayLight in a given UI language, pins the tray icon to the
taskbar, clicks it and reads the popup through UI Automation:

- tile titles, values and value tooltips, shortcut labels, footer
- no title tooltip when the title fits
- long German and Dutch titles wrap and grow their row, no scrollbar
- seven tiles fill four rows and fit on screen
- with `ShowSsid = 0` the network tile and its tooltip show only the plain
  medium label (WiFi, Ethernet, VPN), never a network name
- multi-language admin texts (`MultiLanguage.json`) show the UI language in
  en-US, de-DE, nl-NL, de-AT (language fallback) and fr-FR (English and
  first-entry fallback), including the info text markup. Expected texts are
  resolved with the app's own `LocalizedText.cs`, linked into the project

The SSID itself (event log 8001/8003, access denied, empty log) is covered by
the unit tests, because a test VM usually has no WiFi adapter.

Policies, the tray icon pinning and a TrayLight that was running before are
restored afterwards. Do not use mouse or keyboard while they run.

## Policy files

Each top-level property is a key path below
`HKLM\SOFTWARE\Policies\TrayLight`, with `/` as separator. Strings become
`REG_SZ`, numbers and booleans `REG_DWORD`. Properties starting with `_` are
comments.

```json
{
  "_description": "Example",
  "Behavior": { "ShowWelcomeScreen": 0 },
  "InfoItems/ComputerName": { "Position": 0, "Title": "Device" }
}
```

## UI language

TrayLight follows the Windows display language. For tests,
`TrayLight.TestHooks` is loaded through `DOTNET_STARTUP_HOOKS` and sets the UI
culture from `TRAYLIGHT_TEST_UI_CULTURE` before the app starts, so Windows
itself stays unchanged. The hook is not part of the app or the MSI.

## Intune ADMX update

`Update-IntuneAdmx.ps1` checks that the current ADMX imports into Intune and
moves an existing test profile over to it. It uses Microsoft Graph
PowerShell (the module is installed if missing) and needs
`DeviceManagementConfiguration.ReadWrite.All`.

1. Finds the uploaded TrayLight ADMX and the profiles that use it.
2. Writes a JSON backup of their values and assignments to
   `tests/IntuneBackup` (gitignored, it contains tenant data).
3. Uploads a preflight copy under a temporary namespace and removes it again,
   so a broken ADMX is caught before anything is deleted.
4. Deletes the profiles and the old ADMX, uploads the new ADMX and ADML,
   recreates the profiles with the same names, values and assignments.

```powershell
.\tests\Update-IntuneAdmx.ps1 -WhatIf -UseDeviceCode
.\tests\Update-IntuneAdmx.ps1 -UseDeviceCode
.\tests\Update-IntuneAdmx.ps1 -RestoreFromBackup .\tests\IntuneBackup\TrayLight-<stamp>.json
```

`-WhatIf` only reads and lists every planned change with its Graph URL. Use
the script in a test tenant only: deleting and recreating a profile gives it
a new ID, and devices can briefly lose the settings in between.
