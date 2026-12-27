# PC Power Meter

Windows service and tray app that tracks your PC's electricity use and calculates its cost with tiered tariffs. English and Persian UI.

## Features

- A Windows service reads CPU and GPU energy every 2 seconds and saves it every minute
- Reports energy, cost and time on between any two dates
- Tiered rates with taxes and fees, taking the rest of your home's usage into account
- A desktop app with a tray icon that shows live watts. It starts with Windows after its first run; turn that off from the icon's right-click menu
- English by default, Persian in Settings. Dates are Gregorian in English and Jalali in Persian

## Requirements

- Windows 11 (64-bit), WebView2 Runtime and the .NET 10 SDK
- CPU: the Windows `Energy Meter` counter with a `RAPL_Package0_PKG` instance
- GPU: an NVIDIA card whose NVML driver reports total energy

Tested on a Ryzen 7 5700G with an RTX 3060. A sensor that is not found counts as zero.

## Build and install

```powershell
dotnet publish PowerMeter.csproj -c Release -o publish
dotnet publish App\PowerMeterApp.csproj -c Release -o publish\app
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

The installer asks for administrator rights. Afterwards, open PowerMeter from its shortcut or go to `http://localhost:5858`.

To remove it, run `uninstall.ps1`. Recorded data stays in `C:\ProgramData\PowerMeter`.

## Accuracy

The motherboard, RAM, disks and fans have no sensor, so they count as a fixed wattage (25 W by default). PSU efficiency defaults to 85%. For better accuracy, tune both in Settings against a plug-in watt meter. Time asleep or switched off is not recorded.

There are no built-in electricity rates. Enter them from your own bill, in Iranian rials.

## Development

```powershell
dotnet run --project PowerMeter.csproj -- --Port=5859 --DataDir=.dev-data
```

## Credits

UI pass based on [unslop](https://x.com/heydamir) by Damir Sokolovsky, CC BY 4.0. Icons follow [Lucide](https://lucide.dev) (ISC).
