<#
.SYNOPSIS
  Publishes CampusGuard Web + Worker from a Git commit into an immutable release folder.

.DESCRIPTION
  Never builds from a working tree: the ref is resolved in the repository, cloned
  into a fresh temporary folder, checked out detached and verified clean before
  `dotnet publish -c Release -r win-x64` runs for both apps. Output goes to
  <RuntimeRoot>\releases\<yyyyMMdd-HHmm>-<shortsha>\{Web,Worker} with a
  RELEASE.json (commit, UTC time, SHA-256 of every output file, capabilities).
  Capabilities (OPS-2) are computed by Git ancestry in the clean clone, from the
  table in CampusGuard.Common.ps1; Start-CampusGuard.ps1 reads them (rollback guard).
  Does not change current.txt and starts nothing.
  -SelfContained (TRIAL-1) bundles the .NET runtime with both apps, for a PC
  without .NET (the trial kit); RELEASE.json records it. The pilot keeps the
  default, framework-dependent releases.

.EXAMPLE
  .\deploy\Publish-Release.ps1 -Ref 17b0ae9
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Ref,
    [string]$RepositoryPath,
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
# $PSScriptRoot is not available in param defaults on Windows PowerShell 5.1.
if (-not $RepositoryPath) { $RepositoryPath = Split-Path -Parent $PSScriptRoot }
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot

function Invoke-CgNative {
    param([string]$File, [string[]]$Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File $($Arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

$commit = (& git -C $RepositoryPath rev-parse --verify --quiet "$Ref^{commit}")
if ($LASTEXITCODE -ne 0 -or -not $commit) { throw "Ref '$Ref' does not resolve to a commit in $RepositoryPath." }
$commit = $commit.Trim()
$short = $commit.Substring(0, 7)
$stamp = (Get-Date).ToString('yyyyMMdd-HHmm')
$releaseName = "$stamp-$short"
$releaseDir = Join-Path $paths.Releases $releaseName
$buildDir = Join-Path (Join-Path $paths.Root 'build-tmp') $releaseName

if (Test-Path -LiteralPath $releaseDir) { throw "Release folder already exists: $releaseDir" }

if (-not $PSCmdlet.ShouldProcess($releaseDir, "Publish commit $commit (clean clone in $buildDir)")) { return }

New-Item -ItemType Directory -Force -Path (Split-Path $buildDir) | Out-Null
try {
    Write-Host "Cloning $commit into $buildDir"
    Invoke-CgNative git @('-c', 'core.autocrlf=false', 'clone', '--quiet', '--no-checkout', '--no-hardlinks', $RepositoryPath, $buildDir)
    Invoke-CgNative git @('-C', $buildDir, '-c', 'core.autocrlf=false', 'checkout', '--quiet', '--detach', $commit)

    $head = (& git -C $buildDir rev-parse HEAD).Trim()
    if ($head -ne $commit) { throw "Clone HEAD $head does not match $commit." }
    $dirty = & git -C $buildDir status --porcelain --untracked-files=all
    if ($dirty) { throw "Clean clone is not clean - refusing to publish." }

    # OPS-2: what this commit can do, by ancestry (never guessed).
    $capabilities = Get-CgCommitCapabilities -RepositoryPath $buildDir -Commit $commit
    # Capabilities that arrive with the published commit itself are declared in its
    # deploy\release-capabilities.txt (a commit cannot name its own hash).
    $capabilities = Merge-CgCapabilities -Ancestry $capabilities -Declared (Get-CgDeclaredCapabilities -RepositoryPath $buildDir)
    Write-Host "Capabilities: $(if ($capabilities.Count -gt 0) { $capabilities -join ', ' } else { 'none' })"

    $sdk = (& dotnet --version).Trim()
    foreach ($app in @(
            @{ Name = 'Web';    Project = 'CampusGuard.Web\CampusGuard.Web.csproj' },
            @{ Name = 'Worker'; Project = 'CampusGuard.VisionWorker\CampusGuard.VisionWorker.csproj' })) {
        $out = Join-Path $releaseDir $app.Name
        Write-Host "Publishing $($app.Name) -> $out"
        Invoke-CgNative dotnet @('publish', (Join-Path $buildDir $app.Project), '-c', 'Release', '-r', 'win-x64',
            '--self-contained', $(if ($SelfContained) { 'true' } else { 'false' }), '-o', $out, '--nologo', '-v', 'quiet', '-p:ContinuousIntegrationBuild=true')
    }

    $files = Get-ChildItem -LiteralPath $releaseDir -Recurse -File | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            path   = $_.FullName.Substring($releaseDir.Length + 1)
            size   = $_.Length
            sha256 = Get-CgSha256 -Path $_.FullName
        }
    }
    $manifest = [ordered]@{
        name          = $releaseName
        commit        = $commit
        ref           = $Ref
        publishedUtc  = (Get-Date).ToUniversalTime().ToString('o')
        publishedBy   = [Environment]::UserName
        machine       = [Environment]::MachineName
        dotnetSdk     = $sdk
        configuration = 'Release'
        runtime       = 'win-x64'
        selfContained = [bool]$SelfContained
        capabilities  = [string[]]@($capabilities)
        files         = @($files)
    }
    $json = $manifest | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText((Join-Path $releaseDir 'RELEASE.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

    $check = Test-CgRelease -ReleaseDirectory $releaseDir
    if (-not $check.Ok) { throw "Release verification failed: $($check.Problems -join '; ')" }
    Write-CgLauncherLog -Paths $paths -Entry @{ action = 'publish'; release = $releaseName; commit = $commit; files = $check.Files; capabilities = ([string[]]@($capabilities) -join ',') }
    Write-Host "Published $releaseName ($($check.Files) files, commit $commit). current.txt was not changed."
    [pscustomobject]@{ Release = $releaseName; Directory = $releaseDir; Commit = $commit; Files = $check.Files }
}
finally {
    if (Test-Path -LiteralPath $buildDir) {
        Remove-Item -LiteralPath $buildDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
