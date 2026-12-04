<#
.SYNOPSIS
  Starts CampusGuard Web, then VisionWorker, from the release named in current.txt.

.DESCRIPTION
  - Release: <RuntimeRoot>\current.txt names a folder under <RuntimeRoot>\releases;
    every file is verified against its RELEASE.json before anything starts.
  - Config: non-secret settings from <RuntimeRoot>\config\<ConfigName>\web.json and
    worker.json, flattened into the CHILD process environment (Section__Key).
  - Environment: ASPNETCORE_ENVIRONMENT / DOTNET_ENVIRONMENT = Production, set in
    the child only. Machine and user environment variables are never touched.
  - Hub key: decrypted from <RuntimeRoot>\secrets\<ConfigName>.hubkey.dpapi (DPAPI,
    CurrentUser) straight into the child environments. Never printed or written.
  - Order: Web first; it must answer GET /login with 200 before the Worker starts.
  - Refuses to start when any CampusGuard process it does not manage is running,
    when the role is already running, when the Web port is taken, or when the
    configured database file / enrollment folder does not exist (so a typo can
    never create a fresh empty database), or when DataProtection:KeyRingPath is
    missing, differs between web.json and worker.json, or names a folder that does
    not exist (create it with New-KeyRing.ps1; SEC-1).
  - Rollback guard (OPS-2): refuses any start while Retention:Enabled is true
    (runtime worker.json, else the release's own appsettings) and the release's
    RELEASE.json lacks the 'retention-dry-run' capability: such a release predates
    the SEC-1 retention commit, ignores Retention:DryRun and would really delete.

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

# ---- Config ----------------------------------------------------------------
$webEnv = Read-CgConfig -Path (Join-Path $paths.ConfigDir 'web.json')
$workerEnv = Read-CgConfig -Path (Join-Path $paths.ConfigDir 'worker.json')

foreach ($envSet in @(@{ Name = 'web.json'; Env = $webEnv }, @{ Name = 'worker.json'; Env = $workerEnv })) {
    $db = $envSet.Env['RecognitionSettings__DatabasePath']
    $enroll = $envSet.Env['RecognitionSettings__EnrollPath']
    if (-not $db) { throw "$($envSet.Name) must set RecognitionSettings:DatabasePath." }
    if (-not (Test-Path -LiteralPath $db -PathType Leaf)) { throw "$($envSet.Name): database file not found: $db (refusing to create a new one)." }
    if ($enroll -and -not (Test-Path -LiteralPath $enroll -PathType Container)) { throw "$($envSet.Name): enrollment folder not found: $enroll" }
}
if ($webEnv['Dashboard__DatabasePath'] -and $webEnv['Dashboard__DatabasePath'] -ine $webEnv['RecognitionSettings__DatabasePath']) {
    throw 'web.json: Dashboard:DatabasePath and RecognitionSettings:DatabasePath must name the same file.'
}
if ($webEnv['RecognitionSettings__DatabasePath'] -ine $workerEnv['RecognitionSettings__DatabasePath']) {
    throw 'web.json and worker.json must point at the SAME database file.'
}
# SEC-1: one key ring for both apps; it must exist (the apps never create it in Production).
$keyRing = $webEnv['DataProtection__KeyRingPath']
if (-not $keyRing) { throw 'web.json must set DataProtection:KeyRingPath (the shared key ring, see docs/DEPLOYMENT.md).' }
if ($keyRing -ine $workerEnv['DataProtection__KeyRingPath']) { throw 'web.json and worker.json must use the SAME DataProtection:KeyRingPath.' }
if (-not (Test-Path -LiteralPath $keyRing -PathType Container)) { throw "Key ring folder not found: $keyRing. Create it with deploy\New-KeyRing.ps1." }

# ---- Rollback guard (OPS-2): SEC-1 retention ---------------------------------
# Checked for every start mode (also -WebOnly), before anything else can run.
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $selected.Directory
$retention = Get-CgRetentionSetting -WorkerEnvironment $workerEnv -WorkerDirectory $workerDir
Assert-CgRetentionGuard -ReleaseName $selected.Name -Capabilities $capabilities -Retention $retention
Write-Host ("Rollback guard passed: Retention:Enabled = $($retention.Value) ($($retention.Source)); " +
    "capabilities: $(if ($capabilities.Count -gt 0) { $capabilities -join ', ' } else { 'none' }).")

$urls = $webEnv['Urls']
if (-not $urls -or $urls -notmatch '^http://(localhost|127\.0\.0\.1|\+|\*|0\.0\.0\.0):(?<port>\d+)/?$') {
    throw "web.json must set Urls to a single http://host:port (found '$urls')."
}
$port = [int]$Matches['port']
$hubUrl = $workerEnv['BroadcastSettings__EventHubUrl']
if ($hubUrl -and $hubUrl -notmatch ":$port/eventHub$") { throw "worker.json EventHubUrl ($hubUrl) does not point at the Web port $port." }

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
if ($startWeb -and -not (Test-CgPortFree -Port $port)) { throw "Port $port is already in use." }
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
        Write-Host "Web started (PID $($web.Id)); waiting for http://localhost:$port/login ..."

        $deadline = (Get-Date).AddSeconds($ReadyTimeoutSeconds)
        $ready = $false
        while ((Get-Date) -lt $deadline) {
            if ($web.HasExited) { throw "Web exited during startup with code $($web.ExitCode). See the Web log in the Logs folder next to the database's Data folder." }
            try {
                $r = Invoke-WebRequest -Uri "http://localhost:$port/login" -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0
                if ($r.StatusCode -eq 200) { $ready = $true; break }
            } catch { }
            Start-Sleep -Seconds 2
        }
        if (-not $ready) { throw "Web did not answer /login with 200 within $ReadyTimeoutSeconds s. It is still running as PID $($web.Id); inspect, then Stop-CampusGuard.ps1." }
        Write-Host "Web ready: http://localhost:$port/login answered 200."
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
