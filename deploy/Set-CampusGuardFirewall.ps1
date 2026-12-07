<#
.SYNOPSIS
  Opens the dashboard's HTTPS port to the LAN with ONE inbound firewall rule (OPS-2e, D16),
  or removes it (-Remove).

.DESCRIPTION
  - One rule: inbound TCP to -Port (default: web.json Https:Port), Allow, profiles
    Domain and Private ONLY (never Public), from -RemoteAddress (default LocalSubnet;
    give the control-room PCs' addresses when they are known). Running it again
    replaces the rule.
  - Service mode (services.json exists): the rule admits only the Web service named
    there. Console mode: a rule cannot name the Web program (every release has its
    own folder), so it covers the port only; run the script again after
    Install-Services.ps1 to limit it to the service.
  - Never opens the loopback port (web.json Https:LoopbackHttpPort): the Worker reaches
    it on 127.0.0.1, which needs no rule.
  - Never changes the network profile. A network that is Public gets a warning: the
    rule does not apply there until the network is switched to Private, a manual
    deployment-window step (docs/DEPLOYMENT.md, HTTPS).
  - Elevated Windows PowerShell 5.1. -WhatIf prints the rule and changes nothing.

.EXAMPLE
  .\deploy\Set-CampusGuardFirewall.ps1 -WhatIf
  .\deploy\Set-CampusGuardFirewall.ps1 -RemoteAddress 192.0.2.21, 192.0.2.22
  .\deploy\Set-CampusGuardFirewall.ps1 -Remove
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [int]$Port = 0,
    [string[]]$RemoteAddress = @('LocalSubnet'),
    [switch]$Remove,
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    # Scratch runs only (for example -OPS2S): appended to the rule name.
    [string]$NameSuffix = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
& {
    # The firewall cmdlets must answer under -WhatIf too (module auto-import honours it).
    $WhatIfPreference = $false
    Import-Module NetSecurity -ErrorAction Stop
    Import-Module NetConnection -ErrorAction SilentlyContinue
}
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName
$services = Read-CgServicesFile -Paths $paths
$webService = if ($services) { [string]$services.web } else { $null }
$who = if ($webService) { $webService } else { 'any program' }
$ruleName = "CampusGuard-Dashboard-HTTPS$NameSuffix"
$existing = & { $WhatIfPreference = $false; Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue }

if ($Remove) {
    if (-not $existing) { Write-Host "No firewall rule ${ruleName}: nothing to remove."; return }
    Write-Host "Rule $ruleName ($($existing.DisplayName)) will be removed."
    if (-not $PSCmdlet.ShouldProcess($ruleName, 'Remove the firewall rule')) { return }
    if (-not (Test-CgElevated)) { throw 'Set-CampusGuardFirewall.ps1 must run in an elevated PowerShell (Run as administrator).' }
    Remove-NetFirewallRule -Name $ruleName
    Write-CgLauncherLog -Paths $paths -Entry @{ action = 'firewall-remove'; rule = $ruleName }
    Write-Host "Removed firewall rule $ruleName."
    return
}

# ---- Port --------------------------------------------------------------------
$loopback = 5193
$webConfig = Join-Path $paths.ConfigDir 'web.json'
if (Test-Path -LiteralPath $webConfig) {
    $webEnv = Read-CgConfig -Path $webConfig
    if ([string]$webEnv['Https__Enabled'] -ieq 'true') {
        $https = Get-CgHttpsSettings -WebEnvironment $webEnv
        $loopback = $https.LoopbackHttpPort
        if ($Port -eq 0) { $Port = $https.Port }
        elseif ($Port -ne $https.Port) { Write-Warning "-Port $Port differs from web.json Https:Port $($https.Port)." }
    } elseif ($webEnv['Https__LoopbackHttpPort']) {
        $loopback = [int]$webEnv['Https__LoopbackHttpPort']
    }
}
if ($Port -lt 1 -or $Port -gt 65535) { throw 'Give -Port (web.json does not enable the Https section).' }
if ($Port -eq $loopback) { throw "Refusing: port $Port is the loopback port (Https:LoopbackHttpPort). It serves the Worker on 127.0.0.1 and is never opened." }

# ---- Remote addresses ----------------------------------------------------------
$remote = @($RemoteAddress | Where-Object { $_ } | ForEach-Object { $_.Trim() })
if ($remote.Count -eq 0) { throw 'Give -RemoteAddress: LocalSubnet, or the control-room PCs (addresses, subnets or ranges).' }
foreach ($r in $remote) {
    $ok = $r -ieq 'LocalSubnet'
    if (-not $ok) {
        $parsed = $null
        $parts = $r -split '-', 2
        $base = ($parts[0] -split '/', 2)[0]
        $ok = [System.Net.IPAddress]::TryParse($base, [ref]$parsed) -and -not $parsed.Equals([System.Net.IPAddress]::Any)
        if ($ok -and $r.Contains('/')) { $ok = ($r -split '/', 2)[1] -match '^\d{1,3}$' }
        if ($ok -and $parts.Count -eq 2) { $ok = [System.Net.IPAddress]::TryParse($parts[1], [ref]$parsed) }
    }
    if (-not $ok) { throw "-RemoteAddress '$r' is not LocalSubnet, an IP address, a subnet (a.b.c.d/n) or a range (a-b). 'Any' is never allowed." }
}

# ---- Plan --------------------------------------------------------------------
Write-Host "Rule     : $ruleName ($(if ($existing) { 'exists; it will be replaced' } else { 'new' }))"
Write-Host "Inbound  : TCP $Port, Allow"
Write-Host 'Profiles : Domain, Private (never Public)'
if ($webService) {
    Write-Host "Service  : $webService (only that service's traffic; from services.json)"
} else {
    Write-Host 'Service  : any program (console mode: no services.json). Run this script again after Install-Services.ps1 to limit the rule to the Web service.'
}
Write-Host "Remote   : $($remote -join ', ')"
Write-Host "Loopback : port $loopback stays closed to the LAN"
foreach ($p in @(& { $WhatIfPreference = $false; Get-NetConnectionProfile -ErrorAction SilentlyContinue })) {
    if ([string]$p.NetworkCategory -eq 'Public') {
        Write-Warning ("Network '$($p.Name)' on '$($p.InterfaceAlias)' is Public: this rule does not apply to it. Switching it to Private is a " +
            "manual deployment-window step (docs/DEPLOYMENT.md, HTTPS): Set-NetConnectionProfile -InterfaceAlias '$($p.InterfaceAlias)' -NetworkCategory Private")
    }
}
if (-not $PSCmdlet.ShouldProcess($ruleName, "Allow inbound TCP $Port for $who on the Domain and Private profiles")) { return }
if (-not (Test-CgElevated)) { throw 'Set-CampusGuardFirewall.ps1 must run in an elevated PowerShell (Run as administrator).' }

$rule = @{
    Name          = $ruleName
    DisplayName   = "CampusGuard dashboard HTTPS$NameSuffix"
    Group         = 'CampusGuard'
    Description   = 'CampusGuard dashboard over HTTPS (OPS-2e). Created by deploy\Set-CampusGuardFirewall.ps1.'
    Direction     = 'Inbound'
    Action        = 'Allow'
    Protocol      = 'TCP'
    LocalPort     = $Port
    Profile       = @('Domain', 'Private')
    RemoteAddress = $remote
}
if ($webService) { $rule['Service'] = $webService }
if ($existing) { Remove-NetFirewallRule -Name $ruleName }
New-NetFirewallRule @rule | Out-Null
Write-CgLauncherLog -Paths $paths -Entry @{ action = 'firewall-set'; rule = $ruleName; port = $Port; service = $who; remote = $remote; profiles = 'Domain,Private' }
Write-Host "Firewall rule $ruleName allows inbound TCP $Port for $who (Domain, Private)."
