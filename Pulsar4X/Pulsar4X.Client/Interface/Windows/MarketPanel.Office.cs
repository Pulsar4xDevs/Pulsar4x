using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public partial class MarketPanel
    {
        // ---- Offices page ------------------------------------------------------------------------------------------

        private void OfficePage(List<Office> offices, Office office, IClientGalaxy galaxy)
        {
            OfficeChips(offices, office, galaxy);
            OfficeCard(office, galaxy);
            if (office.Own)
                SupplyCard(office);
            else if (!office.Market.ExchangeOpen)
                Kit.Callout("market-not-mutual", Kit.Glyph.Warning, Kit.Warning, "Trade is not mutual",
                    $"You can see {office.Name}'s book, but {office.Owner} has not granted you trade, so you cannot buy here. Grant and ask for trade in Factions.",
                    null);
            ListingsCard(office);
        }

        /// <summary>The office switcher: yours first, then other factions'. One of yours with nobody running it needs you.</summary>
        private void OfficeChips(List<Office> offices, Office selected, IClientGalaxy galaxy)
        {
            bool manySystems = offices.Select(o => o.SystemId).Distinct().Count() > 1;
            var options = new List<PlaceOption>(offices.Count);
            foreach (var office in offices)
            {
                bool warn = office.Own && !office.HeadSeated;
                string? where = office.Own
                    ? PlaceSwitcher.Where(galaxy, office.SystemId, office.Entity, office.SystemName, manySystems)
                    : office.Owner;
                string note = office.Own
                    ? warn ? "Nobody runs it" : $"{office.Slots} of {office.Market.Capacity} listings"
                    : office.Market.ExchangeOpen ? $"{office.Slots} listings" : "Trade is not mutual";
                options.Add(new PlaceOption(office.Entity.Id, office.Name, office.Own ? "Your offices" : "Trading partners", where, 0,
                    warn ? Kit.Warning : null, note, Kit.Glyph.Coins));
            }
            if (PlaceSwitcher.Draw("market-office", options, selected.Entity.Id, out int chosen, "office", "offices", "market-office"))
            {
                if (chosen != _officeId)
                    _cargoId = null;
                _officeId = chosen;
            }
            ImGui.Dummy(new Vector2(0, 2));
        }

        /// <summary>The office: name, whose it is and where, its actions, and (yours) the market head and what they do.</summary>
        private void OfficeCard(Office office, IClientGalaxy galaxy)
        {
            int id = office.Entity.Id;
            if (!Kit.BeginCard("market-office-card"))
            {
                Kit.EndCard();
                return;
            }
            Kit.IconTile(Kit.Glyph.Coins, office.Own ? Kit.Accent : Kit.Teal, 40);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            Kit.Title(office.Name, Kit.TitlePx + 2);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Small(office.Own
                ? $"{office.Whose} in {office.SystemName} · {office.Slots} of {office.Market.Capacity} listings"
                : $"{office.Whose} in {office.SystemName} · {office.Slots} listings · " + (office.Market.ExchangeOpen ? "trade open" : "trade not mutual"));
            ImGui.EndGroup();

            float bw = Kit.Measure("Show on map", Kit.BodyPx).X + 26 + (office.Own ? Kit.Measure("Stock rules", Kit.BodyPx).X + Kit.BodyPx + 32 + 8 : 0);
            Kit.RightAlign(bw);
            if (Kit.Button($"Show on map##market-map-{id}", Kit.Tone.Ghost))
                Navigation.Focus(id, office.SystemId);
            if (office.Own)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Stock rules##market-stock-{id}", Kit.Tone.Secondary, Kit.Glyph.Box))
                    StockPanel.GetInstance().Open(id);
                Kit.Tip("This colony's Buy and Sell levels, set per good in Stock & Logistics. The market head lists what they ask for.");
            }

            if (office.Own && office.Colony is { } colony)
            {
                Kit.Rule(10);
                HeadRow(office, colony, galaxy);
            }
            Kit.EndCard();
        }

        /// <summary>The market head: portrait or an empty seat, Appoint / Replace / Dismiss, and what the head does here.</summary>
        private void HeadRow(Office office, ColonyView colony, IClientGalaxy galaxy)
        {
            int id = office.Entity.Id;
            bool seated = office.HeadSeated;
            if (seated)
            {
                PortraitRenderer.For(_uiState).Draw(PortraitIdentity.MarketHead(colony), 56f);
                HeadCardWindow.PortraitClick(id, colony.MarketHeadId, HeadSeat.MarketHead);
            }
            else
                Kit.Avatar("", Kit.Warning, 56, empty: true);
            ImGui.SameLine(0, 16);
            ImGui.BeginGroup();
            Kit.Title(seated ? colony.MarketHeadName ?? "Seated" : "Nobody runs this market", Kit.TitlePx, seated ? null : Kit.Warning);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            Kit.Small(seated
                ? "Market head · prices the listings, bids for what the stock rules want, lists what is over"
                : "Listings keep only the prices you type here, and the colony's Buy and Sell rules do nothing.");
            if (colony.MarketSeatRefusal is { } noSeat)
                Kit.Small(noSeat, Kit.Warning);
            string? cannotSeat = MarketSeatUi.CannotSeat(colony.MarketSeatRefusal, MarketSeatDisplay.AnyCandidate(galaxy));
            bool appoint = Kit.Button((seated ? "Replace" : "Appoint a head") + $"##market-seat-{id}", seated ? Kit.Tone.Secondary : Kit.Tone.Primary,
                Kit.Glyph.Person, enabled: cannotSeat == null);
            TutorialHighlight.Item("market-seat", id);
            Kit.Tip(cannotSeat ?? "Choose a free civilian for the seat.");
            if (appoint)
                MarketSeatDisplay.OpenChooser(id);
            if (seated)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Dismiss##market-unseat-{id}", Kit.Tone.Ghost, Kit.Glyph.Cross))
                    MarketSeatDisplay.Unseat(id, _uiState, ref _seatRefusal);
                Kit.Tip("Empty the seat. Auto-priced listings are then withdrawn.");
            }
            ImGui.EndGroup();
            MarketSeatDisplay.DrawRefusalLine(ref _seatRefusal);
        }

        static readonly (SupplyMode Mode, string Name, string What)[] SupplyModes =
        {
            (SupplyMode.Run, "Run markets", "Keep this office's book posted, and hand the same order to your other offices in reach."),
            (SupplyMode.Balance, "Balance", "As Run markets; and where one colony in reach is short of a good another has over, the one with more lists it for sale."),
            (SupplyMode.Stockpile, "Stockpile", "As Run markets; and raise this colony's Buy levels to draw in what the others have over. The raised levels stay."),
        };

        /// <summary>The standing supply order: three tiles, the running one outlined, each saying what it does.</summary>
        private void SupplyCard(Office office)
        {
            int id = office.Entity.Id;
            if (!Kit.BeginCard("market-supply-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            var goal = Supply(office);
            Kit.Label("Supply order", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            string span = office.Colony?.CommandSpan ?? "";
            Kit.Small(goal != null ? $"{goal.Name}: {goal.Status.ToLowerInvariant()}" + (span.Length > 0 ? $" · {span.ToLowerInvariant()}" : "")
                : "None: this office trades only what you list by hand." + (span.Length > 0 ? $" An order here {span.ToLowerInvariant()}." : ""),
                goal != null ? Kit.Muted : Kit.Faint);

            float avail = ImGui.GetContentRegionAvail().X;
            bool row = avail >= 600;
            float tw = row ? (avail - 20) / 3f : avail;
            for (int i = 0; i < SupplyModes.Length; i++)
            {
                var (mode, name, what) = SupplyModes[i];
                bool on = goal?.Name == name;
                if (i > 0 && row) ImGui.SameLine(0, 10);
                var size = new Vector2(tw, 92);
                bool clicked = Kit.BeginTile($"##supply-{id}-{name}", size, out var min, out bool hovered, selected: on, accent: on ? Kit.Accent : null);
                var dl = ImGui.GetWindowDrawList();
                Kit.TextAt(min + new Vector2(14, 12), name, on ? Kit.Accent : Kit.Text, Kit.BodyPx);
                if (on)
                {
                    string state = goal!.Status;
                    var sw = Kit.Measure(state, Kit.SmallPx).X;
                    Kit.TextAt(min + new Vector2(tw - 14 - sw, 13), state, Kit.Success, Kit.SmallPx);
                }
                // The description, wrapped by hand into the tile.
                float y = 36;
                foreach (var line in Wrap(what, tw - 28, Kit.SmallPx))
                {
                    if (y > size.Y - 16) break;
                    Kit.TextAt(min + new Vector2(14, y), line, Kit.Muted, Kit.SmallPx);
                    y += Kit.SmallPx + 3;
                }
                Kit.EndTile(min, size);
                Kit.Tip(on ? $"Running. Click to give the order again." : $"Give {office.Name} the {name} order. It replaces the colony's current order.");
                if (clicked)
                    _notice.Watch(0, _uiState.GameClient!.SubmitCommandAsync(new SupplyLocalCommand(id, mode)));
                _ = dl;
            }
            if (goal is { Message.Length: > 0 })
                Kit.Small(goal.Message, Kit.Faint);
            Kit.EndCard();
        }

        /// <summary>Words broken into lines no wider than <paramref name="width"/> at <paramref name="px"/>.</summary>
        static IEnumerable<string> Wrap(string text, float width, float px)
        {
            string line = "";
            foreach (var word in text.Split(' '))
            {
                string next = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Kit.Measure(next, px).X > width)
                {
                    yield return line;
                    line = word;
                }
                else
                    line = next;
            }
            if (line.Length > 0)
                yield return line;
        }

        // ---- Listings ----------------------------------------------------------------------------------------------

        /// <summary>The office's listings: search, then a table (good, bid, ask, stock, buying, selling); a row opens the good.</summary>
        private void ListingsCard(Office office)
        {
            if (!Kit.BeginCard("market-listings-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            var listed = office.Listed;
            var unlisted = office.Own
                ? office.Market.Addable.Where(c => listed.All(g => g.CargoId != c.CargoId)).OrderBy(c => c.Name, StringComparer.CurrentCulture).ToList()
                : new List<MarketGoodChoice>();

            Kit.Label(office.Own ? "Listings" : "Their book", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small(office.Own ? $"{listed.Count} of {office.Market.Capacity}" : $"{listed.Count}", Kit.Faint);
            float sw = MathF.Min(240, ImGui.GetContentRegionAvail().X * 0.4f);
            Kit.RightAlign(sw);
            ImGui.SetNextItemWidth(sw);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.InputTextWithHint("##market-search", office.Own ? "Search goods to list" : "Search goods", ref _search, 64);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);

            string search = _search.Trim();
            var shown = listed.Where(g => Matches(g.Name, search)).ToList();
            var shownUnlisted = search.Length > 0 ? unlisted.Where(c => Matches(c.Name, search)).ToList() : new List<MarketGoodChoice>();

            if (listed.Count == 0 && shownUnlisted.Count == 0)
            {
                ImGui.Dummy(new Vector2(0, 2));
                Kit.Empty("market-listings-empty", Kit.Glyph.Coins, office.Own ? "Nothing listed yet" : "Nothing in their book",
                    office.Own
                        ? (office.HeadSeated
                            ? "The market head lists what the colony's Buy and Sell rules ask for. Or search a good above and list it yourself."
                            : "Search a good above to list it yourself, or appoint a market head to list what the colony's stock rules ask for.")
                        : $"{office.Owner} lists nothing here right now.",
                    null, 110);
                Kit.EndCard();
                return;
            }
            if (shown.Count == 0 && shownUnlisted.Count == 0)
            {
                Kit.Small("Nothing matches. Clear the search.", Kit.Muted);
                Kit.EndCard();
                return;
            }

            ListingsTable(office, shown, shownUnlisted);
            if (unlisted.Count > 0 && search.Length == 0)
                Kit.Small($"{unlisted.Count} more goods can be listed here: search for one to list it.", Kit.Faint);
            int relocations = office.Market.Goods.Count(g => g.Relocation);
            if (relocations > 0)
            {
                if (Kit.Button($"{relocations} {(relocations == 1 ? "relocation" : "relocations")} of people##market-relocations", Kit.Tone.Ghost, Kit.Glyph.Person))
                    StockPanel.GetInstance().OpenHauls();
                Kit.Tip("People moving between colonies are listed apart from goods. See them under Hauls in Stock & Logistics.");
            }
            Kit.EndCard();
        }

        /// <summary>Blended goods whose grade rows are folded out in the listings.</summary>
        readonly HashSet<string> _gradesOpen = new(StringComparer.Ordinal);

        /// <summary>Dev autotest: fold out a blended good's grade rows (as a click on its lots chip would).</summary>
        internal void AutotestShowGrades(string cargoId) => _gradesOpen.Add(cargoId);

        private void ListingsTable(Office office, List<MarketGoodView> listed, List<MarketGoodChoice> unlisted)
        {
            const float rowH = 34f;
            bool wide = ImGui.GetContentRegionAvail().X >= 720;
            int columns = wide ? 7 : 5;
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 0));
            if (!ImGui.BeginTable("##market-listings", columns, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoBordersInBody))
            {
                ImGui.PopStyleVar();
                return;
            }
            ImGui.TableSetupColumn("Good", ImGuiTableColumnFlags.None, 0.28f);
            ImGui.TableSetupColumn("Bid", ImGuiTableColumnFlags.None, 0.13f);
            ImGui.TableSetupColumn("Ask", ImGuiTableColumnFlags.None, 0.13f);
            ImGui.TableSetupColumn("Stock", ImGuiTableColumnFlags.None, 0.13f);
            if (wide)
            {
                ImGui.TableSetupColumn("Buying", ImGuiTableColumnFlags.None, 0.13f);
                ImGui.TableSetupColumn("Selling", ImGuiTableColumnFlags.None, 0.13f);
            }
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 30);

            ImGui.TableNextRow(ImGuiTableRowFlags.None, 26);
            HeadCell("GOOD");
            HeadCell("BID", right: true, MarketTabUi.BidTooltip);
            HeadCell("ASK", right: true, MarketTabUi.AskTooltip);
            HeadCell("STOCK", right: true, "Held at the office's colony.");
            if (wide)
            {
                HeadCell("BUYING", right: true, "Units the office will still buy at its bid.");
                HeadCell("SELLING", right: true, "Units the office will still sell at its ask.");
            }
            HeadCell("");

            var blendedMarket = office.Entity.GetView<BlendedMarketView>();
            foreach (var good in listed)
            {
                var blended = BlendedMarketDisplay.IsBlended(good.CargoId) ? blendedMarket : null;
                bool clicked = RowStart(rowH, $"##lst-{office.Entity.Id}-{good.CargoId}");
                Kit.Tip(ListingText(good, office.Own) + ". Click for its prices, chart and listing.");
                ImGui.SameLine(0, 0);
                var p = ImGui.GetCursorScreenPos();
                float nameW = ImGui.GetContentRegionAvail().X - 8;
                if (blended != null)
                {
                    int lots = BlendedMarketDisplay.LotsOf(blended, good.CargoId).Count;
                    string label = lots == 1 ? "1 lot" : $"{lots} lots";
                    float chipW = Kit.Measure(label, Kit.SmallPx).X + 22;
                    nameW -= chipW + 6;
                    ImGui.SetCursorScreenPos(new Vector2(p.X + 8 + nameW + 6, p.Y + 4));
                    if (Kit.Chip($"{label}###grades-{good.CargoId}", _gradesOpen.Contains(good.CargoId)) && !_gradesOpen.Remove(good.CargoId))
                        _gradesOpen.Add(good.CargoId);
                    Kit.Tip($"{good.Name} on offer that this colony can buy, by grade. Click to fold the grades out or in.");
                }
                ImGui.SetCursorScreenPos(new Vector2(p.X + 8, p.Y + (rowH - Kit.BodyPx) * 0.5f - 1));
                GoodInspectorWindow.Link(good.CargoId, good.Name, office.Own ? office.Entity.Id : null, width: nameW);
                NumberCell(good.BuyQuantity > 0 ? Money(good.Bid) : "—",
                    good.BuyQuantity > 0 ? (good.BuyerCantPay ? Kit.Danger : Kit.Text) : Kit.Faint, rowH);
                NumberCell(good.SellQuantity > 0 ? Money(good.Ask) : "—", good.SellQuantity > 0 ? Kit.Text : Kit.Faint, rowH);
                NumberCell(Qty(good.Stock), good.Stock > 0 ? Kit.Muted : Kit.Faint, rowH);
                if (wide)
                {
                    NumberCell(good.BuyQuantity > 0 ? Qty(good.BuyQuantity) : "—", good.BuyQuantity > 0 ? Kit.Muted : Kit.Faint, rowH);
                    NumberCell(good.SellQuantity > 0 ? Qty(good.SellQuantity) : "—", good.SellQuantity > 0 ? Kit.Muted : Kit.Faint, rowH);
                }
                ChevronCell(rowH);
                if (clicked)
                    OpenGood(office, good.CargoId);
                if (blended != null && _gradesOpen.Contains(good.CargoId))
                    GradeRows(office, blended, good.CargoId, wide);
            }

            if (unlisted.Count > 0)
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.None, 30);
                ImGui.TableSetColumnIndex(0);
                var hp = ImGui.GetCursorScreenPos();
                Kit.TextAt(hp + new Vector2(0, 12), $"NOT LISTED · {unlisted.Count}", Kit.Faint, Kit.SmallPx);
                ImGui.Dummy(new Vector2(1, 30));
                foreach (var choice in unlisted)
                {
                    bool clicked = RowStart(rowH, $"##add-{office.Entity.Id}-{choice.CargoId}");
                    Kit.Tip("Not listed here. Click to list it.");
                    ImGui.SameLine(0, 0);
                    var p = ImGui.GetCursorScreenPos();
                    Kit.TextFit(new Vector2(p.X + 8, p.Y + (rowH - Kit.BodyPx) * 0.5f - 1), choice.Name, ImGui.GetContentRegionAvail().X - 8, Kit.Muted, Kit.BodyPx);
                    for (int c = 1; c < columns - 1; c++)
                        NumberCell(c == 1 ? "" : "", Kit.Faint, rowH);
                    ImGui.TableSetColumnIndex(columns - 1);
                    var cp = ImGui.GetCursorScreenPos();
                    Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.Plus, cp + new Vector2(12, rowH * 0.5f), 12, Kit.U32(Kit.Accent));
                    if (clicked)
                        OpenGood(office, choice.CargoId);
                }
            }
            ImGui.EndTable();
            ImGui.PopStyleVar();
        }

        /// <summary>The grades of a blended good under its listing: the lowest ask and the units on offer in each.</summary>
        void GradeRows(Office office, BlendedMarketView blended, string cargoId, bool wide)
        {
            const float rowH = 28f;
            foreach (var bucket in BlendedMarketDisplay.Buckets(blended, cargoId))
            {
                bool any = bucket.Lots > 0;
                bool clicked = RowStart(rowH, $"##grade-{cargoId}-{bucket.Grade}");
                Kit.Tip(any ? $"{Qty(bucket.Units)} units in {bucket.Lots} {(bucket.Lots == 1 ? "lot" : "lots")}: {BlendUi.TopShares(bucket.Mix)}. Click for the lots."
                    : $"No {bucket.Grade} lot on offer that this colony can buy.");
                ImGui.SameLine(0, 0);
                var p = ImGui.GetCursorScreenPos();
                Kit.TextFit(new Vector2(p.X + 24, p.Y + (rowH - Kit.SmallPx) * 0.5f - 1), bucket.Grade, ImGui.GetContentRegionAvail().X - 24, any ? Kit.Muted : Kit.Faint, Kit.SmallPx);
                NumberCell("", Kit.Faint, rowH);
                NumberCell(any ? Money(bucket.AskFrom) : "—", any ? Kit.Muted : Kit.Faint, rowH);
                NumberCell("", Kit.Faint, rowH);
                if (wide)
                {
                    NumberCell("", Kit.Faint, rowH);
                    NumberCell(any ? Qty(bucket.Units) : "—", any ? Kit.Muted : Kit.Faint, rowH);
                }
                ChevronCell(rowH);
                if (clicked)
                    OpenGood(office, cargoId);
            }
        }

        void OpenGood(Office office, string cargoId)
        {
            _officeId = office.Entity.Id;
            _cargoId = cargoId;
            _page = Page.Good;
            MarketTabDisplay.Select(office.Entity.Id, cargoId);
        }

        // ---- Table cells ---------------------------------------------------------------------------------------------

        /// <summary>A new row whose first cell is a selectable spanning every column; true when it was clicked.</summary>
        static bool RowStart(float rowH, string id)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowH);
            ImGui.TableSetColumnIndex(0);
            ImGui.PushStyleColor(ImGuiCol.Header, Kit.SurfaceHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, Kit.Line);
            bool clicked = ImGui.Selectable(id, false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap, new Vector2(0, rowH));
            ImGui.PopStyleColor(3);
            return clicked;
        }

        static void HeadCell(string text, bool right = false, string? tip = null)
        {
            ImGui.TableNextColumn();
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float tw = Kit.Measure(text, Kit.SmallPx).X;
            Kit.TextAt(new Vector2(right ? p.X + w - tw : p.X, p.Y + 6), text, Kit.Faint, Kit.SmallPx);
            ImGui.Dummy(new Vector2(MathF.Max(1, w), 24));
            if (tip != null)
                Kit.Tip(tip);
            if (ImGui.TableGetColumnIndex() == 0 || text.Length > 0)
            {
                var dl = ImGui.GetWindowDrawList();
                dl.AddLine(new Vector2(p.X - 8, p.Y + 25), new Vector2(p.X + w + 8, p.Y + 25), Kit.U32(Kit.Line), 1f);
            }
        }

        static void NumberCell(string text, Vector4 colour, float rowH)
        {
            ImGui.TableNextColumn();
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            float tw = Kit.Measure(text, Kit.BodyPx).X;
            Kit.TextAt(new Vector2(p.X + w - tw, p.Y + (rowH - Kit.BodyPx) * 0.5f - 1), text, colour, Kit.BodyPx);
        }

        static void ChevronCell(float rowH)
        {
            ImGui.TableNextColumn();
            var p = ImGui.GetCursorScreenPos();
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.ChevronRight, p + new Vector2(12, rowH * 0.5f), 10, Kit.U32(Kit.Faint));
        }

        // ---- By good page ------------------------------------------------------------------------------------------

        /// <summary>Every listed good across the offices you can see, each with its offices, cheapest ask first.</summary>
        private void ByGoodPage(List<Office> offices)
        {
            if (!Kit.BeginCard("market-bygood-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Every good, every office", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small("cheapest ask first; your offices marked", Kit.Faint);
            float sw = MathF.Min(240, ImGui.GetContentRegionAvail().X * 0.4f);
            Kit.RightAlign(sw);
            ImGui.SetNextItemWidth(sw);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.InputTextWithHint("##market-bygood-search", "Search goods or offices", ref _search, 64);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);

            string search = _search.Trim();
            var groups = offices.SelectMany(o => o.Listed.Select(g => (Office: o, Good: g)))
                .Where(x => Matches(x.Good.Name, search) || Matches(x.Office.Name, search))
                .GroupBy(x => x.Good.CargoId)
                .OrderBy(g => g.First().Good.Name, StringComparer.CurrentCulture)
                .ToList();
            if (groups.Count == 0)
            {
                Kit.Empty("market-bygood-empty", Kit.Glyph.Coins, search.Length > 0 ? "Nothing matches" : "Nothing is listed anywhere",
                    search.Length > 0 ? "Clear the search." : "No office you can see lists a good yet.", null, 110);
                Kit.EndCard();
                return;
            }

            // The card's visible area, already cut to the window and its scroll; the headings below clip to it.
            var cardDl = ImGui.GetWindowDrawList();
            var cardClipMin = cardDl.GetClipRectMin();
            var cardClipMax = cardDl.GetClipRectMax();
            if (BeginOfficeTable("##market-bygood", out bool wide))
            {
                foreach (var group in groups)
                {
                    var rows = group.OrderBy(x => x.Good.SellQuantity > 0 ? 0 : 1).ThenBy(x => x.Good.Ask).ToList();
                    var best = rows.FirstOrDefault(x => x.Good.SellQuantity > 0);
                    // The good's heading across the row, with the cheapest ask in words.
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, 32);
                    ImGui.TableSetColumnIndex(0);
                    var hp = ImGui.GetCursorScreenPos();
                    string heading = $"{rows[0].Good.Name.ToUpperInvariant()} · {rows.Count} {(rows.Count == 1 ? "OFFICE" : "OFFICES")}";
                    // The heading runs across the row, so draw it outside the first column's clip, but inside the card's
                    // (not the full screen, which drew headings scrolled out of view over the rest of the screen).
                    var dl = ImGui.GetWindowDrawList();
                    dl.PushClipRect(cardClipMin, cardClipMax);
                    Kit.TextAt(hp + new Vector2(0, 13), heading, Kit.Faint, Kit.SmallPx);
                    int sellers = rows.Count(x => x.Good.SellQuantity > 0);
                    int atBest = best.Good == null ? 0 : rows.Count(x => x.Good.SellQuantity > 0 && x.Good.Ask == best.Good.Ask);
                    // Where every seller asks the same, nothing is cheapest: say so in grey and mark no row.
                    bool same = sellers > 1 && atBest == sellers;
                    if (best.Good != null)
                        Kit.TextAt(hp + new Vector2(Kit.Measure(heading, Kit.SmallPx).X + 10, 13),
                            same ? $"all ask {Money(best.Good.Ask)}"
                                : $"cheapest {Money(best.Good.Ask)} at {best.Office.Name}" + (atBest > 1 ? $" and {atBest - 1} more" : ""),
                            same ? Kit.Muted : Kit.Success, Kit.SmallPx);
                    dl.PopClipRect();
                    ImGui.Dummy(new Vector2(1, 32));
                    foreach (var (office, good) in rows)
                        OfficeGoodRow(office, good, wide, !same && best.Good != null && good.SellQuantity > 0 && good.Ask == best.Good.Ask);
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
            Kit.EndCard();
        }
    }
}
