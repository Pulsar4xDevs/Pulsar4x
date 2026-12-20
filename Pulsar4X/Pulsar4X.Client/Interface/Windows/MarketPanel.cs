using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Market function: every listing at every market office the faction can see, in one table grouped by office (or by
    /// good across offices), with the selected office's market (head, price intel, chart and listing editor) beside it.
    /// </summary>
    public class MarketPanel : UniquePulsarGuiWindow<MarketPanel>
    {
        internal const string Title = "Market";

        sealed record Office(string SystemId, string SystemName, EntitySnapshot Entity, MarketView Market)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool Own => Entity.Relation == OwnerRelation.Owned;
        }

        int? _officeId;
        string _filter = "";
        bool _byGood;
        string? _seatRefusal;

        private MarketPanel() { }

        internal static MarketPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<MarketPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new MarketPanel());
        }

        /// <summary>Open on an office, and on one good there when given.</summary>
        internal void Open(int? officeId, string? cargoId = null)
        {
            if (officeId is { } id)
            {
                _officeId = id;
                if (cargoId != null)
                    MarketTabDisplay.Select(id, cargoId);
            }
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;

                var offices = Offices(galaxy);
                if (offices.Count == 0)
                {
                    ImGui.TextWrapped("No market office in sight. A colony's market head lists its goods; other factions' offices show here when they trade with you.");
                    return;
                }
                var selected = offices.FirstOrDefault(o => o.Entity.Id == _officeId) ?? offices.FirstOrDefault(o => o.Own) ?? offices[0];
                _officeId = selected.Entity.Id;

                ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X * 0.4f));
                ImGui.InputTextWithHint("##market-filter", "Filter goods or offices", ref _filter, 64);
                ImGui.SameLine();
                if (ImGui.RadioButton("By office", !_byGood)) _byGood = false;
                ImGui.SameLine();
                if (ImGui.RadioButton("By good", _byGood)) _byGood = true;

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1000f;
                var tableSize = sideBySide ? new Vector2(avail.X * 0.45f, avail.Y) : new Vector2(avail.X, avail.Y * 0.4f);
                if (ImGui.BeginChild("##market-table", tableSize))
                {
                    if (_byGood)
                        DisplayByGood(offices);
                    else
                        DisplayByOffice(offices);
                }
                ImGui.EndChild();
                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##market-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                    DisplayOffice(selected, galaxy);
                ImGui.EndChild();

                // The seat chooser and the appraisal are top-level windows drawn from inside this one.
                MarketSeatDisplay.DrawChooser(galaxy, _uiState, ref _seatRefusal);
                MarketAppraisalDisplay.DrawWindow();
            }
        }

        private static List<Office> Offices(IClientGalaxy galaxy)
        {
            var list = new List<Office>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Kind != BodyKind.Colony) continue;
                    if (e.GetView<MarketView>() is not { } market) continue;
                    list.Add(new Office(summary.SystemId, summary.Name, e, market));
                }
            }
            list.Sort((a, b) =>
            {
                int byOwner = (!a.Own).CompareTo(!b.Own);
                if (byOwner != 0) return byOwner;
                int bySystem = string.Compare(a.SystemName, b.SystemName, StringComparison.CurrentCulture);
                return bySystem != 0 ? bySystem : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            return list;
        }

        private static IEnumerable<MarketGoodView> Listed(Office office) => office.Market.Goods.Where(g => !g.Relocation);

        private static bool Matches(string text, string filter)
            => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        private static bool BeginGoodsTable(string id, string first)
        {
            bool wide = ImGui.GetContentRegionAvail().X >= 620f;
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable(id, wide ? 7 : 4, flags))
                return false;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn(first, ImGuiTableColumnFlags.NoHide, 0.3f);
            ImGui.TableSetupColumn("Bid", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("Ask", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("Stock", ImGuiTableColumnFlags.None, 0.12f);
            if (wide)
            {
                ImGui.TableSetupColumn("Reserve", ImGuiTableColumnFlags.None, 0.11f);
                ImGui.TableSetupColumn("Buying", ImGuiTableColumnFlags.None, 0.11f);
                ImGui.TableSetupColumn("Selling", ImGuiTableColumnFlags.None, 0.11f);
            }
            ImGui.TableHeadersRow();
            return true;
        }

        private static void GoodCells(MarketGoodView good)
        {
            bool wide = ImGui.TableGetColumnCount() > 4;
            ImGui.TableNextColumn();
            if (good.BuyQuantity > 0) ImGui.TextUnformatted(Stringify.Money(good.Bid, 2, System.Globalization.CultureInfo.CurrentCulture));
            ImGui.TableNextColumn();
            if (good.SellQuantity > 0) ImGui.TextUnformatted(Stringify.Money(good.Ask, 2, System.Globalization.CultureInfo.CurrentCulture));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Stringify.Quantity(good.Stock));
            if (!wide) return;
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Stringify.Quantity(good.Reserve));
            ImGui.TableNextColumn();
            if (good.BuyQuantity > 0) ImGui.TextUnformatted(Stringify.Quantity(good.BuyQuantity));
            ImGui.TableNextColumn();
            if (good.SellQuantity > 0) ImGui.TextUnformatted(Stringify.Quantity(good.SellQuantity));
        }

        private void DisplayByOffice(List<Office> offices)
        {
            if (!BeginGoodsTable("##market-offices", "Office / good"))
                return;
            string filter = _filter.Trim();
            bool foreignStarted = false;
            foreach (var office in offices)
            {
                var goods = Listed(office).Where(g => Matches(g.Name, filter) || Matches(office.Name, filter)).OrderBy(g => g.Name).ToList();
                if (filter.Length > 0 && goods.Count == 0) continue;
                if (!office.Own && !foreignStarted)
                {
                    foreignStarted = true;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.SeparatorText("Other factions");
                }

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var flags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick;
                if (office.Entity.Id == _officeId)
                    flags |= ImGuiTreeNodeFlags.Selected;
                if (filter.Length > 0)
                    ImGui.SetNextItemOpen(true);
                else
                    ImGui.SetNextItemOpen(office.Own, ImGuiCond.Once);
                string label = office.Own
                    ? $"{office.Name}  ({goods.Count} / {office.Market.Capacity})"
                    : $"{office.Name}  ({goods.Count})";
                bool open = ImGui.TreeNodeEx($"{label}###mkt-office-{office.Entity.Id}", flags);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("market-office", office.Entity.Id);
                if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                    _officeId = office.Entity.Id;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(office.Own ? "Your office: listings used / capacity" : "Another faction's office");
                if (!open) continue;
                foreach (var good in goods)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TreeNodeEx($"{good.Name}###mkt-{office.Entity.Id}-{good.CargoId}",
                        ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth);
                    if (ImGui.IsItemClicked())
                    {
                        _officeId = office.Entity.Id;
                        MarketTabDisplay.Select(office.Entity.Id, good.CargoId);
                    }
                    GoodCells(good);
                }
                ImGui.TreePop();
            }
            ImGui.EndTable();
        }

        private void DisplayByGood(List<Office> offices)
        {
            if (!BeginGoodsTable("##market-goods", "Good / office"))
                return;
            string filter = _filter.Trim();
            var byGood = offices
                .SelectMany(o => Listed(o).Select(g => (Office: o, Good: g)))
                .Where(x => Matches(x.Good.Name, filter) || Matches(x.Office.Name, filter))
                .GroupBy(x => x.Good.Name)
                .OrderBy(g => g.Key, StringComparer.CurrentCulture);
            foreach (var group in byGood)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (filter.Length > 0)
                    ImGui.SetNextItemOpen(true);
                bool open = ImGui.TreeNodeEx($"{group.Key}  ({group.Count()})###mkt-good-{group.Key}", ImGuiTreeNodeFlags.SpanAllColumns);
                if (!open) continue;
                foreach (var (office, good) in group.OrderBy(x => x.Good.Ask))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
                    ImGui.TreeNodeEx($"{office.Name}{(office.Own ? "" : " (other)")}###mkt-g-{office.Entity.Id}-{good.CargoId}", flags);
                    if (ImGui.IsItemClicked())
                    {
                        _officeId = office.Entity.Id;
                        MarketTabDisplay.Select(office.Entity.Id, good.CargoId);
                    }
                    GoodCells(good);
                }
                ImGui.TreePop();
            }
            ImGui.EndTable();
        }

        /// <summary>The office's market as the colony window shows it: head, price intel, listings with chart and editor, intel, and buy and ship for another faction's office.</summary>
        private void DisplayOffice(Office office, IClientGalaxy galaxy)
        {
            var system = galaxy.GetSystem(office.SystemId);
            if (system == null) return;
            var colony = office.Entity;
            DisplayHelpers.Header(office.Own ? office.Name : $"{office.Name} (another faction's office)");

            int relocations = office.Market.Goods.Count(g => g.Relocation);
            int hauls = colony.GetView<IntelBookView>()?.Rows.Count(r => r.Kind == IntelKind.Haul) ?? 0;
            if (relocations + hauls > 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Relocations and hauls ({relocations + hauls})##mkt-shipping"))
                    StockPanel.GetInstance().OpenHauls();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Open them in Stock & Logistics");
            }

            float bottomReserve = 0f;
            if (!office.Own)
                bottomReserve = MarketBarsDisplay.BottomReserve(office.Market, system);
            if (colony.GetView<ColonyView>() is { } colonyView)
                MarketSeatDisplay.DrawMarket(colony.Id, colonyView, galaxy, _uiState, ref _seatRefusal);
            if (office.Own)
            {
                PriceIntelDisplay.Draw(colony.Id, _uiState.GameClient, DateDisplay.FormatDateTime(system.DateTime));
                ProfitHintsDisplay.Draw(colony.Id, _uiState.GameClient, DateDisplay.FormatDateTime(system.DateTime));
            }
            MarketTabDisplay.Display(colony, office.Market, colony.GetView<MarketHistoryView>(), colony.GetView<IntelBookView>(),
                system.SystemId, system.DateTime, _uiState, false, bottomReserve);
            if (!office.Own)
                MarketBarsDisplay.DisplayBuyAndShip(colony, office.Market, system, _uiState);
        }
    }
}
