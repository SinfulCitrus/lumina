<#
.SYNOPSIS
    Downloads portable llama.cpp (Windows Vulkan build for RTX GPU) into tools/llama/
    and Qwen2.5-3B-Instruct (Q4_K_M GGUF, ~2.1 GB) into tools/models/.
#>
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$ProjectRoot = Split-Path -Parent $PSScriptRoot
$ToolsDir = Join-Path $ProjectRoot "tools"
$LlamaDir = Join-Path $ToolsDir "llama"
$ModelsDir = Join-Path $ToolsDir "models"

New-Item -ItemType Directory -Force -Path $LlamaDir, $ModelsDir | Out-Null

# 1. Portable llama-server.exe (Windows Vulkan x64)
$LlamaExe = Join-Path $LlamaDir "llama-server.exe"
if (-not (Test-Path $LlamaExe)) {
    Write-Host "Fetching latest llama.cpp Windows Vulkan release from GitHub..." -ForegroundColor Cyan
    $releases = Invoke-RestMethod -Uri "https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10" -Headers @{ "User-Agent" = "LuminaMediaServer" }
    $asset = $null
    foreach ($rel in $releases) {
        $asset = $rel.assets | Where-Object { $_.name -match "win-vulkan-x64\.zip$" } | Select-Object -First 1
        if ($asset) { break }
    }
    if (-not $asset) {
        foreach ($rel in $releases) {
            $asset = $rel.assets | Where-Object { $_.name -match "win-cpu-x64\.zip$" } | Select-Object -First 1
            if ($asset) { break }
        }
    }
    if (-not $asset) {
        throw "Could not find a Windows x64 zip asset in recent llama.cpp releases."
    }

    Write-Host "Downloading $($asset.name)..." -ForegroundColor Cyan
    $zipPath = Join-Path $ToolsDir "llama.zip"
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipPath
    Expand-Archive -Path $zipPath -DestinationPath $LlamaDir -Force
    Remove-Item -Path $zipPath -Force

    # If extracted into a nested folder, flatten llama-server.exe & DLLs into $LlamaDir
    if (-not (Test-Path $LlamaExe)) {
        $foundExe = Get-ChildItem -Path $LlamaDir -Recurse -Filter "llama-server.exe" | Select-Object -First 1
        if ($foundExe) {
            Copy-Item -Path (Join-Path $foundExe.DirectoryName "*") -Destination $LlamaDir -Force
        }
    }
    Write-Host "llama-server installed to $LlamaDir" -ForegroundColor Green
} else {
    Write-Host "llama-server already present at $LlamaExe" -ForegroundColor Green
}

# 2. Download Qwen2.5-3B-Instruct Q4_K_M GGUF (~2.1 GB)
$ModelFile = Join-Path $ModelsDir "qwen2.5-3b-instruct-q4_k_m.gguf"
if (-not (Test-Path $ModelFile)) {
    Write-Host "Downloading Qwen2.5-3B-Instruct (Q4_K_M GGUF, ~2.1 GB) from Hugging Face..." -ForegroundColor Cyan
    $modelUrl = "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf"
    Invoke-WebRequest -Uri $modelUrl -OutFile $ModelFile
    Write-Host "Model downloaded to $ModelFile" -ForegroundColor Green
} else {
    Write-Host "Model already present at $ModelFile" -ForegroundColor Green
}

Write-Host "`nSLM Smart Classifier is ready! Enable it in Settings & LAN -> AI Smart Classifier." -ForegroundColor Green
