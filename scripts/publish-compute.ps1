<#
.SYNOPSIS
    Publishes Lumina.Compute (standalone LAN GPU Compute Node) as a self-contained single-file
    Windows x64 executable in dist\Lumina.Compute\Lumina.Compute.exe alongside tools\ and wwwroot\.
#>
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$ComputeProj = Join-Path $ProjectRoot "server\Lumina.Compute\Lumina.Compute.csproj"
$DistDir = Join-Path $ProjectRoot "dist\Lumina.Compute"
$ToolsSrc = Join-Path $ProjectRoot "tools"
$ToolsDst = Join-Path $DistDir "tools"

Write-Host "[1/2] Publishing self-contained Lumina.Compute.exe (win-x64, .NET 11)..." -ForegroundColor Cyan
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
& dotnet publish $ComputeProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $DistDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish Lumina.Compute failed." }

if (Test-Path $ToolsSrc) {
    Write-Host "`n[2/2] Syncing portable tools\ (FFmpeg, Real-ESRGAN, llama.cpp, models) into dist\Lumina.Compute\tools\..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $ToolsDst | Out-Null
    & robocopy $ToolsSrc $ToolsDst /E /XO /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "Robocopy failed with exit code $LASTEXITCODE" }
}

Write-Host "`nDone! Standalone GPU Compute Node ready at:" -ForegroundColor Green
Write-Host "  $DistDir\Lumina.Compute.exe" -ForegroundColor Yellow
Write-Host "Copy dist\Lumina.Compute\ to any GPU PC on your LAN and run Lumina.Compute.exe (http://0.0.0.0:8097)." -ForegroundColor Green
