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
    /// Fleets &amp; Orders on the kit (docs/design/ui-fleet-window.md): the header and headline tiles, the selection's hero
    /// (what it is, where, what it is doing now, its captain), and the Summary pages. The order queue, the order editors and
    /// the other tabs keep their own displays, drawn in kit panels with <see cref="Kit.PushInherited"/>.
    /// </summary>
    public partial class FleetWindow
    {
        const float ListRowHeight = 34f;

        // ---- Header and headlines ------------------------------------------------------------------------------------

        private void Header(IClientGalaxy galaxy)
        {
            Kit.Title("Fleets & Orders", Kit.HeroPx);
            if (inspectShip != null)
                return;
            Kit.RightAlign(Kit.Measure("New fleet", Kit.BodyPx).X + Kit.BodyPx + 32);
            bool here = _uiState.GameClient != null && !string.IsNullOrEmpty(_uiState.SelectedStarSystemId);
            if (Kit.Button("New fleet", Kit.Tone.Secondary, Kit.Glyph.Plus, enabled: here))
                SubmitFleetCommand(new CreateFleetCommand(_uiState.GameClient!.Session.FactionId, _uiState.SelectedStarSystemId));
            Kit.Tip(here ? "Make an empty fleet in the system on the map, then drag ships into it." : "Open a system on the map first.");
        }

        private static IEnumerable<ShipSnapshot> AllShips(IClientGalaxy galaxy)
        {
            static IEnumerable<ShipSnapshot> Of(FleetSnapshot fleet) => fleet.Ships.Concat(fleet.SubFleets.SelectMany(Of));
            return galaxy.Fleets.SelectMany(Of).Concat(galaxy.UnattachedShips);
        }

        static bool Idle(ShipSnapshot ship) => !HasGoal(ship.Goal) && !ship.Orders.Any(o => !o.IsFinished);

        private void Headlines(IClientGalaxy galaxy)
        {
            var ships = AllShips(galaxy).ToList();
            float avail = ImGui.GetContentRegionAvail().X;
            // Always one row. In the narrow panel the tiles are slim and their notes go to the hovers: the room goes to the tab below.
            bool compact = avail < 700;
            float width = (avail - 3 * 10) / 4;
            void Head(string id, string label, string value, string note, Vector4 colour, Kit.Glyph glyph, string tip, int? open)
            {
                bool clicked;
                if (compact)
                {
                    var size = new Vector2(width, 48);
                    clicked = Kit.BeginTile(id, size, out var min, out _, fill: open != null ? null : Kit.Surface);
                    Kit.TextFit(min + new Vector2(10, 6), label.ToUpperInvariant(), width - 14, Kit.Faint, Kit.SmallPx);
                    Kit.TextFit(min + new Vector2(10, 23), value, width - 14, open != null ? colour : Kit.Text, Kit.BodyPx + 1);
                    Kit.EndTile(min, size);
                }
                else
                    clicked = Kit.StatTile(id, label, value, note, colour, glyph, width, clickable: open != null);
                if (clicked && open is { } shipId)
                    OrderShip(shipId);
                Kit.Tip(compact && note.Length > 0 ? tip.Length > 0 ? note + "\n" + tip : note : tip);
            }

            int fleets = galaxy.Fleets.Count;
            Head("kpi-ships", "Ships", compact ? $"{ships.Count}" : ships.Count == 1 ? "1 ship" : $"{ships.Count} ships",
                fleets == 0 ? "no fleets yet" : $"in {fleets} {(fleets == 1 ? "fleet" : "fleets")}" + (galaxy.UnattachedShips.Count > 0 ? $", {galaxy.UnattachedShips.Count} unassigned" : ""),
                Kit.Faint, Kit.Glyph.Rocket, "", null);
            ImGui.SameLine(0, 10);

            var idle = ships.Where(s => !s.Automated && Idle(s)).ToList();
            Head("kpi-idle", "Idle", idle.Count == 0 ? "none" : $"{idle.Count} of {ships.Count}",
                    idle.Count == 0 ? (ships.Count == 0 ? "no ships yet" : "every ship has work") : $"{idle[0].Name}" + (idle.Count > 1 ? $" and {idle.Count - 1} more" : "") + ": give orders",
                    idle.Count > 0 ? Kit.Accent : Kit.Success, Kit.Glyph.Pause,
                "Ships with no goal and nothing queued. Click to open the first.", idle.Count > 0 ? idle[0].Id : null);
            ImGui.SameLine(0, 10);

            var noCaptain = ships.Where(s => !s.Automated && s.NoCaptain).ToList();
            Head("kpi-captain", "No captain", noCaptain.Count == 0 ? "none" : $"{noCaptain.Count} of {ships.Count}",
                    noCaptain.Count == 0 ? "every bridge is manned" : $"{noCaptain[0].Name}: you plot its moves",
                    noCaptain.Count > 0 ? Kit.Warning : Kit.Success, Kit.Glyph.Person,
                "A ship without a captain takes only plotted moves, and does not replan when they fail. Seat an officer to give it goals.",
                noCaptain.Count > 0 ? noCaptain[0].Id : null);
            ImGui.SameLine(0, 10);

            var shortCrew = ships.Where(s => CrewRules.FleetCrewWarning(LiveShipView(s), s)).ToList();
            Head("kpi-crew", compact ? "Short crew" : "Under-crewed", shortCrew.Count == 0 ? "none" : $"{shortCrew.Count} of {ships.Count}",
                    shortCrew.Count == 0 ? "every ship has its crew" : $"{shortCrew[0].Name}: top up at a colony",
                    shortCrew.Count > 0 ? Kit.Warning : Kit.Success, Kit.Glyph.Layers,
                "Ships with fewer crew aboard than they need. They run slower; top up from a colony's crew pool on the Crew tab.",
                shortCrew.Count > 0 ? shortCrew[0].Id : null);
        }

        // ---- The selection's hero -----------------------------------------------------------------------------------

        /// <summary>The ship or fleet: glyph, name, what and where, what it is doing now in words, and its captain or Flag Officer on the right.</summary>
        private void SubjectHero(IClientGalaxy galaxy)
        {
            if (!Kit.BeginCard("fleet-hero", null, padding: 14))
            {
                Kit.EndCard();
                return;
            }
            float start = ImGui.GetCursorPosY();
            if (orderShip is { } ship)
            {
                var live = LiveShipView(ship);
                Kit.IconTile(Kit.Glyph.Rocket, Kit.Accent, 44);
                ImGui.SameLine(0, 14);
                ImGui.BeginGroup();
                Kit.Title(ship.Name, Kit.TitlePx + 3);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                var owner = OwningFleet(galaxy.Fleets, ship.Id);
                string fleet = owner != null ? $" · {owner.Name}" : " · unassigned";
                string where = ShipWhere(ship);
                float room = RoomBeside(ship.Automated ? 0 : CaptainWidth(CaptainLabel(ship)));
                Kit.SmallFit((string.IsNullOrEmpty(ship.DesignName) ? "Ship" : ship.DesignName) + fleet + (where.Length > 0 ? $" · at {where}" : ""), room);
                bool station = live?.IsStation == true;
                if (station)
                {
                    Kit.Pill("Station", Kit.Violet, glyph: Kit.Glyph.Globe);
                    Kit.Tip("No engines: it keeps the orbit it was released into and takes no move orders.");
                    if (ship.Command.FlagHolderId == ship.Id)
                    {
                        ImGui.SameLine(0, 6);
                        Kit.Pill("Flag Bridge: " + (ship.Command.FlagOfficerName ?? "no Flag Officer"),
                            ship.Command.FlagOfficerId == null || !ship.Command.FlagWorking ? Kit.Warning : Kit.Success, glyph: Kit.Glyph.Flag);
                        Kit.Tip("Fleets in this system can take it as their headquarters. Seat its Flag Officer under Command.");
                    }
                    if (SubjectEntity(galaxy)?.GetView<SurfaceLinkView>() is { } link)
                    {
                        ImGui.SameLine(0, 6);
                        var (state, colour) = SurfaceLinkDisplay.State(link);
                        Kit.Pill("Surface link: " + state, colour);
                        Kit.Tip("The Surface Link tab has the switch, the rates and the launch fuel burned.");
                    }
                }
                if (SubjectEntity(galaxy)?.GetView<TowView>() is { } tow && TowUi.InTow(tow))
                {
                    if (station)
                        ImGui.SameLine(0, 6);
                    Kit.Pill(TowUi.Status(tow)!, Kit.Accent);
                    Kit.Tip(tow.TowingEntityId != null
                        ? "Every burn and warp carries both. Release tow is on the Orders tab."
                        : "It goes where its tug goes and takes no move orders until it is let go.");
                }
                if (!station || HasGoal(ship.Goal) || ship.Orders.Any(o => !o.IsFinished))
                    NowLine(ship.Goal, ship.Orders, ship.Automated);
                ImGui.EndGroup();
                if (!ship.Automated)
                {
                    ImGui.SameLine();
                    Kit.RightAlign(CaptainWidth(CaptainLabel(ship)));
                    ImGui.SetCursorPosY(start);
                    DisplayCaptainButton(ship.Id, CaptainLabel(ship), CaptainTooltip(ship), ship);
                }
                if (CrewRules.FleetCrewWarning(live, ship) || ship.Automated)
                {
                    if (ship.Automated)
                        Kit.Pill("Automated: no bridge, no orders", Kit.Muted, glyph: Kit.Glyph.Gear);
                    else
                    {
                        int aboard = live?.CrewAboard ?? ship.CrewAboard, required = live?.CrewRequired ?? ship.CrewRequired;
                        Kit.Pill($"Under-crewed: {aboard:N0} of {required:N0} aboard", Kit.Warning, glyph: Kit.Glyph.Warning);
                        Kit.Tip("Top up from a colony's crew pool on the Crew tab.");
                    }
                }
            }
            else if (selectedFleet is { } f)
            {
                Kit.IconTile(Kit.Glyph.Layers, Kit.Accent, 44);
                ImGui.SameLine(0, 14);
                ImGui.BeginGroup();
                Kit.Title(f.Name, Kit.TitlePx + 3);
                Kit.Tip("Double-click the fleet in the list to rename it.");
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                int count = f.Ships.Count + f.SubFleets.Sum(s => s.Ships.Count);
                string where = f.OrbitingName ?? f.SystemName ?? "";
                float room = RoomBeside(FlagSeatWidth(galaxy, f.Command));
                Kit.SmallFit($"Fleet · {count} {(count == 1 ? "ship" : "ships")}" + (f.FlagshipName != null ? $" · flagship {f.FlagshipName}" : " · no flagship")
                    + (where.Length > 0 ? $" · at {where}" : ""), room);
                NowLine(f.Goal, f.Orders, false);
                ImGui.EndGroup();
                DisplayFlagOfficerSeat(galaxy, f.Command, start);
            }
            Kit.EndCard();
        }

        /// <summary>What a line beside a seat <paramref name="seat"/> wide can take, so it never pushes the seat out of the card.</summary>
        static float RoomBeside(float seat) => MathF.Max(80, ImGui.GetContentRegionAvail().X - seat - 14);

        /// <summary>The width <see cref="DisplayCaptainButton"/> takes: the portrait, the gap and the button.</summary>
        static float CaptainWidth(string label)
        {
            return SeatWidth(label is "None" or "-" ? "Seat a captain" : label);
        }

        /// <summary>The width of a 44 px portrait, the gap and a seat button reading <paramref name="text"/>.</summary>
        static float SeatWidth(string text) => 44 + 10 + Kit.Measure(text, Kit.SmallPx + 1).X + (Kit.SmallPx + 1) + 34;

        static FleetSnapshot? OwningFleet(IEnumerable<FleetSnapshot> fleets, int shipId)
        {
            foreach (var fleet in fleets)
            {
                if (fleet.Ships.Any(s => s.Id == shipId))
                    return fleet;
                if (OwningFleet(fleet.SubFleets, shipId) is { } sub)
                    return sub;
            }
            return null;
        }

        /// <summary>"Now: Move to Luna · Active", or "Idle: nothing queued" in grey.</summary>
        static void NowLine(GoalSnapshot? goal, IReadOnlyList<OrderSnapshot> orders, bool automated)
        {
            if (automated)
                return;
            var next = orders.FirstOrDefault(o => !o.IsFinished);
            if (HasGoal(goal))
            {
                var colour = goal!.Status is "Failing" ? Kit.Danger : goal.Status is "Holding" ? Kit.Warning : Kit.Accent;
                Kit.Label("Now: " + OrderCatalogue.GoalTitle(goal.Name), Kit.Text, Kit.SmallPx + 1);
                ImGui.SameLine(0, 8);
                Kit.Small(goal.Status.ToLowerInvariant(), colour);
                if (GoalTip(goal) is { Length: > 0 } tip)
                    Kit.Tip(tip);
            }
            else if (next != null)
            {
                int queued = orders.Count(o => !o.IsFinished);
                Kit.Label("Now: " + next.Name, Kit.Text, Kit.SmallPx + 1);
                if (queued > 1)
                {
                    ImGui.SameLine(0, 8);
                    Kit.Small($"then {queued - 1} more", Kit.Muted);
                }
            }
            else
            {
                Kit.Small("Idle: nothing queued", Kit.Faint);
                if (goal is { Why.Length: > 0 })
                    Kit.Tip(goal.Why);
            }
        }

        /// <summary>What it is doing now, then why (<see cref="GoalSnapshot.Why"/>).</summary>
        internal static string GoalTip(GoalSnapshot goal)
            => goal.Message.Length > 0 && goal.Why.Length > 0 ? goal.Message + "\n" + goal.Why : goal.Message + goal.Why;

        // ---- Summary pages -------------------------------------------------------------------------------------------

        private void ShipSummary(IClientGalaxy galaxy)
        {
            if (orderShip == null) return;
            var ship = orderShip;
            var subject = SubjectEntity(galaxy);
            var shipView = subject?.GetView<ShipView>();
            var thrust = subject?.GetView<ThrustView>();
            var power = subject?.GetView<ShipPowerView>();
            var cargo = subject?.GetView<CargoStorageView>();

            // Figures.
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 760 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;
            if (thrust != null)
            {
                double fuel = thrust.MaxDeltaVMps > 0 ? thrust.DeltaVMps / thrust.MaxDeltaVMps : 1;
                Kit.StatTile("ship-dv", "Δv", Stringify.Velocity(thrust.DeltaVMps),
                    thrust.MaxDeltaVMps > 0 ? $"of {Stringify.Velocity(thrust.MaxDeltaVMps)} on full tanks" : "no fuel tanks",
                    fuel < 0.25 ? Kit.Warning : Kit.Faint, Kit.Glyph.Rocket, width);
                Kit.Tip("Velocity change left in the tanks. Refuel at a colony with fuel in store.");
            }
            else
                Kit.StatTile("ship-dv", "Δv", "—", "no engines", Kit.Faint, Kit.Glyph.Rocket, width);
            ImGui.SameLine(0, 10);
            if (power != null)
            {
                var (words, _, tip) = ShipPowerDisplay.ShortState(power);
                double share = ShipPowerTotals.Share(power);
                Kit.StatTile("ship-power", "Power", words, $"{Stringify.Power(ShipPowerTotals.Served_kW(power))} of {Stringify.Power(ShipPowerTotals.Demand_kW(power))}",
                    share >= 1 ? Kit.Success : power.LoadsWaitOnCharge || PowerRing.BatteryCovers(power) ? Kit.Warning : Kit.Danger, Kit.Glyph.Bolt, width);
                Kit.Tip(tip + " The Power tab has the order and the sources.");
            }
            else
                Kit.StatTile("ship-power", "Power", "—", "no power plant", Kit.Faint, Kit.Glyph.Bolt, width);
            if (columns == 4) ImGui.SameLine(0, 10);
            if (shipView != null)
            {
                bool under = CrewRules.IsUnderCrewed(shipView);
                Kit.StatTile("ship-crew", "Crew", CrewBars.Indicator(shipView), under ? "under-crewed: top up on the Crew tab" : shipView.NoCaptain ? "no captain" : "crewed",
                    under ? Kit.Warning : Kit.Faint, Kit.Glyph.Person, width);
                if (under && shipView.CrewNote.Length > 0)
                    Kit.Tip(shipView.CrewNote);
            }
            else
                Kit.StatTile("ship-crew", "Crew", "—", "not known", Kit.Faint, Kit.Glyph.Person, width);
            ImGui.SameLine(0, 10);
            if (ShipHolds.CargoVolume(cargo) is { Max: > 0 } hold)
            {
                Kit.StatTile("ship-cargo", "Cargo hold", hold.Used <= 0 ? "empty" : $"{hold.Used / hold.Max * 100:0}% full",
                    $"{Stringify.Mass(ShipHolds.CargoMassKg(cargo))} aboard", Kit.Faint, Kit.Glyph.Box, width);
                Kit.Tip("The cargo holds only. Fuel in the tanks is under Δv.");
            }
            else
                Kit.StatTile("ship-cargo", "Cargo hold", "none", "no cargo holds", Kit.Faint, Kit.Glyph.Box, width);

            DesignCard(galaxy, ship, subject);

            // Command, components and cargo: two columns when wide.
            bool wide = ImGui.GetContentRegionAvail().X >= 900;
            float colW = wide ? (ImGui.GetContentRegionAvail().X - 10) / 2 : 0;
            if (wide) ImGui.BeginGroup();
            CommandCard(ship.Command, "ship-command", colW);
            if (subject?.GetView<OfficerSeatsView>() is { } officerSeats && !string.IsNullOrEmpty(ship.SystemId))
            {
                if (Kit.BeginCard("ship-officer-seats", width: colW, padding: 14))
                {
                    Kit.Label("Officer seats", Kit.Text, Kit.BodyPx + 1);
                    OfficerSeatsDisplay.Rooms(officerSeats, ship.Id, ship.SystemId, isColony: false);
                }
                Kit.EndCard();
            }
            if (cargo != null && cargo.Stores.Count > 0 && Kit.BeginCard("ship-cargo-card", width: colW, padding: 14))
            {
                Kit.Label("Cargo", Kit.Text, Kit.BodyPx + 1);
                if (!string.IsNullOrEmpty(ship.SystemId))
                {
                    ImGui.SameLine();
                    Kit.RightAlign(Kit.Measure("Transfer cargo", Kit.SmallPx + 1).X + 50);
                    if (Kit.Button("Transfer cargo", Kit.Tone.Secondary, Kit.Glyph.Box, height: 26, px: Kit.SmallPx + 1))
                    {
                        var transfer = CreateTransferWindow.GetInstance();
                        transfer.SetLeft(ship.Id, ship.SystemId);
                        transfer.SetActive(true);
                    }
                    Kit.Tip("Move cargo between this ship and another ship or colony in range.");
                }
                cargo.Display(ship.Id, _uiState);
                Kit.EndCard();
            }
            else if (cargo != null && cargo.Stores.Count > 0)
                Kit.EndCard();
            if (wide)
            {
                ImGui.EndGroup();
                ImGui.SameLine(0, 10);
                ImGui.BeginGroup();
            }
            if (Kit.BeginCard("ship-components", width: colW, padding: 14))
            {
                var components = subject?.GetView<InstallationsView>();
                Kit.Label("Components", Kit.Text, Kit.BodyPx + 1);
                if (shipView != null && shipView.TotalComponents > 0)
                {
                    ImGui.SameLine(0, 10);
                    Kit.Small($"{shipView.OperationalComponents} of {shipView.TotalComponents} working · health {shipView.AverageComponentHealth * 100:0}%",
                        shipView.OperationalComponents < shipView.TotalComponents ? Kit.Warning : Kit.Faint);
                }
                if (components == null || components.Installations.Count == 0)
                    Kit.Small("No components on this ship.", Kit.Faint);
                else
                    components.Display(ship.Id, _uiState);
            }
            Kit.EndCard();
            if (wide) ImGui.EndGroup();
        }

        private void FleetSummary(IClientGalaxy galaxy)
        {
            if (selectedFleet is not { } fleet) return;
            var ships = fleet.Ships.Concat(fleet.SubFleets.SelectMany(s => s.Ships)).ToList();
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 760 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;
            Kit.StatTile("fleet-ships", "Ships", $"{ships.Count}", fleet.SubFleets.Count > 0 ? $"and {fleet.SubFleets.Count} sub-fleets" : "in this fleet",
                Kit.Faint, Kit.Glyph.Rocket, width);
            ImGui.SameLine(0, 10);
            int idle = ships.Count(s => !s.Automated && Idle(s));
            Kit.StatTile("fleet-idle", "Idle", idle == 0 ? "none" : $"{idle}", idle == 0 ? "every ship has work" : "ships with nothing queued",
                idle > 0 ? Kit.Accent : Kit.Success, Kit.Glyph.Pause, width);
            if (columns == 4) ImGui.SameLine(0, 10);
            int noCaptain = ships.Count(s => !s.Automated && s.NoCaptain);
            Kit.StatTile("fleet-captains", "No captain", noCaptain == 0 ? "none" : $"{noCaptain}", noCaptain == 0 ? "every bridge is manned" : "plotted moves only",
                noCaptain > 0 ? Kit.Warning : Kit.Success, Kit.Glyph.Person, width);
            ImGui.SameLine(0, 10);
            if (Kit.StatTile("fleet-system", "System", fleet.SystemName ?? "—", fleet.OrbitingName != null ? $"at {fleet.OrbitingName}" : "between bodies",
                    Kit.Faint, Kit.Glyph.Sun, width, clickable: fleet.SystemId != null))
            {
                _uiState.SetActiveSystem(fleet.SystemId!);
                if (fleet.OrbitingEntityId is { } orbitingId)
                    _uiState.EntityClicked(orbitingId, fleet.SystemId!, MouseButtons.Primary);
            }
            Kit.Tip("Show it on the map.");

            CommandCard(fleet.Command, "fleet-command", 0);
            HeadquartersPicker(galaxy, fleet);

            // One row per design, not per ship: "Bulwark × 8 · 3 idle". A design opens to its ships, in a box that
            // scrolls past six, so the card is the same size with eight ships or eighty.
            if (Kit.BeginCard("fleet-ships-card", padding: 14))
            {
                Kit.Label("Ships", Kit.Text, Kit.BodyPx + 1);
                var designs = ships.GroupBy(s => string.IsNullOrEmpty(s.DesignName) ? "Unknown design" : s.DesignName)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCulture).ToList();
                if (designs.Count > 1 || ships.Count > 1)
                {
                    ImGui.SameLine(0, 10);
                    Kit.Small(designs.Count == 1 ? "one design" : $"{designs.Count} designs", Kit.Faint);
                }
                foreach (var group in designs)
                {
                    var members = group.ToList();
                    if (members.Count == 1)
                    {
                        ShipTile(fleet, members[0]);
                        continue;
                    }
                    bool open = _openDesigns.Contains(group.Key);
                    var size = new Vector2(ImGui.GetContentRegionAvail().X, 44);
                    if (Kit.BeginTile($"fd-{group.Key}", size, out var min, out _, open, null, Kit.Surface))
                    {
                        if (!_openDesigns.Remove(group.Key))
                            _openDesigns.Add(group.Key);
                    }
                    var dl = ImGui.GetWindowDrawList();
                    Kit.DrawGlyph(dl, open ? Kit.Glyph.Down : Kit.Glyph.ChevronRight, min + new Vector2(18, 22), 12, Kit.U32(Kit.Muted));
                    Kit.TextFit(min + new Vector2(36, 5), $"{group.Key} × {members.Count}", size.X * 0.45f, Kit.Text, Kit.BodyPx);
                    bool hasFlag = members.Any(m => m.Id == fleet.FlagshipId);
                    Kit.TextFit(min + new Vector2(36, 24), hasFlag ? "includes the flagship" : open ? "click to close" : "click for the ships",
                        size.X * 0.45f, Kit.Faint, Kit.SmallPx);
                    int idleHere = members.Count(m => !m.Automated && Idle(m));
                    int busy = members.Count - idleHere;
                    string state = idleHere == members.Count ? "all idle" : idleHere == 0 ? "all busy" : $"{busy} busy · {idleHere} idle";
                    Kit.TextFit(min + new Vector2(size.X * 0.5f, 13), state, size.X * 0.32f, idleHere == members.Count ? Kit.Faint : Kit.Muted, Kit.SmallPx + 1);
                    int noCap = members.Count(m => !m.Automated && m.NoCaptain);
                    if (noCap > 0)
                    {
                        string text = $"{noCap} no captain";
                        Kit.TextAt(min + new Vector2(size.X - 10 - Kit.Measure(text, Kit.SmallPx).X, 14), text, Kit.Warning, Kit.SmallPx);
                    }
                    Kit.EndTile(min, size);
                    if (open)
                    {
                        const float tileH = 48f;
                        float height = MathF.Min(members.Count, 6) * tileH;
                        ImGui.Indent(16);
                        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                        if (ImGui.BeginChild($"##fd-list-{group.Key}", new Vector2(0, height)))
                        {
                            foreach (var ship in members.OrderByDescending(m => m.Id == fleet.FlagshipId).ThenBy(m => m.Name, StringComparer.CurrentCulture))
                                ShipTile(fleet, ship);
                        }
                        ImGui.EndChild();
                        ImGui.PopStyleColor();
                        ImGui.Unindent(16);
                    }
                }
                if (ships.Count == 0)
                    Kit.Small("No ships yet. Drag ships onto the fleet in the list.", Kit.Faint);
            }
            Kit.EndCard();
        }

        readonly HashSet<string> _openDesigns = new();

        /// <summary>One ship of the fleet: name and design, what it is doing, and a missing captain. Click to open it.</summary>
        private void ShipTile(FleetSnapshot fleet, ShipSnapshot ship)
        {
            var size = new Vector2(ImGui.GetContentRegionAvail().X, 44);
            if (Kit.BeginTile($"fs-{ship.Id}", size, out var min, out _, false, null, Kit.Surface))
                OrderShip(ship.Id);
            var dl = ImGui.GetWindowDrawList();
            Kit.DrawGlyph(dl, Kit.Glyph.Rocket, min + new Vector2(18, 22), 14, Kit.U32(Kit.Muted));
            Kit.TextFit(min + new Vector2(36, 5), (ship.Id == fleet.FlagshipId ? "Flagship · " : "") + ship.Name, size.X * 0.45f, Kit.Text, Kit.BodyPx);
            Kit.TextFit(min + new Vector2(36, 24), string.IsNullOrEmpty(ship.DesignName) ? "" : ship.DesignName, size.X * 0.45f, Kit.Faint, Kit.SmallPx);
            string now = HasGoal(ship.Goal) ? ship.Goal!.Name : ship.Orders.FirstOrDefault(o => !o.IsFinished)?.Name ?? (ship.Automated ? "automated" : "idle");
            Kit.TextFit(min + new Vector2(size.X * 0.5f, 13), now, size.X * 0.32f, now == "idle" ? Kit.Faint : Kit.Muted, Kit.SmallPx + 1);
            if (!ship.Automated && ship.NoCaptain)
                Kit.TextAt(min + new Vector2(size.X - 10 - Kit.Measure("no captain", Kit.SmallPx).X, 14), "no captain", Kit.Warning, Kit.SmallPx);
            Kit.EndTile(min, size);
        }

        /// <summary>
        /// What the ship is, from its design: hull, drive, warp and jump, power, crew and cargo, cost. Figures the design
        /// fixes (thrust, tanks, berths, holds); fuel aboard and the like are in the tiles above.
        /// </summary>
        private void DesignCard(IClientGalaxy galaxy, ShipSnapshot ship, EntitySnapshot? subject)
        {
            if (subject == null)
                return;
            var shipView = subject.GetView<ShipView>();
            var mass = subject.GetView<MassVolumeView>();
            var thrust = subject.GetView<ThrustView>();
            var warp = subject.GetView<WarpAbilityView>();
            var power = subject.GetView<ShipPowerView>();
            var cargo = subject.GetView<CargoStorageView>();
            var fire = subject.GetView<FireControlView>();
            var design = shipView == null ? null : galaxy.ComponentDesigns?.ShipDesigns.FirstOrDefault(d => d.Id == shipView.DesignId);

            if (!Kit.BeginCard("ship-design", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Design", Kit.Text, Kit.BodyPx + 1);
            ImGui.SameLine(0, 10);
            string name = string.IsNullOrEmpty(ship.DesignName) ? "unknown design" : ship.DesignName;
            Kit.Small(design is { } d ? $"{name}, version {d.Version}" + (d.IsObsolete ? " · obsolete" : "") : name,
                design?.IsObsolete == true ? Kit.Warning : Kit.Faint);

            double dry = mass?.DryMassKg > 0 ? mass.DryMassKg : design?.MassPerUnit ?? 0;
            var groups = new List<(string Title, List<(string Label, string Value, string Tip)> Rows)>();

            var hull = new List<(string, string, string)>();
            if (dry > 0) hull.Add(("Dry mass", Stringify.Mass(dry), "Without fuel or cargo."));
            if (mass != null && mass.MassKg > dry && dry > 0) hull.Add(("Loaded", Stringify.Mass(mass.MassKg), "With the fuel and cargo aboard now."));
            if (shipView is { HullLengthM: > 0 }) hull.Add(("Size", $"{shipView.HullLengthM:0.#} × {shipView.HullWidthM:0.#} m", "Hull length and width."));
            if (shipView != null) hull.Add(("Armor", ArmorLabel.Of(shipView.ArmorThicknessMm, shipView.ArmorTopBottomMm), "Armor plate thickness. The sides include the bow and stern."));
            if (shipView is { TotalComponents: > 0 }) hull.Add(("Components", $"{shipView.TotalComponents}", ""));
            groups.Add(("Hull", hull));

            var drive = new List<(string, string, string)>();
            if (thrust != null && thrust.ThrustNewtons > 0)
            {
                drive.Add(("Thrust", Stringify.Thrust(thrust.ThrustNewtons), ""));
                double loaded = mass?.MassKg > 0 ? mass.MassKg : dry;
                if (loaded > 0)
                    drive.Add(("Acceleration", $"{thrust.ThrustNewtons / loaded:0.##} m/s²",
                        $"Thrust over the mass aboard now (fuel and cargo included)" + (dry > 0 ? $"; {thrust.ThrustNewtons / dry:0.#} m/s² empty." : ".")));
                drive.Add(("Exhaust", Stringify.Velocity(thrust.ExhaustVelocityMps), "Exhaust velocity: the higher, the more Δv from each kilogram of fuel."));
                if (thrust.MaxDeltaVMps > 0) drive.Add(("Δv, full", Stringify.Velocity(thrust.MaxDeltaVMps), "Δv on full tanks with no cargo."));
                if (thrust.FuelCapacityKg > 0) drive.Add(("Tanks", Stringify.Mass(thrust.FuelCapacityKg) + (thrust.FuelName.Length > 0 ? $" {thrust.FuelName}" : ""), ""));
            }
            else
                drive.Add(("Drive", "none", "No engines: it moves only by warp, or not at all."));
            groups.Add(("Drive", drive));

            var ftl = new List<(string, string, string)>();
            ftl.Add(("Warp", warp != null && warp.MaxSpeedMps > 0 ? Stringify.Velocity(warp.MaxSpeedMps) : "none", "Top warp speed."));
            if (ship.JumpDrive is { } jump)
                ftl.Add(("Jump", jump.MaxJumpMassKg >= double.MaxValue / 2 ? "any mass" : $"up to {Stringify.Mass(jump.MaxJumpMassKg)}",
                    $"Heaviest hull the drives can take through; one jump of this ship takes {Stringify.Energy(jump.EnergyForJumpKJ)}."));
            else
                ftl.Add(("Jump", "none", "No jump drive."));
            groups.Add(("Warp and jump", ftl));

            var energy = new List<(string, string, string)>();
            if (power != null)
            {
                energy.Add(("Generation", Stringify.Power(power.Generation_kW), "What the sources give now."));
                energy.Add(("Needs", Stringify.Power(ShipPowerTotals.PotentialLoad_kW(power)), "Every load at its nameplate, life support included."));
                energy.Add(("Batteries", power.StoreMax_kJ > 0 ? Stringify.Energy(power.StoreMax_kJ, "0.#") : "none", ""));
            }
            else
                energy.Add(("Power", "none", ""));
            groups.Add(("Power", energy));

            var people = new List<(string, string, string)>();
            if (ship.CrewRequired > 0 || ship.CrewBerths > 0)
            {
                people.Add(("Crew", $"{ship.CrewRequired:N0} needed", ""));
                people.Add(("Berths", $"{ship.CrewBerths:N0}", "Bunks for crew."));
                if (ship.OfficerSlots > 0) people.Add(("Officers", $"{ship.OfficerSlots}", "Officer seats (a captain's chair is one)."));
            }
            else
                people.Add(("Crew", "automated", "No bridge: it runs without crew and takes no orders."));
            if (cargo != null)
                foreach (var store in cargo.Stores)
                    people.Add((store.TypeName.Replace(" Storage", ""), Stringify.Volume(store.MaxVolume), "Hold volume."));
            groups.Add(("Crew and holds", people));

            var other = new List<(string, string, string)>();
            if (fire != null && fire.Weapons.Count > 0) other.Add(("Weapons", $"{fire.Weapons.Count}", string.Join(", ", fire.Weapons.Select(w => w.Name).Distinct())));
            if (ship.CanGeoSurvey || ship.CanGravSurvey)
                other.Add(("Surveys", ship.CanGeoSurvey && ship.CanGravSurvey ? "geo and grav" : ship.CanGeoSurvey ? "geo" : "grav", ""));
            if (ship.CanMineAsteroids) other.Add(("Mining", "asteroids", ""));
            if (ship.HasConstructionBay) other.Add(("Construction", "bay", "Can build or bootstrap a colony."));
            if (design != null)
            {
                if (design.CreditCost > 0) other.Add(("Cost", Stringify.Money((decimal)design.CreditCost, 0), "Credits to build one."));
                if (design.IndustryPoints > 0) other.Add(("Build", $"{design.IndustryPoints:N0} points", "Industry points to build one."));
            }
            if (other.Count > 0)
                groups.Add(("Role and cost", other));

            // Groups side by side, as many as fit.
            float avail = ImGui.GetContentRegionAvail().X;
            int perRow = Math.Clamp((int)(avail / 220f), 1, groups.Count);
            float colW = (avail - (perRow - 1) * 16) / perRow;
            for (int i = 0; i < groups.Count; i += perRow)
            {
                float top = ImGui.GetCursorPosY();
                float bottom = top;
                float left = ImGui.GetCursorPosX();
                for (int j = 0; j < perRow && i + j < groups.Count; j++)
                {
                    var (title, rows) = groups[i + j];
                    ImGui.SetCursorPos(new Vector2(left + j * (colW + 16), top));
                    ImGui.BeginGroup();
                    Kit.Small(title.ToUpperInvariant(), Kit.Faint);
                    foreach (var (label, value, tip) in rows)
                    {
                        var p = ImGui.GetCursorScreenPos();
                        Kit.TextAt(p, label, Kit.Muted, Kit.SmallPx + 1);
                        float vw = Kit.Measure(value, Kit.SmallPx + 1).X;
                        Kit.TextAt(p + new Vector2(colW - vw, 0), value, value == "none" ? Kit.Faint : Kit.Text, Kit.SmallPx + 1);
                        ImGui.Dummy(new Vector2(colW, Kit.SmallPx + 6));
                        if (tip.Length > 0)
                            Kit.Tip(tip);
                    }
                    ImGui.EndGroup();
                    bottom = MathF.Max(bottom, ImGui.GetItemRectMax().Y - ImGui.GetWindowPos().Y + ImGui.GetScrollY());
                }
                // Move below the tallest group with an item, so the card grows to it.
                ImGui.SetCursorPos(new Vector2(left, bottom + 4));
                ImGui.Dummy(new Vector2(1, 6));
            }
            Kit.EndCard();
        }

        /// <summary>
        /// The fleet's headquarters: a station or ship of ours in its system with a Flag Bridge, whose Flag Officer runs the fleet when
        /// its flagship has none. Not drawn with nothing to pick.
        /// </summary>
        private void HeadquartersPicker(IClientGalaxy galaxy, FleetSnapshot fleet)
        {
            static IEnumerable<ShipSnapshot> Ships(IEnumerable<FleetSnapshot> fleets) => fleets.SelectMany(f => f.Ships.Concat(Ships(f.SubFleets)));
            var holders = galaxy.UnattachedShips.Concat(Ships(galaxy.Fleets))
                .Where(s => s.Command.FlagHolderId == s.Id && s.SystemId == fleet.SystemId).OrderBy(s => s.Name, StringComparer.CurrentCulture).ToList();
            int? current = fleet.Command.HeadquartersId;
            if (holders.Count == 0 && current == null)
                return;
            Kit.Label("Headquarters", Kit.Muted, Kit.SmallPx + 1);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(260f);
            if (ImGui.BeginCombo("##fleet-hq", current == null ? "none" : fleet.Command.HeadquartersName ?? "#" + current))
            {
                if (ImGui.Selectable("none##hq-none", current == null))
                    SubmitFleetCommand(new SetFleetHeadquartersCommand(fleet.Id, -1));
                foreach (var ship in holders)
                    if (ImGui.Selectable($"{ship.Name} · {ship.Command.FlagOfficerName ?? "no Flag Officer"}##hq-{ship.Id}", ship.Id == current))
                        SubmitFleetCommand(new SetFleetHeadquartersCommand(fleet.Id, ship.Id));
                ImGui.EndCombo();
            }
            Kit.Tip("The station or ship whose Flag Bridge runs this fleet when the flagship has no working one.");
        }

        /// <summary>Command: the level in words, the reach, what limits it, and the flag bridge with its officer.</summary>
        private void CommandCard(CommandView? command, string id, float width)
        {
            if (command == null || string.IsNullOrEmpty(command.Level))
                return;
            if (Kit.BeginCard(id, width: width, padding: 14))
            {
                Kit.Label("Command", Kit.Text, Kit.BodyPx + 1);
                ImGui.Columns(2, "##" + id + "-cols", false);
                ImGui.SetColumnWidth(0, 110f);
                DisplayCommandRows(command);
                ImGui.Columns(1);
            }
            Kit.EndCard();
        }
    }
}
