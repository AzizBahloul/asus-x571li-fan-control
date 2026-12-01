# ASUS X571LI Fan Control for Windows

This preview brings the three Linux controls to a Windows desktop app. It targets **64-bit Windows 10 or 11** on the **ASUS VivoBook X571LI with BIOS X571LI.311**. The installer and temperature policy were checked from Linux. Installation and service startup have been verified on Windows 11 with BIOS X571LI.311; physical fan response through the Windows ASUS driver still needs verification.

## Install

1. Confirm the exact model and BIOS in PowerShell:

   ```powershell
   Get-CimInstance Win32_BaseBoard | Select-Object Product
   Get-CimInstance Win32_BIOS | Select-Object SMBIOSBIOSVersion
   ```

   They must report `X571LI` and `X571LI.311`. Do not use manual fan control on an unverified model or BIOS.
2. Install or update **ASUS System Control Interface v3** and **MyASUS** from ASUS. The **ASUS System Analysis** service must be running. [X571LI drivers and downloads](https://www.asus.com/supportonly/x571li/helpdesk_download/)
3. Download **ASUS-X571LI-Fan-Control-Setup-x64.exe** from the [Windows preview release](https://github.com/AzizBahloul/asus-x571li-fan-control/releases/tag/windows-v0.1.1). Check the downloaded file against the SHA-256 value in `SHA256SUMS.txt` before running it:

   ```powershell
   Get-FileHash .\ASUS-X571LI-Fan-Control-Setup-x64.exe -Algorithm SHA256
   ```

   The preview installer is unsigned, so Windows may warn before launch. Run the verified installer and approve its administrator prompt. Setup installs the app and a local Windows service.
4. Open **ASUS X571LI Fan Control** from the Start menu. The controls are enabled only after the service validates the ASUS driver and detects both fans. Confirm that both fan readings appear before selecting a mode.

### First-install note for release v0.1.1

The v0.1.1 installer may show **“Setup could not stop the fan service”** on a first install, when that service does not exist yet. This is fixed in the installer source on `main`; the published v0.1.1 installer is unchanged. To finish installing v0.1.1, open **PowerShell as Administrator** and register the stopped service before running the installer again:

```powershell
New-Service -Name AsusX571Fan `
  -BinaryPathName '"C:\Program Files\ASUS X571LI Fan Control\AsusX571Fan.exe" --service' `
  -DisplayName 'ASUS X571LI Fan Control' `
  -StartupType Manual
```

The executable does not need to exist yet. The installer copies it, configures service recovery and delayed startup, and starts the service. If the service already exists, do not run `New-Service` again; close the installer and rerun it after the first attempt has fully exited.

The setup file includes the .NET runtime. The service loads ASUS's signed library from the Windows Driver Store. If the ASUS driver version does not expose the required fan controls, the app reports the error and disables manual control.

## Modes

| Mode | Behavior |
| --- | --- |
| **Silence** | Uses the warmer CPU or GPU reading. It requests fan stop below 60 °C, quiet speed from 60 °C up to 70 °C, and firmware control at 70 °C or if either reading is unavailable. |
| **Auto** | Starts both fans at quiet speed after 10 continuous seconds above 70 °C. It keeps them running until the temperature falls below 65 °C and uses full speed immediately at 80 °C. |
| **Performance** | Requests full speed on both fans regardless of temperature. |

Auto and Silence need CPU and GPU temperature readings. If either reading is unavailable, firmware takes control. The selection stays active after closing the window. The service restores firmware control on suspend, shutdown, and service stop. Windows is configured to restart the service after a crash, and the service starts under firmware control. Select **Auto** in the app to enable the delay again. Uninstall from **Settings → Apps → Installed apps**.

Keep the app on **Auto** unless you intentionally want a different fan policy. **Performance** requests full fan speed continuously; return to **Auto** to restore temperature-based control.

The app follows the Windows display language in English, French, or Arabic. Other languages fall back to English. Reopen the app after changing the display language.

## Build the EXE installer

Install the **.NET 8 SDK** and **NSIS 3**, then run the build script from PowerShell. It creates the setup EXE and a SHA-256 checksum in `windows/dist`.

```powershell
.\windows\build.ps1
```

The Windows backend uses ASUS Healthy Table functions exposed by the local ASUS driver. The NVML library is used for read-only NVIDIA temperature monitoring. [ASUS fan-interface reference](https://github.com/Karmel0x/AsusFanControl) and [NVIDIA NVML documentation](https://docs.nvidia.com/deploy/nvml-api/latest/nvml-api-reference.html)
