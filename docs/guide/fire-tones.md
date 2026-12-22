# Fire tone-outs

Fire and EMS dispatch often starts with a two-tone page that alerts a specific station. OpenScanner can listen for the tone sets you define and flag them when they go out.

## Discover unknown tones

In **Fire Tone Outs**, enable **Auto-discover fire tones**. The scanner listens for a stable long tone or a short tone followed by a different sustained tone. It shows the receive channel, measured tones, count and last time heard. Choose **Review**, check the channel and tones, name the alert and save it. Discovery alone never sends notifications.

The switch persists across restarts. The server keeps up to 100 recent candidates in memory until restart. Other sustained sounds can appear here, and weak or distorted pages can be missed.

## Add a tone set

Open **Fire Tone Outs** from the header, then add a tone set:

| Field | Description |
|---|---|
| **Name** | What to show when it is detected, e.g. `Station 4`. |
| **Receive channel** | Match one frequency across receivers or choose **All channels**. Existing alerts start on all channels. |
| **Tone A (Hz)** | The first tone's frequency. |
| **Tone B (Hz)** | The second tone's frequency. Leave blank for a single long tone. |
| **Description** | Optional note. |

### How tones are matched

If two departments share a tone, create one set per department with its own receive channel. Replace any overlapping all-channel set to avoid duplicate matches. If the channel changes frequency, update the tone set too.

- A tone must be within a few Hz of the frequency you enter (about ±7 Hz), so the neighbouring tones on a Quick Call II chart don't match.
- A two-tone page fires when Tone A is held for at least ½ second and Tone B for at least 0.8 second, starting within a second of Tone A ending. A typical page (about 1 s + 3 s) is detected about 0.8 s into Tone B.
- A single-tone page fires once the tone has been held for 1 second.
- Detection depends on how clean the tone is, not how loud, so quiet pages are still caught. Voice that briefly hits a tone frequency doesn't trigger a page.

## When a tone-out is detected

- The scanner display shows <span class="chip chip--warn">ALERT</span> with the tone set's name.
- The event appears in the **Fire tone-outs** panel above the history. Click an event to jump to its recording.
- The recording is tagged, so the **Tone-outs** filter in the [history](history.md#views) finds it later.
- If the dispatch doesn't start right after the tones, the recording stays open for up to 10 seconds so both end up in one recording.

The fire tone-outs panel only appears once you have defined at least one tone set.

## Phone notifications

OpenScanner can push each tone-out to your phone through [ntfy](https://ntfy.sh), with the dispatch transcript as the message. Set it up under **Settings → Notifications**:

1. Turn on **Push tone-outs via ntfy**.
2. Choose a **Topic** and subscribe to the same topic in the ntfy app.
3. Leave **Server URL** blank to use the public `ntfy.sh` server, or enter your own.
4. Set **OpenScanner Address** to open the call when you tap its notification. **Use current** fills in the address you are browsing from. Use one your phone can reach: `localhost` won't work, and a home network address only works while you're at home or on a VPN. Leave it blank for no link.
5. Add an **Access Token** if your topic or server requires one.

**Send test** sends a sample notification. Tapping it opens OpenScanner, so you can check the address.

You get one notification per dispatch, sent once the dispatch has been transcribed:

- If the recording holds only the tones, OpenScanner waits for the dispatch in a recording that starts on the same frequency within 30 seconds.
- If no dispatch turns up, the notification says **No dispatch heard** and gives the channel, tones and time.
- Tone sets heard in the same page share one notification. A single-tone set is left out when its tone is part of a two-tone page in the same recording.
- If ntfy can't be reached, sending is tried twice more.

!!! warning "ntfy.sh topics are public"
    Anyone who knows the topic name can read its messages, including the OpenScanner address if you set one. Pick a long, hard-to-guess name, or use a protected topic.
