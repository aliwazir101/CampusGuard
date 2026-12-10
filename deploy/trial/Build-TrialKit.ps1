<#
.SYNOPSIS
  Builds the TRIAL-1 kit folder (for a USB drive) from one Git commit.

.DESCRIPTION
  Runs on the build PC, never on the trial PC, and is not part of the kit.
  - The release: deploy\Publish-Release.ps1 -SelfContained (a clean clone of the
    commit, Release, win-x64, the .NET runtime included, RELEASE.json hashes and
    capabilities) into <KitPath>\releases\<name>.
  - The scripts: the trial scripts, README-TRIAL.md and the deploy scripts they
    reuse, taken from the SAME commit with git archive (never the working tree).
  - A content check: no database, key, key ring, hub key, password file, picture of a
    person or video in the kit. Every secret is generated on the trial PC.
  - KIT.json: commit, release and the SHA-256 of every kit file outside the release
    (the release files are in RELEASE.json). Install-Trial.ps1 verifies both.
  Refuses an existing kit folder; removes a half-built kit after a failure.

.EXAMPLE
  .\deploy\trial\Build-TrialKit.ps1 -Ref ops/trial-1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$Ref = 'HEAD',
    [string]$KitPath = 'D:\CGTmp\CampusGuardTrial-kit',
    [string]$RepositoryPath
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# $PSScriptRoot is not available in param defaults on Windows PowerShell 5.1.
if (-not $RepositoryPath) { $RepositoryPath = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

$commit = (& git -C $RepositoryPath rev-parse --verify --quiet "$Ref^{commit}")
if ($LASTEXITCODE -ne 0 -or -not $commit) { throw "Ref '$Ref' does not resolve to a commit in $RepositoryPath." }
$commit = ([string]$commit).Trim()
$kit = Get-CgTrialFullPath $KitPath
if (Test-CgTrialKustPath $kit) { throw "Refusing to build the kit in or around a KUST folder: $kit" }
if (Test-Path -LiteralPath $kit) { throw "Kit folder already exists: $kit. Choose another -KitPath or remove the old kit first." }
if (-not $PSCmdlet.ShouldProcess($kit, "Build the trial kit from commit $commit")) { return }

# File names that must never be in a kit: databases, Data Protection keys, hub keys,
# certificates, password and sign-in files, pictures and video.
$forbiddenNames = '(?i)(\.db$|\.db-(wal|shm)$|\.sqlite3?$|\.dpapi$|\.dp$|\.pfx$|\.p12$|\.pem$|\.key$|^key-.*\.xml$|hubkey|password|^login|\.jpe?g$|\.bmp$|\.gif$|\.webp$|\.tiff?$|\.mp4$|\.avi$|\.mkv$)'

New-Item -ItemType Directory -Path $kit | Out-Null
try {
    Write-Host "Publishing commit $commit (self-contained) into the kit..."
    $published = @(& (Join-Path $script:CgTrialDeployDir 'Publish-Release.ps1') -Ref $commit -RepositoryPath $RepositoryPath -RuntimeRoot $kit -SelfContained)
    $releaseName = [string]($published | Select-Object -Last 1).Release
    if ($releaseName -notmatch '^\d{8}-\d{4}-[0-9a-f]{7}$') { throw "Publish-Release.ps1 returned no release name." }
    # Publish keeps a launcher log (user name, time) and an empty build folder in its
    # runtime root: neither belongs in the kit.
    Remove-Item -LiteralPath (Join-Path $kit 'launcher.log') -ErrorAction SilentlyContinue
    $buildTmp = Join-Path $kit 'build-tmp'
    if (Test-Path -LiteralPath $buildTmp) { Remove-Item -LiteralPath $buildTmp -Recurse -Force }

    Write-Host 'Taking the scripts from the same commit (git archive)...'
    $zip = Join-Path $kit '.scripts.zip'
    $staging = Join-Path $kit '.staging'
    $archivePaths = @('deploy/trial') + @($script:CgTrialDeployFiles | ForEach-Object { "deploy/$_" })
    & git -C $RepositoryPath archive --format=zip -o $zip $commit -- @archivePaths
    if ($LASTEXITCODE -ne 0) { throw "git archive failed with exit code $LASTEXITCODE." }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $staging)
    foreach ($f in $script:CgTrialScriptFiles) {
        $source = Join-Path (Join-Path $staging 'deploy\trial') $f
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Commit $($commit.Substring(0, 7)) has no deploy\trial\$f." }
        Copy-Item -LiteralPath $source -Destination (Join-Path $kit $f)
    }
    New-Item -ItemType Directory -Path (Join-Path $kit 'deploy') | Out-Null
    foreach ($f in $script:CgTrialDeployFiles) {
        Copy-Item -LiteralPath (Join-Path (Join-Path $staging 'deploy') $f) -Destination (Join-Path (Join-Path $kit 'deploy') $f)
    }
    Remove-Item -LiteralPath $staging -Recurse -Force
    Remove-Item -LiteralPath $zip -Force

    Write-Host 'Checking the kit content (no database, key, password, picture or video)...'
    $all = @(Get-ChildItem -LiteralPath $kit -Recurse -File -Force)
    # The scripts come from the commit itself (New-HubKey.ps1 is a script, not a key).
    $bad = @($all | Where-Object { $_.Extension -notin @('.ps1', '.md') -and $_.Name -match $forbiddenNames })
    # PNG files: only the dashboard's own interface images (wwwroot), never anything else.
    $bad += @($all | Where-Object { $_.Extension -ieq '.png' -and $_.FullName -notmatch '\\wwwroot\\' })
    if ($bad.Count -gt 0) { throw "The kit contains files that must not be in it: $(($bad | ForEach-Object { $_.FullName.Substring($kit.Length + 1) }) -join ', ')" }

    $listed = @($script:CgTrialScriptFiles) + @($script:CgTrialDeployFiles | ForEach-Object { "deploy\$_" }) + @("releases\$releaseName\RELEASE.json")
    $manifest = [ordered]@{
        product       = 'CampusGuardTrialKit'
        commit        = $commit
        release       = $releaseName
        builtUtc      = (Get-Date).ToUniversalTime().ToString('o')
        selfContained = $true
        files         = @($listed | ForEach-Object {
                $full = Join-Path $kit $_
                [ordered]@{ path = $_; size = (Get-Item -LiteralPath $full).Length; sha256 = (Get-CgSha256 -Path $full) }
            })
    }
    Write-CgTrialJson -Path (Join-Path $kit 'KIT.json') -Value $manifest

    $check = Test-CgTrialKit -KitRoot $kit
    if (-not $check.Ok) { throw "The new kit failed verification: $($check.Problems -join '; ')" }
} catch {
    Write-Host "Kit build failed: $($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path -LiteralPath $kit) { Remove-Item -LiteralPath $kit -Recurse -Force }
    throw
}

$stats = Get-CgTrialFolderStats -Root $kit
Write-Host ''
Write-Host "Kit ready: $kit" -ForegroundColor Green
Write-Host "  Commit:  $commit"
Write-Host "  Release: $releaseName (self-contained)"
Write-Host "  Files:   $($stats.Files), $(Format-CgTrialSize $stats.Bytes)"
[pscustomobject]@{ Kit = $kit; Commit = $commit; Release = $releaseName; Files = $stats.Files; Bytes = $stats.Bytes }
