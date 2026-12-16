# Channels

A channel is one frequency for the scanner to listen on. Open **Manage Channels** from the edit button in the channel panel on the dashboard, or from the [command palette](dashboard.md#command-palette).

Search by name, frequency, city, mode, tag or group. Combine terms such as `fire NFM`, narrow the results by group or status, and sort by frequency, name or group. **Avoided** includes channels skipped because their group is avoided.

![Manage Channels with search, filters and receiver assignments](../assets/manage-channels.png){ .screenshot }

## Channel fields

| Field | Description |
|---|---|
| **Name** | Shown on the scanner display and in the history. |
| **Frequency (MHz)** | The channel frequency, e.g. `154.4300`. |
| **Description** | Optional note shown under the name in lists. |
| **Listen with** | Only with [a DM-1701 and an RTL-SDR](dm1701.md#together-with-an-rtl-sdr): which of them receives the channel. |
| **Mode** | How to decode the channel. See below. |
| **P25 demodulation** | SDR P25 channels only. Choose [Auto, C4FM or Simulcast](#p25-demodulation). |
| **P25 filter** | SDR P25 only. Choose Standard (6.25 kHz cutoff) or Narrow (3 kHz cutoff) for each channel. |
| **Tone** | Optional note of the channel's tone, e.g. `100.0`, shown on the display. This label does not enable SDR tone squelch. |
| **CTCSS receive squelch (Hz)** | Optional for SDR FM and NFM. Enter the continuous subaudible tone, such as `136.5`, to restrict audio, recordings and paging alerts. Leave blank for ordinary carrier squelch. Monitor bypasses the gate for listening. |
| **Bandwidth** | NFM only. See [Analog options](#analog-options). |
| **License** | Optional reference, such as the FCC callsign. |
| **Tag** | Optional label, such as `Fire` or `EMS`. |
| **Encryption keys** | P25 and DMR only. See [Encryption](#encryption). |
| **City / State** | Optional. The town this channel serves. AI call analysis uses it to find addresses when a call doesn't name the town. See [Call map](map.md). |
| **Scan group** | Choose one group or leave the channel **Ungrouped**. |
| **High priority** | Prefer continuous SDR coverage in [Auto mode](multiple-sdrs.md#auto). Other frequencies may go unscanned. |
| **Avoid Channel** | Leave the channel out of the scan without deleting it. |

![Edit Channel with Law enforcement selected and High priority enabled](../assets/channel-editor.png){ .screenshot }

## Mute live audio

Click the speaker beside a channel in either dashboard, or use **Mute Live Audio** in the channel editor. Changes to existing channels apply immediately, even if you close the editor without saving. Mutes persist across restarts and affect everyone listening through OpenScanner. They do not control a physical radio’s speaker.

Click the speaker beside **Avoid group** in **Manage Channels → Groups** or on an Ops group heading. You can mute a collapsed group.

In **Manage Channels → Groups**, use **Mute by tag** to silence all channels with the same **Tag**. Scan group mutes follow the group when renamed. Tags ignore capitalization and surrounding spaces. New channels with that tag inherit the mute. Untagged channels can be muted individually. A channel stays silent while either its own mute or its group mute is on. **Unmute all** clears both.

Muted channels still scan, show activity, record, transcribe and trigger alerts according to your settings. Hold and Monitor respect mutes. You can play recordings from History. Use **Avoid** to skip scanning a channel or adjust the player volume to change your own listening level.

## Scan groups

1. In **Manage Channels**, open **Groups**, enter a **New group** name, such as *County Fire*, and select **Add group**.
2. Edit each channel you want to include, select the **Scan group** and save.
3. Turn on **Avoid group** to skip all its members. Turn it off to resume scanning members that aren't individually avoided.

You can also toggle avoidance from the group heading in the [Ops channel list](dashboard.md#ops-layout). Changing group avoidance updates SDR assignments. To rename a group, edit **Group name** and click outside the field. Deleting a group leaves its channels **Ungrouped**.

## SDR

With more than one dongle, the channel list shows which SDR carries each channel.

- In **Auto** mode it shows where OpenScanner put the channel, e.g. **Roof · fast** (fast-scanned) or **Attic · hop**.
- In **Manual** mode it is a dropdown: pick an SDR to pin the channel to it, or **Auto** to let OpenScanner place it. Placed channels show **AUTO → SDR name**; a channel that can't be placed without moving one of your pins shows **NOT SCANNED**.

See [Multiple SDRs](multiple-sdrs.md).

## Modes

| Mode | Use for |
|---|---|
| **P25 (Digital)** | P25 Phase 1 digital voice, common for public safety. |
| **DMR (Digital)** | DMR digital voice. Adds the fields below. |
| **NFM (Analog)** | Conventional analog FM, narrow or wide. Shown as **ANALOG** on the display. |

### P25 demodulation

In **Manage Channels**, add or edit an SDR channel, set **Mode** to
**P25 (Digital)** and choose **P25 demodulation**. Save the channel.
Each frequency has its own setting, even when several share one SDR.
Changing this setting leaves the receiver assignment and PPM correction alone.

| Setting | When to use it |
|---|---|
| **Auto** (default for new channels) | Start here if you don't know the modulation. OpenScanner checks the signal every 10 ms and uses recent voice frame checks to stay with a working mode. |
| **C4FM** | Try this if a previously clear channel sounds choppy on Auto. It uses the FM discriminator. Some simulcast networks also use C4FM. |
| **Simulcast (LSM / CQPSK)** | Try this if the signal is strong but speech breaks up where transmitters overlap. It uses the phase of the received signal to recover symbols. |

**P25 filter** is independent of the demodulation mode. Existing and new
channels use **Standard** by default. Try **Narrow** on a channel with
broken speech or frequent frame errors. It reduces noise outside the
center of the channel, but may also cut off part of the signal. Compare
several calls and switch back if reception gets worse. This works in
FastScan, when hopping, and on manual hold.

**Auto** starts with C4FM. Two consecutive blocks showing a simulcast
signal can select CQPSK. A successful voice frame check keeps the current
mode for 600 ms. Three consecutive failed checks close together trigger
a trial of the other mode. After a switch, Auto gives the new mode 400 ms
to settle. Fixed modes bypass this selection.

Auto and Simulcast are experimental. For CQPSK, aim for a residual
[frequency error](settings.md#frequency-correction) within about ±600 Hz.
These settings apply to P25 Phase 1 on SDRs. Handheld receivers handle their
own demodulation. Trunk tracking and Phase 2 are unsupported.

**Comparing modes.** Listen to several calls on the same frequency with the
same SDR, gain and antenna. Note the [LC results](dashboard.md#p25-reception-quality)
before switching modes because restarting the channel resets the counter.
Compare similar numbers of checks and listen for missing words. A call that
never syncs won't appear in the LC count.

**Upgrades and imports.** Existing channels keep their saved settings.
New channels and imports without a demodulation setting use Auto.
For Narrow, set `bandwidth` to `p25-narrow` in JSON or CSV.
In CSV files, use `auto`, `c4fm` or `lsm` in the `p25Demodulation` column.
A blank CSV cell selects Auto on import. In JSON, an explicit `null` retains
the original C4FM behavior. Omit the field to use Auto on creation.

During active calls, debug logs report signal power, CQPSK blocks per roughly
one second and RMS phase error in degrees. Lower phase error means samples
cluster closer to the ideal transitions. It doesn't measure corrected voice bit errors.

### Analog options

**Bandwidth** sets how wide a signal the channel expects:

- **Narrow: 12.5 kHz** is the default, and is right for most systems since 2013.
- **Wide: 25 kHz** is for older systems. Try it if voices sound distorted on narrow.

Squelch is automatic. To listen to a channel whose signal is too weak to open it, use [Monitor](#monitor).

### DMR options

DMR channels have three extra fields that narrow down what you hear:

| Field | Description |
|---|---|
| **Slot** | **Slot 1** or **Slot 2** decodes only that time slot. **Any** decodes both, and mixes them if both carry voice at once. |
| **Color Code (0–15)** | The repeater's color code. Traffic with a different color code, such as a co-channel repeater in the next town, is ignored. Leave it blank to accept any. |
| **Talkgroup ID** | Only follow this talkgroup. Calls on other talkgroups don't count as activity once their talkgroup has been decoded. |

Only voice counts as activity on a DMR channel. Idle and data bursts a repeater sends during hang time don't keep the channel busy.

## Encryption

P25 and DMR channels can hold decryption keys. With the right key, an encrypted call plays, records and transcribes like any other. OpenScanner can't find or guess keys: you need them from whoever runs the system.

!!! warning "Authorized use only"
    Only add keys for systems you are authorized to monitor. In many places it is illegal to decrypt radio traffic without permission.

Under **Encryption keys** in the channel editor, choose **Add key** and fill in:

| Field | Description |
|---|---|
| **Type** | The encryption the system uses. See below. |
| **Key ID (hex)** | The ID the radios send with each call. Radio programming software may show it in decimal. |
| **Key** | The key itself, in hex. |

| Mode | Type | Key |
|---|---|---|
| P25 | ADP (RC4) | 10 hex digits |
| P25 | DES-OFB | 16 hex digits |
| DMR | Basic Privacy | A key number, 1–255. It has no key ID and must be the channel's only key. |
| DMR | Enhanced Privacy (RC4) | 10 hex digits |
| P25, DMR | AES-128 | 32 hex digits |
| P25, DMR | AES-256 | 64 hex digits |

A channel can have several keys. Each call uses the one whose type and key ID both match. A saved key is never shown again; leave the field empty to keep it, or type a new one to replace it.

!!! note
    Decryption is done by DSD-FME. AES-256 on DMR has been tested with real encrypted transmissions. The other types, and all of P25, haven't been yet.

### Calls without a key

When a call is encrypted and the channel has no matching key, the scanner shows **ENCRYPTED** with the type and key ID, e.g. `AES-256, key ID 12`. That tells you which key the channel needs.

- The call isn't played or recorded. If the scanner joins a DMR call partway through, you may hear up to a second of noise before the radio signals that it is encrypted.
- A scan moves on after about two seconds, then skips the channel for 10 seconds. A fast-scanned channel doesn't hold up the others, so it isn't skipped.
- If you are holding the channel, it stays held.
- An emergency on an encrypted call still raises an alert.

### Where keys and audio go

- Keys are stored unencrypted in OpenScanner's database on the scanner. They are left out of logs and support packages, but a copy of the database file contains them.
- Decrypted audio is treated like any other: anyone who can open OpenScanner can hear it, it is saved in the history, and it is sent to your [AI server](ai-server.md) if you use one.

## Hold, avoid and skip

- **Hold** keeps the scanner on one channel until you resume.
- **Avoid** removes a channel from the scan until you clear it. It is the same switch as **Avoid Channel** in the editor.
- **Skip** drops only the transmission you are hearing now.

## Monitor

**Monitor** opens an analog channel's squelch for 5 seconds, so you can hear what is there even when the signal is too weak to open it. Press it again to stop early. Monitored audio is live only and is never recorded.

The button is next to **Hold** on each analog channel: an ear icon in the Ops layout, **MON** in Classic. If the dongle is hopping between channels, hold the channel first; otherwise it isn't being received.

## Deleting a channel

Deleting a channel removes it from the scan. If you only want to stop hearing it for a while, use **Avoid** instead.

## Importing and exporting SDR channels

Under **Manage Channels**, open **Import / export** (**Transfer** on phones) to export the saved SDR channel list as JSON or CSV, or choose a previously exported file to import. CSV uses a header row with the same field names as the JSON channel objects; frequencies are in MHz. The `encryptionKeys` CSV column, when present, contains a JSON array. Export a CSV first to get the full set of supported column names.

Both formats preserve channel priority and group membership. CSV uses `groupName`, `groupAvoid` and `highPriority`, with `true` or `false` for the switches. Choose JSON to carry over empty groups too. Import matches group names without regard to case. Existing groups keep their current avoidance setting, even when replacing channels.

**Merge** adds new frequencies and skips existing SDR frequencies. **Replace SDR channels** removes the existing SDR list and imports the file after confirmation. The entire file must be valid before any changes are made. A frequency already assigned to the DM-1701 must be resolved before importing. Radio channels and the radio's codeplug are never exported or changed by these operations.

Encryption keys are excluded by default. Select **Include encryption keys** to include them in either format; the resulting file contains the secret keys, so store and share it carefully. SDR device assignments are included and may need adjustment on another computer.
