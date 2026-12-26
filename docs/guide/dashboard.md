# The dashboard

The dashboard is a single page with two layouts:

- **Ops** (the default): everything on one screen. Channels are on the left, the current transmission and the call log are in the middle, and tone-outs, today's activity and radio health are on the right.
- **Classic**: the original layout, with the large scanner readout and channel cards on the left and the history on the right.

To switch between them, open **Settings → Display → Dashboard layout**. The choice is saved per browser, so a wall display and a phone can each use their own.

![The OpenScanner dashboard (Ops layout) with the navigation menu expanded](../assets/screenshot.png){ .screenshot }

### Calls, incidents or both

With [AI call analysis](map.md#turning-on-ai-call-analysis) on, either layout can show the live [incident board](incidents.md) in its main panel. Choose under **Settings → Display → Main panel**:

- **Calls** (the default): the call log.
- **Split**: incidents above the call log, or beside it on a very wide screen.
- **Incidents**: the incident board only. Opening a call, from a tone-out, a search result or a link, brings up the call log; **Back to incidents** closes it.

This is saved per browser too. While AI call analysis is off, the setting is hidden and the dashboard shows calls.

## Signal level

Ops and Classic show the first active FastScan channel's measured power.
Classic also shows each channel's level, including background noise when idle.
A dash means there is no current reading.

- **RTL-SDR (dBFS)** measures power relative to digital full scale. For example,
  a reading of −18 dBFS is 15 dB above an idle level of −33 dBFS on the same
  channel. Compare readings with the same receiver, gain and bandwidth.
  A hopping receiver shows the power measured when it detected the call.
- **DM-1701 (dBm)** shows the signal strength reported by the handheld.
  Converting an SDR reading to dBm requires calibration for that receiver and gain.

Strong signals can still have decoding errors. For P25, check the LC results below.

## P25 reception quality

Both layouts show **LC** beside FastScan channels once the decoder reports P25
voice link-control results. For example, **LC 57/67** means 57 successful checks
and 10 failures. A failed check means the scanner couldn’t reliably recover
call details such as the radio ID or talkgroup. Voice can still be audible.
Hover for details, including separate LDU2 error checks when available. The count turns amber when at least 10%
of checks fail. It covers up to 100 recent results and resets when the channel
pipeline restarts. Compare similar sample sizes when changing antennas or
tuning. Missed sync and idle terminators don't count, so even a perfect score
can accompany missing audio.

## P25 Data

Open **Settings → Diagnostics → P25 Data**. Choose a channel
to see its reports, map and counts. **Reports** hides preambles, responses
and errors. **All** is the default and includes packet CRC failures and failed P25 voice link-control and synchronization checks. The counts cover the
latest 500 events across channels before applying the channel filter. The
list refreshes every five seconds and works with AI call analysis off.

OpenScanner reads P25 Phase 1 metadata from DSD-FME on SDR channels. Phase 2 channels don't report here. It
recognizes registration traffic, acknowledgements, data headers, supported
clear-text packet messages, CRC failures and embedded GPS fixes. **To**
identifies a packet destination. **From** identifies a source. Aliases are
resolved on the same channel. A packet header can be readable even if the
message isn't. Idle terminators don't create events or trigger recordings.

## DMR Data

Open **Settings → Diagnostics → DMR Data** to review the latest 500 DMR
events. Each row shows the channel, color code and time slot. Use the event
filter to find packet headers, responses, registration traffic, decoded TMS
text, packet CRC errors or GPS reports. Receiving a header alone does not
mean the full packet arrived.

On SDR channels, OpenScanner reads DSD-FME output for LRRP and NMEA/LOCN
reports with a source ID and valid coordinates. The map shows the newest
report for each radio on each frequency and color code. A configured
talkgroup filter requires a matching packet destination. Some private data
packets have a different destination from the voice talkgroup.

## Stored radio reports

The server keeps the latest 5,000 P25 and DMR reports combined in the local database, separate
from audio and transcripts. Collection starts after upgrading. Previous
decoder logs aren't imported. Anyone with access to the scanner API can
read stored reports, including locations and text. Restrict access accordingly.

## Header

| Item | Meaning |
|---|---|
| <span class="chip chip--ok">SDR READY</span> / <span class="chip chip--error">SDR DISCONNECTED</span> | Whether the RTL-SDR dongle is detected. Hover for the device name. |
| Clock | Current time. With a GPS fix it shows GPS time and a satellite icon. |
| GPS | With a GPS receiver: satellites, position, altitude and speed. Hidden on small screens. |
| **RESUME** | Shown while a channel is held. Click it to go back to scanning. |
| **Solo** | Shown while you [solo a channel](channels.md#solo-a-channel). Click it to hear all channels again. |
| Volume | Live audio volume for this browser. Click the speaker icon to mute; click again to return to the previous level. After five seconds at zero, live audio stops being sent to this browser, which saves data; the level meter and spectrum in the classic layout go still until you turn it up again. |
| <span class="chip chip--warn">UPDATE</span> | A newer release is available. See [Updating](../updating.md). |

The left navigation rail opens these views and tools. Select **Expand menu** at the bottom of the rail to show labels; your choice is saved in this browser. On phones, use the header's menu, which also holds the volume slider and shows **Update available** when there is a newer release:

- **Search transcripts, channels, and commands** — the [command palette](#command-palette).
- **Call Map**, **Incidents** and **Daily Report** — the [call map](map.md), the live [incident board](incidents.md) and the experimental [daily report](daily-report.md) open in the pane beside the navigation rail. Select **Live Ops** to return to the dashboard. Shown only when AI call analysis is on.
- **Statistics** — [totals, busiest channels and activity patterns](statistics.md).
- **Fire Tone Outs** — manage [tone-out alerts](fire-tones.md).
- **Radio Aliases** — name [radio IDs and talkgroups](aliases.md).
- **Settings** — [transcription, SDR tuning, notifications, storage, display](settings.md), [software updates](../updating.md), and the [diagnostic tools](../troubleshooting.md#diagnostic-tools).
- **Fullscreen** — handy for a dedicated display.

## Ops layout

### Channels

Every channel gets one row:

- Name, mode (**P25**, **DMR**, **FM**) and frequency.
- When it was last heard (`4m`), or **LIVE** while receiving, plus who is talking (**SRC → TG**) when the radio sends it. Hover to see how many calls it had in the last 24 hours.
- A signal bar, or the [LC result](#p25-reception-quality) on a P25 channel.
- **Hold** (hand icon): stay on this channel and stop scanning. Press again to resume.
- **Mute** (speaker icon): silence the channel's live audio. It is still recorded.
- **⋯** opens the other actions. One that is on also shows its icon on the row; click that to turn it off.
    - **Monitor** (analog channels only): open the squelch for 5 seconds. See [Monitor](channels.md#monitor).
    - **Solo**: hear only this channel, in this browser tab.
    - **Avoid**: leave the channel out of the scan until you turn avoid off again.

In Ops, use the circle icon beside a [scan group](channels.md#scan-groups) to skip or resume the entire group. The service filters only change which rows you see. A group action also affects members hidden by a filter. While a member is receiving, the group's header says how many are live and, when collapsed, which ones. The groups you open stay open in this browser.

A held channel is outlined in amber, and an avoided one is dimmed. The edit button opens **Manage Channels**. See [Channels](channels.md).

### Now receiving

The band above the log shows the transmission on the air: channel, frequency, mode, who is talking, the signal level and the live transcript. With several SDRs it also lists any other channels that are live. **Hold** stays on the channel (it becomes **Resume** while held), and **Skip** drops the current transmission and moves on.

It also shows badges: <span class="chip chip--error">! EMERGENCY</span> when a radio signals an emergency, <span class="chip chip--warn">ENCRYPTED</span> with the type and key ID when a call [can't be decrypted](channels.md#calls-without-a-key), the channel's tone if one is set, and <span class="chip chip--warn">ALERT</span> with the tone set's name when a [fire tone-out](fire-tones.md) is detected.

### Call log

Each call shows its time, channel, **SRC → TG**, transcript and duration. Long transcripts wrap. With [AI call analysis](map.md#turning-on-ai-call-analysis) on, a call with a summary shows the summary and address instead; click **message** to read the transcript. Tone-outs, emergencies, AI call types and favorites are marked at the start of the transcript. Click the play icon to listen. Hover over a row for the other buttons: favorite, download and delete. On a touch screen or in a narrow window each call is stacked, and **⋮** opens those buttons as a menu.

Search, **Recent / Favorites / Browse** and the **Tone-outs / Emergencies** filters work as in [History and playback](history.md).

### Right-hand column

- **Tone-outs & emergencies**: shown once a tone set is configured. Click an event to jump to its recording in the log.
- **Activity**: calls, airtime, tone-outs and the share transcribed over the last 24 hours, with an hour-by-hour chart.
- **Busiest channels**: the top five channels by calls in the last 24 hours.
- **Radios & system**: each SDR's state, gain and channel count, then CPU, memory, temperature and the number of calls waiting for transcription.

On a smaller screen this column moves below the channels; on a phone everything stacks, with the log first.

## Classic layout

![The classic layout](../assets/dashboard-classic.png){ .screenshot }

### Scanner display

The large readout shows what the scanner is doing right now: the channel name and frequency, its mode (**P25**, **DMR**, or **ANALOG** for narrowband FM), the signal strength, and a live view of the audio.

Extra badges appear when relevant:

- The channel's tone, if one is set.
- <span class="chip chip--error">! EMERGENCY</span> when a radio signals an emergency.
- <span class="chip chip--warn">ENCRYPTED</span> when a call [can't be decrypted](channels.md#calls-without-a-key).
- <span class="chip chip--warn">ALERT</span> with the tone set's name when a [fire tone-out](fire-tones.md) is detected.

**SKIP** drops the current transmission and moves on, without changing the channel's settings.

### Channel Control

Every channel is listed here with these controls:

- **Monitor** (analog channels only) — open the squelch for 5 seconds. See [Monitor](channels.md#monitor).
- **Hold** — stay on this channel and stop scanning. Press again, or use **Resume** in the header, to go back to scanning.
- **Avoid** — leave this channel out of the scan until you turn avoid off again.

The edit button opens **Manage Channels**. See [Channels](channels.md).

Holds and avoids are shared in both layouts: change one and every open browser updates.

## Command palette

Press ++ctrl+k++ (++cmd+k++ on a Mac), or click the search icon in the header, and start typing. From the palette you can:

- Hold a channel, or resume from it, by typing its name.
- Find recorded transmissions by transcript text and open a result in Live Ops.
- Find a setting by name, such as *gain* or *ntfy topic*. Settings opens on its page with that setting marked.
- Resume scanning or skip the current transmission.
- Open channel management, statistics, fire tone-outs, radio aliases, settings, software update, System Debug or the RF debug view.
- Open the call map or daily report, when AI call analysis is on.
- Toggle fullscreen, or list the keyboard shortcuts.

![Transcript results in the header search](../assets/transcript-search.png){ .screenshot }

## Keyboard shortcuts

These work on the dashboard while you are not typing and no dialog or menu is open. Press ++question++ to see the list in the app.

| Key | Action |
| --- | --- |
| ++h++ | Hold the current channel, or resume scanning |
| ++s++ | Skip the current transmission |
| ++m++ | Mute or unmute this browser |
| ++k++ | Pause or continue the recording |
| ++n++ / ++p++ | Play the next (newer) or previous (older) call. With nothing playing, both play the newest call |
| ++question++ | Show the list |

## History

The log lists transmissions as they arrive, and lets you search and replay older ones. See [History and playback](history.md).
