<#
.SYNOPSIS
  Installs the CampusGuard trial from the trial kit into one new folder on this PC.

.DESCRIPTION
  TRIAL-1. Run from the kit (USB drive) in Windows PowerShell opened as administrator.
  Checks first and changes nothing when a check fails:
    - Windows 10/11 (build 14393 or later; older than 19045 is a warning), 64-bit
      Windows and 64-bit PowerShell, administrator rights;
    - Media Foundation and the native libraries the apps load (OpenCV, SQLite);
    - the kit itself (KIT.json and RELEASE.json hashes, capabilities);
    - the trial folder: new, on a fixed NTFS drive with 20 GB free, not a drive root,
      not a KUST folder, not the kit, no junction above it;
    - the port: free, on this PC only, not a KUST pilot or test port;
    - the site name the dashboard menu shows: 1 to 40 characters, one line,
      no < > or double quote;
    - no CampusGuard program running; CPU cores and memory (warnings only).
  Then it creates the folder (only this Windows user, Administrators and SYSTEM),
  copies the release and the scripts, writes the trial settings (every path inside
  the folder), creates the key ring and the hub key with the existing deploy
  scripts, records the power settings (and turns sleep off on AC power only after
  a yes), and starts the dashboard once (then stops it) so the database exists and
  the one-time administrator password file is written. The password is never read
  or shown by this script. No firewall rule, service or scheduled task is created.

.EXAMPLE
  .\Install-Trial.ps1
.EXAMPLE
  .\Install-Trial.ps1 -TrialRoot C:\CampusGuardTrial -Port 5210
.EXAMPLE
  .\Install-Trial.ps1 -SiteName "Mall name"
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # Default: <fixed NTFS drive with the most free space>:\CampusGuardTrial
    [string]$TrialRoot,
    [int]$Port = 5210,
    # The dashboard menu shows it under "CampusGuard" (TRIAL-1b): the client's name.
    [AllowEmptyString()][string]$SiteName = 'Security trial',
    # Ask (default) asks Y/N; Yes or No answers in advance.
    [ValidateSet('Ask', 'Yes', 'No')][string]$TurnOffSleep = 'Ask',
    # Show the deploy scripts' own messages too.
    [switch]$Details
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

$kitRoot = Get-CgTrialFullPath $PSScriptRoot
if (-not $TrialRoot) { $TrialRoot = Get-CgTrialDefaultRoot }
$root = if ([System.IO.Path]::IsPathRooted($TrialRoot)) { Get-CgTrialFullPath $TrialRoot } else { $TrialRoot }

Write-Host 'CampusGuard trial - installation checks'
Write-Host "  Kit:          $kitRoot"
Write-Host "  Trial folder: $root"
Write-Host "  Dashboard:    http://localhost:$Port (this PC only)"
Write-Host ''

$problems = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]
function Write-CgTrialCheck {
    param([string]$State, [string]$Text)
    Write-Host ("  [{0,-4}] {1}" -f $State, $Text)
}

# ---- Windows, 64-bit, administrator -------------------------------------------
$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
if (-not [Environment]::Is64BitOperatingSystem) { $problems.Add('Windows is 32-bit; the trial needs 64-bit Windows 10 or 11.') }
elseif (-not [Environment]::Is64BitProcess) { $problems.Add('This is 32-bit PowerShell. Open "Windows PowerShell" (not "Windows PowerShell (x86)") as administrator.') }
if ($build -lt 14393) { $problems.Add("Windows build $build is too old; the trial needs Windows 10 (1607 or later) or Windows 11.") }
elseif ($build -lt 19045) { $warnings.Add("Windows build $build is older than Windows 10 22H2 (19045); it should work, but it was not tested.") }
if ($PSVersionTable.PSVersion.Major -lt 5) { $problems.Add("PowerShell $($PSVersionTable.PSVersion) is too old; Windows PowerShell 5.1 is needed.") }
Write-CgTrialCheck $(if ($build -ge 14393 -and [Environment]::Is64BitProcess) { 'OK' } else { 'FAIL' }) "$($os.Caption) build $build, $(if ([Environment]::Is64BitOperatingSystem) { '64-bit' } else { '32-bit' })"
$elevated = Test-CgElevated
if (-not $elevated) { $problems.Add('PowerShell is not running as administrator. Right-click Windows PowerShell and choose "Run as administrator".') }
Write-CgTrialCheck $(if ($elevated) { 'OK' } else { 'FAIL' }) 'Administrator rights'

# ---- Hardware (warnings) -----------------------------------------------------------
$cores = [int](Get-CimInstance Win32_Processor | Measure-Object NumberOfCores -Sum).Sum
$ramGb = [Math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
if ($cores -lt 4) { $warnings.Add("Only $cores CPU cores: recognition may be slow with more than one camera.") }
if ($ramGb -lt 8) { $warnings.Add("Only $ramGb GB of memory: 8 GB or more is recommended.") }
$threads = Get-CgTrialMaxCvThreads -PhysicalCores $cores
Write-CgTrialCheck $(if ($cores -ge 4 -and $ramGb -ge 8) { 'OK' } else { 'WARN' }) "$cores CPU cores, $ramGb GB memory (recognition threads: $threads)"

# ---- Port ----------------------------------------------------------------------------
$portOk = $true
if ($Port -lt 1024 -or $Port -gt 65535) { $problems.Add("Port $Port is not between 1024 and 65535."); $portOk = $false }
elseif ($script:CgTrialReservedPorts -contains $Port) { $problems.Add("Port $Port belongs to the KUST pilot or a test run; use another port (default 5210)."); $portOk = $false }
elseif (-not (Test-CgPortFree -Port $Port)) { $problems.Add("Port $Port is already in use on this PC; close the program using it or choose another port with -Port."); $portOk = $false }
Write-CgTrialCheck $(if ($portOk) { 'OK' } else { 'FAIL' }) "Port $Port free"

# ---- Site name (TRIAL-1b) ------------------------------------------------------------
$SiteName = ([string]$SiteName).Trim()
$siteProblems = @(Test-CgTrialSiteName -SiteName $SiteName)
foreach ($p in $siteProblems) { $problems.Add($p) }
Write-CgTrialCheck $(if ($siteProblems.Count -eq 0) { 'OK' } else { 'FAIL' }) $(if ($siteProblems.Count -eq 0) { "Site name in the dashboard menu: $SiteName" } else { 'Site name in the dashboard menu' })

# ---- Trial folder ------------------------------------------------------------------------
$rootProblems = @(Test-CgTrialRootCandidate -Root $root -KitRoot $kitRoot)
foreach ($p in $rootProblems) { $problems.Add($p) }
Write-CgTrialCheck $(if ($rootProblems.Count -eq 0) { 'OK' } else { 'FAIL' }) "Trial folder $root (new, fixed NTFS drive, 20 GB free)"

# ---- Kit ----------------------------------------------------------------------------------
$kit = Test-CgTrialKit -KitRoot $kitRoot
foreach ($p in $kit.Problems) { $problems.Add($p) }
Write-CgTrialCheck $(if ($kit.Ok) { 'OK' } else { 'FAIL' }) $(if ($kit.Release) { "Kit release $($kit.Release) (commit $($kit.ShortCommit)), every file verified" } else { 'Kit files' })

# ---- Media Foundation and native libraries ---------------------------------------------
$mf = @(@('mf.dll', 'mfplat.dll', 'mfreadwrite.dll') | Where-Object { -not (Test-Path -LiteralPath (Join-Path $env:SystemRoot "System32\$_")) })
if ($mf.Count -gt 0) {
    $problems.Add('Windows Media Foundation is missing (an "N" edition of Windows?). Install the Media Feature Pack: Settings > Apps > Optional features > Add a feature > Media Feature Pack, then restart the PC.')
    Write-CgTrialCheck 'FAIL' 'Windows Media Foundation'
} elseif ($kit.Ok -and [Environment]::Is64BitProcess) {
    $libraries = New-Object System.Collections.Generic.List[string]
    foreach ($pattern in $script:CgTrialNativeLibraries) {
        $file = Get-ChildItem -LiteralPath (Join-Path $kit.ReleaseDirectory 'Worker') -Filter $pattern -File | Select-Object -First 1
        if ($file) { $libraries.Add($file.FullName) } else { $problems.Add("The kit release has no $pattern.") }
    }
    $failures = @(Test-CgTrialNativeLoad -Libraries $libraries.ToArray())
    foreach ($f in $failures) {
        $problems.Add("A program library does not load on this PC: $f. If Media Foundation was just added, restart the PC; otherwise the PC cannot run the trial.")
    }
    Write-CgTrialCheck $(if ($failures.Count -eq 0) { 'OK' } else { 'FAIL' }) 'Media Foundation, OpenCV and SQLite libraries load'
} else {
    Write-CgTrialCheck 'SKIP' 'Native libraries (checked once the kit is valid)'
}

# ---- No CampusGuard program running ----------------------------------------------------
# Any CampusGuard program counts (the trial folder does not exist yet); the kit path
# only fills the helper's parameter.
$running = @(Get-CgProcesses -Paths (Get-CgRuntimePaths -RuntimeRoot $kitRoot -ConfigName $script:CgTrialConfigName))
if ($running.Count -gt 0) {
    $problems.Add("CampusGuard programs are running on this PC (PID $(($running | ForEach-Object { $_.ProcessId }) -join ', ')). Stop them with the tool that started them; the trial never stops them.")
}
Write-CgTrialCheck $(if ($running.Count -eq 0) { 'OK' } else { 'FAIL' }) 'No CampusGuard program running'

Write-Host ''
foreach ($w in $warnings) { Write-Warning $w }
if ($problems.Count -gt 0) {
    foreach ($p in $problems) { Write-Host "  PROBLEM: $p" -ForegroundColor Red }
    throw "Installation stopped: $($problems.Count) problem(s) listed above. Nothing was changed on this PC."
}
Write-Host 'All checks passed.'

if (-not $PSCmdlet.ShouldProcess($root, "Install the CampusGuard trial (release $($kit.Release), port $Port)")) { return }

# ---- Sleep question (asked now, so the rest can run unattended) ------------------------
$sleepOff = $false
if ($TurnOffSleep -eq 'Ask') {
    while ($true) {
        $answer = Read-Host 'Turn off sleep while this PC is plugged in, until Remove-Trial restores it? (Y/N)'
        if ($answer -match '^\s*[Yy]') { $sleepOff = $true; break }
        if ($answer -match '^\s*[Nn]') { break }
    }
} else {
    $sleepOff = ($TurnOffSleep -eq 'Yes')
}

$layout = Get-CgTrialLayout -Root $root
$step = 0
function Write-CgTrialStep { param([string]$Text) $script:step++; Write-Host "[$script:step/8] $Text" }
function Invoke-CgTrialQuiet {
    # The deploy scripts write their own progress with Write-Host (stream 6).
    param([scriptblock]$Action)
    if ($Details) { & $Action } else { & $Action 6>$null }
}

try {
    Write-CgTrialStep 'Creating the trial folder (this Windows user, Administrators and SYSTEM only)'
    New-Item -ItemType Directory -Path $root | Out-Null
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls.exe $root /inheritance:r /grant:r "*${sid}:(OI)(CI)F" '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls could not restrict $root (exit $LASTEXITCODE)." }
    $marker = [ordered]@{
        product    = $script:CgTrialProduct
        state      = 'installing'
        root       = $layout.Root
        port       = $Port
        release    = $kit.Release
        commit     = $kit.Commit
        createdUtc = (Get-Date).ToUniversalTime().ToString('o')
        createdBy  = [Environment]::UserName
    }
    Write-CgTrialJson -Path $layout.Marker -Value $marker

    Write-CgTrialStep "Copying the scripts and release $($kit.Release)"
    foreach ($rel in $kit.Files) {
        $target = Join-Path $root $rel
        $dir = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        Copy-Item -LiteralPath (Join-Path $kitRoot $rel) -Destination $target
    }
    Copy-Item -LiteralPath (Join-Path $kitRoot 'KIT.json') -Destination (Join-Path $root 'KIT.json')
    # The whole release folder (Web, Worker, RELEASE.json) into <root>\releases\<name>.
    $releases = Join-Path $root 'releases'
    New-Item -ItemType Directory -Force -Path $releases | Out-Null
    Copy-Item -LiteralPath $kit.ReleaseDirectory -Destination $releases -Recurse
    $releaseTarget = Join-Path $releases $kit.Release
    $copied = Test-CgRelease -ReleaseDirectory $releaseTarget
    if (-not $copied.Ok) { throw "The copied release failed verification: $($copied.Problems -join '; ')" }

    Write-CgTrialStep 'Creating the data folders and the trial settings'
    foreach ($d in @($layout.DataDir, $layout.Enroll, $layout.Tmp)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
    [System.IO.File]::WriteAllBytes($layout.Database, [byte[]]@())
    $config = New-CgTrialConfig -Root $root -Port $Port -MaxCvThreads $threads -SiteName $SiteName
    Write-CgTrialJson -Path (Join-Path $layout.ConfigDir 'web.json') -Value $config.Web
    Write-CgTrialJson -Path (Join-Path $layout.ConfigDir 'worker.json') -Value $config.Worker

    Write-CgTrialStep 'Checking that every path stays inside the trial folder'
    $webEnv = Read-CgConfig -Path (Join-Path $layout.ConfigDir 'web.json')
    $workerEnv = Read-CgConfig -Path (Join-Path $layout.ConfigDir 'worker.json')
    $pathProblems = @(Test-CgTrialPaths -Root $root -WebEnvironment $webEnv -WorkerEnvironment $workerEnv)
    $links = @(Find-CgTrialReparsePoints -Root $root)
    if ($links.Count -gt 0) { $pathProblems += "Junctions or symbolic links inside the trial folder: $($links -join ', ')" }
    if ($pathProblems.Count -gt 0) { throw "Path check failed: $($pathProblems -join ' ')" }

    Write-CgTrialStep 'Creating the key ring and the hub key (generated on this PC, never shown)'
    Invoke-CgTrialQuiet { & (Join-Path $layout.DeployDir 'New-KeyRing.ps1') -RuntimeRoot $root }
    Invoke-CgTrialQuiet { & (Join-Path $layout.DeployDir 'New-HubKey.ps1') -RuntimeRoot $root -ConfigName $script:CgTrialConfigName }

    Write-CgTrialStep 'Selecting the release'
    [System.IO.File]::WriteAllText((Join-Path $root 'current.txt'), $kit.Release + "`r`n", (New-Object System.Text.UTF8Encoding($false)))

    Write-CgTrialStep 'Recording the power settings'
    $power = Get-CgTrialPowerSettings
    $power['changed'] = $false
    $power['recordedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    Write-CgTrialJson -Path $layout.PowerFile -Value $power
    if ($sleepOff) {
        & powercfg.exe /change standby-timeout-ac 0 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "powercfg could not turn off sleep (exit $LASTEXITCODE)." }
        & powercfg.exe /change hibernate-timeout-ac 0 | Out-Null
        $power['changed'] = $true
        Write-CgTrialJson -Path $layout.PowerFile -Value $power
        Write-Host '       Sleep on AC power is off until Remove-Trial.ps1 restores it.'
    } else {
        Write-Host '       Power settings left as they are.'
    }

    Write-CgTrialStep 'Starting the dashboard once to create the database and the administrator account'
    Invoke-CgTrialChild -Layout $layout -Action {
        Invoke-CgTrialQuiet { & (Join-Path $layout.DeployDir 'Start-CampusGuard.ps1') -RuntimeRoot $root -ConfigName $script:CgTrialConfigName -WebOnly | Out-Null }
    }
    $adminFileWritten = Test-Path -LiteralPath $layout.AdminFile -PathType Leaf
    $stopped = @(Invoke-CgTrialQuiet { & (Join-Path $layout.DeployDir 'Stop-CampusGuard.ps1') -RuntimeRoot $root -Role Web })
    $left = @(Get-CgTrialAppProcesses -Layout $layout)
    if ($left.Count -gt 0) { throw "The dashboard did not stop after its first start (PID $(($left | ForEach-Object { $_.ProcessId }) -join ', '))." }
    if (-not $adminFileWritten) { throw 'The dashboard did not write the one-time administrator password file.' }
    Write-Host "       Dashboard started and stopped ($(@($stopped | Where-Object { $_.Outcome -eq 'stopped gracefully' }).Count) graceful stop)."

    $marker['state'] = 'installed'
    $marker['installedUtc'] = (Get-Date).ToUniversalTime().ToString('o')
    Write-CgTrialJson -Path $layout.Marker -Value $marker
    Write-CgLauncherLog -Paths (Get-CgRuntimePaths -RuntimeRoot $root -ConfigName $script:CgTrialConfigName) -Entry @{ action = 'trial-installed'; release = $kit.Release; port = $Port; sleepOff = $sleepOff }
} catch {
    Write-Host ''
    Write-Host "Installation failed: $($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path -LiteralPath $layout.Marker) {
        Write-Host "To remove the partial installation, run: & '$(Join-Path $root 'Remove-Trial.ps1')'" -ForegroundColor Red
        Write-Host "(or, from the kit: .\Remove-Trial.ps1 -TrialRoot '$root')" -ForegroundColor Red
    }
    throw
}

Write-Host ''
Write-Host "CampusGuard trial installed in $root." -ForegroundColor Green
Write-Host 'Next, in this same window:'
Write-Host "  cd '$root'"
Write-Host '  .\Start-Trial.ps1'
Write-Host "Then open http://localhost:$Port in Microsoft Edge InPrivate (Ctrl+Shift+N)."
Write-Host 'First sign-in: user name admin. The one-time password is in this file (open it with Notepad;'
Write-Host 'it is deleted after you change the password):'
Write-Host "  notepad '$($layout.AdminFile)'"
