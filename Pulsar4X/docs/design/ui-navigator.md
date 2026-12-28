# Navigator: a rail that is always there, and a list that slides out of it

Status: built 2026-12-27 on `feature/navigator-drawer`, **not played**. Asked: upgrade the Navigator's look and let the player
slide it in and out. Drawn with the widget kit (`Widgets/Kit.cs`), as the function bar on the other edge is.

## What the old one got wrong

- Raw ImGui widgets straight on the map, with no panel behind them, in another font than everything around them.
- Kinds were letters ("P", "M", "H"), so the tree had to be read rather than scanned.
- It always took 256 px of the map and of the designers. The only way to be rid of it was a checkbox in the settings.

## Layout

- **Rail** (right edge, always shown): Everything, Mine, Colonies, Ships, Fleets, then the slide button. It never moves, so an
  icon is in the same place slid in or out. A click on an icon brings that list up; on the lit one it puts the list away. A
  red dot on Mine: something of yours is short of food, water or power.
- **List** (slides out to the left of the rail): what it holds, a search box, the tree. A row is a fold arrow, the kind's glyph
  in the colour its card has, the name, and at the right end what is worth knowing: "on the map", how many a folded row
  holds, "ghost", "tracked", "flagship". What is not yours is dim; an enemy's glyph is red.
- A red mark is on what is short of something, and on the folded row that hides it.
- Rows start open where your colonies and ships are. Once you fold or open one yourself, a button by the title puts them back.
- A selection made elsewhere scrolls into view once, when its row is in the tree.

Slide it with its button, a click on an icon, the N key, or "Navigator" in Go to (Ctrl+K). The state is kept with the settings
(`GameSettings.NavigatorCollapsed`).

## Who makes room

`Navigator.ShownWidth` is what it covers now; `DockLayout.RightEdge` follows it, so wide panels and the designers grow as it
slides in. The entity card under it leaves the rail its height (`EntityCard.NavigatorKeeps`).

The tutorial's paths start with `selector-section:Celestial Bodies` or `selector-section:Fleets`: the rail icon that brings
the list up, outlined while the row itself is not drawn. A new step that names a `selector-...` row needs that level too.

Autotest: `--dev-autotest-navigator`, with `--nav-1080p` at that size (the checks run; the offscreen driver cuts its shots).

Not seen in a shot: the red dot and marks, ghosts, an "Asteroids" row, more than one system.
