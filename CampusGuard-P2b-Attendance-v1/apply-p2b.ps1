# apply-p2b.ps1 - CampusGuard P2b: attendance from FORMAL access events only
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p2b marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p2b before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p2b.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p2b-attendance-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p2b.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Application\Attendance\Queries\GetAttendanceProjection.cs"; Baseline = "9ed238ce32a18350c0337e9cf2cf1d0abfe34c88bfa9bcfb1fb7013e986ae96b"; Expected = "2c62d1bb907b0e41939ab021f30d4fad24938f4bc17b585bbd32b1b0d5f57f37"; IsNew = $false; Chain = "attendance-v1" },
    @{ Rel = "CampusGuard.Core\Application\Attendance\Queries\GetAttendanceRange.cs"; Baseline = "5f2a0c85a06e49b26c85ce4cd22b3ba7d4f010beb04bebe43f4b158180ace017"; Expected = "9a7ae373139278c1170d9fe4b0542b405f0a51bcd4320862debbbe936849f993"; IsNew = $false; Chain = "attendance-v1" },
    @{ Rel = "CampusGuard.Core\Application\AccessEvents\Queries\GetEntryExitStats.cs"; Baseline = "d8933a6801b52e9d835b50a966541e9ec887616c9103e8f4fd1d75d21128bff9"; Expected = "70129cf8f08948d29d6a80217614018898c8d8104c9e4baf0b8a8c7195a7ee7c"; IsNew = $false; Chain = "p0-security-v1" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Attendance.razor"; Baseline = "35936900956a18fc35cb606e19fdd83ce988ec3ec138a2e66b7ced7d542edf78"; Expected = "192611a5794e48f8e8ffc909f84d3585d32104b9b1ca53bee3809a718192fb10"; IsNew = $false; Chain = "attendance-v1" },
    @{ Rel = "CampusGuard.Web\Services\EventsRepository.cs"; Baseline = "f115903ec1823986339eb6a540256d6b80a36e973b3a1e82808ace90cc14cbef"; Expected = "31ebdbe8194287aa7dc296f4996016c7ec3ea662ec3a866ed890e01d3fafb63c"; IsNew = $false; Chain = "attendance-v1" },
    @{ Rel = "CampusGuard.Web\Program.cs"; Baseline = "d71fc1415b6dbe636534c1547c6a457edcf25da75464d76cd6322a7719d18b64"; Expected = "2835bce22705d4579ab8a577b2f5d7a6697a462c6020e3c567a795df7c364c0c"; IsNew = $false; Chain = "attendance-v1" },
    @{ Rel = "CampusGuard.Core\Application\Attendance\AttendanceRules.cs"; Baseline = ""; Expected = "031732cfb394f87cce9beb08ea99275608ae35590842deb8ff286a5ba47466f0"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\AttendanceRulesTests.cs"; Baseline = ""; Expected = "927ba7ef4c089edc2284b551292fcb60ac207e41f1a50a236c985586e8f67daa"; IsNew = $true; Chain = "" }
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
    Write-Host "Apply order for this chain: p0 -> P1a -> P1b -> P2a -> P2b (this)." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p2b" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p2b backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 66/66)"
Write-Host "  4. No database schema changes - this package only changes how attendance is COMPUTED and labeled."
