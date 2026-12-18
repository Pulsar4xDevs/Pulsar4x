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
        /// With <see cref="Flag"/>: the solar-panels-1219 job's shots in the ship designer's layout editor (<see cref="SolarPanelsScript"/>):
        /// the Early Tech start's Starship and Newton Tug with their mirrored pair of half-size solar panels on the sides, then the
        /// Starship with the pair mounted ventrally (the plan's dashed outline and V badge, the panel selected so its Mount button
        /// shows), each as the plan and the 3D view from iso, iso from below, each side, the bow and the stern.
        /// </summary>
        public const string SolarPanelsFlag = "--dev-autotest-solar-panels";

        /// <summary>As <see cref="SolarPanelsFlag"/>, the Warp Tech start's Sanctum Adroit Gunship (lasers on its sides), side-mounted and ventral.</summary>
        public const string SolarPanelsWarpFlag = "--dev-autotest-solar-panels-warp";

        static bool SolarPanelsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, SolarPanelsFlag, StringComparison.OrdinalIgnoreCase)
                                                                               || string.Equals(a, SolarPanelsWarpFlag, StringComparison.OrdinalIgnoreCase));

        IEnumerable<int> SolarPanelsScript()
        {
            bool warp = Environment.GetCommandLineArgs().Any(a => string.Equals(a, SolarPanelsWarpFlag, StringComparison.OrdinalIgnoreCase));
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
            if (_state.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var data = game.StartingGameData;
            var window = Designer3DAutotestWindow.GetInstance();
            window.SetActive();

            var variants = warp
                ? new List<(string Ship, bool Ventral)> { ("Sanctum Adroit Gunship", false), ("Sanctum Adroit Gunship", true) }
                : new List<(string Ship, bool Ventral)> { ("Starship", false), ("Newton Tug", false), ("Starship", true) };
            foreach (var (ship, ventral) in variants)
            {
                var faction = game.Factions.Values.First(f => f.TryGetDataBlob<FactionInfoDB>(out var i) && i.ShipDesigns.Values.Any(d => d.Name == ship));
                var info = faction.GetDataBlob<FactionInfoDB>();
                var design = info.ShipDesigns.Values.First(d => d.Name == ship).Clone(info);
                design.Recalculate(info);
                design.GetOrCreateLayout(data);
                var inputs = ShipDesignLayout.SlotInputs(design, data);
                var panels = inputs.Where(i => i.Category == CoreCategory.Solar).Select(i => i.SlotId).ToList();
                if (ventral)
                    ShipDesignLayout.MountVentral(design, panels[0], true, data);
                string name = $"{ship.Split(' ').Last().ToLowerInvariant()}-{(ventral ? "ventral" : "sides")}";
                var layout = design.Layout!;
                Log(FormattableString.Invariant($"{name}: solar area {ShipDesign.GetSolarCollectionArea(design.Components):0.##} m2, hull D {layout.SliceDepthM * 4 / Math.PI:0.00} m"));
                foreach (var p in layout.Slots.Where(s => panels.Contains(s.SlotId)))
                    Log(FormattableString.Invariant($"{name}: panel {p.SlotId} at x {p.RectM.Centre.X:0.00} y {p.RectM.Centre.Y:0.00} z {p.ZM:0.00} rot {p.RotationDeg} ventral {p.Ventral} twin {ShipDesignLayout.MirrorTwinOf(layout, p.SlotId)}"));
                var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
                foreach (var p in layout.Slots.Where(s => s.Ventral))
                {
                    var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == p.SlotId).ToList();
                    // The hull's half-height at each solid's station (between the two stations round it), against the solid's top.
                    var st = scene.Hull!.Stations;
                    double Belly(double x)
                    {
                        int i = Math.Clamp(st.ToList().FindIndex(h => h.XM >= x), 1, st.Count - 1);
                        double t = st[i].XM > st[i - 1].XM ? Math.Clamp((x - st[i - 1].XM) / (st[i].XM - st[i - 1].XM), 0, 1) : 1;
                        return st[i - 1].HalfHeightM + (st[i].HalfHeightM - st[i - 1].HalfHeightM) * t;
                    }
                    double gap = solids.Min(v => -Belly(v.CenterM.X) - (v.CenterM.Z + v.HalfExtentsM.Z));
                    Log(FormattableString.Invariant($"{name}: ventral {p.SlotId} hangs {gap:0.000} m below the hull's underside at its least"));
                }
                var inside = layout.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet(StringComparer.Ordinal);
                var poke = HullPokeThrough.Measure(scene, inside);
                Log($"{name}: {poke.Count} parts poke through the hull" + string.Concat(poke.Select(p => FormattableString.Invariant($" {p.SlotId} {p.DepthM:0.000} m"))));
                var check = design.ValidateLayout(data);
                Log($"{name}: layout errors: {check.Errors.Count}" + string.Concat(check.Errors.Select(e => $"; {e.Code} {e.SlotId}"))
                    + $"; warnings: {check.Warnings.Count}" + string.Concat(check.Warnings.Select(e => $"; {e.Code} {e.SlotId}")));

                window.ShowPlan(design, data, info);
                window.Editor.SelectedSlotId = ventral ? panels[0] : null;
                window.Editor.AutotestShow2D();
                yield return SettleFrames;
                Shot($"{name}-2d");
                yield return 2;
                window.Editor.AutotestShow3D();
                yield return SettleFrames;
                var view = window.Editor.AutotestView3D;
                foreach (var (shot, yaw, pitch, alpha) in new[]
                         {
                             ("iso", 215f, 25f, 0.9f), ("iso-below", 215f, -25f, 0.9f), ("side", 270f, 8f, 0.9f), ("other-side", 90f, 8f, 0.9f),
                             ("bow", 0f, 3f, 0.9f), ("stern", 180f, 3f, 0.9f),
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
