# History and playback

Transmissions are recorded and listed in the history panel, with its channel, time, radio IDs where the system provides them, and a transcript once [transcription](transcription.md) finishes. Analog clips that are only static or shorter than 0.4 seconds are dropped, and encrypted calls without a key aren't recorded.

## Views

| View | Shows |
|---|---|
| **Recent** | Live transmissions as they arrive. |
| **Favorites** | Recordings you have starred. |
| **Browse** | Everything, organised as Year → Month → Day → Channel. |

In **Recent** and **Favorites** you can filter to **Tone-outs** to see only transmissions that followed a [fire tone-out](fire-tones.md), or to **Emergencies** to see only those where a radio signaled an emergency.

## Search

Type in **Search logs…** to search by transcript text, channel name or frequency.

## Playing a recording

Click play on any entry. A player bar appears at the bottom with:

- Play / pause and a seek bar. With the seek bar focused, the arrow keys move 5 seconds and ++home++ / ++end++ jump to the start or end.
- **Playback speed**.
- **Download**, to save the recording.

Each entry also has its own **Download** and **Delete** buttons. Delete asks for confirmation first: it removes the audio file as well as the entry, and cannot be undone.

## Favorites

Click the star on a recording to keep it in **Favorites**. Starred recordings are never removed by automatic cleanup.

## Automatic cleanup

To stop the disk filling up, OpenScanner deletes the **oldest non-favorite** recordings when free space on the recordings disk drops below 2 GB, until space recovers.

To clear everything at once, use **Delete All Recordings** in [Settings → Storage](settings.md#storage).

## PowerDMS daily log

If you set a PowerDMS department in [Settings → Integrations](settings.md#integrations), each day in the **Browse** view gets a button that opens that day's PowerDMS daily log, when one exists.

## Statistics

For totals, busiest channels and when your scanner is most active, see [Statistics](statistics.md).
