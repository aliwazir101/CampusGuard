<#
.SYNOPSIS
  Gracefully stops the CampusGuard Worker, then the Web.

.DESCRIPTION
  Only processes whose EXECUTABLE PATH is CampusGuard.VisionWorker.exe or
  CampusGuard.Web.exe under <RuntimeRoot>\releases are touched. Any other
  CampusGuard process is reported and left alone.

  Each target receives a console Ctrl+C on its own private console (the host's
  normal shutdown path: in-flight work drains, logs flush). The script waits up
  to -TimeoutSeconds per process. It never force-kills on its own: with -Force it
  ASKS for confirmation per process before terminating, and refuses in a
  non-interactive session.

.EXAMPLE
  .\deploy\Stop-CampusGuard.ps1 -WhatIf
  .\deploy\Stop-CampusGuard.ps1
  .\deploy\Stop-CampusGuard.ps1 -Role Worker
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [ValidateSet('All', 'Web', 'Worker')][string]$Role = 'All',
    [int]$TimeoutSeconds = 60,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot

$all = @(Get-CgProcesses -Paths $paths)
foreach ($u in @($all | Where-Object { -not $_.Managed })) {
    Write-Warning "Not touching unmanaged CampusGuard process PID $($u.ProcessId) ($($u.Path))."
}

$order = if ($Role -eq 'All') { @('Worker', 'Web') } else { @($Role) }
$targets = foreach ($r in $order) { $all | Where-Object { $_.Managed -and $_.Role -eq $r } }
$targets = @($targets)
if ($targets.Count -eq 0) { Write-Host "No managed CampusGuard $Role process is running."; return }

$helper = Join-Path $PSScriptRoot 'Send-CtrlC.ps1'
$powershell = Join-Path $PSHOME 'powershell.exe'
$summary = @()

foreach ($t in $targets) {
    if (-not $PSCmdlet.ShouldProcess("PID $($t.ProcessId) $($t.Role) ($($t.Path))", 'Send Ctrl+C and wait for graceful exit')) { continue }

    # Re-identify right before acting: the PID must still be the same managed exe.
    $now = Get-CimInstance Win32_Process -Filter "ProcessId=$($t.ProcessId)"
    if (-not $now -or $now.ExecutablePath -ne $t.Path) { Write-Warning "PID $($t.ProcessId) changed or exited; skipping."; continue }

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $powershell
    $psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$helper`" -ProcessId $($t.ProcessId)"
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $sender = [System.Diagnostics.Process]::Start($psi)
    $sender.WaitForExit(15000) | Out-Null
    $code = if ($sender.HasExited) { $sender.ExitCode } else { -1 }
    if ($code -ne 0) { Write-Warning "Ctrl+C could not be delivered to PID $($t.ProcessId) (helper exit $code)." }
    else { Write-Host "Ctrl+C sent to $($t.Role) PID $($t.ProcessId); waiting up to $TimeoutSeconds s ..." }

    $exited = $false
    try {
        $p = Get-Process -Id $t.ProcessId -ErrorAction Stop
        $exited = $p.WaitForExit($TimeoutSeconds * 1000)
    } catch { $exited = $true }

    $outcome = if ($exited) { 'stopped gracefully' } else { 'STILL RUNNING' }
    if (-not $exited -and $Force) {
        if (-not [Environment]::UserInteractive -or $Host.Name -ne 'ConsoleHost') {
            Write-Warning 'Refusing to force-kill from a non-interactive session.'
        } elseif ($PSCmdlet.ShouldContinue("PID $($t.ProcessId) ($($t.Role)) did not exit after Ctrl+C. Terminate it now (unsaved work is lost)?", 'Force stop')) {
            Stop-Process -Id $t.ProcessId -Force
            $outcome = 'FORCE-KILLED (confirmed by operator)'
        }
    }
    Write-CgLauncherLog -Paths $paths -Entry @{ action = 'stop'; role = $t.Role; pid = $t.ProcessId; release = $t.Release; outcome = $outcome }
    Write-Host "$($t.Role) PID $($t.ProcessId): $outcome"
    $summary += [pscustomobject]@{ Role = $t.Role; ProcessId = $t.ProcessId; Outcome = $outcome }
}
if (@($summary | Where-Object { $_.Outcome -eq 'STILL RUNNING' }).Count -gt 0) {
    Write-Warning 'At least one process did not exit. It was NOT killed. Investigate, or re-run with -Force from an interactive console to be asked.'
}
$summary
