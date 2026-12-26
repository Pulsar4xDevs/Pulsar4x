using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>
        /// With <see cref="Flag"/>: the designer-fixes job's frame timing and screenshots (<see cref="DesignerFixesScript"/>): the
        /// Truman and the Pella in the ship designer's 3D view and in the Hit Replay's 3D X-ray, each still and orbiting.
        /// </summary>
        public const string DesignerFixesFlag = "--dev-autotest-designer-fixes";

        static bool DesignerFixesFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DesignerFixesFlag, StringComparison.OrdinalIgnoreCase));

        const int TimedFrames = 90;

        /// <summary>
        /// <see cref="TimedFrames"/> frames with <paramref name="perFrame"/> before each (a camera orbit, or nothing): logs the whole
        /// frame's time, its frame rate and each timed stage (<see cref="FrameStages"/>).
        /// </summary>
        IEnumerable<int> TimeFrames(string label, Action perFrame)
        {
            yield return SettleFrames;
            FrameStages.Enabled = true;
            FrameStages.Reset();
            var clock = Stopwatch.StartNew();
            for (int f = 0; f < TimedFrames; f++)
            {
                perFrame();
                yield return 0;
            }
            double ms = clock.Elapsed.TotalMilliseconds / TimedFrames;
            Log(FormattableString.Invariant($"Frame time, {label}: {ms:0.00} ms a frame ({1000 / ms:0.0} fps). Stages: ") + FrameStages.Report(TimedFrames));
            FrameStages.Enabled = false;
        }

        /// <summary>
        /// The designer-fixes play test (<see cref="DesignerFixesFlag"/>), in the MCRN Flashpoint start: the Truman and the Pella in the
        /// ship designer's 3D view (the Ship Design window, expanded; a design the player does not own in the autotest window's layout
        /// editor), then each given the DamageSim3D test hit and shown in the Hit Replay's 3D X-ray; each timed still and orbiting,
        /// with screenshots.
        /// </summary>
        IEnumerable<int> DesignerFixesScript()
        {
            // Timed full screen size, as a player would use the designer (the window starts at 1280 x 720).
            _window.Maximize();
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log(FormattableString.Invariant($"Window {_window.Width} x {_window.Height}, renderer {SDL3.SDL.GetRendererName(_window.Renderer)}"));
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            Log($"Starting {Scenario}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            var data = game.StartingGameData;
            int player = lifecycle.Faction?.Id ?? -1;
            Log("Frame timing: " + string.Join(", ", Environment.GetCommandLineArgs().Skip(1)));

            (ShipDesign Design, Entity Owner)? Find(string name)
            {
                foreach (var f in game.Factions.Values)
                {
                    if (!f.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                    if (factionInfoDB.ShipDesigns.Values.FirstOrDefault(d => d.Name == name) is { } d)
                        return (d, f);
                }
                return null;
            }

            // ---- the ship designer's 3D view ----
            foreach (var (name, tag) in new[] { ("Truman-class Dreadnought", "truman"), ("Pella-class Raider", "pella") })
            {
                if (Find(name) is not var (design, owner))
                {
                    Log($"No design {name}");
                    continue;
                }
                Model3DView view;
                if (!owner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                var shown = design;
                if (owner.Id == player)
                {
                    Designer3DAutotestWindow.GetInstance().SetActive(false);
                    var designer = ShipDesignWindow.GetInstance();
                    designer.SetActive();
                    view = designer.AutotestOpen3D(design);
                }
                else
                {
                    if (_state.WindowManager.TryGetUniqueWindow<ShipDesignWindow>(out var designer))
                        designer.SetActive(false);
                    var window = Designer3DAutotestWindow.GetInstance();
                    window.SetActive();
                    var copy = design.Clone(info);
                    copy.Recalculate(info);
                    window.ShowPlan(copy, data, info);
                    shown = copy;
                    window.Editor.AutotestShow3D();
                    view = window.Editor.AutotestView3D;
                }
                Log($"{name}: {design.Components.Sum(c => c.count)} parts, in the {(owner.Id == player ? "Ship Design window" : "autotest window's layout editor")}");
                yield return SettleFrames;
                view.Camera.SetView(215f, 25f);
                foreach (var wait in TimeFrames($"{name} designer 3D, still", () => { }))
                    yield return wait;
                foreach (var wait in TimeFrames($"{name} designer 3D, orbiting", () => view.Camera.Orbit(4f, 0f)))
                    yield return wait;
                float distance = view.Camera.Distance;
                view.Camera.Distance = distance * 0.35f;
                foreach (var wait in TimeFrames($"{name} designer 3D, close, orbiting", () => view.Camera.Orbit(4f, 0f)))
                    yield return wait;
                view.Camera.Distance = distance;
                foreach (var (shot, yaw, pitch) in new[] { ("iso", 215f, 25f), ("side", 90f, 5f) })
                {
                    view.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"{tag}-designer-{shot}");
                    yield return 2;
                }

                // Item 3: the hull opaque and its wire off; nothing inside shows.
                float alpha = view.HullAlpha;
                view.HullAlpha = 1f;
                view.ShowWire = false;
                view.Camera.SetView(215f, 25f);
                yield return SettleFrames;
                Shot($"{tag}-designer-opaque-nowire");
                yield return 2;
                view.ShowWire = true;

                // Item 1: a side turret's supports, in toward the centreline; item 2: the engine ring, from astern.
                var layout = shown.Layout!;
                view.HullAlpha = 0.08f;
                if (layout.Slots.FirstOrDefault(s => ShipSupports.IsRadial(s, layout.ArmorOutlineM) && s.RectM.Centre.Y > 0) is { } turret)
                {
                    view.Camera.SetView(200f, 35f);
                    view.Camera.Target = new System.Numerics.Vector3((float)turret.RectM.Centre.X, (float)(turret.RectM.Centre.Y * 0.6), (float)turret.ZM);
                    view.Camera.Distance = (float)Math.Max(12, 2.5 * turret.RectM.Centre.Y);
                    yield return SettleFrames;
                    Shot($"{tag}-turret-supports");
                    yield return 2;
                }
                var engines = layout.Slots.Where(s => s.Side != Pulsar4X.Ships.Layout.SlotSide.Inside
                    && ShipDesignLayout.CategoryOf(shown.Components.First(c => c.design.UniqueID == s.ComponentDesignId).design) == Pulsar4X.Ships.Layout.CoreCategory.Engines).ToList();
                if (engines.Count > 0)
                {
                    double ex = engines.Average(s => s.RectM.Centre.X), ey = engines.Average(s => s.RectM.Centre.Y), ez = engines.Average(s => s.ZM);
                    double reach = engines.Max(s => Math.Sqrt(Math.Pow(s.RectM.Centre.Y - ey, 2) + Math.Pow(s.ZM - ez, 2)) + s.HeightM);
                    view.HullAlpha = 0.5f;
                    view.Camera.SetView(160f, 15f);
                    view.Camera.Target = new System.Numerics.Vector3((float)ex, (float)ey, (float)ez);
                    view.Camera.Distance = (float)(4 * reach);
                    yield return SettleFrames;
                    Shot($"{tag}-engines-radial");
                    yield return 2;
                }
                view.HullAlpha = alpha;
            }
            if (_state.WindowManager.TryGetUniqueWindow<ShipDesignWindow>(out var open))
                open.SetActive(false);
            Designer3DAutotestWindow.GetInstance().SetActive(false);

            // ---- the Hit Replay's 3D X-ray ----
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            foreach (var (name, tag) in new[] { ("Pella-class Raider", "pella"), ("Truman-class Dreadnought", "truman") })
            {
                if (Find(name) is not var (design, owner))
                    continue;
                var planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
                    .First().TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).PlanetEntity;
                var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                               .Where(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Name == name).OrderBy(s => s.Id).FirstOrDefault()
                           ?? ShipFactory.CreateShip(design, owner, planet, name + " (X-ray)");
                // Item 5: the ship's stores at two fifths, so a tank's contents fill part of its inside.
                if (ship.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargo))
                    foreach (var store in cargo.TypeStores.Values)
                        foreach (var (id, item) in store.GetCargoables().ToList())
                            Pulsar4X.Storage.CargoMath.RemoveUnitsByDesign(cargo, item, store.CurrentStoreInUnits[id] * 3 / 5);
                var scene = ShipSceneBuilder.Build(ship);
                var hits = DamageSim3DTestHit.Hits(DamageReplayRecord.SnapshotOf(scene).WidthM);
                string? problem = viewer.AutotestRunTestHit(ship, hits);
                var model = DamageSim3DTestHit.LastResult?.Replay?.Model;
                Log(FormattableString.Invariant($"{name} replay: {problem ?? "ok"}, model {model?.Plates.Count} plates, {model?.Modules.Count} modules, {model?.Modules.Sum(m => m.Solids?.Count ?? 0)} solids"));
                if (!viewer.AutotestMaximised)
                    viewer.AutotestToggleMaximised();
                viewer.AutotestShowTab("3D X-ray");
                viewer.AutotestSetStep(-1);
                yield return SettleFrames;
                viewer.AutotestXRayView(215f, 25f);
                foreach (var wait in TimeFrames($"{name} damage replay, still", () => { }))
                    yield return wait;
                foreach (var wait in TimeFrames($"{name} damage replay, orbiting", () => viewer.AutotestXRayOrbit(4f, 0f)))
                    yield return wait;
                viewer.AutotestXRayView(215f, 25f, 0.35f);
                foreach (var wait in TimeFrames($"{name} damage replay, close, orbiting", () => viewer.AutotestXRayOrbit(4f, 0f)))
                    yield return wait;
                viewer.AutotestXRayView(215f, 25f, 1 / 0.35f);
                viewer.AutotestXRayView(215f, 25f);
                yield return SettleFrames;
                Shot($"{tag}-replay-iso");
                yield return 2;
                float hull = viewer.AutotestXRayHullAlpha;
                viewer.AutotestXRayHullAlpha = 0.05f;
                viewer.AutotestSetStep(0);
                viewer.AutotestXRayView(90f, 5f, 0.6f);
                yield return SettleFrames;
                Shot($"{tag}-replay-tanks-xray");
                yield return 2;
                viewer.AutotestXRayHullAlpha = hull;
            }
        }
    }
}
