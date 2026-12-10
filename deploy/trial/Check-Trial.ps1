<#
.SYNOPSIS
  Shows how the CampusGuard trial is doing, in plain words. Changes nothing.

.DESCRIPTION
  TRIAL-1. Prints: whether the dashboard answers, the Web and Worker programs, the
  Worker's heartbeat, cameras online out of the enabled ones, people registered and
  with face photos, today's recognised and unknown sightings (counts only), the PC's
  CPU load and free memory, the free disk space, and the last start problem. The
  database is opened read-only with the release's own SQLite library, in a separate
  PowerShell process, and only counts are read: never a name, a picture or a camera
  address. Works without administrator rights.

.EXAMPLE
  .\Check-Trial.ps1
#>
[CmdletBinding()]
param(
    [string]$TrialRoot,
    # Internal: prints the database counts as JSON (Check-Trial runs itself this way).
    [switch]$QueryDatabase
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

$root = Resolve-CgTrialRoot -TrialRoot $TrialRoot -ScriptRoot $PSScriptRoot
$marker = Read-CgTrialMarker -Root $root
$layout = Get-CgTrialLayout -Root $root
$paths = Get-CgRuntimePaths -RuntimeRoot $root -ConfigName $script:CgTrialConfigName

if ($QueryDatabase) {
    $release = Get-CgCurrentRelease -Paths $paths
    $dll = Get-ChildItem -LiteralPath (Join-Path $release.Directory 'Web') -Filter 'e_sqlite3.dll' -File -Recurse | Select-Object -First 1
    if (-not $dll) { throw "e_sqlite3.dll was not found in release $($release.Name)." }
    Get-CgTrialDatabaseCounts -Database $layout.Database -SqliteDll $dll.FullName | ConvertTo-Json -Compress
    return
}

$port = [int]$marker.port
$now = Get-Date
$attention = New-Object System.Collections.Generic.List[string]
function Write-CgTrialRow { param([string]$Label, [string]$Value) Write-Host ("  {0,-18} {1}" -f ($Label + ':'), $Value) }

Write-Host "CampusGuard trial check - $($now.ToString('yyyy-MM-dd HH:mm')) on $env:COMPUTERNAME"
Write-Host "  Trial folder:      $root"
if (-not (Test-CgElevated)) {
    Write-Warning 'This window is not running as administrator: the programs Start-Trial started may show as NOT running. Use the administrator window.'
}

# ---- Dashboard and programs -------------------------------------------------------
$answering = Test-CgTrialHealthz -Port $port
Write-CgTrialRow 'Dashboard' $(if ($answering) { "answering at http://localhost:$port" } else { "NOT answering at http://localhost:$port" })
$apps = @(Get-CgTrialAppProcesses -Layout $layout)
foreach ($role in @('Web', 'Worker')) {
    $p = @($apps | Where-Object { $_.Role -eq $role }) | Select-Object -First 1
    $label = if ($role -eq 'Web') { 'Dashboard program' } else { 'Recognition' }
    Write-CgTrialRow $label $(if ($p) { "running (PID $($p.ProcessId))" } else { 'NOT running' })
    if (-not $p) { $attention.Add("$label is not running: run .\Stop-Trial.ps1, then .\Start-Trial.ps1.") }
}
if (-not $answering -and $apps.Count -gt 0) { $attention.Add('The dashboard does not answer: wait a minute; if it stays so, run .\Stop-Trial.ps1, then .\Start-Trial.ps1.') }

# ---- Database counts (child process, read-only) ------------------------------------
if (Test-Path -LiteralPath $layout.Database -PathType Leaf) {
    $json = @(& (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath -TrialRoot $root -QueryDatabase)
    $counts = $null
    try { $counts = ($json -join '') | ConvertFrom-Json } catch { }
    if ($counts) {
        if ($counts.workerHeartbeatUtc) {
            $beat = $counts.workerHeartbeatUtc
            $beatUtc = if ($beat -is [DateTime]) { $beat.ToUniversalTime() }
                       else { [DateTime]::Parse([string]$beat, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime() }
            $age = [int]($now.ToUniversalTime() - $beatUtc).TotalSeconds
            $state = if ($age -le 45) { 'OK' } elseif ($age -le 120) { 'late' } else { 'STOPPED' }
            Write-CgTrialRow 'Worker heartbeat' "$age s ago ($state)"
            if ($age -gt 120 -and $apps.Count -gt 0) { $attention.Add('Recognition has not reported for over 2 minutes: run .\Stop-Trial.ps1, then .\Start-Trial.ps1.') }
        } else {
            Write-CgTrialRow 'Worker heartbeat' 'none yet'
        }
        Write-CgTrialRow 'Cameras online' "$($counts.camerasOnline) of $($counts.camerasEnabled) enabled"
        if ($counts.camerasEnabled -eq 0) { $attention.Add('No camera is enabled yet: add one on the dashboard''s Cameras page.') }
        elseif ($counts.camerasOnline -lt $counts.camerasEnabled) { $attention.Add('A camera is offline: see "If a camera is offline" in README-TRIAL.md.') }
        Write-CgTrialRow 'People' "$($counts.people) registered, $($counts.peopleWithFaces) with face photos enrolled"
        Write-CgTrialRow 'Today' "$($counts.recognisedToday) recognised sightings, $($counts.unknownToday) unknown sightings"
    } else {
        Write-CgTrialRow 'Database' 'could not be read (is the trial installed completely?)'
    }
} else {
    Write-CgTrialRow 'Database' 'not created yet'
}

# ---- This PC --------------------------------------------------------------------------
$cpu = [int](Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
$os = Get-CimInstance Win32_OperatingSystem
$freeGb = [Math]::Round($os.FreePhysicalMemory / 1MB, 1)
$totalGb = [Math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
Write-CgTrialRow 'PC CPU load' "$cpu %"
Write-CgTrialRow 'Free memory' "$freeGb GB of $totalGb GB"
if ($cpu -gt 85) { $attention.Add('The CPU is very busy: see "If recognition is slow" in README-TRIAL.md.') }
if ($freeGb -lt 1) { $attention.Add('Less than 1 GB of memory is free: close other programs.') }
$drive = New-Object System.IO.DriveInfo($root.Substring(0, 1))
Write-CgTrialRow "Disk $($drive.Name.Substring(0, 1))" "$(Format-CgTrialSize $drive.AvailableFreeSpace) free"
if ($drive.AvailableFreeSpace -lt 5GB) { $attention.Add('Less than 5 GB of disk space is left.') }

# ---- Last start problem (launcher.log) ----------------------------------------------
if (Test-Path -LiteralPath $paths.LauncherLog) {
    $lastStart = @(Get-Content -LiteralPath $paths.LauncherLog | Where-Object { $_ -match '"action":"start-trial(-failed)?"' }) | Select-Object -Last 1
    if ($lastStart -and $lastStart -match '"action":"start-trial-failed"') {
        $entry = $lastStart | ConvertFrom-Json
        Write-CgTrialRow 'Last start problem' ([string]$entry.reason)
    }
}

Write-Host ''
if ($attention.Count -eq 0) { Write-Host 'Everything looks fine.' -ForegroundColor Green }
else { foreach ($a in $attention) { Write-Host "  ATTENTION: $a" -ForegroundColor Yellow } }
