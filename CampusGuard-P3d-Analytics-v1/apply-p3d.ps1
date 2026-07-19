# apply-p3d.ps1 - CampusGuard P3d: analytics dashboard (/analytics)
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p3d marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p3d before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p3d.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p3d-analytics-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p3d.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Application\Analytics\Queries\GetAnalytics.cs"; Baseline = ""; Expected = "7fbcebbcded3be89b1f78eea0c8c6f2e2dc3157af4c07856a5f25045ae222111"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\AnalyticsAggregatorTests.cs"; Baseline = ""; Expected = "a473dfeaf2aaa1c6583bc01ec8dc46a54cbe365d676ea11bbc96f3a7529c0819"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Analytics.razor"; Baseline = ""; Expected = "198f9fdbb9a10530da81ea3b624b097ec1eea87c95d842b1cf1895f92e948462"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Web\Components\Layout\NavMenu.razor"; Baseline = "f77171cc46c01e82f1ab52a6f8391e84c6081b97c7864236e6d78ef0ae91b8b5"; Expected = "535df911b324ebab6a0cad6c6b798fe070d905d67286ced442623b28056d8232"; IsNew = $false; Chain = "" }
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
    Write-Host "Baseline: NavMenu.razor is from your current repo (post-sync). The three new files are additive. If NavMenu drift shows, a newer design edit landed on it." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p3d" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p3d backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 147/147)"
Write-Host "  4. No database changes - the analytics page reads existing access-log data. New route: /analytics (also in the sidebar)."
Write-Host "  5. No worker restart needed - web-only. Reload, open Analytics from the sidebar."
