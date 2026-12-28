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
    /// The Power function (docs/design/ui-power-window.md): every colony and ship of the faction that makes or draws power,
    /// short ones first, each with its state in words; the chosen one's figures, what to do when it is short, and its
    /// power display (history, priority order, plants, storage). Drawn with <see cref="Kit"/>.
    /// </summary>
    public class PowerPanel : UniquePulsarGuiWindow<PowerPanel>
    {
        internal const string Title = "Power";

        enum State { Full, Covered, Charging, Short, None }

        /// <summary>One grid: a colony's or a ship's. Served is what reaches the loads (a colony's after grid loss, so above demand
        /// when there is power to spare); demand and served are life support included for ships.</summary>
        sealed record Grid(string SystemId, string SystemName, EntitySnapshot Entity, double Generation_kW, double Demand_kW, double Served_kW,
            double Stored_kJ, double StoreMax_kJ, double Share, State State, string Words)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool Ship => Entity.Kind == BodyKind.Ship;
            public double Balance_kW => Served_kW - Demand_kW;
            public bool Short => State is State.Short or State.None or State.Covered;
        }

        int? _entityId;

        private PowerPanel() { }

        internal static PowerPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<PowerPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new PowerPanel());
        }

        internal void Open(int? entityId)
        {
            if (entityId is { } id)
                _entityId = id;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content(galaxy);
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
        }

        private void Content(IClientGalaxy galaxy)
        {
            var grids = Grids(galaxy);
            Kit.Title(Title, Kit.HeroPx);
            Headlines(grids);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##power-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                if (grids.Count == 0)
                    Kit.Empty("power-none", Kit.Glyph.Bolt, "Nothing of yours makes or draws power yet",
                        "A colony with facilities, or a ship with a power plant, shows here with what it makes against what it uses.");
                else
                    Body(galaxy, grids);
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Headlines -----------------------------------------------------------------------------------------------

        private void Headlines(List<Grid> grids)
        {
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            // Short of power: how many, and the worst named.
            var shortGrids = grids.Where(g => g.Short).ToList();
            var worst = shortGrids.FirstOrDefault();
            if (Kit.StatTile("kpi-short", "Short of power", grids.Count == 0 ? "—" : shortGrids.Count == 0 ? "None" : $"{shortGrids.Count} of {grids.Count}",
                    worst != null ? $"{worst.Name}: {worst.Words}" : grids.Count == 0 ? "nothing draws power yet" : "everything is fully powered",
                    worst == null ? (grids.Count == 0 ? Kit.Faint : Kit.Success) : worst.State == State.Covered ? Kit.Warning : Kit.Danger,
                    Kit.Glyph.Warning, width, clickable: worst != null))
                _entityId = worst!.Entity.Id;
            Kit.Tip("Colonies and ships whose loads get less than they ask for. Industry, mining and research slow to the share they get.");
            ImGui.SameLine(0, 10);

            // Colonies: generation against demand, all together.
            var colonies = grids.Where(g => !g.Ship).ToList();
            double gen = colonies.Sum(g => g.Generation_kW), demand = colonies.Sum(g => g.Demand_kW);
            Kit.StatTile("kpi-colonies", "Colony grids", colonies.Count == 0 ? "—" : $"{Stringify.Power(demand)} used",
                colonies.Count == 0 ? "no colony draws power" : gen > 0 ? $"of {Stringify.Power(gen)} made, {demand / gen * 100:0}% in use" : "nothing makes power",
                colonies.Count == 0 ? Kit.Faint : demand > gen ? Kit.Danger : demand > gen * 0.85 ? Kit.Warning : Kit.Success, Kit.Glyph.Bolt, width);
            Kit.Tip("Demand against generation across your colonies. Near 100% in use, a new facility will leave the grid short.");
            if (columns == 4) ImGui.SameLine(0, 10);

            // Spare power: the colony with the most headroom, where a new facility goes best.
            var spare = colonies.Where(g => g.Balance_kW > 0).OrderByDescending(g => g.Balance_kW).FirstOrDefault();
            Kit.StatTile("kpi-spare", "Most spare", spare == null ? "none" : $"+{Stringify.Power(spare.Balance_kW)}",
                spare == null ? (colonies.Count == 0 ? "no colony grid yet" : "no colony has power to spare") : $"at {spare.Name}",
                spare == null ? Kit.Faint : Kit.Success, Kit.Glyph.Up, width);
            Kit.Tip("The colony with the most power left over: room for another facility before the grid goes short.");
            ImGui.SameLine(0, 10);

            // Storage across every grid.
            double stored = grids.Sum(g => g.Stored_kJ), storeMax = grids.Sum(g => g.StoreMax_kJ);
            int withStore = grids.Count(g => g.StoreMax_kJ > 0);
            Kit.StatTile("kpi-storage", "Batteries", storeMax > 0 ? $"{stored / storeMax * 100:0}% charged" : "none",
                storeMax > 0 ? $"{Stringify.Energy(storeMax, "0.#")} across {withStore} {(withStore == 1 ? "grid" : "grids")}" : "build storage to ride out a shortfall",
                storeMax > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Box, width);
            Kit.Tip("Energy in batteries across your colonies and ships. Batteries cover a shortfall for the loads they back while they last.");
        }

        // ---- Body: the grids, and the chosen one ---------------------------------------------------------------------

        private void Body(IClientGalaxy galaxy, List<Grid> grids)
        {
            var selected = grids.FirstOrDefault(g => g.Entity.Id == _entityId) ?? grids[0];
            _entityId = selected.Entity.Id;

            // The grids in the switcher, colonies then ships by name; the short ones need you, and the worst show as tiles.
            bool manySystems = grids.Select(g => g.SystemId).Distinct().Count() > 1;
            var options = grids.OrderBy(g => g.Ship).ThenBy(g => g.Name, StringComparer.CurrentCulture)
                .Select(g => Option(galaxy, g, manySystems)).ToList();
            if (PlaceSwitcher.Draw("power-grid", options, selected.Entity.Id, out int chosen, "grid", "grids"))
                _entityId = chosen;
            var worstFirst = grids.Select(g => options.First(o => o.Id == g.Entity.Id)).ToList();
            if (PlaceSwitcher.Problems("power-grid", "Short of power", worstFirst, selected.Entity.Id, out int picked))
                _entityId = picked;
            ImGui.Dummy(new Vector2(0, 2));
            selected = grids.FirstOrDefault(g => g.Entity.Id == _entityId) ?? selected;
            Detail(galaxy, selected);
        }

        private static PlaceOption Option(IClientGalaxy galaxy, Grid grid, bool manySystems)
        {
            string balance = (grid.Balance_kW >= 0 ? "+" : "−") + Stringify.Power(Math.Abs(grid.Balance_kW));
            return new PlaceOption(grid.Entity.Id, grid.Name, grid.Ship ? "Ships" : "Colonies",
                PlaceSwitcher.Where(galaxy, grid.SystemId, grid.Entity, grid.SystemName, manySystems), 0,
                grid.Short ? StateColour(grid.State) : null,
                grid.Short ? $"{Capital(grid.Words)} · {balance}" : null,
                grid.Ship ? Kit.Glyph.Rocket : Kit.Glyph.Globe);
        }

        private void Detail(IClientGalaxy galaxy, Grid grid)
        {
            // Hero: name, where, the state in words.
            if (Kit.BeginCard("power-hero", grid.Short ? StateColour(grid.State) : null, padding: 16))
            {
                Kit.IconTile(grid.Ship ? Kit.Glyph.Rocket : Kit.Glyph.Globe, Kit.Accent, 44);
                ImGui.SameLine(0, 14);
                ImGui.BeginGroup();
                Kit.Title(grid.Name, Kit.TitlePx + 3);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Small($"{(grid.Ship ? "Ship" : "Colony")} in {grid.SystemName}");
                ImGui.EndGroup();
                ImGui.SameLine();
                string words = Capital(grid.Words);
                Kit.RightAlign(Kit.Measure(words, Kit.SmallPx).X + 34);
                Kit.Pill(words, grid.State == State.Full ? Kit.Success : StateColour(grid.State),
                    glyph: grid.State == State.Full ? Kit.Glyph.Check : Kit.Glyph.Warning);

                float avail = ImGui.GetContentRegionAvail().X;
                float tw = (avail - 30) / 4f;
                Kit.StatTile("pd-gen", "Makes", Stringify.Power(grid.Generation_kW), grid.Ship ? "what the sources give now" : "what the plants give now",
                    Kit.Faint, Kit.Glyph.Bolt, tw);
                ImGui.SameLine(0, 10);
                Kit.StatTile("pd-demand", "Uses", Stringify.Power(grid.Demand_kW), grid.Ship ? "life support included" : "everything on the grid",
                    Kit.Faint, Kit.Glyph.Layers, tw);
                ImGui.SameLine(0, 10);
                Kit.StatTile("pd-balance", "Balance", (grid.Balance_kW >= 0 ? "+" : "−") + Stringify.Power(Math.Abs(grid.Balance_kW)),
                    grid.Balance_kW >= 0 ? (grid.Ship ? "to spare" : "to spare, after grid loss")
                        : grid.State == State.Charging ? "loads wait for the batteries" : $"short, {grid.Share * 100:0}% served", grid.Balance_kW >= 0 ? Kit.Success : StateColour(grid.State),
                    grid.Balance_kW >= 0 ? Kit.Glyph.Up : Kit.Glyph.Down, tw);
                ImGui.SameLine(0, 10);
                Kit.StatTile("pd-store", "Batteries", grid.StoreMax_kJ > 0 ? $"{grid.Stored_kJ / grid.StoreMax_kJ * 100:0}%" : "none",
                    grid.StoreMax_kJ > 0 ? $"of {Stringify.Energy(grid.StoreMax_kJ, "0.#")}" : "nothing to cover a shortfall",
                    grid.StoreMax_kJ > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Box, tw);

                // Short: what it costs, and the fix beside it.
                if (grid.Short && !grid.Ship)
                {
                    if (Kit.Callout("pd-short", Kit.Glyph.Warning, StateColour(grid.State), $"{Stringify.Power(-grid.Balance_kW)} short",
                            (grid.State == State.Covered ? "The batteries cover it for now. " : "")
                            + "The rows at the bottom of the priority order go short first: industry, mining and research slow to their share. "
                            + "Build a power plant, or move what matters most up the order below.", "Open Production"))
                        ProductionPanel.GetInstance().Open(grid.Entity.Id, grid.SystemId);
                }
                else if (grid.Short)
                    Kit.Callout("pd-short", Kit.Glyph.Warning, StateColour(grid.State), $"{Stringify.Power(-grid.Balance_kW)} short",
                        (grid.State == State.Covered ? "The batteries cover the must-run loads for now. " : "")
                        + "Sensors and other loads lower in the order go short first. Refit with a larger plant, or move what matters most up the order below.", null);
                else if (grid.State == State.Charging)
                    Kit.Small("Charging: the plant runs flat out into the batteries, and loads below Battery charge wait until they are full.", Kit.Muted);
            }
            Kit.EndCard();

            // The grid's own display: history, priority order, plants or sources, storage.
            if (Kit.BeginCard("power-detail", padding: 14))
            {
                Action<GameCommand> submit = command => _uiState.GameClient?.SubmitCommandAsync(command);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6));
                ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
                ImGui.PushStyleColor(ImGuiCol.Header, Kit.Surface);
                ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Kit.SurfaceHover);
                if (grid.Entity.GetView<ColonyPowerView>() is { } colonyPower)
                    ColonyPowerDisplay.Display(colonyPower, grid.Entity.Id, submit);
                else if (grid.Entity.GetView<ShipPowerView>() is { } shipPower)
                    ShipPowerDisplay.Display(shipPower, grid.Entity.GetView<EnergyView>(), Styles.NeutralColor, grid.Entity.Id, submit);
                ImGui.PopStyleColor(3);
                ImGui.PopStyleVar(3);
            }
            Kit.EndCard();
        }

        // ---- Data ----------------------------------------------------------------------------------------------------

        private static List<Grid> Grids(IClientGalaxy galaxy)
        {
            var list = new List<Grid>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    if (e.GetView<ColonyPowerView>() is { } colony)
                    {
                        double share = PowerRing.Share(colony);
                        bool covers = PowerRing.BatteryCovers(colony);
                        list.Add(new Grid(summary.SystemId, summary.Name, e, colony.Generation_kW, colony.Demand_kW,
                            colony.Delivered_kW, colony.StoredFraction * colony.StoreMax_kJ, colony.StoreMax_kJ,
                            share, StateOf(share, covers, false), PowerRing.WordsFor(share) + (share < 1 && covers ? ", batteries cover" : "")));
                    }
                    else if (e.GetView<ShipPowerView>() is { } ship)
                    {
                        double share = ShipPowerTotals.Share(ship);
                        var (words, _) = ShipPowerDisplay.State(ship);
                        list.Add(new Grid(summary.SystemId, summary.Name, e, ship.Generation_kW, ShipPowerTotals.Demand_kW(ship), ShipPowerTotals.Served_kW(ship),
                            ship.Stored_kJ, ship.StoreMax_kJ, share, StateOf(share, PowerRing.BatteryCovers(ship), ship.LoadsWaitOnCharge), words));
                    }
                }
            }
            // Worst first: no power, then short, then covered, then the least served; then by name.
            return list.OrderByDescending(g => g.State).ThenBy(g => g.Share).ThenBy(g => g.Name, StringComparer.CurrentCulture).ToList();
        }

        static State StateOf(double share, bool covers, bool charging)
            => charging ? State.Charging : share >= 1 ? State.Full : share <= 0 ? State.None : covers ? State.Covered : State.Short;

        static Vector4 StateColour(State state) => state switch
        {
            State.Full => Kit.Success,
            State.Covered or State.Charging => Kit.Warning,
            _ => Kit.Danger,
        };

        static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
