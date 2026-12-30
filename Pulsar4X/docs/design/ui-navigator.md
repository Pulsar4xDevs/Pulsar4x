# Navigator: a rail that is always there, and a list that slides out of it

Status: built 2026-12-27 on `feature/navigator-drawer`, **not played**. Asked: upgrade the Navigator's look and let the player
slide it in and out. Drawn with the widget kit (`Widgets/Kit.cs`), as the function bar on the other edge is.

## What the old one got wrong

- Raw ImGui widgets straight on the map, with no panel behind them, in another font than everything around them.
- Kinds were letters ("P", "M", "H"), so the tree had to be read rather than scanned.
- It always took 256 px of the map and of the designers. The only way to be rid of it was a checkbox in the settings.

## Layout

- **Rail** (right edge, always shown): Everything, Mine, Colonies, Ships, Fleets, Asteroids, Contacts, then the slide button. It never moves, so an
  icon is in the same place slid in or out. A click on an icon brings that list up; on the lit one it puts the list away. A
  red dot on Mine: something of yours is short of food, water or power. On Contacts: a hostile in sight, or one painting you.
- **List** (slides out to the left of the rail): what it holds, a search box, the tree. A row is a fold arrow, the kind's glyph
  in the colour its card has, the name, and at the right end what is worth knowing: "on the map", how many a folded row
  holds, "ghost", "tracked", "flagship". What is not yours is dim; an enemy's glyph is red.
- A red mark is on what is short of something, and on the folded row that hides it.
- Rows start open where your colonies and ships are. Once you fold or open one yourself, a button by the title puts them back.
- A selection made elsewhere scrolls into view once, when its row is in the tree.

## Asteroids and Contacts

Lists of their own rather than the tree narrowed: by system, then under headings that fold.

- **Asteroids**: any tracked as a threat, where you are, surveyed, not surveyed. All of them, whatever the map's filter shows (it
  leaves asteroids out by default, so the tree does too). The link by the title sorts by distance, size or name, and the row's
  end shows the distance or the size, or how far a survey is. Sol has 500: rows out of view are only gaps.
- **Contacts**: tracked, hostile, others in sight, lost (a ghost, by its predicted place), and others' colonies, folded. The row's
  end says the most pressing thing: painting you, how long it has been lost, bearing only, else the body it is at. The tooltip
  is the entity card's sensor report. Sides are coloured as on the map, which shows them before a contact is identified.

Slide it with its button, a click on an icon, the N key, or "Navigator" in Go to (Ctrl+K). The state is kept with the settings
(`GameSettings.NavigatorCollapsed`).

## Who makes room

`Navigator.ShownWidth` is what it covers now; `DockLayout.RightEdge` follows it, so wide panels and the designers grow as it
slides in. The entity card under it leaves the rail its height (`EntityCard.NavigatorKeeps`).

The tutorial's paths start with `selector-section:Celestial Bodies` or `selector-section:Fleets`: the rail icon that brings
the list up, outlined while the row itself is not drawn. A new step that names a `selector-...` row needs that level too.

Autotest: `--dev-autotest-navigator`, with `--nav-1080p` at that size (the checks run; the offscreen driver cuts its shots).

`--dev-autotest-navigator-lists` stages asteroid surveys and contacts and works the two lists.

Not seen in a shot: the shortage marks, the threat and "where you are" headings, a missile contact, more than one system.
