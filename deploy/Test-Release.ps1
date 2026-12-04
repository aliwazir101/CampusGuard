<#
.SYNOPSIS
  Verifies a published release against its RELEASE.json (every file's SHA-256, no extra files).

.EXAMPLE
  .\deploy\Test-Release.ps1                       # the release named in current.txt
  .\deploy\Test-Release.ps1 -Release 20261203-1430-17b0ae9
#>
[CmdletBinding()]
param(
    [string]$Release,
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot
$dir = if ($Release) { Join-Path $paths.Releases $Release } else { (Get-CgCurrentRelease -Paths $paths).Directory }
$result = Test-CgRelease -ReleaseDirectory $dir
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $dir
Write-Host "Capabilities: $(if ($capabilities.Count -gt 0) { $capabilities -join ', ' } else { 'none (published before OPS-2)' })"
if ($result.Ok) { Write-Host "OK: $dir - $($result.Files) files match RELEASE.json (commit $($result.Commit))." }
else { Write-Host "FAILED: $dir"; $result.Problems | ForEach-Object { Write-Host "  $_" } }
$result
