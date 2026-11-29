<#
.SYNOPSIS
    Downloads portable FFmpeg (with NVENC) and Real-ESRGAN NCNN Vulkan (with anime + general models)
    into the project's tools/ directory, and verifies GPU acceleration.
#>
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$ToolsDir = Join-Path $ProjectRoot "tools"
$FfmpegDir = Join-Path $ToolsDir "ffmpeg"
$EsrganDir = Join-Path $ToolsDir "realesrgan"

New-Item -ItemType Directory -Force -Path $ToolsDir | Out-Null

# 1. FFmpeg Essentials (Gyan.dev) — includes NVENC, CUDA, libx264, ffprobe
$FfmpegExe = Join-Path $FfmpegDir "ffmpeg.exe"
if (-not (Test-Path $FfmpegExe)) {
    Write-Host "Downloading portable FFmpeg (Gyan.dev release essentials)..." -ForegroundColor Cyan
    $zipPath = Join-Path $ToolsDir "ffmpeg.zip"
    Invoke-WebRequest -Uri "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" -OutFile $zipPath
    $extractTemp = Join-Path $ToolsDir "ffmpeg_tmp"
    Expand-Archive -Path $zipPath -DestinationPath $extractTemp -Force
    $binFolder = Get-ChildItem -Path $extractTemp -Recurse -Directory -Filter "bin" | Select-Object -First 1
    New-Item -ItemType Directory -Force -Path $FfmpegDir | Out-Null
    Copy-Item -Path (Join-Path $binFolder.FullName "*") -Destination $FfmpegDir -Force
    Remove-Item -Path $extractTemp -Recurse -Force
    Remove-Item -Path $zipPath -Force
    Write-Host "FFmpeg installed to $FfmpegDir" -ForegroundColor Green
} else {
    Write-Host "FFmpeg already present at $FfmpegExe" -ForegroundColor Green
}

# 2. Real-ESRGAN NCNN Vulkan (Windows portable + models)
$EsrganExe = Join-Path $EsrganDir "realesrgan-ncnn-vulkan.exe"
if (-not (Test-Path $EsrganExe)) {
    Write-Host "Downloading Real-ESRGAN NCNN Vulkan (Windows)..." -ForegroundColor Cyan
    $zipPath = Join-Path $ToolsDir "realesrgan.zip"
    Invoke-WebRequest -Uri "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip" -OutFile $zipPath
    New-Item -ItemType Directory -Force -Path $EsrganDir | Out-Null
    Expand-Archive -Path $zipPath -DestinationPath $EsrganDir -Force
    Remove-Item -Path $zipPath -Force
    Write-Host "Real-ESRGAN NCNN Vulkan installed to $EsrganDir" -ForegroundColor Green
} else {
    Write-Host "Real-ESRGAN already present at $EsrganExe" -ForegroundColor Green
}

# 3. Verify tools
Write-Host "`n--- Verification ---" -ForegroundColor Yellow
& $FfmpegExe -version | Select-Object -First 2
$encoders = & $FfmpegExe -hide_banner -encoders 2>&1 | Select-String "h264_nvenc|hevc_nvenc"
if ($encoders) {
    Write-Host "NVIDIA NVENC encoders detected:" -ForegroundColor Green
    $encoders | ForEach-Object { Write-Host "  $_" }
} else {
    Write-Host "NVENC not detected; CPU encoding fallback will be used." -ForegroundColor Yellow
}

if (Test-Path (Join-Path $EsrganDir "models")) {
    Write-Host "Real-ESRGAN models installed:" -ForegroundColor Green
    Get-ChildItem (Join-Path $EsrganDir "models") -Filter "*.param" | ForEach-Object { Write-Host "  $($_.BaseName)" }
}
