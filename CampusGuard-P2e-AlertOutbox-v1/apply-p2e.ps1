# apply-p2e.ps1 - CampusGuard P2e: alert outbox retry + live rule refresh
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p2e marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p2e before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p2e.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p2e-alertoutbox-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p2e.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Domain\Entities\Entities.cs"; Baseline = "14368922b90ad849e1532c9fa766ab35ac52a4b04300830ad4e13ef2786bc453"; Expected = "816948055ec1e883a0f08e04694c2c05a8abffb2eac8815686ad3f8c82b7ff58"; IsNew = $false; Chain = "p2d-platewatch-v1" },
    @{ Rel = "CampusGuard.Core\Domain\Persistence\IFaceDatabase.cs"; Baseline = "3219b5553aa1a6b91ed1f5c2ea1001290401be616babe5496bae2d2ca57b1615"; Expected = "41b60bbf51a8b89411532c8bf46a5646648324d6c87c421cff0f50d8386e1882"; IsNew = $false; Chain = "p2d-platewatch-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\SqliteFaceDatabase.cs"; Baseline = "33f0900f5cb4edb2080c07f510a573731008016edba3ce463a66f7f7ea088ce1"; Expected = "ee65d966ced5cf53c70bb46b32a3e735b443176d4028cdedf30caa04eb4d6990"; IsNew = $false; Chain = "p2d-platewatch-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\PostgreSqlFaceDatabase.cs"; Baseline = "7e655fb294e227b34c3e8782fabac8651a5129b61c21a46482e312e0153d9d9e"; Expected = "8411cc5fbd9abe25e61a4872b036df463ce14f839c1881a0902d0b1f984b51cc"; IsNew = $false; Chain = "p2d-platewatch-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\MockFaceDatabase.cs"; Baseline = "85eb52e285eb1e49d1796451b15d88bc0c397f70c9371853cd64e27f565caf17"; Expected = "bdd61b26a3af9ede90930d4991d6bfc0ca0a158f0a8edc129262ff815738f8b2"; IsNew = $false; Chain = "p2d-platewatch-v1" },
    @{ Rel = "CampusGuard.VisionWorker\Notifications\AlertNotificationService.cs"; Baseline = "32765cdd00c225abe0e66811c5ccc4ac4b4cf19dbb08563b6a1356216b04448d"; Expected = "f18e0b462b2de3ebade1e2095aefc2c7583572727b482df6c95586f77e33f0b7"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.VisionWorker\Notifications\AlertSettings.cs"; Baseline = "3ae51f8818467f11ba36bb3ce2e3041bbab9b8a7643bd6eb2bc41fc395e0b693"; Expected = "d39b060480bf57d9f52b77029d819144530ec9adb89ec78dcc4b93ca90214855"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.VisionWorker\Program.cs"; Baseline = "43fa519c47059ef16cfa715be1086a3069260045ec2798336dd4d622e76fc8a2"; Expected = "e5626579efdfeb354303b529a0708aebe98d5f2cb4855add7e36d5435564f977"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Tests\CampusGuard.Tests.csproj"; Baseline = "7a9ca8ad45f2e7648043d83ef78299e42ccdcbf468dad38dc4fb1cac71d46b56"; Expected = "6d5c99ede3a0c3a9f392291f08004f1d37e254c24fe0173a6bf9d3abd88233dc"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.VisionWorker\HostedServices\AlertRetryService.cs"; Baseline = ""; Expected = "0260d3ca51022814efe8cbd48d86f7f19aa645db5065adadf3e9bf274485d315"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\AlertRetryBackoffTests.cs"; Baseline = ""; Expected = "6986ce6f85eff6978f3c2a727459cf4f528eb054468d8677d38d2f95f87ede1e"; IsNew = $true; Chain = "" }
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
    Write-Host "Baselines = your repo with P2c + P2d applied. The 5 DB/entity files chain on p2d-platewatch-v1; apply P2c then P2d first if drift shows here." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p2e" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p2e backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 119/119)"
Write-Host "  4. NotificationLog outbox columns are added automatically on first run (EnsureColumn / ADD COLUMN IF NOT EXISTS) - no EF migrations, existing data untouched."
Write-Host "  5. Restart the VisionWorker - the new AlertRetryService loop and live rule-refresh only take effect once the new worker is running."
