<#
.SYNOPSIS
    Opens Windows Firewall for Lumina Media Server on your local network (Private/LocalSubnet).
    Run this script in an elevated (Administrator) PowerShell terminal.
#>
$ErrorActionPreference = "Stop"

Write-Host "Adding Windows Firewall rules for Lumina Media Server (TCP 8096, UDP 7359)..." -ForegroundColor Cyan

New-NetFirewallRule -DisplayName "Lumina Media Server (HTTP/LAN)" `
    -Direction Inbound -Protocol TCP -LocalPort 8096 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName "Lumina Media Server (UDP Discovery)" `
    -Direction Inbound -Protocol UDP -LocalPort 7359 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName "Lumina.Compute Node (HTTP/LAN)" `
    -Direction Inbound -Protocol TCP -LocalPort 8097 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName "Lumina.Compute Node (UDP Discovery)" `
    -Direction Inbound -Protocol UDP -LocalPort 7360 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName "Lumina.Storage Node (HTTP/LAN)" `
    -Direction Inbound -Protocol TCP -LocalPort 8098 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName "Lumina.Storage Node (UDP Discovery)" `
    -Direction Inbound -Protocol UDP -LocalPort 7361 `
    -RemoteAddress LocalSubnet -Action Allow -Profile Private,Domain -ErrorAction SilentlyContinue

Write-Host "Done! Devices on your local network can now connect to :8096 (Lumina), :8097 (Lumina.Compute), and :8098 (Lumina.Storage)" -ForegroundColor Green
