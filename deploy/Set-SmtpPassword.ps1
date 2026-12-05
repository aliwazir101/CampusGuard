<#
.SYNOPSIS
  Stores the SMTP password for alert email in a key-ring-protected file (OPS-2c).

.DESCRIPTION
  Alert email (AlertSettings:Email) needs the mailbox password. It never goes into
  web.json or worker.json: this script writes it to
  <RuntimeRoot>\secrets\smtp\smtp-password.dp, protected with the SEC-1 Data
  Protection key ring ("enc:v1:"). Both apps read the file at each send, so a new
  password applies without a restart.

  - Release: the one in current.txt (or -Release), verified against RELEASE.json. It
    must declare the 'health-alerts' capability. Its Web runs once as a console tool,
    "CampusGuard.Web.exe --set-smtp-password-file <file> [--replace]", reads
    config\<ConfigName>\web.json (--runtime-config) for the key ring and exits. The
    web host never starts; the running apps are not touched.
  - The password is typed twice at a hidden prompt, or given as -Password
    (SecureString). It reaches the tool on its standard input, never on a command
    line, and is never printed or logged.
  - Folder ACL: Administrators + SYSTEM, plus read for the two service accounts when
    services.json exists, otherwise for the Windows account that runs this script
    (console mode runs the apps as that account).
  - An existing file is refused; -Replace replaces it.
  - Then set AlertSettings:Email (Enabled, SmtpHost, SmtpPort, UseSsl, Username, From
    and PasswordFile = the file) and AlertSettings:DefaultRecipients in BOTH web.json
    and worker.json, and restart CampusGuard (config is read at start).
  -WhatIf prints the plan and changes nothing.

.EXAMPLE
  .\deploy\Set-SmtpPassword.ps1 -WhatIf
  .\deploy\Set-SmtpPassword.ps1
  .\deploy\Set-SmtpPassword.ps1 -Replace
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [string]$ConfigName = 'production',
    # Rehearsal override; normally the release comes from current.txt.
    [string]$Release,
    [switch]$Replace,
    # Non-interactive use (rehearsals); otherwise a hidden prompt asks twice.
    [System.Security.SecureString]$Password,
    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot -ConfigName $ConfigName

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
if ($capabilities -notcontains 'health-alerts') {
    throw ("Refusing: release $($selected.Name) does not declare the 'health-alerts' capability (its Web has no --set-smtp-password-file). " +
        'Publish a release from OPS-2c or later and point current.txt (or -Release) at it.')
}
$webDir = Join-Path $selected.Directory 'Web'
$webExe = Join-Path $webDir $script:CgWebExe

# ---- Config ----------------------------------------------------------------
$webConfig = Join-Path $paths.ConfigDir 'web.json'
$webEnv = Read-CgConfig -Path $webConfig
$workerEnv = Read-CgConfig -Path (Join-Path $paths.ConfigDir 'worker.json')
# The file is protected with the shared key ring, so it must exist.
$runtime = Test-CgRuntimeConfig -WebEnvironment $webEnv -WorkerEnvironment $workerEnv -RequireKeyRing $true

$file = $paths.SmtpPasswordFile
$services = Read-CgServicesFile -Paths $paths
if ($services) {
    $readers = @((Get-CgServiceAccount -ServiceName $services.web), (Get-CgServiceAccount -ServiceName $services.worker))
} else {
    $readers = @("$env:USERDOMAIN\$env:USERNAME")
}
$aclEntry = [pscustomobject]@{
    Path = $paths.SmtpDir
    Purpose = 'SMTP password file'
    Grants = @($readers | ForEach-Object { @{ Account = $_; Rights = 'ReadAndExecute' } })
}

Write-Host "Release        : $($selected.Name) (verified $($check.Files) files against RELEASE.json; commit $($check.Commit))"
Write-Host "Key ring       : $($runtime.KeyRing)"
Write-Host "Password file  : $file$(if (Test-Path -LiteralPath $file -PathType Leaf) { ' (exists)' })"
Write-Host "ACL            : $(Format-CgAclEntry -Entry $aclEntry)"
Write-Host "Command        : $webExe --set-smtp-password-file $file$(if ($Replace) { ' --replace' }) --environment Production --runtime-config $webConfig (password on standard input)"
foreach ($pair in @(@{ Name = 'web.json'; Env = $webEnv }, @{ Name = 'worker.json'; Env = $workerEnv })) {
    $configured = $pair.Env['AlertSettings__Email__PasswordFile']
    $state = if (-not $configured) { 'not set' } elseif ([System.IO.Path]::GetFullPath($configured) -ieq $file) { 'this file' } else { "another file: $configured" }
    Write-Host ("{0,-15}: AlertSettings:Email:PasswordFile is {1}" -f $pair.Name, $state)
}

if ((Test-Path -LiteralPath $file -PathType Leaf) -and -not $Replace) {
    $message = "$file exists. Pass -Replace to change the SMTP password."
    if ($WhatIfPreference) { Write-Warning $message } else { throw "Refusing: $message" }
}

if (-not $PSCmdlet.ShouldProcess($file, 'Write the SMTP password, protected with the key ring')) { return }
if (-not (Test-CgElevated)) {
    throw 'Run from an elevated PowerShell (Run as administrator): the script sets the ACL of the runtime secrets folder.'
}

# ---- Password --------------------------------------------------------------
if (-not $Password) {
    $first = Read-Host -AsSecureString 'SMTP password (hidden)'
    $second = Read-Host -AsSecureString 'Repeat the SMTP password'
    $plainFirst = ConvertFrom-CgSecureString -Value $first
    $plainSecond = ConvertFrom-CgSecureString -Value $second
    $same = [string]::Equals($plainFirst, $plainSecond, [System.StringComparison]::Ordinal)
    $plainSecond = $null
    if (-not $same) { $plainFirst = $null; throw 'Refusing: the two entries differ. Nothing was written.' }
    $plain = $plainFirst
    $plainFirst = $null
} else {
    $plain = ConvertFrom-CgSecureString -Value $Password
}
if ([string]::IsNullOrEmpty($plain)) { throw 'Refusing: the password is empty. Nothing was written.' }
if ($plain.Contains("`r") -or $plain.Contains("`n")) { $plain = $null; throw 'Refusing: the password contains a line break. Nothing was written.' }

# ---- Write -----------------------------------------------------------------
if (-not (Test-Path -LiteralPath $paths.SmtpDir -PathType Container)) { New-Item -ItemType Directory -Path $paths.SmtpDir | Out-Null }
Set-CgDirectoryAcl -Entry $aclEntry

$arguments = @('--set-smtp-password-file', $file)
if ($Replace) { $arguments += '--replace' }
$arguments += @('--contentRoot', $webDir, '--environment', 'Production', '--runtime-config', $webConfig)
$psi = New-Object System.Diagnostics.ProcessStartInfo($webExe)
$psi.Arguments = (@($arguments | ForEach-Object { ConvertTo-CgNativeArgument -Value $_ })) -join ' '
$psi.WorkingDirectory = $webDir
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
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
# UTF-8 bytes on standard input (the tool reads UTF-8), then end of input.
$bytes = [System.Text.Encoding]::UTF8.GetBytes($plain + "`n")
$plain = $null
try {
    $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $process.StandardInput.BaseStream.Flush()
} finally {
    [Array]::Clear($bytes, 0, $bytes.Length)
    $process.StandardInput.Close()
}
if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
    throw "The SMTP password tool (PID $($process.Id)) did not finish within $TimeoutSeconds s. It was not stopped; see web-<date>.log in the Logs folder."
}
$process.WaitForExit()
$exitCode = $process.ExitCode
$output = $stdout.Result.Trim()
$errors = $stderr.Result.Trim()
if ($output) { Write-Host $output }
if ($errors) { Write-Warning $errors }
Write-CgLauncherLog -Paths $paths -Entry @{
    action = 'set-smtp-password'; release = $selected.Name; exitCode = $exitCode; replace = [bool]$Replace
    file = $(if ($exitCode -eq 0) { $file } else { $null })
}
if ($exitCode -eq 2) { throw 'The SMTP password tool refused (exit 2); nothing was written.' }
if ($exitCode -ne 0) { throw "The SMTP password tool failed (exit $exitCode). See the line above and web-<date>.log." }

$acl = Get-Acl -LiteralPath $file
$entries = @($acl.Access | ForEach-Object { "$($_.IdentityReference) $($_.FileSystemRights)" })
Write-Host "File ACL       : $($entries -join ', ')"
Write-Host "Next: set AlertSettings:Email (Enabled, SmtpHost, SmtpPort, UseSsl, Username, From, PasswordFile = $file) and AlertSettings:DefaultRecipients in web.json AND worker.json, then restart CampusGuard."
[pscustomobject]@{ File = $file; Release = $selected.Name; ExitCode = $exitCode; Replaced = [bool]$Replace }
