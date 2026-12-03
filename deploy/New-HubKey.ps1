<#
.SYNOPSIS
  Generates a new random EventHub shared key and stores it DPAPI-protected (CurrentUser).

.DESCRIPTION
  32 random bytes from the OS CSPRNG, hex-encoded (64 characters), protected with
  DPAPI for the CURRENT Windows user and written to
  <RuntimeRoot>\secrets\<ConfigName>.hubkey.dpapi. The key is never printed or
  written in plain text. Only the user who ran this script can decrypt it, so the
  same user must run Start-CampusGuard.ps1. Both apps must be restarted to pick up
  a new key. Refuses to overwrite an existing key file unless -Force is given.

.EXAMPLE
  .\deploy\New-HubKey.ps1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName
$file = $paths.HubKeyFile

if ((Test-Path -LiteralPath $file) -and -not $Force) {
    throw "Hub key file already exists: $file. Use -Force to replace it (then restart Web and Worker)."
}
if (-not $PSCmdlet.ShouldProcess($file, 'Write a new DPAPI-protected hub key')) { return }

$dir = Split-Path $file
if (-not (Test-Path -LiteralPath $dir)) {
    New-Item -ItemType Directory -Path $dir | Out-Null
    # Restrict the folder to the current user and SYSTEM (DPAPI already binds the blob to this user).
    & icacls $dir /inheritance:r /grant:r "${env:USERDOMAIN}\${env:USERNAME}:(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' | Out-Null
}

$random = New-Object byte[] 32
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($random) } finally { $rng.Dispose() }
$hex = -join ($random | ForEach-Object { $_.ToString('x2') })
$plain = [System.Text.Encoding]::UTF8.GetBytes($hex)
try {
    $blob = Protect-CgSecret -Plain $plain
    $tmp = "$file.tmp"
    [System.IO.File]::WriteAllBytes($tmp, $blob)
    Move-Item -LiteralPath $tmp -Destination $file -Force
} finally {
    [Array]::Clear($plain, 0, $plain.Length)
    [Array]::Clear($random, 0, $random.Length)
    Remove-Variable hex -ErrorAction SilentlyContinue
}
Write-CgLauncherLog -Paths $paths -Entry @{ action = 'new-hub-key'; file = $file }
Write-Host "written $file"
