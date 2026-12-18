# TrayLight Registry Configuration

TrayLight reads **all** runtime configuration from the Windows registry under

```
HKLM\SOFTWARE\Policies\TrayLight\
```

The hive is populated via:

- **Microsoft Intune** – Settings Catalog rules pointing at the OMA-URIs below, **or**
- **Group Policy** – import `config/admx/TrayLight.admx` + `config/admx/en-US/TrayLight.adml` into your Central Store.

Missing values fall back to the in-app defaults (see `AppConfiguration.CreateDefault`). The app re-reads the registry once per minute, so policy refreshes take effect without restarting.

The ADMX template now exposes **every** field listed below — including per-tile
`Title`/`Icon`/`Position` (with `ShowNotificationBadge` available on `LastReboot`
and `StorageUsed` only, and `ShowSsid` on `NetworkInfo`) and full per-shortcut
configuration.

**Information tile click actions:** the updated app and templates add a
click-action selector to every tile policy. Deploy the rebuilt app as well as
importing both updated template files; updating the ADMX alone does not add
the feature to older app versions.

**Updating from 2.1.x:** version 2.2.0 adds `ShowSsid` to the network tile
policy, raises `Footer\InfoText` to 4000 and shortcut `Action` to 2048
characters for multi-language values, and documents the language tags in the
help texts. Import the new `TrayLight.admx` and `TrayLight.adml` to get
these (see [Updating the template](#updating-the-template)). Existing
settings keep working with the old template.

## Updating the template

**Group Policy:** replace both files in the Central Store.

**Intune:** there is no update button for imported ADMX files. Intune
identifies the template by its namespace (`TrayLight.Policies`), not by the
file name, and rejects a second upload with the same namespace while the old
one is imported.

- **Recommended: versioned namespace.** Create a copy with the namespace
  `TrayLight.Policies.v2` using `Set-AdmxNamespaceVersion.ps1`, import it next
  to the old template, move the settings in your existing profile to the
  `(v2)` policies, then delete the old template. The profile keeps its ID and
  assignments, and devices keep their settings throughout. Guide and script:
  [Update an imported ADMX](https://github.com/daniel-fraubaum/Intune/tree/main/ADMX/UpdateImportedADMX).
  Keep at most two versions in the tenant at once.
- **Lab alternative: delete and re-import.** Delete the profiles that use the
  template, delete the template, import the new files and rebuild the
  profiles. The profiles get new IDs and devices can briefly lose their
  settings. [`tests/Update-IntuneAdmx.ps1`](../../tests/Update-IntuneAdmx.ps1)
  automates this through Microsoft Graph, with a backup and restore.

Both ways write the same registry values below
`HKLM\SOFTWARE\Policies\TrayLight`, so TrayLight itself needs no change.
Details: [INTUNE-DEPLOYMENT.md](../../docs/INTUNE-DEPLOYMENT.md#updating-the-imported-template).

## Multi-language texts

Admin texts can hold several languages in one value, each starting with a
language tag `[xx]` or `[xx-YY]`:

```
[en]IT Support[de]IT-Support[nl]ICT-ondersteuning
```

Supported values: `Branding\Title`, `Branding\CompanyName`, `Footer\Text`,
`Footer\InfoText`, `InfoItems\<TypeName>\Title`, `Action`, `ConfirmationMessage`, `Shortcuts\<n>\Title`,
`Subtitle`, `Action`, `ConfirmationMessage` and `SuccessMessage`.

TrayLight shows the segment for the Windows display language: exact culture
(`de-AT`), then language (`de`), then English (`en`), then the first entry.
A sibling region is never used (`zh-TW` does not take `zh-CN`).

- Only a value that starts with a tag is multi-language. Untagged values work
  exactly as before.
- Tags must be real culture codes, so normal brackets (`[1]`, `[Info]`,
  `[C:]`) stay text.
- Tags are resolved first: InfoText markup and `{{Placeholder}}` tokens work
  inside every language.

Full example (registry values below `HKLM\SOFTWARE\Policies\TrayLight`):

```
Branding\Title                 [en]IT Support[de]IT-Support[nl]ICT-ondersteuning
Branding\CompanyName           [en]Contoso Ltd.[de]Contoso GmbH[nl]Contoso B.V.
Footer\Text                    [en]Service desk: +43 1 234 567[de]Servicedesk: +43 1 234 567
Footer\InfoText                [en]*Office Hours* | Mon-Fri 8-17 || *Hotline* | +43 1 234 567[de]*Bürozeiten* | Mo-Fr 8-17 || *Hotline* | +43 1 234 567
InfoItems\ComputerName\Title   [en]Device[de]Gerät[nl]Apparaat
Shortcuts\0\Title              [en]Service Desk[de]Servicedesk[nl]Helpdesk
Shortcuts\0\Subtitle           [en]Open a ticket[de]Ticket erstellen[nl]Ticket aanmaken
Shortcuts\0\Action             [en]https://help.contoso.com/en?device={{ComputerName}}[de]https://help.contoso.com/de?device={{ComputerName}}
```

German devices show "IT-Support", Austrian German devices fall back to `[de]`,
French devices fall back to `[en]`.
Use the *Imported Administrative templates* flow in Intune to configure them via the
UI; raw OMA-URI values still work and are documented here for reference.

## Layout

| Sub-key                         | Value name                  | Type      | Notes                                                                |
|---------------------------------|-----------------------------|-----------|----------------------------------------------------------------------|
| `Branding`                      | `Title`                     | REG_SZ    | Header text. Default `IT Support`.                                   |
| `Branding`                      | `AccentColor`               | REG_SZ    | `#RRGGBB` or `#AARRGGBB`. Default `#0078D4`.                         |
| `Branding`                      | `Logo`                      | REG_SZ    | URL (https://...) or local path of header logo. URLs are cached.    |
| `Branding`                      | `TrayIcon`                  | REG_SZ    | Local path or URL of a custom `.ico` for the normal state. URLs are cached to `%ProgramData%\TrayLight\Cache\tray-icon.ico`. Empty = built-in icon. |
| `Branding`                      | `TrayIconWarning`           | REG_SZ    | Local path or URL of a custom `.ico` shown while a tile reports a warning. URLs are cached to `%ProgramData%\TrayLight\Cache\tray-icon-warning.ico`. Empty = built-in warning icon. |
| `Branding`                      | `CompanyName`               | REG_SZ    | Shown in About / Welcome.                                            |
| `Branding`                      | `HideAttribution`           | REG_DWORD | `1` hides the "Powered by" line in the popup footer. Default `0` (shown). About dialog unaffected. |
| `Behavior`                      | `AutoStart`                 | REG_DWORD | `0`/`1`.                                                             |
| `Behavior`                      | `RefreshIntervalMinutes`    | REG_DWORD | `0` disables.                                                        |
| `Behavior`                      | `ShowWelcomeScreen`         | REG_DWORD | `0`/`1`.                                                             |
| `Behavior`                      | `NotifyOnUpdates`           | REG_DWORD | Master switch for tile warnings. `1` or not set: a tile warning switches the tray icon to the warning icon, marks the tile and sends a warning notification. `0`: none of this for any tile, per-tile `ShowNotificationBadge` is ignored. |
| `Behavior`                      | `RebootWarningDays`         | REG_DWORD | Days of uptime before Last-Reboot tile warns. `0` disables. Default `7`. |
| `Footer`                        | `Text`                      | REG_SZ    | Custom footer line above the hardcoded `Powered by headsinthecloud.blog`. |
| `Footer`                        | `ShowLastSync`              | REG_DWORD | `0`/`1`.                                                             |
| `Footer`                        | `InfoText`                  | REG_SZ    | Free-text block between Quick Actions and footer. Markup: `*bold*`, `|` line break, `||` blank line. Max 4000 chars in the ADMX template; empty hides the section. Supports language tags (see Multi-language texts). |
| `Logging`                       | `EnableEventLog`            | REG_DWORD | `0`/`1`.                                                             |
| `Logging`                       | `EnableFileLog`             | REG_DWORD | `0`/`1`.                                                             |
| `Logging`                       | `LogRetentionDays`          | REG_DWORD | Days kept.                                                           |
| `Logging`                       | `MinimumLevel`              | REG_SZ    | `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`.     |
| `InfoItems\<TypeName>`          | (subkey existence)          | -        | Presence of the per-tile subkey means the tile is enabled (the GP policy state controls this). Type names: `ComputerName`, `OsVersion`, `LastReboot`, `StorageUsed`, `NetworkInfo`, `SerialNumber`, `IntuneSync`. |
| `InfoItems\<TypeName>`          | `Position`                  | REG_DWORD | `-1` (hidden) or `0..7`.                                             |
| `InfoItems\<TypeName>`          | `Title`                     | REG_SZ    | Custom label override.                                               |
| `InfoItems\<TypeName>`          | `Icon`                      | REG_SZ    | Segoe Fluent Icons code, e.g. `E977`.                                |
| `InfoItems\<TypeName>`          | `ActionType`                | REG_SZ    | `default` (or absent) preserves built-in clicks; `url`, `app`, or `command` overrides the click action. |
| `InfoItems\<TypeName>`          | `Action`                    | REG_SZ    | URL, executable path, or PowerShell command. Required for custom actions; ignored for `default`. Supports language tags and `{{Placeholder}}` tokens. |
| `InfoItems\<TypeName>`          | `RequiresConfirmation`      | REG_DWORD | `1` prompts before the custom action runs; default `0`. |
| `InfoItems\<TypeName>`          | `ConfirmationMessage`       | REG_SZ    | Optional custom confirmation prompt; supports language tags. |
| `InfoItems\<TypeName>`          | `ShowNotificationBadge`     | REG_DWORD | `0`/`1`, not set = `1`. Honored only on `LastReboot` and `StorageUsed` (the only tiles that raise warnings), and only while `Behavior\NotifyOnUpdates` is `1` or not set. `0` keeps that tile from switching the tray icon, showing its warning marker and sending a notification. |
| `InfoItems\StorageUsed`         | `StorageLimit`              | REG_DWORD | Percent threshold for warning (0..100). Default `90`.                |
| `InfoItems\NetworkInfo`         | `ShowSsid`                  | REG_DWORD | `0`/`1`, not set = `1`. `1` shows the WiFi network name (SSID), read from the `Microsoft-Windows-WLAN-AutoConfig/Operational` event log (no WLAN API, so no location permission and no location prompt). `0` shows just "WiFi" and also leaves the SSID out of the tooltip, the `{{Network}}` placeholder and the copied system info. |
| `Shortcuts`                     | `AllowUserShortcuts`        | REG_DWORD | Master toggle. `0` hides every shortcut tile.                        |
| `Shortcuts\<n>`                 | `Title`                     | REG_SZ    | Required.                                                            |
| `Shortcuts\<n>`                 | `Subtitle`                  | REG_SZ    |                                                                      |
| `Shortcuts\<n>`                 | `Icon`                      | REG_SZ    | Segoe Fluent Icons code, e.g. `E8F2`.                                |
| `Shortcuts\<n>`                 | `ActionType`                | REG_SZ    | `url`, `app`, or `command`.                                          |
| `Shortcuts\<n>`                 | `Action`                    | REG_SZ    | URL / executable / command line. Supports `{{Placeholder}}` tokens (see below). |
| `Shortcuts\<n>`                 | `Position`                  | REG_DWORD | Sort order, `-1` hides.                                              |
| `Shortcuts\<n>`                 | `RequiresConfirmation`      | REG_DWORD | `0`/`1`.                                                             |
| `Shortcuts\<n>`                 | `ConfirmationMessage`       | REG_SZ    |                                                                      |
| `Shortcuts\<n>`                 | `SuccessMessage`            | REG_SZ    |                                                                      |

`<n>` is the slot number. The ADMX exposes slots `1` through `6`; the
registry reader accepts any numeric subkey, so additional slots can be
pushed via raw Settings Catalog OMA-URI rules if needed.

### Configure clicks on the top information tiles

In Group Policy or Intune's imported administrative templates, open
**TrayLight > Information Tiles**, enable the relevant tile policy, and set
its **Click action type** and **Action**. Keep the existing position, title,
icon and warning settings. This works for all seven tile types, regardless
of which six your organization displays.

Examples (choose **URL / Windows Settings link**):

| Tile | Action |
| --- | --- |
| OS Version | `ms-settings:about` |
| Last Reboot | `ms-settings:windowsupdate` |
| Storage | `ms-settings:storagesense` |
| Network | `ms-settings:network-status` |
| Serial Number | `https://helpdesk.example.com/device?serial={{SerialNumber}}` |

For **Application**, enter an executable path, such as
`C:\Windows\System32\msinfo32.exe`. For **PowerShell command**, enter the
PowerShell code itself. Actions run in the signed-in user's context without
elevation, using the same execution, placeholder and error-notification
handling as Quick Actions. Consider enabling confirmation for commands
that change the device.

Custom actions replace only the click behavior, not the displayed device
information or warnings. **Built-in behavior (default)** preserves the
existing copy actions on Computer Name, OS Version and Serial Number,
Intune's sync action on managed devices, and informational-only behavior on
the other tiles. Selecting a custom action for Intune replaces sync; choose
Built-in to keep sync. Switching back to Built-in ignores any saved Action
text. Policy changes are picked up within the existing one-minute polling
interval. Invalid custom action types or empty custom actions are rejected;
the app keeps its last valid configuration.

### Dynamic placeholders in `Action`

A shortcut or information-tile `Action` may embed `{{Placeholder}}` tokens that are replaced with
live device values **at the moment the button is clicked** (not when the policy
is read), so the data is always current.

| Placeholder        | Resolves to                                            |
| ------------------ | ------------------------------------------------------ |
| `{{ComputerName}}` | Device name                                            |
| `{{OsVersion}}`    | OS edition + version (e.g. `Win 11 Ent 25H2`)          |
| `{{LastReboot}}`   | Relative uptime (e.g. `4h 11m ago`)                    |
| `{{Storage}}`      | Storage usage (e.g. `66% used`)                        |
| `{{SerialNumber}}` | Hardware serial number                                 |
| `{{IntuneSync}}`   | Last Intune sync (e.g. `13m ago` or `Not enrolled`)    |
| `{{Network}}`      | Network type, SSID on WiFi and IP (e.g. `WiFi Contoso - 10.0.0.4`). No SSID when `ShowSsid` is 0 |
| `{{UserName}}`     | Current logged-in user                                 |
| `{{DomainName}}`   | AD domain or workgroup name                            |

- For `url` actions that start with `mailto:` or `https://`, substituted values
  are automatically URL-encoded (`Uri.EscapeDataString`) so spaces and special
  characters don't break the link.
- For `app` and `command` actions the raw value is inserted without encoding.
- A token that can't be resolved (e.g. a disabled tile) becomes `N/A`.

**Example** (pre-filled support mail):

```
mailto:it@example.com?subject=Support - {{ComputerName}}&body=Device: {{ComputerName}}%0AOS: {{OsVersion}}%0ASerial: {{SerialNumber}}%0AIntune Sync: {{IntuneSync}}
```

