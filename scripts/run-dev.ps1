<#
.SYNOPSIS
    Starts Lumina Media Server on http://0.0.0.0:8096 (serving both API and built React UI).
#>
$ProjectRoot = Split-Path -Parent $PSScriptRoot
Set-Location (Join-Path $ProjectRoot "server\Lumina.Server")
dotnet run --urls "http://0.0.0.0:8096"
