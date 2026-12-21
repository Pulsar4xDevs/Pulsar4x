# Officer Comms: what it shows, and why

Status: built 2026-12-21 on `ui-work`, **not played**. A floating window, not a docked panel: it opens itself for a
tutorial step or an alert. `Interface/Windows/OfficerCommsWindow.cs`. The tutorial driving (start, skip, advance,
targets, open on arrival) is unchanged.

## Layout

An inbox, two panes side by side, each scrolling on its own so nothing spills past the window's edge.

- **List, left** (a third of the width, 210 to 320 px): "Inbox" and the unread count (blue), or how many wait. One tile
  per message, newest first: a blue dot when unread, the kind's glyph in its colour (grey once acknowledged), the
  speaker, the title (bright while unread), the date. The open one is outlined.
- **The tutorial is one entry**, "Tutorial · Step 17 of 24" (then Completed or Skipped), where its newest briefing
  falls. Open, it shows the current step; ‹ "Earlier briefings" › pages back through the ones before, with "Back to the
  current step". Showing a briefing marks the ones before it read, so steps done before their briefing was opened do
  not leave the entry unread.
- **Message, right**, edged in its kind's colour while it waits: the speaker's portrait (or the kind's glyph when an
  office speaks), name and post, the kind as a coloured pill with its word (Briefing blue, Alert red, Discovery green,
  Report grey) and the date; on a tutorial step "Step 17 of 24" with a progress bar; the title, the body, and what to do
  in a sunken strip with a blue edge. This part scrolls.
- **Verbs**, pinned under the message behind a rule: Next / Finish on a step (Skip tutorial quiet on the right),
  Acknowledge on a waiting message, "Show Varuna" (select it and follow it with the camera) on a report with a place.
- **Empty**: "No messages", with who writes here and when.

The window opens at 860 by 480 (no smaller than 560 by 300) and does not fit itself to its content: both panes scroll.

Autotest: the tutorial run's `*-comms` shots; `--dev-autotest-ui-frame` 17b posts the three sample messages.
