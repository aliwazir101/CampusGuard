# CampusGuard TRIAL-1 helpers, dot-sourced by the trial scripts (Install, Start, Stop,
# Check and Remove-Trial). Windows PowerShell 5.1 compatible, ASCII only. Never prints
# secret values: no hub key, password, camera address or key-ring content is read here.
#
# The trial scripts sit beside a deploy\ folder (in the kit and in the trial folder) or
# in the repository's deploy\trial; CampusGuard.Common.ps1 is found in either place, so
# the existing deploy helpers are reused, never forked.

$script:CgTrialDeployDir = @((Join-Path $PSScriptRoot 'deploy'), (Split-Path -Parent $PSScriptRoot)) |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'CampusGuard.Common.ps1') -PathType Leaf } |
    Select-Object -First 1
if (-not $script:CgTrialDeployDir) {
    throw "deploy\CampusGuard.Common.ps1 was not found beside $PSScriptRoot. Run the script from the trial kit or the trial folder."
}
. (Join-Path $script:CgTrialDeployDir 'CampusGuard.Common.ps1')

$script:CgTrialProduct = 'CampusGuardTrial'
$script:CgTrialConfigName = 'trial'
$script:CgTrialDefaultPort = 5210
# The KUST pilot's ports (HTTPS, loopback HTTP), an old scratch port and the /verify port.
$script:CgTrialReservedPorts = @(5193, 5194, 5300, 5291)
$script:CgTrialRequiredCapabilities = @('credential-protection', 'path-guard', 'camera-seed-switch')
# KUST folders: never inside them, never containing them, never read.
$script:CgTrialKustFolders = @('D:\CampusGuardData', 'D:\CampusGuardRuntime', 'D:\CampusGuardDevelopment')
$script:CgTrialMinFreeBytes = 20GB
$script:CgTrialScriptFiles = @('CampusGuard.Trial.ps1', 'Install-Trial.ps1', 'Start-Trial.ps1', 'Stop-Trial.ps1',
    'Check-Trial.ps1', 'Remove-Trial.ps1', 'README-TRIAL.md')
$script:CgTrialDeployFiles = @('CampusGuard.Common.ps1', 'Start-CampusGuard.ps1', 'Stop-CampusGuard.ps1', 'Send-CtrlC.ps1',
    'New-KeyRing.ps1', 'New-HubKey.ps1', 'Test-Release.ps1')
# Native libraries the apps load at start (OpenCV needs Media Foundation, SQLite needs nothing).
$script:CgTrialNativeLibraries = @('OpenCvSharpExtern.dll', 'opencv_videoio_ffmpeg*_64.dll', 'e_sqlite3.dll')

# ---------------------------------------------------------------------------
# Paths
# ---------------------------------------------------------------------------

function Get-CgTrialFullPath {
    param([Parameter(Mandatory)][string]$Path)
    return [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
}

function Test-CgTrialInside {
    # True when Path is strictly inside Root: full paths, case-insensitive, compared
    # with a trailing separator so "<root>2" is not inside "<root>".
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Root)
    $p = (Get-CgTrialFullPath $Path) + '\'
    $r = (Get-CgTrialFullPath $Root) + '\'
    return ($p.Length -gt $r.Length -and $p.StartsWith($r, [StringComparison]::OrdinalIgnoreCase))
}

function Test-CgTrialSamePath {
    param([Parameter(Mandatory)][string]$A, [Parameter(Mandatory)][string]$B)
    return [string]::Equals((Get-CgTrialFullPath $A), (Get-CgTrialFullPath $B), [StringComparison]::OrdinalIgnoreCase)
}

function Get-CgTrialLayout {
    # Everything the trial keeps, inside one folder.
    param([Parameter(Mandatory)][string]$Root)
    $r = Get-CgTrialFullPath $Root
    $data = Join-Path $r 'data'
    [pscustomobject]@{
        Root         = $r
        Marker       = Join-Path $r 'trial.json'
        PowerFile    = Join-Path $r 'power-settings.json'
        RunState     = Join-Path $r 'run-state.json'
        DeployDir    = Join-Path $r 'deploy'
        Data         = $data
        DataDir      = Join-Path $data 'Data'
        Database     = Join-Path (Join-Path $data 'Data') 'facerec.db'
        Enroll       = Join-Path $data 'Enroll'
        Logs         = Join-Path $data 'Logs'
        Tmp          = Join-Path $r 'tmp'
        KeyRing      = Join-Path $r 'keys'
        InitialAdmin = Join-Path (Join-Path $r 'secrets') 'initial-admin'
        AdminFile    = Join-Path (Join-Path (Join-Path $r 'secrets') 'initial-admin') 'initial-admin-password.txt'
        ConfigDir    = Join-Path (Join-Path $r 'config') $script:CgTrialConfigName
    }
}

function Find-CgTrialReparsePoints {
    # Junctions and symbolic links at or below Root, without following any of them.
    param([Parameter(Mandatory)][string]$Root)
    $found = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $Root)) { return $found.ToArray() }
    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push((Get-CgTrialFullPath $Root))
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        if (([System.IO.File]::GetAttributes($dir) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { $found.Add($dir); continue }
        foreach ($entry in [System.IO.Directory]::EnumerateFileSystemEntries($dir)) {
            $attributes = [System.IO.File]::GetAttributes($entry)
            if (($attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { $found.Add($entry); continue }
            if (($attributes -band [System.IO.FileAttributes]::Directory) -ne 0) { $pending.Push($entry) }
        }
    }
    return $found.ToArray()
}

function Get-CgTrialFolderStats {
    # File count and total bytes below Root, without following junctions.
    param([Parameter(Mandatory)][string]$Root)
    $files = 0L; $bytes = 0L
    if (-not (Test-Path -LiteralPath $Root)) { return [pscustomobject]@{ Files = 0L; Bytes = 0L } }
    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push((Get-CgTrialFullPath $Root))
    while ($pending.Count -gt 0) {
        $dir = $pending.Pop()
        foreach ($entry in (New-Object System.IO.DirectoryInfo($dir)).EnumerateFileSystemInfos()) {
            if (($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
            if ($entry -is [System.IO.DirectoryInfo]) { $pending.Push($entry.FullName) }
            else { $files++; $bytes += $entry.Length }
        }
    }
    [pscustomobject]@{ Files = $files; Bytes = $bytes }
}

function Format-CgTrialSize {
    param([Parameter(Mandatory)][long]$Bytes)
    if ($Bytes -ge 1GB) { return ('{0:N1} GB' -f ($Bytes / 1GB)) }
    if ($Bytes -ge 1MB) { return ('{0:N1} MB' -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ('{0:N1} KB' -f ($Bytes / 1KB)) }
    return "$Bytes bytes"
}

function Test-CgTrialKustPath {
    # True when Path is one of the KUST folders, inside one, or contains one. String
    # comparison only: the KUST folders are never touched, not even to test existence.
    param([Parameter(Mandatory)][string]$Path)
    foreach ($kust in $script:CgTrialKustFolders) {
        if ((Test-CgTrialSamePath $Path $kust) -or (Test-CgTrialInside $Path $kust) -or (Test-CgTrialInside $kust $Path)) { return $true }
    }
    return $false
}

function Test-CgTrialRootCandidate {
    # Problems with a NEW trial root (Install-Trial). KUST containment is decided first,
    # from the strings alone, before any file system call.
    param([Parameter(Mandatory)][string]$Root, [string]$KitRoot)
    $problems = New-Object System.Collections.Generic.List[string]
    if (-not [System.IO.Path]::IsPathRooted($Root) -or $Root -notmatch '^[A-Za-z]:\\') {
        $problems.Add("The trial folder must be a full path such as C:\CampusGuardTrial (found '$Root').")
        return $problems.ToArray()
    }
    $full = Get-CgTrialFullPath $Root
    if ($full.Length -le 3) {
        $problems.Add("The trial folder must be a folder, not a whole drive ($full).")
        return $problems.ToArray()
    }
    if (Test-CgTrialKustPath $full) {
        $problems.Add("The trial folder $full is a KUST CampusGuard folder or overlaps one. Choose another folder.")
        return $problems.ToArray()
    }
    if ($KitRoot -and ((Test-CgTrialSamePath $full $KitRoot) -or (Test-CgTrialInside $full $KitRoot) -or (Test-CgTrialInside $KitRoot $full))) {
        $problems.Add("The trial folder $full must not be the kit folder, inside it or around it ($KitRoot).")
    }
    $drive = New-Object System.IO.DriveInfo($full.Substring(0, 1))
    if (-not $drive.IsReady) {
        $problems.Add("Drive $($drive.Name) is not available.")
        return $problems.ToArray()
    }
    if ($drive.DriveType -ne [System.IO.DriveType]::Fixed) { $problems.Add("Drive $($drive.Name) is not a fixed disk ($($drive.DriveType)): use an internal disk, not a USB drive.") }
    if ($drive.DriveFormat -ne 'NTFS') { $problems.Add("Drive $($drive.Name) is $($drive.DriveFormat); the trial folder needs an NTFS drive.") }
    if ($drive.AvailableFreeSpace -lt $script:CgTrialMinFreeBytes) {
        $problems.Add("Drive $($drive.Name) has $(Format-CgTrialSize $drive.AvailableFreeSpace) free; the trial needs at least $(Format-CgTrialSize $script:CgTrialMinFreeBytes).")
    }
    if (Test-Path -LiteralPath $full) { $problems.Add("$full already exists. The trial needs a new folder (remove an old trial with Remove-Trial.ps1 first).") }
    # A junction or symbolic link above the folder could lead somewhere else.
    for ($parent = Split-Path -Parent $full; $parent -and $parent.Length -gt 3; $parent = Split-Path -Parent $parent) {
        if ((Test-Path -LiteralPath $parent) -and (([System.IO.File]::GetAttributes($parent) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)) {
            $problems.Add("$parent is a junction or symbolic link; choose a folder on a plain path.")
        }
    }
    return $problems.ToArray()
}

function Get-CgTrialDefaultRoot {
    # <fixed NTFS drive with the most free space>:\CampusGuardTrial
    $drives = @([System.IO.DriveInfo]::GetDrives() | Where-Object {
            $_.IsReady -and $_.DriveType -eq [System.IO.DriveType]::Fixed -and $_.DriveFormat -eq 'NTFS' } |
        Sort-Object AvailableFreeSpace -Descending)
    if ($drives.Count -eq 0) { throw 'No fixed NTFS drive found for the trial folder.' }
    return (Join-Path $drives[0].RootDirectory.FullName 'CampusGuardTrial')
}

# ---------------------------------------------------------------------------
# Trial configuration (section 4 of the brief)
# ---------------------------------------------------------------------------

function Get-CgTrialMaxCvThreads {
    # min(physical cores - 1, 4), at least 1.
    param([int]$PhysicalCores)
    if ($PhysicalCores -le 0) { $PhysicalCores = [int](Get-CimInstance Win32_Processor | Measure-Object NumberOfCores -Sum).Sum }
    return [Math]::Max(1, [Math]::Min($PhysicalCores - 1, 4))
}

# TRIAL-1b: the dashboard menu shows this under "CampusGuard" (Web Dashboard:SiteName).
$script:CgTrialSiteNameMaxLength = 40

function Test-CgTrialSiteName {
    # Problems with a site name, in plain words; none for a good one. The name is
    # judged trimmed, as Install-Trial writes it.
    param([AllowEmptyString()][AllowNull()][string]$SiteName)
    $name = ([string]$SiteName).Trim()
    $problems = New-Object System.Collections.Generic.List[string]
    if ($name.Length -eq 0) {
        $problems.Add('The site name is empty. Give the name the dashboard shows under CampusGuard, for example -SiteName "Mall name".')
        return $problems.ToArray()
    }
    if ($name.Length -gt $script:CgTrialSiteNameMaxLength) {
        $problems.Add("The site name is $($name.Length) characters long; at most $($script:CgTrialSiteNameMaxLength) fit in the dashboard menu. Use a shorter name.")
    }
    if (@($name.ToCharArray() | Where-Object { [char]::IsControl($_) }).Count -gt 0) {
        $problems.Add('The site name contains a tab, a line break or another invisible control character. Type it on one line.')
    }
    if ($name.IndexOfAny([char[]]@('<', '>', '"')) -ge 0) {
        $problems.Add('The site name contains < or > or a double quote ("). Leave those characters out.')
    }
    return $problems.ToArray()
}

function New-CgTrialConfig {
    # The trial's web.json and worker.json. Every path is inside Root; no secret.
    # SiteName must already have passed Test-CgTrialSiteName.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][int]$MaxCvThreads,
        [Parameter(Mandatory)][string]$SiteName)
    $l = Get-CgTrialLayout -Root $Root
    $web = [ordered]@{
        _comment = 'TRIAL-1 Web settings, written by Install-Trial.ps1. Start-Trial.ps1 puts them into the Web process environment. Every path is inside the trial folder; the apps refuse to start otherwise (PathGuard). No secret goes in this file.'
        Urls = "http://localhost:$Port"
        Https = [ordered]@{ Enabled = $false }
        PathGuard = [ordered]@{ Root = $l.Root }
        RecognitionSettings = [ordered]@{ DatabasePath = $l.Database; EnrollPath = $l.Enroll }
        Dashboard = [ordered]@{ DatabasePath = $l.Database; ShowDemoPanels = $false; SiteName = $SiteName.Trim() }
        DataProtection = [ordered]@{ KeyRingPath = $l.KeyRing }
        AuthSecurity = [ordered]@{ InitialAdminPasswordFolder = $l.InitialAdmin }
        AlertSettings = [ordered]@{ EventLogSource = ''; Email = [ordered]@{ Enabled = $false } }
        UsePostgres = $false
        UseMockDatabase = $false
        UseMockSimulator = $false
        UseMockHardware = $true
    }
    $worker = [ordered]@{
        _comment = 'TRIAL-1 Worker settings, written by Install-Trial.ps1. Face recognition only; no camera is seeded (cameras are added on the Cameras page); no event video clips (ClipsEnabled false); snapshots stay on. Every path is inside the trial folder (PathGuard). No secret goes in this file.'
        PathGuard = [ordered]@{ Root = $l.Root }
        RecognitionSettings = [ordered]@{
            DatabasePath = $l.Database
            EnrollPath = $l.Enroll
            FaceDetectionMaxSidePx = 1280
            MinDetectionScore = 0.8
            TrackFusionEnabled = $false
            LivenessEnabled = $true
            LivenessMode = 'Log'
            ClipsEnabled = $false
            SaveUnknownSnapshots = $true
            SaveMatchSnapshots = $true
            AnprPaddleShadowEnabled = $false
        }
        CameraSettings = [ordered]@{
            SeedCameraTable = $false
            Enabled = $false
            Source = 'trial-no-camera'
            ShowPreview = $false
            FrameIntervalMs = 150
            MaxCvThreads = $MaxCvThreads
        }
        MultiCamera = [ordered]@{ Cameras = @([ordered]@{ Name = 'USB Camera'; Source = 'trial-no-camera'; Enabled = $false; ShowPreview = $false }) }
        DataProtection = [ordered]@{ KeyRingPath = $l.KeyRing }
        BroadcastSettings = [ordered]@{ EventHubUrl = "http://localhost:$Port/eventHub" }
        AlertSettings = [ordered]@{ EventLogSource = ''; Email = [ordered]@{ Enabled = $false } }
        Retention = [ordered]@{ Enabled = $false; DryRun = $true }
        UsePostgres = $false
        UseMockDatabase = $false
        UseMockAI = $false
        UseMockHardware = $true
    }
    [pscustomobject]@{ Web = $web; Worker = $worker }
}

function Write-CgTrialJson {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)]$Value)
    $WhatIfPreference = $false
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $json = ($Value | ConvertTo-Json -Depth 8) -replace "`r?`n", "`r`n"
    # TRIAL-1b: non-ASCII characters (a site name such as "Cafe" with an accent) as
    # \uXXXX, so the file is ASCII: Read-CgConfig reads a file without a BOM as ANSI in
    # Windows PowerShell 5.1 and would garble them. JSON readers decode the same value.
    $json = [regex]::Replace($json, '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
    [System.IO.File]::WriteAllText($Path, $json + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
}

function Test-CgTrialPaths {
    # The PowerShell side of the path guard: every path setting in the flattened
    # configs (Section__Key) must be absolute and inside Root, the Logs folder the apps
    # derive from the database path too, PathGuard:Root must be Root, the Web must
    # listen on localhost only and Postgres must be off. Returns the problems.
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][System.Collections.IDictionary]$WebEnvironment,
        [Parameter(Mandatory)][System.Collections.IDictionary]$WorkerEnvironment
    )
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($set in @(@{ Name = 'web.json'; Env = $WebEnvironment }, @{ Name = 'worker.json'; Env = $WorkerEnvironment })) {
        $guardRoot = [string]$set.Env['PathGuard__Root']
        if (-not $guardRoot -or -not (Test-CgTrialSamePath $guardRoot $Root)) {
            $problems.Add("$($set.Name): PathGuard:Root must be the trial folder $Root (found '$guardRoot').")
        }
        foreach ($key in @($set.Env.Keys)) {
            $name = ([string]$key -split '__')[-1]
            if ($name -notmatch '(?i)(Path|Folder|File|Dir|Root)$') { continue }
            if ($key -ieq 'PathGuard__Root') { continue }
            $value = [string]$set.Env[$key]
            if (-not $value) { continue }
            $expanded = [Environment]::ExpandEnvironmentVariables($value)
            if ($expanded -notmatch '^[A-Za-z]:\\') { $problems.Add("$($set.Name): $($key -replace '__', ':') must be a full path inside $Root (found '$value')."); continue }
            if (-not (Test-CgTrialInside $expanded $Root)) { $problems.Add("$($set.Name): $($key -replace '__', ':') = $value is outside the trial folder $Root.") }
        }
        $database = [string]$set.Env['RecognitionSettings__DatabasePath']
        if ($database -and $database -match '^[A-Za-z]:\\') {
            $dataRoot = Split-Path -Parent (Split-Path -Parent $database)
            if (-not $dataRoot -or -not (Test-CgTrialInside (Join-Path $dataRoot 'Logs') $Root)) {
                $problems.Add("$($set.Name): the Logs folder beside the database's Data folder would be outside $Root.")
            }
        }
        if ([string]$set.Env['UsePostgres'] -ieq 'true') { $problems.Add("$($set.Name): UsePostgres must be false.") }
    }
    $urls = [string]$WebEnvironment['Urls']
    if ($urls -notmatch '^http://localhost:(?<port>\d+)/?$') { $problems.Add("web.json: Urls must be http://localhost:<port> (found '$urls').") }
    elseif ($script:CgTrialReservedPorts -contains [int]$Matches['port']) { $problems.Add("web.json: port $($Matches['port']) belongs to the KUST pilot or a test run.") }
    if ([string]$WebEnvironment['Https__Enabled'] -ieq 'true') { $problems.Add('web.json: Https must stay off; the trial uses this PC only.') }
    return $problems.ToArray()
}

# ---------------------------------------------------------------------------
# The kit (KIT.json, written by Build-TrialKit.ps1)
# ---------------------------------------------------------------------------

function Test-CgTrialKit {
    # Verifies a kit folder: every file KIT.json lists (scripts, README, deploy scripts,
    # RELEASE.json) by SHA-256, no unexpected script or release file, then the release
    # against its RELEASE.json and its capabilities. Never throws on a mismatch.
    param([Parameter(Mandatory)][string]$KitRoot)
    $WhatIfPreference = $false
    $problems = New-Object System.Collections.Generic.List[string]
    $result = [ordered]@{ Ok = $false; Problems = @(); Release = $null; ReleaseDirectory = $null; Commit = $null; ShortCommit = $null; Files = @() }
    $kitFile = Join-Path $KitRoot 'KIT.json'
    if (-not (Test-Path -LiteralPath $kitFile -PathType Leaf)) {
        $problems.Add("KIT.json was not found in $KitRoot. Run Install-Trial.ps1 from the trial kit folder.")
        $result.Problems = $problems.ToArray(); return [pscustomobject]$result
    }
    $kit = Get-Content -LiteralPath $kitFile -Raw | ConvertFrom-Json
    if ($kit.product -ne 'CampusGuardTrialKit' -or [string]$kit.release -notmatch '^\d{8}-\d{4}-[0-9a-f]{7,40}$') {
        $problems.Add("$kitFile is not a CampusGuard trial kit manifest.")
        $result.Problems = $problems.ToArray(); return [pscustomobject]$result
    }
    $release = [string]$kit.release
    $releasePrefix = "releases\$release\"
    $listed = @{}
    $files = New-Object System.Collections.Generic.List[string]
    foreach ($f in @($kit.files)) {
        $rel = [string]$f.path
        if ([System.IO.Path]::IsPathRooted($rel) -or $rel -match '(^|\\)\.\.(\\|$)') { $problems.Add("KIT.json lists an invalid path: $rel"); continue }
        $listed[$rel.ToLowerInvariant()] = $true
        if (-not $rel.StartsWith('releases\', [StringComparison]::OrdinalIgnoreCase)) { $files.Add($rel) }
        $full = Join-Path $KitRoot $rel
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { $problems.Add("Kit file missing: $rel"); continue }
        if ((Get-CgSha256 -Path $full) -ne [string]$f.sha256) { $problems.Add("Kit file changed or damaged: $rel") }
    }
    $required = @($script:CgTrialScriptFiles) + @($script:CgTrialDeployFiles | ForEach-Object { "deploy\$_" }) + @("${releasePrefix}RELEASE.json")
    foreach ($r in $required) { if (-not $listed.ContainsKey($r.ToLowerInvariant())) { $problems.Add("KIT.json does not list $r.") } }
    # Unexpected files where the kit's own files live (the USB drive may hold other things).
    $candidates = @()
    foreach ($sub in @('deploy', 'releases')) {
        $dir = Join-Path $KitRoot $sub
        if (Test-Path -LiteralPath $dir) { $candidates += @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force) }
    }
    $candidates += @(Get-ChildItem -LiteralPath $KitRoot -File -Force | Where-Object { $_.Extension -in @('.ps1', '.md') })
    foreach ($file in $candidates) {
        $rel = $file.FullName.Substring((Get-CgTrialFullPath $KitRoot).Length + 1)
        if ($rel.StartsWith($releasePrefix, [StringComparison]::OrdinalIgnoreCase)) { continue }   # RELEASE.json checks these
        if (-not $listed.ContainsKey($rel.ToLowerInvariant())) { $problems.Add("Unexpected file in the kit: $rel") }
    }
    $releaseDir = Join-Path (Join-Path $KitRoot 'releases') $release
    if ($problems.Count -eq 0) {
        $check = Test-CgRelease -ReleaseDirectory $releaseDir
        foreach ($p in $check.Problems) { $problems.Add("Kit release: $p") }
        if ($check.Commit -ne $kit.commit) { $problems.Add("Kit release commit $($check.Commit) does not match KIT.json ($($kit.commit)).") }
        $capabilities = Get-CgReleaseCapabilities -ReleaseDirectory $releaseDir
        foreach ($c in $script:CgTrialRequiredCapabilities) {
            if ($capabilities -notcontains $c) { $problems.Add("The kit release lacks the '$c' capability; rebuild the kit from a TRIAL-1 commit.") }
        }
    }
    $result.Ok = ($problems.Count -eq 0)
    $result.Problems = $problems.ToArray()
    $result.Release = $release
    $result.ReleaseDirectory = $releaseDir
    $result.Commit = [string]$kit.commit
    $result.ShortCommit = ([string]$kit.commit).Substring(0, [Math]::Min(7, ([string]$kit.commit).Length))
    $result.Files = $files.ToArray()
    return [pscustomobject]$result
}

# ---------------------------------------------------------------------------
# The trial folder marker
# ---------------------------------------------------------------------------

function Read-CgTrialMarker {
    # trial.json proves a folder is a trial folder; Start, Stop, Check and Remove act
    # only on such a folder.
    param([Parameter(Mandatory)][string]$Root)
    $layout = Get-CgTrialLayout -Root $Root
    if (-not (Test-Path -LiteralPath $layout.Marker -PathType Leaf)) {
        throw "$($layout.Root) is not a CampusGuard trial folder (no trial.json)."
    }
    $marker = Get-Content -LiteralPath $layout.Marker -Raw | ConvertFrom-Json
    if ($marker.product -ne $script:CgTrialProduct) { throw "$($layout.Marker) is not a CampusGuard trial marker." }
    if (-not (Test-CgTrialSamePath ([string]$marker.root) $layout.Root)) {
        throw "$($layout.Marker) belongs to $($marker.root), not to $($layout.Root). Was the folder moved? Remove it by hand."
    }
    return $marker
}

function Resolve-CgTrialRoot {
    # -TrialRoot when given, else the folder of the calling script (scripts run from
    # the trial folder).
    # A KUST folder is refused from the string alone, before any file system call.
    param([string]$TrialRoot, [Parameter(Mandatory)][string]$ScriptRoot)
    $candidate = if ($TrialRoot) { $TrialRoot } else { $ScriptRoot }
    if (-not [System.IO.Path]::IsPathRooted($candidate) -or $candidate -notmatch '^[A-Za-z]:\\') {
        throw "The trial folder must be a full path such as C:\CampusGuardTrial (found '$candidate')."
    }
    $full = Get-CgTrialFullPath $candidate
    if (Test-CgTrialKustPath $full) { throw "Refusing: $full is a KUST CampusGuard folder or overlaps one. The trial scripts never touch it." }
    if ($full.Length -le 3) { throw "Refusing: $full is a whole drive, not a trial folder." }
    if ($TrialRoot) { return $full }
    if (Test-Path -LiteralPath (Join-Path $full 'trial.json')) { return $full }
    throw 'Run this script from the trial folder (where trial.json is), or give -TrialRoot <folder>.'
}

function Assert-CgTrialElevated {
    param([Parameter(Mandatory)][string]$What)
    if (-not (Test-CgElevated)) {
        throw "$What needs PowerShell opened as administrator (right-click Windows PowerShell, Run as administrator). Use the same window for Start-Trial and Stop-Trial."
    }
}

function Invoke-CgTrialChild {
    # Runs a script block with TEMP/TMP inside the trial folder and without the
    # CAMPUSGUARD_LOG_DIR override, so the apps started from it write only inside the
    # trial folder (Start-CgChild copies this process's environment). Restores both.
    param([Parameter(Mandatory)]$Layout, [Parameter(Mandatory)][scriptblock]$Action)
    $saved = @{ TEMP = $env:TEMP; TMP = $env:TMP; CAMPUSGUARD_LOG_DIR = $env:CAMPUSGUARD_LOG_DIR }
    try {
        if (-not (Test-Path -LiteralPath $Layout.Tmp)) { New-Item -ItemType Directory -Force -Path $Layout.Tmp | Out-Null }
        $env:TEMP = $Layout.Tmp
        $env:TMP = $Layout.Tmp
        Remove-Item Env:\CAMPUSGUARD_LOG_DIR -ErrorAction SilentlyContinue
        & $Action
    } finally {
        $env:TEMP = $saved.TEMP
        $env:TMP = $saved.TMP
        if ($null -ne $saved.CAMPUSGUARD_LOG_DIR) { $env:CAMPUSGUARD_LOG_DIR = $saved.CAMPUSGUARD_LOG_DIR }
    }
}

function Get-CgTrialAppProcesses {
    # The trial's own Web and Worker processes (executables under <root>\releases).
    param([Parameter(Mandatory)]$Layout)
    $paths = Get-CgRuntimePaths -RuntimeRoot $Layout.Root -ConfigName $script:CgTrialConfigName
    return @(Get-CgProcesses -Paths $paths | Where-Object { $_.Managed })
}

function Test-CgTrialHealthz {
    param([Parameter(Mandatory)][int]$Port)
    try {
        $r = Invoke-WebRequest -Uri "http://localhost:$Port/healthz" -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0
        return ($r.StatusCode -eq 200)
    } catch { return $false }
}

# ---------------------------------------------------------------------------
# Native libraries (checked in a child process, so nothing stays loaded or locked)
# ---------------------------------------------------------------------------

function Test-CgTrialNativeLoad {
    # Loads each library the apps need in a separate 64-bit PowerShell. Returns the
    # failures ("<file>: Windows error <n>").
    param([Parameter(Mandatory)][string[]]$Libraries)
    $list = ($Libraries | ForEach-Object { "'" + ($_ -replace "'", "''") + "'" }) -join ','
    $script = @"
`$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class CgTrialNative { [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryExW(string f, IntPtr h, uint flags); }'
`$files = @($list)
for (`$i = 0; `$i -lt `$files.Count; `$i++) {
    `$h = [CgTrialNative]::LoadLibraryExW(`$files[`$i], [IntPtr]::Zero, 8)
    if (`$h -eq [IntPtr]::Zero) { "fail|`$i|" + [Runtime.InteropServices.Marshal]::GetLastWin32Error() } else { "ok|`$i|0" }
}
"@
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($script))
    $output = @(& (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $encoded)
    $failures = New-Object System.Collections.Generic.List[string]
    for ($i = 0; $i -lt $Libraries.Count; $i++) {
        $name = Split-Path -Leaf $Libraries[$i]
        $line = @($output | Where-Object { ([string]$_).StartsWith('ok|' + $i + '|') -or ([string]$_).StartsWith('fail|' + $i + '|') }) | Select-Object -First 1
        if (-not $line) { $failures.Add("${name}: could not be checked"); continue }
        $parts = ([string]$line).Split('|')
        if ($parts[0] -ne 'ok') { $failures.Add("${name}: Windows error $($parts[2])") }
    }
    return $failures.ToArray()
}

# ---------------------------------------------------------------------------
# Power settings (sleep on AC power)
# ---------------------------------------------------------------------------

function ConvertFrom-CgTrialPowercfg {
    # 'powercfg /q <scheme> SUB_SLEEP <setting>' lists the possible values first and
    # the current AC and DC indexes last, whatever the display language.
    param([string[]]$Lines)
    $hex = @(($Lines -join "`n") | Select-String -Pattern '0x[0-9a-fA-F]{8}' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Value })
    if ($hex.Count -lt 2) { return $null }
    [pscustomobject]@{
        Ac = [Convert]::ToInt64($hex[$hex.Count - 2], 16)
        Dc = [Convert]::ToInt64($hex[$hex.Count - 1], 16)
    }
}

function Get-CgTrialPowerSettings {
    $WhatIfPreference = $false
    # Windows PowerShell 5.1 turns a native command's stderr into a terminating error under
    # 'Stop', even when it is redirected; powercfg reports a hidden setting on stderr.
    $ErrorActionPreference = 'Continue'
    $active = (& powercfg.exe /getactivescheme) -join ' '
    if ($active -notmatch '(?<guid>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})') { throw 'Could not read the active power plan (powercfg /getactivescheme).' }
    $scheme = $Matches['guid']
    $result = [ordered]@{ scheme = $scheme; standbyAcSeconds = $null; hibernateAcSeconds = $null }
    foreach ($setting in @(@{ Name = 'STANDBYIDLE'; Key = 'standbyAcSeconds' }, @{ Name = 'HIBERNATEIDLE'; Key = 'hibernateAcSeconds' })) {
        $lines = & powercfg.exe /q $scheme SUB_SLEEP $setting.Name 2>$null
        if ($LASTEXITCODE -eq 0) {
            $values = ConvertFrom-CgTrialPowercfg -Lines $lines
            if ($values) { $result[$setting.Key] = $values.Ac }
        }
    }
    return $result
}

function Restore-CgTrialPowerSettings {
    # Puts back the AC sleep and hibernate timeouts recorded at install, only when
    # Install-Trial changed them. Returns a sentence for the receipt.
    param([Parameter(Mandatory)]$Recorded)
    if (-not $Recorded.changed) { return 'Power settings were not changed by the trial.' }
    foreach ($setting in @(@{ Name = 'STANDBYIDLE'; Value = $Recorded.standbyAcSeconds }, @{ Name = 'HIBERNATEIDLE'; Value = $Recorded.hibernateAcSeconds })) {
        if ($null -eq $setting.Value) { continue }
        & powercfg.exe /setacvalueindex $Recorded.scheme SUB_SLEEP $setting.Name ([string]$setting.Value) | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "powercfg could not restore $($setting.Name) (exit $LASTEXITCODE)." }
    }
    & powercfg.exe /setactive $Recorded.scheme | Out-Null
    if ($null -eq $Recorded.standbyAcSeconds) { return 'Power settings restored.' }
    $minutes = [int]([long]$Recorded.standbyAcSeconds / 60)
    if ($minutes -eq 0) { return 'Power settings restored (sleep on AC power: never, as before the trial).' }
    return "Power settings restored (sleep after $minutes min on AC power, as before the trial)."
}

# ---------------------------------------------------------------------------
# Read-only database counts (Check-Trial). Uses the release's own e_sqlite3.dll;
# runs in a child process so the library is not left loaded. Counts only: never a
# name, a picture or a camera address (Cameras.Source is never selected).
# ---------------------------------------------------------------------------

$script:CgTrialSqliteSource = @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class CgTrialSqlite {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int bytes, IntPtr destructor);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_column_type(IntPtr stmt, int column);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_column_bytes(IntPtr stmt, int column);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport("e_sqlite3", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg(IntPtr db);

    static byte[] Z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

    public static void Load(string dll) {
        if (LoadLibraryW(dll) == IntPtr.Zero) throw new InvalidOperationException("Could not load " + dll + " (Windows error " + Marshal.GetLastWin32Error() + ").");
    }

    public static IntPtr Open(string path) {
        IntPtr db;
        int rc = sqlite3_open_v2(Z(path), out db, 1 /* SQLITE_OPEN_READONLY */, IntPtr.Zero);
        if (rc != 0) { if (db != IntPtr.Zero) sqlite3_close_v2(db); throw new InvalidOperationException("SQLite open failed (" + rc + ")."); }
        sqlite3_busy_timeout(db, 5000);
        return db;
    }

    public static string Scalar(IntPtr db, string sql, string[] parameters) {
        IntPtr stmt;
        if (sqlite3_prepare_v2(db, Z(sql), -1, out stmt, IntPtr.Zero) != 0) throw new InvalidOperationException("SQLite: " + Marshal.PtrToStringAnsi(sqlite3_errmsg(db)));
        try {
            for (int i = 0; i < parameters.Length; i++) {
                byte[] value = Encoding.UTF8.GetBytes(parameters[i]);
                sqlite3_bind_text(stmt, i + 1, value, value.Length, new IntPtr(-1));
            }
            int rc = sqlite3_step(stmt);
            if (rc == 101) return null;
            if (rc != 100) throw new InvalidOperationException("SQLite: " + Marshal.PtrToStringAnsi(sqlite3_errmsg(db)));
            if (sqlite3_column_type(stmt, 0) == 5) return null;
            IntPtr text = sqlite3_column_text(stmt, 0);
            int length = sqlite3_column_bytes(stmt, 0);
            byte[] buffer = new byte[length];
            Marshal.Copy(text, buffer, 0, length);
            return Encoding.UTF8.GetString(buffer);
        } finally {
            sqlite3_finalize(stmt);
        }
    }

    public static void Close(IntPtr db) { sqlite3_close_v2(db); }
}
'@

function Get-CgTrialDatabaseCounts {
    # Counts for Check-Trial. Call it in a child process (Check-Trial does).
    param([Parameter(Mandatory)][string]$Database, [Parameter(Mandatory)][string]$SqliteDll, [DateTime]$NowUtc = [DateTime]::UtcNow)
    if (-not ('CgTrialSqlite' -as [type])) { Add-Type -TypeDefinition $script:CgTrialSqliteSource }
    [CgTrialSqlite]::Load($SqliteDll)
    $dayStart = [DateTime]::SpecifyKind($NowUtc.ToLocalTime().Date, [DateTimeKind]::Local)
    $from = $dayStart.ToUniversalTime().ToString('o')
    $to = $dayStart.AddDays(1).ToUniversalTime().ToString('o')
    $db = [CgTrialSqlite]::Open($Database)
    try {
        $q = { param($sql, [string[]]$p = @()) [CgTrialSqlite]::Scalar($db, $sql, $p) }
        [ordered]@{
            workerHeartbeatUtc = & $q "SELECT LastSeenUtc FROM DeviceHealth WHERE DeviceId = '__service:vision-worker__'"
            camerasEnabled     = [int](& $q 'SELECT COUNT(*) FROM Cameras WHERE Enabled = 1')
            camerasOnline      = [int](& $q "SELECT COUNT(*) FROM Cameras c JOIN DeviceHealth d ON d.DeviceId = c.Name WHERE c.Enabled = 1 AND d.DeviceType = 'Camera' AND d.IsOnline = 1 AND d.LastSeenUtc >= ?1" @($NowUtc.AddSeconds(-90).ToString('o')))
            people             = [int](& $q 'SELECT COUNT(*) FROM Persons')
            peopleWithFaces    = [int](& $q 'SELECT COUNT(DISTINCT p.PersonId) FROM FaceProfiles p JOIN FaceEmbeddings e ON e.ProfileId = p.Id')
            # The dashboard's Overview rules: recognised = a match with a person;
            # unknown = no match, except "identity unverified" coverage reviews.
            recognisedToday    = [int](& $q 'SELECT COUNT(*) FROM AccessLogs WHERE TimestampUtc >= ?1 AND TimestampUtc < ?2 AND IsSimulated = 0 AND IsMatch = 1 AND PersonId IS NOT NULL' @($from, $to))
            unknownToday       = [int](& $q "SELECT COUNT(*) FROM AccessLogs WHERE TimestampUtc >= ?1 AND TimestampUtc < ?2 AND IsSimulated = 0 AND IsMatch = 0 AND COALESCE(Category, '') <> 'CoverageIncomplete' COLLATE NOCASE" @($from, $to))
        }
    } finally {
        [CgTrialSqlite]::Close($db)
    }
}
