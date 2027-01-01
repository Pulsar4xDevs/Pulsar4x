# Main menu: title screen and game menu

Status: built 2026-12-20 on `ui-work`, **not played**. Same principles as the strip, Production and Mining
(`ui-status-strip.md`): hierarchy first, state in words, the kit's look. `Interface/Menus/MainMenuItems.cs`.

## What was wrong

One 400 px column of identical buttons, with the same list in two different situations. On the title screen the thing most
players want (carry on) was "Resume Last Save", fifth of eight and not saying which save. In a game, Esc showed "New Game"
and "Quickstart" first, had no Resume at all, never said when the game was last saved, and "Exit to Desktop" quit at once.

## Title screen (no game loaded)

- Full screen: a deep-space gradient, a fixed field of slowly twinkling stars, and on the right a pulsar (halo, tilted
  orbit rings with a small body going round, two beams sweeping like a lighthouse). Drawn, no images.
- Left column: the wordmark "PULSAR 4X" (tracked capitals, a soft glow, "4X" in the accent), one line of what the game is.
- **Continue** leads, as the one filled card, naming the newest save and when it was written ("saved 3 hours ago"). Shown
  only when there is a save; then New game takes the lead.
- New game, Quickstart, Load game: rows with a glyph, the name and one line on what each does. Load is faded with "No saves
  yet" when there are none.
- Quiet links under them: Send feedback (F8 key cap), Settings, Discord, Exit. Settings opens the same window as in a game (without the Game tab), so Experimental > Multiplayer can be switched on before a game is started; closing it returns to the title screen. The version at the bottom right.
- Join server, Host a save and the Host Console, the multiplayer parts of New Game (scenarios with several players, hosting and the browser UI) and the running-server cards below show only when "Multiplayer" is on under Settings, Display &
  Interface, Experimental (`GameSettings.ShowMultiplayer`, off by default). Off, both menus are the single-player ones.
- The autosave options in New Game, and in Settings, Game, are always shown: local games autosave whether or not multiplayer is shown.
- Right of the column, "Running on this computer": a card for each Pulsar4X.Server.Host running here (one started by
  hand, perhaps an old build). Found by the discovery file each server writes to `<LocalApplicationData>/Pulsar4X/servers/<pid>.json`
  (`ServerDiscovery`, Pulsar4X.Api), and on Linux by the /proc command line of a server too old to write one; rescanned
  in the background every 3 s. The card gives name, address, uptime, pid and build, warns when the build is not the
  client's ("Older build", "Different build", "Unknown build", or "Rebuilt since it started" — restart to pick up
  changes), and has Monitor (the Host Console when it has an admin channel, else a read-only monitor of its web
  endpoints), Open in browser, Stop and Restart (both confirmed).

## Game menu (in a game: Esc or the strip's menu button)

- The game stays visible behind, dimmed; a click outside the card, the X, Esc or **Resume** go back.
- Header: GAME MENU, the company name, the game date and the system on the map.
- Resume (the accent row, with the Esc key cap), Save game ("Last saved 12 minutes ago" or "Not saved yet"), Load game (says
  unsaved progress is lost), Settings. Developer tools as small rows. Under a rule: New game ("Leaves this game"), Send
  feedback, Exit to desktop, which needs a second click within four seconds and then says when the game was last saved.

The newest save is read from the saves folder at most every two seconds, not every frame as before.

## Also fixed

Thin anti-aliased lines drew from a strip baked into the font texture, which the SDL renderer samples with nearest
filtering, so every 1 px border had a dotted fringe (worst on the kit's cards). `ImGuiSDL3Renderer.NewFrame` now turns
`AntiAliasedLinesUseTex` off so lines are drawn as geometry.

Autotest shots (`--dev-autotest-ui-frame`): 00-menu-title, 00e-menu-ingame. Not in a shot: the title screen with no saves,
the armed Exit, a quickstart error.
