# TrayLight Intune Deployment

A 15-minute guide for IT administrators who want to roll out TrayLight to
their managed Windows devices via **Microsoft Intune** (or classic Group
Policy). All configuration is pushed through the Windows registry under
`HKLM\SOFTWARE\Policies\TrayLight\` using the supplied ADMX template.

## 1. Download the MSI

Grab the latest signed MSI from the GitHub Releases page:

- **Releases:** <https://github.com/daniel-fraubaum/TrayLight/releases>
- **Latest:** <https://github.com/daniel-fraubaum/TrayLight/releases/latest>
- **Asset name:** `TrayLight-vX.Y.Z.msi` (≈ 70 MB, self-contained — no .NET
  runtime required on the target device)

While you're on the release page, also download the two Group Policy
template files for use in step 3:

- `TrayLight.admx`
- `TrayLight.adml`

> If they're not attached to the release, fetch them from the repo at
> [`config/admx/TrayLight.admx`](../config/admx/TrayLight.admx) and
> [`config/admx/en-US/TrayLight.adml`](../config/admx/en-US/TrayLight.adml).

## 2. Deploy the MSI via Intune

1. **Apps ▸ Windows ▸ Add ▸ Line-of-business app** → upload
   `TrayLight-vX.Y.Z.msi`.
2. **App information**:
   - **Publisher:** `headsinthecloud.blog`
   - **Command-line arguments:** *(leave blank — `/qn` is implied for LOB)*
   - **Ignore app version:** *No* (so upgrades replace the previous version
     in place).
   - **Logo:** upload a 256×256 PNG of your choice. This icon appears in
     the **Company Portal**, in the Intune admin center app list, and in
     any toast Intune raises for this app. It is purely cosmetic and is
     **not** the in-app TrayLight branding (configure that separately
     via the `Branding\Logo` policy — see [section 3b](#3b-customer-logo)).
3. **Assignments** → *Required* for the device groups that should run
   TrayLight.

That's it for the install. LOB MSI deployments run silently by default;
no command-line arguments are needed.

### What the install does

- Installs to `C:\Program Files\TrayLight\`.
- Writes `HKLM\Software\Microsoft\Windows\CurrentVersion\Run\TrayLight`
  so TrayLight launches automatically on every user logon.
- Registers an uninstall entry under
  `Uninstall\{2493D886-5C60-45E0-95BE-7F450BE2C2FC}` with
  `Publisher = headsinthecloud.blog`.
- Removes the Run key on uninstall. Major-version upgrades replace the
  previous install in place.

To suppress auto-start without uninstalling, push `Behavior\AutoStart = 0`
(REG_DWORD) via the *Auto-start at logon* ADMX policy — TrayLight then
exits immediately when the Run key launches it.

### Manual install / uninstall (for reference)

If you ever need to invoke the MSI by hand (RMM, scripted deployment,
troubleshooting):

```pwsh
# install
msiexec /i TrayLight-vX.Y.Z.msi /qn

# uninstall
msiexec /x {2493D886-5C60-45E0-95BE-7F450BE2C2FC} /qn
```

### Warning thresholds

TrayLight only raises a tray-icon warning for two scenarios:

| Trigger          | Registry value                                                                       | Default |
| ---------------- | ------------------------------------------------------------------------------------ | ------- |
| Storage full     | `HKLM\SOFTWARE\Policies\TrayLight\InfoItems\StorageUsed\StorageLimit` (REG_DWORD %)  | `90`    |
| Reboot overdue   | `HKLM\SOFTWARE\Policies\TrayLight\Behavior\RebootWarningDays` (REG_DWORD days)       | `7`     |

Set `RebootWarningDays = 0` to disable the reboot warning entirely. All
other tiles (Computer Name, OS Version, Network, Identity, Intune Sync,
Serial Number) are informational and never raise warnings.

### Tray icon visibility

After installation, the TrayLight icon may appear in the taskbar overflow
area (the `^` arrow). To keep it permanently visible, drag the icon from
the overflow onto the main taskbar. This is a one-time action per user —
Windows remembers the preference. This is a Windows limitation that
affects all system tray applications and cannot be controlled via policy.
Consider informing end users about this step via email or your internal IT
knowledge base, especially during initial rollout.

## 3. Configure TrayLight via ADMX

TrayLight is configured exclusively through ADMX-based policies. The
template is shipped with each release (and lives in
[`config/admx/`](../config/admx/) in this repo).

### 3a. Imported Administrative Template

1. Go to **Devices ▸ Configuration ▸ Import ADMX** and upload:
   - `TrayLight.admx`
   - `TrayLight.adml` (the `en-US` localization)

   Updating from 2.1.x: version 2.2.0 adds the `ShowSsid` field to the
   network tile policy, raises the Info text limit to 4000 and the shortcut
   Action limit to 2048 characters for multi-language values, and explains
   the language tags in the help texts. To get these, import the new files
   as described in [Updating the imported template](#updating-the-imported-template).
   Existing profiles keep working with the old template.
2. Create a new **Imported Administrative templates** profile. The
   template exposes the full configuration surface:

   - **Branding** — Title, AccentColor, Logo, TrayIcon, TrayIconWarning
     (custom warning-state tray icon, see [section 3c](#3c-customer-logo)), CompanyName,
     HideAttribution (hides the "Powered by" footer line; About dialog
     unaffected)
   - **Behavior** — AutoStart, RefreshIntervalMinutes, ShowWelcomeScreen,
     NotifyOnUpdates, RebootWarningDays
   - **Footer** — Text, ShowLastSync, InfoText
   - **Logging** — Event log, file log, retention, minimum level
   - **Information Tiles** — one policy per tile (`ComputerName`,
     `OsVersion`, `LastReboot`, `StorageUsed`, `NetworkInfo`,
     `SerialNumber`, `IntuneSync`). Each policy exposes Enabled (0/1),
     Position (0–7), Title override and Icon (Segoe Fluent Icons code).
     Only `LastReboot` and `StorageUsed` can raise warnings, so
     `ShowNotificationBadge` is exposed on those two tiles. `StorageUsed`
     adds a `StorageLimit` (% threshold) field. `NetworkInfo` adds
     `ShowSsid` (0/1, default 1).

     **WiFi name and location privacy:** the `NetworkInfo` tile reads the
     WiFi network name (SSID) from the `WLAN-AutoConfig` event log, which
     standard users can read. TrayLight does not use the WLAN API, so it
     needs no location permission and Windows 11 24H2 and later show no
     location icon or "TrayLight is using your location" notification. Set
     `ShowSsid` to 0 to show just "WiFi"; the SSID is then also left out of
     the tooltip, the `{{Network}}` placeholder and the copied system info.
     If the log can't be read, the tile shows "WiFi" without a name.

     **Warning precedence:** *Behavior > Show notification badges*
     (`NotifyOnUpdates`) is the master switch. Set to Disabled, no tile
     switches the tray icon to the warning icon, shows a warning marker or
     sends a warning notification, even when a tile's
     `ShowNotificationBadge` is 1 (the template default). The per-tile value
     only applies while the master switch is Enabled or Not configured.
   - **Shortcuts** — a master *Allow shortcut tiles* toggle plus six
     individually configurable slots (*Shortcut slot 1* … *Shortcut slot 6*).
     Each slot exposes Title, Subtitle, ActionType
     (`url` / `app` / `command`), Action, Icon and
     Position. The **Action** field supports dynamic `{{Placeholder}}`
     tokens (e.g. `{{ComputerName}}`, `{{OsVersion}}`, `{{SerialNumber}}`,
     `{{IntuneSync}}`) that are replaced with live device values when the
     button is clicked — see [3d. Dynamic placeholders](#3d-dynamic-placeholders-in-shortcut-actions).

3. Assign the profile to the same device groups as the MSI.

> **Localized UI vs. ADMX text.** TrayLight auto-detects the Windows display
> language and shows its built-in UI strings in English, German, French, Dutch
> or Simplified Chinese accordingly. Any text you configure through ADMX (tile titles, footer text,
> info text, shortcut titles, branding title, …) **always overrides** the
> auto-detected language — the localized strings are only the defaults used when
> no ADMX value is set.
>
> **ADMX overrides as a localization mechanism.** Because every visible string
> can be overridden, ADMX doubles as a way to localize TrayLight into a language
> that isn't built in. If your organization needs a language other than English,
> German or French, simply set all visible strings (tile titles, header/branding
> title, shortcut labels, footer and info text) to that language via the Intune
> Settings Catalog — no code change, PR or new release required.
>
> **Several languages in one profile.** Language tags put every language into
> one value, for example `[en]IT Support[de]IT-Support`. See
> [3e. Multi-language texts](#3e-multi-language-texts).

#### Updating the imported template

Intune has no update button for imported ADMX files. It identifies a template
by the namespace inside the ADMX (`TrayLight.Policies`), not by the file name.
While the old template is imported, Intune rejects a second upload with the
same namespace, even under a different file name. There are two ways to get a
new version in.

**Recommended: versioned namespace.** Import the new version next to the old
one under its own namespace and move the settings over in your existing
profile. The profile keeps its ID, assignments and reporting, and devices keep
their settings the whole time. The full guide and the script are in
[Update an imported ADMX](https://github.com/daniel-fraubaum/Intune/tree/main/ADMX/UpdateImportedADMX).
In short:

1. Create a versioned copy of the new files:

   ```powershell
   .\Set-AdmxNamespaceVersion.ps1 -AdmxPath .\TrayLight.admx -AdmlPath .\en-US\TrayLight.adml -Version 2
   ```

   The namespace becomes `TrayLight.Policies.v2` and every policy name gets
   ` (v2)`. Nothing else in the files changes.
2. Import `TrayLight_v2.admx` and `TrayLight_v2.adml` under
   **Import ADMX** and wait for **Available**.
3. In your profile, set every `(v2)` setting to the same value as the old
   one and save. Then set the old settings to **Not configured** and save
   again. Sync a test device and check `HKLM\SOFTWARE\Policies\TrayLight`.
4. Once no profile uses the old template, delete it under **Import ADMX**.

Both versions write the same registry values, so TrayLight sees no
difference. Never configure different values in the old and the new version
at the same time. Keep at most two versions of the template in the tenant: a
third copy fails to upload, so delete the old one before the next update
(`-Version 3`).

**Lab alternative: delete and re-import.** Delete every profile that uses
the template, delete the template, import the new files and rebuild the
profiles. The rebuilt profiles get new IDs, and devices can lose their
TrayLight settings until the new profile arrives. This is only worth it in a
test tenant or for a single small profile.
[`tests/Update-IntuneAdmx.ps1`](../tests/Update-IntuneAdmx.ps1) does it
through Microsoft Graph, with a backup of all values and assignments and a
restore option (see [tests/README.md](../tests/README.md#intune-admx-update)).

### 3b. Info text block

The `Footer\InfoText` policy (registry: `HKLM\SOFTWARE\Policies\TrayLight\Footer\InfoText`,
type `REG_SZ`) renders a free-text section between the Quick Actions area
and the popup footer. Useful for office hours, helpdesk contact details,
on-call info, or any short notice you want every user to see at a glance.

The text is single-line in the registry but supports a tiny inline markup:

| Token | Meaning                                       |
| ----- | --------------------------------------------- |
| `*…*` | Wraps **bold** text (asterisks must be paired) |
| `\|`  | Line break                                     |
| `\|\|` | Blank line between blocks                     |

If `Footer\InfoText` is empty or unset, the section is hidden completely
and no extra space is reserved in the popup.

**Example value** (paste exactly into the Administrative Templates editor):

```
*IT-Office Hours* | Mon-Thu: 07:00-17:00 | Fri: 07:00-15:00 || *IT-Hotline* | +43 1 234 5678 || *Emergency outside office hours:* | Only incidents critical to production
```

Renders as:

> **IT-Office Hours**
> Mon-Thu: 07:00-17:00
> Fri: 07:00-15:00
>
> **IT-Hotline**
> +43 1 234 5678
>
> **Emergency outside office hours:**
> Only incidents critical to production

Maximum length is 4000 characters, enough for several languages (see
[3e. Multi-language texts](#3e-multi-language-texts)). The block is scrollable above ~120 px,
so very long text won't push the popup off-screen.

### 3c. Customer logo

The `Branding\Logo` policy accepts a **URL** or a **local file path**.

- **Option A — Logo URL (recommended).** Host your PNG anywhere reachable
  from the device (CDN, blob storage, intranet web server) and set
  `Branding\Logo = https://corp.example.com/logo.png` in your
  Administrative Template profile. TrayLight downloads it to
  `%ProgramData%\TrayLight\Cache\logo.png` on first launch and re-checks
  the URL once a day. If the URL is unreachable the cached copy is reused.
- **Option B — Local file path.** Push the PNG to devices via any channel
  you already use (Intune *Win32 app* file payload, file-share copy,
  scripted download, …) and set `Branding\Logo` to its absolute path,
  for example `C:\ProgramData\Corp\TrayLightLogo.png`. TrayLight reads
  the file directly — no download attempt is made.

If `Branding\Logo` is empty or unset, TrayLight falls back to the built-in
default icon shipped inside the executable.

**Custom tray icons.** `Branding\TrayIcon` (normal state) and
`Branding\TrayIconWarning` (shown while a tile reports a warning) take an
`.ico` file as a local path or URL, the same way as the logo. URLs are cached
to `%ProgramData%\TrayLight\Cache\tray-icon.ico` and
`%ProgramData%\TrayLight\Cache\tray-icon-warning.ico`. An empty or unloadable
value falls back to the built-in icon for that state.

### 3d. Dynamic placeholders in shortcut actions

A shortcut **Action** can embed `{{Placeholder}}` tokens that TrayLight
replaces with **live device values at the moment the button is clicked**
(not when the policy is read), so the substituted data is always current.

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

- For `url` actions starting with `mailto:` or `https://`, values are
  automatically URL-encoded so spaces and special characters don't break the
  link. `app` / `command` actions receive the raw value.
- Unresolved tokens (e.g. a disabled tile) become `N/A`.

**Example** — a pre-filled IT support mail (set as the *Action* of a shortcut
slot with ActionType `url`):

```
mailto:it@example.com?subject=Support - {{ComputerName}}&body=Device: {{ComputerName}}%0AOS: {{OsVersion}}%0ASerial: {{SerialNumber}}%0AIntune Sync: {{IntuneSync}}
```

### 3e. Multi-language texts

All texts you set through ADMX can hold several languages in one value, so
one profile serves devices in different display languages. Start each
language with a tag:

```
[en]IT Support[de]IT-Support[nl]ICT-ondersteuning
```

**Where it works:** Branding *Title* and *Company name*, Footer *Text* and
*Info text*, the *Title* of every information tile and the *Title*,
*Subtitle* and *Action* of every shortcut slot. Registry-only shortcut values
`ConfirmationMessage` and `SuccessMessage` support it too.

**Which text is shown:** TrayLight picks the segment for the Windows display
language in this order:

1. the exact culture, e.g. `[de-AT]` on Austrian German
2. the language, e.g. `[de]` on Austrian or Swiss German
3. English, `[en]` (or `[en-US]`, `[en-GB]`, ...)
4. the first entry

A sibling region is never used: `zh-TW` does not take `[zh-CN]`. Empty
segments are skipped.

**Rules:**

- A tag is `[xx]` or `[xx-YY]` with a real culture code (`de`, `nl`,
  `de-AT`, `zh-CN`). Language in lower case, region in upper case.
- A value is multi-language only when it starts with a tag. A value without
  tags works exactly as before, so existing profiles need no change.
- Ordinary brackets stay text, e.g. `Storage [C:]`, `[1] First step`,
  `[Info]`. Inside a multi-language value, a culture tag such as `[it]`
  always starts a new language, so avoid those as plain text there.
- Tags are resolved first. The info text markup (`*bold*`, `|`, `||`) and
  `{{Placeholder}}` tokens then work inside each language.
- Field limits in the ADMX template: Info text 4000 characters, shortcut
  Action 2048, all other texts 1023.

**Full example:**

| Policy field | Value |
| --- | --- |
| Branding, Application title | `[en]IT Support[de]IT-Support[nl]ICT-ondersteuning` |
| Branding, Company name | `[en]Contoso Ltd.[de]Contoso GmbH[nl]Contoso B.V.` |
| Footer, Footer text | `[en]Service desk: +43 1 234 567[de]Servicedesk: +43 1 234 567` |
| Tile: Computer name, Title | `[en]Device[de]Gerät[nl]Apparaat` |
| Shortcut slot 1, Title | `[en]Service Desk[de]Servicedesk[nl]Helpdesk` |
| Shortcut slot 1, Subtitle | `[en]Open a ticket[de]Ticket erstellen[nl]Ticket aanmaken` |
| Shortcut slot 1, Action | `[en]https://help.contoso.com/en?device={{ComputerName}}[de]https://help.contoso.com/de?device={{ComputerName}}` |

Info text with markup in every language:

```
[en]*Office Hours* | Mon-Fri 8-17 || *Hotline* | +43 1 234 567[de]*Bürozeiten* | Mo-Fr 8-17 || *Hotline* | +43 1 234 567[nl]*Kantooruren* | ma-vr 8-17 || *Hotline* | +43 1 234 567
```

| Windows display language | Application title shown |
| --- | --- |
| English (en-US) | IT Support |
| German (de-DE) | IT-Support |
| Austrian German (de-AT) | IT-Support (language fallback) |
| Dutch (nl-NL) | ICT-ondersteuning |
| French (fr-FR) | IT Support (English fallback) |

### 3f. Deploying custom language files

TrayLight loads its UI translations from plain JSON files in
`C:\Program Files\TrayLight\Languages\`. English (`en.json`), German (`de.json`),
French (`fr.json`), Dutch (`nl.json`) and Simplified Chinese (`zh-CN.json`,
contributed by [@m-hanisch](https://github.com/m-hanisch)) ship with the MSI.
Traditional Chinese (`zh-TW`, `zh-HK`) is not covered and stays on English. To add another
language — or override the built-in wording — deploy an extra JSON file into that
folder. **No app rebuild and no reinstall are required**; the file is picked up
on the next restart of TrayLight.

The service always loads `en.json` as the base and overlays the file that
matches the Windows display language (exact culture like `de-AT.json` first,
then the two-letter `de.json`). Only the keys you translate need to be present —
anything omitted falls back to English. Use the shipped `en.json` as the
complete reference key list.

**Recommended: Intune Win32 app.** Package the language file(s) as a `.intunewin`
and deploy them to the same devices that receive TrayLight.

1. Put your language file (e.g. `it.json`) in a source folder and wrap it:

   ```pwsh
   IntuneWinAppUtil.exe -c .\src -s it.json -o .\out
   ```

2. Create a **Win32 app** in Intune with these settings:

   - **Install command:**

     ```pwsh
     powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Copy-Item -Path '.\it.json' -Destination 'C:\Program Files\TrayLight\Languages\it.json' -Force"
     ```

   - **Uninstall command:**

     ```pwsh
     powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Remove-Item -Path 'C:\Program Files\TrayLight\Languages\it.json' -Force -ErrorAction SilentlyContinue"
     ```

   - **Install behavior:** System
   - **Detection rule:** File exists —
     `C:\Program Files\TrayLight\Languages\it.json`

3. Set TrayLight as a **dependency** (or deploy to the same group) so the
   `Languages` folder already exists when the language file lands.

**Alternative: any file-delivery mechanism.** Because it is just a file copy,
you can also ship language files via a Configuration Manager package, a startup
script, a file-share copy, or a Proactive Remediation — whatever your
environment already uses.

Verify on a device:

```pwsh
Get-ChildItem 'C:\Program Files\TrayLight\Languages\'
```

## 4. Verify on a target device

```pwsh
# Confirm policy values are present
reg query 'HKLM\SOFTWARE\Policies\TrayLight' /s

# Confirm the MSI is installed
Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' |
  Where-Object DisplayName -eq 'TrayLight' |
  Select-Object DisplayName, DisplayVersion, Publisher, InstallLocation
```

TrayLight re-reads the registry once per minute, so policy changes take
effect without restarting the app.

## 5. Classic Group Policy (AD / on-prem)

The same ADMX/ADML files work in a traditional Active Directory environment
without any modification — Intune is just one consumer of the standard
Group Policy template format.

### 5a. Install the templates in the Central Store

On a domain controller (or any workstation with RSAT), copy the templates
into the SYSVOL central store so every domain admin sees them:

```pwsh
$store = "\\$env:USERDNSDOMAIN\SYSVOL\$env:USERDNSDOMAIN\Policies\PolicyDefinitions"
New-Item -ItemType Directory -Force -Path "$store\en-US" | Out-Null
Copy-Item TrayLight.admx        "$store\TrayLight.admx"        -Force
Copy-Item TrayLight.adml        "$store\en-US\TrayLight.adml"  -Force
```

If your domain has no central store yet, copy the same files into
`C:\Windows\PolicyDefinitions\` on each admin workstation instead.

### 5b. Deploy the MSI via Group Policy Software Installation

1. Place `TrayLight-vX.Y.Z.msi` on a UNC share readable by *Domain Computers*
   (e.g. `\\fileserver\software$\TrayLight\`).
2. **GPMC ▸** new GPO linked to the target OU **▸ Computer Configuration ▸
   Policies ▸ Software Settings ▸ Software installation ▸ New ▸ Package**.
3. Choose **Assigned**. The MSI installs on the next reboot.
4. *(Optional)* Run a startup script that calls `msiexec /i \\...\TrayLight.msi /qn`
   if you prefer scripted rollout over GPSI.

### 5c. Configure TrayLight via GPO

1. **GPMC ▸** edit the GPO **▸ Computer Configuration ▸ Policies ▸
   Administrative Templates ▸ TrayLight**. All categories (Branding,
   Behavior, Footer, Logging, Information Tiles, Shortcuts) appear with
   the same UI as in Intune.
2. Configure the policies you need and save.
3. On clients run `gpupdate /force` (or wait for the next refresh cycle).
   TrayLight re-reads `HKLM\SOFTWARE\Policies\TrayLight\` within one
   minute, so changes apply without restarting the app.

Because TrayLight reads only from `HKLM\SOFTWARE\Policies\…` — the
"true policies" hive owned by the Group Policy engine — values are
removed automatically when the GPO is unlinked. There is no registry
tattooing to clean up.

## 6. Intune sync trigger

The *Intune Sync* tile shows the time elapsed since the last MDM check-in.

- **Enrollment detection**: `HKLM\SOFTWARE\Microsoft\Enrollments\<EnrollmentGuid>\ProviderID = MS DM Server`.
- **Last sync time**: `HKLM\SOFTWARE\Microsoft\Provisioning\OMADM\Accounts\<EnrollmentGuid>\Protected\ConnInfo\ServerLastSuccessTime`
  (REG_SZ, ISO 8601 basic format `yyyyMMddTHHmmssZ`). This is the same
  timestamp Windows Settings → *Accounts* → *Access work or school* → *Info*
  surfaces as "Last sync was successful". The newest value across all
  enrollments wins.

Clicking the tile launches `intunemanagementextension://syncapp`, which is
the same URI the Company Portal uses to ask the Intune Management
Extension to sync immediately.

States:

- *Not enrolled* — no MDM enrollment with `ProviderID = MS DM Server` was
  found. Tile is non-clickable.
- *Unknown* — device is enrolled but `ServerLastSuccessTime` could not be
  read (e.g. the `Protected\ConnInfo` key is ACL-restricted on this build).
  Tile remains clickable so the user can force a sync.
- *just now* / *X minutes ago* / *Xh Ym ago* / *X days ago* — last sync
  formatted with the same relative-time rules as the *Last refreshed*
  footer line.

Provider activity is logged to the *TrayLight* Application event-log source
under event id `2000` (`InfoItemUpdated`) with the detected enrollment
state, last-sync timestamp, and source.
