# Status strip: what it shows, in what order, and why

Status: built 2026-12-20 on `ui-work`, **not played**. Asked: make the strip 100% of the width with the Navigator under it on
the right, and follow the principles of the Production and Mining rebuilds (`ui-production-window.md`,
`ui-mining-window.md`). Drawn with the widget kit (`Widgets/Kit.cs`), not ImGui buttons.

## What the player looks at the strip for

1. **Is time running, and if not, why?** The most-watched thing in the game.
2. **Does anything need me?** Alerts, idle labs, money running out, unread comms.
3. **Where am I?** The system on the map and the selection.
4. Rarely: the menu, Go to, the log and the map tools.

## What the old strip got wrong

- It stopped at the Navigator, so the top right was the Navigator's search box, not the frame.
- Every control was the same small blue button: "Labs 0/1", "Comms", "Log", "Alerts (4)", "Go to..." looked alike and none
  said what it measured. "0/1" had no unit.
- The clock sat in the middle of the row at the same weight as everything else; "Paused" was grey text at the far end.
- Map tools were text buttons with no state beyond a colour change.

## Layout (one row, 56 px, the full screen width)

- **Left: where.** Menu, back and forward (faded when there is nothing to go to), then the breadcrumb: the system with a
  sun glyph, then the chain to the selection, the current segment in white. Each segment still opens the others at its
  level. When the room runs out the middle segments fold into "..." (the hidden path in its tooltip).
- **Centre: the clock**, centred on the screen in a capsule. Play is a filled accent disc while paused (the thing to
  press); while running it is a quiet disc with a turning green arc and the capsule edge goes green. The date is the
  biggest text on the strip (time of day beside it when a step is under a day). Under it one line in words: "Paused",
  "Running · 1 hour a step", "Pausing when this step ends", the long-step progress (with a thin bar along the capsule
  foot), or, when time stopped by itself, "Stopped: Order: ... " in yellow with a warning glyph: click it to see where.
  Step once is faded, not hidden, while time runs, so nothing jumps. The step length is a chip ("1 hour") that opens the
  step settings (length, real-time interval, the exact game time).
- **Right: does anything need me.** Four small dashboard numbers, each a label over a value: FUNDS, LABS, NEEDS YOU,
  COMMS. Grey when normal; colour only with words that say what is off: "FUNDS · LAST 20 DAYS" (red under 30 days or below
  zero, yellow under 120), "LABS · 1 IDLE", "3 things" in red with a pulsing ring, "2 unread" in blue. Each opens its
  window; NEEDS YOU opens a list where each row has a glyph, the problem, "Fix in People" and goes there.
- Then **Go to...** drawn as a search field with its key cap (Ctrl K), and a tray of toggles: Log | System, Galaxy,
  Factions, Ruler. An open one is tinted with the accent.

Narrow screens: the numbers drop their labels first, then Go to shrinks to its glyph, before the clock leaves the centre.

## Code

- `Interface/HUD/StatusStrip.cs`: the strip. `Navigator.cs` now starts at `StatusStrip.Bottom`.
- `TimeControl.cs` gained `StepProgress`, `StepLengthText`, `ShowsTimeOfDay`, `DrawStepSettings`, `PauseReasonText`; its own
  window (`DrawContent`) still works.
- New kit glyphs: Menu, Step, Search, Chat, Flask, Ruler, Sun, Galaxy, Flag, List, Coins, Bell.
- Outline ids: `strip-corp-funds`, `strip-research`, `strip-alerts`, `strip-comms`, `strip-steps` (only while an
  outline is lit).
- Autotest (`--dev-autotest-ui-frame`): shots 00-strip, 00b-strip-alerts, 00c-strip-steps, 00d-strip-running.

Not seen in a shot: a stop reason, the long-step progress bar, funds running low, and a screen narrow enough to fold
the breadcrumb or drop the labels.
