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
    /// The Launch function (docs/design/ui-launch-window.md): one place at a time, the finished hulls waiting to leave its
    /// yards, its launch pads and what is on them, what sets the largest ship it launches, and the Spaceport's launch fuel
    /// and look. Building the hulls is <see cref="ProductionPanel"/>. Drawn with <see cref="Kit"/>.
    /// </summary>
    public class LaunchPanel : UniquePulsarGuiWindow<LaunchPanel>
    {
        internal const string Title = "Launch";

        /// <summary>One colony (or ship) of yours that launches ships, or has hulls that wait to be launched.</summary>
        sealed record Place(string SystemId, string SystemName, EntitySnapshot Entity, IndustryView Industry)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public List<YardHullView> Hulls { get; } = HullsAt(Industry);
        }

        static readonly (SpaceportStyle Style, string Name, string Tip)[] SpaceportStyles =
        {
            (SpaceportStyle.Runway, "Runway", "Winged shuttles launch from the pad and glide home to a runway."),
            (SpaceportStyle.CatchTower, "Catch tower", "Reusable rockets launch from the pad; shuttle and booster come back to the tower's arms."),
        };

        int? _entityId;

        private LaunchPanel() { }

        internal static LaunchPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<LaunchPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new LaunchPanel());
        }

        /// <summary>Open the panel on a place, or keep the last one when none is given.</summary>
        internal void Open(int? entityId)
        {
            if (entityId is { } id)
                _entityId = id;
            SetActive(true);
        }

        /// <summary>The finished hulls in a place's yards.</summary>
        internal static List<YardHullView> HullsAt(IndustryView industry) => industry.ProductionLines.SelectMany(l => l.Hulls).ToList();

        /// <summary>The place has something to show here: pads, a Spaceport, a yard on the ground that needs them, or a hull that waits.</summary>
        internal static bool Launches(IndustryView? industry)
            => industry != null && (industry.Pads.Count > 0 || industry.SpaceportFuel != null
                || industry.LaunchLimit is { OnSurface: true, HasGroundYard: true } || HullsAt(industry).Count > 0);

        /// <summary>A pad with a ship on it that cannot go.</summary>
        internal static bool Held(LaunchPadStateView pad) => !pad.Free && (pad.Reason.Length > 0 || pad.FundsReason.Length > 0);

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
            Kit.Title(Title, Kit.HeroPx);
            var places = Places(galaxy);
            if (places.Count == 0)
            {
                Kit.Empty("launch-none", Kit.Glyph.Launch, "Nothing of yours launches ships yet",
                    "A ship built on the ground needs a launch pad to reach orbit. Build a Spaceport at a colony.", height: 140);
                return;
            }

            var place = places.FirstOrDefault(p => p.Entity.Id == _entityId) ?? places[0];
            bool manySystems = places.Select(p => p.SystemId).Distinct().Count() > 1;
            var options = places.Select(p => Option(p, galaxy, manySystems)).ToList();
            if (PlaceSwitcher.Draw("launch-place", options, place.Entity.Id, out int chosen, "place", "places", "launch-location"))
                place = places.FirstOrDefault(p => p.Entity.Id == chosen) ?? place;
            _entityId = place.Entity.Id;
            ImGui.Dummy(new Vector2(0, 2));
            Headlines(place);

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##launch-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                Hulls(place);
                Pads(place.Industry);
                ShipSize(place.Industry);
                LaunchFuel(place.Entity.Id, place.Industry.SpaceportFuel, place.Entity.GetView<ColonyView>()?.SpaceportStyle ?? default);
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        // ---- Places --------------------------------------------------------------------------------------------------

        private static List<Place> Places(IClientGalaxy galaxy)
        {
            var list = new List<Place>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation == OwnerRelation.Owned && e.GetView<IndustryView>() is { } industry && Launches(industry))
                        list.Add(new Place(summary.SystemId, summary.Name, e, industry));
                }
            }
            return list.OrderBy(p => p.SystemName, StringComparer.CurrentCulture)
                .ThenBy(p => p.Entity.Kind == BodyKind.Ship)
                .ThenBy(p => p.Name, StringComparer.CurrentCulture)
                .ToList();
        }

        private static PlaceOption Option(Place p, IClientGalaxy galaxy, bool manySystems)
        {
            string where = PlaceSwitcher.Where(galaxy, p.SystemId, p.Entity, p.SystemName, manySystems) ?? "";
            bool colony = p.Entity.Kind == BodyKind.Colony;
            string group = colony ? "Colonies" : "Ships";
            var glyph = colony ? Kit.Glyph.Globe : Kit.Glyph.Rocket;
            int held = p.Industry.Pads.Count(Held);
            if (held > 0)
                return new PlaceOption(p.Entity.Id, p.Name, group, where, held, Kit.Danger, held == 1 ? "1 launch is held" : $"{held} launches are held", glyph);
            int stuck = p.Hulls.Count(h => h.Reason.Length > 0);
            if (stuck > 0)
                return new PlaceOption(p.Entity.Id, p.Name, group, where, stuck, Kit.Warning, stuck == 1 ? "1 hull cannot launch" : $"{stuck} hulls cannot launch", glyph);
            return new PlaceOption(p.Entity.Id, p.Name, group, where, Glyph: glyph);
        }

        // ---- Headlines -----------------------------------------------------------------------------------------------

        private static void Headlines(Place place)
        {
            var industry = place.Industry;
            var pads = industry.Pads;
            var hulls = place.Hulls;
            bool inOrbit = industry.LaunchLimit is { OnSurface: false };
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 700 ? 4 : 2;
            float width = (avail - (columns - 1) * 10) / columns;

            int held = pads.Count(Held);
            bool outOfReach = pads.Count > 0 && pads.All(p => !p.ReachesOrbit);
            Kit.StatTile("kpi-pads", "Launch pads", pads.Count == 0 ? "none" : $"{pads.Count(p => p.Free)} of {pads.Count} free",
                pads.Count == 0 ? inOrbit ? "hulls go straight into orbit" : "hulls cannot leave the yard"
                    : held > 0 ? held == 1 ? "a launch is held" : $"{held} launches are held" : outOfReach ? "cannot reach low orbit" : "ready",
                held > 0 || outOfReach ? Kit.Danger : pads.Count == 0 && !inOrbit ? Kit.Warning : Kit.Teal, Kit.Glyph.Launch, width);
            Kit.Tip("Each pad launches one ship at a time.");
            ImGui.SameLine(0, 10);

            var stuck = hulls.FirstOrDefault(h => h.Reason.Length > 0);
            Kit.StatTile("kpi-hulls", "Waiting to launch", hulls.Count == 0 ? "nothing" : hulls.Count == 1 ? "1 hull" : $"{hulls.Count} hulls",
                hulls.Count == 0 ? "no finished hull in the yards" : stuck?.Reason ?? "next on a free pad",
                stuck != null ? Kit.Danger : hulls.Count > 0 ? Kit.Accent : Kit.Faint, Kit.Glyph.Rocket, width);
            Kit.Tip(stuck?.Reason ?? "Finished hulls wait in the yard until a pad is free.");
            if (columns == 4) ImGui.SameLine(0, 10);

            var limit = industry.LaunchLimit;
            Kit.StatTile("kpi-size", "Largest ship from here", limit == null ? "none" : limit.OnSurface ? LaunchLimitUi.Largest(limit) : "no limit",
                limit == null ? "" : limit.OnSurface ? LaunchLimitUi.LargestNote(limit) : "no surface cap in orbit",
                limit is { OnSurface: true, Largest_kg: <= 0 } ? Kit.Warning : Kit.Success, Kit.Glyph.Up, width);
            Kit.Tip(limit == null ? "" : LaunchLimitUi.Tip(limit));
            ImGui.SameLine(0, 10);

            var fuel = industry.SpaceportFuel;
            bool empty = fuel is { Available_kg: <= 0 };
            Kit.StatTile("kpi-fuel", "Launch fuel in store", fuel == null ? "none" : $"{fuel.Available_kg / 1000:N0} tonnes",
                fuel == null ? "no Spaceport on the ground" : empty ? $"no {fuel.FuelName}: nothing launches" : fuel.FuelName,
                empty ? Kit.Danger : Kit.Faint, Kit.Glyph.Box, width);
        }

        // ---- What waits, and the pads --------------------------------------------------------------------------------

        private static void Hulls(Place place)
        {
            if (place.Hulls.Count == 0)
                return;
            Kit.Eyebrow($"Finished hulls waiting to launch · {place.Hulls.Count}");
            if (Kit.BeginCard("hulls", place.Hulls.Any(h => h.Reason.Length > 0) ? Kit.Warning : Kit.Accent))
            {
                foreach (var hull in place.Hulls)
                {
                    // The reason goes under the name, wrapped: it can be a few sentences.
                    bool stuck = hull.Reason.Length > 0;
                    var colour = stuck ? Kit.Danger : Kit.Success;
                    Kit.Icon(Kit.Glyph.Rocket, colour, 14);
                    ImGui.SameLine(0, 10);
                    ImGui.BeginGroup();
                    Kit.Label($"{hull.Name}  ({hull.DesignName}, {Mass(hull.Mass)})");
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                    Kit.Wrapped(stuck ? hull.Reason : "Goes on the next free pad.", colour, Kit.SmallPx);
                    ImGui.EndGroup();
                }
            }
            Kit.EndCard();
        }

        private static void Pads(IndustryView industry)
        {
            var pads = industry.Pads;
            bool inOrbit = industry.LaunchLimit is { OnSurface: false };
            if (pads.Count == 0 && inOrbit)
                return;
            Kit.Eyebrow($"Launch pads · {pads.Count}");
            if (pads.Count == 0)
            {
                Kit.Callout("no-pads", Kit.Glyph.Warning, Kit.Warning, "No launch pad", "A finished hull cannot leave the yard. Build a Spaceport here.", null);
                return;
            }
            Kit.Small("A finished hull waits in the yard until a free pad lifts it, burning the pad's fuel.", Kit.Faint);
            float avail = ImGui.GetContentRegionAvail().X;
            int columns = Math.Max(1, (int)((avail + 10) / 260));
            float tileW = (avail - (columns - 1) * 10) / columns;
            for (int i = 0; i < pads.Count; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, 10);
                PadTile(pads[i], i, tileW);
            }
        }

        private static void PadTile(LaunchPadStateView pad, int index, float width)
        {
            var size = new Vector2(width, 128);
            Vector4 light;
            string status;
            if (!pad.ReachesOrbit) { light = Kit.Danger; status = "cannot reach low orbit"; }
            else if (pad.Free) { light = Kit.Success; status = "ready for the next hull"; }
            else if (pad.FundsReason.Length > 0) { light = Kit.Danger; status = pad.FundsReason; }
            else if (pad.Reason.Length > 0) { light = Kit.Danger; status = pad.Reason; }
            else if (pad.CrewShort) { light = Kit.Warning; status = "launching short of crew"; }
            else { light = Kit.Accent; status = "launching"; }
            Kit.BeginTile("##pad-" + index, size, out var min, out _);
            var dl = ImGui.GetWindowDrawList();
            // The pad seen from above: a ring with a status light in its middle.
            var c = min + new Vector2(30, 30);
            dl.AddCircle(c, 16, Kit.U32(Kit.Alpha(light, 0.6f)), 32, 2f);
            dl.AddCircle(c, 10, Kit.U32(Kit.Alpha(light, 0.3f)), 32, 1.5f);
            dl.AddCircleFilled(c, 5, Kit.U32(light));
            Kit.TextAt(min + new Vector2(56, 14), $"Launch pad {index + 1}", Kit.Text, Kit.BodyPx + 1);
            Kit.TextAt(min + new Vector2(56, 33), pad.LaunchFuel.Length > 0 ? "burns " + pad.LaunchFuel : "launch pad", Kit.Faint, Kit.SmallPx);
            Kit.TextAt(min + new Vector2(16, 58), Mass(pad.MaxTonnage), Kit.Text, Kit.HeroPx);
            Kit.TextFit(min + new Vector2(16, 86), pad.Free ? "the most it lifts · empty" : $"lifts · {pad.ShipName} ({Mass(pad.ShipMass)})", width - 30, Kit.Faint, Kit.SmallPx);
            Kit.TextFit(min + new Vector2(16, 102), status, width - 30, light, Kit.SmallPx);
            Kit.EndTile(min, size);
            Kit.Tip(pad.CrewShort ? pad.CrewWarning : status);
        }

        // ---- Ship size -----------------------------------------------------------------------------------------------

        /// <summary>What sets the heaviest ship this place builds and launches: the climb, the ground slips and the pads.</summary>
        private static void ShipSize(IndustryView industry)
        {
            if (industry.LaunchLimit is not { } limit)
                return;
            Kit.Eyebrow("What limits ship size");
            if (!limit.OnSurface)
            {
                Kit.Small(LaunchLimitUi.NoSurfaceCap);
                return;
            }
            string tip = LaunchLimitUi.Tip(limit);
            string most = "at most " + LaunchLimitUi.Tonnes(limit.BodyCap_kg);
            var cap = LaunchLimitUi.Limiting(limit);
            bool slipCaps = cap == LaunchLimitUi.Cap.Slip, padsCap = cap == LaunchLimitUi.Cap.Pads;
            float w = (ImGui.GetContentRegionAvail().X - 20) / 3f;
            // The slip and the pads side by side, the one that caps ship size in the warning colour.
            Kit.StatTile("limit-slip", "Ground slips hold", limit.HasGroundYard ? LaunchLimitUi.Tonnes(limit.Slip_kg) : "no yard",
                slipCaps ? "limits ship size here" : $"{most} on {limit.BodyName}", slipCaps ? Kit.Warning : Kit.Faint, Kit.Glyph.Wrench, w,
                valueColour: slipCaps ? Kit.Warning : null);
            Kit.Tip(tip);
            ImGui.SameLine(0, 10);
            Kit.StatTile("limit-pad", "Launch pads lift", limit.Pad_kg > 0 ? LaunchLimitUi.Tonnes(limit.Pad_kg) : "no pad",
                !limit.ReachesOrbit ? "cannot reach low orbit" : padsCap ? "limits ship size here" : $"{most} from {limit.BodyName}",
                !limit.ReachesOrbit ? Kit.Danger : padsCap ? Kit.Warning : Kit.Faint, Kit.Glyph.Up, w,
                valueColour: padsCap ? Kit.Warning : null);
            Kit.Tip(tip);
            ImGui.SameLine(0, 10);
            Kit.StatTile("limit-climb", "Climb to orbit", LaunchLimitUi.Speed(limit.ClimbDv_mps), $"x{LaunchLimitUi.Factor(limit)} the Earth rating",
                Kit.Faint, Kit.Glyph.Globe, w);
            Kit.Tip(tip);
        }

        // ---- The Spaceport's options ---------------------------------------------------------------------------------

        /// <summary>
        /// The Spaceport's launch fuel (ADA-352): which propellant lifts cargo and ships to low orbit, and what it burns a tonne,
        /// up and down. A faster exhaust burns less (the rocket equation). And how the Spaceport looks on the map.
        /// </summary>
        private static void LaunchFuel(int colonyId, SpaceportFuelView? fuel, SpaceportStyle style)
        {
            if (fuel == null)
                return;
            Kit.Eyebrow("Spaceport");
            if (!Kit.BeginCard("launch-fuel", padding: 14))
            {
                Kit.EndCard();
                return;
            }
            Kit.Label("Launch fuel", Kit.Text, Kit.BodyPx + 1);
            Kit.Small("What the Spaceport burns to lift cargo and ships to low orbit, and to land cargo.", Kit.Faint);
            bool first = true;
            foreach (var option in fuel.Options)
            {
                if (!first) ImGui.SameLine(0, 6);
                first = false;
                if (Kit.Chip($"{option.Name}##launch-fuel-{option.FuelId}", option.FuelId == fuel.FuelId) && option.FuelId != fuel.FuelId)
                    _uiState.GameClient?.SubmitCommandAsync(new SetSpaceportFuelCommand(colonyId, option.FuelId));
                Kit.Tip($"Exhaust {option.ExhaustVelocity_mps:N0} m/s: burns {option.UpKgPerKg * 1000:N0} kg a tonne lifted to low orbit.");
            }
            float w = (ImGui.GetContentRegionAvail().X - 10) / 2f;
            Kit.StatTile("fuel-up", "Up to orbit", $"{fuel.UpKgPerKg * 1000:N0} kg a tonne", $"{fuel.UpDv_mps:N0} m/s of Δv", Kit.Faint, Kit.Glyph.Up, w);
            ImGui.SameLine(0, 10);
            Kit.StatTile("fuel-down", "Down to the ground", $"{fuel.DownKgPerKg * 1000:N0} kg a tonne",
                fuel.Aerobraking ? $"{fuel.DownDv_mps:N0} m/s, the air brakes the rest" : $"{fuel.DownDv_mps:N0} m/s, a powered landing", Kit.Faint, Kit.Glyph.Down, w);

            Kit.Rule(4);
            Kit.Label("Spaceport look", Kit.Text, Kit.BodyPx + 1);
            first = true;
            foreach (var (option, name, tip) in SpaceportStyles)
            {
                if (!first) ImGui.SameLine(0, 6);
                first = false;
                if (Kit.Chip($"{name}##spaceport-style-{option}", option == style) && option != style)
                    _uiState.GameClient?.SubmitCommandAsync(new SetSpaceportStyleCommand(colonyId, option));
                Kit.Tip(tip + " Looks only: cost, throughput, range and fuel are the same.");
            }
            Kit.EndCard();
        }

        static string Mass(double kg) => Stringify.Mass(kg, "0.#");
    }
}
