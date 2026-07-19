# apply-p2a.ps1 - CampusGuard P2a: database-backed Visitors workflow
# Guarded whole-file-replace apply script (pure ASCII).
# - SKIPs if the p2a marker is already present.
# - REFUSEs on any baseline hash mismatch (with chain hints).
# - Backs up every replaced file as <name>.bak-p2a before copying.
# - Verifies every copied file against its expected hash afterwards.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p2a.ps1   (add -Force to override drift REFUSE)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p2a-visitors-v1"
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
    Write-Host "REFUSE: 'files' folder not found next to apply-p2a.ps1. Extract the full zip first." -ForegroundColor Red
    exit 1
}

$Files = @(
    @{ Rel = "CampusGuard.Core\Domain\Entities\Entities.cs"; Baseline = "87f63a40c4d4f3cf1ff7ceceabc880ff7e2eb70e6f491b379dfc1b61f414c9de"; Expected = "7839a7dce0768a6227fd73156b437b4dc12b161944a3d0da831688ca1bff483b"; IsNew = $false; Chain = "p1b-evidence-v1" },
    @{ Rel = "CampusGuard.Core\Domain\Persistence\IFaceDatabase.cs"; Baseline = "c8c58eb6cd76bcf591bdf726d09e44ad399f9c62fcdd974efc4da12c23226fcd"; Expected = "1fa53a2615bc43ffbb7db6be4fbbbb540a2a5587b337229378bd0d9a1de8c0c1"; IsNew = $false; Chain = "p1a-credentials-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\SqliteFaceDatabase.cs"; Baseline = "7eda26bc8a5cdc24fdd482a1af79796dd2be3ba8165d14d0687afa3cecad0cb6"; Expected = "a991ce124f05cbfabef4ae432b77e025836a9b03877cd805a95b01e3012fdf2a"; IsNew = $false; Chain = "p1b-evidence-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\PostgreSqlFaceDatabase.cs"; Baseline = "22dde940d599d9eb3ef85568d6fee643f09e850ada8d6b6063a99ce3868db2a1"; Expected = "385cf2f3deef285edc833a3bf9a5e8fe2e038b8a1524cf759a8477e7066a2257"; IsNew = $false; Chain = "p1b-evidence-v1" },
    @{ Rel = "CampusGuard.Infrastructure\Persistence\MockFaceDatabase.cs"; Baseline = "b0c6cd3b1651c84fd5b788e550cc1385ccddc9b4c3546891a8f2333f29eb50b2"; Expected = "d536db3f9df9d73a43574236f5be4c2b49886b0bd679c7a99836555f807e268f"; IsNew = $false; Chain = "p1a-credentials-v1" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Visitors.razor"; Baseline = "4b28fe7915ee5f086aed94681e1c496ae477e1575bd6597e565646f6c82bedd8"; Expected = "907cbe72948ad50224c2fcba9b921b1ec7035917b1567c65fd22cd4280312661"; IsNew = $false; Chain = "p0-security-v1" },
    @{ Rel = "CampusGuard.Core\Application\Visitors\VisitorWorkflow.cs"; Baseline = ""; Expected = "03dfa6cead90b56a7a858cd003a41529ce0f936119bef7a310ed9c730cfd38f0"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Visitors\Queries\GetVisitors.cs"; Baseline = ""; Expected = "7f2386d6ebd0093f5e3d2624091953450d0a6bdec11e410486be965e6670cc3a"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Visitors\Commands\RegisterVisitor.cs"; Baseline = ""; Expected = "2f432f995c668ee0552f5c1b67a7c35c4ef426ef6a52d6722449be1657a4ef60"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Core\Application\Visitors\Commands\UpdateVisitorStatus.cs"; Baseline = ""; Expected = "4a39d8b5629375f055fd73aaa5b310207d6356709b7783275c28df6031f7ff1a"; IsNew = $true; Chain = "" },
    @{ Rel = "CampusGuard.Tests\VisitorWorkflowTests.cs"; Baseline = ""; Expected = "48586f8f16ea8edcaf86655e6aaf545ad7bf765b2e08e1be9433a2037e52d5d1"; IsNew = $true; Chain = "" }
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
    Write-Host "Apply order for this chain: p0 -> P1a (credentials) -> P1b (evidence) -> P2a (this)." -ForegroundColor Yellow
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
        Copy-Item $dest "$dest.bak-p2a" -Force
    }
    Copy-Item $src $dest -Force
    (Get-Item $dest).LastWriteTime = Get-Date
    $post = Get-Sha256 $dest
    if ($post -ne $f.Expected) {
        Write-Host "ERROR: post-copy hash mismatch on $($f.Rel) - restore from .bak-p2a backups." -ForegroundColor Red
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
Write-Host "  3. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 51/51)"
Write-Host "  4. Start the Web dashboard - the Visitors table is created automatically on first run."
