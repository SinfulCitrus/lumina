<#
.SYNOPSIS
    Registers Lumina.Server, Lumina.Compute, and/or Lumina.Storage to run silently in the background (headless).
    By default creates a silent Windows Startup VBS launcher; pass -BootTask (as Administrator) to run at boot before login.
.EXAMPLE
    .\scripts\install-autostart.ps1
    .\scripts\install-autostart.ps1 -Service storage -BootTask
    .\scripts\install-autostart.ps1 -Service all
#>
param(
    [ValidateSet("server", "compute", "storage", "all")]
    [string]$Service = "server",
    [switch]$BootTask
)

$ErrorActionPreference = "Stop"
$ProjectRoot = Split-Path -Parent $PSScriptRoot
$StartupDir = [Environment]::GetFolderPath("Startup")

$Catalog = @{
    server = @{
        Name = "LuminaMediaServer"
        Exe = Join-Path $ProjectRoot "dist\Lumina\Lumina.Server.exe"
        PublishCmd = "publish-exe.cmd"
        Port = 8096
        TaskName = "Lumina Media Server"
    }
    compute = @{
        Name = "LuminaComputeNode"
        Exe = Join-Path $ProjectRoot "dist\Lumina.Compute\Lumina.Compute.exe"
        PublishCmd = "publish-compute.cmd"
        Port = 8097
        TaskName = "Lumina Compute Node"
    }
    storage = @{
        Name = "LuminaStorageNode"
        Exe = Join-Path $ProjectRoot "dist\Lumina.Storage\Lumina.Storage.exe"
        PublishCmd = "publish-storage.cmd"
        Port = 8098
        TaskName = "Lumina Storage Node"
    }
}

$Targets = if ($Service -eq "all") { @("server", "compute", "storage") } else { @($Service) }

foreach ($svc in $Targets) {
    $info = $Catalog[$svc]
    $exePath = $info.Exe
    if (-not (Test-Path $exePath)) {
        if ($Service -eq "all") {
            Write-Warning "Skipping '$svc': published executable not found at $exePath (run $($info.PublishCmd) first)."
            continue
        }
        throw "Published executable not found at $exePath. Run $($info.PublishCmd) first."
    }

    if ($BootTask) {
        $action = New-ScheduledTaskAction -Execute $exePath -WorkingDirectory (Split-Path -Parent $exePath)
        $trigger = New-ScheduledTaskTrigger -AtStartup
        $principal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (TimeSpan::Zero) -RestartCount 3 -RestartInterval (TimeSpan::FromMinutes(1))
        Register-ScheduledTask -TaskName $info.TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
        Write-Host "Registered headless boot task '$($info.TaskName)' ($exePath on :$($info.Port))." -ForegroundColor Green
    } else {
        $vbsPath = Join-Path $StartupDir "$($info.Name).vbs"
        $vbsContent = "CreateObject(""WScript.Shell"").Run """"""$exePath"""""", 0, False"
        Set-Content -Path $vbsPath -Value $vbsContent -Encoding ASCII
        Write-Host "Installed silent startup launcher for '$svc' at $vbsPath (:$($info.Port))." -ForegroundColor Green
    }
}
