# ASUS X571LI Fan Control for Windows

This preview brings the three Linux controls to a Windows desktop app. It targets **64-bit Windows 10 or 11** on the **ASUS VivoBook X571LI with BIOS X571LI.311**. The installer and temperature policy were checked from Linux. Installation on Windows and physical fan response through the Windows ASUS driver still need verification on the laptop.

## Install

1. Install or update **ASUS System Control Interface v3** and **MyASUS** from ASUS. The **ASUS System Analysis** service must be running. [X571LI drivers and downloads](https://www.asus.com/supportonly/x571li/helpdesk_download/)
2. Download **ASUS-X571LI-Fan-Control-Setup-x64.exe** from the preview release and run it. Setup installs the app and a local Windows service. The preview installer is unsigned. [Windows installer and SHA-256 checksum](https://github.com/AzizBahloul/asus-x571li-fan-control/releases/tag/windows-v0.1.1)
3. Open **ASUS X571LI Fan Control** from the Start menu. Windows asks for administrator access. The controls are enabled once the service validates the ASUS driver and detects both fans.

The setup file includes the .NET runtime. The service loads ASUS's signed library from the Windows Driver Store. If the ASUS driver version does not expose the required fan controls, the app reports the error and disables manual control.

## Modes

| Mode | Behavior |
| --- | --- |
| **Silence** | Uses the warmer CPU or GPU reading. It requests fan stop below 60 °C, quiet speed from 60 °C up to 70 °C, and firmware control at 70 °C or if either reading is unavailable. |
| **Auto** | Starts both fans at quiet speed after 10 continuous seconds above 70 °C. It keeps them running until the temperature falls below 65 °C and uses full speed immediately at 80 °C. |
| **Performance** | Requests full speed on both fans regardless of temperature. |

Auto and Silence need CPU and GPU temperature readings. If either reading is unavailable, firmware takes control. The selection stays active after closing the window. The service restores firmware control on suspend, shutdown, and service stop. Windows is configured to restart the service after a crash, and the service starts under firmware control. Select **Auto** in the app to enable the delay again. Uninstall from **Settings → Apps → Installed apps**.

The app follows the Windows display language in English, French, or Arabic. Other languages fall back to English. Reopen the app after changing the display language.

## Build the EXE installer

Install the **.NET 8 SDK** and **NSIS 3**, then run the build script from PowerShell. It creates the setup EXE and a SHA-256 checksum in `windows/dist`.

```powershell
.\windows\build.ps1
```

The Windows backend uses ASUS Healthy Table functions exposed by the local ASUS driver. The NVML library is used for read-only NVIDIA temperature monitoring. [ASUS fan-interface reference](https://github.com/Karmel0x/AsusFanControl) and [NVIDIA NVML documentation](https://docs.nvidia.com/deploy/nvml-api/latest/nvml-api-reference.html)
