$StartupDir = [Environment]::GetFolderPath("Startup")
$VbsPath = Join-Path $StartupDir "LuminaMediaServer.vbs"
if (Test-Path $VbsPath) {
    Remove-Item $VbsPath -Force
    Write-Host "Removed Lumina silent auto-start." -ForegroundColor Green
} else {
    Write-Host "Auto-start launcher was not installed." -ForegroundColor Yellow
}
