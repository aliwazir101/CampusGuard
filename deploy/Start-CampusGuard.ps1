<#
.SYNOPSIS
  Starts CampusGuard Web, then VisionWorker, from the release named in current.txt:
  as Windows services when Install-Services.ps1 installed them, else as console children.

.DESCRIPTION
  - Release: <RuntimeRoot>\current.txt names a folder under <RuntimeRoot>\releases;
    every file is verified against its RELEASE.json before anything starts.
  - Service mode (OPS-2, when <RuntimeRoot>\services.json exists): the release must
    declare the 'service-host' capability. A service whose command line names another
    release is pointed at this one, then the Web service starts and must answer
    GET /healthz with 200 before the Worker service starts. The apps read
    config\<ConfigName>\web.json / worker.json themselves (--runtime-config) and the
    hub key from the key-ring-protected file under secrets\hubkey; nothing is put in
    an environment block. Refuses while a CampusGuard process that is not one of the
    services runs. Roll back past OPS-2 = Uninstall-Services.ps1, then console mode.
  - Console mode (no services.json): non-secret settings from web.json and
    worker.json, flattened into the CHILD process environment (Section__Key);
    ASPNETCORE_ENVIRONMENT / DOTNET_ENVIRONMENT = Production, set in the child only;
    the hub key decrypted from <RuntimeRoot>\secrets\<ConfigName>.hubkey.dpapi (DPAPI,
    CurrentUser) straight into the child environments, never printed or written.
    Web first; it must answer GET /login with 200 before the Worker starts.
  - Both modes refuse to start when the role is already running, when the Web port
    is taken, or when the configured database file / enrollment folder does not
    exist (so a typo can never create a fresh empty database), or when
    DataProtection:KeyRingPath is missing, differs between web.json and worker.json,
    or names a folder that does not exist (create it with New-KeyRing.ps1; SEC-1).
    The key ring is checked in service mode and for every release that declares the
    'credential-protection' capability (SEC-1 0c1431c and later). A console start of
    a release without it (a pre-SEC-1 rollback, such as 17b0ae9) does not check it:
    those apps never read the setting.
    Console mode also refuses while any CampusGuard process it does not manage runs.
  - Rollback guard (OPS-2): refuses any start while Retention:Enabled is true
    (runtime worker.json, else the release's own appsettings) and the release's
    RELEASE.json lacks the 'retention-dry-run' capability: such a release predates
    the SEC-1 retention commit, ignores Retention:DryRun and would really delete.
  - Listeners (OPS-2e): web.json either sets Urls = http://localhost:<port> (this PC
    only) or enables the Https section (LAN). HTTPS mode needs a release with the
    'https-lan' capability, the certificate in the store, worker.json EventHubUrl on
    the loopback port, and both ports free; the probe then goes to
    http://127.0.0.1:<LoopbackHttpPort>/healthz in both modes. Any other Urls is refused.

.EXAMPLE
  .\deploy\Start-CampusGuard.ps1 -WhatIf
  .\deploy\Start-CampusGuard.ps1 -WebOnly
  .\deploy\Start-CampusGuard.ps1 -WorkerOnly
#>
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName = 'Both')]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    # Rehearsal/rollback override; normally the release comes from current.txt.
    [string]$Release,
    [Parameter(ParameterSetName = 'Web')][switch]$WebOnly,
    [Parameter(ParameterSetName = 'Worker')][switch]$WorkerOnly,
    [int]$ReadyTimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName

$startWeb = -not $WorkerOnly
$startWorker = -not $WebOnly

# ---- Release ---------------------------------------------------------------
if ($Release) {
    $dir = Join-Path $paths.Releases $Release
    if (-not (Test-Path -LiteralPath (Join-Path $dir 'RELEASE.json'))) { throw "Release '$Release' not found under $($paths.Releases)." }
    $selected = [pscustomobject]@{ Name = $Release; Directory = $dir }
    Write-Host "Release: $($selected.Name) (explicit -Release; current.txt not consulted)"
} else {
    $selected = Get-CgCurrentRelease -Paths $paths
    Write-Host "Release: $($selected.Name) (from current.txt)"
}
$check = Test-CgRelease -ReleaseDirectory $selected.Directory
if (-not $check.Ok) { throw "Release $($selected.Name) failed verification: $($check.Problems -join '; ')" }
Write-Host "Verified $($check.Files) files against RELEASE.json (commit $($check.Commit))."

$webDir = Join-Path $selected.Directory 'Web'
$workerDir = Join-Path $selected.Directory 'Worker'
$webExe = Join-Path $webDir $script:CgWebExe
$workerExe = Join-Path $workerDir $script:CgWorkerExe
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $selected.Directory

# ---- Mode (OPS-2) ------------------------------------------------------------
$services = Read-CgServicesFile -Paths $paths
if ($services) {
    if ($services.configName -ne $ConfigName) { throw "The services were installed for config '$($services.configName)', not '$ConfigName'." }
    if ($capabilities -notcontains 'service-host') {
        throw ("Refusing to start release $($selected.Name) as a service: its RELEASE.json does not declare the 'service-host' capability " +
            '(published before OPS-2, or by an older Publish-Release.ps1). To roll back past OPS-2, run Uninstall-Services.ps1 and start in console mode.')
    }
    Write-Host "Mode: Windows services ($($services.web), $($services.worker))"
} else {
    Write-Host 'Mode: console (no services installed)'
}

# ---- Config ----------------------------------------------------------------
$webConfig = Join-Path $paths.ConfigDir 'web.json'
$workerConfig = Join-Path $paths.ConfigDir 'worker.json'
$webEnv = Read-CgConfig -Path $webConfig
$workerEnv = Read-CgConfig -Path $workerConfig
$requireKeyRing = [bool]$services -or (@($capabilities) -contains 'credential-protection')
$runtime = Test-CgRuntimeConfig -WebEnvironment $webEnv -WorkerEnvironment $workerEnv -RequireKeyRing $requireKeyRing
$port = $runtime.Port
if ($requireKeyRing) {
    $why = if ($services) { 'service mode' } else { "the release declares 'credential-protection'" }
    Write-Host "Key ring: $($runtime.KeyRing) (required: $why)."
} else {
    Write-Host ("Key ring: not required: release $($selected.Name) does not declare the 'credential-protection' capability " +
        "(a commit before SEC-1 $($script:CgCapabilityCommits['credential-protection'].Substring(0, 7)), or published by an older " +
        'Publish-Release.ps1); DataProtection:KeyRingPath is not checked.')
}
if ($services) { $serviceHubKeyFile = Assert-CgServiceConfig -Paths $paths -WebEnvironment $webEnv -WorkerEnvironment $workerEnv }

# ---- Rollback guard (OPS-2): SEC-1 retention ---------------------------------
# Checked for every start mode (also -WebOnly), before anything else can run.
$retention = Get-CgRetentionSetting -WorkerEnvironment $workerEnv -WorkerDirectory $workerDir
Assert-CgRetentionGuard -ReleaseName $selected.Name -Capabilities $capabilities -Retention $retention
Write-Host ("Rollback guard passed: Retention:Enabled = $($retention.Value) ($($retention.Source)); " +
    "capabilities: $(if ($capabilities.Count -gt 0) { $capabilities -join ', ' } else { 'none' }).")

# ---- Listeners (OPS-2e) ------------------------------------------------------
if ($runtime.Https) {
    Assert-CgHttpsCapability -ReleaseName $selected.Name -Capabilities $capabilities -Runtime $runtime
    Write-Host ("HTTPS: $($runtime.Https.Url) on $($runtime.Https.BindAddress):$($runtime.Https.Port); loopback " +
        "$($runtime.ProbeBase) for the Worker hub and /healthz only.")
    if ($startWeb) { [void](Test-CgHttpsCertificate -Https $runtime.Https) }
    $readyUrl = "$($runtime.ProbeBase)/healthz"
} else {
    Write-Host "HTTP: $($runtime.ProbeBase)/ (this PC only)."
    $readyUrl = if ($services) { "$($runtime.ProbeBase)/healthz" } else { "$($runtime.ProbeBase)/login" }
}

# =============================================================================
# Service mode
# =============================================================================
if ($services) {
    $state = @{}
    foreach ($role in @('Web', 'Worker')) {
        $name = if ($role -eq 'Web') { $services.web } else { $services.worker }
        $service = Get-CgService -Name $name
        if (-not $service) { throw "services.json names service $name, which does not exist. Run Uninstall-Services.ps1, then Install-Services.ps1." }
        $state[$role] = $service
    }
    $targets = @()
    if ($startWeb) { $targets += [pscustomobject]@{ Role = 'Web'; Name = $services.web; CommandLine = (Get-CgServiceCommandLine -Executable $webExe -ConfigFile $webConfig) } }
    if ($startWorker) { $targets += [pscustomobject]@{ Role = 'Worker'; Name = $services.worker; CommandLine = (Get-CgServiceCommandLine -Executable $workerExe -ConfigFile $workerConfig) } }
    foreach ($t in $targets) {
        if ($state[$t.Role].State -ne 'Stopped') { throw "$($t.Role) service $($t.Name) is $($state[$t.Role].State); stop it first (Stop-CampusGuard.ps1)." }
    }
    if ($WorkerOnly -and $state['Web'].State -ne 'Running') { throw "Web service $($services.web) is not running; start it first (Start-CampusGuard.ps1 -WebOnly)." }

    # Console CampusGuard processes must not run beside the services (same database, same port).
    $servicePids = @($state.Values | Where-Object { $_.ProcessId -gt 0 } | ForEach-Object { $_.ProcessId })
    $others = @(Get-CgProcesses -Paths $paths | Where-Object { $servicePids -notcontains $_.ProcessId })
    if ($others.Count -gt 0) {
        $others | Format-Table ProcessId, Name, Path -AutoSize | Out-String | Write-Host
        throw 'CampusGuard processes that are not the services are running. Stop them with the launcher that started them; this script never touches them.'
    }
    if ($startWeb) { foreach ($p in $runtime.Ports) { if (-not (Test-CgPortFree -Port $p)) { throw "Port $p is already in use." } } }

    foreach ($t in $targets) {
        $repoint = $state[$t.Role].PathName -ne $t.CommandLine
        $t | Add-Member -NotePropertyName Repoint -NotePropertyValue $repoint
        Write-Host ("{0,-7}: service {1} ({2}){3}" -f $t.Role, $t.Name, $state[$t.Role].Account,
            $(if ($repoint) { '; its command line will be pointed at this release' } else { '' }))
        Write-Host "         $($t.CommandLine)"
    }
    $hubKeyNote = if (Test-Path -LiteralPath $serviceHubKeyFile) { 'exists' } else { 'the Web creates it on this start' }
    Write-Host "Hub key: $serviceHubKeyFile ($hubKeyNote)"
    if (-not $PSCmdlet.ShouldProcess($selected.Name, "Start service $(($targets | ForEach-Object { $_.Name }) -join ' then ')")) { return }

    $result = [ordered]@{ Release = $selected.Name; Mode = 'service'; WebPid = $null; WorkerPid = $null; Port = $port }
    foreach ($t in $targets) {
        if ($t.Repoint) {
            Set-CgServiceCommandLine -Name $t.Name -CommandLine $t.CommandLine
            Write-CgLauncherLog -Paths $paths -Entry @{ action = 'service-repoint'; service = $t.Name; release = $selected.Name }
            Write-Host "$($t.Role) service now runs release $($selected.Name)."
        }
        $controller = Get-CgServiceController -Name $t.Name
        try {
            $controller.Start()
            try { $controller.WaitForStatus('Running', [TimeSpan]::FromSeconds(60)) }
            catch { throw "$($t.Role) service $($t.Name) did not reach Running within 60 s. See the System event log and the app's log in the Logs folder." }
        } finally {
            $controller.Dispose()
        }
        $servicePid = (Get-CgService -Name $t.Name).ProcessId
        Write-CgLauncherLog -Paths $paths -Entry @{ action = "start-$($t.Role.ToLowerInvariant())-service"; service = $t.Name; release = $selected.Name; pid = $servicePid; config = $ConfigName }

        if ($t.Role -eq 'Web') {
            $result.WebPid = $servicePid
            Write-Host "Web service started (PID $servicePid); waiting for $readyUrl ..."
            $deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
            $ready = $false
            while ((Get-Date) -lt $deadline) {
                if ((Get-CgService -Name $t.Name).State -eq 'Stopped') { throw 'Web service stopped during startup. See the System event log and web-<date>.log in the Logs folder.' }
                try {
                    $r = Invoke-WebRequest -Uri $readyUrl -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0
                    if ($r.StatusCode -eq 200) { $ready = $true; break }
                } catch { }
                Start-Sleep -Seconds 2
            }
            if (-not $ready) { throw "Web did not answer /healthz with 200 within $ReadyTimeoutSeconds s. The service keeps running; inspect, then Stop-CampusGuard.ps1." }
            Write-Host "Web ready: $readyUrl answered 200."
        } else {
            $result.WorkerPid = $servicePid
            Start-Sleep -Seconds 10
            $now = Get-CgService -Name $t.Name
            if ($now.State -ne 'Running') { throw "Worker service is $($now.State) 10 s after its start. See worker-<date>.log in the Logs folder." }
            Write-Host "Worker service started (PID $servicePid) and is still running after 10 s."
        }
    }
    [pscustomobject]$result
    return
}

# =============================================================================
# Console mode
# =============================================================================
$common = [ordered]@{ ASPNETCORE_ENVIRONMENT = 'Production'; DOTNET_ENVIRONMENT = 'Production' }
foreach ($k in $common.Keys) { $webEnv[$k] = $common[$k]; $workerEnv[$k] = $common[$k] }

# ---- Process guards ----------------------------------------------------------
$running = @(Get-CgProcesses -Paths $paths)
$unknown = @($running | Where-Object { -not $_.Managed })
if ($unknown.Count -gt 0) {
    $unknown | Format-Table ProcessId, Name, Path -AutoSize | Out-String | Write-Host
    throw 'CampusGuard processes outside the runtime root are running. Stop them with the launcher that started them; this script never touches them.'
}
$webRunning = @($running | Where-Object { $_.Role -eq 'Web' })
$workerRunning = @($running | Where-Object { $_.Role -eq 'Worker' })
if ($startWeb -and $webRunning.Count -gt 0) { throw "Web is already running (PID $($webRunning.ProcessId -join ', '))." }
if ($startWorker -and $workerRunning.Count -gt 0) { throw "Worker is already running (PID $($workerRunning.ProcessId -join ', '))." }
if ($startWeb) { foreach ($p in $runtime.Ports) { if (-not (Test-CgPortFree -Port $p)) { throw "Port $p is already in use." } } }
if ($WorkerOnly) {
    if ($webRunning.Count -eq 0) { throw 'Web is not running; start it first (Start-CampusGuard.ps1 -WebOnly).' }
    if ($webRunning[0].Release -ne $selected.Name) { Write-Warning "Web runs release $($webRunning[0].Release) but current.txt names $($selected.Name)." }
}

# ---- What-if summary (names only, never values of secrets) ------------------
if ($startWeb) {
    Write-Host "Web    : $webExe --contentRoot $webDir"
    Write-Host "         env: $(($webEnv.Keys | Sort-Object) -join ', '), EventHub__SharedKey=<from $($paths.HubKeyFile)>"
}
if ($startWorker) {
    Write-Host "Worker : $workerExe"
    Write-Host "         env: $(($workerEnv.Keys | Sort-Object) -join ', '), BroadcastSettings__EventHubKey=<from $($paths.HubKeyFile)>"
}
if (-not $PSCmdlet.ShouldProcess($selected.Name, "Start $(if ($startWeb -and $startWorker) { 'Web then Worker' } elseif ($startWeb) { 'Web' } else { 'Worker' })")) {
    if (-not (Test-Path -LiteralPath $paths.HubKeyFile)) { Write-Warning "Hub key file does not exist yet: $($paths.HubKeyFile)" }
    return
}

$hubKey = Read-CgHubKey -Path $paths.HubKeyFile
$result = [ordered]@{ Release = $selected.Name; WebPid = $null; WorkerPid = $null; Port = $port }
try {
    if ($startWeb) {
        $web = Start-CgChild -FilePath $webExe -WorkingDirectory $webDir -Arguments @('--contentRoot', $webDir) `
            -Environment $webEnv -Secrets @{ 'EventHub__SharedKey' = $hubKey }
        $result.WebPid = $web.Id
        Write-CgLauncherLog -Paths $paths -Entry @{ action = 'start-web'; release = $selected.Name; pid = $web.Id; port = $port; config = $ConfigName }
        Write-Host "Web started (PID $($web.Id)); waiting for $readyUrl ..."

        $deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
        $ready = $false
        while ((Get-Date) -lt $deadline) {
            if ($web.HasExited) { throw "Web exited during startup with code $($web.ExitCode). See the Web log in the Logs folder next to the database's Data folder." }
            try {
                $r = Invoke-WebRequest -Uri $readyUrl -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0
                if ($r.StatusCode -eq 200) { $ready = $true; break }
            } catch { }
            Start-Sleep -Seconds 2
        }
        if (-not $ready) { throw "Web did not answer $readyUrl with 200 within $ReadyTimeoutSeconds s. It is still running as PID $($web.Id); inspect, then Stop-CampusGuard.ps1." }
        Write-Host "Web ready: $readyUrl answered 200."
    }

    if ($startWorker) {
        $worker = Start-CgChild -FilePath $workerExe -WorkingDirectory $workerDir -Environment $workerEnv `
            -Secrets @{ 'BroadcastSettings__EventHubKey' = $hubKey }
        $result.WorkerPid = $worker.Id
        Write-CgLauncherLog -Paths $paths -Entry @{ action = 'start-worker'; release = $selected.Name; pid = $worker.Id; config = $ConfigName }
        Start-Sleep -Seconds 10
        if ($worker.HasExited) { throw "Worker exited during startup with code $($worker.ExitCode). See worker-<date>.log in the Logs folder." }
        Write-Host "Worker started (PID $($worker.Id)) and is still running after 10 s."
    }
}
finally {
    Remove-Variable hubKey -ErrorAction SilentlyContinue
}
[pscustomobject]$result
