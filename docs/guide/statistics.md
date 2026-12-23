# Statistics

The Statistics page summarises what your scanner has recorded: how much traffic there was, where it came from, and when. Open **Statistics** from the header, navigation menu, or [command palette](dashboard.md#command-palette). It appears in the main pane and has its own `/stats` address.

![The Statistics page, with example data](../assets/statistics.png){ .screenshot }

## Time range

Choose **24 hours**, **7 days**, **2 weeks** or **4 weeks** at the top, or **Custom** to pick a start and end date. Everything on the page follows that range except the weekly pattern, which always covers four weeks.

The preset ranges are measured back from now, so "7 days" means the last 168 hours, not the last seven calendar days. A custom range covers whole days, from midnight at the start of the first day to midnight at the end of the last, up to 366 days. All times are shown in your browser's local time zone.

## Headline figures

Beside most figures is the change from the period of the same length just before, for example "▲ 9%" against the 7 days before. Hover over it to see the earlier figure. The arrow shows only the direction: more traffic is not good or bad in itself.

| Tile | What it shows |
|---|---|
| **Transmissions** | How many transmissions were recorded, and the average per day (per hour for ranges of two days or less). |
| **Airtime** | Total length of the recorded audio, and the share of the range that was spent receiving. |
| **Average length** | Mean length of a transmission, with the longest one underneath. |
| **Active channels** | How many channels had at least one transmission, and how many talkgroups and radio IDs were heard. |
| **Transcribed** | The share of transmissions that have a [transcript](transcription.md). A low figure usually means transcription is falling behind or failing. |
| **Fire tone-outs** | How many transmissions followed a detected [tone-out](fire-tones.md). |
| **Emergencies** | How many transmissions were flagged as a radio emergency. These are not counted as tone-outs. |
| **Incidents** | How many separate incidents the AI analysis found. Several calls about one incident count once. This stays at 0 without AI analysis. |

## Transmissions over time

A bar per day, or per hour for ranges of two days or less. Switch between **Count** and **Airtime** at the top of the chart. A dashed line across each bar shows the same slot in the period before, so you can see whether a day was busier than usual. Quiet periods are shown as gaps rather than left out, and the busiest bar is labelled. Hover over a bar for its exact figures.

Because a preset range is measured back from now, the first and last bars cover only part of a day or hour.

## Busiest channels per day

The same bars split by channel: the five busiest each have their own color, and the rest are grouped as **Other channels**. Hover over a bar to see each channel's count.

## Transmission length

How many transmissions fall into each length range, from under 5 seconds to over 2 minutes. Many very short transmissions can mean a squelch or signal problem; see [A channel that sounds bad or is silent](channels.md#a-channel-that-sounds-bad-or-is-silent).

## Busiest channels, talkgroups and radios

Each list ranks the top ten by number of transmissions, with the count and total airtime beside each bar.

- **Busiest channels**: by channel, with a small trend line of its activity over the range and when it was last heard. The colored square matches the channel's color in the chart above.
- **Busiest talkgroups**: by talkgroup ID. These only appear for digital systems that send one.
- **Most active radios**: by the transmitting radio's ID.

Talkgroups and radios are shown with the names you gave them in [Radio aliases](aliases.md), with the channel they were heard on alongside. IDs without an alias are shown as numbers.

Click a row to open the call list showing only that channel, talkgroup or radio in the selected range. A bar above the list says what it is showing; choose **All calls** to go back to every call, or use your browser's Back button to return to Statistics. You can still search within the slice.

## Fire tone-outs

How many times each of your [tone sets](fire-tones.md) was detected in the range.

## Incident types and calls by service

With AI analysis turned on, two more lists show how many incidents there were of each type (traffic stop, medical, alarm and so on) and how many calls each service (police, fire, EMS) had. They are hidden when there is no AI analysis in the range.

## Seeing the figures as a table

Charts have a table button in their top right corner. It swaps the chart for a table of the same figures, which is easier to read exactly and works with screen readers.

## Weekly pattern

A heatmap of the last four weeks, with a row for each day of the week and a column for each hour of the day. Brighter cells are busier. It shows when your area is typically active — for example, weekday afternoons — which a single day's figures cannot.

It always covers four weeks, whatever range is selected above, so that every weekday is represented equally.

## Notes

- Statistics are computed from the recordings currently in the [history](history.md). Recordings that were deleted, including those removed by [automatic cleanup](history.md#automatic-cleanup), are no longer counted.
- The page loads its figures when you open it or change the range. It does not update live; reopen it to refresh.
