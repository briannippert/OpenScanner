# Settings

Open **Settings** from the header. Pick a page from the list on the left (a row of tabs on a phone). Changes apply immediately.

The pages are in two groups: **Settings** (Audio, Transcription, Radios, Notifications, Call Information, Recordings & Storage, Display) and **System** (Software Update, Diagnostics, Power).

![Settings, with the list of pages on the left](../assets/settings.png){ .screenshot }

On a phone the pages are a row of tabs, and Settings fills the screen.

![Settings on a phone](../assets/settings-phone.png){ .screenshot width="320" }

## Audio

**Stereo layout** controls live Fast Scan audio for all listeners. OpenScanner sorts channels by frequency across receivers. Each channel keeps its position even when other channels go quiet.

- **Stereo spread** (default) gradually pans from left to right.
- **Alternate left/right** sends the lowest frequency left, the next right, then repeats.
- **Split by halves** sends the lower frequencies left and the upper frequencies right. With an odd number of channels, the middle frequency goes left.

A single channel stays centered. Recordings and transcription stay mono.

**NFM noise reduction** reduces hiss on narrowband FM channels. It starts **Off**. Try **Moderate** first, **Light** if quiet words sound muffled, or **Aggressive** for especially noisy reception.

The setting applies immediately to live listening and new audio recorded by the scanner. Local and remote transcription use the same recording. Existing recordings stay unchanged. Fire tone and MDC1200 detection use the original signal at every level.

## Transcription

Backend, model and thread count for speech-to-text. See [Transcription](transcription.md).

With an [AI server](ai-server.md) as the remote server, this section also has **AI call analysis** and **Analyze history**. See [Call map](map.md).

## Radios

Shown once OpenScanner has found a dongle. It lists every RTL-SDR it has seen, attached or not.

- **Channel assignment** — **Auto** divides channels between the dongles for you; **Manual** uses the SDR you pick for each channel. See [Multiple SDRs](multiple-sdrs.md#auto-and-manual-assignment).
- The summary line shows how the channels are covered, e.g. *5 of 7 channels fast-scanned across 2 SDRs · 2 hopping on SDR 2*.
- **Rescan** looks for dongles again straight away, after plugging one in.

Each dongle has a card:

| Setting | Description |
|---|---|
| **Name** | Your name for the dongle, e.g. `Roof`. |
| **On/off switch** | Stop using the dongle without unplugging it. |
| **Gain** | **Automatic**, or **Manual** with a value in dB. This is the gain in use now; the ones for other kinds of channel are under **Advanced**. See [Gain](multiple-sdrs.md#gain). |
| **PPM** | The dongle's crystal error. See [Frequency correction](#frequency-correction). |
| **Remove** | Shown only for an unplugged dongle. Forgets its settings and clears channels pinned to it. If plugged in again, it appears as a new SDR. |

The card also says what the dongle is doing: fast-scanning a range, hopping through some channels, or idle.

**Overloaded: lower the gain** appears when strong signals have cut off 1% or more of the dongle's samples in the last five minutes. An overload can garble every channel on the dongle, not only the strong one. The button in the warning sets a lower gain. If the warning comes back, lower it again.

![An unplugged SDR with its Remove control in Radio settings](../assets/settings-radios.png){ .screenshot }

## SDR Tuning

Shown instead of **Radios** when no dongle can be listed (none is plugged in yet, or `rtl_test` is missing). These single settings then apply to the default dongle.

### Tuner Gain

**Automatic** uses the tuner's own gain control. **Manual** sets a fixed gain in dB.

- **Raise it** if weak signals are being missed.
- **Lower it** if a strong nearby transmitter is overloading the receiver.

### Frequency Correction

The dongle's crystal error, in parts per million (ppm). Dongles without a temperature-compensated oscillator (TCXO) are commonly 20–60 ppm off. At VHF that is several kHz — enough to push a narrowband channel out of the passband and break digital decoding.

To calibrate each SDR independently, open **Settings → Radios** and let FastScan
receive a strong transmitter known to be on frequency. Each receiver collects
up to 51 readings per channel. For P25 it requires recent voice link-control
activity. It drops idle readings and waits for at least 21 samples with a
median absolute deviation of 100 Hz or less.

Hover over **Apply** to check the reference channel and median offset. Click
to save the suggested whole-PPM correction for that receiver. This restarts
its capture. Check the estimate again after a few more calls. A transmitter
can itself be off frequency, so verify the result against another channel
when possible. Suggestions expire after five minutes without usable samples
and are withheld if channel estimates disagree by more than one ppm.

## Notifications

Push [fire tone-outs](fire-tones.md#phone-notifications) to your phone with ntfy.

## Call Information

What OpenScanner adds to the calls in your history.

- **Default 10-code state** and **10-code meanings**: what to show for [10-codes in transcripts](history.md).
- **PowerDMS department**: the name in your department's public PowerDMS address. When set, the [history](history.md#powerdms-daily-log) links to each day's daily log. Leave blank to disable.

![The Call Information page](../assets/settings-calls.png){ .screenshot }

## Recordings & Storage

Shows how much disk is used, and how much of that is recordings and the database.

**Download transcripts** saves every transcript as a CSV file; see [Exporting transcripts](transcription.md#exporting-transcripts). **Download recordings** saves every recording as a ZIP file, which can be large.

**Delete All Recordings** removes every recording. This cannot be undone.

Recordings are also cleaned up automatically when the disk runs low; see [Automatic cleanup](history.md#automatic-cleanup).

## Display

**Dashboard layout** switches the dashboard between **Ops**, the default with everything on one screen, and **Classic**, the original layout. The choice is saved in this browser only, so each screen can use its own. See [The dashboard](dashboard.md).

**Main panel** chooses what the dashboard lists: **Calls** (the default), **Incidents**, or **Split** for both. It appears only while AI call analysis is on. Also saved in this browser only. See [Calls, incidents or both](dashboard.md#calls-incidents-or-both).

Enable **Hide incomplete radio ID trails** to show the participant list for a conversation only when every radio has an [alias](aliases.md). This setting also applies only to this browser.

![The Display page](../assets/settings-display.png){ .screenshot }

## Software Update

The installed **Software Version** and the **Git Commit** it was built from (include these when reporting a problem), and the update controls. See [Updating](../updating.md). The <span class="chip chip--warn">UPDATE</span> badge in the header opens this page.

![The Software Update page, with an update available](../assets/settings-update.png){ .screenshot }

## Diagnostics

The live **System Debug** view, and a button that opens **RF Spectrum Debug**. See [Diagnostic tools](../troubleshooting.md#diagnostic-tools) for what each one shows.

![The Diagnostics page](../assets/settings-diagnostics.png){ .screenshot }

## Power

**Uptime** is how long the device has been running since it last started, and when that was.

**Reboot** restarts the whole device (the Pi), after you confirm. Scanning, recording and live audio stop for everyone until it is back up, usually within a minute or two. The page reconnects by itself.

The button works only on an installed OpenScanner running under systemd. When OpenScanner is run from a source checkout, the button is disabled, so it can't reboot a development machine.
