# apply-p3a.ps1 - CampusGuard P3a: remove dead .NET-template scaffolding
# Guarded REMOVAL script (pure ASCII). Unlike the additive packages this
# DELETES files, so it is doubly careful:
#   - SKIPs if the p3a marker is already present.
#   - VERIFIES the SHA-256 of each guarded file before deleting it, so a
#     product file that happens to share a path can never be removed by
#     mistake (REFUSE on mismatch unless -Force).
#   - Backs up everything it removes under .\_p3a-removed-backup\ first.
#   - Edits CampusGuard.slnx to drop the CampusGuard.API project line.
# Usage:  powershell -ExecutionPolicy Bypass -File .\apply-p3a.ps1   (add -Force to override a hash mismatch)

param([switch]$Force)
$ErrorActionPreference = "Stop"

$PackageName = "p3a-cleanup-v1"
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
    exit 1
}
Write-Host "Repo root: $RepoRoot"

$MarkerPath = Join-Path $RepoRoot $MarkerName
if (Test-Path $MarkerPath) {
    Write-Host "SKIP: marker $MarkerName already present - cleanup was applied before. Nothing changed." -ForegroundColor Yellow
    exit 0
}

# Files individually hash-verified before deletion (product-risk guard).
$GuardedFiles = @(
    @{ Rel = "CampusGuard.Web\Components\Pages\Counter.razor"; Sha = "779f65d35e2683a6be0a75bdcfb898e1a24bc1d2ed3cfe40269a86ba685f2df9" },
    @{ Rel = "CampusGuard.Web\Components\Pages\Weather.razor"; Sha = "9785353b05c2779c01380729e0a638a43074244dcf8b8a8a3b284ea03893d2ab" },
    @{ Rel = "CampusGuard.API\Program.cs";                     Sha = "190fc07661dbb7407468cbb9349528d87e84db24440e8eea12de66b67ab0f9ef" }
)

# The whole API project folder is removed (verified via its Program.cs above).
$RemoveDirs  = @("CampusGuard.API")
$RemoveFiles = @(
    "CampusGuard.Web\Components\Pages\Counter.razor",
    "CampusGuard.Web\Components\Pages\Weather.razor"
)

function Get-Sha256([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant()
}

# --- phase 1: verify guards ---
$drift = @()
foreach ($g in $GuardedFiles) {
    $p = Join-Path $RepoRoot $g.Rel
    if (-not (Test-Path $p)) {
        Write-Host "NOTE: $($g.Rel) already absent - nothing to remove there." -ForegroundColor Yellow
        continue
    }
    $curr = Get-Sha256 $p
    if ($curr -ne $g.Sha) {
        $drift += "$($g.Rel) (content differs from the known .NET-template file - not the expected scaffold)"
    }
}
if ($drift.Count -gt 0 -and -not $Force) {
    Write-Host "REFUSE: $($drift.Count) file(s) did not match the expected template scaffold:" -ForegroundColor Red
    foreach ($d in $drift) { Write-Host "  - $d" -ForegroundColor Red }
    Write-Host "These files may have been edited into something real. Re-run with -Force only if you are sure." -ForegroundColor Yellow
    exit 1
}
if ($drift.Count -gt 0 -and $Force) {
    Write-Host "WARNING: -Force set, removing $($drift.Count) file(s) despite hash mismatch." -ForegroundColor Yellow
}

# --- phase 2: backup everything we are about to remove ---
$BackupRoot = Join-Path $RepoRoot "_p3a-removed-backup"
New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null

foreach ($rel in $RemoveFiles) {
    $src = Join-Path $RepoRoot $rel
    if (Test-Path $src) {
        $dest = Join-Path $BackupRoot $rel
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item $src $dest -Force
    }
}
foreach ($dir in $RemoveDirs) {
    $src = Join-Path $RepoRoot $dir
    if (Test-Path $src) {
        $dest = Join-Path $BackupRoot $dir
        Copy-Item $src $dest -Recurse -Force
    }
}
Write-Host "Backed up removed items to: $BackupRoot"

# --- phase 3: remove ---
$removed = @()
foreach ($rel in $RemoveFiles) {
    $src = Join-Path $RepoRoot $rel
    if (Test-Path $src) { Remove-Item $src -Force; $removed += $rel }
}
foreach ($dir in $RemoveDirs) {
    $src = Join-Path $RepoRoot $dir
    if (Test-Path $src) { Remove-Item $src -Recurse -Force; $removed += "$dir\ (folder)" }
}

# --- phase 4: drop the API project from the solution ---
$slnxPath = Join-Path $RepoRoot "CampusGuard.slnx"
$slnx = Get-Content -Raw -Path $slnxPath
$apiLinePattern = '(?m)^\s*<Project Path="CampusGuard\.API/CampusGuard\.API\.csproj"\s*/>\r?\n'
if ($slnx -match $apiLinePattern) {
    $slnx = [regex]::Replace($slnx, $apiLinePattern, "")
    Set-Content -Path $slnxPath -Value $slnx -NoNewline
    $removed += "CampusGuard.slnx (API project line)"
    Write-Host "Removed the CampusGuard.API project line from the solution."
} else {
    Write-Host "NOTE: API project line not found in the solution (already removed)." -ForegroundColor Yellow
}

# --- marker ---
$marker = @{
    package   = $PackageName
    appliedAt = (Get-Date).ToString("o")
    removed   = $removed
    backup    = "_p3a-removed-backup"
} | ConvertTo-Json -Depth 4
Set-Content -Path $MarkerPath -Value $marker -Encoding ASCII

Write-Host ""
Write-Host "DONE: $PackageName applied - removed $($removed.Count) item(s)." -ForegroundColor Green
Write-Host "Next steps:"
Write-Host "  1. dotnet build CampusGuard.slnx          (expect 0 errors / 0 warnings)"
Write-Host "  2. dotnet test CampusGuard.Tests\CampusGuard.Tests.csproj   (expect 119/119)"
Write-Host "  3. Removed: the /counter and /weather template pages and the unused CampusGuard.API project."
Write-Host "  4. A backup of everything removed is in _p3a-removed-backup\ (delete it once you are happy; it is git-ignored-safe to keep too)."
Write-Host "  5. Rollback: copy items back from _p3a-removed-backup\, restore the API line in CampusGuard.slnx, delete the marker."
