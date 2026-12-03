<#
.SYNOPSIS
  Copies the live Data and Enroll folders to a timestamped backup and verifies every file by SHA-256.

.DESCRIPTION
  Refuses to run while ANY CampusGuard process is running (the SQLite database and
  its -wal/-shm files must be copied together while nothing writes them).
  Destination: <BackupRoot>\<Label>-<yyyyMMddTHHmmssZ>\{Data,Enroll}. Writes
  BACKUP.json (source, file list, sizes, SHA-256) and exits non-zero if any copied
  file is missing or differs. Never modifies the source. Prints counts only.

.EXAMPLE
  .\deploy\Backup-LiveData.ps1 -LiveRoot 'D:\CampusGuardDevelopment\LiveRun-20261031-125427' -Label pre-DEP1
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$LiveRoot,
    [string]$BackupRoot = 'D:\CampusGuardData\Backups',
    [string]$Label = 'backup',
    [string]$RuntimeRoot = 'D:\CampusGuardRuntime'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CampusGuard.Common.ps1')
$paths = Get-CgRuntimePaths -RuntimeRoot $RuntimeRoot

$running = @(Get-CgProcesses -Paths $paths)
if ($running.Count -gt 0) {
    $running | Format-Table ProcessId, Name, Path -AutoSize | Out-String | Write-Host
    throw 'CampusGuard processes are running. Stop them before taking a backup.'
}
$sources = @('Data', 'Enroll') | ForEach-Object { Join-Path $LiveRoot $_ }
foreach ($s in $sources) { if (-not (Test-Path -LiteralPath $s -PathType Container)) { throw "Missing source folder: $s" } }

$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
$dest = Join-Path $BackupRoot "$Label-$stamp"
if (Test-Path -LiteralPath $dest) { throw "Backup folder already exists: $dest" }
if (-not $PSCmdlet.ShouldProcess($dest, "Copy and verify $($sources -join ', ')")) { return }

New-Item -ItemType Directory -Force -Path $dest | Out-Null
$entries = New-Object System.Collections.Generic.List[object]
$problems = New-Object System.Collections.Generic.List[string]
foreach ($s in $sources) {
    $name = Split-Path $s -Leaf
    $target = Join-Path $dest $name
    # /E all subfolders, /COPY:DAT data+attributes+timestamps, /DCOPY:T folder times, /R:2 /W:2 bounded retries.
    & robocopy $s $target /E /COPY:DAT /DCOPY:T /R:2 /W:2 /NFL /NDL /NJH /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed for $s (exit $LASTEXITCODE)." }
    foreach ($f in Get-ChildItem -LiteralPath $s -Recurse -File -Force) {
        $rel = $f.FullName.Substring($s.Length + 1)
        $copy = Join-Path $target $rel
        $srcHash = Get-CgSha256 -Path $f.FullName
        if (-not (Test-Path -LiteralPath $copy)) { $problems.Add("missing: $name\$rel"); continue }
        $dstHash = Get-CgSha256 -Path $copy
        if ($srcHash -ne $dstHash) { $problems.Add("hash mismatch: $name\$rel") }
        $entries.Add([ordered]@{ path = "$name\$rel"; size = $f.Length; sha256 = $srcHash })
    }
}
[long]$totalBytes = 0
foreach ($e in $entries) { $totalBytes += [long]$e['size'] }
$manifest = [ordered]@{
    label      = $Label
    createdUtc = (Get-Date).ToUniversalTime().ToString('o')
    source     = $LiveRoot
    files      = $entries.Count
    bytes      = $totalBytes
    verified   = ($problems.Count -eq 0)
    problems   = $problems.ToArray()
    entries    = $entries.ToArray()
}
[System.IO.File]::WriteAllText((Join-Path $dest 'BACKUP.json'), ($manifest | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
Write-CgLauncherLog -Paths $paths -Entry @{ action = 'backup'; destination = $dest; files = $entries.Count; verified = ($problems.Count -eq 0) }
if ($problems.Count -gt 0) {
    $problems | Select-Object -First 20 | ForEach-Object { Write-Host "  $_" }
    throw "Backup verification FAILED ($($problems.Count) problem(s)). Do not proceed. Backup left at $dest for inspection."
}
Write-Host "Backup verified: $($entries.Count) files, $([math]::Round($manifest.bytes / 1MB, 1)) MB -> $dest"
[pscustomobject]@{ Destination = $dest; Files = $entries.Count; Verified = $true }
