<#
.SYNOPSIS
    Publishes Lumina.Storage (standalone LAN Storage Node) as a self-contained single-file
    Windows x64 executable in dist\Lumina.Storage\Lumina.Storage.exe alongside tools\ffmpeg and wwwroot\.
#>
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$StorageProj = Join-Path $ProjectRoot "server\Lumina.Storage\Lumina.Storage.csproj"
$DistDir = Join-Path $ProjectRoot "dist\Lumina.Storage"
$FfmpegSrc = Join-Path $ProjectRoot "tools\ffmpeg"
$FfmpegDst = Join-Path $DistDir "tools\ffmpeg"

Write-Host "[1/2] Publishing self-contained Lumina.Storage.exe (win-x64, .NET 11)..." -ForegroundColor Cyan
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
& dotnet publish $StorageProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $DistDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish Lumina.Storage failed." }

if (Test-Path $FfmpegSrc) {
    Write-Host "`n[2/2] Syncing portable tools\ffmpeg into dist\Lumina.Storage\tools\ffmpeg\..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $FfmpegDst | Out-Null
    & robocopy $FfmpegSrc $FfmpegDst /E /XO /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "Robocopy failed with exit code $LASTEXITCODE" }
}

Write-Host "`nDone! Standalone Storage Node ready at:" -ForegroundColor Green
Write-Host "  $DistDir\Lumina.Storage.exe" -ForegroundColor Yellow
Write-Host "Copy dist\Lumina.Storage\ to any PC/NAS box on your LAN and run Lumina.Storage.exe (http://0.0.0.0:8098)." -ForegroundColor Green
