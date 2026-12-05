<#
.SYNOPSIS
  Sets a random one-time password for a CampusGuard dashboard Admin account (OPS-2b2).

.DESCRIPTION
  For a lost administrator password. Run elevated, with the dashboard and the
  Worker stopped (Stop-CampusGuard.ps1; console apps or services).

  - Release: the one in current.txt (or -Release), verified against RELEASE.json.
    It must declare the 'admin-reset' capability. Its Web runs as a console tool,
    "CampusGuard.Web.exe --reset-admin <user> --reset-admin-file <file>", reads
    config\<ConfigName>\web.json (--runtime-config) and opens the database the way
    the Web does. The web host never starts and no key ring is needed.
  - Account: -UserName (default admin) must be an existing Admin account. When no
    active Admin exists, 'admin' is created, or a deactivated Admin is reactivated.
    Any other role is refused: the tool never changes a role.
  - Result: a random one-time password (20 characters) and MustChangePassword. The
    new password stamp ends the account's sessions. The sign-in lockout lives only
    in a running Web's memory, so a stopped Web holds none.
  - The password goes only into a new file under <RuntimeRoot>\secrets\admin-reset
    (folder: Administrators + SYSTEM; file: the Windows account that runs this
    script + SYSTEM). It is never printed or logged. The audit row
    (AdminPasswordReset) and launcher.log name the account and the file, never the
    password. Delete the file after the first sign-in.
  - Works on a pre-SEC-1 database: it gets the same additive schema changes as at
    the first start of this release. The camera credential migration does not run.
  - Refuses while any CampusGuard process runs or a service from services.json is
    not stopped. -WhatIf prints the plan and changes nothing.

.EXAMPLE
  .\deploy\Reset-AdminPassword.ps1 -WhatIf
  .\deploy\Reset-AdminPassword.ps1 -UserName admin
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    [string]$UserName = 'admin',
    # Rehearsal override; normally the release comes from current.txt.
    [string]$Release,
    [int]$TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName
if ($UserName -notmatch '^[A-Za-z0-9._@-]{1,64}$') {
    throw "-UserName must be 1 to 64 letters, digits or . _ @ - (found '$UserName')."
}

function ConvertTo-CgNativeArgument {
    # One argument for ProcessStartInfo.Arguments (Windows PowerShell 5.1 has no
    # ArgumentList): quoted when needed, trailing backslashes doubled before the quote.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    if ($Value.Contains('"')) { throw "An argument contains a double quote: $Value" }
    if ($Value -eq '' -or $Value -match '\s') { return '"' + ($Value -replace '(\\+)$', '$1$1') + '"' }
    return $Value
}

# ---- Release ---------------------------------------------------------------
if ($Release) {
    $dir = Join-Path $paths.Releases $Release
    if (-not (Test-Path -LiteralPath (Join-Path $dir 'RELEASE.json'))) { throw "Release '$Release' not found under $($paths.Releases)." }
    $selected = [pscustomobject]@{ Name = $Release; Directory = $dir }
} else {
    $selected = Get-CgCurrentRelease -Paths $paths
}
$check = Test-CgRelease -ReleaseDirectory $selected.Directory
if (-not $check.Ok) { throw "Release $($selected.Name) failed verification: $($check.Problems -join '; ')" }
$capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $selected.Directory
if ($capabilities -notcontains 'admin-reset') {
    throw ("Refusing: release $($selected.Name) does not declare the 'admin-reset' capability (its Web has no --reset-admin). " +
        'Publish a release from OPS-2b2 or later and point current.txt (or -Release) at it.')
}
$webDir = Join-Path $selected.Directory 'Web'
$webExe = Join-Path $webDir $script:CgWebExe

# ---- Config ----------------------------------------------------------------
$webConfig = Join-Path $paths.ConfigDir 'web.json'
$webEnv = Read-CgConfig -Path $webConfig
$workerEnv = Read-CgConfig -Path (Join-Path $paths.ConfigDir 'worker.json')
# The reset needs no key ring; the database file must exist (it is never created).
$runtime = Test-CgRuntimeConfig -WebEnvironment $webEnv -WorkerEnvironment $workerEnv -RequireKeyRing $false

$resetDir = Join-Path $paths.SecretsDir 'admin-reset'
$file = Join-Path $resetDir ("admin-reset-$UserName-" + (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ') + '.txt')
$operator = "$env:USERDOMAIN\$env:USERNAME"

Write-Host "Release        : $($selected.Name) (verified $($check.Files) files against RELEASE.json; commit $($check.Commit))"
Write-Host "Database       : $($runtime.Database)"
Write-Host "Account        : $UserName (an existing Admin; with no active Admin, 'admin' is created or a deactivated Admin reactivated)"
Write-Host "One-time file  : $file"
Write-Host "                 folder ACL: Administrators + SYSTEM; file ACL: $operator + SYSTEM; the password is never printed or logged"
Write-Host "Command        : $webExe --reset-admin $UserName --reset-admin-file <file> --environment Production --runtime-config $webConfig"

# ---- Nothing may run -------------------------------------------------------
$blocking = @(Get-CgProcesses -Paths $paths | ForEach-Object { "PID $($_.ProcessId) $($_.Name)" })
$services = Read-CgServicesFile -Paths $paths
if ($services) {
    foreach ($name in @($services.web, $services.worker)) {
        $service = Get-CgService -Name $name
        if ($service -and $service.State -ne 'Stopped') { $blocking += "service $name is $($service.State)" }
    }
}
if ($blocking.Count -gt 0) {
    $message = "CampusGuard is running ($($blocking -join '; ')). Stop the dashboard and the Worker first (Stop-CampusGuard.ps1)."
    if ($WhatIfPreference) { Write-Warning $message } else { throw "Refusing: $message" }
}

if (-not $PSCmdlet.ShouldProcess($UserName, "Set a random one-time password (written to $file)")) { return }
if (-not (Test-CgElevated)) {
    throw 'Run from an elevated PowerShell (Run as administrator): the reset writes the database and the runtime secrets folder.'
}

# ---- Reset -----------------------------------------------------------------
if (-not (Test-Path -LiteralPath $resetDir -PathType Container)) { New-Item -ItemType Directory -Path $resetDir | Out-Null }
Set-CgDirectoryAcl -Entry ([pscustomobject]@{ Path = $resetDir; Purpose = 'one-time administrator passwords'; Grants = @() })

$arguments = @('--reset-admin', $UserName, '--reset-admin-file', $file, '--contentRoot', $webDir,
    '--environment', 'Production', '--runtime-config', $webConfig)
$psi = New-Object System.Diagnostics.ProcessStartInfo($webExe)
$psi.Arguments = (@($arguments | ForEach-Object { ConvertTo-CgNativeArgument -Value $_ })) -join ' '
$psi.WorkingDirectory = $webDir
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
# Like Start-CgChild: nothing inherited may override the runtime config.
foreach ($name in @($psi.EnvironmentVariables.Keys)) {
    if ($name -like 'ASPNETCORE_*' -or $name -eq 'DOTNET_ENVIRONMENT' -or $name -eq 'URLS' -or $name -like '*__*') {
        $psi.EnvironmentVariables.Remove($name)
    }
}
$process = [System.Diagnostics.Process]::Start($psi)
$stdout = $process.StandardOutput.ReadToEndAsync()
$stderr = $process.StandardError.ReadToEndAsync()
if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
    throw "The reset tool (PID $($process.Id)) did not finish within $TimeoutSeconds s. It was not stopped; see web-<date>.log in the Logs folder."
}
$process.WaitForExit()
$exitCode = $process.ExitCode
$output = $stdout.Result.Trim()
$errors = $stderr.Result.Trim()
if ($output) { Write-Host $output }
if ($errors) { Write-Warning $errors }
Write-CgLauncherLog -Paths $paths -Entry @{
    action = 'reset-admin-password'; account = $UserName; release = $selected.Name; exitCode = $exitCode
    file = $(if ($exitCode -eq 0) { $file } else { $null })
}
if ($exitCode -eq 2) { throw "The reset was refused (exit 2); nothing was changed." }
if ($exitCode -ne 0) { throw "The reset failed (exit $exitCode); nothing was changed. See the line above and web-<date>.log." }

$acl = Get-Acl -LiteralPath $file
$entries = @($acl.Access | ForEach-Object { "$($_.IdentityReference) $($_.FileSystemRights)" })
Write-Host "File ACL       : protected=$($acl.AreAccessRulesProtected); $($entries -join ', ')"
Write-Host "Next: start CampusGuard (Start-CampusGuard.ps1), sign in as $UserName with the password in the file, set a new password, then delete the file."
[pscustomobject]@{ Account = $UserName; File = $file; Release = $selected.Name; ExitCode = $exitCode }
