# Transcription

OpenScanner transcribes each recording to text with [Whisper](https://github.com/ggerganov/whisper.cpp), running on the device. Transcripts appear in the history a short while after the transmission ends, and make the history searchable.

Configure it under **Settings → Transcription**.

## Backend

| Backend | Description |
|---|---|
| **Local (this device)** | Transcribe on the same machine. The default. |
| **Remote server** | Send audio to an [OpenScanner AI server](ai-server.md) at a **Server URL** you provide. Use this to take the load off a slower device. |

!!! tip "AI call analysis"
    An [AI server](ai-server.md) can also analyze each transcript for the call type, a summary and the incident location, and use them for the [call map](map.md), [incident board](incidents.md) and [daily report](daily-report.md). The **AI call analysis** switch appears under the Server URL only when the server supports it.

## Model

Bigger models are more accurate and slower.

| Model | Trade-off |
|---|---|
| **Large v3 Turbo (q5)** | Most accurate. Recommended, and the default. |
| **Large v3 Turbo** | Most accurate, larger download. |
| **Medium (English)** | Accurate. |
| **Small (English)** | Balanced. |
| **Base (English)** | Fast. |
| **Tiny (English)** | Fastest, least accurate. |

When you pick a model that is not on the device yet, it is downloaded automatically; the setting shows the download status. Until it is ready, calls are transcribed with a model that is already on the device. If the download fails, the setting says why, and OpenScanner tries again by itself: after a minute at first, then less often, up to once an hour. To try again right away, pick another model and then pick it again.

!!! tip "Slower hardware"
    On anything less powerful than a Raspberry Pi 5, the large models may fall behind during busy periods. Try **Small** or **Base**, or use an [AI server](ai-server.md).

## Transcription Threads

How many recordings are transcribed at once. With a large model, keep this at **1**: each run already uses every CPU core.

## Transcription Timeout

How long one call may take to transcribe before OpenScanner gives up on it and leaves it without a transcript, from 30 to 3600 seconds. The default is **600** seconds on this device and **120** seconds with a remote server; each backend has its own value. Time spent waiting in the queue on this device doesn't count. Raise it if long calls on a slow device get no transcript and the log says `Whisper timed out`.

With a remote server, the same limit applies to AI call analysis.

## Catching up on missed transcripts

If transcription was off or failing for a while, open **Settings → Diagnostics** and use **Transcription Backfill**. It transcribes recordings from the last 24 hours that have no transcript, at low priority so live transmissions come first.

## Exporting transcripts

To download every transcript, go to **Settings → Recordings & Storage → Download transcripts** and click **Download**. You get a CSV file with one row per transcribed transmission, oldest first. Each row has the UTC timestamp, frequency, channel, description, duration, source and target IDs, and the transcript text. The same file is available at `GET /api/transcription/export`.

To get the audio too, click **Download** next to **Recordings** on the same page. It downloads a ZIP with every recording under `audio/` and a `transmissions.csv` that lists each file with its time, channel, IDs and transcript (blank for clips that were never transcribed). Recordings already removed by storage cleanup are left out. The archive can be large, so expect it to take a while on a big history. The same file is available at `GET /api/transcription/export/audio`.
