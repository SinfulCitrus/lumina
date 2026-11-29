<#
.SYNOPSIS
    Builds the React web UI and publishes Lumina Media Server as a self-contained single-file
    Windows x64 executable in dist\Lumina\Lumina.Server.exe alongside tools\ and wwwroot\.
#>
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$WebDir = Join-Path $ProjectRoot "web"
$ServerProj = Join-Path $ProjectRoot "server\Lumina.Server\Lumina.Server.csproj"
$DistDir = Join-Path $ProjectRoot "dist\Lumina"
$ToolsSrc = Join-Path $ProjectRoot "tools"
$ToolsDst = Join-Path $DistDir "tools"

# 1. Build React frontend into server/Lumina.Server/wwwroot
Write-Host "[1/3] Building React web UI..." -ForegroundColor Cyan
$env:Path = "C:\Program Files\nodejs;" + $env:Path
Push-Location $WebDir
try {
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
} finally {
    Pop-Location
}

# 2. Publish self-contained single-file .NET 11 Windows x64 executable
Write-Host "`n[2/3] Publishing self-contained Lumina.Server.exe (win-x64, .NET 11)..." -ForegroundColor Cyan
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
& dotnet publish $ServerProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $DistDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# 3. Mirror portable tools (ffmpeg, realesrgan, llama, models) next to the .exe
if (Test-Path $ToolsSrc) {
    Write-Host "`n[3/3] Syncing portable tools\ (FFmpeg, Real-ESRGAN, llama.cpp, models) into dist\Lumina\tools\..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $ToolsDst | Out-Null
    # Robocopy exit codes 0-7 indicate success
    & robocopy $ToolsSrc $ToolsDst /E /XO /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "Robocopy failed with exit code $LASTEXITCODE" }
}

Write-Host "`nDone! Standalone package ready at:" -ForegroundColor Green
Write-Host "  $DistDir\Lumina.Server.exe" -ForegroundColor Yellow
Write-Host "Double-click Lumina.Server.exe to host on http://0.0.0.0:8096 (your PC + LAN)." -ForegroundColor Green
