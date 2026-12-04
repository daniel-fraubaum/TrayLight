#Requires -Version 7.0
<#
.SYNOPSIS
    Re-imports the TrayLight ADMX/ADML into Intune and recreates every
    configuration profile that uses it, with its values and assignments.

.DESCRIPTION
    Intune cannot replace an imported ADMX while profiles use it, and the
    definition IDs change on every import. This script automates the cycle:

    1. Finds the uploaded TrayLight definition file (by target namespace) and
       every Imported Administrative Templates profile that uses it.
    2. Exports each profile's values and assignments to JSON in
       tests\IntuneBackup, keyed by policy display name and ADMX element id
       (never by definition IDs).
    3. Preflight: uploads a copy of the new ADMX/ADML under a temporary
       namespace, waits for the result and removes it again. A rejected
       template stops the script before anything is deleted.
    4. Deletes the profiles, then the uploaded ADMX.
    5. Uploads the new TrayLight.admx plus the en-US ADML and waits until the
       status is "available". On failure it prints the full error and stops.
    6. Recreates the profiles from the backup by matching names and restores
       their assignments.

    Graph only exposes a label per presentation, not the ADMX element id. The
    script maps labels to element ids through the ADML: the old ADML stored in
    Intune for the backup, the new ADML from the repo for the restore.

    -WhatIf lists everything that would be backed up, deleted, uploaded and
    recreated and changes nothing (no tenant change, no backup file).

    If a run fails after the profiles were deleted, fix the cause and run
    again with -RestoreFromBackup <backup.json> to recreate them.

    All calls go through Invoke-MgGraphRequest against the beta endpoints
    deviceManagement/groupPolicyUploadedDefinitionFiles and
    deviceManagement/groupPolicyConfigurations.

.PARAMETER AdmxPath
    ADMX to upload. Default: config\admx\TrayLight.admx

.PARAMETER AdmlPath
    en-US ADML to upload. Default: config\admx\en-US\TrayLight.adml

.PARAMETER BackupDirectory
    Folder for the JSON backups. Default: tests\IntuneBackup (gitignored)

.PARAMETER TenantId
    Optional tenant to sign in to.

.PARAMETER RestoreFromBackup
    Skip backup, delete and upload; only recreate the profiles from this
    backup file against the TrayLight ADMX that is currently uploaded.

.PARAMETER SkipPreflight
    Do not validate the new ADMX under a temporary namespace first.

.PARAMETER UseDeviceCode
    Sign in with a device code instead of the Windows sign-in window. Needed
    when the shell has no window (embedded or remote terminals).

.PARAMETER SkipDnsCheck
    Continue although graph.microsoft.com or login.microsoftonline.com do not
    resolve with the default Windows lookup (see Test-HostLookup). Only useful
    for diagnosing; the Graph SDK fails at random in that state.

.PARAMETER TimeoutMinutes
    Maximum wait for each upload or removal.

.EXAMPLE
    .\tests\Update-IntuneAdmx.ps1 -WhatIf

.EXAMPLE
    .\tests\Update-IntuneAdmx.ps1

.EXAMPLE
    .\tests\Update-IntuneAdmx.ps1 -RestoreFromBackup .\tests\IntuneBackup\TrayLight-20261204-120000.json

.NOTES
    Author:   Daniel Fraubaum
    Project:  TrayLight (https://github.com/daniel-fraubaum/TrayLight)
    Requires: PowerShell 7, Microsoft.Graph.Beta.DeviceManagement.Administration,
              an Intune admin account (DeviceManagementConfiguration.ReadWrite.All)
    Exit:     0 = success, 1 = failed
#>

[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$AdmxPath = (Join-Path $PSScriptRoot '..\config\admx\TrayLight.admx'),
    [string]$AdmlPath = (Join-Path $PSScriptRoot '..\config\admx\en-US\TrayLight.adml'),
    [string]$BackupDirectory = (Join-Path $PSScriptRoot 'IntuneBackup'),
    [string]$TenantId = '',
    [string]$RestoreFromBackup = '',
    [switch]$SkipPreflight,
    [switch]$UseDeviceCode,
    [switch]$SkipDnsCheck,
    [ValidateRange(1, 60)]
    [int]$TimeoutMinutes = 15
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ==============================================================================
# Constants
# ==============================================================================

$GraphBase      = 'https://graph.microsoft.com/beta'
$GraphScopes    = @('DeviceManagementConfiguration.ReadWrite.All')
$GraphModule    = 'Microsoft.Graph.Beta.DeviceManagement.Administration'
$LanguageCode   = 'en-US'
$PollSeconds    = 10
$RunStamp       = Get-Date -Format 'yyyyMMdd-HHmmss'
$IsWhatIf       = [bool]$WhatIfPreference
$Script:LastRequest    = ''     # last Graph request, for error reports
$Script:LastGraphError = $null  # raw error record of the last failed request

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

function Get-Prop {
    # StrictMode-safe property read; returns $null when the property is missing.
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $Property = $Object.PSObject.Properties[$Name]
    if ($Property) { return $Property.Value }
    return $null
}

function Format-Short {
    param($Value, [int]$Max = 70)
    if ($null -eq $Value) { return '(null)' }
    $Text = ($Value | Out-String).Trim() -replace '\s+', ' '
    if ($Text.Length -gt $Max) { return $Text.Substring(0, $Max) + "... ($($Text.Length) chars)" }
    return $Text
}

function Format-Label {
    param([string]$Label)
    if ($null -eq $Label) { return '' }
    return ($Label -replace '\s+', ' ').Trim()
}

function Get-ErrorText {
    param($ErrorRecord)
    $Details = Get-Prop $ErrorRecord 'ErrorDetails'
    if ($Details -and $Details.Message) { return $Details.Message }
    return $ErrorRecord.Exception.Message
}

function Write-ErrorDetail {
    # Full error report: request, exception chain, Graph error body, location.
    param($ErrorRecord)
    Write-Output "    ERROR:   $($ErrorRecord.Exception.Message)"
    if ($Script:LastRequest) { Write-Output "    Request: $Script:LastRequest" }
    $Exception = $ErrorRecord.Exception
    $Depth = 0
    while ($Exception) {
        $Line = "    [$Depth] $($Exception.GetType().FullName): $($Exception.Message)"
        $Response = Get-Prop $Exception 'Response'
        $StatusCode = Get-Prop $Response 'StatusCode'
        if ($StatusCode) { $Line += " (HTTP $([int]$StatusCode) $StatusCode)" }
        $SocketError = Get-Prop $Exception 'SocketErrorCode'
        if ($SocketError) { $Line += " (socket error $SocketError)" }
        Write-Output $Line
        $Exception = $Exception.InnerException
        $Depth++
    }
    $GraphError = if ($Script:LastGraphError) { Get-Prop $Script:LastGraphError 'ErrorDetails' } else { Get-Prop $ErrorRecord 'ErrorDetails' }
    if ($GraphError -and $GraphError.Message) { Write-Output "    Graph error body: $($GraphError.Message)" }
    if ($ErrorRecord.InvocationInfo) { Write-Output "    At: $(($ErrorRecord.InvocationInfo.PositionMessage -split "`r?`n")[0])" }
    if ($ErrorRecord.ScriptStackTrace) {
        Write-Output '    Script stack:'
        foreach ($Frame in $ErrorRecord.ScriptStackTrace -split "`r?`n") { Write-Output "      $Frame" }
    }
}

function Test-HostLookup {
    # Some lab networks answer IPv6 (AAAA) queries for Microsoft hosts with
    # NXDOMAIN instead of "no record". Windows then fails the whole lookup
    # ("No such host is known") although IPv4 works, and the Graph SDK fails
    # at random points. Detect that up front instead of halfway through a run.
    # Returns one result object per host; the caller prints them.
    param([string[]]$HostNames)
    foreach ($HostName in $HostNames) {
        $Default = try { ([System.Net.Dns]::GetHostAddresses($HostName) | ForEach-Object { $_.IPAddressToString }) -join ', ' } catch { '' }
        $IPv4 = try { ([System.Net.Dns]::GetHostAddresses($HostName, [System.Net.Sockets.AddressFamily]::InterNetwork) | ForEach-Object { $_.IPAddressToString }) -join ', ' } catch { '' }
        $Problem = if ($Default) { '' }
                   elseif ($IPv4) { "$HostName resolves over IPv4 only: the DNS server answers the IPv6 (AAAA) query with 'name does not exist', so the default Windows lookup fails." }
                   else { "$HostName does not resolve at all." }
        [pscustomobject]@{ HostName = $HostName; Default = $Default; IPv4 = $IPv4; Problem = $Problem }
    }
}

function Invoke-Graph {
    param([string]$Method = 'GET', [string]$Path, $Body = $null)
    $Uri = if ($Path -match '^https://') { $Path } else { "$GraphBase/$Path" }
    $Request = @{ Method = $Method; Uri = $Uri; OutputType = 'PSObject'; ErrorAction = 'Stop' }
    if ($null -ne $Body) {
        $Request.Body = $Body | ConvertTo-Json -Depth 30 -Compress
        $Request.ContentType = 'application/json'
    }
    $Script:LastRequest = "$Method $Uri"
    $Script:LastGraphError = $null
    # Write-Host on purpose: the log line must not end up in the function's
    # return value (the Graph response).
    Write-Host "      -> $Method $Uri" -ForegroundColor DarkGray
    try {
        Invoke-MgGraphRequest @Request
    }
    catch {
        $Script:LastGraphError = $_
        throw [System.InvalidOperationException]::new("$Method $Uri failed: $(Get-ErrorText $_)", $_.Exception)
    }
}

function Get-GraphUri {
    param([string]$Path)
    return "$GraphBase/$Path"
}

function Get-GraphCollection {
    param([string]$Path)
    $Items = New-Object System.Collections.Generic.List[object]
    $Next = $Path
    while ($Next) {
        $Response = Invoke-Graph -Path $Next
        foreach ($Item in @(Get-Prop $Response 'value')) { if ($null -ne $Item) { $Items.Add($Item) } }
        $Next = Get-Prop $Response '@odata.nextLink'
    }
    # Unrolled on purpose: wrap calls in @() when an array is needed.
    return $Items.ToArray()
}

function Get-FileDefinitions {
    # Definitions that belong to an uploaded ADMX file. The documented route
    # groupPolicyUploadedDefinitionFiles/{id}/definitions does not exist on the
    # service (400 "No OData route exists"), and neither does
    # groupPolicyDefinitionFiles/{id}/definitions for uploaded files. Routes,
    # in order (the first one is the one that works today):
    #   1. groupPolicyDefinitions with definitionFile expanded, filtered here
    #   2. groupPolicyDefinitionFiles/{id}/definitions, in case it gets fixed
    #   3. groupPolicyDefinitions, then definitionFile per ingested definition
    # Writes status lines; the result goes to $Script:FileDefinitions.
    param([string]$FileId)
    $Fields = 'id,displayName,classType,policyType'
    $Attempts = [ordered]@{
        'definitions with expanded definitionFile' = {
            @(Get-GraphCollection "deviceManagement/groupPolicyDefinitions?`$select=$Fields&`$expand=definitionFile(`$select=id)" |
                Where-Object { (Get-Prop (Get-Prop $_ 'definitionFile') 'id') -eq $FileId })
        }
        'definition file route' = {
            @(Get-GraphCollection "deviceManagement/groupPolicyDefinitionFiles/$FileId/definitions?`$select=$Fields")
        }
        'definitionFile per ingested definition' = {
            @(Get-GraphCollection "deviceManagement/groupPolicyDefinitions?`$select=$Fields" |
                Where-Object { (Get-Prop $_ 'policyType') -eq 'admxIngested' } |
                Where-Object { (Get-Prop (Invoke-Graph -Path "deviceManagement/groupPolicyDefinitions/$($_.id)/definitionFile?`$select=id") 'id') -eq $FileId })
        }
    }
    $Failures = @()
    foreach ($Name in $Attempts.Keys) {
        try {
            $Found = & $Attempts[$Name]
            if ($Found.Count -gt 0) {
                Write-Output "    Definitions of the uploaded file: $($Found.Count) (via $Name)"
                $Script:FileDefinitions = $Found
                return
            }
            Write-Output "    $Name returned no definitions, trying the next route"
            $Failures += "${Name}: no definitions"
        }
        catch {
            Write-Output "    $Name failed: $((Get-ErrorText $_) -split "`r?`n" | Select-Object -First 1)"
            $Failures += "${Name}: $($Script:LastRequest)"
        }
    }
    throw "Could not read the definitions of uploaded file $FileId. Tried: $($Failures -join ' | ')"
}

function Test-NotFound {
    # True for an HTTP 404 from Graph (checked on the whole exception chain).
    param($ErrorRecord)
    $Exception = $ErrorRecord.Exception
    while ($Exception) {
        $StatusCode = Get-Prop (Get-Prop $Exception 'Response') 'StatusCode'
        if ($StatusCode -and [int]$StatusCode -eq 404) { return $true }
        $Exception = $Exception.InnerException
    }
    return (Get-ErrorText $ErrorRecord) -match '\bNotFound\b|\b404\b|ResourceNotFound'
}

function Get-UploadedFile {
    # Returns the uploaded definition file, or $null when it no longer exists.
    param([string]$Id)
    try { return Invoke-Graph -Path "deviceManagement/groupPolicyUploadedDefinitionFiles/$Id" }
    catch { if (Test-NotFound $_) { return $null }; throw }
}

function Write-UploadFailure {
    param([string]$Id)
    Write-Output '    Upload operations reported by Intune:'
    try {
        $Operations = Get-GraphCollection "deviceManagement/groupPolicyUploadedDefinitionFiles/$Id/groupPolicyOperations"
        Write-Output ($Operations | ConvertTo-Json -Depth 10)
    }
    catch { Write-Output '    (operations not readable)'; Write-ErrorDetail $_ }
    $File = Get-UploadedFile -Id $Id
    if ($File) {
        $File.PSObject.Properties.Remove('content')
        foreach ($Language in @(Get-Prop $File 'groupPolicyUploadedLanguageFiles')) {
            if ($Language) { $Language.PSObject.Properties.Remove('content') }
        }
        Write-Output '    Uploaded file object:'
        Write-Output ($File | ConvertTo-Json -Depth 10)
    }
}

function Wait-UploadResult {
    # Polls an upload until it is available or failed (throws). Writes status lines only.
    param([string]$Id, [string]$Name)
    $Deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while ((Get-Date) -lt $Deadline) {
        $File = Get-UploadedFile -Id $Id
        $Status = Get-Prop $File 'status'
        Write-Output "    $Name status: $Status"
        if ($Status -in 'available', 'assigned') { return }
        if ($Status -eq 'uploadFailed' -or $null -eq $File) {
            Write-UploadFailure -Id $Id
            throw "Intune rejected $Name (status: $(if ($Status) { $Status } else { 'gone' }))."
        }
        Start-Sleep -Seconds $PollSeconds
    }
    Write-UploadFailure -Id $Id
    throw "Timed out after $TimeoutMinutes minutes waiting for $Name."
}

function Remove-UploadedFile {
    # Removes an uploaded ADMX once no profile uses it and waits until it is gone.
    param([string]$Id, [string]$Name)
    $Deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while ((Get-Prop (Get-UploadedFile -Id $Id) 'status') -eq 'assigned' -and (Get-Date) -lt $Deadline) {
        Write-Output "    $Name is still marked as assigned, waiting"
        Start-Sleep -Seconds $PollSeconds
    }
    Invoke-Graph -Method POST -Path "deviceManagement/groupPolicyUploadedDefinitionFiles/$Id/remove" | Out-Null
    while ((Get-Date) -lt $Deadline) {
        $File = Get-UploadedFile -Id $Id
        if ($null -eq $File) { Write-Output "    $Name removed"; return }
        $Status = Get-Prop $File 'status'
        if ($Status -eq 'removalFailed') {
            Write-UploadFailure -Id $Id
            throw "Intune could not remove $Name (removalFailed)."
        }
        Write-Output "    $Name status: $Status"
        Start-Sleep -Seconds $PollSeconds
    }
    throw "Timed out after $TimeoutMinutes minutes waiting for the removal of $Name."
}

function New-UploadBody {
    param([byte[]]$AdmxBytes, [byte[]]$AdmlBytes, [string]$AdmxName, [string]$AdmlName)
    return @{
        '@odata.type'                    = '#microsoft.graph.groupPolicyUploadedDefinitionFile'
        fileName                         = $AdmxName
        content                          = [Convert]::ToBase64String($AdmxBytes)
        # Must be null: Intune takes the default language from the ADML and
        # rejects a value here (400 ADMXDefaultLanguageCodeNotNull).
        defaultLanguageCode              = $null
        groupPolicyUploadedLanguageFiles = @(@{
            '@odata.type' = '#microsoft.graph.groupPolicyUploadedLanguageFile'
            fileName      = $AdmlName
            languageCode  = $LanguageCode
            content       = [Convert]::ToBase64String($AdmlBytes)
        })
    }
}

function Get-AdmxModel {
    # Policy display name -> policy name, class and elements (id, type,
    # maxLength, ADML label). Labels are what Graph returns for presentations.
    param([xml]$Admx, [xml]$Adml)
    $Strings = @{}
    foreach ($String in $Adml.SelectNodes('//*[local-name()="stringTable"]/*[local-name()="string"]')) {
        $Strings[$String.GetAttribute('id')] = $String.InnerText
    }
    $Presentations = @{}
    foreach ($Presentation in $Adml.SelectNodes('//*[local-name()="presentationTable"]/*[local-name()="presentation"]')) {
        $Labels = @{}
        foreach ($Control in $Presentation.SelectNodes('*[@refId]')) {
            $LabelNode = $Control.SelectSingleNode('*[local-name()="label"]')
            $Labels[$Control.GetAttribute('refId')] = Format-Label $(if ($LabelNode) { $LabelNode.InnerText } else { $Control.InnerText })
        }
        $Presentations[$Presentation.GetAttribute('id')] = $Labels
    }
    $Model = @{}
    foreach ($Policy in $Admx.SelectNodes('//*[local-name()="policies"]/*[local-name()="policy"]')) {
        $DisplayName = $Policy.GetAttribute('displayName') -replace '^\$\(string\.(.+)\)$', '$1'
        $DisplayName = if ($Strings.ContainsKey($DisplayName)) { $Strings[$DisplayName] } else { $DisplayName }
        $PresentationId = $Policy.GetAttribute('presentation') -replace '^\$\(presentation\.(.+)\)$', '$1'
        $Labels = if ($Presentations.ContainsKey($PresentationId)) { $Presentations[$PresentationId] } else { @{} }
        $Elements = foreach ($Element in $Policy.SelectNodes('*[local-name()="elements"]/*[@id]')) {
            $ElementId = $Element.GetAttribute('id')
            [pscustomobject]@{
                Id        = $ElementId
                Type      = $Element.LocalName
                MaxLength = $Element.GetAttribute('maxLength')
                Label     = if ($Labels.ContainsKey($ElementId)) { $Labels[$ElementId] } else { '' }
            }
        }
        $Model[$DisplayName] = [pscustomobject]@{
            Name        = $Policy.GetAttribute('name')
            DisplayName = $DisplayName
            Class       = $Policy.GetAttribute('class')
            Elements    = @($Elements)
        }
    }
    return $Model
}

function Find-ModelPolicy {
    # Matches by display name first, then by ADMX policy name.
    param($Model, [string]$DisplayName, [string]$PolicyName)
    if ($DisplayName -and $Model.ContainsKey($DisplayName)) { return $Model[$DisplayName] }
    foreach ($Policy in $Model.Values) { if ($PolicyName -and $Policy.Name -eq $PolicyName) { return $Policy } }
    return $null
}

function Get-ProfileBackup {
    # Reads one profile's TrayLight values and assignments into backup form.
    param($Configuration, $DefinitionValues, $OldModel)
    $Settings = foreach ($DefinitionValue in $DefinitionValues) {
        $Definition = $DefinitionValue.definition
        $Policy = Find-ModelPolicy -Model $OldModel -DisplayName $Definition.displayName -PolicyName ''
        $PresentationValues = @(Get-GraphCollection ("deviceManagement/groupPolicyConfigurations/$($Configuration.id)" +
            "/definitionValues/$($DefinitionValue.id)/presentationValues?`$expand=presentation"))
        $Values = foreach ($PresentationValue in $PresentationValues) {
            $Label = Format-Label (Get-Prop $PresentationValue.presentation 'label')
            $Element = if ($Policy) { $Policy.Elements | Where-Object { $_.Label -eq $Label } | Select-Object -First 1 } else { $null }
            $Entry = [ordered]@{
                elementId = if ($Element) { $Element.Id } else { $null }
                label     = $Label
                odataType = Get-Prop $PresentationValue '@odata.type'
            }
            if ($PresentationValue.PSObject.Properties['value'])  { $Entry.value  = $PresentationValue.value }
            if ($PresentationValue.PSObject.Properties['values']) { $Entry.values = $PresentationValue.values }
            [pscustomobject]$Entry
        }
        [pscustomobject][ordered]@{
            policyDisplayName = $Definition.displayName
            policyName        = if ($Policy) { $Policy.Name } else { $null }
            classType         = Get-Prop $Definition 'classType'
            enabled           = [bool]$DefinitionValue.enabled
            configurationType = Get-Prop $DefinitionValue 'configurationType'
            values            = @($Values)
        }
    }
    $Assignments = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations/$($Configuration.id)/assignments")
    return [pscustomobject][ordered]@{
        displayName                      = $Configuration.displayName
        description                      = Get-Prop $Configuration 'description'
        roleScopeTagIds                  = @(Get-Prop $Configuration 'roleScopeTagIds')
        policyConfigurationIngestionType = Get-Prop $Configuration 'policyConfigurationIngestionType'
        sourceId                         = $Configuration.id
        assignments                      = @($Assignments | ForEach-Object { $_.target })
        settings                         = @($Settings)
    }
}

function Write-ProfileBackup {
    param($ProfileBackup, $NewModel)
    Write-Output "    Profile: $($ProfileBackup.displayName)  ($($ProfileBackup.sourceId))"
    Write-Output "      Assignments: $(@($ProfileBackup.assignments).Count)"
    foreach ($Target in @($ProfileBackup.assignments)) {
        $Type = (Get-Prop $Target '@odata.type') -replace '#microsoft.graph.', ''
        $Group = Get-Prop $Target 'groupId'
        Write-Output "        - $Type$(if ($Group) { " $Group" })"
    }
    Write-Output "      Settings: $(@($ProfileBackup.settings).Count)"
    foreach ($Setting in @($ProfileBackup.settings)) {
        $NewPolicy = Find-ModelPolicy -Model $NewModel -DisplayName $Setting.policyDisplayName -PolicyName $Setting.policyName
        $State = if ($Setting.enabled) { 'Enabled' } else { 'Disabled' }
        $Mapping = if ($NewPolicy) { 'maps to new ADMX' } else { 'MISSING in new ADMX' }
        Write-Output "        - $($Setting.policyDisplayName) [$State] ($Mapping)"
        foreach ($Value in @($Setting.values)) {
            $Shown = if ($Value.PSObject.Properties['values']) { $Value.values } else { Get-Prop $Value 'value' }
            $ElementState = if (-not $Value.elementId) { 'NO ELEMENT ID' }
                            elseif ($NewPolicy -and ($NewPolicy.Elements.Id -contains $Value.elementId)) { 'ok' }
                            else { 'MISSING' }
            Write-Output ("            {0} = {1}  [{2}]" -f $(if ($Value.elementId) { $Value.elementId } else { $Value.label }), (Format-Short $Shown), $ElementState)
        }
    }
}

function Get-MappingProblems {
    param($Profiles, $NewModel)
    $Problems = New-Object System.Collections.Generic.List[string]
    foreach ($ProfileBackup in $Profiles) {
        foreach ($Setting in @($ProfileBackup.settings)) {
            $NewPolicy = Find-ModelPolicy -Model $NewModel -DisplayName $Setting.policyDisplayName -PolicyName $Setting.policyName
            if (-not $NewPolicy) { $Problems.Add("$($ProfileBackup.displayName): policy '$($Setting.policyDisplayName)' not in the new ADMX"); continue }
            foreach ($Value in @($Setting.values)) {
                if (-not $Value.elementId) { $Problems.Add("$($ProfileBackup.displayName): '$($Setting.policyDisplayName)' value '$($Value.label)' has no element id") }
                elseif ($NewPolicy.Elements.Id -notcontains $Value.elementId) { $Problems.Add("$($ProfileBackup.displayName): element '$($Value.elementId)' not in the new ADMX") }
            }
        }
    }
    return , $Problems.ToArray()
}

function Restore-Profiles {
    # Recreates the backed-up profiles against the currently uploaded file.
    # Writes status lines only; the count goes to $Script:RecreatedCount.
    param($Backup, [string]$FileId, $NewModel)
    Get-FileDefinitions -FileId $FileId
    $Definitions = @($Script:FileDefinitions)
    $Existing = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations?`$select=id,displayName")
    $Script:RecreatedCount = 0

    foreach ($ProfileBackup in @($Backup.profiles)) {
        $Name = $ProfileBackup.displayName
        if ($Existing | Where-Object { $_.displayName -eq $Name }) {
            throw "A profile named '$Name' already exists. Delete or rename it, then run -RestoreFromBackup again."
        }

        $Added = foreach ($Setting in @($ProfileBackup.settings)) {
            $NewPolicy = Find-ModelPolicy -Model $NewModel -DisplayName $Setting.policyDisplayName -PolicyName $Setting.policyName
            if (-not $NewPolicy) { throw "Policy '$($Setting.policyDisplayName)' not found in the new ADMX." }
            $Definition = $Definitions | Where-Object { $_.displayName -eq $NewPolicy.DisplayName } | Select-Object -First 1
            if (-not $Definition) { throw "Intune has no definition '$($NewPolicy.DisplayName)' in the uploaded file." }
            $DefinitionUri = "$GraphBase/deviceManagement/groupPolicyDefinitions('$($Definition.id)')"
            $Presentations = @(Get-GraphCollection "deviceManagement/groupPolicyDefinitions/$($Definition.id)/presentations")

            $PresentationValues = foreach ($Value in @($Setting.values)) {
                $Element = $NewPolicy.Elements | Where-Object { $_.Id -eq $Value.elementId } | Select-Object -First 1
                if (-not $Element) { throw "Element '$($Value.elementId)' not found in policy '$($NewPolicy.DisplayName)'." }
                $Presentation = $Presentations | Where-Object { (Format-Label (Get-Prop $_ 'label')) -eq $Element.Label } | Select-Object -First 1
                if (-not $Presentation) { throw "Intune has no presentation '$($Element.Label)' for '$($NewPolicy.DisplayName)'." }
                $Body = [ordered]@{
                    '@odata.type'           = $Value.odataType
                    'presentation@odata.bind' = "$DefinitionUri/presentations('$($Presentation.id)')"
                }
                if ($Value.PSObject.Properties['value'])  { $Body.value  = $Value.value }
                if ($Value.PSObject.Properties['values']) { $Body.values = @($Value.values) }
                $Body
            }

            [ordered]@{
                '@odata.type'         = '#microsoft.graph.groupPolicyDefinitionValue'
                enabled               = [bool]$Setting.enabled
                configurationType     = $(if ($Setting.configurationType) { $Setting.configurationType } else { 'policy' })
                'definition@odata.bind' = $DefinitionUri
                presentationValues    = @($PresentationValues)
            }
        }

        if (-not $PSCmdlet.ShouldProcess($Name, "POST $(Get-GraphUri 'deviceManagement/groupPolicyConfigurations'), then /updateDefinitionValues and /assign: recreate with $(@($Added).Count) settings and $(@($ProfileBackup.assignments).Count) assignments")) { continue }

        $Create = [ordered]@{
            '@odata.type'   = '#microsoft.graph.groupPolicyConfiguration'
            displayName     = $Name
            description     = $(if ($ProfileBackup.description) { $ProfileBackup.description } else { '' })
            roleScopeTagIds = @($(if (@($ProfileBackup.roleScopeTagIds).Count -gt 0) { $ProfileBackup.roleScopeTagIds } else { '0' }))
        }
        if ($ProfileBackup.policyConfigurationIngestionType) { $Create.policyConfigurationIngestionType = $ProfileBackup.policyConfigurationIngestionType }
        $Created = Invoke-Graph -Method POST -Path 'deviceManagement/groupPolicyConfigurations' -Body $Create
        Write-Output "    Created '$Name' ($($Created.id))"

        Invoke-Graph -Method POST -Path "deviceManagement/groupPolicyConfigurations/$($Created.id)/updateDefinitionValues" -Body @{
            added = @($Added); updated = @(); deletedIds = @()
        } | Out-Null
        Write-Output "      Restored $(@($Added).Count) settings"

        if (@($ProfileBackup.assignments).Count -gt 0) {
            $Assignments = @($ProfileBackup.assignments | ForEach-Object {
                @{ '@odata.type' = '#microsoft.graph.groupPolicyConfigurationAssignment'; target = $_ }
            })
            Invoke-Graph -Method POST -Path "deviceManagement/groupPolicyConfigurations/$($Created.id)/assign" -Body @{ assignments = $Assignments } | Out-Null
            Write-Output "      Restored $($Assignments.Count) assignments"
        }

        $Check = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations/$($Created.id)/definitionValues")
        $CheckAssignments = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations/$($Created.id)/assignments")
        Write-Output "      Verified: $($Check.Count) settings, $($CheckAssignments.Count) assignments"
        if ($Check.Count -ne @($Added).Count -or $CheckAssignments.Count -ne @($ProfileBackup.assignments).Count) {
            throw "Profile '$Name' does not match the backup after restore."
        }
        $Script:RecreatedCount++
    }
}

# ==============================================================================
# Main
# ==============================================================================

$BackupPath = ''
$ProfilesDeleted = $false
$ExitCode = 0

try {
    Write-Section "TrayLight Intune ADMX update$(if ($IsWhatIf) { ' (WhatIf: no changes)' })"

    # --------------------------------------------------------------------------
    # 1. Preconditions
    # --------------------------------------------------------------------------
    Write-Section '1. Preconditions'
    foreach ($Path in $AdmxPath, $AdmlPath) { if (-not (Test-Path $Path)) { throw "File not found: $Path" } }
    $AdmxPath = (Resolve-Path $AdmxPath).Path
    $AdmlPath = (Resolve-Path $AdmlPath).Path
    $AdmxBytes = [IO.File]::ReadAllBytes($AdmxPath)
    $AdmlBytes = [IO.File]::ReadAllBytes($AdmlPath)
    [xml]$NewAdmx = [Text.Encoding]::UTF8.GetString($AdmxBytes).TrimStart([char]0xFEFF)
    [xml]$NewAdml = [Text.Encoding]::UTF8.GetString($AdmlBytes).TrimStart([char]0xFEFF)
    $Target = $NewAdmx.SelectSingleNode('//*[local-name()="policyNamespaces"]/*[local-name()="target"]')
    $Namespace = $Target.GetAttribute('namespace')
    $Prefix = $Target.GetAttribute('prefix')
    $NewModel = Get-AdmxModel -Admx $NewAdmx -Adml $NewAdml

    Write-Output "    New ADMX:   $AdmxPath ($($AdmxBytes.Length) bytes)"
    Write-Output "    New ADML:   $AdmlPath ($($AdmlBytes.Length) bytes, $LanguageCode)"
    Write-Output "    Namespace:  $Namespace (prefix $Prefix), revision $($NewAdmx.DocumentElement.GetAttribute('revision'))"
    Write-Output "    Policies:   $($NewModel.Count)"
    foreach ($Element in $NewModel.Values.Elements | Where-Object { $_.Id -match '^Footer_InfoText_Value$|^Shortcut_1_Action$' }) {
        Write-Output "    maxLength:  $($Element.Id) = $($Element.MaxLength)"
    }

    if (-not (Get-Module -ListAvailable -Name $GraphModule)) {
        Write-Output "    Installing $GraphModule (CurrentUser)"
        $AuthModule = Get-Module -ListAvailable -Name 'Microsoft.Graph.Authentication' | Sort-Object Version -Descending | Select-Object -First 1
        $Install = @{ Name = $GraphModule; Scope = 'CurrentUser'; Repository = 'PSGallery'; Force = $true; AllowClobber = $true; WhatIf = $false }
        if ($AuthModule) { $Install.RequiredVersion = $AuthModule.Version }
        Install-Module @Install
    }
    $ModuleVersion = (Get-Module -ListAvailable -Name $GraphModule | Sort-Object Version -Descending | Select-Object -First 1).Version
    # Module import registers type data, which would otherwise print WhatIf noise.
    $WhatIfPreference = $false
    Import-Module Microsoft.Graph.Authentication -RequiredVersion $ModuleVersion
    Import-Module $GraphModule -RequiredVersion $ModuleVersion
    $WhatIfPreference = $IsWhatIf
    Write-Output "    Graph module: $GraphModule $ModuleVersion"

    # --------------------------------------------------------------------------
    # 2. Sign in
    # --------------------------------------------------------------------------
    Write-Section '2. Sign in to Microsoft Graph'
    $Lookups = @(Test-HostLookup -HostNames ([Uri]$GraphBase).Host, 'login.microsoftonline.com')
    foreach ($Lookup in $Lookups) {
        Write-Output "    DNS $($Lookup.HostName): default [$(if ($Lookup.Default) { $Lookup.Default } else { 'FAILED' })], IPv4 [$(if ($Lookup.IPv4) { $Lookup.IPv4 } else { 'FAILED' })]"
    }
    $DnsProblems = @($Lookups | Where-Object { $_.Problem })
    if ($DnsProblems.Count -gt 0) {
        foreach ($Lookup in $DnsProblems) { Write-Output "    PROBLEM: $($Lookup.Problem)" }
        if (-not $SkipDnsCheck) {
            throw 'Name resolution for Microsoft Graph is broken on this machine, so Graph calls fail at random. Nothing was changed. Fix DNS, or rerun with -SkipDnsCheck to try anyway.'
        }
        Write-Output '    Continuing anyway (-SkipDnsCheck)'
    }

    # One sign-in per PowerShell session: reuse a matching context.
    $Context = Get-MgContext
    $ContextMatches = $Context -and ($Context.Scopes -contains $GraphScopes[0]) -and (-not $TenantId -or $Context.TenantId -eq $TenantId)
    if ($ContextMatches) {
        Write-Output '    Reusing the existing Graph session (no new sign-in)'
    }
    else {
        if ($Context) { Write-Output "    Existing session ($($Context.Account), $($Context.TenantId)) lacks the scope or tenant, signing in again" }
        $Connect = @{ Scopes = $GraphScopes; NoWelcome = $true; ContextScope = 'Process' }
        if ($TenantId) { $Connect.TenantId = $TenantId }
        if ($UseDeviceCode) { $Connect.UseDeviceCode = $true }
        Write-Output "    Calling Connect-MgGraph$(if ($UseDeviceCode) { ' with a device code (enter it within 120 seconds)' })"
        Connect-MgGraph @Connect
        $Context = Get-MgContext
    }
    if (-not $Context) { throw 'Not signed in to Microsoft Graph.' }
    Write-Output "    Account:  $($Context.Account)"
    Write-Output "    Tenant:   $($Context.TenantId)"
    if ($Context.Scopes -notcontains $GraphScopes[0]) { throw "The token lacks $($GraphScopes[0])." }

    if ($RestoreFromBackup) {
        # ----------------------------------------------------------------------
        # Restore only
        # ----------------------------------------------------------------------
        Write-Section '3. Restore profiles from backup'
        $Backup = Get-Content -Path $RestoreFromBackup -Raw -Encoding UTF8 | ConvertFrom-Json
        $Current = Get-GraphCollection 'deviceManagement/groupPolicyUploadedDefinitionFiles' |
            Where-Object { (Get-Prop $_ 'targetNamespace') -eq $Namespace -and $_.status -in 'available', 'assigned' } | Select-Object -First 1
        if (-not $Current) { throw "No available uploaded ADMX with namespace $Namespace." }
        foreach ($ProfileBackup in @($Backup.profiles)) { Write-ProfileBackup -ProfileBackup $ProfileBackup -NewModel $NewModel }
        $Problems = Get-MappingProblems -Profiles @($Backup.profiles) -NewModel $NewModel
        if ($Problems.Count -gt 0) { $Problems | ForEach-Object { Write-Output "    PROBLEM: $_" }; throw 'The backup does not map onto the uploaded ADMX.' }
        Restore-Profiles -Backup $Backup -FileId $Current.id -NewModel $NewModel
        Write-Section 'Summary'
        Write-Output "    Recreated $($Script:RecreatedCount) profile(s) from $RestoreFromBackup"
        exit 0
    }

    # --------------------------------------------------------------------------
    # 3. Find the uploaded TrayLight ADMX
    # --------------------------------------------------------------------------
    Write-Section '3. Uploaded TrayLight ADMX'
    $AllUploaded = @(Get-GraphCollection 'deviceManagement/groupPolicyUploadedDefinitionFiles')
    $Uploaded = @($AllUploaded |
        Where-Object { (Get-Prop $_ 'targetNamespace') -eq $Namespace -or (Get-Prop $_ 'fileName') -eq (Split-Path $AdmxPath -Leaf) })
    # Preflight copies left behind by an interrupted run take one of the 20
    # upload slots and count as an extra copy of the ADMX: remove them first.
    $Leftovers = @($AllUploaded | Where-Object { (Get-Prop $_ 'targetNamespace') -like "$Namespace.Preflight*" })
    foreach ($Leftover in $Leftovers) {
        Write-Output "    Leftover preflight copy: $($Leftover.fileName)  id=$($Leftover.id)  status=$($Leftover.status)  namespace=$(Get-Prop $Leftover 'targetNamespace')"
        if ($PSCmdlet.ShouldProcess("$($Leftover.fileName) ($($Leftover.id))", "POST $(Get-GraphUri "deviceManagement/groupPolicyUploadedDefinitionFiles/$($Leftover.id)/remove"): remove leftover preflight copy")) {
            Remove-UploadedFile -Id $Leftover.id -Name 'Leftover preflight copy'
        }
    }
    foreach ($File in $Uploaded) {
        Write-Output "    $($File.fileName)  id=$($File.id)  status=$($File.status)  revision=$(Get-Prop $File 'revision')  uploaded=$(Get-Prop $File 'uploadDateTime')  namespace=$(Get-Prop $File 'targetNamespace')"
    }
    if ($Uploaded.Count -eq 0) { Write-Output '    None found: nothing to back up, the new ADMX is uploaded fresh.' }
    if ($Uploaded.Count -gt 1) { throw 'More than one uploaded TrayLight ADMX found. Clean up in the Intune admin center first.' }
    $OldFile = $Uploaded | Select-Object -First 1

    # --------------------------------------------------------------------------
    # 4. Find the profiles that use it and build the backup
    # --------------------------------------------------------------------------
    Write-Section '4. Profiles using the TrayLight ADMX'
    $ProfileBackups = @()
    $ProfileIds = @()
    $LabelSource = 'none'
    if ($OldFile) {
        # Old ADML for the label -> element id mapping: from Intune, else the repo.
        $OldModel = $null
        try {
            # content is not part of the default response; ask for it explicitly.
            $Full = Invoke-Graph -Path "deviceManagement/groupPolicyUploadedDefinitionFiles/$($OldFile.id)?`$select=id,content,groupPolicyUploadedLanguageFiles"
            $OldLanguage = @(Get-Prop $Full 'groupPolicyUploadedLanguageFiles') | Where-Object { $_ -and $_.languageCode -eq $LanguageCode } | Select-Object -First 1
            if ((Get-Prop $Full 'content') -and (Get-Prop $OldLanguage 'content')) {
                [xml]$OldAdmx = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Full.content)).TrimStart([char]0xFEFF)
                [xml]$OldAdml = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($OldLanguage.content)).TrimStart([char]0xFEFF)
                $OldModel = Get-AdmxModel -Admx $OldAdmx -Adml $OldAdml
                $LabelSource = 'ADMX/ADML stored in Intune'
            }
        }
        catch { Write-Output '    Stored ADMX/ADML not readable:'; Write-ErrorDetail $_ }
        if (-not $OldModel) { $OldModel = $NewModel; $LabelSource = 'repository ADML (stored copy not available)' }
        Write-Output "    Label to element id mapping: $LabelSource"

        Get-FileDefinitions -FileId $OldFile.id
        $DefinitionIds = @($Script:FileDefinitions | ForEach-Object { $_.id })

        $Configurations = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations?`$select=id,displayName,description,roleScopeTagIds,policyConfigurationIngestionType")
        Write-Output "    Administrative template profiles in the tenant: $($Configurations.Count)"
        foreach ($Configuration in $Configurations) {
            $Values = @(Get-GraphCollection "deviceManagement/groupPolicyConfigurations/$($Configuration.id)/definitionValues?`$expand=definition(`$select=id,displayName,classType)")
            $Ours = @($Values | Where-Object { $DefinitionIds -contains $_.definition.id })
            if ($Ours.Count -eq 0) { continue }
            if ($Ours.Count -ne $Values.Count) {
                throw "Profile '$($Configuration.displayName)' mixes TrayLight with other templates. Not supported: move the other settings to another profile first."
            }
            $ProfileBackups += Get-ProfileBackup -Configuration $Configuration -DefinitionValues $Ours -OldModel $OldModel
            $ProfileIds += $Configuration.id
        }
    }
    Write-Output "    Profiles to back up and recreate: $($ProfileBackups.Count)"
    foreach ($ProfileBackup in $ProfileBackups) { Write-ProfileBackup -ProfileBackup $ProfileBackup -NewModel $NewModel }

    $Problems = Get-MappingProblems -Profiles $ProfileBackups -NewModel $NewModel
    foreach ($Problem in $Problems) { Write-Output "    PROBLEM: $Problem" }
    if ($Problems.Count -gt 0 -and -not $IsWhatIf) { throw 'Some values do not map onto the new ADMX. Nothing was changed.' }

    # --------------------------------------------------------------------------
    # 5. Write the backup
    # --------------------------------------------------------------------------
    Write-Section '5. Backup'
    $BackupPath = Join-Path $BackupDirectory "TrayLight-$RunStamp.json"
    $Backup = [ordered]@{
        createdUtc  = (Get-Date).ToUniversalTime().ToString('o')
        tenantId    = $Context.TenantId
        account     = $Context.Account
        labelSource = $LabelSource
        sourceFile  = $(if ($OldFile) { [ordered]@{ id = $OldFile.id; fileName = $OldFile.fileName; revision = (Get-Prop $OldFile 'revision'); uploadDateTime = (Get-Prop $OldFile 'uploadDateTime') } } else { $null })
        profiles    = @($ProfileBackups)
    }
    if ($PSCmdlet.ShouldProcess($BackupPath, "Write backup of $($ProfileBackups.Count) profile(s)")) {
        New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
        $Backup | ConvertTo-Json -Depth 30 | Set-Content -Path $BackupPath -Encoding utf8
        Write-Output "    Backup written: $BackupPath"
    }

    # --------------------------------------------------------------------------
    # 6. Preflight: validate the new ADMX under a temporary namespace
    # --------------------------------------------------------------------------
    Write-Section '6. Preflight upload under a temporary namespace'
    $PreflightPrefix = "$($Prefix)preflight"
    $PreflightNamespace = "$Namespace.Preflight$RunStamp"
    if ($SkipPreflight) {
        Write-Output '    Skipped (-SkipPreflight)'
    }
    elseif ($PSCmdlet.ShouldProcess("$PreflightNamespace (TrayLightPreflight.admx)", "POST $(Get-GraphUri 'deviceManagement/groupPolicyUploadedDefinitionFiles'), poll, then POST .../{id}/remove: preflight copy of the new ADMX/ADML")) {
        $PreflightText = [Text.Encoding]::UTF8.GetString($AdmxBytes).
            Replace("prefix=`"$Prefix`" namespace=`"$Namespace`"", "prefix=`"$PreflightPrefix`" namespace=`"$PreflightNamespace`"").
            Replace("`"$($Prefix):", "`"$($PreflightPrefix):")
        $PreflightBody = New-UploadBody -AdmxBytes ([Text.Encoding]::UTF8.GetBytes($PreflightText)) -AdmlBytes $AdmlBytes `
            -AdmxName 'TrayLightPreflight.admx' -AdmlName 'TrayLightPreflight.adml'
        $Preflight = Invoke-Graph -Method POST -Path 'deviceManagement/groupPolicyUploadedDefinitionFiles' -Body $PreflightBody
        try {
            Wait-UploadResult -Id $Preflight.id -Name 'Preflight upload'
            Write-Output '    Preflight accepted by Intune'
        }
        finally {
            if (Get-UploadedFile -Id $Preflight.id) { Remove-UploadedFile -Id $Preflight.id -Name 'Preflight upload' }
        }
    }

    # --------------------------------------------------------------------------
    # 7. Delete the profiles, then the uploaded ADMX
    # --------------------------------------------------------------------------
    Write-Section '7. Delete profiles and the old ADMX'
    for ($Index = 0; $Index -lt $ProfileIds.Count; $Index++) {
        $Name = $ProfileBackups[$Index].displayName
        if ($PSCmdlet.ShouldProcess($Name, "DELETE $(Get-GraphUri "deviceManagement/groupPolicyConfigurations/$($ProfileIds[$Index])")")) {
            Invoke-Graph -Method DELETE -Path "deviceManagement/groupPolicyConfigurations/$($ProfileIds[$Index])" | Out-Null
            $ProfilesDeleted = $true
            Write-Output "    Deleted profile '$Name'"
        }
    }
    if ($OldFile -and $PSCmdlet.ShouldProcess($OldFile.fileName, "POST $(Get-GraphUri "deviceManagement/groupPolicyUploadedDefinitionFiles/$($OldFile.id)/remove")")) {
        Remove-UploadedFile -Id $OldFile.id -Name $OldFile.fileName
    }

    # --------------------------------------------------------------------------
    # 8. Upload the new ADMX/ADML
    # --------------------------------------------------------------------------
    Write-Section '8. Upload the new ADMX/ADML'
    $NewFile = $null
    if ($PSCmdlet.ShouldProcess("$(Split-Path $AdmxPath -Leaf) + $(Split-Path $AdmlPath -Leaf) ($LanguageCode)", "POST $(Get-GraphUri 'deviceManagement/groupPolicyUploadedDefinitionFiles'), poll until available")) {
        $Body = New-UploadBody -AdmxBytes $AdmxBytes -AdmlBytes $AdmlBytes -AdmxName (Split-Path $AdmxPath -Leaf) -AdmlName (Split-Path $AdmlPath -Leaf)
        $Upload = Invoke-Graph -Method POST -Path 'deviceManagement/groupPolicyUploadedDefinitionFiles' -Body $Body
        Wait-UploadResult -Id $Upload.id -Name (Split-Path $AdmxPath -Leaf)
        $NewFile = Get-UploadedFile -Id $Upload.id
        Write-Output "    Uploaded: id=$($NewFile.id) status=$($NewFile.status)"
    }

    # --------------------------------------------------------------------------
    # 9. Recreate the profiles
    # --------------------------------------------------------------------------
    Write-Section '9. Recreate profiles'
    $Script:RecreatedCount = 0
    if ($IsWhatIf) {
        foreach ($ProfileBackup in $ProfileBackups) {
            $PSCmdlet.ShouldProcess($ProfileBackup.displayName,
                "POST $(Get-GraphUri 'deviceManagement/groupPolicyConfigurations'), then /updateDefinitionValues and /assign: recreate with $(@($ProfileBackup.settings).Count) settings and $(@($ProfileBackup.assignments).Count) assignments") | Out-Null
        }
    }
    elseif ($ProfileBackups.Count -gt 0) {
        Restore-Profiles -Backup ([pscustomobject]$Backup) -FileId $NewFile.id -NewModel $NewModel
    }
    else {
        Write-Output '    No profiles to recreate'
    }

    # --------------------------------------------------------------------------
    # Summary
    # --------------------------------------------------------------------------
    Write-Section 'Summary'
    if ($IsWhatIf) {
        Write-Output "    WhatIf: nothing was changed. $($ProfileBackups.Count) profile(s) would be backed up, deleted and recreated."
        if ($Problems.Count -gt 0) { Write-Output "    $($Problems.Count) mapping problem(s) would stop the real run." }
    }
    else {
        Write-Output "    New ADMX:   $($NewFile.fileName) ($($NewFile.id)), status $($NewFile.status)"
        Write-Output "    Recreated:  $($Script:RecreatedCount) profile(s)"
        if ($BackupPath) { Write-Output "    Backup:     $BackupPath" }
        Write-Output '    RESULT: SUCCESS'
    }
}
catch {
    $ExitCode = 1
    Write-Section 'Error'
    Write-ErrorDetail $_
    Write-Error -Message $_.Exception.Message -ErrorAction Continue
    if ($ProfilesDeleted -and $BackupPath) {
        Write-Output ''
        Write-Output "    Profiles were deleted. After fixing the cause, recreate them with:"
        Write-Output "    .\tests\Update-IntuneAdmx.ps1 -RestoreFromBackup `"$BackupPath`""
    }
    Write-Output '    RESULT: FAILED'
}

exit $ExitCode
