# History and playback

Transmissions are recorded and listed in the history panel, with its channel, time, radio IDs where the system provides them, and a transcript once [transcription](transcription.md) finishes. Analog clips that are only static or shorter than 0.4 seconds are dropped, and encrypted calls without a key aren't recorded.

## Views

| View | Shows |
|---|---|
| **Recent** | Live transmissions as they arrive: the newest 100, or the number set in **Settings → Call Information → Calls in the list** (25–500). **Load older recordings** shows more. |
| **Favorites** | Recordings you have starred. |
| **Browse** | Everything, organised as Year → Month → Day → Channel. |

In **Recent** and **Favorites** you can filter to **Tone-outs** to see only transmissions that followed a [fire tone-out](fire-tones.md), or to **Emergencies** to see only those where a radio signaled an emergency.

## Search

Type in **Search logs…** to search by transcript text, channel name or frequency.

## Playing a recording

Click play on any entry. A player bar appears at the bottom with:

- **Previous call** and **Next call**. Next is the newer one. On a phone only Next is shown.
- Play / pause and a seek bar. With the seek bar focused, the arrow keys move 5 seconds and ++home++ / ++end++ jump to the start or end.
- **Playback speed**.
- **Download**, to save the recording.

### Catching up on missed calls

**Play all from here** plays a call and then every newer one, in the order they were heard. The player bar counts how many are left. It is among the buttons on each entry, or in the entry's **⋮** menu on a phone.

It plays what the list shows, so choose a filter such as **Tone-outs**, open **Favorites** or search first to hear only those. Calls that arrive while it plays are added at the end. A recording that can't be loaded is passed over. Entries under **Browse** are played one at a time.

Each entry also has its own **Download** and **Delete** buttons. Delete asks for confirmation first: it removes the audio file as well as the entry, and cannot be undone.

## 10-codes

A 10-code in a transcript or AI summary, such as `10-50`, has a dotted underline. Point at it, or tap it on a touch screen, to see what it means. The same works in the [daily report](daily-report.md).

The meaning comes from the state set on the [channel](channels.md). For channels without a state, choose one under [Settings → Call Information](settings.md#call-information) → **Default 10-code state**. Otherwise the common meanings are used.

The lists are a best guess, and agencies in the same state can use different codes. To correct them, open **Settings → Call Information → 10-code meanings**, pick a state, and edit, add or hide a code. The button next to a changed code restores the default. Changes are saved on the scanner, so every browser sees them, and updates don't overwrite them.

## Favorites

Click the star on a recording to keep it in **Favorites**. Starred recordings are never removed by automatic cleanup.

## Automatic cleanup

To stop the disk filling up, OpenScanner deletes the **oldest non-favorite** recordings when free space on the recordings disk drops below 2 GB, until space recovers.

To clear everything at once, use **Delete All Recordings** in [Settings → Recordings & Storage](settings.md#recordings-storage).

## PowerDMS daily log

If you set a PowerDMS department in [Settings → Call Information](settings.md#call-information), each day in the **Browse** view gets a button that opens that day's PowerDMS daily log, when one exists.

## Statistics

For totals, busiest channels and when your scanner is most active, see [Statistics](statistics.md).
