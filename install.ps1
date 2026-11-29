<#
.SYNOPSIS
    Bootstraps everything required to run or build Lumina Media Server, Lumina.Compute, and/or Lumina.Storage on Windows.
.EXAMPLE
    .\install.ps1
    .\install.ps1 -Mode server -WithSlm -Publish
    .\install.ps1 -Mode compute -Publish -Firewall
    .\install.ps1 -Mode storage -Publish -Firewall
#>
param(
    [ValidateSet("full", "server", "compute", "storage")]
    [string]$Mode = "full",
    [switch]$WithSlm,
    [switch]$SkipYtDlp,
    [switch]$Publish,
    [switch]$Firewall
)

$ErrorActionPreference = "Stop"
$RepoRoot = $PSScriptRoot
$ScriptsDir = Join-Path $RepoRoot "scripts"

Write-Host "=== Lumina Windows Bootstrap Installer (Mode: $Mode) ===" -ForegroundColor Cyan

# 1. Verify / Install .NET 11 SDK
$hasNet11 = $false
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $sdks = & dotnet --list-sdks 2>$null
    if ($sdks | Where-Object { $_ -match "^11\." }) {
        $hasNet11 = $true
    }
}

if (-not $hasNet11) {
    Write-Host "[1/6] Installing .NET 11 SDK..." -ForegroundColor Yellow
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        winget install --id Microsoft.DotNet.SDK.Preview -e --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) {
            winget install --id Microsoft.DotNet.SDK.11 -e --accept-package-agreements --accept-source-agreements
        }
    } else {
        $dotnetInstall = Join-Path $env:TEMP "dotnet-install.ps1"
        Invoke-WebRequest -Uri "https://dot.net/v1/dotnet-install.ps1" -OutFile $dotnetInstall -UseBasicParsing
        & powershell -ExecutionPolicy Bypass -File $dotnetInstall -Channel 11.0
        $env:PATH = "$env:USERPROFILE\.dotnet;" + $env:PATH
    }
    $env:PATH = "$env:ProgramFiles\dotnet;$env:USERPROFILE\.dotnet;" + $env:PATH
} else {
    Write-Host "[1/6] .NET 11 SDK detected." -ForegroundColor Green
}

# 2. Verify / Install Node.js LTS (needed for Web UI in full/server modes)
if ($Mode -in @("full", "server")) {
    $nodeBin = "$env:ProgramFiles\nodejs\npm.cmd"
    if (-not (Test-Path $nodeBin) -and -not (Get-Command npm.cmd -ErrorAction SilentlyContinue)) {
        Write-Host "[2/6] Installing Node.js LTS..." -ForegroundColor Yellow
        if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
            throw "Node.js is not installed and winget is unavailable. Please install Node.js LTS from https://nodejs.org/"
        }
        winget install --id OpenJS.NodeJS.LTS -e --accept-package-agreements --accept-source-agreements
    } else {
        Write-Host "[2/6] Node.js detected." -ForegroundColor Green
    }
    if (Test-Path "$env:ProgramFiles\nodejs") {
        $env:PATH = "$env:ProgramFiles\nodejs;" + $env:PATH
    }
} else {
    Write-Host "[2/6] Skipping Node.js (compute-only mode)." -ForegroundColor DarkGray
}

# 3. Portable FFmpeg (NVENC) + Real-ESRGAN NCNN Vulkan + Models
if ($Mode -in @("full", "compute")) {
    Write-Host "[3/6] Setting up FFmpeg & Real-ESRGAN tools..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "setup-tools.ps1")
} else {
    Write-Host "[3/6] Ensuring FFmpeg is present for scanning/Direct Play/HLS..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "setup-tools.ps1")
}

# 4. Portable yt-dlp (for Web Video Downloads)
if (-not $SkipYtDlp -and $Mode -in @("full", "server")) {
    Write-Host "[4/6] Setting up portable yt-dlp..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "setup-ytdlp.ps1")
} else {
    Write-Host "[4/6] Skipping yt-dlp." -ForegroundColor DarkGray
}

# 5. Optional SLM (llama.cpp + Qwen 2.5 3B GGUF)
if ($WithSlm) {
    Write-Host "[5/6] Setting up AI Smart Classifier (llama.cpp + Qwen 2.5 3B)..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "setup-slm.ps1")
} else {
    Write-Host "[5/6] Skipping optional 2.1 GB SLM download (pass -WithSlm anytime to install it)." -ForegroundColor DarkGray
}

# 6. Build Frontend + Solution
Write-Host "[6/6] Restoring & building Lumina..." -ForegroundColor Cyan
if ($Mode -in @("full", "server")) {
    Push-Location (Join-Path $RepoRoot "web")
    try {
        if (Test-Path "package-lock.json") {
            & npm.cmd ci
            if ($LASTEXITCODE -ne 0) { & npm.cmd install }
        } else {
            & npm.cmd install
        }
        if ($LASTEXITCODE -ne 0) { throw "npm install failed." }
        & npm.cmd run build
        if ($LASTEXITCODE -ne 0) { throw "Frontend build failed." }
    } finally {
        Pop-Location
    }
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
& dotnet restore (Join-Path $RepoRoot "Lumina.sln")
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed." }
& dotnet build (Join-Path $RepoRoot "Lumina.sln") -c Release --no-restore -m:1
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }

# Optional Publish standalone .exes
if ($Publish) {
    if ($Mode -in @("full", "server")) {
        & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "publish-exe.ps1")
    }
    if ($Mode -in @("full", "compute")) {
        & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "publish-compute.ps1")
    }
    if ($Mode -in @("full", "storage")) {
        & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "publish-storage.ps1")
    }
}

# Optional Windows Firewall rules
if ($Firewall) {
    Write-Host "Opening LAN Firewall ports (8096, 7359, 8097, 7360, 8098, 7361)..." -ForegroundColor Cyan
    & powershell -ExecutionPolicy Bypass -File (Join-Path $ScriptsDir "enable-lan-firewall.ps1")
}

Write-Host "`nBootstrap complete!" -ForegroundColor Green
Write-Host "Next steps:" -ForegroundColor White
if ($Publish) {
    if ($Mode -in @("full", "server")) { Write-Host "  - Run Server:       dist\Lumina\Lumina.Server.exe" }
    if ($Mode -in @("full", "compute")) { Write-Host "  - Run GPU Node:     dist\Lumina.Compute\Lumina.Compute.exe" }
    if ($Mode -in @("full", "storage")) { Write-Host "  - Run Storage Node: dist\Lumina.Storage\Lumina.Storage.exe" }
} else {
    if ($Mode -in @("full", "server")) { Write-Host "  - Start Server:       start-lumina.cmd (or dotnet run --project server\Lumina.Server -c Release)" }
    if ($Mode -in @("full", "compute")) { Write-Host "  - Start GPU Node:     dotnet run --project server\Lumina.Compute -c Release" }
    if ($Mode -in @("full", "storage")) { Write-Host "  - Start Storage Node: dotnet run --project server\Lumina.Storage -c Release" }
    Write-Host "  - Publish .exes:      publish-exe.cmd, publish-compute.cmd, and publish-storage.cmd"
}
