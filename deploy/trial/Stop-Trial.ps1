<#
.SYNOPSIS
  Stops the CampusGuard trial gracefully (recognition, then the dashboard).

.DESCRIPTION
  TRIAL-1. A thin wrapper over deploy\Stop-CampusGuard.ps1 -RuntimeRoot <trial folder>:
  each program gets Ctrl+C on its own console and up to -TimeoutSeconds to finish.
  Only the trial's own programs (under <trial folder>\releases) are touched. Ctrl+C
  cannot reach a program started at another elevation level, so run this as
  administrator like Start-Trial.ps1. -Force asks, per program, before ending one
  that did not stop. Afterwards it checks that no trial program is left.

.EXAMPLE
  .\Stop-Trial.ps1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$TrialRoot,
    [int]$TimeoutSeconds = 60,
    [switch]$Force,
    [switch]$Details
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

$root = Resolve-CgTrialRoot -TrialRoot $TrialRoot -ScriptRoot $PSScriptRoot
[void](Read-CgTrialMarker -Root $root)
$layout = Get-CgTrialLayout -Root $root

$running = @(Get-CgTrialAppProcesses -Layout $layout)
if ($running.Count -eq 0) { Write-Host 'CampusGuard is not running.'; return }
if (-not (Test-CgElevated)) {
    Write-Warning 'This window is not running as administrator. Programs started by Start-Trial (as administrator) cannot receive Ctrl+C from here; open PowerShell as administrator and run Stop-Trial.ps1 there.'
}
if (-not $PSCmdlet.ShouldProcess($root, "Stop CampusGuard (PID $(($running | ForEach-Object { $_.ProcessId }) -join ', '))")) { return }

Write-Host 'Stopping CampusGuard (recognition first, then the dashboard). This can take up to a minute...'
$stop = Join-Path $layout.DeployDir 'Stop-CampusGuard.ps1'
$summary = if ($Details) { @(& $stop -RuntimeRoot $root -TimeoutSeconds $TimeoutSeconds -Force:$Force) }
           else { @(& $stop -RuntimeRoot $root -TimeoutSeconds $TimeoutSeconds -Force:$Force 6>$null) }
foreach ($s in $summary) { Write-Host ("  {0,-7} PID {1}: {2}" -f $s.Role, $s.ProcessId, $s.Outcome) }

$left = @(Get-CgTrialAppProcesses -Layout $layout)
if ($left.Count -gt 0) {
    Write-Host "Still running: $(($left | ForEach-Object { "$($_.Role) (PID $($_.ProcessId))" }) -join ', '). Wait a minute and run .\Stop-Trial.ps1 again; if it still runs, use .\Stop-Trial.ps1 -Force." -ForegroundColor Red
    exit 1
}
Remove-Item -LiteralPath $layout.RunState -ErrorAction SilentlyContinue
Write-Host 'CampusGuard is stopped. No trial program is running.' -ForegroundColor Green
