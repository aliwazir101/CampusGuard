<#
.SYNOPSIS
  Installs CampusGuard Web and VisionWorker as Windows services (OPS-2): automatic
  start, restart after a failure, virtual accounts and locked-down folder permissions.

.DESCRIPTION
  Run elevated, in the deployment window, after Backup-LiveData.ps1 and with the
  console apps stopped. It does NOT start the services: Start-CampusGuard.ps1 does,
  and switches to service mode once <RuntimeRoot>\services.json exists.

  - Release: the one in current.txt, verified against RELEASE.json. It must declare
    the 'service-host' capability.
  - Config: the checks Start-CampusGuard.ps1 makes, plus the service hub key file
    (web.json EventHub:SharedKeyFile = worker.json BroadcastSettings:EventHubKeyFile,
    under <RuntimeRoot>\secrets\hubkey) and the first-administrator folder
    (<RuntimeRoot>\secrets\initial-admin).
  - Services: CampusGuardWeb and CampusGuardWorker (plus -NameSuffix), own process,
    start Automatic, accounts NT SERVICE\<name> (virtual accounts: no password).
    Command line: "<release>\<app>.exe" --environment Production --runtime-config
    "<RuntimeRoot>\config\<ConfigName>\<app>.json"; the apps read that file and the
    hub key file themselves, so no setting or secret is stored with the service.
    Recovery: restart after 10 s, 30 s, then 60 s (repeats); the count resets after
    one day; a non-zero exit code counts as a failure (failure flag 1).
  - Event Log: registers the source CampusGuard in the Application log.
  - Permissions (D6): protected ACLs, without the inherited Users / Authenticated
    Users entries, on the runtime root, secrets, key ring, data root, Data, Enroll and
    Logs. Administrators and SYSTEM keep full control, so operators run the scripts
    from an elevated shell. -OperatorAccount gets read access to Logs.
  - Refuses when the services or services.json already exist, or when any
    CampusGuard process is running.
  -WhatIf prints the plan and changes nothing.

.EXAMPLE
  .\deploy\Install-Services.ps1 -WhatIf
  .\deploy\Install-Services.ps1 -OperatorAccount 'PILOTPC\operator'
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    # Scratch runs only (for example -OPS2S): keeps the names apart from the real services.
    [string]$NameSuffix = '',
    # Optional Windows account that may read the logs without elevation.
    [string]$OperatorAccount = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName
$names = Get-CgServiceNames -NameSuffix $NameSuffix

# ---- Release ---------------------------------------------------------------
$selected = Get-CgCurrentRelease -Paths $paths
$check = Test-CgRelease -ReleaseDirectory $selected.Directory
if (-not $check.Ok) { throw "Release $($selected.Name) failed verification: $($check.Problems -join '; ')" }
Write-Host "Release: $($selected.Name) (from current.txt); verified $($check.Files) files against RELEASE.json (commit $($check.Commit))."
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $selected.Directory
if ($capabilities -notcontains 'service-host') {
    throw ("Refusing to install: release $($selected.Name) does not declare the 'service-host' capability (published before OPS-2, " +
        'or by an older Publish-Release.ps1). Publish an OPS-2 release and point current.txt at it first.')
}

# ---- Config ----------------------------------------------------------------
$webConfig = Join-Path $paths.ConfigDir 'web.json'
$workerConfig = Join-Path $paths.ConfigDir 'worker.json'
$webEnv = Read-CgConfig -Path $webConfig
$workerEnv = Read-CgConfig -Path $workerConfig
$runtime = Test-CgRuntimeConfig -WebEnvironment $webEnv -WorkerEnvironment $workerEnv
Assert-CgHttpsCapability -ReleaseName $selected.Name -Capabilities $capabilities -Runtime $runtime
$hubKeyFile = Assert-CgServiceConfig -Paths $paths -WebEnvironment $webEnv -WorkerEnvironment $workerEnv
if ($OperatorAccount) { [void](ConvertTo-CgSid -Account $OperatorAccount) }   # an unknown account fails now, before any change

# ---- Existing installation -------------------------------------------------
foreach ($name in @($names.Web, $names.Worker)) {
    if (Get-CgService -Name $name) {
        throw "Service $name already exists. Run Uninstall-Services.ps1 first; switching releases is Start-CampusGuard.ps1's job."
    }
}
if (Test-Path -LiteralPath $paths.ServicesFile) {
    throw "$($paths.ServicesFile) already exists: services are installed for this runtime root. Run Uninstall-Services.ps1 first."
}

# ---- Plan ------------------------------------------------------------------
$webAccount = Get-CgServiceAccount -ServiceName $names.Web
$workerAccount = Get-CgServiceAccount -ServiceName $names.Worker
$webCommand = Get-CgServiceCommandLine -Executable (Join-Path (Join-Path $selected.Directory 'Web') $script:CgWebExe) -ConfigFile $webConfig
$workerCommand = Get-CgServiceCommandLine -Executable (Join-Path (Join-Path $selected.Directory 'Worker') $script:CgWorkerExe) -ConfigFile $workerConfig
$acl = Get-CgServiceAclPlan -Paths $paths -Runtime $runtime -WebAccount $webAccount -WorkerAccount $workerAccount -OperatorAccount $OperatorAccount

Write-Host "Web service    : $($names.Web) as $webAccount, start Automatic"
Write-Host "  command line : $webCommand"
Write-Host "Worker service : $($names.Worker) as $workerAccount, start Automatic"
Write-Host "  command line : $workerCommand"
Write-Host 'Recovery       : restart after 10 s, 30 s, then every 60 s; failure count reset after 1 day; a non-zero exit code counts as a failure (failure flag 1)'
Write-Host "Event Log      : source $($names.EventSource) in the Application log (created if missing)"
Write-Host "Hub key file   : $hubKeyFile (the Web creates it on its first start; the Worker reads it)"
foreach ($entry in $acl) { Write-Host "ACL            : $(Format-CgAclEntry -Entry $entry)" }

# ---- Processes -------------------------------------------------------------
$running = @(Get-CgProcesses -Paths $paths)
if ($running.Count -gt 0) {
    $message = "CampusGuard processes are running (PID $(@($running | ForEach-Object { $_.ProcessId }) -join ', ')). Stop them before installing the services."
    if ($WhatIfPreference) { Write-Warning $message } else { throw $message }
}

if (-not $PSCmdlet.ShouldProcess($paths.Root, "Install services $($names.Web) and $($names.Worker) and set the folder permissions")) { return }
if (-not (Test-CgElevated)) { throw 'Install-Services.ps1 must run in an elevated PowerShell (Run as administrator).' }

foreach ($entry in $acl) { New-Item -ItemType Directory -Force -Path $entry.Path | Out-Null }

# ---- Services --------------------------------------------------------------
$created = New-Object System.Collections.Generic.List[string]
try {
    Install-CgService -Name $names.Web -DisplayName "CampusGuard Web$NameSuffix" -CommandLine $webCommand `
        -Description 'CampusGuard dashboard. Installed by deploy\Install-Services.ps1; start and stop it with Start-/Stop-CampusGuard.ps1.'
    $created.Add($names.Web)
    Install-CgService -Name $names.Worker -DisplayName "CampusGuard Worker$NameSuffix" -CommandLine $workerCommand `
        -Description 'CampusGuard cameras and recognition. Installed by deploy\Install-Services.ps1; start and stop it with Start-/Stop-CampusGuard.ps1.'
    $created.Add($names.Worker)
} catch {
    foreach ($name in $created) {
        try { Remove-CgService -Name $name } catch { Write-Warning "Could not remove $name after the failed install: $($_.Exception.Message)" }
    }
    throw
}
Write-Host "Services created: $($names.Web), $($names.Worker) (stopped)."

$sourceCreated = $false
if (-not [System.Diagnostics.EventLog]::SourceExists($names.EventSource)) {
    [System.Diagnostics.EventLog]::CreateEventSource($names.EventSource, 'Application')
    $sourceCreated = $true
}

$record = [ordered]@{
    web                = $names.Web
    worker             = $names.Worker
    eventSource        = $names.EventSource
    eventSourceCreated = $sourceCreated
    configName         = $ConfigName
    release            = $selected.Name
    installedUtc       = (Get-Date).ToUniversalTime().ToString('o')
}
[System.IO.File]::WriteAllText($paths.ServicesFile, ($record | ConvertTo-Json), (New-Object System.Text.UTF8Encoding($false)))

# ---- Permissions -----------------------------------------------------------
foreach ($entry in $acl) {
    Set-CgDirectoryAcl -Entry $entry
    Write-Host "ACL set: $($entry.Path)"
}

Write-CgLauncherLog -Paths $paths -Entry @{ action = 'install-services'; web = $names.Web; worker = $names.Worker; release = $selected.Name; config = $ConfigName; eventSourceCreated = $sourceCreated }
Write-Host 'Installed. Start-CampusGuard.ps1 now starts the services (Web, /healthz, then the Worker); Stop-CampusGuard.ps1 stops them.'
[pscustomobject]@{ Web = $names.Web; Worker = $names.Worker; EventSource = $names.EventSource; EventSourceCreated = $sourceCreated; Release = $selected.Name }
