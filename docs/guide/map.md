# Call map

The call map puts dispatched calls on a map, live as they come in and from history. It needs **AI call analysis** (see below), which reads each transcript to find the call type, a one-line summary, and where the call is.

Open it from **Call Map** in the navigation rail, or search for "map" in the command palette (Ctrl+K / ⌘K). It replaces the dashboard in the pane beside the rail; select **Live Ops** to return. The same view is available directly at `/map`.

![Call map in the main pane with the navigation menu expanded](../assets/call-map.png){ .screenshot }

## Turning on AI call analysis

AI call analysis runs on an [OpenScanner AI server](ai-server.md). Set one up first.

1. Go to **Settings → Transcription**, choose **Remote server** as the backend, and enter its **Server URL**.
2. OpenScanner checks whether the server offers call analysis. If it does, an **AI call analysis** switch appears. It stays hidden for servers that don't support it.
3. Turn the switch on.
4. Optionally, set a **City** and **State** on each channel (**Channels → Edit**). They are used to look up addresses when a call on that channel doesn't say which town it is in, so a scanner that hears several towns places each call in the right one. Leave them blank to use the server's own default area.

From then on, every transcript is analyzed shortly after it is transcribed. Routine radio chatter ("10-4", "copy") is recognised and left off the map.

### Analyzing older calls

Calls transcribed before you turned the feature on are not on the map yet. Under the switch, next to **Analyze history**, choose how far back to go, from **Last day** (the default) to **All history**, and click **Start**. It works through them at low priority, pausing whenever live calls need analyzing. You can stop it at any time and start it again later; it carries on where it left off.

## Using the map

| Control | What it does |
|---|---|
| **1h · 6h · 24h · 7d · 30d · All time** | How far back to show calls. |
| **Custom** | Pick a start and (optionally) an end date and time. With no end, new calls keep arriving live; with an end in the past, only that window is shown. Click the date chip to change it. |
| **All · Police · Fire/EMS** | Limit to one service. |
| **Markers · Heat · Both** | Show each call as a marker, as a heat map of where calls cluster, or both. Heat runs from purple-blue (a single call) through pink and orange to yellow (many calls in one spot). |
| **Category chips** | Show or hide a group of call types. **Call types** lets you pick individual types. |
| **Follow new calls** | Jump to each new call as it arrives. |
| **Live audio** | The app header keeps the scanner's live audio and volume controls available while viewing the map. |

Markers are colored and shaped by category:

| Marker | Category | Call types |
|---|---|---|
| Orange square | Fire & hazard | Fire, alarm, hazard |
| Green diamond | Medical & rescue | Medical, rescue, welfare check |
| Blue circle | Police & traffic | Traffic stop, collision, assault, domestic, theft, burglary, suspicious activity, disturbance |
| Grey dot | Service & other | Public assist, other |

Click a marker, or a call in the list, to see its summary, address, channel and transcript. **Play recording** plays the call in the player at the bottom of the page, even while live audio is muted.

### One marker per incident

Dispatch, en route and on-scene traffic about the same call are grouped into one incident, so the same address doesn't fill up with dots. A call that gives no address joins the incident once the next call says where it is. Calls are grouped when the AI server recognizes one as a follow-up to another, or when they come from the same service (police, or fire/EMS) and are:

- within about 100 m of each other and no more than 15 minutes apart, or
- at the same address, of a matching call type, and no more than an hour apart (15 minutes when they are on different channels and one couldn't be placed on the map).

Once units are on scene they often drop the house number and use the street name for command. A call that names it, such as "Henry Street Command", joins the latest incident on that street heard on the same channel in the past hour.

A police call and a fire call are grouped when they are close together, or at the same address when one couldn't be placed on the map, and about the same event, such as a cardiac arrest or a domestic with injuries that both were sent to. Otherwise they stay separate, so you see both.

The marker and list row show the latest status, and a **N calls** badge counts the calls in the incident. Select the incident in the list to see each call with its own play button. The heat map counts incidents, not individual transmissions.

Once an incident has two or more calls and 30 seconds pass without another, the AI server writes a summary of the whole incident. It appears in the incident's details with a timeline. This needs an AI server version that supports incident summaries.

For a live list of the last 24 hours, see the [incident board](incidents.md). For a day's incidents on one page, see the [daily report](daily-report.md).

### When a new call comes in

- Its marker pops onto the map with a ripple, and a card beside it shows the call type, summary and address for a few seconds. Click the card to open the full details.
- If the call is outside the part of the map you're looking at (or only the heat map is showing), a notice appears in the bottom-left corner instead, with an arrow pointing toward it. Tap it to jump there.
- With **Follow new calls** on, the map goes straight to each new call and opens its details.

If your system is set to reduce motion, the pop and ripple are skipped and cards simply appear and fade.

## Notes

- Only calls with a location that could be found on a map appear. A call with no address, or an address the server couldn't place, is still analyzed but not shown.
- Only the newest 5,000 calls in a range are loaded. For long ranges, such as **All time**, pick a shorter or custom range to see older calls.
- Locations are estimates from the spoken address and may be off, especially for intersections or vague landmarks.
- The map tiles come from [OpenStreetMap](https://www.openstreetmap.org/copyright), so the browser viewing the map needs internet access.


## Radio positions

Turn on **Radio positions** to overlay P25 and DMR GPS reports on the Call Map. The
layer uses the selected reception time range and up to the newest 500 GPS
reports per protocol. The service and incident filters apply to calls. To filter radio
reports by channel, open [P25 Data](dashboard.md#p25-data) or [DMR Data](dashboard.md#dmr-data) in **Settings → Diagnostics**.

Purple dots show DMR reports. The fix age is unknown. Each radio ID has
one marker per frequency and color code.

A cyan dot means the P25 radio marked the fix as current. Amber means
**Last fix**, which may be much older. Click a dot for coordinates and the
time the scanner received the report. Both types are historical observations
and do not guarantee the radio is still there. The map keeps the newest
P25 report per channel, NAC and radio ID. If the decoder cannot associate a
recent source ID within the call, the marker is labeled **Unidentified**.
Unidentified reports at the same coordinates on the same channel and NAC
share a dot.
