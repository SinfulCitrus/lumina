$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$YtDlpDir = Join-Path $RepoRoot "tools\yt-dlp"
$YtDlpExe = Join-Path $YtDlpDir "yt-dlp.exe"

New-Item -ItemType Directory -Force -Path $YtDlpDir | Out-Null
Write-Host "Downloading latest portable yt-dlp.exe..." -ForegroundColor Cyan
Invoke-WebRequest -Uri "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe" -OutFile $YtDlpExe -UseBasicParsing
Write-Host "Installed yt-dlp to $YtDlpExe" -ForegroundColor Green
