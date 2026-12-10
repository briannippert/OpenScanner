# Daily report

The daily report lists one day's incidents on one page, with AI summaries, the units involved and what happened next. It needs [AI call analysis](map.md#turning-on-ai-call-analysis).

Open it from **Daily Report** in the navigation rail, or search for "report" in the command palette. It opens in the pane beside the rail; select **Live Ops** to return. The same view is available directly at `/report`.

![Daily report in the main pane with the navigation menu expanded](../assets/daily-report.png){ .screenshot }

!!! warning "Experimental"
    The report is built from AI summaries, which can be wrong. Check the original message or the recording before relying on it.

## What it shows

- **Totals** for the day: incidents, how many are still open, a count for each category, and the units heard.
- **Incidents by hour**, colored by category.
- **A card for each incident**: time, call type, status, address, channels, summary and units. **Follow-ups** lists later calls about the same incident, each with a play button.

**Show original messages** on a card opens the transcripts behind the summary. Incidents without a summary show their transcripts straight away.

Calls are grouped into incidents the same way as on the [call map](map.md#one-marker-per-incident). Unlike the map, the report also includes incidents whose location couldn't be found.

## Choosing what to see

| Control | What it does |
|---|---|
| **Date and arrows** | Pick a day. Today's report refreshes every minute. |
| **All stations** | Limit the report, including its totals, to one or more channels. |
| **Search** | Find incidents by text, unit or address. |
| **Category buttons** | Show only the categories you pick. |
| **Newest first / Oldest first** | Change the order. |
| **Print** | Print the report, or save it as a PDF, in a light theme. |

The date and stations are part of the page's address, so you can bookmark a report for particular stations.
