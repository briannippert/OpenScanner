# OpenScanner

OpenScanner turns a Raspberry Pi and one or more RTL-SDR dongles into a web-based radio scanner. It scans your channels, decodes P25, DMR and analog FM, records received calls, transcribes it with Whisper, and shows it all live in your browser.

![The OpenScanner dashboard with the navigation menu expanded](assets/screenshot.png){ .screenshot }

## What it does

- **Scans and decodes** P25 Phase 1 and DMR digital voice, and analog FM.
- **[P25 Phase 2](guide/channels.md#p25-phase-2)** (experimental) on fixed frequencies.
- **[Trunked P25 systems](guide/channels.md#trunked-p25-systems)** (experimental): follow calls from one control channel, within the 2.4 MHz an SDR hears at once.
- **[P25 simulcast reception](guide/channels.md#p25-decoding)** on SDRs. New P25 channels start in Automatic. You can choose a fixed mode for each channel.
- **[Encrypted P25 and DMR](guide/channels.md#encryption)** with keys you supply, for systems you are authorized to monitor.
- **[Scan groups](guide/channels.md#scan-groups)** let you pause and resume a set of channels together.
- **[Import and export](guide/channels.md#importing-and-exporting-sdr-channels)** move SDR channels between installations using JSON or CSV.
- **[Multiple SDRs](guide/multiple-sdrs.md)**: add dongles to cover more channels at once.
- **[DM-1701 receiver](guide/dm1701.md)**: use a Baofeng DM-1701 instead of a dongle, or together with one.
- **[Desktop app](guide/desktop.md)** for Windows, macOS and Linux.
- **Records and transcribes** every transmission, so you can read back what you missed.
- **Searchable history** by transcript text, channel or frequency, with one-click playback.
- **Header search** for recorded transcripts, channels and commands.
- **Statistics in the main pane** for traffic totals and activity patterns.
- **Optional AI server**: offload transcription to a faster machine and get a live [call map](guide/map.md), an [incident board](guide/incidents.md) and a [daily report](guide/daily-report.md). See [AI server](guide/ai-server.md).
- **Fire tone-out alerts** when a two-tone page you care about goes out, optionally pushed to your phone.
- **Live across devices**: holds, avoids and status stay in sync in every open browser.
- **Expandable navigation** with labels when you want them, and a way to remove unplugged SDRs in Settings.
- **Updates** from the web UI.

## Where to start

<div class="grid cards" markdown>

- **[Install](install.md)**

    One command on a Raspberry Pi or any 64-bit Debian-based machine.

- **[Desktop app](guide/desktop.md)**

    The whole scanner on your own computer.

- **[First run](first-run.md)**

    Add your first channel and hear something.

- **[User guide](guide/dashboard.md)**

    What everything on the screen does.

- **[Troubleshooting](troubleshooting.md)**

    No audio, no SDR, no transcripts.

</div>

## What you need

| Part | Recommendation |
|---|---|
| **Computer** | Raspberry Pi 5 recommended (Whisper transcription is CPU-heavy). Any 64-bit ARM or x86-64 machine running Raspberry Pi OS, Ubuntu or Debian works. |
| **Radio** | One or more RTL2832U-based RTL-SDR dongles, such as the RTL-SDR Blog v3 or v4. Or a [DM-1701](guide/dm1701.md). |
| **Antenna** | One tuned for the bands you listen to, typically 150–800 MHz for public safety. |
| **GPS** *(optional)* | Any USB GPS receiver that works with `gpsd`. |
| **AI server** *(optional)* | A Linux machine, ideally with an NVIDIA GPU, running [OpenScanner.AIServer](guide/ai-server.md) for faster transcription and the call map. |
