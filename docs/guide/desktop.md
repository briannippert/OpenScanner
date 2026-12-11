# Desktop app

The desktop app runs the whole scanner on your computer: the server, the web page in its own window, and some extras. It works with:

| | DM-1701 | RTL-SDR: FM and AM | RTL-SDR: P25 and DMR |
|---|---|---|---|
| **Windows** 10 and 11 | yes | yes | yes, after a download in the app |
| **macOS** (Apple silicon) | yes | yes | with dsd-fme installed |
| **Linux** (x64) | yes | yes | with dsd-fme installed |

Turn the receivers on under **Desktop settings**. Both are on at first, and work as one scanner: [each channel is listened to by one of them](dm1701.md#together-with-an-rtl-sdr). One that isn't plugged in is waited for.

The DM-1701 needs the [RadioFoundry firmware](dm1701.md), and on Windows and macOS also [OpenScanner's changes to it](#updating-the-radios-firmware), which the app can install. Plug it in and the app switches it to network mode and starts scanning. Quit the app before you program or flash the radio.

## Installing

The app isn't signed, so the first start needs one extra step:

- **Windows**: on the SmartScreen warning choose **More info**, then **Run anyway**.
- **macOS**: after the first try, open **System Settings → Privacy & Security** and choose **Open Anyway**.
- **Linux**: make the AppImage executable and run it. It needs FUSE.

## Using an RTL-SDR

The app includes the rtl-sdr programs, also for the RTL-SDR Blog V4. Any number of dongles work, as on a [normal install](../install.md). Other kinds of SDR (HackRF, Airspy, SDRplay) don't.

The system has to let programs use the dongle:

- **Windows**: it needs the WinUSB driver once. Plug the dongle in, start [Zadig](https://zadig.akeo.ie), choose **Options → List All Devices**, then **Bulk-In, Interface (Interface 0)**, and install **WinUSB**. Do this for each dongle.
- **Linux**: install your distribution's `rtl-sdr` package, which has the udev rules, and plug the dongle in again.
- **macOS**: nothing to do.

### P25 and DMR

These need [dsd-fme](https://github.com/lwvmobile/dsd-fme), which the app doesn't include because of [the patent notice on a part of it](../install.md):

- **Windows**: choose **Download the P25 and DMR decoder** under **Desktop settings**. This gets the build from dsd-fme's own GitHub page (38 MB) and checks that it is the expected file.
- **Linux** (Debian, Ubuntu): `sudo scripts/install.sh --deps-only` from a copy of this repository builds and installs it.
- **macOS**: `scripts/install_mac.sh --deps-only` does the same.

Restart the app after installing it on Linux or macOS.

## What it adds

- **Tray icon**: closing the window keeps the scanner running. The tray menu shows what is on the air and has hold, skip, mute and the DM-1701's zones. On GNOME the tray needs the AppIndicator extension, which Ubuntu includes; without it, start the app again to get the window back.
- **Notifications** for fire tone-outs and radio emergencies, and for calls on the channels you choose.
- **Hotkeys** that work in every app: hold (++ctrl+alt+h++), skip (++ctrl+alt+k++), mute (++ctrl+alt+m++) and the mini player (++ctrl+alt+p++). On Wayland the desktop may ask you to allow them.
- **Mini player**: a small window that stays on top. Double-click the name to open the main window.
- **Start at login**, in the tray.
- **Updates** from the GitHub releases, installed when you quit. On macOS the app only tells you about them.

All of this is under **Desktop settings** in the tray menu or the **Scanner** menu. Only this computer can open the scanner's page.

Channels and recordings are in the app's data folder: `%APPDATA%\OpenScanner`, `~/Library/Application Support/OpenScanner` or `~/.config/OpenScanner`. `server.log` there has the scanner's log.

## Updating the radio's firmware

When a connected DM-1701 runs RadioFoundry without OpenScanner's changes, the app offers to install them. You can also open **Radio firmware…** in the tray menu or the **Scanner** menu. The changes are:

- P25 and NXDN audio reaches the computer (without them it is nearly silent);
- the radio doesn't take over [internet addresses](dm1701.md#the-radios-network-routes);
- simplex DMR calls don't drop: the receiver no longer depends on the slot label, and is tuned to the channel on VHF instead of 1250 Hz below it. The tuning was measured on one radio.

The app says when to put the radio in update mode: off, hold PTT and the side key above it (SK1), and switch it on. It then replaces the RadioFoundry in the radio with the version in the app. Channels, settings, the bootloader and the voice codec aren't touched. If it is interrupted, the radio won't start until you run it again, and the app offers that.

The app won't install it on:

- **a radio with Baofeng's firmware**: install RadioFoundry with its own installer first;
- **another model**;
- **a newer RadioFoundry** than the one in the app, because that would be a step back;
- **a radio without its voice codec**: RadioFoundry's installer can put it back.

On **Windows** the radio's update mode needs the WinUSB driver once, set with [Zadig](https://zadig.akeo.ie) for "Digital Radio in USB mode". On **Linux** it may need a udev rule, which the app shows under **Details**.

## Building it

For development in Rider, open `server/OpenScanner.slnx`, select the shared **Desktop** run configuration. It installs desktop dependencies if needed and builds the client and server bundle before starting Electron.

```bash
cd desktop
npm ci
npm run dist    # the installer for this system, in desktop/dist
```

Without `--whisper`, `--ffmpeg`, `--rtl-sdr` and `--flasher` (see `bundle.mjs`) the app uses the ffmpeg and rtl-sdr programs on your `PATH`, and has no local transcription and no firmware update. `rtl-sdr/build.sh` makes the rtl-sdr programs. `firmware/build-flasher.sh` makes the flasher, and `firmware/build-firmware.sh` builds the radio's firmware from `firmware/radiofoundry.patch`. The **Desktop app** workflow on GitHub builds all three systems with all of them included.
