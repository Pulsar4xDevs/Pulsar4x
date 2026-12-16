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
        /// <summary>With <see cref="Flag"/>: the Hit Replay camera across the hits of a combined replay and its three modes instead (<see cref="CameraScript"/>).</summary>
        public const string CameraFlag = "--dev-autotest-replay-camera";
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

        public static bool CameraFrom(string[] args) => args.Any(a => string.Equals(a, CameraFlag, StringComparison.OrdinalIgnoreCase));

        public DevAutotest(PulsarMainWindow window, string folder, bool colonyImpact = false, bool doomImpact = false, bool bombard = false, bool replayCamera = false)
        {
            _window = window;
            _state = window.State;
            _folder = folder;
            Directory.CreateDirectory(folder);
            _log = new StreamWriter(Path.Combine(folder, "autotest.log"), append: false) { AutoFlush = true };
            _script = (replayCamera ? CameraScript() : bombard ? BombardScript() : doomImpact ? DoomScript() : colonyImpact ? ColonyScript() : Script()).GetEnumerator();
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
