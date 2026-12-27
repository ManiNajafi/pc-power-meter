# Removes the service and program. Recorded data in C:\ProgramData\PowerMeter is kept.
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -ArgumentList "-NoExit -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
Get-Process PowerMeterApp -ErrorAction SilentlyContinue | Stop-Process
foreach ($folder in 'CommonPrograms', 'CommonDesktopDirectory') {
    Remove-Item (Join-Path ([Environment]::GetFolderPath($folder)) 'PowerMeter.lnk') -ErrorAction SilentlyContinue
}
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name PowerMeterApp -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\PowerMeterApp' -Recurse -ErrorAction SilentlyContinue
Stop-Service PowerMeter
sc.exe delete PowerMeter
Start-Sleep 2
Remove-Item (Join-Path $env:ProgramFiles 'PowerMeter') -Recurse -Force
Write-Host 'Removed. Data kept in C:\ProgramData\PowerMeter'