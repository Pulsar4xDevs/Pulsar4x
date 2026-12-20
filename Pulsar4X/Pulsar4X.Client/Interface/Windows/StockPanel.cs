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
    /// The Stock &amp; Logistics function: what every colony and ship of the faction holds, in one table grouped by system and
    /// location, with each good's stock rule as numbers; the selected location's warehouse rules, installations and cargo
    /// (or one good's rule) beside it. Hauls: the relocations and hauls of every market office the faction can see.
    /// </summary>
    public class StockPanel : UniquePulsarGuiWindow<StockPanel>
    {
        internal const string Title = "Stock & Logistics";

        sealed record Location(string SystemId, string SystemName, EntitySnapshot Entity, CargoStorageView Cargo)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool IsColony => Entity.Kind == BodyKind.Colony;
        }

        /// <summary>One good at one location: what is held (summed over stores) and its rule, either of which may be missing.</summary>
        sealed record Row(string CargoId, string Name, long Units, double MassKg, double Volume, CargoItemView? Item, StockRuleView? Rule);

        int? _entityId;
        string? _cargoId;
        string _filter = "";
        bool _rulesOnly;
        bool _belowOnly;
        string? _warehouseRefusal;
        bool _hauls;

        private StockPanel() { }

        internal static StockPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<StockPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new StockPanel());
        }

        /// <summary>Open on the Hauls view.</summary>
        internal void OpenHauls()
        {
            _hauls = true;
            SetActive(true);
        }

        internal void Open(int? entityId)
        {
            _hauls = false;
            if (entityId is { } id)
            {
                _entityId = id;
                _cargoId = null;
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

                var offices = HaulOffices(galaxy);
                int haulCount = offices.Sum(o => o.Count);
                SectionButton(false, "Goods");
                ImGui.SameLine();
                SectionButton(true, $"Relocations and hauls ({haulCount})");
                if (_hauls)
                {
                    DisplayHauls(offices);
                    return;
                }

                var locations = Locations(galaxy);
                if (locations.Count == 0)
                {
                    ImGui.TextWrapped("Nothing of yours holds cargo.");
                    return;
                }
                var selected = locations.FirstOrDefault(l => l.Entity.Id == _entityId) ?? locations[0];
                _entityId = selected.Entity.Id;

                ImGui.SetNextItemWidth(Math.Min(240f, ImGui.GetContentRegionAvail().X * 0.4f));
                ImGui.InputTextWithHint("##stock-filter", "Filter goods or places", ref _filter, 64);
                ImGui.SameLine();
                ImGui.Checkbox("With a rule", ref _rulesOnly);
                ImGui.SameLine();
                ImGui.Checkbox("Below make or buy", ref _belowOnly);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Goods held under their Make or Buy level");

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1000f;
                var tableSize = sideBySide ? new Vector2(avail.X * 0.55f, avail.Y) : new Vector2(avail.X, avail.Y * 0.5f);
                if (ImGui.BeginChild("##stock-table", tableSize))
                    DisplayTable(locations);
                ImGui.EndChild();
                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##stock-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                    DisplayDetail(selected, galaxy);
                ImGui.EndChild();
            }
        }

        private void SectionButton(bool hauls, string label)
        {
            bool on = _hauls == hauls;
            if (on)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button(label + "##stock-section"))
                _hauls = hauls;
            if (TutorialHighlight.On)
                TutorialHighlight.Item(hauls ? "stock-section:hauls" : "stock-section:goods");
            if (on)
                ImGui.PopStyleColor();
        }

        /// <summary>Every market office with relocations or hauls the faction can see: yours first, then other factions' that grant you trade.</summary>
        private static List<(string SystemId, EntitySnapshot Office, int Count)> HaulOffices(IClientGalaxy galaxy)
        {
            var list = new List<(string, EntitySnapshot, int)>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Kind != BodyKind.Colony) continue;
                    int relocations = e.GetView<MarketView>()?.Goods.Count(g => g.Relocation) ?? 0;
                    int hauls = e.GetView<IntelBookView>()?.Rows.Count(r => r.Kind == IntelKind.Haul) ?? 0;
                    if (relocations + hauls > 0)
                        list.Add((summary.SystemId, e, relocations + hauls));
                }
            }
            return list.OrderBy(o => o.Item2.Relation != OwnerRelation.Owned).ToList();
        }

        private void DisplayHauls(List<(string SystemId, EntitySnapshot Office, int Count)> offices)
        {
            if (offices.Count == 0)
            {
                ImGui.TextDisabled("No relocations or hauls at any office you can see.");
                return;
            }
            if (!ImGui.BeginChild("##hauls", new Vector2(0, 0)))
            {
                ImGui.EndChild();
                return;
            }
            foreach (var (systemId, office, count) in offices)
            {
                string name = office.GetView<NameView>()?.Name ?? "?";
                string owner = office.Relation == OwnerRelation.Owned ? "" : " (another faction's office)";
                if (!ImGui.CollapsingHeader($"{name}{owner}  ({count})###hauls-{office.Id}", ImGuiTreeNodeFlags.DefaultOpen))
                    continue;
                ImGui.PushID(office.Id);
                ShippingDisplay.Display(office, office.GetView<MarketView>(), office.GetView<IntelBookView>(),
                    _uiState.GameClient?.Galaxy?.GetSystem(systemId), _uiState);
                ImGui.PopID();
            }
            ImGui.EndChild();
        }

        private static List<Location> Locations(IClientGalaxy galaxy)
        {
            var list = new List<Location>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.Kind != BodyKind.Colony && e.Kind != BodyKind.Ship) continue;
                    if (e.GetView<CargoStorageView>() is not { Stores.Count: > 0 } cargo) continue;
                    list.Add(new Location(summary.SystemId, summary.Name, e, cargo));
                }
            }
            list.Sort((a, b) =>
            {
                int bySystem = string.Compare(a.SystemName, b.SystemName, StringComparison.CurrentCulture);
                if (bySystem != 0) return bySystem;
                int byKind = (!a.IsColony).CompareTo(!b.IsColony);
                return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            return list;
        }

        private static List<Row> Rows(Location location)
        {
            var byId = new Dictionary<string, Row>();
            foreach (var store in location.Cargo.Stores)
            {
                foreach (var item in store.Items)
                {
                    string id = item.DesignId.Length > 0 ? item.DesignId : item.Name;
                    byId[id] = byId.TryGetValue(id, out var row)
                        ? row with { Units = row.Units + item.Units, MassKg = row.MassKg + item.MassStoredKg, Volume = row.Volume + item.VolumeStored }
                        : new Row(id, item.Name, item.Units, item.MassStoredKg, item.VolumeStored, item, null);
                }
            }
            foreach (var rule in location.Cargo.StockRules)
            {
                var match = byId.Values.FirstOrDefault(r => r.CargoId == rule.CargoId || r.Name == rule.Name);
                if (match != null)
                    byId[match.CargoId] = match with { Rule = rule };
                else
                    byId[rule.CargoId] = new Row(rule.CargoId, rule.Name, rule.Stock, rule.Stock * rule.MassPerUnitKg, rule.Stock * rule.VolumePerUnit, null, rule);
            }
            return byId.Values.OrderBy(r => r.Name, StringComparer.CurrentCulture).ToList();
        }

        private bool Shows(Location location, Row row, string filter)
        {
            if (_rulesOnly && row.Rule == null) return false;
            if (_belowOnly && !Below(row)) return false;
            return filter.Length == 0 || Matches(row.Name, filter) || Matches(location.Name, filter);
        }

        private static bool Below(Row row)
            => row.Rule is { } rule && ((rule.Min is { } make && row.Units < make) || (rule.MarketMin is { } buy && row.Units < buy));

        private static bool Matches(string text, string filter) => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        // ---- Table -----------------------------------------------------------------------------------

        private void DisplayTable(List<Location> locations)
        {
            bool wide = ImGui.GetContentRegionAvail().X >= 700f;
            int columns = wide ? 6 : 4;
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##stock", columns, flags))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Good", ImGuiTableColumnFlags.NoHide, 0.3f);
            ImGui.TableSetupColumn("Held", ImGuiTableColumnFlags.None, 0.12f);
            ImGui.TableSetupColumn("Rule", ImGuiTableColumnFlags.None, 0.34f);
            if (wide)
            {
                ImGui.TableSetupColumn("Mass", ImGuiTableColumnFlags.None, 0.1f);
                ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.None, 0.1f);
            }
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, 58f);
            ImGui.TableHeadersRow();

            string filter = _filter.Trim();
            bool narrowed = filter.Length > 0 || _rulesOnly || _belowOnly;
            bool manySystems = locations.Select(l => l.SystemId).Distinct().Count() > 1;
            bool group = locations.Count > 1;
            string? openSystem = null;
            bool systemOpen = true;

            foreach (var location in locations)
            {
                var rows = Rows(location).Where(r => Shows(location, r, filter)).ToList();
                if (rows.Count == 0 && narrowed)
                    continue;

                if (manySystems && location.SystemId != openSystem)
                {
                    if (openSystem != null && systemOpen)
                        ImGui.TreePop();
                    openSystem = location.SystemId;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                    systemOpen = ImGui.TreeNodeEx($"{location.SystemName}###stock-sys-{location.SystemId}", ImGuiTreeNodeFlags.SpanAllColumns);
                }
                if (!systemOpen)
                    continue;

                bool open = true;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var nodeFlags = ImGuiTreeNodeFlags.SpanAllColumns | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick;
                if (_entityId == location.Entity.Id && _cargoId == null)
                    nodeFlags |= ImGuiTreeNodeFlags.Selected;
                if (narrowed)
                    ImGui.SetNextItemOpen(true);
                else
                    ImGui.SetNextItemOpen(!group || locations.Count <= 6 ? location.IsColony : false, ImGuiCond.Once);
                open = ImGui.TreeNodeEx($"{location.Name}###stock-loc-{location.Entity.Id}", nodeFlags);
                if (TutorialHighlight.On)
                    TutorialHighlight.Item("stock-location", location.Entity.Id);
                if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
                {
                    _entityId = location.Entity.Id;
                    _cargoId = null;
                    WarehouseTabDisplay.Search("");
                }
                ImGui.TableNextColumn();
                ImGui.TableNextColumn();
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], StoreFill(location.Cargo));
                if (wide)
                {
                    ImGui.TableNextColumn();
                    ImGui.TableNextColumn();
                }
                ImGui.TableNextColumn();

                if (!open)
                    continue;
                foreach (var row in rows)
                    ItemRow(location, row, wide);
                ImGui.TreePop();
            }
            if (manySystems && openSystem != null && systemOpen)
                ImGui.TreePop();
            ImGui.EndTable();
        }

        private static string StoreFill(CargoStorageView cargo)
            => string.Join(" · ", cargo.Stores.Where(s => s.MaxVolume > 0)
                .Select(s => $"{s.TypeName} {(s.MaxVolume - s.FreeVolume) / s.MaxVolume * 100:0}%"));

        private void ItemRow(Location location, Row row, bool wide)
        {
            int entityId = location.Entity.Id;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
            if (_entityId == entityId && _cargoId == row.CargoId)
                flags |= ImGuiTreeNodeFlags.Selected;
            ImGui.TreeNodeEx($"{row.Name}###stock-{entityId}-{row.CargoId}", flags);
            if (ImGui.IsItemClicked())
            {
                _entityId = entityId;
                _cargoId = row.CargoId;
                WarehouseTabDisplay.Search(row.Name);
            }
            if (ImGui.IsItemHovered() && row.Item is { Description.Length: > 0 } described)
                ImGui.SetTooltip(described.Description);

            ImGui.TableNextColumn();
            string held = Stringify.Quantity(row.Units);
            if (Below(row))
                Finances.ColouredText(Styles.BadColor, held);
            else
                ImGui.TextUnformatted(held);
            if (row.Item is { UnitsInEscrow: > 0 } escrow && ImGui.IsItemHovered())
                ImGui.SetTooltip($"{escrow.UnitsInEscrow:N0} in escrow");

            ImGui.TableNextColumn();
            if (location.IsColony)
                RuleCell(entityId, row);
            else if (row.Rule is { } rule)
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], RuleText(rule));

            if (wide)
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Stringify.Mass(row.MassKg));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Volume.ToString("N1"));
            }

            ImGui.TableNextColumn();
            if (location.IsColony && row.Item is { ShowInstall: true } item)
            {
                if (!item.CanInstall)
                    ImGui.BeginDisabled();
                if (ImGui.SmallButton($"Install##{entityId}-{item.Id}"))
                    _uiState.GameClient?.SubmitCommandAsync(new InstallComponentCommand(entityId, item.Id));
                if (!item.CanInstall)
                    ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(item.CanInstall
                        ? $"Queue a mount ({item.MountCost:N0} installation points)."
                        : "No colony in transfer range.");
            }
        }

        /// <summary>"make 50 · buy 20 · sell above 100 · recycle above 5", leaving out what is unset.</summary>
        // The rule being edited in the cell's popup: make, buy below, sell above, recycle above, as typed (empty is unset).
        readonly string[] _ruleEdit = { "", "", "", "" };
        string? _ruleRefusal;

        /// <summary>The Rule cell of a colony's good: the rule as numbers, a click opens an editor for its four bounds.</summary>
        private void RuleCell(int colonyId, Row row)
        {
            string text = row.Rule is { } rule ? RuleText(rule) : "";
            string shown = text.Length > 0 ? text : "set...";
            ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            bool clicked = ImGui.Selectable($"{shown}##rule-{colonyId}-{row.CargoId}");
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click to edit the stock rule. The sliders beside the table edit the same rule.");
            string popup = $"##rule-edit-{colonyId}-{row.CargoId}";
            if (clicked)
            {
                _ruleEdit[0] = row.Rule?.IndustryMin?.ToString() ?? "";
                _ruleEdit[1] = row.Rule?.MarketMin?.ToString() ?? "";
                _ruleEdit[2] = row.Rule?.MarketMax?.ToString() ?? "";
                _ruleEdit[3] = row.Rule?.IndustryMax?.ToString() ?? "";
                _ruleRefusal = null;
                ImGui.OpenPopup(popup);
            }
            if (!ImGui.BeginPopup(popup))
                return;

            bool recyclable = row.Rule?.IsRecyclable ?? row.Item is { DesignId.Length: > 0 };
            ImGui.TextUnformatted(row.Name + ": stock rule");
            ImGui.TextDisabled("Leave a box empty for no bound.");
            RuleField("Make up to", 0, "Industry produces toward this (needs an industry head)");
            RuleField("Buy below", 1, "The market buys while stock is under this (needs a market head)");
            RuleField("Sell above", 2, "The market sells what is over this (needs a market head)");
            if (recyclable)
                RuleField("Recycle above", 3, "Industry recycles what is over this (needs an industry head)");

            if (ImGui.Button("Save"))
            {
                long?[] values = new long?[4];
                _ruleRefusal = null;
                for (int i = 0; i < 4; i++)
                {
                    string typed = _ruleEdit[i].Trim();
                    if (typed.Length == 0) continue;
                    if (!long.TryParse(typed, System.Globalization.NumberStyles.Integer | System.Globalization.NumberStyles.AllowThousands,
                            System.Globalization.CultureInfo.CurrentCulture, out long value) || value < 0)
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
                    _uiState.GameClient?.SubmitCommandAsync(WarehouseRangeUi.Command(colonyId, row.CargoId, bounds));
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.SameLine();
            if (row.Rule != null && ImGui.Button("Clear"))
            {
                _uiState.GameClient?.SubmitCommandAsync(new ClearStockRuleCommand(colonyId, row.CargoId));
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
                ImGui.CloseCurrentPopup();
            if (_ruleRefusal != null)
                Finances.ColouredText(Styles.BadColor, _ruleRefusal);
            ImGui.EndPopup();
        }

        private void RuleField(string label, int index, string tip)
        {
            ImGui.SetNextItemWidth(120f);
            ImGui.InputText(label + "##rule-field-" + index, ref _ruleEdit[index], 20, ImGuiInputTextFlags.CharsDecimal);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tip);
        }

        internal static string RuleText(StockRuleView rule)
        {
            var parts = new List<string>();
            if (rule.Min is { } make) parts.Add($"make {make:N0}");
            if (rule.MarketMin is { } buy) parts.Add($"buy {buy:N0}");
            if (rule.Max is { } sell) parts.Add($"sell above {sell:N0}");
            if (rule.IndustryMax is { } recycle) parts.Add($"recycle above {recycle:N0}");
            return string.Join(" · ", parts);
        }

        // ---- Detail ----------------------------------------------------------------------------------

        private void DisplayDetail(Location location, IClientGalaxy galaxy)
        {
            int entityId = location.Entity.Id;
            DisplayHelpers.Header(_cargoId != null ? $"{location.Name}: {Rows(location).FirstOrDefault(r => r.CargoId == _cargoId)?.Name}" : location.Name);

            if (location.IsColony && location.Entity.GetView<MarketView>() is { } && _cargoId != null)
            {
                if (ImGui.SmallButton("Market listing for this good"))
                    MarketPanel.GetInstance().Open(entityId, _cargoId);
                ImGui.Spacing();
            }

            if (location.IsColony && _cargoId == null)
            {
                if (ImGui.SmallButton("Transfer cargo..."))
                {
                    CreateTransferWindow.GetInstance().SetLeft(entityId, location.SystemId);
                    CreateTransferWindow.GetInstance().SetActive(true);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Move goods between this colony and a ship or colony in the same system");
                ImGui.Spacing();
            }

            if (location.IsColony)
            {
                var industries = new List<IndustryView?>();
                foreach (var summary in galaxy.KnownSystems)
                    foreach (var entity in galaxy.GetSystem(summary.SystemId)?.Entities ?? Enumerable.Empty<EntitySnapshot>())
                        industries.Add(entity.GetView<IndustryView>());
                WarehouseTabDisplay.Display(entityId, location.Cargo, location.Entity.GetView<MarketView>()?.Addable, industries, _uiState, ref _warehouseRefusal);
                if (_cargoId == null && location.Entity.GetView<InstallationsView>() is { } installations
                    && ImGui.CollapsingHeader("Installations"))
                    installations.Display(entityId, _uiState);
            }
            else
            {
                ImGui.TextDisabled("A ship's hold. Load and unload it with the fleet window's orders.");
                location.Cargo.Display(entityId, _uiState, readOnly: true);
            }
        }
    }
}
