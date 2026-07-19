# apply-p3c.ps1 - CampusGuard P3c: deep-link person search results
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p3c marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p3c before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p3c.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p3c-deeplink-v1"
$MarkerName  = "$PackageName.applied.json"

# --- locate repo root (folder containing CampusGuard.slnx) ---
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$candidates = @($here, (Split-Path -Parent $here), (Get-Location).Path)
$RepoRoot = $null
foreach ($c in $candidates) {
    if ($c -and (Test-Path (Join-Path $c "CampusGuard.slnx"))) { $RepoRoot = $c; break }
}
if (-not $RepoRoot) {
    Write-Host "REFUSE: could not find CampusGuard.slnx next to this script or one level up." -ForegroundColor Red
    Write-Host "Place the extracted package folder inside the FaceRecognitionSystem repo root and re-run." -ForegroundColor Red
    exit 1
}
Write-Host "Repo root: $RepoRoot"

$MarkerPath = Join-Path $RepoRoot $MarkerName
if (Test-Path $MarkerPath) {
    Write-Host "SKIP: marker $MarkerName already present - package was applied before. Nothing changed." -ForegroundColor Yellow
    exit 0
}

$FilesDir = Join-Path $here "files"
if (-not (Test-Path $FilesDir)) {
    Write-Host "REFUSE: 'files' folder not found next to apply-p3c.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Application\Search\GlobalSearch.cs"; Baseline = "cd41025200640cdb41c267756bed4e92ba427342c8d84e8acc397e2d50bd47b4"; Expected = "27b4c22694ec097062e8488eeb9872581b262e3d6a95e7ced2b0a7f0703c89f9"; IsNew = $false; Chain = "p3b-globalsearch-v1" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Persons.razor"; Baseline = "fde306fc3cefba6979af366639297e5ced2eb9fa0cc11018c04e3e06717fad9b"; Expected = "e35381f715549368251a760adff0f8f9aec12c6d2e6f2556f03d3fe597244dbb"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.Tests\SearchMatchTests.cs"; Baseline = "4783b8fa6b329178359c4ffeac8d55b1f6ca52fdf8f883f83c2f8c67e3d6f4cd"; Expected = "07059ca2f7111183bdb1e2be21b8604623af18638c13eebb03b93eeffa4c8846"; IsNew = $false; Chain = "p3b-globalsearch-v1" }
)

function Get-Sha256([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant()
}

# --- phase 1: verify every baseline before touching anything ---
$drift = @()
foreach ($f in $Files) {
    $dest = Join-Path $RepoRoot $f.Rel
    $src  = Join-Path $FilesDir $f.Rel
    if (-not (Test-Path $src)) {
        Write-Host "REFUSE: package file missing: $($f.Rel)" -ForegroundColor Red
        exit 1
    }
    if ($f.IsNew) {
        if (Test-Path $dest) {
            $curr = Get-Sha256 $dest
            if ($curr -ne $f.Expected) { $drift += "$($f.Rel) (new file already exists with different content)" }
        }
        continue
    }
    if (-not (Test-Path $dest)) {
        $drift += "$($f.Rel) (missing on disk - expected a file to modify)"
        continue
    }
    $curr = Get-Sha256 $dest
    if ($curr -ne $f.Baseline) {
        $hint = ""
        if ($f.Chain) { $hint = " [expected baseline = output of package '$($f.Chain)' - apply that first]" }
        $drift += "$($f.Rel)$hint"
    }
}

if ($drift.Count -gt 0 -and -not $Force) {
    Write-Host "REFUSE: baseline mismatch on $($drift.Count) file(s):" -ForegroundColor Red
    foreach ($d in $drift) { Write-Host "  - $d" -ForegroundColor Red }
    Write-Host ""
    Write-Host "Baselines: GlobalSearch.cs + SearchMatchTests.cs chain on p3b-globalsearch-v1; Persons.razor chains on p2c-unknowns-v1. If drift shows, apply those prior packages first." -ForegroundColor Yellow
    Write-Host "If the drift is intentional (your own edits), re-run with -Force to override." -ForegroundColor Yellow
    exit 1
}
if ($drift.Count -gt 0 -and $Force) {
    Write-Host "WARNING: -Force set, overriding $($drift.Count) baseline mismatch(es)." -ForegroundColor Yellow
}

# --- phase 2: backup + copy + verify ---
$applied = @()
foreach ($f in $Files) {
    $dest = Join-Path $RepoRoot $f.Rel
    $src  = Join-Path $FilesDir $f.Rel
    $destDir = Split-Path -Parent $dest
    if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Path $destDir -Force | Out-Null }
    if ((Test-Path $dest) -and (-not $f.IsNew)) {
        Copy-Item $dest "$dest.bak-p3c" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p3c backups." -ForegroundColor Red
        exit 1
    }
    $applied += $f.Rel
    Write-Host "APPLIED: $($f.Rel)"
}

# --- marker ---
$marker = @{
    package   = $PackageName
    appliedAt = (Get-Date).ToString("o")
    files     = $applied
} | ConvertTo-Json -Depth 4
Set-Content -Path $MarkerPath -Value $marker -Encoding ASCII

Write-Host ""
Write-Host "DONE: $PackageName applied - $($applied.Count) file(s)." -ForegroundColor Green
Write-Host "Next steps:"
Write-Host "  1. Stop CampusGuard.Web and VisionWorker if running (avoids MSB3027 file locks)."
Write-Host "  2. dotnet build CampusGuard.slnx          (expect 0 errors / 0 warnings)"
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 137/137)"
Write-Host "  4. No database changes - person search results now open the People page pre-filtered to that person."
Write-Host "  5. No worker restart needed - web-only. Reload the dashboard, search a student, click the result."
