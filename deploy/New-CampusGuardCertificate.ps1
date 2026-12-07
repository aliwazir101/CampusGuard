<#
.SYNOPSIS
  Creates the dashboard's self-signed HTTPS certificate in LocalMachine\My (OPS-2e, D14).

.DESCRIPTION
  - A leaf certificate (CA=false): RSA 2048 with a NON-EXPORTABLE private key (Microsoft
    Software Key Storage Provider), SHA-256, the Server Authentication purpose only,
    valid for -Years (default 2). Subject Alternative Name = every -DnsName and
    -IpAddress; the first of them is the subject CN. No certificate authority is
    created: a CA key on this PC could impersonate any site to the control-room PCs.
  - Exports only the PUBLIC certificate to <RuntimeRoot>\certs\<name>-<thumbprint>.cer,
    for the control-room PCs (Trusted Root, see docs/DEPLOYMENT.md, HTTPS).
  - Grants Read on the private key to the Web service account
    (NT SERVICE\CampusGuardWeb<NameSuffix>, by SID, so the service need not exist yet)
    and to each -Account (for example the operator, for a console start).
  - Prints the thumbprint for web.json Https:CertificateThumbprint. Never edits a
    config file, the firewall or the network profile.
  - Elevated Windows PowerShell 5.1. -WhatIf prints the plan and changes nothing.
  The host name and address are parameters: the real certificate is made in the
  deployment window, once KUST IT has given the name or the DHCP reservation.

.EXAMPLE
  .\deploy\New-CampusGuardCertificate.ps1 -DnsName campusguard.example.edu -IpAddress 192.0.2.10 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # The name(s) operators type in the browser.
    [string[]]$DnsName = @(),
    # The dashboard PC's LAN address(es) (web.json Https:BindAddress).
    [string[]]$IpAddress = @(),
    [ValidateRange(1, 5)][int]$Years = 2,
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    # Scratch runs only (for example -OPS2S): the Web service whose account may read the key.
    [string]$NameSuffix = '',
    # More Windows accounts that may use the key (console mode runs the Web as the operator).
    [string[]]$Account = @()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot
$names = Get-CgServiceNames -NameSuffix $NameSuffix

# ---- Names -------------------------------------------------------------------
$DnsName = @($DnsName | Where-Object { $_ } | ForEach-Object { $_.Trim() })
$IpAddress = @($IpAddress | Where-Object { $_ } | ForEach-Object { $_.Trim() })
if ($DnsName.Count -eq 0 -and $IpAddress.Count -eq 0) {
    throw 'Give at least one -DnsName or -IpAddress: the name or address operators type (docs/DEPLOYMENT.md, HTTPS).'
}
foreach ($n in $DnsName) {
    if ([string][System.Uri]::CheckHostName($n) -ne 'Dns' -or $n.Contains('*')) { throw "-DnsName '$n' is not a host name (no wildcards)." }
}
$addressList = New-Object System.Collections.Generic.List[string]
foreach ($a in $IpAddress) {
    $parsed = $null
    if (-not [System.Net.IPAddress]::TryParse($a, [ref]$parsed)) { throw "-IpAddress '$a' is not an IP address." }
    if ($parsed.Equals([System.Net.IPAddress]::Any) -or $parsed.Equals([System.Net.IPAddress]::IPv6Any)) { throw "-IpAddress '$a' is not one address." }
    $addressList.Add($parsed.ToString())
}
$addresses = $addressList.ToArray()
$commonName = if ($DnsName.Count -gt 0) { $DnsName[0] } else { $addresses[0] }
$sanText = (@($DnsName | ForEach-Object { "DNS=$_" }) + @($addresses | ForEach-Object { "IPAddress=$_" })) -join '&'
$notAfter = (Get-Date).AddYears($Years)

# ---- Who may use the key -------------------------------------------------------
$grantees = New-Object System.Collections.Generic.List[object]
$grantees.Add([pscustomobject]@{ Name = (Get-CgServiceAccount -ServiceName $names.Web); Sid = (Get-CgServiceSid -ServiceName $names.Web) })
foreach ($a in $Account) { $grantees.Add([pscustomobject]@{ Name = $a; Sid = (ConvertTo-CgSid -Account $a) }) }   # an unknown account fails now

# ---- Plan --------------------------------------------------------------------
Write-Host "Certificate: CN=$commonName; SAN $($sanText -replace '&', ', '); Server Authentication only; CA=false"
Write-Host 'Key        : RSA 2048, not exportable (Microsoft Software Key Storage Provider); SHA-256'
Write-Host "Validity   : from now until $($notAfter.ToString('yyyy-MM-dd')) ($Years years)"
Write-Host 'Store      : Cert:\LocalMachine\My'
Write-Host "Public file: $($paths.CertsDir)\$($commonName -replace '[^A-Za-z0-9.-]', '_')-<thumbprint>.cer (public certificate only)"
foreach ($g in $grantees) { Write-Host "Key read   : $($g.Name) ($($g.Sid))" }
if (-not $PSCmdlet.ShouldProcess('Cert:\LocalMachine\My', "Create the CampusGuard HTTPS certificate for $commonName")) { return }
if (-not (Test-CgElevated)) { throw 'New-CampusGuardCertificate.ps1 must run in an elevated PowerShell (Run as administrator).' }

# ---- Create ------------------------------------------------------------------
$certificate = New-SelfSignedCertificate -Type Custom -CertStoreLocation 'Cert:\LocalMachine\My' `
    -Subject "CN=$commonName" -FriendlyName "CampusGuard dashboard ($commonName)" `
    -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable `
    -KeyUsage DigitalSignature, KeyEncipherment -Provider 'Microsoft Software Key Storage Provider' `
    -NotAfter $notAfter `
    -TextExtension @("2.5.29.17={text}$sanText", "2.5.29.37={text}$($script:CgServerAuthOid)", '2.5.29.19={critical}{text}ca=0')
$thumbprint = $certificate.Thumbprint
Write-Host "Created certificate $thumbprint in LocalMachine\My."

$report = Get-CgCertificateReport -Certificate $certificate
if ($report.Errors.Count -gt 0) { throw "The new certificate $thumbprint is not usable: $($report.Errors -join '; '). Remove it from LocalMachine\My." }

$keyFile = Get-CgCertificateKeyFile -Certificate $certificate
if (-not $keyFile) { throw "The private key file of certificate $thumbprint was not found; grant Read with Set-CampusGuardCertificate.ps1 after checking the key provider." }
Grant-CgCertificateKeyRead -KeyFile $keyFile -Sid @($grantees | ForEach-Object { $_.Sid })
Write-Host "Private key: Read granted to $(@($grantees | ForEach-Object { $_.Name }) -join ', ')."

New-Item -ItemType Directory -Force -Path $paths.CertsDir | Out-Null
$cerFile = Join-Path $paths.CertsDir "$($commonName -replace '[^A-Za-z0-9.-]', '_')-$thumbprint.cer"
[System.IO.File]::WriteAllBytes($cerFile, $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
Write-Host "Public certificate: $cerFile (copy it to the control-room PCs; it holds no private key)."

Write-CgLauncherLog -Paths $paths -Entry @{
    action = 'new-certificate'; thumbprint = $thumbprint; subject = $certificate.Subject; san = $report.San
    notAfter = $certificate.NotAfter.ToString('yyyy-MM-dd'); cer = $cerFile; keyRead = @($grantees | ForEach-Object { $_.Name })
}
Write-Host ''
Write-Host 'Next (docs/DEPLOYMENT.md, HTTPS): in config\<name>\web.json set the Https section:'
Write-Host "  Enabled = true, HostName = $commonName, BindAddress = <this PC's LAN address>, CertificateThumbprint = $thumbprint"
[pscustomobject]@{ Thumbprint = $thumbprint; Subject = $certificate.Subject; NotAfter = $certificate.NotAfter; CerFile = $cerFile }
