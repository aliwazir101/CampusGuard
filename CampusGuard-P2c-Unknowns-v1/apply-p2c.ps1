# apply-p2c.ps1 - CampusGuard P2c: unknown-person review lifecycle
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p2c marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p2c before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p2c.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p2c-unknowns-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p2c.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Domain\Entities\Entities.cs"; Baseline = "7839a7dce0768a6227fd73156b437b4dc12b161944a3d0da831688ca1bff483b"; Expected = "7ac14bb3705935f874b4f2fbcc7d9dd143e9f6009d0468737a1bc7cd21df90a5"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Core\Domain\Persistence\IFaceDatabase.cs"; Baseline = "1fa53a2615bc43ffbb7db6be4fbbbb540a2a5587b337229378bd0d9a1de8c0c1"; Expected = "baed19b9c29f5dc6875996055152723174642d22e20d2b4877f7223411bf0b16"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\SqliteFaceDatabase.cs"; Baseline = "a991ce124f05cbfabef4ae432b77e025836a9b03877cd805a95b01e3012fdf2a"; Expected = "63bcd06a537c2638cf14aa6a7dcab4f0efb85be6c52ed44306732c52546a96cd"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\PostgreSqlFaceDatabase.cs"; Baseline = "385cf2f3deef285edc833a3bf9a5e8fe2e038b8a1524cf759a8477e7066a2257"; Expected = "7de042cdb9dc3bc4babe582a444a301c1d62a5629d1cba387ee0df857e973c3d"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\MockFaceDatabase.cs"; Baseline = "d536db3f9df9d73a43574236f5be4c2b49886b0bd679c7a99836555f807e268f"; Expected = "3adae114479bad72ff17600771aaeba6bcc5c7aa9304eefb76744f896dfab84f"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.VisionWorker\HostedServices\CameraWorker.cs"; Baseline = "b80f48c837b0fb4284ee237ffd10919772f73f0c2ecd543174e462bf3cc8c7b9"; Expected = "ad11e39f5a4d12ea9138429cb982baf37a446166e1acd37eaed5f07e22f848f3"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Unknowns.razor"; Baseline = "6df80a05ca4bec017280c86c3b8aecac998fcc567a8ad30134f48f69f9348241"; Expected = "6f5ab421f494650cd5236f8e4df755cc460b8dc27c63aad1d7b701e80a96357c"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Persons.razor"; Baseline = "24d55fcbe5b99d73ce7402b087e9d07b6d948cb3db5a0d666e1a47aace6a1b75"; Expected = "fde306fc3cefba6979af366639297e5ced2eb9fa0cc11018c04e3e06717fad9b"; IsNew = $false; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Unknowns\UnknownLifecycle.cs"; Baseline = ""; Expected = "790a6ad71598b1cb2f5cc9b0cb86b356f4b38abfed13a4aca110ab3521923bc1"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Unknowns\Queries\GetUnknownReviewQueue.cs"; Baseline = ""; Expected = "6e355d2caf7bceb7c87870e629a0a01818fd359d1c13edf6cf1caa61ee854110"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Unknowns\Commands\ReviewUnknown.cs"; Baseline = ""; Expected = "d9a920025fff1d55bc4aa3205f2cd092b63bc038da40547a22ec73ab92b9e2b0"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\UnknownLifecycleTests.cs"; Baseline = ""; Expected = "9b64989e738d5d8dc41a2e648d6fd262b3f79dea7643085f5bfaa081a35b313d"; IsNew = $true; Chain = "" }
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
    Write-Host "Baselines = your repo as of the 18-Jul source sync (all packages p0..P2b plus the premium design pass applied)." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p2c" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p2c backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 87/87)"
Write-Host "  4. New UnknownPersons lifecycle columns are added automatically on first run (EnsureColumn / ADD COLUMN IF NOT EXISTS) - no EF migrations, existing data untouched."
Write-Host "  5. Restart the VisionWorker - unknown sightings only start creating review records once the new worker is running."
