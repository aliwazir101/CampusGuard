<#
.SYNOPSIS
  Creates the Data Protection key-ring folder shared by Web and Worker, with a restricted ACL.

.DESCRIPTION
  SEC-1. The key ring protects the camera credentials stored in the database
  (Cameras.SourceCredential) and the dashboard's sign-in cookies. The apps write the
  key files themselves on first start (encrypted with DPAPI LocalMachine); this script
  only creates <RuntimeRoot>\keys with inheritance removed and full control for the
  accounts that run the apps plus SYSTEM. With the Windows services (OPS-2),
  Install-Services.ps1 sets the folder's final ACL (Administrators, SYSTEM and both
  service accounts); -Account takes several accounts for a ring created afterwards.
  In Production the apps refuse to start when the folder is missing, so they never
  create it with inherited permissions.
  Re-running on an existing folder only re-applies the ACL. It never deletes or rewrites
  key files: losing them makes every stored camera password unreadable (the cameras then
  show 'Credential unreadable' until the passwords are entered again on /cameras).

.EXAMPLE
  .\deploy\New-KeyRing.ps1
.EXAMPLE
  .\deploy\New-KeyRing.ps1 -Account 'DOMAIN\svc-campusguard'
.EXAMPLE
  .\deploy\New-KeyRing.ps1 -Account 'NT SERVICE\CampusGuardWeb', 'NT SERVICE\CampusGuardWorker'
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    # The Windows account(s) that run the apps (default: the current user).
    [string[]]$Account = @()
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot
$keyDir = $paths.KeysDir
if (@($Account).Count -eq 0) { $Account = @("${env:USERDOMAIN}\${env:USERNAME}") }

$exists = Test-Path -LiteralPath $keyDir -PathType Container
$what = if ($exists) { 'Re-apply the restricted ACL' } else { 'Create the key-ring folder with a restricted ACL' }
if (-not $PSCmdlet.ShouldProcess($keyDir, $what)) { return }

if (-not $exists) { New-Item -ItemType Directory -Path $keyDir | Out-Null }
# Inheritance removed; the app account(s) and SYSTEM only. DPAPI LocalMachine encrypts the key files themselves.
$grants = @($Account | ForEach-Object { "${_}:(OI)(CI)F" }) + @('*S-1-5-18:(OI)(CI)F')
& icacls $keyDir /inheritance:r /grant:r @grants | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls failed for $keyDir (exit $LASTEXITCODE)." }

$keyFiles = @(Get-ChildItem -LiteralPath $keyDir -Filter 'key-*.xml' -File).Count
Write-CgLauncherLog -Paths $paths -Entry @{ action = 'key-ring-folder'; folder = $keyDir; created = (-not $exists); keyFiles = $keyFiles }
Write-Host "key ring folder ready: $keyDir ($keyFiles key file(s))"
