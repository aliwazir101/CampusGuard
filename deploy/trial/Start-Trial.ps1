<#
.SYNOPSIS
  Starts the CampusGuard trial (dashboard, then recognition) from the trial folder.

.DESCRIPTION
  TRIAL-1. A thin wrapper over deploy\Start-CampusGuard.ps1 -RuntimeRoot <trial folder>
  -ConfigName trial (console mode). Before it starts anything it checks that the
  release declares the trial capabilities, that every configured path is inside the
  trial folder and that no junction or symbolic link is inside it. The apps get TEMP
  and TMP inside the trial folder. The apps refuse to start on their own when a path
  is outside the folder (PathGuard); in console mode that refusal is invisible, so
  this script waits up to about 60 s for the dashboard's /healthz to answer and for
  both programs to keep running, and prints one plain line if they do not.
  Run it as administrator, in the same window as Stop-Trial.ps1.

.EXAMPLE
  .\Start-Trial.ps1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$TrialRoot,
    [int]$WaitSeconds = 60,
    [switch]$Details
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

$root = Resolve-CgTrialRoot -TrialRoot $TrialRoot -ScriptRoot $PSScriptRoot
$marker = Read-CgTrialMarker -Root $root
$layout = Get-CgTrialLayout -Root $root
$paths = Get-CgRuntimePaths -RuntimeRoot $root -ConfigName $script:CgTrialConfigName
$port = [int]$marker.port
$failureLine = 'CampusGuard did not start properly. Run .\Check-Trial.ps1 to see what is running, then .\Stop-Trial.ps1 and .\Start-Trial.ps1 again.'

function Stop-CgTrialStart {
    # Records the reason (launcher.log, shown by Check-Trial) and prints the one line.
    param([string]$Reason)
    Write-CgLauncherLog -Paths $paths -Entry @{ action = 'start-trial-failed'; reason = $Reason }
    Write-Host $failureLine -ForegroundColor Red
    exit 1
}

if ($marker.state -ne 'installed') { throw "The trial in $root is not fully installed (state '$($marker.state)'). Remove it with Remove-Trial.ps1 and install again." }
Assert-CgTrialElevated -What 'Start-Trial'

# ---- Pre-checks: capabilities, paths, junctions ----------------------------------
$release = Get-CgCurrentRelease -Paths $paths
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $release.Directory
$missing = @($script:CgTrialRequiredCapabilities | Where-Object { $capabilities -notcontains $_ })
if ($missing.Count -gt 0) { throw "Release $($release.Name) lacks the trial capabilities: $($missing -join ', ')." }
$webEnv = Read-CgConfig -Path (Join-Path $layout.ConfigDir 'web.json')
$workerEnv = Read-CgConfig -Path (Join-Path $layout.ConfigDir 'worker.json')
$problems = @(Test-CgTrialPaths -Root $root -WebEnvironment $webEnv -WorkerEnvironment $workerEnv)
$links = @(Find-CgTrialReparsePoints -Root $root)
if ($links.Count -gt 0) { $problems += "Junctions or symbolic links inside the trial folder: $($links -join ', ')" }
if ($problems.Count -gt 0) {
    foreach ($p in $problems) { Write-Host "  PROBLEM: $p" -ForegroundColor Red }
    throw 'Refusing to start: the trial settings point outside the trial folder.'
}

$running = @(Get-CgTrialAppProcesses -Layout $layout)
if ($running.Count -ge 2) {
    Write-Host "CampusGuard is already running (PID $(($running | ForEach-Object { $_.ProcessId }) -join ', ')). Dashboard: http://localhost:$port"
    return
}
if ($running.Count -eq 1) { throw "Only the $($running[0].Role) is running (PID $($running[0].ProcessId)). Run .\Stop-Trial.ps1 first, then .\Start-Trial.ps1." }

if (-not $PSCmdlet.ShouldProcess($root, "Start the CampusGuard trial (release $($release.Name), port $port)")) { return }

Write-Host "Starting CampusGuard (release $($release.Name)). This takes up to a minute..."
Write-CgTrialJson -Path $layout.RunState -Value ([ordered]@{ startedUtc = (Get-Date).ToUniversalTime().ToString('o'); elevated = (Test-CgElevated); user = [Environment]::UserName })
try {
    Invoke-CgTrialChild -Layout $layout -Action {
        $start = Join-Path $layout.DeployDir 'Start-CampusGuard.ps1'
        if ($Details) { & $start -RuntimeRoot $root -ConfigName $script:CgTrialConfigName | Out-Null }
        else { & $start -RuntimeRoot $root -ConfigName $script:CgTrialConfigName 6>$null | Out-Null }
    }
} catch {
    Stop-CgTrialStart -Reason $_.Exception.Message
}

# ---- The apps' own refusals are invisible in console mode: wait for them ---------
$deadline = (Get-Date).AddSeconds($WaitSeconds)
$healthy = $false
while ((Get-Date) -lt $deadline) {
    $apps = @(Get-CgTrialAppProcesses -Layout $layout)
    $roles = @($apps | ForEach-Object { $_.Role })
    if ($roles -notcontains 'Web' -or $roles -notcontains 'Worker') {
        Stop-CgTrialStart -Reason "After the start only these programs were running: $(if ($roles.Count) { $roles -join ', ' } else { 'none' })."
    }
    if (Test-CgTrialHealthz -Port $port) { $healthy = $true; break }
    Start-Sleep -Seconds 2
}
if (-not $healthy) { Stop-CgTrialStart -Reason "/healthz did not answer within $WaitSeconds s." }

Write-CgLauncherLog -Paths $paths -Entry @{ action = 'start-trial'; release = $release.Name; port = $port }
Write-Host ''
Write-Host 'CampusGuard is running.' -ForegroundColor Green
Write-Host "  Dashboard: http://localhost:$port  (open it in Microsoft Edge InPrivate: Ctrl+Shift+N)"
if (Test-Path -LiteralPath $layout.AdminFile -PathType Leaf) {
    Write-Host '  First sign-in: user name admin; the one-time password is in'
    Write-Host "    notepad '$($layout.AdminFile)'"
    Write-Host '    (the file is deleted after you choose your own password)'
}
Write-Host '  Keep this administrator window open (minimising is fine) for Check-Trial and Stop-Trial.'
Write-Host '  Check: .\Check-Trial.ps1     Stop: .\Stop-Trial.ps1'
