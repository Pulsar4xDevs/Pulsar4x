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

        public DevAutotest(PulsarMainWindow window, string folder, bool colonyImpact = false)
        {
            _window = window;
            _state = window.State;
            _folder = folder;
            Directory.CreateDirectory(folder);
            _log = new StreamWriter(Path.Combine(folder, "autotest.log"), append: false) { AutoFlush = true };
            _script = (colonyImpact ? ColonyScript() : Script()).GetEnumerator();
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
            }
            Log($"Installations left: {colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count} of {installations}");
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
