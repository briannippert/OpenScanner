# OpenScanner

[![.NET CI](https://github.com/briannippert/OpenScanner/actions/workflows/dotnet.yml/badge.svg)](https://github.com/briannippert/OpenScanner/actions/workflows/dotnet.yml)
[![Frontend Build and Lint](https://github.com/briannippert/OpenScanner/actions/workflows/frontend.yml/badge.svg)](https://github.com/briannippert/OpenScanner/actions/workflows/frontend.yml)
[![Latest release](https://img.shields.io/github/v/release/briannippert/OpenScanner)](https://github.com/briannippert/OpenScanner/releases/latest)
[![MIT license](https://img.shields.io/github/license/briannippert/OpenScanner)](LICENSE)

OpenScanner turns a Raspberry Pi and one or more RTL-SDR dongles into a radio scanner you use from a web browser. It scans your channels, decodes **P25, DMR and analog FM**, records received calls and transcribes it with Whisper. It also runs as a desktop app, and can use a Baofeng DM-1701 as a receiver.

![The OpenScanner dashboard with the navigation menu expanded](docs/assets/screenshot.png)

**📖 [Help and user guide](https://briannippert.github.io/OpenScanner/)**: installation, first run, every feature and troubleshooting.

## Features

### Radio

- **P25 Phase 1 and DMR** digital voice, decoded with DSD-FME. P25 Phase 2 and following trunked P25 calls are experimental. DMR channels can be limited to a time slot, color code or talkgroup.
- **[P25 simulcast reception](https://briannippert.github.io/OpenScanner/guide/channels/#p25-decoding)** on RTL-SDR. New P25 channels default to Automatic. You can lock individual channels to C4FM or Simulcast (LSM / CQPSK) if audio breaks up. Automatic and Simulcast are experimental.
- **Analog FM**, narrow or wide, with voice filtering, squelch and a monitor button.
- **[Encrypted P25 and DMR](https://briannippert.github.io/OpenScanner/guide/channels/#encryption)** with keys you supply, for systems you are authorized to monitor. DMR AES-256 has been tested with real transmissions; the other types haven't yet.
- **Fast scanning**: channels that fit in one 2.4 MHz window are all monitored at once. For wider spreads, a single dongle normally hops between frequencies. [High priority](https://briannippert.github.io/OpenScanner/guide/multiple-sdrs/#auto) can keep one window active at the cost of skipping other channels.
- **[Scan groups](https://briannippert.github.io/OpenScanner/guide/channels/#scan-groups)** let you pause and resume a set of channels together.
- **[Import and export](https://briannippert.github.io/OpenScanner/guide/channels/#importing-and-exporting-sdr-channels)** move SDR channels between installations using JSON or CSV.
- **[Multiple SDRs](https://briannippert.github.io/OpenScanner/guide/multiple-sdrs/)**: plug in more dongles and OpenScanner divides the channels between them, or assign them yourself.
- **[DM-1701 receiver](https://briannippert.github.io/OpenScanner/guide/dm1701/)**: use a Baofeng DM-1701 running RadioFoundry instead of a dongle, or together with one. With both, you choose which of them listens to each channel.
- **[Desktop app](https://briannippert.github.io/OpenScanner/guide/desktop/)**: OpenScanner for Windows, macOS and Linux, with a tray icon, notifications, hotkeys and a mini player.

### Recordings and alerts

- **[Transcription](https://briannippert.github.io/OpenScanner/guide/transcription/)** on the device with whisper.cpp, or on a faster machine.
- **[History](https://briannippert.github.io/OpenScanner/guide/history/)** you can search by transcript, channel or frequency, with playback, favorites and downloads.
- **Header search** finds recorded transcripts alongside channels and commands, then opens a selected recording in the dashboard.
- **[Fire tone-outs](https://briannippert.github.io/OpenScanner/guide/fire-tones/)**: detects the paging tones you define, and can push alerts to your phone through ntfy.
- **[Radio aliases](https://briannippert.github.io/OpenScanner/guide/aliases/)** show names instead of radio IDs and talkgroup numbers.
- **[Statistics](https://briannippert.github.io/OpenScanner/guide/statistics/)** in the main pane: busiest channels, talkgroups and radios, and when your area is active.

### Web interface

- **[Dashboard](https://briannippert.github.io/OpenScanner/guide/dashboard/)** with live audio, channels, the call log and radio health on one screen. The navigation menu can expand to show labels; a classic layout is also available.
- **[Radio settings](https://briannippert.github.io/OpenScanner/guide/settings/#radios)** let you remove unplugged dongles from the device list.
- **Shared state**: holds and avoids stay in sync across every open browser.
- **Updates from the browser**, on a stable or beta track. An update that fails to start is rolled back.

![Statistics in the main pane with the navigation menu expanded](docs/assets/statistics.png)

### Optional AI server

[OpenScanner.AIServer](https://github.com/briannippert/OpenScanner.AIServer) runs on a more powerful machine, ideally one with an NVIDIA GPU. It adds:

- Faster transcription.
- Call types, summaries and locations, taken from the transcripts by a local LLM.
- A live **[call map](https://briannippert.github.io/OpenScanner/guide/map/)** and an experimental **[daily report](https://briannippert.github.io/OpenScanner/guide/daily-report/)** of incidents.

See [AI server](https://briannippert.github.io/OpenScanner/guide/ai-server/) to set it up.

## What you need

| Part | Recommendation |
|---|---|
| **Computer** | A Raspberry Pi 5 is recommended, because transcription is CPU-heavy. Any 64-bit ARM or x86-64 machine running Raspberry Pi OS, Ubuntu or Debian works. |
| **Radio** | One or more RTL2832U-based RTL-SDR dongles, such as the RTL-SDR Blog v3 or v4. Or a [DM-1701](https://briannippert.github.io/OpenScanner/guide/dm1701/). |
| **Antenna** | One tuned for the bands you listen to, typically 150–800 MHz for public safety. |
| **GPS** *(optional)* | Any USB receiver that works with `gpsd`. |

## Install

```bash
curl -fsSL https://github.com/briannippert/OpenScanner/releases/latest/download/install.sh | sudo bash
```

This installs the latest stable release as a systemd service. You don't need to clone the repo or install .NET or Node. The radio decoders are built from source on the device, which takes a few minutes.

Then open `http://<your-device-ip>` and [add your first channel](https://briannippert.github.io/OpenScanner/first-run/).

- **On your own computer:** the [desktop app](https://briannippert.github.io/OpenScanner/guide/desktop/) for Windows, macOS and Linux
- **As a server on macOS:** [built from source](https://briannippert.github.io/OpenScanner/development/#macos)
- **More about installing:** [installer options and file locations](https://briannippert.github.io/OpenScanner/install/)
- **Moving from an old git-clone install:** [upgrade steps](https://briannippert.github.io/OpenScanner/updating/#upgrading-from-a-git-clone-install)

## Manage

| Task | How |
|---|---|
| Update | **Settings → Software Update**, or run the install command again |
| Check status | `systemctl status openscanner` |
| Follow the logs | `journalctl -u openscanner -f` |
| Back up | Copy `/opt/openscanner/data` (database and recordings). The database includes any encryption keys you saved. |
| Uninstall | `sudo /opt/openscanner/app/scripts/uninstall.sh` keeps your data; add `--purge` to delete it too |

## Development

The server is ASP.NET Core (.NET 10), the client is React and TypeScript, and the desktop app is Electron. Building from source needs the .NET 10 SDK and Node 22. Building the server also builds the client.

```bash
git clone https://github.com/briannippert/OpenScanner.git
cd OpenScanner

# System libraries and radio decoders (on macOS: ./scripts/install_mac.sh)
sudo ./scripts/install.sh --deps-only

cd server/OpenScanner.Server
dotnet run --urls "http://0.0.0.0:8080"
```

Then open `http://localhost:8080`. The REST API is documented at `/swagger` on any running instance.

**No SDR?** Set `"Radio": { "Provider": "Mock" }` in `server/OpenScanner.Server/appsettings.Development.json` to run the whole UI on sample audio.

The [development guide](https://briannippert.github.io/OpenScanner/development/) covers local Whisper, tests, screenshots, releases and the docs site.

## License

OpenScanner is [MIT licensed](LICENSE). Third-party licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

It is built on [DSD-FME](https://github.com/lwvmobile/dsd-fme) and [mbelib](https://github.com/szechyjs/mbelib) for digital voice, [whisper.cpp](https://github.com/ggerganov/whisper.cpp) for transcription, [FftSharp](https://github.com/swharden/FftSharp) for the live spectrum and [NSwag](https://github.com/RicoSuter/NSwag) for the API docs.
