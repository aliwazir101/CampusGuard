$ErrorActionPreference = 'Stop'
$ProjectPath = 'D:\My Projects\KUST Projects\FaceRecognitionSystem'
$BackupPath  = 'D:\My Projects\KUST Projects\FaceRecognitionSystem\_dashboard_backup_20260716_083232'
$Files = @(
    'CampusGuard.Web\Components\Pages\Home.razor',
    'CampusGuard.Web\Components\Pages\Home.razor.css',
    'CampusGuard.Web\Components\Layout\MainLayout.razor'
)
foreach ($RelativeFile in $Files) {
    $BackupFile = Join-Path $BackupPath $RelativeFile
    $DestinationFile = Join-Path $ProjectPath $RelativeFile
    if (Test-Path -LiteralPath $BackupFile) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $DestinationFile) -Force | Out-Null
        Copy-Item -LiteralPath $BackupFile -Destination $DestinationFile -Force
        Write-Host "Restored: $RelativeFile" -ForegroundColor Green
    }
}
Write-Host "Previous dashboard restored." -ForegroundColor Green
