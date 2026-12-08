# Steam Deck

OpenScanner and the [AI server](guide/ai-server.md) both run on a Steam Deck. The scanner gets a
handheld layout at `/deck`, which you can drive with touch or the Deck's controls. You can launch it
from Game Mode like a game.

## What you need

- A Steam Deck (LCD or OLED) on SteamOS 3.5 or later. That release includes distrobox and podman.
- An RTL-SDR dongle and a USB-C hub or adapter.
- Clones of this repository and of [OpenScanner.AIServer](https://github.com/briannippert/OpenScanner.AIServer),
  side by side (for example `~/dev/OpenScanner` and `~/dev/OpenScanner.AIServer`).
- About 8 GB of free space for the toolchains, the models and the build.

## Install

Do this in Desktop Mode, in Konsole:

```bash
cd ~/dev/OpenScanner
scripts/steamdeck/setup.sh
```

SteamOS keeps its system files read-only, so the script installs everything in your home directory
and in a Debian container named `openscanner`:

| What | Where |
|---|---|
| rtl-sdr, dsd-fme, mbelib, ffmpeg | inside the `openscanner` distrobox |
| .NET 10 SDK, Node 22 | `~/.dotnet`, `~/.local/node` |
| whisper.cpp, built with Vulkan for the Deck's GPU | `~/openscanner/whisper` |
| OpenScanner (server and client) | `~/openscanner/scanner` |
| AI server | `~/openscanner/ai` |
| Ollama and its model | `~/openscanner/ollama` |
| Start, stop and launch scripts | `~/openscanner/bin` |

It installs three `systemd --user` services: `openscanner`, `openscanner-ai` and
`openscanner-ollama`. It starts them once to point OpenScanner's transcription at the local AI
server, then stops them again. They run only on demand (see below), so nothing keeps running in the
background.

The defaults are sized for the Deck's 16 GB of shared memory: Whisper `small.en` and `qwen3:1.7b`.
To use different models:

```bash
scripts/steamdeck/setup.sh --whisper-model base.en --llm-model qwen3:4b
```

To skip the AI server: `--skip-ai`.

### RTL-SDR access and the Steam shortcut

```bash
scripts/steamdeck/finish-setup.sh
```

This does the two steps that touch the rest of the system:

1. **RTL-SDR access.** It adds a udev rule for the dongle and stops the kernel's DVB-T driver from
   claiming it. Both settings go in `/etc`, which SteamOS keeps across updates. This step asks for
   your sudo password; if you have never set one, run `passwd` first.
2. **Steam shortcut.** It adds **OpenScanner** to your library as a non-Steam game that runs
   `~/openscanner/bin/deck-launch.sh`, with the **Gamepad with Mouse Trackpad** controller layout
   already selected. That layout sends the buttons to the page as a real controller, and the right
   trackpad still moves a pointer. Steam rewrites these files when it exits, so the script closes
   Steam (asking first), makes the change, and starts it again. Both files are backed up as
   `*.openscanner-bak` first.

Running it again is safe: it updates the shortcut instead of adding a second one. Use `--skip-sdr`
or `--skip-steam` to do only one step. Then unplug the dongle, plug it back in, and check that it's
detected:

```bash
distrobox enter openscanner -- rtl_test -t
```

To add the shortcut by hand instead: in Desktop Mode, choose **Games → Add a Non-Steam Game →
Browse** in Steam and select `~/openscanner/bin/deck-launch.sh`. Then, in Game Mode, open the entry,
go to **⚙ → Controller settings** and pick a **Gamepad** template.

## Launching

The shortcut runs `deck-launch.sh`. It starts the services (and the container) when you launch the
game, and stops them all when you exit, which takes 10 to 30 seconds. If Steam force-closes the
launcher, a small watcher outside Steam's process tree still stops them. It opens
`http://127.0.0.1:5212/deck` full screen in Chromium. If Chromium isn't installed, it installs it from
Flathub; if that fails, it uses Firefox. The browser profile is separate, so the kiosk settings never
touch your everyday browser.

## Controls

| Button | Action |
|---|---|
| D-pad / left stick | Move between controls |
| A | Select / press |
| B | Back: close a dialog or menu, or return to the Scanner tab |
| X | Hold the current channel, or resume scanning |
| Y | Skip the current channel |
| L1 / R1 | Previous / next tab |
| L2 / R2 | Volume down / up |
| ☰ (Menu) | Open the menu: settings, channels, aliases, fire tones, statistics, map |
| ⧉ (View) | Pause or resume the clip that's playing; otherwise open search |

Touch works everywhere. To type in a text field, press **Steam + X** to bring up the on-screen
keyboard.

If you keep Steam's default *Web Browser* controller layout instead of *Gamepad*, the D-pad still
moves focus (it arrives as arrow keys), and A and B act as Enter and Escape. X, Y and the bumpers won't
work in that layout.

Browsers need a button press before they play live audio. The Deck page opens with a
**Press A or tap to start** screen for this.

## Day to day

Nothing runs until you launch OpenScanner from Steam, and everything stops when you exit it. To run
it from Desktop Mode, for example to use the desktop dashboard from another device:

```bash
~/openscanner/bin/start.sh          # start everything and wait until it answers
~/openscanner/bin/stop.sh           # stop everything (add --container to also stop the box)
journalctl --user -u openscanner    # logs (also openscanner-ai, openscanner-ollama)
```

If the services were already running when you launch from Steam, exiting leaves them running.

While running, the scanner listens on all interfaces at port 5212, so other devices on your network
can open the desktop dashboard at `http://<deck-ip>:5212/`.

To pick up new code from your checkouts, run `setup.sh` again. It skips the steps that are already
done and republishes both apps.

## Troubleshooting

- **"No SDR connected" in the top bar.** Run `scripts/steamdeck/finish-setup.sh --skip-steam` and replug the dongle. Check
  `lsusb | grep -i rtl` on the host, then `rtl_test -t` inside the box.
- **Transcription is slow.** Use a smaller Whisper model (`--whisper-model base.en`). The Vulkan build
  runs on the GPU. If Vulkan isn't available it falls back to the CPU, so check
  `distrobox enter openscanner -- vulkaninfo --summary`.
- **The buttons do nothing in Game Mode.** Set the shortcut's controller layout to **Gamepad**
  (see above).
- **No audio.** Press A on the start screen. Then check the Deck's volume and the page's own volume,
  which L2 and R2 change.
