<#
.SYNOPSIS
    Registers Lumina.Server.exe to start silently in the background (no console window)
    when you sign into Windows.
#>
$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$ExePath = Join-Path $ProjectRoot "dist\Lumina\Lumina.Server.exe"

if (-not (Test-Path $ExePath)) {
    throw "Published executable not found at $ExePath. Run publish-exe.cmd first."
}

$StartupDir = [Environment]::GetFolderPath("Startup")
$VbsPath = Join-Path $StartupDir "LuminaMediaServer.vbs"
$vbsContent = "CreateObject(""WScript.Shell"").Run """"""$ExePath"""""", 0, False"
Set-Content -Path $VbsPath -Value $vbsContent -Encoding ASCII

Write-Host "Installed silent background auto-start at:" -ForegroundColor Green
Write-Host "  $VbsPath" -ForegroundColor Yellow
Write-Host "Lumina will now launch automatically on http://0.0.0.0:8096 whenever you sign into Windows." -ForegroundColor Green
