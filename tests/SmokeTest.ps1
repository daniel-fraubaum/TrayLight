#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Local smoke test for TrayLight: install the MSI, apply policies, start the
    app and check the TrayLight event log.

.DESCRIPTION
    1. Installs the built MSI silently (msiexec /qn) as an upgrade over any
       installed version and verifies the installed version.
    2. Backs up HKLM\SOFTWARE\Policies\TrayLight and applies a policy set from
       a JSON file (tests/Policies/*.json).
    3. Starts TrayLight, optionally in another UI language, and waits for the
       first refresh cycle.
    4. Reads the TrayLight entries from the Application event log and reports
       errors and warnings.
    5. Checks the Windows location privacy store: TrayLight must not show up
       as a location user (no new entry, no newer LastUsedTimeStart).
    6. Stops the test instance and restores the original policies.

    Policy JSON format: each top-level property is a key path relative to
    HKLM\SOFTWARE\Policies\TrayLight ("/" or "\" as separator) holding value
    names. Strings become REG_SZ, numbers and booleans REG_DWORD. Properties
    starting with "_" are comments.

    The UI language switch uses the test-only startup hook in
    tests/TrayLight.TestHooks (DOTNET_STARTUP_HOOKS), so the Windows display
    language stays unchanged. It is never part of the MSI.

.PARAMETER MsiPath
    MSI to install. Default: src\TrayLight.Installer\bin\x64\Release\TrayLight.msi

.PARAMETER PolicyFile
    Policy set to apply. Default: tests\Policies\Smoke-Default.json

.PARAMETER UiLanguage
    Optional UI culture for TrayLight, for example de-DE, nl-NL, fr-FR, zh-CN.
    Empty uses the Windows display language.

.PARAMETER WaitSeconds
    Maximum time to wait for TrayLight to start and finish its first refresh.

.PARAMETER RefreshCycles
    Number of completed tile refresh cycles to wait for before checking the
    event log and the location privacy store. Every cycle after the first
    adds the policy's RefreshIntervalMinutes to the wait, so use a policy set
    with RefreshIntervalMinutes = 1 (Smoke-HideSsid.json) for more than one.

.PARAMETER SkipInstall
    Use the installed TrayLight without running msiexec.

.PARAMETER KeepRunning
    Leave the test instance of TrayLight running at the end.

.PARAMETER KeepPolicies
    Leave the applied test policies in place at the end.

.EXAMPLE
    .\tests\SmokeTest.ps1

.EXAMPLE
    .\tests\SmokeTest.ps1 -UiLanguage de-DE -PolicyFile .\tests\Policies\UITest-LongTitles-de.json -KeepRunning

.EXAMPLE
    .\tests\SmokeTest.ps1 -PolicyFile .\tests\Policies\Smoke-HideSsid.json -RefreshCycles 2

.NOTES
    Author:   Daniel Fraubaum
    Project:  TrayLight (https://github.com/daniel-fraubaum/TrayLight)
    Requires: elevated PowerShell, interactive desktop session
    Exit:     0 = passed, 1 = failed
#>

[CmdletBinding()]
param(
    [string]$MsiPath = (Join-Path $PSScriptRoot '..\src\TrayLight.Installer\bin\x64\Release\TrayLight.msi'),
    [string]$PolicyFile = (Join-Path $PSScriptRoot 'Policies\Smoke-Default.json'),
    [string]$UiLanguage = '',
    [ValidateRange(5, 600)]
    [int]$WaitSeconds = 60,
    [ValidateRange(1, 10)]
    [int]$RefreshCycles = 1,
    [switch]$SkipInstall,
    [switch]$KeepRunning,
    [switch]$KeepPolicies
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ==============================================================================
# Constants
# ==============================================================================

$PolicyRegistryPath = 'HKLM:\SOFTWARE\Policies\TrayLight'
$PolicyRegExePath   = 'HKLM\SOFTWARE\Policies\TrayLight'
$InstalledExePath   = Join-Path $env:ProgramFiles 'TrayLight\TrayLight.exe'
$EventSource        = 'TrayLight'
$EventIdAppStarted  = 1000
$EventIdConfigLoad  = 1002
$LocationStorePath  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location'
$RepoRoot           = Split-Path $PSScriptRoot -Parent
$RunStamp           = Get-Date -Format 'yyyyMMdd-HHmmss'
$MsiLogPath         = Join-Path $env:TEMP "TrayLight-SmokeTest-$RunStamp-msiexec.log"
$PolicyBackupPath   = Join-Path $env:TEMP "TrayLight-SmokeTest-$RunStamp-policies.reg"

$Script:Failures = New-Object System.Collections.Generic.List[string]
$Script:Warnings = New-Object System.Collections.Generic.List[string]

# ==============================================================================
# Functions
# ==============================================================================

function Write-Section {
    param([string]$Title)
    Write-Output ''
    Write-Output ('=' * 78)
    Write-Output $Title
    Write-Output ('=' * 78)
}

function Add-Failure {
    param([string]$Message)
    $Script:Failures.Add($Message)
    Write-Error -Message $Message -ErrorAction Continue
}

function Get-MsiProductVersion {
    param([string]$Path)
    $Installer = New-Object -ComObject WindowsInstaller.Installer
    $Database = $Installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $Installer, @($Path, 0))
    $View = $Database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $Database,
        @("SELECT Value FROM Property WHERE Property = 'ProductVersion'"))
    $View.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $View, $null) | Out-Null
    $Record = $View.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $View, $null)
    $Version = $Record.GetType().InvokeMember('StringData', 'GetProperty', $null, $Record, 1)
    $View.GetType().InvokeMember('Close', 'InvokeMethod', $null, $View, $null) | Out-Null
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($Database) | Out-Null
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($Installer) | Out-Null
    return $Version
}

function Get-InstalledTrayLight {
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -eq 'TrayLight' }
}

function Stop-TrayLight {
    $Processes = @(Get-Process -Name 'TrayLight' -ErrorAction SilentlyContinue)
    foreach ($Process in $Processes) {
        Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
        $Process.WaitForExit(5000) | Out-Null
    }
    return $Processes.Count
}

function Set-TrayLightPolicy {
    param([string]$Path)
    $PolicySet = Get-Content -Path $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    $Count = 0
    Remove-Item -Path $PolicyRegistryPath -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -Path $PolicyRegistryPath -Force | Out-Null

    foreach ($Key in $PolicySet.PSObject.Properties) {
        if ($Key.Name.StartsWith('_')) { continue }
        $KeyPath = $PolicyRegistryPath
        $SubPath = $Key.Name.Replace('/', '\').Trim('\')
        if ($SubPath) { $KeyPath = Join-Path $PolicyRegistryPath $SubPath }
        New-Item -Path $KeyPath -Force | Out-Null

        foreach ($Value in $Key.Value.PSObject.Properties) {
            if ($Value.Value -is [string]) {
                New-ItemProperty -Path $KeyPath -Name $Value.Name -Value $Value.Value -PropertyType String -Force | Out-Null
            }
            else {
                # Numbers and booleans become REG_DWORD (true = 1, false = 0).
                New-ItemProperty -Path $KeyPath -Name $Value.Name -Value ([int]$Value.Value) -PropertyType DWord -Force | Out-Null
            }
            $Count++
        }
    }
    return $Count
}

function Resolve-TestHook {
    $Pattern = Join-Path $RepoRoot 'tests\TrayLight.TestHooks\bin'
    $Hook = Get-ChildItem -Path $Pattern -Filter 'TrayLight.TestHooks.dll' -Recurse -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $Hook) {
        Write-Output '    Test hook not built yet, building tests\TrayLight.TestHooks'
        $Project = Join-Path $RepoRoot 'tests\TrayLight.TestHooks\TrayLight.TestHooks.csproj'
        & dotnet build $Project -c Release --nologo -v quiet | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Building $Project failed." }
        $Hook = Get-ChildItem -Path $Pattern -Filter 'TrayLight.TestHooks.dll' -Recurse |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
    }
    return $Hook.FullName
}

function Start-TrayLight {
    param([string]$ExePath, [string]$Culture, [string]$HookPath)
    $StartInfo = New-Object System.Diagnostics.ProcessStartInfo($ExePath)
    $StartInfo.UseShellExecute = $false
    $StartInfo.WorkingDirectory = Split-Path $ExePath -Parent
    if ($Culture) {
        $StartInfo.Environment['DOTNET_STARTUP_HOOKS'] = $HookPath
        $StartInfo.Environment['TRAYLIGHT_TEST_UI_CULTURE'] = $Culture
    }
    return [System.Diagnostics.Process]::Start($StartInfo)
}

function Get-TrayLightEvent {
    param([datetime]$Since)
    $Filter = @{ LogName = 'Application'; ProviderName = $EventSource; StartTime = $Since }
    @(Get-WinEvent -FilterHashtable $Filter -ErrorAction SilentlyContinue | Sort-Object RecordId)
}

function Get-LocationUsage {
    # TrayLight entries in the location privacy store of the current user,
    # keyed by entry name (exe path with "#" for "\"), value LastUsedTimeStart.
    $Usage = @{}
    $NonPackaged = Join-Path $LocationStorePath 'NonPackaged'
    foreach ($Entry in @(Get-ChildItem -Path $NonPackaged -ErrorAction SilentlyContinue)) {
        if ($Entry.PSChildName -notlike '*TrayLight*') { continue }
        $Values = Get-ItemProperty -Path $Entry.PSPath
        $Start = if ($Values.PSObject.Properties['LastUsedTimeStart']) { [int64]$Values.LastUsedTimeStart } else { 0 }
        $Usage[$Entry.PSChildName] = $Start
    }
    return $Usage
}

function Get-RegistryValue {
    # Returns $null when the key or the value does not exist.
    param([string]$Path, [string]$Name)
    $Key = Get-Item -Path $Path -ErrorAction SilentlyContinue
    if (-not $Key) { return $null }
    return $Key.GetValue($Name)
}

function Get-RefreshIntervalMinutes {
    # Same default and lower bound as the app (Behavior\RefreshIntervalMinutes).
    $Value = Get-RegistryValue -Path (Join-Path $PolicyRegistryPath 'Behavior') -Name 'RefreshIntervalMinutes'
    if ($null -ne $Value) { return [Math]::Max(1, [int]$Value) }
    return 30
}

function Get-TrayIconText {
    # Best effort: the tray icon tooltip shows the UI language in use. Returns
    # an empty string when the icon sits in the hidden icons flyout.
    try {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $Element = [System.Windows.Automation.AutomationElement]
        $Taskbar = $Element::RootElement.FindFirst('Children',
            (New-Object System.Windows.Automation.PropertyCondition($Element::ClassNameProperty, 'Shell_TrayWnd')))
        $Icons = $Taskbar.FindAll('Descendants',
            (New-Object System.Windows.Automation.PropertyCondition($Element::AutomationIdProperty, 'NotifyItemIcon')))
        foreach ($Icon in $Icons) {
            $Name = $Icon.Current.Name
            if ($Name -like "*$env:COMPUTERNAME*" -or $Name -like '*TrayLight*') {
                return ($Name.Trim() -replace "`r?`n", ' | ')
            }
        }
    }
    catch {
        return ''
    }
    return ''
}

# ==============================================================================
# Main
# ==============================================================================

$StartedProcess = $null
$PolicyBackedUp = $false
$PolicyApplied = $false

try {
    Write-Section 'TrayLight smoke test'
    Write-Output "MSI:          $MsiPath"
    Write-Output "Policy file:  $PolicyFile"
    Write-Output "UI language:  $(if ($UiLanguage) { $UiLanguage } else { 'Windows display language' })"
    Write-Output "Machine:      $env:COMPUTERNAME ($env:PROCESSOR_ARCHITECTURE)"

    # --------------------------------------------------------------------------
    # 1. Preconditions
    # --------------------------------------------------------------------------
    Write-Section '1. Preconditions'
    if (-not (Test-Path $PolicyFile)) { throw "Policy file not found: $PolicyFile" }
    $PolicyFile = (Resolve-Path $PolicyFile).Path
    if (-not $SkipInstall) {
        if (-not (Test-Path $MsiPath)) { throw "MSI not found: $MsiPath. Build it first (see README)." }
        $MsiPath = (Resolve-Path $MsiPath).Path
    }
    if ($UiLanguage) {
        try { [System.Globalization.CultureInfo]::GetCultureInfo($UiLanguage) | Out-Null }
        catch { throw "Unknown UI language '$UiLanguage'." }
    }
    Write-Output '    OK'

    # --------------------------------------------------------------------------
    # 2. Install the MSI silently as an upgrade
    # --------------------------------------------------------------------------
    Write-Section '2. Install MSI'
    $Before = @(Get-InstalledTrayLight)
    $BeforeText = if ($Before.Count -gt 0) { ($Before | ForEach-Object { $_.DisplayVersion }) -join ', ' } else { 'not installed' }
    Write-Output "    Installed before: $BeforeText"

    if ($SkipInstall) {
        Write-Output '    Skipped (-SkipInstall)'
    }
    else {
        $MsiVersion = Get-MsiProductVersion -Path $MsiPath
        Write-Output "    MSI version:      $MsiVersion"

        $Stopped = Stop-TrayLight
        if ($Stopped -gt 0) { Write-Output "    Stopped $Stopped running TrayLight process(es)" }

        # MajorUpgrade only replaces older versions. A rebuilt MSI with the same
        # version gets a new ProductCode and would install side by side, so a
        # same-version install is removed first (local rebuild loop).
        foreach ($Existing in @($Before | Where-Object { $_.DisplayVersion -eq $MsiVersion })) {
            $ProductCode = $Existing.PSChildName
            Write-Output "    Same version $MsiVersion already installed, uninstalling $ProductCode first"
            $Uninstall = Start-Process -FilePath 'msiexec.exe' -ArgumentList @('/x', $ProductCode, '/qn', '/norestart') -Wait -PassThru
            if ($Uninstall.ExitCode -notin 0, 3010) {
                throw "Uninstalling $ProductCode failed with exit code $($Uninstall.ExitCode)."
            }
        }

        $Arguments = @('/i', "`"$MsiPath`"", '/qn', '/norestart', '/l*v', "`"$MsiLogPath`"")
        $Msiexec = Start-Process -FilePath 'msiexec.exe' -ArgumentList $Arguments -Wait -PassThru
        Write-Output "    msiexec exit code: $($Msiexec.ExitCode) (log: $MsiLogPath)"
        if ($Msiexec.ExitCode -notin 0, 3010) {
            throw "msiexec failed with exit code $($Msiexec.ExitCode). See $MsiLogPath"
        }
        if ($Msiexec.ExitCode -eq 3010) { $Script:Warnings.Add('msiexec requested a reboot (3010).') }

        $After = @(Get-InstalledTrayLight)
        Write-Output "    Installed after:  $(($After | ForEach-Object { $_.DisplayVersion }) -join ', ')"
        if ($After.Count -ne 1) {
            Add-Failure "Expected exactly one installed TrayLight after the upgrade, found $($After.Count)."
        }
        elseif ($After[0].DisplayVersion -ne $MsiVersion) {
            Add-Failure "Installed version $($After[0].DisplayVersion) does not match the MSI version $MsiVersion."
        }
    }

    if (-not (Test-Path $InstalledExePath)) { throw "TrayLight.exe not found at $InstalledExePath." }
    $FileVersion = (Get-Item $InstalledExePath).VersionInfo.ProductVersion
    Write-Output "    TrayLight.exe:    $InstalledExePath ($FileVersion)"
    if (-not [System.Diagnostics.EventLog]::SourceExists($EventSource)) {
        Add-Failure "Event log source '$EventSource' is not registered."
    }

    # --------------------------------------------------------------------------
    # 3. Apply the policy set
    # --------------------------------------------------------------------------
    Write-Section '3. Apply policies'
    if (Test-Path $PolicyRegistryPath) {
        & reg.exe export $PolicyRegExePath $PolicyBackupPath /y | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Backing up $PolicyRegExePath failed." }
        $PolicyBackedUp = $true
        Write-Output "    Backed up existing policies to $PolicyBackupPath"
    }
    else {
        Write-Output '    No existing policies to back up'
    }
    $PolicyApplied = $true
    $ValueCount = Set-TrayLightPolicy -Path $PolicyFile
    Write-Output "    Applied $ValueCount values from $(Split-Path $PolicyFile -Leaf)"
    $ShowSsid = Get-RegistryValue -Path (Join-Path $PolicyRegistryPath 'InfoItems\NetworkInfo') -Name 'ShowSsid'
    if ($null -ne $ShowSsid) { Write-Output "    InfoItems\NetworkInfo\ShowSsid = $ShowSsid" }

    # --------------------------------------------------------------------------
    # 4. Start TrayLight
    # --------------------------------------------------------------------------
    Write-Section '4. Start TrayLight'
    Stop-TrayLight | Out-Null
    $HookPath = ''
    if ($UiLanguage) {
        $HookPath = Resolve-TestHook
        Write-Output "    Startup hook: $HookPath"
    }
    $LocationBefore = Get-LocationUsage
    $IntervalMinutes = Get-RefreshIntervalMinutes
    $TotalWaitSeconds = $WaitSeconds + ($RefreshCycles - 1) * ($IntervalMinutes * 60 + 15)
    $StartTime = (Get-Date).AddSeconds(-1)
    $StartedProcess = Start-TrayLight -ExePath $InstalledExePath -Culture $UiLanguage -HookPath $HookPath
    Write-Output "    Started PID $($StartedProcess.Id), waiting up to $TotalWaitSeconds s for $RefreshCycles refresh cycle(s) (interval $IntervalMinutes min)"

    $Deadline = (Get-Date).AddSeconds($TotalWaitSeconds)
    $RefreshDone = $false
    $CyclesSeen = 0
    while ((Get-Date) -lt $Deadline) {
        if ($StartedProcess.HasExited) { break }
        $LogEntries = @(Get-TrayLightEvent -Since $StartTime)
        $CyclesSeen = @($LogEntries | Where-Object { $_.Message -like '*AppRefreshService: refresh cycle completed*' }).Count
        if ($CyclesSeen -ge $RefreshCycles) { $RefreshDone = $true; break }
        Start-Sleep -Seconds 1
    }
    Write-Output "    Refresh cycles completed: $CyclesSeen"
    Start-Sleep -Seconds 2

    if ($StartedProcess.HasExited) {
        Add-Failure "TrayLight exited early with code $($StartedProcess.ExitCode)."
    }
    else {
        Write-Output "    Process running: yes"
    }
    if (-not $RefreshDone) {
        Add-Failure "Only $CyclesSeen of $RefreshCycles refresh cycle(s) completed within $TotalWaitSeconds seconds."
    }
    $IconText = Get-TrayIconText
    if ($IconText) { Write-Output "    Tray tooltip: $IconText" }
    else { Write-Output '    Tray tooltip: not readable (icon is in the hidden icons flyout)' }

    # --------------------------------------------------------------------------
    # 5. Check the TrayLight event log
    # --------------------------------------------------------------------------
    Write-Section '5. Event log (Application, source TrayLight)'
    $LogEntries = @(Get-TrayLightEvent -Since $StartTime)
    foreach ($LogEntry in $LogEntries) {
        $Level = switch ($LogEntry.Level) { 1 { 'CRIT' } 2 { 'ERROR' } 3 { 'WARN' } default { 'INFO' } }
        $FirstLine = ($LogEntry.Message -split "`r?`n")[0]
        Write-Output ('    {0:HH:mm:ss} {1,-5} {2,5}  {3}' -f $LogEntry.TimeCreated, $Level, $LogEntry.Id, $FirstLine)
    }

    $ErrorEntries = @($LogEntries | Where-Object { $_.Level -in 1, 2 })
    $WarningEntries = @($LogEntries | Where-Object { $_.Level -eq 3 })
    Write-Output ''
    Write-Output "    Entries: $($LogEntries.Count), errors: $($ErrorEntries.Count), warnings: $($WarningEntries.Count)"

    if (-not ($LogEntries | Where-Object { $_.Id -eq $EventIdAppStarted })) {
        Add-Failure "No 'TrayLight started' event ($EventIdAppStarted) found."
    }
    if (-not ($LogEntries | Where-Object { $_.Id -eq $EventIdConfigLoad })) {
        Add-Failure "No 'Configuration loaded' event ($EventIdConfigLoad) found."
    }
    foreach ($LogEntry in $ErrorEntries) {
        Add-Failure "Event log error $($LogEntry.Id): $($LogEntry.Message)"
    }
    foreach ($LogEntry in $WarningEntries) {
        $Script:Warnings.Add("Event log warning $($LogEntry.Id): $(($LogEntry.Message -split "`r?`n")[0])")
    }

    # --------------------------------------------------------------------------
    # 6. Check the location privacy store
    # --------------------------------------------------------------------------
    # Windows 11 24H2 records apps that use location (including the WLAN API
    # for SSIDs) under ConsentStore\location\NonPackaged. TrayLight must never
    # appear there or update its LastUsedTimeStart.
    Write-Section '6. Location privacy (ConsentStore\location\NonPackaged)'
    $DeviceSetting = Get-RegistryValue -Path ($LocationStorePath -replace '^HKCU:', 'HKLM:') -Name 'Value'
    $UserSetting = Get-RegistryValue -Path $LocationStorePath -Name 'Value'
    Write-Output "    Location access: device $(if ($DeviceSetting) { $DeviceSetting } else { 'not set' }), user $(if ($UserSetting) { $UserSetting } else { 'not set' })"
    $LocationAfter = Get-LocationUsage
    if ($LocationAfter.Count -eq 0) {
        Write-Output '    No TrayLight entry: OK'
    }
    foreach ($Name in $LocationAfter.Keys) {
        $Start = $LocationAfter[$Name]
        $StartText = if ($Start -gt 0) { [DateTime]::FromFileTime($Start).ToString('yyyy-MM-dd HH:mm:ss') } else { 'never' }
        if (-not $LocationBefore.ContainsKey($Name)) {
            Add-Failure "TrayLight appeared as a location user: $Name (LastUsedTimeStart $StartText)."
        }
        elseif ($Start -gt $LocationBefore[$Name]) {
            Add-Failure "TrayLight used location during the test: $Name (LastUsedTimeStart $StartText)."
        }
        else {
            Write-Output "    Existing entry unchanged: $Name (LastUsedTimeStart $StartText)"
        }
    }
}
catch {
    Add-Failure $_.Exception.Message
}
finally {
    # --------------------------------------------------------------------------
    # 7. Cleanup
    # --------------------------------------------------------------------------
    Write-Section '7. Cleanup'
    if ($KeepRunning) {
        Write-Output '    TrayLight left running (-KeepRunning)'
    }
    elseif ($StartedProcess) {
        Stop-TrayLight | Out-Null
        Write-Output '    Stopped the test instance of TrayLight'
    }

    if ($KeepPolicies) {
        Write-Output '    Test policies left in place (-KeepPolicies)'
    }
    elseif ($PolicyApplied) {
        Remove-Item -Path $PolicyRegistryPath -Recurse -Force -ErrorAction SilentlyContinue
        if ($PolicyBackedUp) {
            & reg.exe import $PolicyBackupPath 2>&1 | Out-Null
            if ($LASTEXITCODE -eq 0) {
                Remove-Item -Path $PolicyBackupPath -Force -ErrorAction SilentlyContinue
                Write-Output '    Restored the original policies'
            }
            else {
                Add-Failure "Restoring policies failed. Backup kept at $PolicyBackupPath"
            }
        }
        else {
            Write-Output '    Removed the test policies'
        }
    }
}

# ==============================================================================
# Summary
# ==============================================================================

Write-Section 'Summary'
foreach ($Warning in $Script:Warnings) { Write-Output "    WARNING: $Warning" }
if ($Script:Failures.Count -eq 0) {
    Write-Output '    RESULT: PASSED'
    exit 0
}
foreach ($Failure in $Script:Failures) { Write-Output "    FAILED: $Failure" }
Write-Output "    RESULT: FAILED ($($Script:Failures.Count) problem(s))"
exit 1
