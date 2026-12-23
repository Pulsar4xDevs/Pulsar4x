using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the solar-mounts-layout-1219 job's shots in the ship designer's layout editor (<see cref="SolarMountsScript"/>):
        /// the Early Tech start's Newton Tug and Starship with their pair of half-size solar panels on the hull's spine (dorsal and
        /// ventral, the default), the Starship with the pair switched to the sides by the Mount button's call (the panel selected so
        /// the button shows), and a Starship with its fuel tank moved to the top of the parts list and laid out again (Auto-Layout:
        /// the tank still goes aft against the engines, the panels mid-tank). Each as the plan and the 3D view from iso, iso from
        /// below, the side, the bow, the stern, above and below.
        /// </summary>
        public const string SolarMountsFlag = "--dev-autotest-solar-mounts";

        /// <summary>As <see cref="SolarMountsFlag"/>, the Warp Tech start's Sanctum Adroit Gunship (lasers on its sides) and Sensor Sat (no fuel tank: amidships).</summary>
        public const string SolarMountsWarpFlag = "--dev-autotest-solar-mounts-warp";

        static bool SolarMountsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, SolarMountsFlag, StringComparison.OrdinalIgnoreCase)
                                                                               || string.Equals(a, SolarMountsWarpFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> SolarMountsScript()
        {
            bool warp = Environment.GetCommandLineArgs().Any(a => string.Equals(a, SolarMountsWarpFlag, StringComparison.OrdinalIgnoreCase));
            string scenario = warp ? "Pulsar4x.Scenario.WarpTechStart" : "Pulsar4x.Scenario.EarlyTech";
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {scenario}");
            var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var data = game.StartingGameData;
            var window = Designer3DAutotestWindow.GetInstance();
            window.SetActive();

            var variants = warp
                ? new List<(string Ship, string Mode)> { ("Sanctum Adroit Gunship", "spine"), ("Sensor Sat", "spine") }
                : new List<(string Ship, string Mode)> { ("Newton Tug", "spine"), ("Starship", "spine"), ("Starship", "side"), ("Starship", "autolayout") };
            foreach (var (ship, mode) in variants)
            {
                var faction = game.Factions.Values.First(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.ShipDesigns.Values.Any(d => d.Name == ship));
                if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var design = info.ShipDesigns.Values.First(d => d.Name == ship).Clone(info);
                if (mode == "autolayout")
                {
                    // The player drags the fuel tank to the top of the parts list, then presses Auto-Layout.
                    int tank = design.Components.FindIndex(c => ShipDesignLayout.CategoryOf(c.design) == CoreCategory.Fuel);
                    var row = design.Components[tank];
                    design.Components.RemoveAt(tank);
                    design.Components.Insert(0, row);
                    design.Layout = null;
                }
                design.Recalculate(info);
                design.GetOrCreateLayout(data);
                if (mode == "autolayout")
                    design.Relayout(data);
                var inputs = ShipDesignLayout.SlotInputs(design, data);
                var panels = inputs.Where(i => i.Category == CoreCategory.Solar).Select(i => i.SlotId).ToList();
                if (mode == "side")
                    Log($"side: the Mount button's switch {(ShipDesignLayout.MountOnSpine(design, panels[0], false, data) ? "done" : "FAILED")}");
                string name = $"{ship.Split(' ').Last().ToLowerInvariant()}-{mode}";
                var layout = design.Layout!;
                Log(FormattableString.Invariant($"{name}: solar area {ShipDesign.GetSolarCollectionArea(design.Components):0.##} m2, hull D {layout.SliceDepthM * 4 / Math.PI:0.00} m"));
                var fuel = inputs.Where(i => i.Category == CoreCategory.Fuel).Select(i => layout.Find(i.SlotId)!).ToList();
                var engines = inputs.Where(i => i.Category == CoreCategory.Engines).Select(i => layout.Find(i.SlotId)!).ToList();
                if (fuel.Count > 0)
                    Log(FormattableString.Invariant($"{name}: fuel tanks x {fuel.Min(f => f.RectM.MinX):0.00}..{fuel.Max(f => f.RectM.MaxX):0.00} (mid {(fuel.Min(f => f.RectM.MinX) + fuel.Max(f => f.RectM.MaxX)) / 2:0.00}), engines fore end x {engines.Select(e => e.RectM.MaxX).DefaultIfEmpty(double.NaN).Max():0.00}"));
                var internals = inputs.Where(i => LayoutRules.ClassifyKind(i) == LayoutMountKind.Internal).Select(i => layout.Find(i.SlotId)!)
                    .OrderByDescending(s => s.RectM.Centre.X).Select(s => s.SlotId.Split(':').Last());
                Log($"{name}: internal spine fore to aft: {string.Join(", ", internals)}");
                foreach (var p in layout.Slots.Where(s => panels.Contains(s.SlotId)))
                    Log(FormattableString.Invariant($"{name}: panel {p.SlotId} at x {p.RectM.Centre.X:0.00} y {p.RectM.Centre.Y:0.00} z {p.ZM:0.00} h {p.HeightM:0.00} rot {p.RotationDeg} mount {p.Spine} twin {ShipDesignLayout.MirrorTwinOf(layout, p.SlotId)}"));
                var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
                foreach (var p in layout.Slots.Where(s => s.OnSpine))
                {
                    var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == p.SlotId).ToList();
                    double top = ShipSceneBuilder.HullTopAt(scene.Hull!, p.RectM.MinX, p.RectM.MaxX);
                    double gap = solids.Min(v => Math.Abs(v.CenterM.Z) - v.HalfExtentsM.Z) - top;
                    double reach = solids.Max(v => Math.Abs(v.CenterM.Z) + v.HalfExtentsM.Z);
                    Log(FormattableString.Invariant($"{name}: {p.Spine} {p.SlotId} root {gap:0.000} m off the hull ({top:0.00} m high there), tip {reach:0.00} m from the centre plane"));
                }
                var inside = layout.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
                var poke = HullPokeThrough.Measure(scene, inside);
                Log($"{name}: {poke.Count} parts poke through the hull" + string.Concat(poke.Select(p => FormattableString.Invariant($" {p.SlotId} {p.DepthM:0.000} m"))));
                var check = design.ValidateLayout(data);
                Log($"{name}: layout errors: {check.Errors.Count}" + string.Concat(check.Errors.Select(e => $"; {e.Code} {e.SlotId}"))
                    + $"; warnings: {check.Warnings.Count}" + string.Concat(check.Warnings.Select(e => $"; {e.Code} {e.SlotId}")));

                window.ShowPlan(design, data, info);
                window.Editor.SelectedSlotId = mode == "side" ? panels[0] : null;
                window.Editor.AutotestShow2D();
                yield return SettleFrames;
                Shot($"{name}-2d");
                yield return 2;
                window.Editor.AutotestShow3D();
                yield return SettleFrames;
                var view = window.Editor.AutotestView3D;
                foreach (var (shot, yaw, pitch, alpha) in new[]
                         {
                             ("iso", 215f, 25f, 0.9f), ("iso-below", 215f, -25f, 0.9f), ("side", 270f, 3f, 0.9f),
                             ("bow", 0f, 3f, 0.9f), ("stern", 180f, 3f, 0.9f), ("above", 270f, 89f, 0.9f), ("below", 270f, -89f, 0.9f),
                         })
                {
                    view.HullAlpha = alpha;
                    view.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"{name}-3d-{shot}");
                    yield return 2;
                }
            }
        }
    }
}
