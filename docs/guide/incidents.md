# Incidents

The incident board lists the last 24 hours of incidents as they happen, one line each, with the most recent activity first. It needs [AI call analysis](map.md#turning-on-ai-call-analysis).

Open it from **Incidents** in the navigation rail (the header menu on a phone), or search for "incidents" in the command palette. The same view is available directly at `/incidents`. To have it on the dashboard, instead of the call log or together with it, choose **Incidents** or **Split** under [**Settings → Display → Main panel**](dashboard.md#calls-incidents-or-both).

!!! warning "Not official dispatch data"
    The board shows what the AI understood from radio traffic. It can be wrong or incomplete. Check the recording before relying on it.

## Reading the board

- **Time and Age:** when the last call was made, and how long ago.
- **Status:** Dispatched, En route, On scene or Cleared, as heard on the radio, and blank if nobody said. An incident without a call for 20 minutes is taken to be cleared, until another comes in. Cleared incidents are dimmed.
- **Channel:** where the latest call was heard. **+1** means it was heard on one more channel; hover to see them all.
- **Units and Calls:** the units heard, once the AI server has summarized the incident, and how many calls are about it. Units are left out when the board is narrow.

Calls are grouped into incidents the same way as on the [call map](map.md#one-marker-per-incident). Unlike the map, the board includes incidents whose location couldn't be found.

## What's new

While the board is open, a new incident, or one whose status changed, is highlighted for 30 seconds and keeps a dot until you open it. An active incident with a fire tone-out or a radio emergency is red until you open it. **Mark all seen** clears both. Leaving the page starts afresh.

## Opening an incident

Select an incident to see its summary, units with their latest status, town, timeline, and every call with its transcript and a play button. The town comes from the address found on the map, or else from the City set for the channel. Channels that cover several towns get no guess. It opens beside the board, or fills the screen on a phone.

| Key | What it does |
|---|---|
| ++arrow-up++ ++arrow-down++ | Select an incident, or a call in the open one |
| ++enter++ | Open the selected incident, or close it |
| ++esc++ | Close the incident |
| ++space++ | Play the selected call, or the incident's newest |

On the dashboard, click the board first to use these keys.

## Choosing what to see

- **All, Fire, Medical, Police** shows one kind of call.
- **Hide cleared** leaves only active incidents.
- **Hide vague** hides single calls the AI could not give a type, location or status, which are often only chatter.

This browser remembers the two **Hide** switches.
