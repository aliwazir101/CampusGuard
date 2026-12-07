<#
.SYNOPSIS
  Checks a certificate already in LocalMachine\My for the dashboard and lets the Web
  service use its private key (OPS-2e): for a certificate KUST IT issues, imported by
  the owner, or to repeat the grant for one New-CampusGuardCertificate.ps1 made.

.DESCRIPTION
  - Refuses a certificate that is missing, has no private key, lacks the Server
    Authentication purpose, or is not valid now. Warns under 30 days to expiry and
    without a Subject Alternative Name, and prints the SAN to compare with
    web.json Https:HostName / BindAddress (the Web warns again at start).
  - Grants Read on the private key file to NT SERVICE\CampusGuardWeb<NameSuffix> (by
    SID) and to each -Account. Existing permissions stay. Never edits a config file.
  - Elevated Windows PowerShell 5.1. -WhatIf prints the check and the plan only.

.EXAMPLE
  .\deploy\Set-CampusGuardCertificate.ps1 -Thumbprint <40 hex digits> -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Thumbprint,
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$NameSuffix = '',
    [string[]]$Account = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot
$names = Get-CgServiceNames -NameSuffix $NameSuffix

$normalized = ConvertTo-CgThumbprint -Value $Thumbprint
if (-not $normalized) { throw '-Thumbprint must be the certificate''s 40-character SHA-1 thumbprint.' }
$certificate = Get-CgStoreCertificate -Thumbprint $normalized -StoreLocation LocalMachine -StoreName My
if (-not $certificate) { throw "Certificate $normalized not found in LocalMachine\My. Import it there first (with its private key)." }

$report = Get-CgCertificateReport -Certificate $certificate
Write-Host "Certificate: $($certificate.Subject), thumbprint $normalized"
Write-Host "Validity   : $($certificate.NotBefore.ToString('yyyy-MM-dd')) to $($certificate.NotAfter.ToString('yyyy-MM-dd'))"
Write-Host "SAN        : $($report.San)"
if ($report.Errors.Count -gt 0) { throw "Refusing: certificate $normalized cannot serve the dashboard: $($report.Errors -join '; ')." }
foreach ($w in $report.Warnings) { Write-Warning "Certificate ${normalized}: $w." }

$grantees = New-Object System.Collections.Generic.List[object]
$grantees.Add([pscustomobject]@{ Name = (Get-CgServiceAccount -ServiceName $names.Web); Sid = (Get-CgServiceSid -ServiceName $names.Web) })
foreach ($a in $Account) { $grantees.Add([pscustomobject]@{ Name = $a; Sid = (ConvertTo-CgSid -Account $a) }) }
foreach ($g in $grantees) { Write-Host "Key read   : $($g.Name) ($($g.Sid))" }
if (-not $PSCmdlet.ShouldProcess("certificate $normalized", 'Grant Read on the private key')) { return }
if (-not (Test-CgElevated)) { throw 'Set-CampusGuardCertificate.ps1 must run in an elevated PowerShell (Run as administrator).' }

$keyFile = Get-CgCertificateKeyFile -Certificate $certificate
if (-not $keyFile) { throw "The private key file of certificate $normalized was not found (an unsupported key provider, or a hardware key). Grant the Web service access with the provider's own tools." }
Grant-CgCertificateKeyRead -KeyFile $keyFile -Sid @($grantees | ForEach-Object { $_.Sid })
Write-Host "Private key: Read granted to $(@($grantees | ForEach-Object { $_.Name }) -join ', ')."
Write-CgLauncherLog -Paths $paths -Entry @{
    action = 'set-certificate'; thumbprint = $normalized; subject = $certificate.Subject; san = $report.San
    notAfter = $certificate.NotAfter.ToString('yyyy-MM-dd'); keyRead = @($grantees | ForEach-Object { $_.Name })
}
Write-Host "Next: web.json Https:CertificateThumbprint = $normalized; then Stop-CampusGuard.ps1 and Start-CampusGuard.ps1."
