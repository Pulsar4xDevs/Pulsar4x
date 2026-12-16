using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Names;
using Pulsar4X.Weapons;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Developer-only play test of the Hit Replay viewer, run with <c>--dev-autotest &lt;folder&gt;</c> and off otherwise. With no input
    /// it starts the Sol Flashpoint (MCRN) scenario, opens the viewer, fires "DamageSim3D test hit (dev)", shows each tab and the
    /// maximise toggle, exports the test hit to MP4, puts three real hits on one ship within the merge window and exports that
    /// combined replay, then lets the MCRN Tachi and the OPA Pella fight (every other task-force ship holds fire) and shows a real
    /// replay of it. A screenshot of each step, the videos and a log go to the folder; then the game quits.
    /// </summary>
    public sealed class DevAutotest
    {
        public const string Flag = "--dev-autotest";
        /// <summary>With <see cref="Flag"/>: play the colony impact scenario instead (<see cref="ColonyScript"/>).</summary>
        public const string ColonyFlag = "--dev-autotest-colony-impact";
        const string ColonyScenario = "Pulsar4x.Scenario.WarpTechStart";
        /// <summary>With <see cref="Flag"/>: play the doom asteroid scenario to Ellie's impact and its cinematic instead (<see cref="DoomScript"/>).</summary>
        public const string DoomFlag = "--dev-autotest-doom-impact";
        const string DoomScenario = "Pulsar4x.Scenario.DoomAsteroidImpact";
        /// <summary>With <see cref="Flag"/>: a kinetic round from orbit on the quickstart colony and its impact cinematic instead (<see cref="BombardScript"/>).</summary>
        public const string BombardFlag = "--dev-autotest-bombard";
        /// <summary>With <see cref="Flag"/>: the DamageSim3D X-ray of the Truman, the Tachi and the Tanker, a hit on the Tanker's tank (<see cref="PlacedHullsScript"/>).</summary>
        public const string PlacedHullsFlag = "--dev-autotest-placed-hulls";
        /// <summary>With <see cref="Flag"/>: the Hit Replay camera across the hits of a combined replay and its three modes instead (<see cref="CameraScript"/>).</summary>
        public const string CameraFlag = "--dev-autotest-replay-camera";
        /// <summary>With <see cref="Flag"/>: the designer-3d job's 3D views, from above, the side and at an angle (<see cref="Designer3DScript"/>).</summary>
        public const string Designer3DFlag = "--dev-autotest-designer-3d";
        const string Scenario = "Pulsar4x.Scenario.ExpanseFlashpoint.MCRN";
        const string OwnShip = "MCRN Tachi";
        const string EnemyShip = "Pella";
        const int SettleFrames = 20;
        static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);

        readonly PulsarMainWindow _window;
        readonly GlobalUIState _state;
        readonly string _folder;
        readonly IEnumerator<int> _script;
        readonly StreamWriter _log;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        int _wait;
        string? _shot;
        bool _done;

        /// <summary>The folder after <see cref="Flag"/>, or null when the flag is not given.</summary>
        public static string? FolderFrom(string[] args)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));
            if (i < 0)
                return null;
            return i + 1 < args.Length && !args[i + 1].StartsWith('-') ? args[i + 1] : Path.Combine(Path.GetTempPath(), "pulsar4x-autotest");
        }

        public static bool ColonyFrom(string[] args) => args.Any(a => string.Equals(a, ColonyFlag, StringComparison.OrdinalIgnoreCase));

        public static bool DoomFrom(string[] args) => args.Any(a => string.Equals(a, DoomFlag, StringComparison.OrdinalIgnoreCase));

        public static bool BombardFrom(string[] args) => args.Any(a => string.Equals(a, BombardFlag, StringComparison.OrdinalIgnoreCase));

        public static bool PlacedHullsFrom(string[] args) => args.Any(a => string.Equals(a, PlacedHullsFlag, StringComparison.OrdinalIgnoreCase));

        public static bool CameraFrom(string[] args) => args.Any(a => string.Equals(a, CameraFlag, StringComparison.OrdinalIgnoreCase));

        public static bool Designer3DFrom(string[] args) => args.Any(a => string.Equals(a, Designer3DFlag, StringComparison.OrdinalIgnoreCase));

        public DevAutotest(PulsarMainWindow window, string folder, bool colonyImpact = false, bool doomImpact = false, bool bombard = false,
            bool placedHulls = false, bool replayCamera = false, bool designer3D = false)
        {
            _window = window;
            _state = window.State;
            _folder = folder;
            Directory.CreateDirectory(folder);
            _log = new StreamWriter(Path.Combine(folder, "autotest.log"), append: false) { AutoFlush = true };
            _script = (designer3D ? Designer3DScript() : replayCamera ? CameraScript() : placedHulls ? PlacedHullsScript() : bombard ? BombardScript() : doomImpact ? DoomScript() : colonyImpact ? ColonyScript() : Script()).GetEnumerator();
            // Neither read nor write the player's window layout (imgui.ini): every run starts from the same layout.
            unsafe
            {
                ImGuiNET.ImGui.GetIO().NativePtr->IniFilename = null;
            }
            window.DevAutotestUpdate = Update;
            window.DevAutotestBeforePresent = BeforePresent;
        }

        void Log(string line)
        {
            string text = FormattableString.Invariant($"[autotest {_clock.Elapsed.TotalSeconds,6:0.0}s] {line}");
            Console.WriteLine(text);
            _log.WriteLine(text);
        }

        void Update()
        {
            if (_done)
                return;
            if (_clock.Elapsed > Limit)
            {
                Finish($"gave up after {Limit.TotalMinutes} minutes");
                return;
            }
            if (_wait > 0)
            {
                _wait--;
                return;
            }
            try
            {
                if (_script.MoveNext())
                    _wait = _script.Current;
                else
                    Finish("done");
            }
            catch (Exception e)
            {
                Log("FAILED: " + e);
                Finish("stopped by an exception");
            }
        }

        void Finish(string why)
        {
            _done = true;
            Log($"Quitting: {why}");
            _log.Dispose();
            _window.IsAlive = false;
        }

        /// <summary>A screenshot of this frame, taken once it is drawn.</summary>
        void Shot(string name)
        {
            _shot = name;
        }

        void BeforePresent(IntPtr renderer)
        {
            if (_shot == null)
                return;
            string path = Path.Combine(_folder, _shot + ".png");
            _shot = null;
            IntPtr surface = SDL.RenderReadPixels(renderer, null);
            if (surface == IntPtr.Zero)
            {
                Log($"screenshot {path} failed: {SDL.GetError()}");
                return;
            }
            bool ok = SDL.SavePNG(surface, path);
            SDL.DestroySurface(surface);
            Log(ok ? $"screenshot {path}" : $"screenshot {path} failed: {SDL.GetError()}");
        }

        IEnumerable<int> Script()
        {
            yield return 30;

            // ---- a game ----
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {Scenario}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true; // TimeStep below then runs to the end before returning
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            var ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().ToList();
            var own = ships.Single(s => NameOf(s) == OwnShip);
            var enemy = ships.Single(s => NameOf(s) == EnemyShip);
            // The scenario's task forces open fire on the first tick: all but the Tachi and the Pella hold fire instead, and
            // those two target each other (the orders run on the next tick, so before any shot).
            Log($"Fight: {OwnShip} against {EnemyShip}");
            foreach (var ship in ships.Where(s => s.IsValid && s.HasDataBlob<GenericFiringWeaponsDB>() || s == own || s == enemy))
            {
                var other = ship == own ? enemy : ship == enemy ? own : null;
                foreach (var fc in ship.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Where(c => c.HasAblity<FireControlAbilityState>()))
                {
                    if (other == null)
                    {
                        SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.UniqueID, SetOpenFireControlOrder.FireModes.CeaseFire);
                        continue;
                    }
                    if (fc.GetAbilityState<FireControlAbilityState>().GetChildrenInstances().Length == 0)
                        continue;
                    SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.UniqueID, other.Id);
                    SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
                }
            }
            var at = own.GetDataBlob<PositionDB>().AbsolutePosition;
            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(at.X, at.Y, at.Z), CameraZoom = 5e9f });
            // Pinned to the Tachi: at Ceres the ships move ~18 km/s round the Sun, so a fixed camera loses them in seconds.
            _state.Camera.PinToEntity(own.Id, activation.SystemId, _state);
            MainMenuItems.GetInstance().SetActive(false);
            Log($"Damage engine: {game.Damage.EngineIdFor(enemy, own)} (settings '{game.Settings.DamageEngineId}'); engines: "
                + string.Join(", ", game.Damage.Registry.Engines.Select(e => $"{e.Id} {e.Version}")));
            foreach (var m in game.Damage.PluginMessages)
                Log("plugin: " + m);
            yield return 60;
            Shot("01-map-start");
            yield return 2;

            // ---- the viewer and the test hit ----
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            Shot("02-viewer-empty");
            yield return 2;
            var sw = Stopwatch.StartNew();
            string? problem = viewer.AutotestRunTestHit();
            Log($"Test hit: {(problem ?? "ok")} in {sw.ElapsedMilliseconds} ms");
            foreach (var tab in new[] { "Plan", "3D X-ray", "Shots", "Events", "Modules" })
            {
                viewer.AutotestShowTab(tab);
                yield return SettleFrames;
                Shot("03-testhit-" + FileSafe(tab));
                yield return 2;
            }
            viewer.AutotestShowTab("3D X-ray");
            viewer.AutotestToggleMaximised();
            yield return SettleFrames;
            Log($"Maximised: {viewer.AutotestMaximised}");
            Shot("04-testhit-xray-maximised");
            yield return 2;
            viewer.AutotestShowTab("Plan");
            yield return SettleFrames;
            Shot("04-testhit-plan-maximised");
            yield return 2;
            viewer.AutotestShowTab("Modules");
            yield return SettleFrames;
            Shot("04-testhit-modules-maximised");
            yield return 2;
            viewer.AutotestToggleMaximised();
            viewer.AutotestShowTab("3D X-ray");
            yield return SettleFrames;
            Log($"Maximised: {viewer.AutotestMaximised}");
            Shot("05-testhit-restored");
            yield return 2;

            // ---- export the test hit (X-ray tab shown) ----
            foreach (int w in Export(viewer, "testhit-xray"))
                yield return w;

            // ---- three real hits on one ship within the merge window ----
            var target = DamageSim3DTestHit.PickShip(game)!;
            double length = DamageReplayRecord.SnapshotOf(ShipSceneBuilder.Build(target)).WidthM;
            var hits = DamageSim3DTestHit.Hits(length);
            var start = game.TimePulse.GameGlobalDateTime;
            for (int i = 0; i < hits.Count; i++)
            {
                if (i > 0)
                    StepTo(game, start.AddSeconds(i));
                var applied = game.Damage.ResolveAndApply(target, new[] { hits[i] }, null, "Autotest");
                Log($"Merged hit {i + 1} on {NameOf(target)} at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}: {applied.Result.EngineId} {applied.Result.Status}, "
                    + $"replays held {game.Damage.Replays.Count}");
            }
            yield return SettleFrames;
            Log($"Combined replays listed: {viewer.AutotestGroupCount}");
            if (viewer.AutotestSelectNewestGroup(target.Id))
            {
                viewer.AutotestShowTab("Plan");
                yield return SettleFrames;
                Shot("06-combined-plan");
                yield return 2;
                viewer.AutotestShowTab("3D X-ray");
                yield return SettleFrames;
                Shot("06-combined-xray");
                yield return 2;
                viewer.AutotestShowTab("Shots");
                yield return SettleFrames;
                Shot("06-combined-shots");
                yield return 2;
                viewer.AutotestShowTab("3D X-ray");
                yield return SettleFrames;
                foreach (int w in Export(viewer, "combined-xray"))
                    yield return w;
            }
            else
                Log("No combined replay to select");

            // ---- a real short fight: the Tachi and the Pella, everyone else holds fire ----
            int before = game.Damage.Replays.Count;
            viewer.SetActive(false);
            var fightStart = game.TimePulse.GameGlobalDateTime;
            for (int s = 1; s <= 90; s++)
            {
                sw.Restart();
                StepTo(game, fightStart.AddSeconds(s));
                int fightHits = game.Damage.Replays.Count - before;
                if (s % 10 == 0 || sw.ElapsedMilliseconds > 2000)
                    Log($"Fight second {s}: {fightHits} replays recorded, step {sw.ElapsedMilliseconds} ms"
                        + (game.TimePulse.LastFault != null ? $", FAULT {game.TimePulse.LastFault.ExceptionText}" : ""));
                if (s == 5)
                {
                    yield return 3;
                    Shot("07-fight-map");
                }
                yield return 1;
                if (game.TimePulse.LastFault != null || !own.IsValid || !enemy.IsValid || fightHits >= 6 && s >= 20)
                    break;
            }
            yield return 10;
            Shot("07-fight-map-end");
            yield return 2;
            var fight = game.Damage.Replays.Snapshot().Where(r => r.TargetId == own.Id || r.TargetId == enemy.Id).ToList();
            Log($"Fight replays: {fight.Count}: " + string.Join("; ", fight.Select(r => $"{r.TargetName} {r.EngineId} {r.Status} {r.Impacts.Count} hit(s)")));
            viewer.SetActive();
            yield return SettleFrames;
            if (viewer.AutotestSelectNewestRecord())
            {
                foreach (var tab in new[] { "Plan", "3D X-ray", "Shots", "Events", "Modules" })
                {
                    viewer.AutotestShowTab(tab);
                    yield return SettleFrames;
                    Shot("08-fight-" + FileSafe(tab));
                    yield return 2;
                }
                if (viewer.AutotestSelectNewestGroup())
                {
                    viewer.AutotestShowTab("3D X-ray");
                    yield return SettleFrames;
                    Shot("09-fight-combined-xray");
                    yield return 2;
                }
                viewer.AutotestShowTab("3D X-ray");
                yield return SettleFrames;
                foreach (int w in Export(viewer, "fight-xray"))
                    yield return w;
            }
            else
                Log("The fight recorded no replay");
        }

        /// <summary>
        /// The colony impact play test (<see cref="ColonyFlag"/>): the quickstart (Warp Tech Start) Earth colony, a 10 m rock on its
        /// City Hall (<see cref="Pulsar4X.Colonies.Impact.ColonyImpact"/>: DamageSim3D's colony damage model, written back to the colony,
        /// with the optional SandSim section for the Plan tab), then the Hit Replay viewer: the 3D X-ray before and after from three
        /// angles, the plan, the modules table, an MP4 of the X-ray; then a 50 m rock on the colony's centre, the same way (no section).
        /// </summary>
        /// <summary>
        /// The designer-3d play test (<see cref="Designer3DFlag"/>): in the Warp Tech start, the ship designer's 3D model of the
        /// Gunship, the Tanker and the Freighter (supports, warp rings, radial stacks, the one shuttlebay, the EMaser balls), a part
        /// before and after a Fore snap, the Component Designer's 3D view of the EMaser and the warp drive, and the colony's 3D site.
        /// </summary>
        IEnumerable<int> Designer3DScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            var data = game.StartingGameData;
            var faction = game.Factions.Values.First(f => f.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().ShipDesigns.Values.Any(d => d.Name == "Sanctum Adroit Gunship"));
            var info = faction.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>();
            var window = Designer3DAutotestWindow.GetInstance();
            window.SetActive();
            yield return SettleFrames;

            IEnumerable<int> Views(string tag, float hullAlpha)
            {
                window.View.HullAlpha = hullAlpha;
                foreach (var (view, yaw, pitch) in new[] { ("iso", 215f, 25f), ("side", 90f, 5f), ("top", 90f, 89.5f) })
                {
                    window.View.Camera.SetView(yaw, pitch);
                    yield return SettleFrames;
                    Shot($"{tag}-{view}");
                    yield return 2;
                }
            }

            // Frame time of the ship designer's 3D view: the Cargo Courier, orbited a little each frame (item 1 of designer-fixes).
            var courier = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Cargo Courier");
            if (courier != null)
            {
                window.Show(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(courier, data)!), "Cargo Courier (frame time)");
                window.View.HullAlpha = 0.5f;
                yield return SettleFrames;
                foreach (var (label, orbit) in new[] { ("still", 0f), ("orbiting", 4f) })
                {
                    window.DisplayMs = 0;
                    window.DisplayFrames = 0;
                    var frames = Stopwatch.StartNew();
                    const int Frames = 120;
                    for (int f = 0; f < Frames; f++)
                    {
                        window.View.Camera.Orbit(orbit, 0);
                        yield return 0;
                    }
                    Log(FormattableString.Invariant($"Frame time, Cargo Courier 3D, {label}: {frames.Elapsed.TotalMilliseconds / Frames:0.00} ms a frame, the view's Display {window.DisplayMs / System.Math.Max(1, window.DisplayFrames):0.00} ms ({window.DisplayFrames} frames)"));
                }
            }

            foreach (var name in new[] { "Cargo Courier", "Sanctum Adroit Gunship", "Tanker", "Freighter", "Colony Ship", "Ob'enn Dropship" })
            {
                var design = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == name);
                if (design == null)
                {
                    Log($"No design {name}");
                    continue;
                }
                var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
                var model = DesignModel3D.From(scene);
                int supports = scene.Modules!.Count(m => ShipSupports.IsSupportSlot(m.SlotId));
                int rings = scene.Geometry3D!.Modules.Count(v => v.ZoneId == "warp-ring");
                Log(FormattableString.Invariant($"{name}: {model.LengthM:0.0} x {model.BeamM:0.0} m, {model.Modules.Count} modules, {supports} supports ({design.SupportMassKg:0} kg), {rings} warp-ring beads"));
                window.Show(model, $"{name} (ship designer 3D)");
                string tag = "ship-" + FileSafe(name.Split(' ')[0]).ToLowerInvariant();
                foreach (var wait in Views(tag, 0.5f))
                    yield return wait;
                // Nearly clear hull: the supports, the rings and the stacked parts inside.
                window.View.Camera.SetView(215f, 25f);
                window.View.HullAlpha = 0.08f;
                yield return SettleFrames;
                Shot($"{tag}-xray");
                yield return 2;
            }

            // Close-ups (designer-fixes): the camera on one part of a ship, the hull nearly clear.
            IEnumerable<int> Close(string shot, ShipDesign design, string caption, System.Numerics.Vector3 target, float distance, float yaw, float pitch, float hullAlpha = 0.08f)
            {
                window.Show(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!), caption);
                window.View.HullAlpha = hullAlpha;
                yield return 2; // framed afresh on its first frame; the close-up comes after
                window.View.Camera.SetView(yaw, pitch);
                window.View.Camera.Target = target;
                window.View.Camera.Distance = distance;
                yield return SettleFrames;
                Shot(shot);
                yield return 2;
            }
            System.Numerics.Vector3 At(Pulsar4X.Damage.Abstractions.Vec3d c) => new((float)c.X, (float)c.Y, (float)c.Z);
            if (courier != null)
            {
                var geometry = ShipSceneBuilder.BuildForDesign(courier, data)!.Geometry3D!.Modules;
                // The warp ring, a torus, with its four spokes in through the armour.
                var ring = geometry.Where(v => v.ZoneId is "warp-ring" or "warp-spoke").ToList();
                if (ring.Count > 0)
                {
                    float radius = (float)ring.Max(v => Math.Abs(v.CenterM.Y) + v.HalfExtentsM.Y);
                    var centre = new System.Numerics.Vector3((float)ring.Average(v => v.CenterM.X), 0, 0);
                    foreach (var wait in Close("close-warp-ring-iso", courier, "Cargo Courier: the warp ring and its spokes", centre, 3.2f * radius, 215f, 25f))
                        yield return wait;
                    foreach (var wait in Close("close-warp-ring-end", courier, "Cargo Courier: the warp ring from astern", centre, 3.2f * radius, 180f, 5f))
                        yield return wait;
                }
                // A support's four struts between two parts.
                var strut = geometry.FirstOrDefault(v => ShipSupports.IsSupportSlot(v.SlotId));
                if (strut != null)
                    foreach (var wait in Close("close-supports-3d", courier, "Cargo Courier: supports (amber struts)", At(strut.CenterM) with { Y = 0, Z = 0 }, 16f, 230f, 30f))
                        yield return wait;
                // The fuel tank's rounded ends.
                var tank = geometry.Where(v => v.SlotId.Contains("fuel-tank") && v.ZoneId == "wall").ToList();
                if (tank.Count > 0)
                {
                    float length = (float)(tank.Max(v => v.CenterM.X + v.HalfExtentsM.X) - tank.Min(v => v.CenterM.X - v.HalfExtentsM.X));
                    var centre = new System.Numerics.Vector3((float)tank.Average(v => v.CenterM.X), (float)tank.Average(v => v.CenterM.Y), 0);
                    foreach (var wait in Close("close-tank-rounded", courier, "Cargo Courier: the fuel tank's rounded ends", centre, 1.5f * length, 200f, 20f, 0.04f))
                        yield return wait;
                }
                // The passive sensor's ball, at the nose.
                var sensor = geometry.FirstOrDefault(v => v.SlotId.Contains("sensor") && v.ZoneId == "aperture");
                if (sensor != null)
                    foreach (var wait in Close("close-sensor-ball", courier, "Cargo Courier: the passive sensor's ball", At(sensor.CenterM), 5f, 215f, 20f, 0.3f))
                        yield return wait;
                // Supports in the 2D plan.
                window.ShowPlan(courier, data, info);
                yield return SettleFrames;
                Shot("plan-supports-courier");
                yield return 2;
            }
            var freighter = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter");
            if (freighter != null)
            {
                window.ShowPlan(freighter, data, info);
                yield return SettleFrames;
                Shot("plan-supports-freighter");
                yield return 2;
                // The shuttlebay's doors through the armour.
                var doors = ShipSceneBuilder.BuildForDesign(freighter, data)!.Geometry3D!.Modules.Where(v => v.ZoneId == "bay-doors-port").ToList();
                if (doors.Count > 0)
                    foreach (var wait in Close("close-bay-door", freighter, "Freighter: the shuttlebay's port door through the armour",
                                 new System.Numerics.Vector3((float)doors.Average(v => v.CenterM.X), 0, 0), 28f, 90f, 15f, 0.6f))
                        yield return wait;
            }

            // A stacked part (the Gunship's three one-man bunks, round the axis in 3D) before and after one Fore snap: it moves as one.
            var stackShip = info.ShipDesigns.Values.First(d => d.Name == "Sanctum Adroit Gunship").Clone(info);
            stackShip.Recalculate(info);
            var bunk = stackShip.Layout!.Slots.First(s => s.ComponentDesignId == "default-design-crew-quarters-1");
            var stack = ShipDesignLayout.StackOf(stackShip.Layout, bunk.SlotId);
            foreach (var wait in Close("stack-snap-before-3d", stackShip, "Gunship: its three one-man bunks before a Fore snap",
                         new System.Numerics.Vector3((float)bunk.RectM.Centre.X, 0, 0), 30f, 215f, 25f))
                yield return wait;
            window.ShowPlan(stackShip, data, info);
            yield return SettleFrames;
            Shot("stack-snap-before-plan");
            yield return 2;
            ShipDesignLayout.SnapAlong(stackShip, bunk.SlotId, fore: true, data);
            Log(FormattableString.Invariant($"Stack snap: {stack.Count} bunks from x {bunk.RectM.Centre.X:0.00} to ") + string.Join(", ",
                stack.Select(id => stackShip.Layout!.Find(id)!.RectM.Centre.X.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))));
            window.ShowPlan(stackShip, data, info);
            yield return SettleFrames;
            Shot("stack-snap-after-plan");
            yield return 2;
            foreach (var wait in Close("stack-snap-after-3d", stackShip, "Gunship: the bunks after one Fore snap, still one stack",
                         new System.Numerics.Vector3((float)stackShip.Layout!.Find(bunk.SlotId)!.RectM.Centre.X, 0, 0), 30f, 215f, 25f))
                yield return wait;

            // A Fore snap: the Gunship's bridge, before and after (its layout is laid out again round it).
            var gunship = info.ShipDesigns.Values.First(d => d.Name == "Sanctum Adroit Gunship").Clone(info);
            gunship.Recalculate(info);
            var bridge = gunship.Layout!.Slots.First(s => s.ComponentDesignId.Contains("bridge"));
            window.Show(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(gunship, data)!), "Gunship before a Fore snap of its bridge");
            window.View.HullAlpha = 0.08f;
            window.View.Camera.SetView(90f, 89.5f);
            yield return SettleFrames;
            Shot("snap-before-top");
            yield return 2;
            for (int k = 0; k < 2; k++)
                ShipDesignLayout.SnapAlong(gunship, bridge.SlotId, fore: true, data);
            Log(FormattableString.Invariant($"Snap: bridge from x {bridge.RectM.Centre.X:0.00} to {gunship.Layout!.Find(bridge.SlotId)!.RectM.Centre.X:0.00}"));
            window.Show(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(gunship, data)!), "Gunship after two Fore snaps of its bridge");
            window.View.Camera.SetView(90f, 89.5f);
            yield return SettleFrames;
            Shot("snap-after-top");
            yield return 2;

            // The Component Designer's 3D view: the EMaser (its turret a ball), the warp drive, the passive sensor and the CIWS (their balls).
            foreach (var templateId in new[] { "laser-weapon", "alcubierre-warp-drive", "passive-sensor", "ciws-turret" })
            {
                // A template the faction has not researched yet comes from the game's data.
                var template = info.Data.ComponentTemplates.TryGetValue(templateId, out var known) ? known : data.ComponentTemplates[templateId];
                var designer = new ComponentDesigner(template, info.Data, faction.GetDataBlob<Pulsar4X.Factions.FactionTechDB>());
                var spec = ComponentDetailPreviewMath.ShapeFor(template, designer, out _);
                var footprint = ComponentDetailPreviewMath.FootprintOf(designer, template);
                var volumes = ShipSceneBuilder.BuildForComponent(designer.Draft, spec, footprint.LengthM, footprint.WidthM, data);
                var module = new Pulsar4X.Damage.Abstractions.SceneModule("preview", designer.Draft.UniqueID, template.Name, DamageRoles.Of(designer.Draft),
                    designer.Draft.MassPerUnit, designer.Draft.VolumePerUnit, designer.Draft.CrewReq, Pulsar4X.Damage.Abstractions.ModuleMount.Internal,
                    Array.Empty<Pulsar4X.Damage.Abstractions.ModuleRole>());
                window.Show(DesignModel3D.FromPart(volumes, module), $"{template.Name} (component designer 3D)");
                foreach (var wait in Views("component-" + FileSafe(templateId), 1f))
                    yield return wait;
            }

            // The colony window's 3D layout.
            var colony = game.Systems.Single(s => s.ID == activation.SystemId).GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()
                .OrderByDescending(c => c.TryGetDataBlob<ComponentInstancesDB>(out var ci) ? ci.BySlot.Count : 0).First();
            var site = ColonySite3DView.From(Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony));
            Log($"Colony {NameOf(colony)}: {site.Modules.Count} pieces");
            window.Show(site, $"{NameOf(colony)} (colony layout 3D)");
            window.View.HullAlpha = 1f;
            window.View.Camera.SetView(215f, 35f);
            yield return SettleFrames;
            Shot("colony-iso");
            yield return 2;
            window.View.Camera.SetView(90f, 89.5f);
            yield return SettleFrames;
            Shot("colony-top");
            yield return 2;
        }

        IEnumerable<int> ColonyScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            // The player's home colony: the one in the start system with the most installations.
            var colony = game.Systems.Single(s => s.ID == activation.SystemId).GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()
                .OrderByDescending(c => c.TryGetDataBlob<ComponentInstancesDB>(out var ci) ? ci.BySlot.Count : 0).First();
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            var installations = colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count;
            Log($"Colony {NameOf(colony)}: {installations} installations; damage engines: " + string.Join(", ", game.Damage.Registry.Engines.Select(e => $"{e.Id} {e.Version}")));
            yield return 30;
            Shot("c01-map-start");
            yield return 2;

            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            // The 10 m rock lands on the City Hall (the first admin building), so the section cuts it.
            var site = Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony);
            var hall = site.Cells.FirstOrDefault(c => c.Kind == "admin") ?? site.Cells[0];
            Log(FormattableString.Invariant($"Site: {site.LengthM:0} x {site.WidthM:0} m, {site.Cells.Count} cells, {site.Pieces.Count()} pieces, {site.Digs.Count} digs, top {site.TopM:0} m, ground to {site.BottomM:0} m; 10 m rock aimed at {hall.Name} ({hall.Centre.X:0}, {hall.Centre.Y:0})"));
            foreach (var (tag, spec, section) in new[]
                     {
                         ("10m", new Pulsar4X.Colonies.Impact.ColonyImpactSpec($"10 m rock on the {hall.Name}", 10, 17000, hall.Centre.X, hall.Centre.Y), true),
                         ("50m", new Pulsar4X.Colonies.Impact.ColonyImpactSpec("50 m rock on the colony centre", 50, 17000, 0, 0), false),
                     })
            {
                var sw = Stopwatch.StartNew();
                var o = Pulsar4X.Colonies.Impact.ColonyImpact.Run(colony, spec, new Pulsar4X.Colonies.Impact.ColonyImpactOptions { Section = section });
                Log(FormattableString.Invariant($"{spec.Name}: {sw.Elapsed.TotalSeconds:0.000} s wall ({o.Timings}); crater {o.Crater}; ")
                    + FormattableString.Invariant($"section {(section ? $"{o.SectionEngine} {o.SectionStatus} {o.SectionWallS:0.0} s 1:{1 / o.SectionScale:0}" : "off")}; destroyed {o.InstallationsDestroyed}, damaged {o.InstallationsDamaged}, killed {o.Killed} of {o.Population}; replay {o.ReplaySequence}"));
                foreach (var f in o.Fates.OrderBy(f => f.DistanceM))
                    Log(FormattableString.Invariant($"   {f.Name} x{f.SlotIds.Count} ({f.Hardness}, cover {f.BurialM:0} m) at {f.DistanceM:0} m: {f.HealthBefore:0.00} -> {f.HealthAfter:0.00}, {f.Destroyed} destroyed, {f.Cause}; {f.OverpressurePa / 1000:0.#} kPa, {f.ThermalJPerM2 / 1e6:0.##} MJ/m2; {f.Killed} of {f.People} killed"));
                yield return SettleFrames;
                viewer.AutotestSelectNewestRecord();
                viewer.AutotestShowTab("3D X-ray");
                yield return SettleFrames;
                viewer.AutotestSetStep(0);
                yield return SettleFrames;
                Shot($"c02-{tag}-xray-before");
                yield return 2;
                viewer.AutotestSetStep(-1);
                yield return SettleFrames;
                Shot($"c03-{tag}-xray-after");
                yield return 2;
                viewer.AutotestXRayView(90f, 89.5f, 0.9f);
                yield return SettleFrames;
                Shot($"c04-{tag}-xray-after-top");
                yield return 2;
                viewer.AutotestXRayView(180f, 12f, 0.45f);
                yield return SettleFrames;
                Shot($"c05-{tag}-xray-after-low-close");
                yield return 2;
                foreach (var tab in new[] { "Plan", "Modules" })
                {
                    viewer.AutotestShowTab(tab);
                    yield return SettleFrames;
                    Shot($"c06-{tag}-" + FileSafe(tab));
                    yield return 2;
                }
                {
                    viewer.AutotestShowTab("3D X-ray");
                    yield return SettleFrames;
                    viewer.AutotestXRayView(135f, 40f, 1f / 0.45f / 0.9f);
                    viewer.AutotestSetStep(0);
                    yield return SettleFrames;
                    foreach (int w in Export(viewer, $"colony-impact-{tag}-xray"))
                        yield return w;
                }
                if (tag == "50m")
                    foreach (int w in Cinematic(viewer, "c07-50m-cinematic", "colony-impact-50m-cinematic"))
                        yield return w;
            }
            Log($"Installations left: {colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count} of {installations}");
        }

        /// <summary>
        /// The bombardment play test (<see cref="BombardFlag"/>): the quickstart Earth colony struck from orbit by one heavy kinetic
        /// round (a 10 t tungsten rod at 10 km/s, aimed at the City Hall) through the game's own ground strike, which keeps a Hit Replay
        /// with the impact cinematic; then the Impact tab at its key moments and an MP4.
        /// </summary>
        IEnumerable<int> BombardScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var colony = game.Systems.Single(s => s.ID == activation.SystemId).GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>()
                .OrderByDescending(c => c.TryGetDataBlob<ComponentInstancesDB>(out var ci) ? ci.BySlot.Count : 0).First();
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            int installations = colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count;
            yield return 30;
            var site = Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony);
            var hall = site.Cells.FirstOrDefault(c => c.Kind == "admin") ?? site.Cells[0];
            const double mass = 10_000, down = 10_000, along = 2_000, tungsten = 19_300;
            double radius = Math.Cbrt(3 * mass / (4 * Math.PI * tungsten));
            var round = Pulsar4X.Weapons.GroundStrike.KineticRound(mass, down, along, "tungsten", radius, "a kinetic rod from orbit");
            var outcome = Pulsar4X.Weapons.GroundStrike.Land(colony, new Pulsar4X.Damage.Abstractions.DamageEvent[] { round }, hall.SlotIds[0], 0.5, null,
                "a kinetic rod from orbit", game.TimePulse.GameGlobalDateTime);
            Log(FormattableString.Invariant($"Bombard {NameOf(colony)}: {mass:N0} kg tungsten (r {radius:0.00} m) at {Math.Sqrt(down * down + along * along):0} m/s aimed at {hall.Name}: {outcome}; installations {colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count} of {installations}"));
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            if (!viewer.AutotestSelectNewestCinematic())
            {
                Log("No replay with a cinematic was stored");
                yield break;
            }
            foreach (int w in Cinematic(viewer, "b01-bombard", "bombardment-cinematic"))
                yield return w;
        }

        /// <summary>
        /// The placed hulls play test (<see cref="PlacedHullsFlag"/>): in the MCRN Flashpoint start the Truman and the Tachi, in the
        /// Warp Tech start the Tanker (the scenario's own ship of the design, fuelled, else one built new beside a colony), each given
        /// the DamageSim3D test hit and one shot into each half of a bipropellant fuel tank, then the Hit Replay's Plan tab, its 3D
        /// X-ray from four sides, and the Events and Modules tabs. Logs each batch's wall time and each shot's solve time. Nothing is applied.
        /// </summary>
        IEnumerable<int> PlacedHullsScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            foreach (var (scenario, designs) in new[]
                     {
                         (Scenario, new[] { "Truman-class Dreadnought", "Tachi-class Corvette" }),
                         (ColonyScenario, new[] { "Tanker", "Sanctum Adroit Gunship", "Freighter", "Miner" }),
                     })
            {
                Log($"Starting {scenario}");
                var activation = lifecycle.QuickstartScenario(scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
                var game = lifecycle.Game!;
                game.Settings.EnforceSingleThread = true;
                _state.ActivateGameUI(activation);
                MainMenuItems.GetInstance().SetActive(false);
                Log("Damage engines: " + string.Join(", ", game.Damage.Registry.Engines.Select(e => $"{e.Id} {e.Version}")));
                foreach (var m in game.Damage.PluginMessages)
                    Log("plugin: " + m);
                yield return 30;
                var viewer = DamageReplayWindow.GetInstance();
                viewer.SetActive();
                yield return SettleFrames;
                foreach (string name in designs)
                {
                    var owner = game.Factions.Values.FirstOrDefault(f => f.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().ShipDesigns.Values.Any(d => d.Name == name));
                    if (owner == null)
                    {
                        Log($"No faction has the design {name}");
                        continue;
                    }
                    var design = owner.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().ShipDesigns.Values.First(d => d.Name == name);
                    var planet = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
                        .First().GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity;
                    // A ship of the design the scenario starts with (the Tanker I is full of methalox), else a new one. The Gunship is
                    // always new, beside the colony as in DamageSim3DPluginTests, so its raking shot is the same line.
                    var ship = (name == "Sanctum Adroit Gunship" ? null : game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                                   .Where(s => s.GetDataBlob<ShipInfoDB>().Design?.Name == name).OrderBy(s => s.Id).FirstOrDefault())
                               ?? ShipFactory.CreateShip(design, owner, planet, name + " (X-ray)");
                    // The Freighter's hold gets a little of the densest good it takes (a nearly empty hold).
                    if (name == "Freighter")
                        Log(FillHoldNearlyEmpty(game, ship, 2000));
                    var scene = ShipSceneBuilder.Build(ship);
                    // The Gunship: the raking railgun round of DamageSim3DPluginTests (0.5 kg at 15 km/s from port). The Freighter: one
                    // slug into its hold. The others: the test hit and one slug into each half of a bipropellant tank.
                    var hits = name == "Sanctum Adroit Gunship"
                        ? new List<Pulsar4X.Damage.Abstractions.DamageEvent> { new Pulsar4X.Damage.Abstractions.KineticHit(
                            ShipFacing.GetFacing(ship, ship.StarSysDateTime).ImpactFrom(new Pulsar4X.Orbital.Vector3(0, 1, 0)), 0.5,
                            new Pulsar4X.Damage.Abstractions.Vec3d(0, -15000, 0), SourceId: "dev-test-railgun") }
                        : name == "Freighter"
                            ? (HoldHits(scene) ?? Array.Empty<Pulsar4X.Damage.Abstractions.DamageEvent>()).ToList()
                            : DamageSim3DTestHit.Hits(DamageReplayRecord.SnapshotOf(scene).WidthM).Concat(TankHits(scene) ?? Array.Empty<Pulsar4X.Damage.Abstractions.DamageEvent>()).ToList();
                    foreach (var b in scene.Slices[0].Blocks.Where(b => b.Bond == Pulsar4X.Damage.Abstractions.BondKind.Loose && b.Contents == Pulsar4X.Damage.Abstractions.BlockContents.Cargo))
                        Log(FormattableString.Invariant($"{name}: hold {b.SlotId} holds {b.MassKg:0} kg of {b.MaterialKey}"));
                    string tag = FileSafe(name.Split(' ')[0].Split('-')[0]).ToLowerInvariant();
                    string? problem = viewer.AutotestRunTestHit(ship, hits);
                    var result = DamageSim3DTestHit.LastResult;
                    Log(FormattableString.Invariant($"{name}: {hits.Count} hits, {problem ?? "ok"}, {result?.EngineId} {result?.Status}, {result?.Components.Count(c => c.Destroyed)} components destroyed, {result?.Components.Count(c => !c.Destroyed)} damaged, wall {DamageSim3DTestHit.LastWallTime.TotalMilliseconds:0.0} ms, solve µs per shot: ")
                        + string.Join(", ", (result?.Replay?.Shots ?? Array.Empty<Pulsar4X.Damage.Abstractions.ReplayShot>()).Select(s => FormattableString.Invariant($"{s.SolveMicroseconds:0}"))));
                    var model = result?.Replay?.Model;
                    if (model != null)
                        Log(FormattableString.Invariant($"{name}: model L {model.LengthM:0.00} beam {model.BeamM:0.00} H {model.HeightM:0.00}, {model.Plates.Count} plates ({model.Plates.Count(p => p.Bulkhead)} bulkhead), {model.Modules.Count} modules ({model.Modules.Count(m => m.Solids != null)} placed, {model.Modules.Sum(m => m.Solids?.Count ?? 0)} solids)"));
                    foreach (var c in result?.ContentsLost ?? Array.Empty<Pulsar4X.Damage.Abstractions.ContentsLoss>())
                        Log(FormattableString.Invariant($"{name}: contents lost {c.SlotId} {c.MaterialKey} {c.LostKg:0} kg"));
                    foreach (var e in (result?.Replay?.Shots ?? Array.Empty<Pulsar4X.Damage.Abstractions.ReplayShot>()).SelectMany(s => s.Events)
                                 .Where(e => e.Kind is "ContentsLost" or "MetalFire" or "FuelFire" or "FuelLeak"))
                        Log($"{name}: event {e.Kind} {e.SlotId} {e.Note}");
                    if (!viewer.AutotestMaximised)
                        viewer.AutotestToggleMaximised();
                    viewer.AutotestShowTab("Plan");
                    yield return SettleFrames;
                    Shot($"{tag}-plan");
                    yield return 2;
                    viewer.AutotestShowTab("3D X-ray");
                    yield return SettleFrames;
                    Shot($"{tag}-xray-iso");
                    yield return 2;
                    // The hull and the modules from above and from the side before the first shot (no rays), then low after it.
                    foreach (var (view, yaw, pitch, step) in new[] { ("top", 90f, 89.5f, 0), ("side", 90f, 5f, 0), ("low", 210f, 18f, -1) })
                    {
                        viewer.AutotestSetStep(step);
                        viewer.AutotestXRayView(yaw, pitch, view == "low" ? 0.8f : 1f);
                        yield return SettleFrames;
                        Shot($"{tag}-xray-{view}");
                        yield return 2;
                    }
                    foreach (var tab in new[] { "Events", "Modules" })
                    {
                        viewer.AutotestShowTab(tab);
                        yield return SettleFrames;
                        Shot($"{tag}-{tab.ToLowerInvariant()}");
                        yield return 2;
                    }

                    // A metal fire lit by the hits, followed over game time (the ship left alone, as Pulsar brings it up to date).
                    if (!(result?.Replay?.Shots ?? Array.Empty<Pulsar4X.Damage.Abstractions.ReplayShot>()).SelectMany(s => s.Events).Any(e => e.Kind == "MetalFire"))
                        continue;
                    var afters = new[] { TimeSpan.FromSeconds(100), TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(5) };
                    foreach (bool gas in new[] { true, false })
                    {
                        var steps = DamageSim3DTestHit.RunOverTime(game, ship, hits, afters, -3, gas);
                        var total = new Dictionary<string, double>(StringComparer.Ordinal);
                        foreach (var (after, stepResult, record, changes) in steps)
                        {
                            foreach (var l in stepResult.StructureLost ?? Array.Empty<Pulsar4X.Damage.Abstractions.StructureLoss>())
                                total[l.SlotId] = total.GetValueOrDefault(l.SlotId) + l.LostKg;
                            var fires = record?.Replay.Modules?.Where(m => m.OnFire).Select(m => m.SlotId).ToList() ?? new List<string>();
                            Log(FormattableString.Invariant($"{name}: burn gas={(gas ? "on" : "off")} +{after}: {stepResult.StructureLost?.Sum(l => l.LostKg) ?? 0:0.0} kg burned this step, ")
                                + FormattableString.Invariant($"{total.Values.Sum():0.0} kg in all; on fire {fires.Count}; still changing {changes}; by slot: ")
                                + string.Join(", ", total.OrderByDescending(kv => kv.Value).Take(6).Select(kv => FormattableString.Invariant($"{kv.Key} {kv.Value:0.0}"))));
                            if (after == TimeSpan.FromDays(1) && !gas && record != null)
                            {
                                viewer.AutotestShowRecord(record);
                                viewer.AutotestShowTab("Modules");
                                yield return SettleFrames;
                                Shot($"{tag}-burn-1d-gasoff-modules");
                                yield return 2;
                                viewer.AutotestShowTab("3D X-ray");
                                viewer.AutotestSetStep(-1);
                                viewer.AutotestXRayView(210f, 18f, 0.8f);
                                yield return SettleFrames;
                                Shot($"{tag}-burn-1d-gasoff-xray");
                                yield return 2;
                            }
                        }
                    }
                }
                if (scenario == Scenario)
                    foreach (int frames in CookOffShots(game, viewer))
                        yield return frames;
            }
        }

        /// <summary>
        /// The magazine cook-off (all-in-3d phase C): a new Truman with the scenario Truman's ordnance has its first magazine
        /// destroyed, once with the stock fixed magazines and once with the magazine made ejectable; logs what each cook-off did, then
        /// shows what is left (the Plan tab and the 3D X-ray from above and in iso before the test hit's first shot).
        /// </summary>
        IEnumerable<int> CookOffShots(Game game, DamageReplayWindow viewer)
        {
            var original = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Where(s => s.GetDataBlob<ShipInfoDB>().Design?.Name == "Truman-class Dreadnought").OrderBy(s => s.Id).FirstOrDefault();
            if (original == null)
            {
                Log("Cook-off: no Truman");
                yield break;
            }
            var add = typeof(Pulsar4X.Storage.CargoStorageDB).Assembly.GetType("Pulsar4X.Storage.CargoMath")!
                .GetMethod("AddCargoByUnit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            foreach (bool ejectable in new[] { false, true })
            {
                string tag = ejectable ? "cookoff-ejectable" : "cookoff-fixed";
                var ship = ShipFactory.CreateShip(original.GetDataBlob<ShipInfoDB>().Design!, game.Factions[original.FactionOwnerID],
                    original.GetDataBlob<Pulsar4X.Movement.PositionDB>().Parent!, ejectable ? "Truman (ejectable magazines)" : "Truman (fixed magazines)");
                var from = original.GetDataBlob<Pulsar4X.Storage.CargoStorageDB>().TypeStores[Pulsar4X.Damage.MagazineCookOff.OrdnanceStoreTypeId];
                var cargo = ship.GetDataBlob<Pulsar4X.Storage.CargoStorageDB>();
                foreach (var (id, units) in from.CurrentStoreInUnits)
                    add.Invoke(null, new object[] { cargo, from.GetCargoables()[id], units });
                var instances = ship.GetDataBlob<ComponentInstancesDB>();
                int before = instances.BySlot.Count;
                var magazine = instances.BySlot.Values.Where(Pulsar4X.Damage.MagazineCookOff.IsMagazine).OrderBy(c => c.SlotId, StringComparer.Ordinal).First();
                // Ejectable: the magazine's design swapped to the option for this one kill, then put back.
                var design = magazine.Design;
                var fixedAtb = design.AttributesByType.GetValueOrDefault(typeof(Pulsar4X.Damage.MagazineAtb));
                if (ejectable)
                    design.AttributesByType[typeof(Pulsar4X.Damage.MagazineAtb)] = new Pulsar4X.Damage.MagazineAtb(1);
                var applied = Pulsar4X.Damage.DamageResultApplier.Apply(ship, new Pulsar4X.Damage.Abstractions.DamageResult(
                    Pulsar4X.Damage.Abstractions.DamageStatus.Completed, "dev-cookoff",
                    new[] { new Pulsar4X.Damage.Abstractions.ComponentDamage(magazine.SlotId!, 1f, 0f, true) },
                    Array.Empty<Pulsar4X.Damage.Abstractions.Breach>(), Array.Empty<Pulsar4X.Damage.Abstractions.DebrisBody>()));
                if (fixedAtb != null)
                    design.AttributesByType[typeof(Pulsar4X.Damage.MagazineAtb)] = fixedAtb;
                else
                    design.AttributesByType.Remove(typeof(Pulsar4X.Damage.MagazineAtb));
                foreach (var c in applied.CookOffs ?? Array.Empty<Pulsar4X.Damage.MagazineCookOffResult>())
                    Log(FormattableString.Invariant($"Cook-off {tag}: {c.SlotId} {(c.Ejected ? "ejected" : "cooked off")}, {c.TntKg:0} kg TNT, {c.OrdnanceLost} rounds lost, {c.ComponentsDestroyed} destroyed, {c.ComponentsDamaged} damaged"));
                int left = ship.IsValid ? ship.GetDataBlob<ComponentInstancesDB>().BySlot.Count : 0;
                Log(FormattableString.Invariant($"Cook-off {tag}: {before} components before, {left} left, {applied.ComponentsDestroyed} destroyed, ship destroyed {applied.ShipDestroyed}"));
                if (!ship.IsValid)
                    continue;
                var scene = ShipSceneBuilder.Build(ship);
                string? problem = viewer.AutotestRunTestHit(ship, DamageSim3DTestHit.Hits(DamageReplayRecord.SnapshotOf(scene).WidthM).ToList());
                Log($"Cook-off {tag}: X-ray {problem ?? "ok"}");
                if (!viewer.AutotestMaximised)
                    viewer.AutotestToggleMaximised();
                viewer.AutotestShowTab("Plan");
                viewer.AutotestSetStep(0);
                yield return SettleFrames;
                Shot($"{tag}-plan");
                yield return 2;
                viewer.AutotestShowTab("3D X-ray");
                foreach (var (view, yaw, pitch) in new[] { ("top", 90f, 89.5f), ("iso", 210f, 30f) })
                {
                    viewer.AutotestSetStep(0);
                    viewer.AutotestXRayView(yaw, pitch, 1f);
                    yield return SettleFrames;
                    Shot($"{tag}-xray-{view}");
                    yield return 2;
                }
            }
        }

        /// <summary>
        /// Puts about <paramref name="kg"/> of the densest good its hold takes into <paramref name="ship"/>'s cargo store (through the
        /// engine's internal CargoMath.AddCargoByUnit, by reflection: a dev tool), and says what it did.
        /// </summary>
        static string FillHoldNearlyEmpty(Game game, Entity ship, double kg)
        {
            if (!ship.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargo))
                return "no cargo store";
            var hold = ship.GetDataBlob<ComponentInstancesDB>().BySlot.Values
                .Select(c => c.Design.TryGetAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var atb) ? atb : null)
                .FirstOrDefault(a => a != null && a.StoreTypeID != ShipDesignLayout.FuelStoreTypeId);
            if (hold == null)
                return "no cargo hold";
            var good = game.Factions.Values.First(f => f.Id == ship.FactionOwnerID).GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().Data.CargoGoods.GetAll().Values
                .Where(g => g.CargoTypeID == hold.StoreTypeID && g.MassPerUnit > 0 && g.VolumePerUnit > 0)
                .OrderByDescending(g => g.MassPerUnit / g.VolumePerUnit).FirstOrDefault();
            if (good == null)
                return $"no good for store {hold.StoreTypeID}";
            long units = Math.Max(1, (long)Math.Round(kg / good.MassPerUnit));
            var add = typeof(Pulsar4X.Storage.CargoStorageDB).Assembly.GetType("Pulsar4X.Storage.CargoMath")!
                .GetMethod("AddCargoByUnit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            long added = (long)add.Invoke(null, new object[] { cargo, good, units })!;
            return FormattableString.Invariant($"Freighter hold: added {added} units of {good.Name} ({added * good.MassPerUnit} kg, {good.MassPerUnit / good.VolumePerUnit:0} kg/m³)");
        }

        /// <summary>One 0.5 kg slug at 3 km/s from port into the middle of a cargo hold's contents block, or null when there is none.</summary>
        static IReadOnlyList<Pulsar4X.Damage.Abstractions.DamageEvent>? HoldHits(Pulsar4X.Damage.Abstractions.ShipScene scene)
        {
            var hold = scene.Geometry3D?.Modules.FirstOrDefault(v => v.Contents == Pulsar4X.Damage.Abstractions.BlockContents.Cargo && v.MassKg > 0);
            if (hold == null)
                return null;
            var port = new Pulsar4X.Damage.Abstractions.Vec3d(0, -1, 0);
            return new Pulsar4X.Damage.Abstractions.DamageEvent[]
            {
                new Pulsar4X.Damage.Abstractions.KineticHit(new Pulsar4X.Damage.Abstractions.ImpactGeometry(null,
                    new Pulsar4X.Damage.Abstractions.Vec3d(hold.CenterM.X, hold.CenterM.Y, 0) - port * 1000, port), 0.5, port * 3000, SourceId: "dev-test-hold"),
            };
        }

        /// <summary>
        /// Two 0.5 kg slugs at 3 km/s from port into a bipropellant fuel tank (one into each half: the oxidiser block's middle and
        /// the fuel block's), or null when the ship has no fuel tank with two fuel blocks.
        /// </summary>
        static IReadOnlyList<Pulsar4X.Damage.Abstractions.DamageEvent>? TankHits(Pulsar4X.Damage.Abstractions.ShipScene scene)
        {
            var tank = scene.Modules?.FirstOrDefault(m => m.Role == Pulsar4X.Damage.Abstractions.ModuleRole.FuelTank
                && scene.Geometry3D!.Modules.Count(v => v.SlotId == m.SlotId && v.Contents == Pulsar4X.Damage.Abstractions.BlockContents.Fuel) >= 2);
            if (tank == null)
                return null;
            var port = new Pulsar4X.Damage.Abstractions.Vec3d(0, -1, 0);
            return scene.Geometry3D!.Modules.Where(v => v.SlotId == tank.SlotId && v.Contents == Pulsar4X.Damage.Abstractions.BlockContents.Fuel)
                .Select(v => (Pulsar4X.Damage.Abstractions.DamageEvent)new Pulsar4X.Damage.Abstractions.KineticHit(
                    new Pulsar4X.Damage.Abstractions.ImpactGeometry(null, new Pulsar4X.Damage.Abstractions.Vec3d(v.CenterM.X, v.CenterM.Y, 0) - port * 1000, port),
                    0.5, port * 3000, SourceId: "dev-test-tank"))
                .ToList();
        }

        /// <summary>
        /// The doom asteroid play test (<see cref="DoomFlag"/>): the Doom Asteroid Impact start, the clock run to Ellie's impact (the
        /// game's own processor strikes Earth's colonies and stores the Hit Replay with the cinematic), then the viewer's Impact tab at its
        /// key moments, a free-camera view, and an MP4 of the cinematic.
        /// </summary>
        IEnumerable<int> DoomScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {DoomScenario}");
            var activation = lifecycle.QuickstartScenario(DoomScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            var doom = game.Systems.SelectMany(s => s.GetAllDataBlobsOfType<Pulsar4X.DoomAsteroid.DoomsdayAsteroidDB>()).Single();
            Log(FormattableString.Invariant($"Ellie: {2 * doom.RadiusM:0} m, {doom.ImpactSpeedMs:0} m/s, {doom.ImpactAngleDeg:0} deg, at {doom.ImpactLatitudeDeg} N {doom.ImpactLongitudeDeg} E; due {doom.PredictedImpactDate:yyyy-MM-dd HH:mm}, now {game.TimePulse.GameGlobalDateTime:yyyy-MM-dd HH:mm}"));
            yield return 30;
            Shot("d01-map-start");
            yield return 2;

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 20 && doom.State != Pulsar4X.DoomAsteroid.DoomAsteroidState.Impacted; i++)
            {
                var now = game.TimePulse.GameGlobalDateTime;
                StepTo(game, now.AddDays(1) < doom.PredictedImpactDate.AddHours(2) ? now.AddDays(1) : doom.PredictedImpactDate.AddHours(2));
                yield return 1;
            }
            Log($"Clock at {game.TimePulse.GameGlobalDateTime:yyyy-MM-dd HH:mm} after {sw.Elapsed.TotalSeconds:0.0} s: Ellie {doom.State}; replays held {game.Damage.Replays.Count}");
            foreach (var colony in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
                         .Where(c => c.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity?.Id == doom.TargetBodyId))
            {
                var strike = colony.TryGetDataBlob<Pulsar4X.Weapons.ColonyStrikeDB>(out var st) ? st : null;
                Log($"   {NameOf(colony)}: {colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().Population.Values.Sum():N0} people left; "
                    + $"{colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count} installations left; struck {strike?.Impacts ?? 0}, killed directly {strike?.Casualties ?? 0:N0}, destroyed {strike?.InstallationsDestroyed ?? 0}");
            }
            yield return 10;
            Shot("d02-map-after");
            yield return 2;

            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            if (!viewer.AutotestSelectNewestCinematic())
            {
                Log("No replay with a cinematic was stored");
                yield break;
            }
            foreach (int w in Cinematic(viewer, "d03-ellie", "ellie-cinematic"))
                yield return w;
            viewer.AutotestShowTab("Section");
            yield return SettleFrames;
            Shot("d04-ellie-section");
            yield return 2;
        }

        /// <summary>
        /// The Impact tab at its key moments (start, the rock on its way, entering the air, the flash, the crater, the ejecta curtain, the
        /// fronts reaching the colonies, the last building destroyed, the pull-back, the veil, the end), one shot each; a free-camera
        /// view; then an MP4 of the cinematic with the follow camera.
        /// </summary>
        IEnumerable<int> Cinematic(DamageReplayWindow viewer, string prefix, string video)
        {
            viewer.AutotestShowTab("Impact");
            yield return SettleFrames;
            var c = viewer.AutotestCinematic;
            if (c == null)
            {
                Log($"{prefix}: no cinematic shown");
                yield break;
            }
            Log(FormattableString.Invariant($"Cinematic {c.Title}: {c.Scale}, {c.TotalS:0.0} s for {c.EndRealS - c.StartRealS:0} s of real time; crater {2 * c.FinalRadiusM:0} m; camera {c.StartM / 1000:0.#} -> {c.CloseM / 1000:0.#} -> {c.FarM / 1000:0.#} km"));
            foreach (var p in c.Phases)
                Log(FormattableString.Invariant($"   {p.Name}: {Pulsar4X.Colonies.Impact.ImpactCinematic.ClockText(p.RealStartS)} .. {Pulsar4X.Colonies.Impact.ImpactCinematic.ClockText(p.RealEndS)} in {p.PlayStartS:0.0} .. {p.PlayEndS:0.0} s"));
            foreach (var g in c.Sites.Where(s => s.Damaged).GroupBy(s => s.Colony))
                Log(FormattableString.Invariant($"   {g.Key}: damaged from {Pulsar4X.Colonies.Impact.ImpactCinematic.ClockText(g.Min(s => s.DamagedAtS))} (playback {c.PlayAt(g.Min(s => s.DamagedAtS)):0.0} s), {g.Sum(s => s.Destroyed)} destroyed by {Pulsar4X.Colonies.Impact.ImpactCinematic.ClockText(g.Where(s => s.Destroyed > 0).Select(s => s.DestroyedAtS).DefaultIfEmpty(0).Max())}"));
            double EjectaAt(double share)
            {
                // When the ejecta lands at this share of the distance it is drawn to.
                double lo = 0, hi = c.EndRealS;
                for (int i = 0; i < 60; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (c.EjectaFrontAt(mid) < share * c.EjectaFadeRadiusM)
                        lo = mid;
                    else
                        hi = mid;
                }
                return hi;
            }
            var damaged = c.Sites.Where(s => s.Damaged).ToList();
            if (c.Entry is { } fall)
            {
                // The fall through the air: in its upper air, the breakup, the spreading pieces just before the end.
                Log(FormattableString.Invariant($"   Entry: top {fall.Air.TopM / 1000:0} km, strength {fall.Rock.StrengthPa / 1e6:0.###} MPa, ")
                    + (fall.BrokeUp ? FormattableString.Invariant($"breaks up {fall.BreakupAltitudeM / 1000:0.0} km up, ") : "whole, ")
                    + (fall.AirBurst ? FormattableString.Invariant($"bursts {fall.EndAltitudeM / 1000:0.0} km up") : FormattableString.Invariant($"lands at {fall.EndSpeedMs / 1000:0.00} km/s"))
                    + FormattableString.Invariant($" with {fall.EndMassKg / fall.EntryMassKg:P1} of its mass; burst at {c.BurstAltitudeM / 1000:0.0} km"));
            }
            var entryMoments = new List<(string Name, double PlayS)>();
            if (c.Entry is { } en)
            {
                entryMoments.Add(("03a-upper-air", c.PlayAt(en.Samples[0].TimeS * 0.7)));
                if (en.BrokeUp)
                    entryMoments.Add(("03b-breakup", c.PlayAt(en.BreakupTimeS) + 0.12));
                entryMoments.Add(("03c-last-moment", c.PlayAt(-0.12 * en.DurationS)));
            }
            var moments = new List<(string Name, double PlayS)>
            {
                ("01-start", 0),
                ("02-following-the-rock", c.PlayAt(c.StartRealS * (c.Scale == Pulsar4X.Colonies.Impact.CinematicScale.Planet ? 0.08 : 0.5))),
                ("03-entry", c.PlayAt(-Math.Min(60_000 / c.SpeedMs, -c.StartRealS / 8))),
                // Just before it lands (or bursts): the camera at its closest and flattest.
                ("03d-close-in-low", c.PlayAt(0) - 0.04),
                ("04-flash", c.PlayAt(0.25 * c.ThermalPulseS)),
                ("05-fireball", c.PlayAt(1.5 * c.ThermalPulseS)),
                ("06-crater", c.PlayAt(0.7 * c.CraterFormS)),
                ("07-ejecta-curtain", c.PlayAt(EjectaAt(0.45))),
            };
            if (damaged.Count > 0)
            {
                double first = damaged.Min(s => s.DamagedAtS);
                moments.Add(("08-front-reaches-colony", c.PlayAt(first) + 0.15));
                double lastDestroyed = damaged.Where(s => s.Destroyed > 0).Select(s => s.DestroyedAtS).DefaultIfEmpty(first).Max();
                moments.Add(("09-colony-destroyed", Math.Min(c.PlayAt(lastDestroyed) + 0.3, c.TotalS)));
                double lastDamaged = damaged.Max(s => s.DamagedAtS);
                if (c.PlayAt(lastDamaged) > c.PlayAt(lastDestroyed) + 0.5)
                    moments.Add(("10-front-reaches-far-colony", c.PlayAt(lastDamaged) + 0.3));
            }
            var fronts = c.Phases.First(p => p.Name.StartsWith("Blast"));
            moments.Add(("11-pull-back", fronts.PlayEndS - 0.5));
            var veil = c.Phases.FirstOrDefault(p => p.Name.StartsWith("Dust"));
            if (veil != null)
            {
                moments.Add(("12-veil-spreading", 0.5 * (veil.PlayStartS + veil.PlayEndS)));
                moments.Add(("13-veil", veil.PlayEndS - 0.1));
            }
            moments.Add(("14-end", c.TotalS));
            moments.AddRange(entryMoments);
            moments.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var (name, play) in moments)
            {
                viewer.AutotestCinematicAt(play);
                yield return 4;
                Log(FormattableString.Invariant($"{prefix}-{name}: playback {play:0.00} s = {Pulsar4X.Colonies.Impact.ImpactCinematic.ClockText(c.RealAt(play))}"));
                Shot($"{prefix}-{name}");
                yield return 2;
            }
            // Free orbit and zoom: the crater moment from lower and nearer.
            viewer.AutotestCinematicAt(c.PlayAt(EjectaAt(0.45)));
            yield return 3;
            viewer.AutotestCinematicOrbit(70, -15, 0.6);
            yield return 4;
            Shot($"{prefix}-15-free-camera");
            yield return 2;
            // The same key moments with the first version's top-down camera, to compare; then back to the isometric default for the video.
            viewer.AutotestCinematicStyle(Pulsar4X.Colonies.Impact.CinematicCameraStyle.TopDown);
            foreach (var (name, play) in moments.Where(m => m.Name is "05-fireball" or "07-ejecta-curtain" or "08-front-reaches-colony" or "11-pull-back" or "14-end"))
            {
                viewer.AutotestCinematicAt(play);
                yield return 4;
                Shot($"{prefix}-topdown-{name}");
                yield return 2;
            }
            viewer.AutotestCinematicStyle(Pulsar4X.Colonies.Impact.CinematicCameraStyle.Isometric);
            viewer.AutotestCinematicAt(0);
            yield return 4;
            foreach (int w in Export(viewer, video))
                yield return w;
        }

        /// <summary>
        /// The replay camera play test (<see cref="CameraFlag"/>): five hits on one ship within the merge window (three DamageSim3D
        /// hits, one by the simple engine, one more DamageSim3D hit: a combined replay of three segments, a 3D one, a plan, a 3D one),
        /// the X-ray camera turned and zoomed by script, then Play all on screen with a screenshot as each hit starts and part way
        /// through it, and an MP4 of it in each camera mode (Free, Follow target, Auto-frame each hit). The log gives the camera at
        /// each hit and where each hit starts in the videos. The camera settings are put back at the end.
        /// </summary>
        IEnumerable<int> CameraScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {Scenario}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var system = game.Systems.Single(s => s.ID == activation.SystemId);
            // Every task force holds fire, so only the script's hits are recorded.
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.IsValid && s.HasDataBlob<GenericFiringWeaponsDB>()))
                foreach (var fc in ship.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Where(c => c.HasAblity<FireControlAbilityState>()))
                    SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.UniqueID, SetOpenFireControlOrder.FireModes.CeaseFire);
            var target = DamageSim3DTestHit.PickShip(game) ?? throw new InvalidOperationException("no ship to hit");
            var at = target.GetDataBlob<PositionDB>().AbsolutePosition;
            _state.ActivateGameUI(activation with { CameraPositionM = new Vec3(at.X, at.Y, at.Z), CameraZoom = 5e9f });
            _state.Camera.PinToEntity(target.Id, activation.SystemId, _state);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;

            double length = DamageReplayRecord.SnapshotOf(ShipSceneBuilder.Build(target)).WidthM;
            var hits = DamageSim3DTestHit.Hits(length);
            string engine = game.Settings.DamageEngineId;
            var start = game.TimePulse.GameGlobalDateTime;
            var plan = new[] { (Hit: hits[0], Engine: engine), (Hit: hits[1], Engine: engine), (Hit: hits[2], Engine: engine), (Hit: hits[0], Engine: "simple"), (Hit: hits[1], Engine: engine) };
            for (int i = 0; i < plan.Length; i++)
            {
                if (i > 0)
                    StepTo(game, start.AddSeconds(i));
                game.Settings.DamageEngineId = plan[i].Engine;
                var applied = game.Damage.ResolveAndApply(target, new[] { plan[i].Hit }, null, "Autotest");
                Log($"Hit {i + 1} on {NameOf(target)} at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}: {applied.Result.EngineId} {applied.Result.Status}; replays held {game.Damage.Replays.Count}");
            }
            game.Settings.DamageEngineId = engine;

            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            viewer.AutotestToggleMaximised();
            viewer.AutotestCamera(ReplayCameraMode.Free, 0.75f, 4f);
            yield return SettleFrames;
            if (!viewer.AutotestSelectNewestGroup(target.Id))
            {
                Log("No combined replay to select");
                yield break;
            }
            viewer.AutotestShowTab("3D X-ray");
            yield return SettleFrames;
            foreach (var (hit, seconds, kind) in viewer.AutotestHitStarts())
                Log(FormattableString.Invariant($"Hit {hit} starts {seconds:0.000} s into the video ({kind})"));
            Log($"Camera framed: {viewer.AutotestXRayPose}");
            Shot("cam-01-framed");
            yield return 2;
            // The player turns the ship round and zooms in.
            viewer.AutotestXRayView(40f, 55f, 0.55f);
            yield return SettleFrames;
            Log($"Camera moved by the script: {viewer.AutotestXRayPose}");
            Shot("cam-02-moved");
            yield return 2;

            // Play all on screen in Free mode: a screenshot as each hit starts and 1.5 s into it.
            viewer.AutotestPlayAll();
            var seen = (Segment: -1, Hit: -1);
            var sw = Stopwatch.StartNew();
            int frames = 0;
            while (viewer.AutotestPlaying && sw.Elapsed.TotalSeconds < 120)
            {
                yield return 1;
                frames++;
                var now = viewer.AutotestShownHit;
                if (now != seen)
                {
                    seen = now;
                    frames = 0;
                    Log($"Screen: segment {now.Segment + 1}, hit {now.Hit}: camera {viewer.AutotestXRayPose}");
                    Shot($"cam-03-screen-hit{now.Hit}-start");
                }
                else if (frames == 90)
                    Shot($"cam-03-screen-hit{now.Hit}-later");
            }
            yield return 2;
            Log($"Played to the end in {sw.Elapsed.TotalSeconds:0.0} s; camera {viewer.AutotestXRayPose}");
            Shot("cam-04-screen-end");
            yield return 2;

            foreach (int w in Export(viewer, "combined-camera"))
                yield return w;
            viewer.AutotestCamera(ReplayCameraMode.FollowTarget, 0.75f, 2.5f);
            yield return 2;
            foreach (var (hit, seconds, kind) in viewer.AutotestHitStarts())
                Log(FormattableString.Invariant($"Follow / auto-frame videos: hit {hit} starts {seconds:0.000} s ({kind})"));
            foreach (int w in Export(viewer, "combined-follow"))
                yield return w;
            viewer.AutotestCamera(ReplayCameraMode.AutoFrame, 0.75f, 2.5f);
            yield return 2;
            foreach (int w in Export(viewer, "combined-autoframe"))
                yield return w;
            viewer.AutotestCamera(ReplayCameraMode.Free, 0.75f, (float)ReplayPlayback.DefaultHitSeconds);
            yield return 2;
        }

        /// <summary>Exports what the viewer shows to MP4, waits for it, and copies the video into the folder as <paramref name="name"/>.mp4.</summary>
        IEnumerable<int> Export(DamageReplayWindow viewer, string name)
        {
            var sw = Stopwatch.StartNew();
            string? problem = viewer.AutotestStartExport();
            if (problem != null)
            {
                Log($"Export {name}: did not start: {problem}");
                yield break;
            }
            bool progressShot = false;
            while (viewer.AutotestExporting)
            {
                yield return 1;
                if (!progressShot && sw.ElapsedMilliseconds > 1500)
                {
                    progressShot = true;
                    Shot($"export-progress-{name}");
                }
            }
            yield return 3;
            var (saved, message) = viewer.AutotestExportResult;
            Log($"Export {name}: {saved ?? "no file"} {message} in {sw.Elapsed.TotalSeconds:0.0} s");
            if (saved != null && File.Exists(saved))
                File.Move(saved, Path.Combine(_folder, name + ".mp4"), overwrite: true); // keep the player's Replays folder clean
            Shot($"export-done-{name}");
            yield return 2;
        }

        static void StepTo(Game game, DateTime to)
        {
            game.TimePulse.TimeStep(to);
            game.TimePulse.WaitUntilStopped();
        }

        static string NameOf(Entity e) => e.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : e.Id.ToString();

        static string FileSafe(string s) => s.Replace(' ', '-').Replace("3D-", "").ToLowerInvariant();
    }
}
