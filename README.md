# ASUS X571LI Fan Control

A Linux desktop app and command-line tool for both fans in the ASUS VivoBook X571LI. It uses the laptop’s ASUS fan mailbox for direct control and reads two independent tachometers.

Tested on **Zorin OS 18.1**, kernel **7.0.0-44-generic**, and BIOS **X571LI.311**. Both drivers check the board and BIOS before they access the controller. Support for other models and BIOS versions is unverified.

## Windows preview

A separate x64 Windows desktop app and EXE installer are available as a preview. [Windows setup and compatibility](windows/README.md)

## Modes

| Mode | Behavior |
| --- | --- |
| **Silence** | Stops both fans below 60 °C and starts them at quiet speed at 60 °C. Firmware takes over at 70 °C, when the discrete GPU powers up, or if a required sensor is unavailable. |
| **Auto** | Linux starts both fans at quiet speed after 10 continuous seconds above 70 °C; Windows waits 20 continuous seconds. Both keep them running until the temperature falls below 65 °C and use full speed immediately at 80 °C. |
| **Performance** | Runs both fans at full speed regardless of temperature. |

The app shows the temperature and what the fans are doing. Your selection continues after you close the window. Auto gives control back to firmware if the discrete GPU powers up or a required temperature cannot be read. The driver restores firmware control before suspend and starts under firmware control after reboot. Select **Auto** in the app to enable the delay again.

The desktop app follows the system display language in English, French, or Arabic. Other languages fall back to English. Reopen the app after changing the system language.

## Install on Zorin or Ubuntu

Check that the board and BIOS match.

```sh
cat /sys/class/dmi/id/board_name /sys/class/dmi/id/bios_version
```

Install the build tools, running kernel headers, and desktop dependencies. The installer uses systemd and PolicyKit.

```sh
sudo apt update
sudo apt install build-essential git kmod "linux-headers-$(uname -r)" \
  python3-gi gir1.2-gtk-4.0 pkexec mokutil openssl
git clone https://github.com/AzizBahloul/asus-x571li-fan-control.git
cd asus-x571li-fan-control
make
sudo ./install.sh
```

### Secure Boot

If the installer reports that key enrollment is needed, import the public signing certificate and choose a one-time password.

```sh
sudo mokutil --import /var/lib/x571li-fan/module.der
sudo reboot
```

At the blue **MOK Management** screen, choose **Enroll MOK → Continue → Yes**, enter that password, then choose **Reboot**. The drivers load at startup. The installer creates and stores the private signing key locally with root-only access. [Ubuntu Secure Boot documentation](https://documentation.ubuntu.com/security/security-features/platform-protections/secure-boot/)

Open **Fan Control** from the applications menu or run `x571fan-gui`. The desktop may ask for administrator authentication when you change modes. Run `x571fan status` to confirm that the drivers loaded.

## Terminal commands

| Command | Effect |
| --- | --- |
| `x571fan status` | Shows cooling mode, CPU temperature, and the two fan tachometer readings |
| `sudo x571fan boost` | Runs both fans at full speed for 45 seconds |
| `sudo x571fan boost 90` | Runs both fans at full speed for a specified duration from 1 to 120 seconds |
| `sudo x571fan auto` | Hands both fans back to firmware immediately |

The tachometers report raw periods. Lower nonzero readings indicate faster rotation. In the hardware test, a timed boost took both fans from approximately 980 counts to about 390 counts, roughly 2.5 times their starting speed. The timer returned control to firmware after the boost.

The separate `standard` and `performance` CLI commands select the BIOS profile. Use the desktop **Performance** button or the timed `boost` command for verified full-speed control. The two BIOS profiles produced similar speeds in CPU-only testing.

## Update after a kernel upgrade

Boot into the new kernel and install its headers, then run `make clean && make` and `sudo ./install.sh` again. The installer reuses the existing signing key. If a previous driver build is currently loaded, reboot to use the replacement.

If the app shows **Fan driver unavailable**, check the model, BIOS, and service log.

```sh
systemctl status x571li-fan.service
journalctl -b -u x571li-fan.service
```

## Implementation

`x571li_fan.c` reads the BIOS tachometer fields and switches firmware profiles. `x571li_boost.c` checks the ASUS Healthy Table version and fan count before exposing direct fan controls. The kernel checks temperatures during Silence and handles automatic recovery independently of the desktop app. [ASUS Healthy Table protocol notes](https://github.com/Keyitdev/asus-fan-control-ec/blob/master/HOW-IT-WORKS.md)

[GPL-2.0-only](LICENSE)
