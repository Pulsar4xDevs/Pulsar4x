using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public partial class MarketPanel
    {
        /// <summary>The game date each colony's price intel and profit hints were read at.</summary>
        readonly Dictionary<int, string> _intelReadAt = new(), _hintsReadAt = new();

        // ---- Intel page --------------------------------------------------------------------------------------------

        /// <summary>
        /// What the market head reads for an office of yours (price intel, profit hints, both read once and on Refresh, never
        /// polled), and the office's intel book: survey results listed for sale, yours or another faction's.
        /// </summary>
        private void IntelPage(List<Office> offices, Office office, IClientGalaxy galaxy)
        {
            OfficeChips(offices, office, galaxy);
            var system = galaxy.GetSystem(office.SystemId);
            string nowText = system != null ? DateDisplay.FormatDateTime(system.DateTime) : "";
            if (office.Own)
            {
                PriceIntelCard(office, nowText);
                ProfitHintsCard(office, nowText);
            }
            else
                Kit.Small($"Price intel and profit hints are read by your own market heads: pick one of your offices. {office.Name}'s intel book is below.", Kit.Faint);
            IntelBookCard(office, system);
        }

        /// <summary>A card's heading with the date it was read and a Refresh button on the right; true when Refresh was clicked.</summary>
        static bool ReadHeading(string id, string title, string what, string? readAt)
        {
            Kit.Label(title, Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small(what, Kit.Faint);
            string read = readAt != null ? $"read {readAt}" : "";
            Kit.RightAlign(Kit.Measure(read, Kit.SmallPx).X + 12 + Kit.Measure("Refresh", Kit.BodyPx).X + 26);
            if (read.Length > 0)
            {
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6);
                Kit.Small(read, Kit.Faint);
                ImGui.SameLine(0, 12);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
            }
            bool refresh = Kit.Button($"Refresh##{id}", Kit.Tone.Ghost);
            Kit.Tip("Read it again now. It is not kept up to date by itself.");
            return refresh;
        }

        private void PriceIntelCard(Office office, string nowText)
        {
            int id = office.Entity.Id;
            var client = _uiState.GameClient;
            if (!Kit.BeginCard("market-intel-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            var view = client == null ? null : PriceIntelDisplay.Cache.Peek(client, id);
            if (client != null && view == null)
            {
                view = PriceIntelDisplay.Cache.Get(client, id, client.GetPriceIntel);
                _intelReadAt[id] = nowText;
            }
            if (ReadHeading($"intel-refresh-{id}", "Price intel", "offices on this body that pay more than you ask, or sell below your bid",
                    _intelReadAt.GetValueOrDefault(id)) && client != null)
            {
                view = PriceIntelDisplay.Cache.Refresh(client, id, client.GetPriceIntel);
                _intelReadAt[id] = nowText;
            }
            if (PriceIntelUi.StateOf(view) != PriceIntelState.Ready)
            {
                Kit.Small(PriceIntelUi.Message(view), PriceIntelUi.StateOf(view) == PriceIntelState.Locked ? Kit.Warning : Kit.Muted);
                Kit.EndCard();
                return;
            }
            foreach (var good in PriceIntelUi.SortGoods(view!.Goods))
            {
                Kit.Rule(4);
                Kit.Label(PriceIntelUi.Text(good.Name).Length > 0 ? good.Name! : PriceIntelUi.Text(good.CargoId), Kit.Text);
                ImGui.SameLine(0, 10);
                string ours = $"our ask {PriceIntelUi.Money(good.OurAsk)} · our bid {PriceIntelUi.Money(good.OurBid)}";
                if (PriceIntelUi.BestSpread(good) is decimal spread)
                    ours += $" · best {PriceIntelUi.SpreadText(spread)}";
                Kit.Small(ours, Kit.Faint);
                QuoteRows($"bids-{PriceIntelUi.IdOf(good)}", "Pays more than our ask", Kit.Success, PriceIntelUi.SortBids(good.HigherBids));
                QuoteRows($"asks-{PriceIntelUi.IdOf(good)}", "Sells below our bid", Kit.Warning, PriceIntelUi.SortAsks(good.LowerAsks));
            }
            Kit.EndCard();
        }

        static void QuoteRows(string id, string title, Vector4 colour, IReadOnlyList<PriceIntelQuote> quotes)
        {
            if (quotes.Count == 0)
                return;
            Kit.Small(title.ToUpperInvariant(), colour);
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 3));
            if (ImGui.BeginTable("##pi-" + id, 5, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX))
            {
                foreach (var quote in quotes)
                {
                    var row = PriceIntelUi.Row(quote);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); Kit.Label(row.Colony, Kit.Text);
                    ImGui.TableNextColumn(); Kit.Label(row.Faction, Kit.Muted);
                    ImGui.TableNextColumn(); Kit.Label(row.Price, Kit.Text);
                    ImGui.TableNextColumn(); Kit.Label(row.Quantity, Kit.Muted);
                    ImGui.TableNextColumn(); Kit.Label(row.Spread, colour);
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar();
        }

        private void ProfitHintsCard(Office office, string nowText)
        {
            int id = office.Entity.Id;
            var client = _uiState.GameClient;
            if (!Kit.BeginCard("market-hints-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            var view = client == null ? null : ProfitHintsDisplay.Cache.Peek(client, id);
            if (client != null && view == null)
            {
                view = ProfitHintsDisplay.Cache.Get(client, id, client.GetProfitHints);
                _hintsReadAt[id] = nowText;
            }
            if (ReadHeading($"hints-refresh-{id}", "Profit hints", "what this colony can make now that sells above its cost here",
                    _hintsReadAt.GetValueOrDefault(id)) && client != null)
            {
                view = ProfitHintsDisplay.Cache.Refresh(client, id, client.GetProfitHints);
                _hintsReadAt[id] = nowText;
            }
            if (ProfitHintsUi.StateOf(view) != PriceIntelState.Ready)
                Kit.Small(ProfitHintsUi.Message(view), ProfitHintsUi.StateOf(view) == PriceIntelState.Locked ? Kit.Warning : Kit.Muted);
            else
            {
                ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 4));
                if (ImGui.BeginTable("##profit-hints-" + id, 7, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.PadOuterX))
                {
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, 26);
                    HeadCell("GOOD");
                    HeadCell("SELLS AT", right: true);
                    HeadCell("COST", right: true);
                    HeadCell("MARGIN", right: true);
                    HeadCell("DEMAND", right: true);
                    HeadCell("EST. PROFIT", right: true);
                    HeadCell("BUYER");
                    foreach (var hint in ProfitHintsUi.Sort(view!.Hints))
                    {
                        var row = ProfitHintsUi.Row(hint);
                        ImGui.TableNextRow(ImGuiTableRowFlags.None, 28);
                        ImGui.TableNextColumn(); GoodInspectorWindow.Link(hint.CargoId, row.Name, id);
                        NumberCell(row.SellPrice, Kit.Text, 22);
                        NumberCell(row.UnitCost, Kit.Muted, 22);
                        NumberCell($"{row.Margin} ({row.MarginPercent})", Kit.Success, 22);
                        NumberCell(row.Demand, Kit.Muted, 22);
                        NumberCell(row.Profit, Kit.Success, 22);
                        ImGui.TableNextColumn(); Kit.Label(row.Buyer, Kit.Muted);
                    }
                    ImGui.EndTable();
                }
                ImGui.PopStyleVar();
            }
            if (ProfitHintsUi.SkippedLine(view) is { Length: > 0 } skipped)
                Kit.Small(skipped, Kit.Faint);
            Kit.EndCard();
        }

        private void IntelBookCard(Office office, IClientSystem? system)
        {
            var book = office.Entity.GetView<IntelBookView>();
            if (!Kit.BeginCard("market-book-card", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            int listed = book?.Rows.Count(r => r.Kind != IntelKind.Haul) ?? 0;
            Kit.Label("Intel book", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            Kit.Small(office.Own ? $"{listed} listed · survey results this office sells to others" : $"{listed} listed · survey results {office.Owner} sells here",
                Kit.Faint);
            if (book == null)
            {
                Kit.Small(office.Own ? "This office keeps no intel book." : $"{office.Owner} does not share this office's intel book with you.", Kit.Muted);
                Kit.EndCard();
                return;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, Vector4.Zero);
            IntelDisplay.Display(office.Entity, book, office.SystemId, _uiState, header: false);
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar(2);
            Kit.EndCard();
        }
    }
}
