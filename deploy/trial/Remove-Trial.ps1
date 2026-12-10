<#
.SYNOPSIS
  Removes the CampusGuard trial from this PC completely and writes a deletion confirmation.

.DESCRIPTION
  TRIAL-1. Run as administrator. After you type DELETE it:
    - stops the trial's programs (Ctrl+C first; a program that does not stop within
      -StopTimeoutSeconds is ended, but only one running from the trial folder);
    - puts back the power settings Install-Trial recorded, if it changed them;
    - deletes the whole trial folder: programs, settings, keys, the database, the
      enrolment photos, the camera snapshots and the logs (junctions or links inside
      it are removed without following them);
    - checks that the folder is gone and that no trial program is running;
    - prints a deletion confirmation (date and time, computer name, folder, number of
      files, total size; no names or pictures) and saves it as a text file in
      -ReceiptFolder (default: this user's Desktop).
  Only a folder with a valid trial.json is touched; KUST folders are refused from the
  path alone. Nothing is deleted until DELETE is typed.

.EXAMPLE
  .\Remove-Trial.ps1
.EXAMPLE
  .\Remove-Trial.ps1 -TrialRoot C:\CampusGuardTrial -ReceiptFolder E:\
#>
[CmdletBinding()]
param(
    [string]$TrialRoot,
    # Where the confirmation text file is saved. Default: this user's Desktop.
    [string]$ReceiptFolder,
    # DELETE given here skips the question (rehearsals). Anything else deletes nothing.
    [string]$TypedConfirmation,
    [int]$StopTimeoutSeconds = 60
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
. (Join-Path $PSScriptRoot 'CampusGuard.Trial.ps1')

# ---- What is removed, and the checks before anything happens ---------------------
$root = Resolve-CgTrialRoot -TrialRoot $TrialRoot -ScriptRoot $PSScriptRoot
$marker = Read-CgTrialMarker -Root $root
$layout = Get-CgTrialLayout -Root $root
Assert-CgTrialElevated -What 'Remove-Trial'
if (([System.IO.File]::GetAttributes($root) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw "$root is a junction or symbolic link, not a trial folder. Nothing was deleted."
}
if (-not $ReceiptFolder) { $ReceiptFolder = [Environment]::GetFolderPath('Desktop') }
if (-not $ReceiptFolder -or -not (Test-Path -LiteralPath $ReceiptFolder -PathType Container)) {
    throw "The folder for the deletion confirmation does not exist: '$ReceiptFolder'. Give an existing folder with -ReceiptFolder. Nothing was deleted."
}
$ReceiptFolder = Get-CgTrialFullPath $ReceiptFolder
if ((Test-CgTrialSamePath $ReceiptFolder $root) -or (Test-CgTrialInside $ReceiptFolder $root)) {
    throw 'The deletion confirmation must be saved outside the trial folder (-ReceiptFolder). Nothing was deleted.'
}
$port = [int]$marker.port
$stats = Get-CgTrialFolderStats -Root $root
$running = @(Get-CgTrialAppProcesses -Layout $layout)

Write-Host 'CampusGuard trial removal'
Write-Host "  Folder:   $root"
Write-Host "  Contents: $($stats.Files) files, $(Format-CgTrialSize $stats.Bytes): the programs, settings, keys, the database,"
Write-Host '            enrolment photos, camera snapshots and logs.'
if ($running.Count -gt 0) { Write-Host "  Running:  $(($running | ForEach-Object { "$($_.Role) (PID $($_.ProcessId))" }) -join ', '); stopped first." }
Write-Host '  Everything in this folder is deleted for good. This cannot be undone.' -ForegroundColor Yellow
$answer = if ($PSBoundParameters.ContainsKey('TypedConfirmation')) { $TypedConfirmation } else { Read-Host 'Type DELETE (capital letters) to remove the trial, or anything else to cancel' }
if ($answer -cne 'DELETE') {
    Write-Host 'Cancelled. Nothing was deleted.'
    exit 1
}

# The folder cannot be deleted while this window (or this process) is inside it.
$parent = Split-Path -Parent $root
$here = $PWD.ProviderPath
if ($PWD.Provider.Name -eq 'FileSystem' -and ((Test-CgTrialSamePath $here $root) -or (Test-CgTrialInside $here $root))) {
    Set-Location -LiteralPath $parent
    Write-Host "This window is now in $parent."
}
if ((Test-CgTrialSamePath ([Environment]::CurrentDirectory) $root) -or (Test-CgTrialInside ([Environment]::CurrentDirectory) $root)) {
    [Environment]::CurrentDirectory = $parent
}

# ---- 1. Stop the trial programs ---------------------------------------------------
if ($running.Count -gt 0) {
    Write-Host 'Stopping the trial programs (up to a minute)...'
    $stop = Join-Path $script:CgTrialDeployDir 'Stop-CampusGuard.ps1'
    [void]@(& $stop -RuntimeRoot $root -TimeoutSeconds $StopTimeoutSeconds 6>$null)
    foreach ($p in @(Get-CgTrialAppProcesses -Layout $layout)) {
        # Re-identify right before acting: the same PID, still the trial's own program.
        $now = Get-CimInstance Win32_Process -Filter "ProcessId=$($p.ProcessId)"
        if ($now -and $now.ExecutablePath -and (Test-CgTrialInside $now.ExecutablePath $root)) {
            Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
            Write-Host "  $($p.Role) (PID $($p.ProcessId)) did not stop within $StopTimeoutSeconds s and was ended."
        }
    }
    $deadline = (Get-Date).AddSeconds(15)
    while (@(Get-CgTrialAppProcesses -Layout $layout).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    $left = @(Get-CgTrialAppProcesses -Layout $layout)
    if ($left.Count -gt 0) {
        throw "Trial programs are still running (PID $(($left | ForEach-Object { $_.ProcessId }) -join ', ')). Nothing was deleted. Restart the PC, then run Remove-Trial.ps1 again."
    }
    Write-Host '  Stopped.'
}

# ---- 2. Power settings -------------------------------------------------------------
$powerNote = 'Not changed by the trial.'
if (Test-Path -LiteralPath $layout.PowerFile -PathType Leaf) {
    try {
        $recorded = Get-Content -LiteralPath $layout.PowerFile -Raw | ConvertFrom-Json
        $powerNote = Restore-CgTrialPowerSettings -Recorded $recorded
        if ($powerNote -like 'Power settings were not changed*') { $powerNote = 'Not changed by the trial.' }
    } catch {
        $powerNote = "NOT restored ($($_.Exception.Message)). Set sleep again in Settings > System > Power & sleep."
    }
}
Write-Host "Power settings: $powerNote"

# ---- 3. Delete the folder ---------------------------------------------------------------
function Remove-CgTrialEntries {
    # Deletes the folder's content, trial.json and power-settings.json last (so a second
    # run still recognises the folder after a partial failure), then the folder itself.
    # Links are removed first and never followed. Returns the errors.
    param([string]$Root)
    $errors = New-Object System.Collections.Generic.List[string]
    foreach ($link in @(Find-CgTrialReparsePoints -Root $Root)) {
        try { if ([System.IO.Directory]::Exists($link)) { [System.IO.Directory]::Delete($link) } else { [System.IO.File]::Delete($link) } }
        catch { $errors.Add("${link}: $($_.Exception.Message)") }
    }
    if ($errors.Count -gt 0) { return $errors.ToArray() }   # never recurse while a link may remain
    foreach ($file in @(Get-ChildItem -LiteralPath $Root -Recurse -Force -File)) {
        if ($file.IsReadOnly) { try { $file.IsReadOnly = $false } catch { } }
    }
    $last = @('trial.json', 'power-settings.json')
    foreach ($entry in @((New-Object System.IO.DirectoryInfo($Root)).GetFileSystemInfos() | Where-Object { $last -notcontains $_.Name.ToLowerInvariant() })) {
        try {
            if ($entry -is [System.IO.DirectoryInfo]) { [System.IO.Directory]::Delete($entry.FullName, $true) } else { [System.IO.File]::Delete($entry.FullName) }
        } catch { $errors.Add("$($entry.FullName): $($_.Exception.Message)") }
    }
    if ($errors.Count -gt 0) { return $errors.ToArray() }
    try {
        foreach ($name in $last) { $f = Join-Path $Root $name; if ([System.IO.File]::Exists($f)) { [System.IO.File]::Delete($f) } }
        [System.IO.Directory]::Delete($Root, $false)
    } catch { $errors.Add("$($Root): $($_.Exception.Message)") }
    return $errors.ToArray()
}

Write-Host 'Deleting the trial folder...'
$errors = @(Remove-CgTrialEntries -Root $root)
if ($errors.Count -gt 0 -and (Test-Path -LiteralPath $root)) {
    # A file the apps created with a narrower ACL: take ownership inside the trial folder
    # only, give Administrators full control, and try once more.
    Write-Host '  Some files were protected; taking ownership of the trial folder and trying again...'
    & {
        $ErrorActionPreference = 'Continue'
        & takeown.exe /F $root /R /A /D Y 2>&1 | Out-Null
        & icacls.exe $root /grant '*S-1-5-32-544:(OI)(CI)F' /T /C /Q 2>&1 | Out-Null
    }
    $errors = @(Remove-CgTrialEntries -Root $root)
}

# ---- 4. Verify ------------------------------------------------------------------------------
$folderGone = -not (Test-Path -LiteralPath $root)
$leftPrograms = @(Get-CgProcesses -Paths (Get-CgRuntimePaths -RuntimeRoot $root -ConfigName $script:CgTrialConfigName) | Where-Object { $_.Managed })
$portFree = Test-CgPortFree -Port $port
if (-not $folderGone -or $leftPrograms.Count -gt 0) {
    $remaining = Get-CgTrialFolderStats -Root $root
    Write-Host ''
    Write-Host "Removal is NOT complete: $($remaining.Files) files remain in $root$(if ($leftPrograms.Count) { "; trial programs still running (PID $(($leftPrograms | ForEach-Object { $_.ProcessId }) -join ', '))" })." -ForegroundColor Red
    foreach ($e in @($errors | Select-Object -First 5)) { Write-Host "  $e" -ForegroundColor Red }
    Write-Host 'Close every window or program that uses the folder (File Explorer, Notepad), then run Remove-Trial.ps1 again' -ForegroundColor Red
    Write-Host "(from the kit: .\Remove-Trial.ps1 -TrialRoot '$root'). If it still fails, restart the PC and run it again." -ForegroundColor Red
    exit 1
}

# ---- 5. The deletion confirmation ---------------------------------------------------------
$when = Get-Date
$invariant = [System.Globalization.CultureInfo]::InvariantCulture
$lines = @(
    'CampusGuard trial - deletion confirmation',
    '=========================================',
    ('Date and time:   {0} (local time; {1} UTC)' -f $when.ToString('dddd d MMMM yyyy, HH:mm:ss', $invariant), $when.ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss', $invariant)),
    "Computer:        $env:COMPUTERNAME",
    "Folder deleted:  $root",
    ('Files deleted:   {0}' -f $stats.Files.ToString('N0', $invariant)),
    ('Total size:      {0} ({1} bytes)' -f (Format-CgTrialSize $stats.Bytes), $stats.Bytes.ToString('N0', $invariant)),
    '',
    'The folder held the CampusGuard programs and settings, the encryption keys, the',
    'database (people registered, sightings), the enrolment photos, the camera',
    'snapshots and the logs. Video clips were not recorded in this trial.',
    '',
    'Checks after deletion:',
    ('  {0,-37}{1}' -f 'Folder still exists:', 'no'),
    ('  {0,-37}{1}' -f 'CampusGuard trial programs running:', 'none'),
    ('  {0,-37}{1}' -f "Dashboard port ${port}:", $(if ($portFree) { 'free' } else { 'in use by another program' })),
    "Power settings:  $powerNote",
    '',
    'Not covered by this removal: anything saved outside the trial folder, such as',
    'files downloaded or exported with the browser, and the browser''s own history',
    '(the dashboard was to be used in an InPrivate window only).'
)
$receipt = ($lines -join "`r`n") + "`r`n"
$name = 'CampusGuard-trial-removal-' + $when.ToString('yyyyMMdd-HHmmss', $invariant)
$receiptFile = Join-Path $ReceiptFolder "$name.txt"
for ($i = 2; Test-Path -LiteralPath $receiptFile; $i++) { $receiptFile = Join-Path $ReceiptFolder "$name-$i.txt" }
[System.IO.File]::WriteAllText($receiptFile, $receipt, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Write-Host $receipt
Write-Host "The trial is removed. This confirmation is saved as $receiptFile" -ForegroundColor Green

# The kit holds no data or secrets, but a copy on this PC's disk should go too.
$kitRoot = Get-CgTrialFullPath $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $kitRoot 'KIT.json')) {
    $drive = New-Object System.IO.DriveInfo($kitRoot.Substring(0, 1))
    if ($drive.DriveType -eq [System.IO.DriveType]::Fixed) {
        Write-Host "The kit folder $kitRoot is on this PC's disk. It holds no data or secrets; delete it when the trial is over." -ForegroundColor Yellow
    }
} else {
    Write-Host 'If you copied the kit folder onto this PC, delete it too (it holds no data or secrets).'
}
