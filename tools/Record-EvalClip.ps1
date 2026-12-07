<#
.SYNOPSIS
  Records one evaluation clip from a camera's main stream into an evaluation dataset (REC-1 R3).

.DESCRIPTION
  Keeps the camera's own video bytes (ffmpeg -c copy, no re-encoding, the camera's own frame rate) and writes
  D:\CampusGuardData\Eval\datasets\<Dataset>\clips\<Camera>\<ClipId>.mkv. Nothing else is written.

  The camera address (with its password) is asked at a masked prompt, or passed as a SecureString with -Address
  so one session types it once. It is never printed, logged or saved. ffmpeg runs with -loglevel quiet: at
  -loglevel error it prints the whole address, password included, when a connection fails. The price is a
  silent failure: the script then says that nothing was recorded. While a clip records, the address is part of
  the ffmpeg command line, visible in Task Manager on this PC only.

  Never retries: after two or three failures wait a few minutes (Dahua cameras lock out after bad sign-ins).

.EXAMPLE
  $cam = Read-Host 'Camera address' -AsSecureString
  .\tools\Record-EvalClip.ps1 -Dataset kust-2026-12 -Camera GATE -ClipId GATE_S07_day_C2 -Seconds 30 -Address $cam
  Remove-Variable cam
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Dataset,
    [Parameter(Mandatory = $true)][string]$Camera,
    [Parameter(Mandatory = $true)][string]$ClipId,
    [Parameter(Mandatory = $true)][ValidateRange(1, 600)][int]$Seconds,
    [System.Security.SecureString]$Address,
    [string]$EvalRoot = 'D:\CampusGuardData\Eval'
)

$ErrorActionPreference = 'Stop'

if ($Dataset -notmatch '^[A-Za-z0-9_\-]{1,60}$') { throw 'Dataset must be letters, digits, _ or -.' }
if ($Camera -cnotmatch '^[A-Z][A-Z0-9_]{0,23}$') { throw 'Camera must be the camera_code from cameras.csv (capitals and digits).' }
if ($ClipId -notmatch '^[A-Za-z0-9_\-]{1,80}$') { throw 'ClipId must be letters, digits, _ or -.' }

$datasetRoot = Join-Path (Join-Path $EvalRoot 'datasets') $Dataset
if (-not (Test-Path -LiteralPath (Join-Path $datasetRoot 'clips.csv'))) {
    throw "No dataset at $datasetRoot (clips.csv missing). Create the dataset folder and its CSV files first."
}

$clipFolder = Join-Path (Join-Path $datasetRoot 'clips') $Camera
$outputFile = Join-Path $clipFolder ($ClipId + '.mkv')
if (Test-Path -LiteralPath $outputFile) { throw "$outputFile already exists. Choose a new take number." }
if (-not (Get-Command ffmpeg -ErrorAction SilentlyContinue)) { throw 'ffmpeg is not on PATH.' }
New-Item -ItemType Directory -Force -Path $clipFolder | Out-Null

if ($null -eq $Address) { $Address = Read-Host 'Camera address' -AsSecureString }
$plainAddress = [Net.NetworkCredential]::new('', $Address).Password
try {
    if ($plainAddress -notlike 'rtsp://*') { throw 'The address must start with rtsp:// (it is not shown here).' }
    Write-Host "Recording $Seconds s to $outputFile (press q to stop early)..."
    $ffmpegArgs = @('-hide_banner', '-loglevel', 'quiet', '-stats', '-rtsp_transport', 'tcp', '-i', $plainAddress,
        '-map', '0:v:0', '-c', 'copy', '-t', [string]$Seconds, $outputFile)
    & ffmpeg @ffmpegArgs
}
finally {
    $plainAddress = $null
    Remove-Variable plainAddress, ffmpegArgs -ErrorAction SilentlyContinue
}

$file = Get-Item -LiteralPath $outputFile -ErrorAction SilentlyContinue
if ($null -eq $file -or $file.Length -eq 0) {
    if ($null -ne $file) { Remove-Item -LiteralPath $outputFile -Force }
    Write-Warning 'Nothing was recorded. Type the address again; after two or three failures wait a few minutes (camera lock-out). Do not retry in a loop.'
    exit 1
}

$relative = 'clips/' + $Camera + '/' + $ClipId + '.mkv'
Write-Host ('Recorded {0} ({1:N1} MB).' -f $relative, ($file.Length / 1MB))
Write-Host "Add its row to clips.csv now: $ClipId,$relative,$Camera,<subjects>,<protocol>,<distance_m>,<angle_deg>,<lighting>,<accessories>,<motion>,<group_size>,<bystanders>,<recorded_on>,<notes>"
