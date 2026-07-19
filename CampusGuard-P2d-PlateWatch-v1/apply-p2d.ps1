# apply-p2d.ps1 - CampusGuard P2d: plate watchlist JSON -> database
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p2d marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p2d before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p2d.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p2d-platewatch-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p2d.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Domain\Entities\Entities.cs"; Baseline = "7ac14bb3705935f874b4f2fbcc7d9dd143e9f6009d0468737a1bc7cd21df90a5"; Expected = "14368922b90ad849e1532c9fa766ab35ac52a4b04300830ad4e13ef2786bc453"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.Core\Domain\Persistence\IFaceDatabase.cs"; Baseline = "baed19b9c29f5dc6875996055152723174642d22e20d2b4877f7223411bf0b16"; Expected = "3219b5553aa1a6b91ed1f5c2ea1001290401be616babe5496bae2d2ca57b1615"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\SqliteFaceDatabase.cs"; Baseline = "63bcd06a537c2638cf14aa6a7dcab4f0efb85be6c52ed44306732c52546a96cd"; Expected = "33f0900f5cb4edb2080c07f510a573731008016edba3ce463a66f7f7ea088ce1"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\PostgreSqlFaceDatabase.cs"; Baseline = "7de042cdb9dc3bc4babe582a444a301c1d62a5629d1cba387ee0df857e973c3d"; Expected = "7e655fb294e227b34c3e8782fabac8651a5129b61c21a46482e312e0153d9d9e"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\MockFaceDatabase.cs"; Baseline = "3adae114479bad72ff17600771aaeba6bcc5c7aa9304eefb76744f896dfab84f"; Expected = "85eb52e285eb1e49d1796451b15d88bc0c397f70c9371853cd64e27f565caf17"; IsNew = $false; Chain = "p2c-unknowns-v1" },
    @{ Rel = "CampusGuard.VisionWorker\Plates\PlateWatchlistService.cs"; Baseline = "5ac4be52e28b22d9039b509ae85d5a36979924e5601d0fe7f6416e532eb17115"; Expected = "a558c6495d4f6eb4309e9cc24bc6f96fce81c8c4beb6a4d6213e1da1acec1645"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.VisionWorker\Configuration\RecognitionSettings.cs"; Baseline = "3fee05d8ed6da63ed8ac6aafc01671ac2d65322539de87fdfde32adbe3aeb34c"; Expected = "04b5faeb48977934ddbfb859668829c9cba4e24f9f593e86f0547bb11c527ae6"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Vehicles.razor"; Baseline = "856180dc729085dc91326fdedba16781ab76228e25f2dc91a576b87cad358c40"; Expected = "b1128edb9c870f8784e171681a7ddb7222463c44bbdff944fa28609b3aa88707"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Vehicles\PlateWatchRules.cs"; Baseline = ""; Expected = "6ca24882001ee6d4463f4bcd59ab59c6e66be8cec7d210465540a111e42ad950"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Vehicles\Queries\GetPlateWatch.cs"; Baseline = ""; Expected = "0500dab757d48ddb785ee265ee0e7c4b166eaf4ff14c02bc86b2bcbd018a699f"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Vehicles\Commands\ManagePlateWatch.cs"; Baseline = ""; Expected = "5f993aa77010b6edb59bdc58babee31d5e4bb8b7e2aa0646ac619101d65209cf"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\PlateWatchRulesTests.cs"; Baseline = ""; Expected = "76896775537d360af7fc27cc2c6bd7bbc3a5b585bb504402df540c6823d0b4c4"; IsNew = $true; Chain = "" }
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
    Write-Host "Baselines = your repo with p2c-unknowns-v1 applied (18-Jul sync + P2c). Apply P2c first if you have not." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p2d" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p2d backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 110/110)"
Write-Host "  4. The PlateWatchlist table is created automatically on first run (CREATE TABLE IF NOT EXISTS) - no EF migrations, existing data untouched."
Write-Host "  5. Restart the VisionWorker - it now reads the watchlist from the DATABASE, and will import + retire a legacy PlateWatchlist.json ONCE if one exists."
