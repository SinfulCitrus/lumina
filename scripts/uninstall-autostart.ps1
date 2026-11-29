<#
.SYNOPSIS
    Removes Lumina silent Startup launchers and/or Windows boot Scheduled Tasks.
.EXAMPLE
    .\scripts\uninstall-autostart.ps1
    .\scripts\uninstall-autostart.ps1 -Service storage
#>
param(
    [ValidateSet("server", "compute", "storage", "all")]
    [string]$Service = "all"
)

$ErrorActionPreference = "Stop"
$StartupDir = [Environment]::GetFolderPath("Startup")

$Catalog = @{
    server = @{ Name = "LuminaMediaServer"; TaskName = "Lumina Media Server" }
    compute = @{ Name = "LuminaComputeNode"; TaskName = "Lumina Compute Node" }
    storage = @{ Name = "LuminaStorageNode"; TaskName = "Lumina Storage Node" }
}

$Targets = if ($Service -eq "all") { @("server", "compute", "storage") } else { @($Service) }
$removedAny = $false

foreach ($svc in $Targets) {
    $info = $Catalog[$svc]
    $vbsPath = Join-Path $StartupDir "$($info.Name).vbs"
    if (Test-Path $vbsPath) {
        Remove-Item $vbsPath -Force
        Write-Host "Removed startup launcher: $vbsPath" -ForegroundColor Green
        $removedAny = $true
    }

    $task = Get-ScheduledTask -TaskName $info.TaskName -ErrorAction SilentlyContinue
    if ($task) {
        Unregister-ScheduledTask -TaskName $info.TaskName -Confirm:$false
        Write-Host "Unregistered scheduled task: $($info.TaskName)" -ForegroundColor Green
        $removedAny = $true
    }
}

if (-not $removedAny) {
    Write-Host "No matching Lumina auto-start launchers or tasks were installed." -ForegroundColor Yellow
}
