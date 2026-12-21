# Troubleshooting

Start with the service log. Most problems explain themselves there:

```bash
journalctl -u openscanner -n 100 --no-pager   # recent
journalctl -u openscanner -f                  # live
```

## The web UI does not load

Check the service is running:

```bash
systemctl status openscanner
```

- **Not running or restarting in a loop** — read the log above for the error.
- **Running but unreachable** — confirm you are using the device's current IP address (`hostname -I`) and that nothing else is using ports 80 or 443.

## SDR DISCONNECTED

The header shows <span class="chip chip--error">SDR DISCONNECTED</span> when no RTL-SDR dongle is found.

1. Re-seat the dongle. Prefer a USB port directly on the device over an unpowered hub.
2. Check the system sees it:

    ```bash
    lsusb | grep -i -E 'rtl|realtek'
    ```

3. Check nothing else is using it. Only one program can open the dongle at a time, so close any other SDR software.
4. Restart the service: `sudo systemctl restart openscanner`.

OpenScanner retries by itself if the dongle drops off USB and comes back.

With several dongles, the chip stays green while any of them is delivering, and its tooltip lists them. Check each dongle's card in [Settings → Radios](guide/settings.md#radios): an unplugged one shows **UNPLUGGED**, and one that is attached but not delivering samples shows **NO DATA**. Several dongles on one unpowered hub can brown out; use a powered hub.

## Two dongles keep swapping settings

They share a serial number, so OpenScanner can only tell them apart by USB port order. Give each its own serial with `rtl_eeprom`; see [Multiple SDRs](guide/multiple-sdrs.md#give-each-dongle-its-own-serial-number).

## A channel is missing from the scan

Check **Avoid Channel** and [**Avoid group**](guide/channels.md#scan-groups) in **Manage Channels**. Then check the enabled dongles in **Settings → Radios**. In [Auto mode](guide/multiple-sdrs.md#auto), try clearing **High priority** on other channels. In [Manual mode](guide/multiple-sdrs.md#manual), check whether your pins leave room for the missing channel.

## No audio in the browser

- Click anywhere on the page once. Browsers block audio until you interact with the page.
- Check the volume control in the header, and your device's own volume.
- Use `https://` rather than `http://`. The secure page uses a smoother audio path.
- Make sure a transmission is actually being received: the scanner display should show an active channel.
- If only one channel is silent, edit it and choose [**Check the sound**](guide/channels.md#a-channel-that-sounds-bad-or-is-silent). It finds mutes, avoided channels and SDRs that are not receiving, and plays the channel's last recording.

## Receiving a signal but digital audio is garbled or silent

- Edit the channel and choose [**Check the sound**](guide/channels.md#a-channel-that-sounds-bad-or-is-silent). It checks for the common causes and suggests a fix.
- Check that **Mode** matches the channel (P25, DMR or NFM).
- If one P25 channel breaks up while others on the same SDR sound clear,
  compare [P25 decoding settings](guide/channels.md#p25-decoding).
  Try fixed **Simulcast (LSM / CQPSK)** for a strong but garbled signal,
  or **C4FM** if Automatic made a previously clear channel worse.
  Try **P25 filter → Narrow** on that channel and compare several calls
  before changing the gain or tuning of the entire SDR.
- If the scanner shows activity without speech, open [P25 Data](guide/dashboard.md#p25-data),
  select the channel and choose **All**. Preambles and acknowledgments are
  data traffic. Repeated voice frame errors can explain gaps in speech.
- If several channels on one dongle are affected, check its **PPM** under
  **Radios** using the [frequency correction guide](guide/settings.md#frequency-correction).
- For DMR, check the **Color Code** and **Slot**.
- Try adjusting the gain: too low misses weak signals, too high overloads on strong ones. Digital channels often decode better with less gain; a dongle's card in **Settings → Radios** warns when it is overloaded.

## A channel shows ENCRYPTED

The call is encrypted and the channel has no key with that type and key ID. If you are authorized to monitor the system and have its key, add it to the channel. See [Encryption](guide/channels.md#encryption).

If you did add the key, compare the type and key ID in the ENCRYPTED label with your entry. Key IDs in OpenScanner are hex: a radio programmed with key ID 18 in decimal is `12`.

If the type and ID match but the voice is garbled, the key itself is probably wrong.

## No transcripts

- Open **Settings → Diagnostics** and look at **Transcription Queue** and the service statuses.
- The first transcription after an install waits for the model to download. Check **Settings → Transcription**, which shows a warning if the download failed.
- If the warning mentions a certificate, repair the device's CA certificates with `sudo apt install --reinstall ca-certificates`. If that doesn't help, a router, web filter or antivirus on your network may be intercepting HTTPS.
- On slower hardware a large model can fall behind. Try a smaller [model](guide/transcription.md#model), or move transcription to an [AI server](guide/ai-server.md).
- With the **Remote server** backend, click **Test** in Settings → Transcription. See [AI server troubleshooting](guide/ai-server.md#troubleshooting).
- To transcribe recordings that were missed, use [Transcription Backfill](guide/transcription.md#catching-up-on-missed-transcripts).

## The disk is filling up

OpenScanner removes the oldest non-favorite recordings when free space drops below 2 GB. To free space sooner, delete recordings from the history or use **Delete All Recordings** in [Settings → Recordings & Storage](guide/settings.md#recordings-storage).

## An update failed

A failed update rolls back to the previous version by itself, so the scanner keeps running. To see why it failed:

```bash
journalctl -u openscanner-selfupdate -n 50 --no-pager
```

The release that failed to start is kept in `/opt/openscanner/app.failed` for inspection. You can retry from **Settings → Software Update**, or [re-run the installer](updating.md#from-the-command-line).

## The browser warns about the certificate

That is expected. The HTTPS certificate is self-signed, generated on your device during install. Accept the warning once per browser.

## Diagnostic tools

Both are on the **Settings → Diagnostics** page: System Debug is shown on the page itself, and RF Spectrum Debug opens from a button there. You can also reach either from the [command palette](guide/dashboard.md#command-palette).

### System Debug

A live view of the device and the service:

- CPU, memory and temperature.
- The transcription queue and backfill.
- Service statuses and listening ports.
- SDR and scanner state: frequency, signal, gain, squelch, throughput and restart count.
- GPS status.
- Database totals.

**Download Support Package** makes a ZIP file to attach when you report a problem. It contains:

- Recent logs, plus warnings, errors and crashes from before the last restart. URLs, IP addresses, SDR serial numbers and your notification and server settings are removed. Channel names, frequencies and radio IDs are still there.
- System and scanner status, including the device model, its temperature and, on a Raspberry Pi, low-voltage warnings.
- Each SDR's model, status, gain and frequencies.
- Each channel's frequency, mode, bandwidth and DMR settings, without its name.
- Transcription settings and queue, and the result of the last update.
- A database summary: its size, a health check, row counts and the number of channels in each mode.
- Basic radio and transcription configuration.

It doesn't contain the database, transcripts, recordings, encryption keys or your location. To download transcripts, see [Exporting transcripts](guide/transcription.md#exporting-transcripts).

!!! warning "Older versions"
    Support packages from older versions include a copy of the database, `openscanner_backup.db`. If yours has that file, don't post it publicly. Update OpenScanner and download a new one.

### RF Spectrum Debug

A live waterfall of the raw RF around a center frequency, for checking that a signal is really there and where it sits.

!!! warning "Scanning pauses while this is open"
    RF Spectrum Debug needs exclusive use of the dongle it sweeps with. That dongle stops scanning and decoding until you close it. With several dongles, pick which one to use from the **SDR** list; the others keep scanning.

The spike in the middle of the display is a DC offset common to RTL-SDR hardware, not a real signal.

## Reporting a problem

[Open an issue](https://github.com/briannippert/OpenScanner/issues/new/choose) and pick the form that fits. It asks for:

- The **Software Version** and **Git Commit** from [Settings → Software Update](guide/settings.md#software-update).
- What you expected and what happened.
- A support package from **Settings → Diagnostics**, downloaded soon after the problem happens.
