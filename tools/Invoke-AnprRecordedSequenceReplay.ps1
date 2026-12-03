param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",

    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Write-Step([string]$Message) {
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-Ok([string]$Message) {
    Write-Host "    $Message" -ForegroundColor Green
}

$ToolsRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ToolsRoot
$Project = Join-Path $RepoRoot "CampusGuard.Tests\CampusGuard.Tests.csproj"

if (-not (Test-Path -LiteralPath $Project)) {
    throw "CampusGuard.Tests project not found: $Project"
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet CLI is not available in PATH."
}

$Stamp = Get-Date -Format "yyyyMMdd_HHmmss"
$ReportDir = Join-Path $RepoRoot "_anpr_replay_reports"
New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null

$TrxName = "u20-8-recorded-replay-$Stamp.trx"
$TrxPath = Join-Path $ReportDir $TrxName
$LogPath = Join-Path $ReportDir "u20-8-recorded-replay-$Stamp.log"
$JsonPath = Join-Path $ReportDir "u20-8-recorded-replay-$Stamp.json"

$Arguments = @(
    "test",
    $Project,
    "-c",
    $Configuration,
    "--filter",
    "FullyQualifiedName~CampusGuard.Tests.AnprRecordedLongRangeReplayTests",
    "--logger",
    "trx;LogFileName=$TrxName",
    "--results-directory",
    $ReportDir
)

if ($NoBuild) {
    $Arguments += @("--no-build", "--no-restore")
}

Write-Step "Running recorded 4-5 metre ANPR sequence replay"
& dotnet @Arguments 2>&1 | Tee-Object -FilePath $LogPath
if ($LASTEXITCODE -ne 0) {
    throw "Recorded replay tests failed. See $LogPath"
}

if (-not (Test-Path -LiteralPath $TrxPath)) {
    throw "Expected replay TRX was not created: $TrxPath"
}

[xml]$Trx = Get-Content -LiteralPath $TrxPath -Raw
$Counters = $Trx.SelectSingleNode("//*[local-name()='Counters']")
if ($null -eq $Counters) {
    throw "Replay counters could not be read from the TRX file."
}

$Total = [int]$Counters.total
$Passed = [int]$Counters.passed
$Failed = [int]$Counters.failed
$Skipped = [int]$Counters.notExecuted

if (($Total -ne 4) -or ($Passed -ne 4) -or
    ($Failed -ne 0) -or ($Skipped -ne 0)) {
    throw "Unexpected replay result: total=$Total passed=$Passed failed=$Failed skipped=$Skipped"
}

$Report = [ordered]@{
    GeneratedUtc = (Get-Date).ToUniversalTime().ToString("o")
    Stage = "U20.8"
    Source = "Recorded Office-camera CZP275 sequence captured at approximately 4-5 metres on 2026-07-26"
    Scope = "Promotion and consensus policy replay"
    LiveOpticalRangeVerifiedByThisReplay = $false
    Assertions = [ordered]@{
        RelatedCrnnJitterRetainsCzp275 = $true
        ExactTerminalConsensusCompletes = $true
        CompactNp993TrackRemainsIndependent = $true
        UnrelatedNextVehicleClearsOldCandidate = $true
    }
    TestSummary = [ordered]@{
        Total = $Total
        Passed = $Passed
        Failed = $Failed
        Skipped = $Skipped
        Trx = $TrxPath
        Log = $LogPath
    }
    Limitation = "This deterministic replay verifies software state transitions only. A live plate is still required to re-sign optical detection range and real-camera timing."
}

$Report | ConvertTo-Json -Depth 6 |
    Set-Content -LiteralPath $JsonPath -Encoding UTF8

Write-Ok "Recorded replay passed: $Passed/$Total."
Write-Ok "Report: $JsonPath"
