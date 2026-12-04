<#
.SYNOPSIS
  Stops and removes the CampusGuard Windows services recorded in <RuntimeRoot>\services.json.

.DESCRIPTION
  OPS-2. Stops the Worker, then the Web, through the service manager (graceful
  shutdown) and waits up to -TimeoutSeconds each. It never kills a process: when a
  service does not stop in time, nothing is deleted. Then it deletes both services,
  the Event Log source if Install-Services.ps1 created it, and services.json, so
  Start-CampusGuard.ps1 starts in console mode again (the rollback path to a release
  without the 'service-host' capability).

  Left in place: the data, the key ring, the secrets (including the service hub key
  file) and the folder permissions. The permissions still name the removed service
  accounts, which is harmless; Install-Services.ps1 sets them again.

.EXAMPLE
  .\deploy\Uninstall-Services.ps1 -WhatIf
  .\deploy\Uninstall-Services.ps1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot
$services = Read-CgServicesFile -Paths $paths
if (-not $services) {
    Write-Host "No services are installed for $($paths.Root) ($($paths.ServicesFile) does not exist)."
    return
}

# Worker first: it publishes to the Web.
$present = @(foreach ($name in @($services.worker, $services.web)) {
    [pscustomobject]@{ Name = $name; Service = (Get-CgService -Name $name) }
})
foreach ($p in $present) {
    if ($p.Service) { Write-Host "Service $($p.Name): $($p.Service.State); $($p.Service.PathName)" }
    else { Write-Host "Service $($p.Name): not installed" }
}
$sourceNote = if ($services.eventSourceCreated) { 'created by Install-Services.ps1; will be removed' } else { 'existed before; left in place' }
Write-Host "Event Log source $($services.eventSource): $sourceNote"

if (-not $PSCmdlet.ShouldProcess($paths.Root, "Stop and delete services $($services.worker) and $($services.web)")) { return }
if (-not (Test-CgElevated)) { throw 'Uninstall-Services.ps1 must run in an elevated PowerShell (Run as administrator).' }

$installed = @($present | Where-Object { $_.Service })
foreach ($p in $installed) {
    $outcome = Stop-CgServiceGracefully -Name $p.Name -TimeoutSeconds $TimeoutSeconds
    Write-CgLauncherLog -Paths $paths -Entry @{ action = 'stop-service'; service = $p.Name; outcome = $outcome; by = 'uninstall' }
    Write-Host "$($p.Name): $outcome"
    if ($outcome -eq 'STILL STOPPING') {
        throw "$($p.Name) did not stop within $TimeoutSeconds s. Nothing was deleted and nothing was killed; investigate, then run Uninstall-Services.ps1 again."
    }
}
foreach ($p in $installed) {
    Remove-CgService -Name $p.Name
    Write-Host "Deleted service $($p.Name)."
}
if ($services.eventSourceCreated -and [System.Diagnostics.EventLog]::SourceExists($services.eventSource)) {
    [System.Diagnostics.EventLog]::DeleteEventSource($services.eventSource)
    Write-Host "Removed Event Log source $($services.eventSource)."
}
Remove-Item -LiteralPath $paths.ServicesFile -Force
Write-CgLauncherLog -Paths $paths -Entry @{ action = 'uninstall-services'; web = $services.web; worker = $services.worker }
Write-Host ('Uninstalled. Left in place: data, key ring, secrets (including the service hub key file) and the folder permissions. ' +
    'Start-CampusGuard.ps1 now starts in console mode.')
