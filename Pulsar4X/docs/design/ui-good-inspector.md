# Good inspector: how to get a good, and what uses it

Status: built 2026-12-24 on `ada-playtest-batch-1224`, **not played**. `Interface/Windows/GoodInspectorWindow.cs`.

One floating window, opened by clicking a good's name (faint underline, blue under the pointer) in Stock, Production, Market
and the component and ship designers. It never changes the page of the window it was opened from. In a table row only the
name is the link; the rest of the row does what it did.

- **One hop each way**, not a tree: the ways to get the good, with their inputs, and what takes it. Every name is a link to
  its own page; Back and Forward walk the pages seen.
- **Sources**: recipes, mining by layer, water, air, by-products (sifting and scrap too), spare stock at another of our
  colonies, and the cheapest market offer. The best one the colony can do now is marked and open; the rest are folded.
  Best is, in order: runs here with its inputs in stock, runs here, can be brought in; then units a day.
- **Colony**: the one the name was clicked for, else the selected one. It gives the stock, the rates, and a Queue button on
  the line the industry head would pick (`ColonyAutomation.LineFor`, so it follows Colony Automation). With no colony the
  page is reference only.
- **Locked** recipes and facilities are hidden until "Show locked", then dimmed with the tech that opens them. A locked input
  of a recipe we have is always shown, dimmed, with its tech. A locked good's own page always shows its sources.

The page is worked out in the engine (`GoodSources.For`, read through `IGameClient.GetGoodInfo`) from the faction's own data:
facilities are found by their template's attribute (`IndustryAtb`, `MineResourcesAtbDB`, `WaterPlantAtb`, ...), so a mod's
recipes and buildings need no list here.
