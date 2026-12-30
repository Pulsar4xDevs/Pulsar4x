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
        /// <summary>The listing being typed: seeded from the live listing until the player changes a field.</summary>
        sealed class ListingDraft
        {
            public string Key = "";
            public int Sell, Buy, Reserve;
            public double Ask, Bid;
            public bool Dirty;
        }

        /// <summary>A purchase from another faction's office being typed.</summary>
        sealed class BuyDraft
        {
            public string Key = "";
            public int Units = 1;
            public double Fee;
            public int Buyer;
        }

        readonly ListingDraft _draft = new();
        readonly BuyDraft _buy = new();
        double _removeArmedAt = -10;

        // ---- Good page ---------------------------------------------------------------------------------------------

        private void GoodPage(List<Office> offices, Office office, string cargoId, IClientGalaxy galaxy)
        {
            var good = office.Market.Goods.FirstOrDefault(g => g.CargoId == cargoId && !g.Relocation);
            string name = GoodName(office, cargoId);
            var system = galaxy.GetSystem(office.SystemId);
            DateTime now = system?.DateTime ?? DateTime.MinValue;
            var history = office.Entity.GetView<MarketHistoryView>();

            GoodHero(office, good, cargoId, name);
            GoodTiles(office, good, cargoId, history, now);

            // Blended goods (scrap, food, luxuries) open in the hybrid market: grade buckets and assayed lots.
            var blended = BlendedMarketDisplay.IsBlended(cargoId) ? office.Entity.GetView<BlendedMarketView>() : null;
            if (blended != null)
                BlendedMarketDisplay.DrawModeToggle(office.Entity.Id, cargoId);
            if (blended != null && !BlendedMarketDisplay.ShowsChart(office.Entity.Id, cargoId))
            {
                if (Kit.BeginCard("market-blend-card", padding: 14))
                {
                    Kit.PushInherited();
                    BlendedMarketDisplay.Draw(office.Entity, blended, good, cargoId, name, _uiState);
                    Kit.PopInherited();
                }
                Kit.EndCard();
            }
            else
            {
                if (Kit.BeginCard("market-chart-card", padding: 14))
                {
                    Kit.Label("Price history", Kit.Text, Kit.BodyPx + 1);
                    ImGui.SameLine(0, 10);
                    Kit.Small(history == null ? "this office's trades are not shared with you" : "daily candles of the trades here; a line where only quotes moved", Kit.Faint);
                    MarketTabDisplay.DrawChart(office.Entity, office.Market, history, now, cargoId, 240f);
                }
                Kit.EndCard();
            }

            if (office.Own)
                ListingCard(office, good, cargoId, name);
            else
                BuyCard(office, good, cargoId, name, system);
            ElsewhereCard(offices, office, cargoId, name);
        }

        private void GoodHero(Office office, MarketGoodView? good, string cargoId, string name)
        {
            int id = office.Entity.Id;
            Kit.IconTile(Kit.Glyph.Coins, office.Own ? Kit.Accent : Kit.Teal, 40);
            ImGui.SameLine(0, 14);
            ImGui.BeginGroup();
            GoodInspectorWindow.Link(cargoId, name, office.Own ? id : null, px: Kit.TitlePx + 2);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Small(good != null ? $"{(office.Own ? "Listed at" : "In the book at")} {office.Name} · {(office.Own ? "your market office" : office.Whose)}"
                : $"Not listed at {office.Name}");
            ImGui.EndGroup();

            float bw = Kit.Measure("Appraise", Kit.BodyPx).X + 26 + (office.Own ? Kit.Measure("Stock rule", Kit.BodyPx).X + Kit.BodyPx + 32 + 8 : 0);
            Kit.RightAlign(bw);
            if (Kit.Button($"Appraise##market-appraise-{id}", Kit.Tone.Ghost))
                MarketAppraisalDisplay.Open(id, cargoId, name, _uiState.GameClient, good?.Ask);
            Kit.Tip("What it costs to make, from its inputs at this market's prices.");
            if (office.Own)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button($"Stock rule##market-rule-{id}", Kit.Tone.Secondary, Kit.Glyph.Box))
                    StockPanel.GetInstance().OpenGood(id, cargoId);
                Kit.Tip("The colony's Buy and Sell levels for this good. The market head lists to keep the stock between them.");
            }
        }

        private void GoodTiles(Office office, MarketGoodView? good, string cargoId, MarketHistoryView? history, DateTime now)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;
            bool buying = good is { BuyQuantity: > 0 }, selling = good is { SellQuantity: > 0 };

            bool cantPay = buying && good!.BuyerCantPay;
            Kit.StatTile("good-bid", "Bid", buying ? Money(good!.Bid) : "—",
                cantPay ? "buyer can't pay (lacks funds)"
                    : buying ? $"buying up to {Qty(good!.BuyQuantity)}" : good == null ? "not listed" : "not buying",
                cantPay ? Kit.Danger : buying ? Kit.Warning : Kit.Faint, Kit.Glyph.Down, width);
            Kit.Tip(cantPay ? MarketTabUi.BidTooltip + "\n\n" + MarketTabUi.BuyerCantPayTooltip : MarketTabUi.BidTooltip);
            ImGui.SameLine(0, 10);
            Kit.StatTile("good-ask", "Ask", selling ? Money(good!.Ask) : "—",
                selling ? $"selling up to {Qty(good!.SellQuantity)}" : good == null ? "not listed" : "not selling",
                selling ? Kit.Success : Kit.Faint, Kit.Glyph.Up, width);
            Kit.Tip(MarketTabUi.AskTooltip);
            if (columns == 4) ImGui.SameLine(0, 10);
            Kit.StatTile("good-stock", "Stock", good != null ? Qty(good.Stock) : "—",
                good == null ? "not listed" : good.Reserve > 0 ? $"keeps {Qty(good.Reserve)} back, never sold" : "nothing held back",
                Kit.Accent, Kit.Glyph.Box, width);
            Kit.Tip("Held at the office's colony. The reserve is never sold, whatever the listing says.");
            ImGui.SameLine(0, 10);
            var last = MarketTabDisplay.LastTrade(history, cargoId);
            string? change = MarketTabDisplay.RangeChange(office.Entity.Id, history, cargoId, now, out bool down);
            Kit.StatTile("good-last", "Last trade", last is { } l ? Money(l) : "none",
                change ?? (last == null ? "no trade here yet" : "no change in the chart's range"),
                change == null ? Kit.Faint : down ? Kit.Danger : Kit.Success, Kit.Glyph.Timeline, width);
            Kit.Tip("The price of the last trade here, and how it moved over the chart's range.");
        }

        // ---- Listing editor ----------------------------------------------------------------------------------------

        /// <summary>The listing as a sentence with fields in it: "Sell up to [n] at [price] each", "Buy up to …", "Keep [n]".</summary>
        private void ListingCard(Office office, MarketGoodView? good, string cargoId, string name)
        {
            int id = office.Entity.Id;
            string key = id + ":" + cargoId;
            if (_draft.Key != key || !_draft.Dirty)
            {
                _draft.Key = key;
                _draft.Dirty = false;
                _draft.Sell = Clamp(good?.SellQuantity ?? 0);
                _draft.Buy = Clamp(good?.BuyQuantity ?? 0);
                _draft.Reserve = Clamp(good?.Reserve ?? 0);
                _draft.Ask = (double)(good?.Ask ?? 0);
                _draft.Bid = (double)(good?.Bid ?? 0);
            }

            if (!Kit.BeginCard("market-listing-card", good != null ? null : Kit.Accent, padding: 16))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Listing", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small(good != null ? ListingText(good, true) + "." : $"{name} is not listed here. Say what to sell or buy, then List it.",
                good != null ? Kit.Muted : Kit.Faint);
            if (!office.HeadSeated)
                Kit.Small("Nobody runs this market, so nothing reprices this listing: it keeps the prices typed here.", Kit.Warning);

            if (good == null && office.Slots >= office.Market.Capacity)
            {
                Kit.Small($"This office is full: {office.Slots} of {office.Market.Capacity} listings. Remove one to list {name}.", Kit.Warning);
                Kit.EndCard();
                return;
            }

            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 10));
            Kit.Rule(4);
            _draft.Dirty |= SentenceRow("sell", Kit.Success, "Sell up to", ref _draft.Sell, "at", ref _draft.Ask, "each", "0 sells nothing.");
            _draft.Dirty |= SentenceRow("buy", Kit.Warning, "Buy up to", ref _draft.Buy, "paying", ref _draft.Bid, "each", "0 buys nothing.");
            ImGui.AlignTextToFramePadding();
            Kit.Label("Keep", Kit.Accent);
            ImGui.SameLine(0, 8);
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt("##listing-reserve", ref _draft.Reserve, 0, 0)) { _draft.Reserve = Math.Max(0, _draft.Reserve); _draft.Dirty = true; }
            ImGui.SameLine(0, 8);
            ImGui.AlignTextToFramePadding();
            Kit.Label("back, never sold", Kit.Muted);
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
            Kit.Rule(4);

            // Actions.
            string commit = good != null ? "Update listing" : "List it";
            bool canCommit = good == null || _draft.Dirty;
            if (Kit.Button($"{commit}##listing-commit", Kit.Tone.Primary, good != null ? Kit.Glyph.Check : Kit.Glyph.Plus, enabled: canCommit))
            {
                _notice.Watch(0, _uiState.GameClient!.SubmitCommandAsync(new SetMarketListingCommand(
                    id, cargoId, _draft.Sell, (decimal)_draft.Ask, _draft.Buy, (decimal)_draft.Bid, _draft.Reserve)));
                _draft.Dirty = false;
            }
            Kit.Tip(good != null ? (canCommit ? "Post the changed listing." : "Change a figure first.") : $"List {name} here with these figures. It takes one of the office's slots.");
            if (_draft.Dirty)
            {
                ImGui.SameLine(0, 8);
                if (Kit.Button("Revert##listing-revert", Kit.Tone.Ghost))
                    _draft.Dirty = false;
                Kit.Tip("Put back the figures that are listed now.");
            }
            if (good != null)
            {
                double t = ImGui.GetTime();
                bool armed = t - _removeArmedAt < 4;
                string label = armed ? "Click again to remove" : "Remove listing";
                Kit.RightAlign(Kit.Measure(label, Kit.BodyPx).X + Kit.BodyPx + 32);
                if (Kit.Button($"{label}###listing-remove", armed ? Kit.Tone.Danger : Kit.Tone.Ghost, Kit.Glyph.Cross))
                {
                    if (armed)
                    {
                        _notice.Watch(0, _uiState.GameClient!.SubmitCommandAsync(new ClearMarketListingCommand(id, cargoId)));
                        _removeArmedAt = -10;
                    }
                    else
                        _removeArmedAt = t;
                }
                Kit.Tip("Take the good off this office's book and free its slot.");
            }
            Kit.EndCard();
        }

        /// <summary>"Sell up to [qty] at [price] each": true when a field changed.</summary>
        static bool SentenceRow(string id, Vector4 colour, string lead, ref int quantity, string middle, ref double price, string tail, string tip)
        {
            bool changed = false;
            ImGui.AlignTextToFramePadding();
            Kit.Label(lead, colour);
            ImGui.SameLine(0, 8);
            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt($"##listing-{id}-qty", ref quantity, 0, 0)) { quantity = Math.Max(0, quantity); changed = true; }
            Kit.Tip(tip);
            ImGui.SameLine(0, 8);
            ImGui.AlignTextToFramePadding();
            Kit.Label(middle, Kit.Muted);
            ImGui.SameLine(0, 8);
            ImGui.SetNextItemWidth(100);
            if (ImGui.InputDouble($"##listing-{id}-price", ref price, 0, 0, "%.2f")) { price = Math.Max(0, price); changed = true; }
            ImGui.SameLine(0, 8);
            ImGui.AlignTextToFramePadding();
            Kit.Label(tail, Kit.Muted);
            return changed;
        }

        static int Clamp(long value) => value < 0 ? 0 : value > int.MaxValue ? int.MaxValue : (int)value;

        // ---- Buy at another faction's office -------------------------------------------------------------------

        private void BuyCard(Office office, MarketGoodView? good, string cargoId, string name, IClientSystem? system)
        {
            if (!Kit.BeginCard("market-buy-card", padding: 16))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Buy", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            if (good is not { SellQuantity: > 0 })
            {
                Kit.Small($"{office.Owner} is not selling {name} here.", Kit.Faint);
                Kit.EndCard();
                return;
            }
            Kit.Small($"{office.Owner} sells up to {Qty(good.SellQuantity)} at {Money(good.Ask)} each.", Kit.Muted);
            if (!office.Market.ExchangeOpen)
            {
                Kit.Small($"Trade is not mutual: {office.Owner} has not granted you trade, so you cannot buy here.", Kit.Warning);
                Kit.EndCard();
                return;
            }
            var buyers = system?.Entities.Where(e => e.Relation == OwnerRelation.Owned && e.Kind == BodyKind.Colony && e.GetView<MarketView>() != null).ToList()
                ?? new List<EntitySnapshot>();
            if (buyers.Count == 0)
            {
                Kit.Small($"None of your colonies in {office.SystemName} has a market office to receive it. Build a Colony Admin with Logistic Capacity at one.", Kit.Warning);
                Kit.EndCard();
                return;
            }

            string key = office.Entity.Id + ":" + cargoId;
            if (_buy.Key != key)
            {
                _buy.Key = key;
                _buy.Units = (int)Math.Min(good.SellQuantity, 100);
                _buy.Fee = 0;
            }
            _buy.Buyer = Math.Clamp(_buy.Buyer, 0, buyers.Count - 1);
            var buyer = buyers[_buy.Buyer];
            bool here = MarketBarsDisplay.DeliversHere(office.Market, buyer.Id);

            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10, 5));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleColor(ImGuiCol.PopupBg, Kit.Surface);
            Kit.Rule(4);
            ImGui.AlignTextToFramePadding();
            Kit.Label("Buy", Kit.Text);
            ImGui.SameLine(0, 8);
            ImGui.SetNextItemWidth(110);
            if (ImGui.InputInt("##buy-units", ref _buy.Units, 0, 0))
                _buy.Units = (int)Math.Clamp(_buy.Units, 1, good.SellQuantity);
            ImGui.SameLine(0, 8);
            ImGui.AlignTextToFramePadding();
            Kit.Label("for", Kit.Muted);
            ImGui.SameLine(0, 8);
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("##buy-to", buyer.GetView<NameView>()?.Name ?? "Colony"))
            {
                for (int i = 0; i < buyers.Count; i++)
                {
                    if (ImGui.Selectable((buyers[i].GetView<NameView>()?.Name ?? "Colony") + "###buyer-" + buyers[i].Id, i == _buy.Buyer))
                        _buy.Buyer = i;
                }
                ImGui.EndCombo();
            }
            if (!here)
            {
                ImGui.SameLine(0, 8);
                ImGui.AlignTextToFramePadding();
                Kit.Label("paying a ship", Kit.Muted);
                ImGui.SameLine(0, 8);
                ImGui.SetNextItemWidth(100);
                if (ImGui.InputDouble("##buy-fee", ref _buy.Fee, 0, 0, "%.2f"))
                    _buy.Fee = Math.Max(0, _buy.Fee);
                Kit.Tip("The freight fee: paid to whichever ship claims the haul and carries it.");
                ImGui.SameLine(0, 8);
                ImGui.AlignTextToFramePadding();
                Kit.Label("to carry it", Kit.Muted);
            }
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);

            decimal goods = good.Ask * _buy.Units, fee = here ? 0 : (decimal)_buy.Fee;
            Kit.Small(here
                ? $"Costs {Money(goods)}. The office shares the body with {buyer.GetView<NameView>()?.Name}, so it is delivered at once, with no haul."
                : $"Costs {Money(goods)} for the goods and {Money(fee)} freight, {Money(goods + fee)} in all. A haul is posted for a ship to claim.",
                Kit.Muted);
            string label = MarketBarsDisplay.BuyActionLabel(here);
            if (Kit.Button($"{label}##buy-commit", Kit.Tone.Primary, here ? Kit.Glyph.Check : Kit.Glyph.Rocket))
                _notice.Watch(0, _uiState.GameClient!.SubmitCommandAsync(new SealShipmentCommand(
                    buyer.Id, office.Entity.Id, new[] { new SealLine(cargoId, _buy.Units) }, fee)));
            Kit.EndCard();
        }

        // ---- The good at other offices -----------------------------------------------------------------------------

        private void ElsewhereCard(List<Office> offices, Office office, string cargoId, string name)
        {
            var rows = offices.Where(o => o.Entity.Id != office.Entity.Id)
                .Select(o => (Office: o, Good: o.Listed.FirstOrDefault(g => g.CargoId == cargoId)))
                .Where(x => x.Good != null)
                .Select(x => (x.Office, Good: x.Good!))
                .OrderBy(x => x.Good.SellQuantity > 0 ? 0 : 1).ThenBy(x => x.Good.Ask).ToList();
            if (rows.Count == 0)
            {
                Kit.Small($"No other office you can see lists {name}.", Kit.Faint);
                return;
            }
            if (!Kit.BeginCard("market-elsewhere-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label($"{name} at other offices", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small("cheapest ask first", Kit.Faint);
            var best = rows.FirstOrDefault(x => x.Good.SellQuantity > 0);
            bool same = best.Good != null && rows.Count(x => x.Good.SellQuantity > 0) > 1
                && rows.Where(x => x.Good.SellQuantity > 0).All(x => x.Good.Ask == best.Good.Ask);
            if (BeginOfficeTable("##market-elsewhere", out bool wide))
            {
                foreach (var (o, g) in rows)
                    OfficeGoodRow(o, g, wide, !same && best.Good != null && g.SellQuantity > 0 && g.Ask == best.Good.Ask);
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
            Kit.EndCard();
        }

        /// <summary>The office table's columns and heads (office, bid, ask, stock, selling when wide). Pops CellPadding after EndTable.</summary>
        static bool BeginOfficeTable(string id, out bool wide)
        {
            wide = ImGui.GetContentRegionAvail().X >= 720;
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 0));
            if (!ImGui.BeginTable(id, wide ? 6 : 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoBordersInBody))
                return false;
            ImGui.TableSetupColumn("Office", ImGuiTableColumnFlags.None, 0.32f);
            ImGui.TableSetupColumn("Bid", ImGuiTableColumnFlags.None, 0.14f);
            ImGui.TableSetupColumn("Ask", ImGuiTableColumnFlags.None, 0.14f);
            ImGui.TableSetupColumn("Stock", ImGuiTableColumnFlags.None, 0.14f);
            if (wide)
                ImGui.TableSetupColumn("Selling", ImGuiTableColumnFlags.None, 0.14f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 30);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, 26);
            HeadCell("OFFICE");
            HeadCell("BID", right: true, MarketTabUi.BidTooltip);
            HeadCell("ASK", right: true, MarketTabUi.AskTooltip);
            HeadCell("STOCK", right: true);
            if (wide) HeadCell("SELLING", right: true);
            HeadCell("");
            return true;
        }

        /// <summary>One office's listing of a good: office (marked when yours), bid, ask (green when cheapest), stock, selling.</summary>
        void OfficeGoodRow(Office office, MarketGoodView good, bool wide, bool cheapest)
        {
            const float rowH = 32f;
            bool clicked = RowStart(rowH, $"##og-{office.Entity.Id}-{good.CargoId}");
            Kit.Tip($"{OfficeLabel(office)}: {ListingText(good, office.Own)}. Click for the good's page there.");
            ImGui.SameLine(0, 0);
            var p = ImGui.GetCursorScreenPos();
            float y = p.Y + (rowH - Kit.BodyPx) * 0.5f - 1;
            Kit.DrawGlyph(ImGui.GetWindowDrawList(), Kit.Glyph.Coins, new Vector2(p.X + 16, p.Y + rowH * 0.5f), 12, Kit.U32(office.Own ? Kit.Accent : Kit.Teal));
            float nameW = ImGui.GetContentRegionAvail().X - 90;
            Kit.TextFit(new Vector2(p.X + 30, y), office.Name, nameW, Kit.Text, Kit.BodyPx);
            if (office.Own)
            {
                float nw = MathF.Min(Kit.Measure(office.Name, Kit.BodyPx).X, nameW);
                Kit.TextAt(new Vector2(p.X + 38 + nw, y + 1), "yours", Kit.Accent, Kit.SmallPx);
            }
            NumberCell(good.BuyQuantity > 0 ? Money(good.Bid) : "—",
                good.BuyQuantity > 0 ? (good.BuyerCantPay ? Kit.Danger : Kit.Text) : Kit.Faint, rowH);
            NumberCell(good.SellQuantity > 0 ? Money(good.Ask) : "—", cheapest ? Kit.Success : good.SellQuantity > 0 ? Kit.Text : Kit.Faint, rowH);
            NumberCell(Qty(good.Stock), Kit.Muted, rowH);
            if (wide)
                NumberCell(good.SellQuantity > 0 ? Qty(good.SellQuantity) : "—", good.SellQuantity > 0 ? Kit.Muted : Kit.Faint, rowH);
            ChevronCell(rowH);
            if (clicked)
                OpenGood(office, good.CargoId);
        }

        /// <summary>"Earth HQ (yours)", "Mars Base (Euro Consortium)", or just the name when it is the owner's name.</summary>
        static string OfficeLabel(Office office)
            => office.Own ? $"{office.Name} (yours)" : office.Name == office.Owner ? office.Name : $"{office.Name} ({office.Owner})";
    }
}
