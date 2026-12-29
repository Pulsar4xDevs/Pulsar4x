using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public partial class StockPanel
    {
        enum Show { All, Short, Ruled, Held }

        Show _show = Show.All;
        string _search = "";
        bool _installationsOpen;

        // ---- Stock page --------------------------------------------------------------------------------------------

        private void StockPage(List<Place> places, Place? place, IClientGalaxy galaxy)
        {
            if (place == null)
            {
                Kit.Empty("stock-none", Kit.Glyph.Box, "Nothing of yours holds cargo",
                    "A colony's warehouse and a ship's hold show here once you have one.");
                return;
            }

            PlaceChips(places, place, galaxy);
            if (place.IsColony)
                SeatCallouts(place);
            PlaceCard(place);
            GoodsCard(place);
            if (place.IsColony && place.Entity.GetView<InstallationsView>() is { } installations)
                InstallationsCard(place, installations);
        }

        /// <summary>The place switcher: colonies, then ships with a hold. A colony with goods under its Make or Buy needs you.</summary>
        private void PlaceChips(List<Place> places, Place selected, IClientGalaxy galaxy)
        {
            bool manySystems = places.Select(p => p.SystemId).Distinct().Count() > 1;
            var options = new List<PlaceOption>(places.Count);
            foreach (var place in places)
            {
                int shortCount = place.IsColony ? Goods(place).Count(Below) : 0;
                string? where = PlaceSwitcher.Where(galaxy, place.SystemId, place.Entity, place.SystemName, manySystems);
                options.Add(new PlaceOption(place.Entity.Id, place.Name, place.IsColony ? "Colonies" : "Ships", where, shortCount,
                    shortCount > 0 ? Kit.Warning : null,
                    shortCount > 0 ? $"{shortCount} good{(shortCount == 1 ? "" : "s")} under their Make or Buy" : null,
                    place.IsColony ? Kit.Glyph.Globe : Kit.Glyph.Rocket));
            }
            if (PlaceSwitcher.Draw("stock-place", options, selected.Entity.Id, out int chosen, "place", "places", "stock-location"))
            {
                if (chosen != _placeId)
                    _cargoId = null;
                _placeId = chosen;
            }
            ImGui.Dummy(new Vector2(0, 2));
        }

        /// <summary>When a colony has rules whose head is not seated, say so and offer the seat.</summary>
        private void SeatCallouts(Place place)
        {
            int id = place.Entity.Id;
            var rules = place.Cargo.StockRules;
            var colony = place.Entity.GetView<ColonyView>();
            if (!place.Cargo.IndustrySeatFilled && rules.Any(StockRuleOwnerUi.NeedsIndustryHead))
            {
                string? noSeat = colony?.IndustrySeatRefusal;
                if (Kit.Callout("stock-industry-seat", Kit.Glyph.Person, Kit.Warning, $"Nobody runs industry at {place.Name}",
                        "The Make and Recycle rules for goods made in Production do nothing: nobody queues the jobs that make a good, or breaks down what is over. Mines, farms and other producers that run on their own still follow Make."
                        + (noSeat == null ? "" : " " + noSeat),
                        noSeat == null ? "Appoint a head" : null, noSeat == null ? $"industry-seat:{id}" : null))
                    IndustrySeatDisplay.OpenChooser(id);
            }
            if (!place.Cargo.MarketSeatFilled && rules.Any(r => r.MarketMin != null || r.MarketMax != null))
            {
                bool office = place.Entity.GetView<MarketView>() != null;
                string? noSeat = colony?.MarketSeatRefusal;
                bool canSeat = office && noSeat == null;
                if (Kit.Callout("stock-market-seat", Kit.Glyph.Person, Kit.Warning, $"Nobody runs the market at {place.Name}",
                        office ? "The Buy and Sell rules here do nothing: nobody bids for what is short or lists what is over." + (noSeat == null ? "" : " " + noSeat)
                               : "The Buy and Sell rules here do nothing: the colony has no logistics office, so it has no market. Build a Colony Admin with Logistic Capacity in Production.",
                        canSeat ? "Appoint a head" : null, canSeat ? $"market-seat:{id}" : null))
                    MarketSeatDisplay.OpenChooser(id);
            }
            if (_seatRefusal is { Length: > 0 })
                Kit.Small(_seatRefusal, Kit.Danger);
        }

        /// <summary>The place's name, where it is, its actions, and one tile per cargo store with how full it is.</summary>
        private void PlaceCard(Place place)
        {
            int id = place.Entity.Id;
            if (Kit.BeginCard("stock-place-card"))
            {
                Kit.IconTile(place.IsColony ? Kit.Glyph.Box : Kit.Glyph.Rocket, place.IsColony ? Kit.Accent : Kit.Violet, 40);
                ImGui.SameLine(0, 14);
                ImGui.BeginGroup();
                Kit.Title(place.Name, Kit.TitlePx + 2);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
                string mass = Mass(place.Cargo.TotalStoredMassKg);
                Kit.Small(place.IsColony ? $"Colony warehouse in {place.SystemName} · {mass} held" : $"Ship's hold in {place.SystemName} · {mass} aboard");
                ImGui.EndGroup();

                // Actions, right.
                string primary = place.IsColony ? "Transfer cargo" : "Ship orders";
                float bw = Kit.Measure(primary, Kit.BodyPx).X + Kit.BodyPx + 32 + Kit.Measure("Show on map", Kit.BodyPx).X + 26 + 8;
                Kit.RightAlign(bw);
                if (Kit.Button($"Show on map##stock-map-{id}", Kit.Tone.Ghost))
                    Navigation.Focus(id, place.SystemId);
                ImGui.SameLine(0, 8);
                if (place.IsColony)
                {
                    if (Kit.Button($"{primary}##stock-transfer-{id}", Kit.Tone.Secondary, Kit.Glyph.Rocket))
                    {
                        CreateTransferWindow.GetInstance().SetLeft(id, place.SystemId);
                        CreateTransferWindow.GetInstance().SetActive(true);
                    }
                    Kit.Tip("Move goods between this colony and a ship or colony in the same system.");
                }
                else
                {
                    if (Kit.Button($"{primary}##stock-orders-{id}", Kit.Tone.Secondary, Kit.Glyph.Rocket))
                        FleetWindow.GetInstance().OrderShip(id);
                    Kit.Tip("A ship loads and unloads by orders: open its orders in Fleets.");
                }

                // Store tiles.
                var stores = place.Cargo.Stores.Where(s => s.MaxVolume > 0).ToList();
                if (stores.Count > 0)
                {
                    var report = place.IsColony ? WarehouseFillUi.Project(place.Cargo, WarehouseStockUi.Rows(place.Cargo), null) : default;
                    float avail = ImGui.GetContentRegionAvail().X;
                    int perRow = Math.Max(1, Math.Min(stores.Count, (int)((avail + 10) / 250)));
                    float tw = (avail - (perRow - 1) * 10) / perRow;
                    for (int i = 0; i < stores.Count; i++)
                    {
                        if (i % perRow != 0)
                            ImGui.SameLine(0, 10);
                        var totals = report.Stores?.FirstOrDefault(t => t.TypeId == stores[i].TypeId);
                        StoreTile(stores[i], totals, tw, warn: place.IsColony);
                    }
                    foreach (var store in stores)
                        FluidTankSelectorUi.Draw(store, id, _uiState, readOnly: false);
                }

                if (place.IsColony)
                {
                    bool admin = place.Cargo.AdminManagesWarehouse;
                    if (Kit.Toggle($"stock-admin-{id}", "The administrator sets the rules", ref admin))
                        _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new SetAdminManagesWarehouse(id, admin)));
                    Kit.Tip("On: the colony administrator sets stock targets at once for what the colony holds, makes and uses, and keeps them up to date. It buys only what is needed. A rule you set yourself stays yours.");
                    if (place.Cargo.MarketSlotsMax > 0)
                    {
                        ImGui.SameLine(0, 24);
                        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 2);
                        Kit.Small($"Market slots {place.Cargo.MarketSlotsUsed} of {place.Cargo.MarketSlotsMax} in use",
                            place.Cargo.MarketSlotsUsed >= place.Cargo.MarketSlotsMax ? Kit.Warning : Kit.Muted);
                        Kit.Tip("How many goods the market head can list at once. A good with something to trade and no slot waits.");
                    }
                }
            }
            Kit.EndCard();
        }

        /// <summary>A store's fill. <paramref name="warn"/>: a colony warehouse, where full is a problem; a ship's tanks and hold are meant to fill.</summary>
        private static void StoreTile(CargoTypeStoreView store, WarehouseFillTotals? totals, float width, bool warn)
        {
            var size = new Vector2(width, 78);
            Kit.BeginTile($"store-{store.TypeId}", size, out var min, out _, fill: Kit.Sunken);
            var dl = ImGui.GetWindowDrawList();
            double fill = Fill(store);
            var tone = !warn ? Kit.Accent : fill >= 0.95 ? Kit.Danger : fill >= 0.8 ? Kit.Warning : Kit.Accent;
            Kit.TextAt(min + new Vector2(14, 10), store.TypeName, Kit.Text);
            string pct = Percent(fill) + " full";
            Kit.TextAt(min + new Vector2(width - 14 - Kit.Measure(pct, Kit.SmallPx).X, 12), pct, warn && fill >= 0.8 ? tone : Kit.Muted, Kit.SmallPx);
            Kit.DrawBar(dl, min + new Vector2(14, 34), new Vector2(width - 28, 6), (float)fill, tone);
            string note = $"{Volume(store.MaxVolume - store.FreeVolume)} of {Volume(store.MaxVolume)}";
            var noteColour = Kit.Muted;
            if (totals is { } t && t.AfterBuyMakeOver)
            {
                note = $"Rules would overfill it: {Volume(t.AfterBuyMake)} after buying and making";
                noteColour = Kit.Danger;
            }
            else if (warn && fill >= 0.95)
            {
                note = "Full: nothing more fits. " + note;
                noteColour = Kit.Danger;
            }
            Kit.TextFit(min + new Vector2(14, 50), note, width - 28, noteColour, Kit.SmallPx);
            Kit.EndTile(min, size);
            Kit.Tip($"{store.TypeName} store: {Volume(store.MaxVolume - store.FreeVolume)} used of {Volume(store.MaxVolume)}, {Volume(store.FreeVolume)} free."
                + (totals is { } p ? $"\nAfter every Buy and Make is met: {Volume(p.AfterBuyMake)}. After Sell and Recycle: {Volume(p.AfterSellRecycle)}." : ""));
        }

        /// <summary>The goods: search and filter chips, then one table grouped by kind, each row opening the good's page.</summary>
        private void GoodsCard(Place place)
        {
            var all = Goods(place);
            var goods = all.Where(g => !g.Tradable).ToList();
            var tradable = all.Where(g => g.Tradable).ToList();
            if (!Kit.BeginCard("stock-goods-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }

            // Toolbar: search, then the filter chips.
            ImGui.SetNextItemWidth(MathF.Min(240, ImGui.GetContentRegionAvail().X * 0.35f));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.InputTextWithHint("##stock-search", "Search goods", ref _search, 64);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
            int shortCount = goods.Count(Below), ruled = goods.Count(g => g.HasRule), inStock = goods.Count(g => g.Units > 0);
            if (!place.IsColony && _show is Show.Short or Show.Ruled)
                _show = Show.All;
            ImGui.SameLine(0, 12);
            if (Kit.Chip("All##stock-show", _show == Show.All, goods.Count)) _show = Show.All;
            if (place.IsColony)
            {
                ImGui.SameLine(0, 6);
                if (Kit.Chip("Below target##stock-show", _show == Show.Short, shortCount, shortCount > 0 ? Kit.Warning : null)) _show = Show.Short;
                Kit.Tip("Goods held under their Make or Buy level.");
                ImGui.SameLine(0, 6);
                if (Kit.Chip("With a rule##stock-show", _show == Show.Ruled, ruled)) _show = Show.Ruled;
            }
            ImGui.SameLine(0, 6);
            if (Kit.Chip("In stock##stock-show", _show == Show.Held, inStock)) _show = Show.Held;

            string search = _search.Trim();
            var shown = goods.Where(g => _show switch
                {
                    Show.Short => Below(g),
                    Show.Ruled => g.HasRule,
                    Show.Held => g.Units > 0,
                    _ => true,
                })
                .Where(g => search.Length == 0 || g.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            // Goods not held and not ruled show when searched for, or when the tutorial asks for one.
            shown.AddRange(tradable.Where(g =>
                (_show == Show.All && search.Length > 0 && g.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                || (TutorialHighlight.On && TutorialHighlight.Targets("warehouse-slider:" + g.CargoId))));

            if (shown.Count == 0)
            {
                ImGui.Dummy(new Vector2(0, 2));
                Kit.Small(goods.Count == 0
                    ? (place.IsColony ? "Nothing held and no rules yet. Goods made, mined or delivered here show up as they arrive." : "The hold is empty.")
                    : "Nothing matches. Clear the search or pick All.", Kit.Muted);
                Kit.EndCard();
                return;
            }

            GoodsTable(place, shown);
            if (tradable.Count > 0 && search.Length == 0 && _show == Show.All)
            {
                ImGui.Dummy(new Vector2(0, 2));
                Kit.Small($"{tradable.Count} more goods can be traded here but are not held: search for one to set its rule.", Kit.Faint);
            }
            Kit.EndCard();
        }

        /// <summary>The group key for goods neither held nor ruled (a name no item kind has).</summary>
        const string NotHeld = "\u0001not-held";

        static int KindRank(string kind) => kind switch
        {
            NotHeld => 10,
            "Mineral" => 0,
            "Processed Material" => 1,
            "" => 9,
            _ => 2,
        };

        static string KindHeading(string kind) => kind switch
        {
            "Mineral" => "Minerals",
            "Processed Material" => "Processed materials",
            "" => "Ruled, none held",
            NotHeld => "Not held, no rule",
            _ => kind.EndsWith("s", StringComparison.Ordinal) ? kind : kind + "s",
        };

        /// <summary>The goods table and its columns. Pops CellPadding when it is not drawn; else the caller pops it after EndTable.</summary>
        static bool BeginGoodsTable(Place place, bool wide)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 0));
            if (!ImGui.BeginTable("##stock-goods", wide ? 6 : 4,
                    ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoBordersInBody))
            {
                ImGui.PopStyleVar();
                return false;
            }
            ImGui.TableSetupColumn("Good", ImGuiTableColumnFlags.None, 0.30f);
            ImGui.TableSetupColumn("Held", ImGuiTableColumnFlags.None, 0.13f);
            if (wide)
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.11f);
            ImGui.TableSetupColumn(place.IsColony ? "Rule" : "", ImGuiTableColumnFlags.None, 0.24f);
            ImGui.TableSetupColumn(place.IsColony ? "Doing" : "", ImGuiTableColumnFlags.None, 0.22f);
            if (wide)
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 84);
            return true;
        }

        private void GoodsTable(Place place, List<Good> goods)
        {
            bool wide = ImGui.GetContentRegionAvail().X >= 720;
            if (!BeginGoodsTable(place, wide))
                return;

            // Column heads: small caps, numbers right-aligned.
            ImGui.TableNextRow(ImGuiTableRowFlags.None, 26);
            HeadCell("GOOD");
            HeadCell("HELD", right: true);
            if (wide) HeadCell("MASS", right: true);
            HeadCell(place.IsColony ? "RULE" : "");
            HeadCell(place.IsColony ? "DOING" : "");
            if (wide) HeadCell("");

            var dl = ImGui.GetWindowDrawList();
            foreach (var group in goods.GroupBy(g => g.Tradable ? NotHeld : g.Kind).OrderBy(g => KindRank(g.Key)).ThenBy(g => g.Key))
            {
                // The group's heading, across the row.
                ImGui.TableNextRow(ImGuiTableRowFlags.None, 30);
                ImGui.TableSetColumnIndex(0);
                var hp = ImGui.GetCursorScreenPos();
                Kit.TextAt(hp + new Vector2(0, 12), $"{KindHeading(group.Key).ToUpperInvariant()} · {group.Count()}", Kit.Faint, Kit.SmallPx);
                ImGui.Dummy(new Vector2(1, 30));

                foreach (var good in group.OrderBy(g => g.Name, StringComparer.CurrentCulture))
                {
                    // A blended good's row is taller: its badge, the mix in a line, sits under the name.
                    var blend = good.Item?.Blend;
                    float rowH = blend != null ? 48f : 34f;
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
                    ImGui.TableSetColumnIndex(0);
                    var rowStart = ImGui.GetCursorScreenPos();
                    ImGui.PushStyleColor(ImGuiCol.Header, Kit.SurfaceHover);
                    ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
                    ImGui.PushStyleColor(ImGuiCol.HeaderActive, Kit.Line);
                    ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0, 0.5f));
                    bool open = ImGui.Selectable($"##good-{good.CargoId}", false,
                        ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap, new Vector2(0, rowH));
                    ImGui.PopStyleVar();
                    ImGui.PopStyleColor(3);
                    // The tutorial's slider steps light the good's row here; its page holds the slider.
                    if (TutorialHighlight.On)
                        TutorialHighlight.Item("warehouse-slider:" + good.CargoId);
                    var (word, colour, why) = State(place, good);
                    Kit.Tip((good.Item is { Description.Length: > 0 } d ? d.Description + "\n" : "")
                        + (why.Length > 0 ? why + "\n" : "")
                        + (place.IsColony && good.HasRule ? StockRuleOwnerUi.TagTip(WarehouseTabDisplay.AdminBadge(good.Row)) + "\n" : "")
                        + (good.Escrow > 0 ? $"{Units(good.Escrow)} held in escrow for a sale.\n" : "")
                        + (place.IsColony ? "Click to set its rule." : "Click for the good."));
                    if (open)
                    {
                        _cargoId = good.CargoId;
                        _page = Page.Good;
                    }

                    float cy = rowStart.Y + rowH * 0.5f;
                    float textY = cy - Kit.Measure("A", Kit.BodyPx).Y * 0.5f;
                    float smallY = cy - Kit.Measure("A", Kit.SmallPx).Y * 0.5f;

                    // Good: a dot in the state's colour, then the name.
                    dl.AddCircleFilled(new Vector2(rowStart.X + 5, cy), 3.5f, Kit.U32(word.Length > 0 && word != "On target" ? colour : Kit.Line));
                    ImGui.SetCursorScreenPos(new Vector2(rowStart.X + 16, blend != null ? textY - 9 : textY));
                    GoodInspectorWindow.Link(good.CargoId, good.Name, place.Entity.Id, width: ImGui.GetColumnWidth() - 20);
                    string pinKey = place.Entity.Id + ":" + good.CargoId;
                    if (blend != null)
                    {
                        ImGui.SetCursorScreenPos(new Vector2(rowStart.X + 16, smallY + 10));
                        BlendUi.Badge(pinKey, blend, ImGui.GetColumnWidth() - 20);
                    }

                    // Held, right-aligned; yellow when under target.
                    ImGui.TableNextColumn();
                    RightText(Units(good.Units), textY, Below(good) ? Kit.Warning : Kit.Text, Kit.BodyPx);

                    if (wide)
                    {
                        ImGui.TableNextColumn();
                        RightText(Mass(good.MassKg), smallY, Kit.Muted, Kit.SmallPx);
                    }

                    // Rule.
                    ImGui.TableNextColumn();
                    if (place.IsColony)
                    {
                        string rule = RuleText(good.Row);
                        var p = ImGui.GetCursorScreenPos();
                        float x = p.X + 8;
                        if (rule.Length > 0)
                        {
                            bool admin = WarehouseTabDisplay.AdminBadge(good.Row);
                            string tag = StockRuleOwnerUi.Tag(true, admin);
                            var size = Kit.Measure(tag, Kit.SmallPx);
                            var tone = admin ? Kit.Teal : Kit.Violet;
                            var at = new Vector2(x, smallY);
                            dl.AddRectFilled(at - new Vector2(0, 2), at + new Vector2(size.X + 10, size.Y + 2), Kit.U32(tone with { W = 0.18f }), 4f);
                            Kit.TextAt(at + new Vector2(5, 0), tag, tone, Kit.SmallPx);
                            x += size.X + 16;
                        }
                        Kit.TextFit(new Vector2(x, smallY), rule.Length > 0 ? rule : "no rule", MathF.Max(10, p.X + ImGui.GetColumnWidth() - 4 - x),
                            rule.Length > 0 ? Kit.Muted : Kit.Faint, Kit.SmallPx);
                    }

                    // Doing: a pill when it is doing something or stuck, quiet words when on target.
                    ImGui.TableNextColumn();
                    if (word.Length > 0)
                    {
                        var p = ImGui.GetCursorScreenPos();
                        if (word == "On target")
                            Kit.TextAt(new Vector2(p.X + 8, smallY), "on target", Kit.Faint, Kit.SmallPx);
                        else
                        {
                            ImGui.SetCursorScreenPos(new Vector2(p.X + 8, cy - 11));
                            Kit.Pill(word, colour);
                        }
                    }

                    if (wide)
                    {
                        ImGui.TableNextColumn();
                        var p = ImGui.GetCursorScreenPos();
                        if (place.IsColony && good.Item is { ShowInstall: true } item)
                        {
                            ImGui.SetCursorScreenPos(new Vector2(p.X, cy - 13));
                            if (Kit.Button($"Install##stock-install-{good.CargoId}", Kit.Tone.Secondary, null, 76, 26, item.CanInstall, Kit.SmallPx))
                                _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new InstallComponentCommand(place.Entity.Id, item.Id)));
                            Kit.Tip(item.CanInstall ? $"Queue a mount ({item.MountCost:N0} installation points)." : "No colony in transfer range.");
                        }
                        else
                            Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, new Vector2(p.X + 70, cy), 11, Kit.U32(Kit.Faint));
                    }

                    // A pinned mix opens under its row, across the card: the table stops for it and goes on below.
                    if (blend != null && BlendUi.IsPinned(pinKey))
                    {
                        ImGui.EndTable();
                        ImGui.PopStyleVar();
                        ImGui.Indent(16);
                        Mix(blend);
                        ImGui.Unindent(16);
                        if (!BeginGoodsTable(place, wide))
                            return;
                    }
                }
            }
            ImGui.EndTable();
            ImGui.PopStyleVar();
        }

        /// <summary>A blended good's full breakdown: what it is made of or where it is from, its grade and value.</summary>
        static void Mix(BlendView blend)
        {
            ImGui.PushID("mix-" + blend.CargoId);
            Kit.PushInherited();
            BlendUi.Breakdown(blend);
            Kit.PopInherited();
            ImGui.PopID();
        }

        static void HeadCell(string text, bool right = false)
        {
            ImGui.TableNextColumn();
            var p = ImGui.GetCursorScreenPos();
            float x = right ? p.X + ImGui.GetColumnWidth() - Kit.Measure(text, Kit.SmallPx).X - 8 : p.X + (text == "GOOD" ? 16 : 8);
            Kit.TextAt(new Vector2(x, p.Y + 6), text, Kit.Faint, Kit.SmallPx);
            var dl = ImGui.GetWindowDrawList();
            dl.AddLine(new Vector2(p.X - 8, p.Y + 25), new Vector2(p.X + ImGui.GetColumnWidth() + 8, p.Y + 25), Kit.U32(Kit.Line), 1f);
            ImGui.Dummy(new Vector2(1, 26));
        }

        static void RightText(string text, float y, Vector4 colour, float px)
        {
            var p = ImGui.GetCursorScreenPos();
            Kit.TextAt(new Vector2(p.X + ImGui.GetColumnWidth() - Kit.Measure(text, px).X - 8, y), text, colour, px);
        }

        private void InstallationsCard(Place place, InstallationsView installations)
        {
            if (Kit.BeginCard("stock-installations", padding: 14))
            {
                if (Kit.Button((_installationsOpen ? "Hide installations" : "Installations") + "##stock-inst", Kit.Tone.Ghost,
                        _installationsOpen ? Kit.Glyph.Up : Kit.Glyph.Down))
                    _installationsOpen = !_installationsOpen;
                ImGui.SameLine(0, 8);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 8);
                Kit.Small("What is built and mounted at this colony; Production has the details.", Kit.Faint);
                if (_installationsOpen)
                    installations.Display(place.Entity.Id, _uiState);
            }
            Kit.EndCard();
        }

        // ---- Good page ---------------------------------------------------------------------------------------------

        private void GoodPage(Place place, Good good, IClientGalaxy galaxy)
        {
            int id = place.Entity.Id;
            var (word, colour, why) = State(place, good);

            // Hero.
            Kit.IconTile(Kit.Glyph.Box, word.Length > 0 && word != "On target" ? colour : Kit.Accent, 44);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            GoodInspectorWindow.Link(good.CargoId, good.Name, id, px: Kit.HeroPx);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            string kind = good.Kind.Length > 0 ? good.Kind : "Good";
            Kit.Small($"{kind} at {place.Name}" + (good.Row.TypeName.Length > 0 ? $" · {good.Row.TypeName} store" : ""));
            ImGui.EndGroup();
            if (good.Item is { Description.Length: > 0 } described)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Min(720, ImGui.GetContentRegionAvail().X));
                Kit.Wrapped(described.Description, Kit.Muted, Kit.SmallPx + 1);
                ImGui.PopTextWrapPos();
            }

            // Tiles.
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = place.IsColony ? (avail >= 700 ? 4 : 2) : 1;
            float width = place.IsColony ? (avail - (columns - 1) * 10) / columns : MathF.Min(320, avail);
            Kit.StatTile("good-held", "Held", Units(good.Units), $"{Mass(good.MassKg)}" + (good.Volume > 0 ? $" · {Volume(good.Volume)}" : "")
                + (good.Escrow > 0 ? $" · {Units(good.Escrow)} in escrow" : ""),
                Below(good) ? Kit.Warning : Kit.Accent, Kit.Glyph.Box, width);
            if (place.IsColony)
            {
                ImGui.SameLine(0, 10);
                Kit.StatTile("good-queued", "Queued to make", good.Row.Queued > 0 ? Units(good.Row.Queued) : "nothing",
                    good.Row.ProducedLastMonth > 0 ? $"{Units(good.Row.ProducedLastMonth)} made last month"
                        : place.Cargo.IndustrySeatFilled ? "none made last month" : "an industry head reports what is made",
                    good.Row.Queued > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Gear, width);
                if (columns == 4) ImGui.SameLine(0, 10);
                var (listing, listingColour) = good.Row.ListingState switch
                {
                    StockListingState.Listed => ("Listed", Kit.Success),
                    StockListingState.NoSlot => ("No slot", Kit.Warning),
                    StockListingState.NoHead => ("No market head", Kit.Warning),
                    _ => ("Not listed", Kit.Faint),
                };
                Kit.StatTile("good-market", "On the market", listing, WarehouseStockUi.ListingTooltip(good.Row.ListingState), listingColour, Kit.Glyph.Coins, width);
                ImGui.SameLine(0, 10);
                string headline = word.Length > 0 ? word.Split(" · ")[0] : "No rule";
                Kit.StatTile("good-doing", "Doing", headline, why.Length > 0 ? why : "set a rule below to keep it in stock",
                    word.Length > 0 && word != "On target" ? colour : Kit.Faint, Kit.Glyph.Clock, width);
                Kit.Tip(why);
            }

            if (good.Item?.Blend is { } blend)
            {
                if (Kit.BeginCard("good-mix"))
                    Mix(blend);
                Kit.EndCard();
            }

            if (place.IsColony)
                RuleCard(place, good);
            else
            {
                if (Kit.Callout("good-ship", Kit.Glyph.Rocket, Kit.Violet, $"In {place.Name}'s hold",
                        "A ship has no stock rules. It loads and unloads by orders.", "Ship orders"))
                    FleetWindow.GetInstance().OrderShip(id);
            }

            // Other places that hold it: the five that hold most, and the rest in a list.
            var elsewhere = Places(galaxy).Where(p => p.Entity.Id != id)
                .Select(p => (Place: p, Good: Goods(p).FirstOrDefault(g => g.CargoId == good.CargoId && g.Units > 0)))
                .Where(x => x.Good != null).OrderByDescending(x => x.Good!.Units).ToList();
            Kit.Eyebrow(elsewhere.Count > 0 ? $"Also held at · {elsewhere.Count}" : "Held nowhere else");
            const int shown = 5;
            float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            bool first = true;
            foreach (var (other, g) in elsewhere.Take(shown))
            {
                string label = $"{other.Name}  {Units(g!.Units)}";
                if (!first)
                {
                    ImGui.SameLine(0, 6);
                    if (ImGui.GetCursorScreenPos().X + Kit.Measure(label, Kit.SmallPx).X + 22 > right)
                        ImGui.NewLine();
                }
                first = false;
                if (Kit.Chip($"{label}###elsewhere-{other.Entity.Id}", false))
                {
                    _placeId = other.Entity.Id;
                    _cargoId = good.CargoId;
                }
                Kit.Tip($"{Units(g.Units)} {good.Name} at {other.Name} ({other.SystemName}). Click to go there.");
            }
            if (elsewhere.Count > shown)
            {
                ImGui.SameLine(0, 6);
                if (Kit.Chip($"{elsewhere.Count - shown} more###elsewhere-more", false))
                    ImGui.OpenPopup("##elsewhere-list");
                Kit.Tip($"Every place that holds {good.Name}, most first.");
                ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
                ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
                ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
                ImGui.SetNextWindowSizeConstraints(new Vector2(320, 0), new Vector2(420, 360));
                if (ImGui.BeginPopup("##elsewhere-list"))
                {
                    foreach (var (other, g) in elsewhere)
                    {
                        float x0 = ImGui.GetCursorPosX(), rowW = ImGui.GetContentRegionAvail().X;
                        if (ImGui.Selectable($"{other.Name}##elsewhere-row-{other.Entity.Id}"))
                        {
                            _placeId = other.Entity.Id;
                            _cargoId = good.CargoId;
                        }
                        ImGui.SameLine(x0 + rowW - Kit.Measure(Units(g!.Units), Kit.SmallPx).X - 4);
                        Kit.Small(Units(g.Units), Kit.Faint);
                    }
                    ImGui.EndPopup();
                }
                ImGui.PopStyleVar();
                ImGui.PopStyleColor(2);
            }
        }

        /// <summary>The colony's rule for the good: each bound in words, the slider, and the typed editor.</summary>
        private void RuleCard(Place place, Good good)
        {
            int id = place.Entity.Id;
            var row = good.Row;
            if (!Kit.BeginCard("good-rule", padding: 16))
            {
                Kit.EndCard();
                return;
            }
            Kit.Title("Stock rule", Kit.TitlePx);
            if (row.HasRule)
            {
                bool admin = WarehouseTabDisplay.AdminBadge(row);
                ImGui.SameLine(0, 10);
                Kit.Pill(StockRuleOwnerUi.Tag(true, admin), admin ? Kit.Teal : Kit.Violet);
                Kit.Tip(StockRuleOwnerUi.TagTip(admin));
            }

            float actionsW = Kit.Measure("Type numbers", Kit.BodyPx).X + 26 + 8 + (row.HasRule ? Kit.Measure("Clear rule", Kit.BodyPx).X + 26 : 0)
                + (place.Entity.GetView<MarketView>() != null ? Kit.Measure("Market listing", Kit.BodyPx).X + Kit.BodyPx + 32 + 8 : 0);
            Kit.RightAlign(actionsW);
            if (place.Entity.GetView<MarketView>() != null)
            {
                if (Kit.Button($"Market listing##good-market-{id}", Kit.Tone.Ghost, Kit.Glyph.Coins))
                    MarketPanel.GetInstance().Open(id, good.CargoId);
                Kit.Tip("This good's listing and prices at the colony's market office.");
                ImGui.SameLine(0, 8);
            }
            if (Kit.Button($"Type numbers##good-type-{id}", Kit.Tone.Secondary))
                OpenRuleEditor(row);
            Kit.Tip("Type the four bounds instead of dragging.");
            if (row.HasRule)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Clear rule##good-clear-{id}", Kit.Tone.Danger))
                    _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new ClearStockRuleCommand(id, good.CargoId)));
                Kit.Tip("Remove every bound: nobody makes, buys, sells or recycles it for stock.");
            }
            RuleEditorPopup(id, good);

            // Each bound in words, with who acts on it.
            bool industry = place.Cargo.IndustrySeatFilled, market = place.Cargo.MarketSeatFilled;
            if (row.IsPassive)
                BoundLine("Make up to", row.Min, true, "", v => StockRuleOwnerUi.PassiveMake(row.PassiveProducer, v));
            else
                BoundLine("Make up to", row.Min, industry, "industry head",
                    v => $"The industry head queues jobs while stock and what is queued are under {Units(v)}. It never buys.");
            BoundLine("Buy below", row.MarketMin, market, "market head",
                v => $"The market head bids for it while stock is under {Units(v)}.");
            BoundLine("Sell above", row.Max, market, "market head",
                v => $"The market head offers whatever is over {Units(v)}. A threshold, not a cap on stock.");
            if (row.IsRecyclable)
                BoundLine("Recycle above", row.IndustryMax, industry, "industry head",
                    v => $"The industry head breaks down whatever is over {Units(v)} into materials.");

            if (row.CanResetToAdmin)
            {
                Kit.Rule(6);
                if (Kit.Button($"{StockRuleOwnerUi.ResetLabel}##good-reset-{id}", Kit.Tone.Secondary))
                {
                    WarehouseTabDisplay.HandedBack(good.CargoId);
                    _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(new ResetStockRuleToAdminCommand(id, good.CargoId)));
                }
                Kit.Tip("Hand this rule back to the administrator and apply its recommendation now.");
                ImGui.SameLine(0, 10);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 7);
                Kit.Small(StockRuleOwnerUi.RecommendationText(row.Recommended) + (row.Recommended != null ? " Faint rings on the slider mark it." : ""), Kit.Muted);
            }

            Kit.Rule(10);
            Kit.Small("Drag a handle and let go, or double-click it to type. The yellow mark is what is held now. "
                + (row.IsPassive ? $"{row.PassiveProducer}: follows Make with no industry head. " : "")
                + "A bound set without its head waits until one is seated.", Kit.Faint);
            ImGui.Dummy(new Vector2(0, 4));
            WarehouseTabDisplay.DrawOne(id, place.Cargo, row, _uiState, ref _warehouseRefusal);
            Kit.EndCard();
        }

        private static void BoundLine(string label, long? value, bool seated, string head, Func<long, string> what)
        {
            var p = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            bool set = value != null;
            var tone = !set ? Kit.Faint : seated ? Kit.Accent : Kit.Warning;
            dl.AddCircleFilled(p + new Vector2(6, 10), 4, Kit.U32(tone));
            Kit.TextAt(p + new Vector2(20, 1), label, set ? Kit.Text : Kit.Muted);
            string number = set ? Units(value!.Value) : "not set";
            Kit.TextAt(p + new Vector2(140, 1), number, set ? Kit.Text : Kit.Faint);
            string sentence = !set ? "" : seated ? what(value!.Value) : $"Idle: no {head} is seated here.";
            Kit.TextFit(p + new Vector2(240, 3), sentence, MathF.Max(40, ImGui.GetContentRegionAvail().X - 240), seated ? Kit.Muted : Kit.Warning, Kit.SmallPx);
            ImGui.Dummy(new Vector2(ImGui.GetContentRegionAvail().X, 22));
        }

        // The rule being typed in the editor: make, buy below, sell above, recycle above (empty is unset).
        readonly string[] _ruleEdit = { "", "", "", "" };
        string? _ruleRefusal;
        bool _openRuleEditor;

        private void OpenRuleEditor(WarehouseStockRow row)
        {
            _ruleEdit[0] = row.Min?.ToString() ?? "";
            _ruleEdit[1] = row.MarketMin?.ToString() ?? "";
            _ruleEdit[2] = row.Max?.ToString() ?? "";
            _ruleEdit[3] = row.IndustryMax?.ToString() ?? "";
            _ruleRefusal = null;
            _openRuleEditor = true;
        }

        private void RuleEditorPopup(int colonyId, Good good)
        {
            const string popup = "##rule-editor";
            if (_openRuleEditor)
            {
                ImGui.OpenPopup(popup);
                _openRuleEditor = false;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14));
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 10f);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            if (ImGui.BeginPopup(popup))
            {
                bool recyclable = good.Row.IsRecyclable;
                Kit.Small($"{good.Name.ToUpperInvariant()}: STOCK RULE", Kit.Faint);
                Kit.Small("Leave a box empty for no bound.", Kit.Muted);
                RuleField("Make up to", 0, good.Row.IsPassive
                    ? $"{good.Row.PassiveProducer}: pauses at this and resumes below it (no industry head needed)"
                    : "Industry produces toward this (needs an industry head)");
                RuleField("Buy below", 1, "The market buys while stock is under this (needs a market head)");
                RuleField("Sell above", 2, "The market sells what is over this (needs a market head)");
                if (recyclable)
                    RuleField("Recycle above", 3, "Industry recycles what is over this (needs an industry head)");
                ImGui.Dummy(new Vector2(0, 2));
                if (Kit.Button("Save##rule-save", Kit.Tone.Primary))
                {
                    long?[] values = new long?[4];
                    _ruleRefusal = null;
                    for (int i = 0; i < 4; i++)
                    {
                        string typed = _ruleEdit[i].Trim();
                        if (typed.Length == 0) continue;
                        if (!long.TryParse(typed, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out long value) || value < 0)
                        {
                            _ruleRefusal = $"\"{typed}\" is not a whole number of units.";
                            break;
                        }
                        values[i] = value;
                    }
                    if (_ruleRefusal == null && values[1] > values[2])
                        _ruleRefusal = "Buy below cannot be over Sell above.";
                    if (_ruleRefusal == null && recyclable && values[0] > values[3])
                        _ruleRefusal = "Make up to cannot be over Recycle above.";
                    if (_ruleRefusal == null)
                    {
                        var bounds = new WarehouseBounds(MarketMin: values[1], IndustryMin: values[0], IndustryMax: recyclable ? values[3] : null, MarketMax: values[2]);
                        _notice.Watch(0, _uiState.GameClient?.SubmitCommandAsync(WarehouseRangeUi.Command(colonyId, good.CargoId, bounds)));
                        ImGui.CloseCurrentPopup();
                    }
                }
                ImGui.SameLine(0, 8);
                if (Kit.Button("Cancel##rule-cancel", Kit.Tone.Ghost))
                    ImGui.CloseCurrentPopup();
                if (_ruleRefusal != null)
                    Kit.Small(_ruleRefusal, Kit.Danger);
                ImGui.EndPopup();
            }
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }

        private void RuleField(string label, int index, string tip)
        {
            var p = ImGui.GetCursorScreenPos();
            Kit.TextAt(p + new Vector2(0, 5), label, Kit.Text);
            ImGui.SetCursorScreenPos(p + new Vector2(120, 0));
            ImGui.SetNextItemWidth(140f);
            ImGui.InputText("##rule-field-" + index, ref _ruleEdit[index], 20, ImGuiInputTextFlags.CharsDecimal);
            Kit.Tip(tip);
        }
    }
}
