# Installs (or updates) the PowerMeter service. Asks for administrator rights itself.
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -ArgumentList "-NoExit -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
$target = Join-Path $env:ProgramFiles 'PowerMeter'
$source = Join-Path $PSScriptRoot 'publish'
if (-not (Test-Path "$source\PowerMeter.exe")) { throw "publish folder not found: $source" }

$svc = Get-Service PowerMeter -ErrorAction SilentlyContinue
Get-Process PowerMeterApp -ErrorAction SilentlyContinue | Stop-Process
if ($svc) { Stop-Service PowerMeter; $svc.WaitForStatus('Stopped', '00:00:30'); Start-Sleep 1 }
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$source\*" $target -Recurse -Force
$shell = New-Object -ComObject WScript.Shell
foreach ($folder in 'CommonPrograms', 'CommonDesktopDirectory') {
    $link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath($folder)) 'PowerMeter.lnk'))
    $link.TargetPath = "$target\app\PowerMeterApp.exe"
    $link.Save()
}
if (-not $svc) {
    New-Service -Name PowerMeter -DisplayName 'PowerMeter - PC energy monitor' -StartupType Automatic `
        -BinaryPathName "`"$target\PowerMeter.exe`"" -Description 'Records PC energy use. Report: http://localhost:5858' | Out-Null
}
sc.exe failure PowerMeter reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
Start-Service PowerMeter
Start-Sleep 7
Get-Service PowerMeter | Format-Table Name, Status, StartType
Invoke-RestMethod http://localhost:5858/api/now | Format-List
Write-Host 'Installed. Open PowerMeter from the desktop or Start menu.' -ForegroundColor Green