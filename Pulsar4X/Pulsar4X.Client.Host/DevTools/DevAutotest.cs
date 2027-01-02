using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Comms;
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
    public sealed partial class DevAutotest
    {
        public const string Flag = "--dev-autotest";
        /// <summary>With <see cref="Flag"/>: play the colony impact scenario instead (<see cref="ColonyScript"/>).</summary>
        public const string ColonyFlag = "--dev-autotest-colony-impact";
        const string ColonyScenario = "Pulsar4x.Scenario.WarpTechStart";
        /// <summary>With <see cref="Flag"/>: play the doom asteroid scenario to Ellie's impact and its cinematic instead (<see cref="DoomScript"/>).</summary>
        public const string DoomFlag = "--dev-autotest-doom-impact";
        /// <summary>With <see cref="Flag"/>: a kinetic round from orbit on the quickstart colony and its impact cinematic instead (<see cref="BombardScript"/>).</summary>
        public const string BombardFlag = "--dev-autotest-bombard";
        /// <summary>With <see cref="Flag"/>: the Orbital Strike QA frigate's ground attack missile on the hostile colony in play, and its cinematic (<see cref="StrikeScript"/>).</summary>
        public const string MissileFlag = "--dev-autotest-missile-strike";
        /// <summary>With <see cref="Flag"/>: the Orbital Strike QA frigate's laser on the hostile colony, and its cinematic (<see cref="StrikeScript"/>).</summary>
        public const string BeamFlag = "--dev-autotest-beam-strike";
        /// <summary>With <see cref="Flag"/> and <see cref="MissileFlag"/>: the missile comes down at its real speed, with a skin of titanium armour on it.</summary>
        public const string ArmouredFlag = "--dev-autotest-armoured";
        /// <summary>With <see cref="Flag"/>: a point defence round on a bare Dart and on an armoured one, through DamageSim3D (<see cref="PointDefenceScript"/>).</summary>
        public const string PointDefenceFlag = "--dev-autotest-missile-pd";
        const string StrikeScenario = "Pulsar4x.Scenario.OrbitalStrikeQA";
        /// <summary>With <see cref="Flag"/>: the DamageSim3D X-ray of the Truman, the Tachi and the Tanker, a hit on the Tanker's tank (<see cref="PlacedHullsScript"/>).</summary>
        public const string PlacedHullsFlag = "--dev-autotest-placed-hulls";
        /// <summary>With <see cref="Flag"/>: the Hit Replay camera across the hits of a combined replay and its three modes instead (<see cref="CameraScript"/>).</summary>
        public const string CameraFlag = "--dev-autotest-replay-camera";
        /// <summary>With <see cref="Flag"/>: play the first-steps tutorial on Early Tech by clicking its outlined targets (<see cref="TutorialScript"/>).</summary>
        public const string TutorialFlag = "--dev-autotest-tutorial";
        /// <summary>With <see cref="Flag"/>: the designer-3d job's 3D views, from above, the side and at an angle (<see cref="Designer3DScript"/>).</summary>
        public const string Designer3DFlag = "--dev-autotest-designer-3d";
        /// <summary>With <see cref="Flag"/>: the Component Designer on the EMaser, its four sliders and read-outs (<see cref="EMaserScript"/>).</summary>
        public const string EMaserFlag = "--dev-autotest-emaser";
        /// <summary>With <see cref="Flag"/>: the system map's 3D bodies and ships, its tilt and its frame time (<see cref="Map3DScript"/>).</summary>
        public const string Map3DFlag = "--dev-autotest-map3d";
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

        public static bool MissileFrom(string[] args) => args.Any(a => string.Equals(a, MissileFlag, StringComparison.OrdinalIgnoreCase));

        public static bool BeamFrom(string[] args) => args.Any(a => string.Equals(a, BeamFlag, StringComparison.OrdinalIgnoreCase));

        public static bool ArmouredFrom(string[] args) => args.Any(a => string.Equals(a, ArmouredFlag, StringComparison.OrdinalIgnoreCase));

        public static bool PointDefenceFrom(string[] args) => args.Any(a => string.Equals(a, PointDefenceFlag, StringComparison.OrdinalIgnoreCase));

        public static bool PlacedHullsFrom(string[] args) => args.Any(a => string.Equals(a, PlacedHullsFlag, StringComparison.OrdinalIgnoreCase));

        public static bool CameraFrom(string[] args) => args.Any(a => string.Equals(a, CameraFlag, StringComparison.OrdinalIgnoreCase));

        public static bool TutorialFrom(string[] args) => args.Any(a => string.Equals(a, TutorialFlag, StringComparison.OrdinalIgnoreCase));
        public static bool Designer3DFrom(string[] args) => args.Any(a => string.Equals(a, Designer3DFlag, StringComparison.OrdinalIgnoreCase));
        public static bool EMaserFrom(string[] args) => args.Any(a => string.Equals(a, EMaserFlag, StringComparison.OrdinalIgnoreCase));
        public static bool Map3DFrom(string[] args) => args.Any(a => string.Equals(a, Map3DFlag, StringComparison.OrdinalIgnoreCase));

        public DevAutotest(PulsarMainWindow window, string folder, bool colonyImpact = false, bool doomImpact = false, bool bombard = false,
            bool missile = false, bool beam = false, bool armoured = false, bool pointDefence = false, bool placedHulls = false, bool replayCamera = false, bool tutorial = false, bool designer3D = false, bool emaser = false, bool map3D = false, bool map3DEarthShip = false, bool bodyScenes = false)
        {
            _window = window;
            _state = window.State;
            _folder = folder;
            Directory.CreateDirectory(folder);
            _log = new StreamWriter(Path.Combine(folder, "autotest.log"), append: false) { AutoFlush = true };
            _script = (ScenarioCreatorFrom() ? ScenarioCreatorScript() : NavigatorListsFrom() ? NavigatorListsScript() : NavigatorFrom() ? NavigatorScript() : HullSectionsFrom() ? HullSectionsScript() : OrdersUiFrom() ? OrdersUiScript() : IndustryMapFrom() ? IndustryMapScript() : LoadingFrom() ? LoadingScript() : FunctionBarFrom() ? FunctionBarScript() : BlendedMarketFrom() ? BlendedMarketScript() : UiFrameFrom() ? UiFrameScript() : CargoDropPodsFrom() ? CargoDropPodsScript() : ColonySeedingFrom() ? ColonySeedingScript() : DesignerLayoutAFrom() ? DesignerLayoutAScript() : ColoniseCardFrom() ? ColoniseCardScript() : SensorStarCurveFrom() ? SensorStarCurveScript() : TargetBodyFrom() ? TargetBodyScript() : DropPodExitFrom() ? DropPodExitScript() : DropPodsFrom() ? DropPodsScript() : SpaceportShuttlebayFrom() ? SpaceportShuttlebayScript() : SolarMountsFrom() ? SolarMountsScript() : BayDoorsFrom() ? BayDoorsScript() : TugFrom() ? TugScript() : ThrumbroodFrom() ? ThrumbroodScript() : EarthDetailFrom() ? EarthDetailScript() : CometsFrom() ? CometsScript() : ShuttlesFrom() ? ShuttlesScript() : DesignerPlayFrom() ? DesignerPlayScript() : DoomSplitFrom() ? DoomSplitScript() : CombatStallFrom() ? CombatStallScript() : PlumesFrom() ? PlumesScript() : Fixes1217From() ? Fixes1217Script() : MapZoomMissileFrom() ? MapZoomMissileScript() : MapZoomFrom() ? MapZoomScript() : DesignerFixesFrom() ? DesignerFixesScript() : bodyScenes ? BodyScenesScript() : map3DEarthShip ? (LimbFrom() ? Map3DEarthLimbScript() : Map3DEarthShipScript()) : emaser ? EMaserScript() : map3D ? Map3DScript() : designer3D ? Designer3DScript() : tutorial ? TutorialScript() : replayCamera ? CameraScript() : placedHulls ? PlacedHullsScript() : pointDefence ? PointDefenceScript() : missile ? StrikeScript(true, armoured) : beam ? StrikeScript(false) : bombard ? BombardScript() : doomImpact ? DoomScript() : colonyImpact ? ColonyScript() : Script()).GetEnumerator();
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

        /// <summary>
        /// The first-steps tutorial on Early Tech, played with the mouse: each step is shot, then its outlined target is
        /// clicked through ImGui's input queue (Next is pressed by command on a step with nothing to click). A step whose
        /// target never lights is logged and skipped by command, so one bad outline does not stop the run.
        /// </summary>
        IEnumerable<int> TutorialScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log("Starting Pulsar4x.Scenario.EarlyTech");
            var activation = lifecycle.QuickstartScenario("Pulsar4x.Scenario.EarlyTech", 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 90;

            int shot = 0;
            string? Step() => _state.GameClient?.Galaxy.Comms.TutorialStepId;
            IEnumerable<int> Snap(string what)
            {
                Log($"step {Step()}: lit {string.Join(", ", TutorialHighlight.LitIds)}");
                Shot($"{++shot:00}-{Step()}-{what}");
                yield return 3;
            }
            IEnumerable<int> Click(string prefix, string? type = null)
            {
                for (int tries = 0; tries < 60 && !TutorialHighlight.TryGetLit(prefix, out _, out _); tries++)
                    yield return 1;
                if (!TutorialHighlight.TryGetLit(prefix, out var id, out var at))
                {
                    Log($"step {Step()}: nothing lit for '{prefix}' (lit: {string.Join(", ", TutorialHighlight.LitIds)})");
                    yield break;
                }
                Log($"step {Step()}: click {id} at {at.X:0},{at.Y:0}");
                var io = ImGuiNET.ImGui.GetIO();
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                yield return 2;
                if (type != null)
                {
                    io.AddInputCharactersUTF8(type);
                    yield return 2;
                }
                yield return 15;
            }
            IEnumerable<int> Next(string stepId)
            {
                if (Step() == stepId)
                {
                    Log($"step {stepId}: Next");
                    _state.GameClient?.SubmitCommandAsync(new AdvanceTutorialCommand(_state.FactionId, stepId));
                }
                yield return 20;
            }
            // The warehouse step: Ctrl-click the Plastic row's Make tag and type the level the step asks for.
            IEnumerable<int> TypeMake(string cargoId, long level)
            {
                for (int tries = 0; tries < 60 && !Interface.Widgets.WarehouseRangeSlider.MakeTagCentres.ContainsKey(cargoId); tries++)
                    yield return 1;
                yield return 10; // the lit row may still be scrolling into view
                if (!Interface.Widgets.WarehouseRangeSlider.MakeTagCentres.TryGetValue(cargoId, out var at))
                {
                    Log($"step {Step()}: no Make tag drawn for '{cargoId}'");
                    yield break;
                }
                Log($"step {Step()}: ctrl-click Make on {cargoId} at {at.X:0},{at.Y:0}, type {level}");
                var io = ImGuiNET.ImGui.GetIO();
                io.AddMousePosEvent(at.X, at.Y);
                yield return 2;
                io.AddKeyEvent(ImGuiNET.ImGuiKey.ModCtrl, true);
                io.AddMouseButtonEvent(0, true);
                yield return 2;
                io.AddMouseButtonEvent(0, false);
                io.AddKeyEvent(ImGuiNET.ImGuiKey.ModCtrl, false);
                yield return 4;
                io.AddInputCharactersUTF8(level.ToString());
                yield return 2;
                foreach (int wait in Snap("make-typed"))
                    yield return wait;
                io.AddKeyEvent(ImGuiNET.ImGuiKey.Enter, true);
                yield return 2;
                io.AddKeyEvent(ImGuiNET.ImGuiKey.Enter, false);
                yield return 20;
            }
            // Before the survey step: the fleet window open on another fleet, to see the step move it to the tutorial ship.
            IEnumerable<int> OpenFleetsOnAnotherFleet()
            {
                var fleets = _state.GameClient?.Galaxy.Fleets;
                if (fleets is { Count: > 0 })
                {
                    var window = FleetWindow.GetInstance();
                    window.SelectFleet(fleets[^1].Id);
                    window.SetActive(true);
                    Log($"step {Step()}: fleet window opened on {fleets[^1].Name}");
                }
                yield return 10;
            }
            IEnumerable<int> Play(params IEnumerable<int>[] parts)
            {
                foreach (var part in parts)
                {
                    foreach (int wait in part)
                        yield return wait;
                }
            }

            foreach (int wait in Play(
                Snap("comms"), Next("welcome"),
                Snap("outline"), Click("selector-body"),
                Snap("outline"), Click("card-zoom"),
                Snap("outline"), Click("selector-colony"),
                Snap("outline"), Click("function:Production"),
                Snap("new-job"), Click("production-new-job"),
                Snap("design"), Click("production-design:" + TutorialDirector.TutorialFacilityId), Snap("queue"), Click("production-queue"),
                Snap("location"), Click("production-location"),
                Snap("seat"), Click("industry-seat"), Snap("chooser"), Click("assign-person"), Click("assign-confirm"),
                Snap("stock"), Click("function:Stock"), Snap("location"), Click("stock-location"),
                Snap("goods"), Click("warehouse-slider:"),
                Snap("sliders"), TypeMake(TutorialDirector.TutorialItemId, TutorialDirector.TutorialMakeTarget), Snap("make-set"),
                Snap("market"), Click("function:Market"), Snap("office"), Click("market-office"),
                Snap("seat"), Click("market-seat"), Click("assign-person"), Click("assign-confirm"),
                Snap("stock"), Click("function:Stock"), Click("stock-location"), Click("warehouse-slider:"), Snap("sliders"), Next("warehouse-market"),
                OpenFleetsOnAnotherFleet(), Snap("fleet-window-before"), Click("selector-ship"),
                Snap("fleet-window-jumped"), Click("card-fleet"), Snap("orders-tab"), Click("fleet-tab:Orders"),
                Snap("geo-survey"), Click("fleet-plot:GeoSurvey"), Snap("target"), Click("geosurvey-button-node"),
                Snap("luna"), Click("geosurvey-button:"),
                Snap("comms"), Next("time"),
                Snap("captain"), Click("captain-seat"), Snap("chooser"), Click("assign-person"), Click("assign-confirm"),
                Snap("comms"), Next("design"),
                Snap("comms"), Next("build"),
                Snap("comms"), Next("colonise"),
                Snap("comms"), Next("colony-design"),
                Snap("comms"), Next("prefabs"),
                Snap("comms"), Next("refuel"),
                Snap("comms"), Next("cargo-drop-pods"),
                Snap("comms"), Next("migration"),
                Snap("comms"), Next("done")))
                yield return wait;
            Log($"tutorial ended on step '{Step()}', state {_state.GameClient?.Galaxy.Comms.TutorialState}");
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
                if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                foreach (var fc in componentInstancesDB.BySlot.Values.Where(c => c.HasAblity<FireControlAbilityState>()))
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
            if (!own.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var at = positionDB.AbsolutePosition;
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
        /// <summary>The Warp Tech quickstart, the Component Designer opened on the EMaser template: a shot of its sliders and read-outs.</summary>
        IEnumerable<int> EMaserScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            lifecycle.Game!.Settings.EnforceSingleThread = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false); // the tutorial's first briefing would cover the designer
            if (!ComponentDesignWindow.SelectTemplate("laser-weapon"))
                throw new InvalidOperationException("the EMaser template is not in the Component Designer");
            yield return SettleFrames;
            Shot("emaser-component-designer");
            yield return 2;
        }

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
            var faction = game.Factions.Values.First(f => (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).ShipDesigns.Values.Any(d => d.Name == "Sanctum Adroit Gunship"));
            if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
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

            // Designer overhaul phase 6: the frame time with the supports drawn as trusses and as their four struts alone, on the
            // stock design with the most supports, orbiting.
            var braced = info.ShipDesigns.Values
                .Select(d => (Design: d, Scene: ShipSceneBuilder.BuildForDesign(d, data)))
                .Where(x => x.Scene != null)
                .OrderByDescending(x => x.Scene!.Modules!.Count(m => ShipSupports.IsSupportSlot(m.SlotId))).FirstOrDefault();
            if (braced.Scene != null)
            {
                var withTrusses = DesignModel3D.From(braced.Scene);
                var strutsOnly = withTrusses with
                {
                    Modules = withTrusses.Modules.Select(m => ShipSupports.IsSupportSlot(m.SlotId) && m.Solids != null
                        ? m with { Solids = m.Solids.Take(ShipSupports.StrutsPerSupport).ToList() } : m).ToList(),
                };
                foreach (var (label, model) in new[] { ("struts only", strutsOnly), ("trusses", withTrusses) })
                {
                    window.Show(model, $"{braced.Design.Name} ({label})");
                    window.View.HullAlpha = 0.5f;
                    yield return SettleFrames;
                    window.DisplayMs = 0;
                    window.DisplayFrames = 0;
                    var frames = Stopwatch.StartNew();
                    const int Frames = 120;
                    for (int f = 0; f < Frames; f++)
                    {
                        window.View.Camera.Orbit(4f, 0);
                        yield return 0;
                    }
                    Log(FormattableString.Invariant($"Frame time, {braced.Design.Name} 3D ({model.Modules.Where(m => ShipSupports.IsSupportSlot(m.SlotId)).Sum(m => m.Solids?.Count ?? 0)} support solids), {label}: {frames.Elapsed.TotalMilliseconds / Frames:0.00} ms a frame, the view's Display {window.DisplayMs / System.Math.Max(1, window.DisplayFrames):0.00} ms ({window.DisplayFrames} frames)"));
                }
                window.View.Camera.SetView(215f, 25f);
                window.View.HullAlpha = 0.08f;
                yield return SettleFrames;
                Shot("trusses-" + FileSafe(braced.Design.Name.Split(' ')[0]).ToLowerInvariant());
                yield return 2;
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
                if (!faction.TryGetDataBlob<Pulsar4X.Factions.FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionTechDB));
                var designer = new ComponentDesigner(template, info.Data, factionTechDB);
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
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var installations = colonyComponentInstancesDB.BySlot.Count;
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
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            Log($"Installations left: {componentInstancesDB.BySlot.Count} of {installations}");
        }

        /// <summary>
        /// The bombardment play test (<see cref="BombardFlag"/>): the quickstart Earth colony struck by one heavy kinetic round (a 10 t
        /// tungsten rod 0.3 m across, nose first with the railgun slug's drag coefficient, aimed at the City Hall) fired at 5 km/s from a ship in low orbit 637 km up and 12 degrees of longitude west of
        /// the colony, heading east. The round flies the solved arc (<see cref="GroundStrike.Ballistic"/>) and lands as a salvo does
        /// (<see cref="Pulsar4X.Weapons.KineticSalvoProcessor"/>), through the game's own ground strike, which takes it through the air and
        /// keeps a Hit Replay with the impact cinematic; then the Impact tab at its key moments and an MP4.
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
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            int installations = componentInstancesDB.BySlot.Count;
            yield return 30;
            var site = Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony);
            var hall = site.Cells.FirstOrDefault(c => c.Kind == "admin") ?? site.Cells[0];

            // The shooter, as the Orbital Strike QA start places its frigate.
            if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
            var body = colonyInfoDB.PlanetEntity;
            var faction = game.Factions[colony.FactionOwnerID];
            // Any ship design will do (the shooter only gives the position and velocity); the player's faction may have none of its own.
            var design = game.Factions.Values.Where(f => f.HasDataBlob<Pulsar4X.Factions.FactionInfoDB>())
                .SelectMany(f => (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var fFactionInfoDB) ? fFactionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).ShipDesigns.Values).First();
            if (!body.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
            if (!body.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var bodyMassVolumeDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
            double bodyRadius = massVolumeDB.RadiusInM, bodyMass = bodyMassVolumeDB.MassDry;
            if (!colony.TryGetDataBlob<PositionDB>(out var colonyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var siteUp = Pulsar4X.Orbital.Vector3.Normalise(colonyPositionDB.RelativePosition);
            double turn = -12 * Math.PI / 180;
            var up = new Pulsar4X.Orbital.Vector3(siteUp.X * Math.Cos(turn) - siteUp.Y * Math.Sin(turn), siteUp.X * Math.Sin(turn) + siteUp.Y * Math.Cos(turn), siteUp.Z);
            var east = Pulsar4X.Orbital.Vector3.Normalise(Pulsar4X.Orbital.Vector3.Cross(new Pulsar4X.Orbital.Vector3(0, 0, 1), up));
            var position = up * (bodyRadius + 637_000);
            var velocity = east * Math.Sqrt(Pulsar4X.Orbital.GeneralMath.StandardGravitationalParameter(bodyMass + design.MassPerUnit) / position.Length());
            var orbit = Pulsar4X.Orbits.OrbitDB.FromVector(body, design.MassPerUnit, bodyMass, position, velocity, body.StarSysDateTime);
            var ship = ShipFactory.CreateShip(design, faction, orbit, body, "Bombard Test Ship");
            if (!GroundStrike.TryGetGeometry(ship, colony, out var g, out var block))
            {
                Log($"The ship cannot strike the colony: {block}");
                yield break;
            }
            const double mass = 10_000, muzzle = 5_000, tungsten = 19_300;
            var shot = GroundStrike.Ballistic(g, muzzle);
            Log(FormattableString.Invariant($"Shooter {g.AltitudeM / 1000:0} km up at {g.ShooterVelocity.Length():0} m/s, {GroundStrike.ElevationDeg((ship.TryGetDataBlob<PositionDB>(out var shipPositionDB) ? shipPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition, colony):0.0} deg above the colony's horizon; ")
                + FormattableString.Invariant($"the arc at {muzzle:0} m/s: miss {shot.MissM:0.0} m, {shot.TimeOfFlightS:0} s, at the top of the air {shot.ArrivalVelocity.Length():0} m/s, {shot.AngleDeg:0.0} deg, from {shot.FromBearingDeg:0}"));
            // As KineticSalvoProcessor.LandOnGround: down and along in the colony's east-west side cut, and the side it comes from.
            var v = shot.ArrivalVelocity;
            double vertical = Pulsar4X.Orbital.Vector3.Dot(v, g.Up);
            var flat = v - g.Up * vertical;
            var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.At(body.Id, "", 1, 1, new Pulsar4X.Damage.Abstractions.Vec3d(g.Up.X, g.Up.Y, g.Up.Z));
            var (angle, from) = patch.Incoming(new Pulsar4X.Damage.Abstractions.Vec3d(v.X, v.Y, v.Z));
            double along = flat.Length() * (Pulsar4X.Orbital.Vector3.Dot(flat, new Pulsar4X.Orbital.Vector3(patch.East.X, patch.East.Y, patch.East.Z)) < 0 ? -1 : 1);
            // A rod 0.3 m across (7.3 m long), flying nose first with the railgun slug's drag coefficient from kinetics.json.
            const double radius = 0.15;
            double drag = double.Parse(game.StartingGameData.ComponentTemplates["railgun"].Properties.Single(p => p.Name == "Drag Coefficient").PropertyFormula,
                System.Globalization.CultureInfo.InvariantCulture);
            var round = GroundStrike.KineticRound(mass, -vertical, along, "tungsten", radius, "a kinetic rod from orbit") with { DragCoefficient = drag };
            var outcome = GroundStrike.Land(colony, new Pulsar4X.Damage.Abstractions.DamageEvent[] { round }, hall.SlotIds[0], 0.5, ship,
                "a kinetic rod from orbit", game.TimePulse.GameGlobalDateTime, new GroundApproach(from, angle));
            Log(FormattableString.Invariant($"Bombard {NameOf(colony)}: {mass:N0} kg tungsten rod (r {radius:0.00} m, {mass / (tungsten * Math.PI * radius * radius):0.0} m long, C_D {drag}) at {v.Length():0} m/s, {angle:0.0} deg from {from:0}, aimed at {hall.Name}: {outcome}; installations {(colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2) ? componentInstancesDB2 : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Count} of {installations}"));
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            if (!viewer.AutotestSelectNewestCinematic())
            {
                Log("No replay with a cinematic was stored");
                yield break;
            }
            foreach (int w in Cinematic(viewer, "b01-bombard", "bombard-slant"))
                yield return w;
        }

        /// <summary>
        /// The missile or beam strike play test (<see cref="MissileFlag"/>, <see cref="BeamFlag"/>): the Orbital Strike QA start, its
        /// frigate's missile tube or laser targeted on the hostile colony's warehouse and opened fire, the clock run until the colony is
        /// struck (the game's own fire control, missile flight or beam, and ground strike, which keeps the Hit Replay with the
        /// cinematic); then the Impact tab at its key moments and an MP4.
        /// </summary>
        IEnumerable<int> StrikeScript(bool missile, bool armoured = false)
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {StrikeScenario}");
            var activation = lifecycle.QuickstartScenario(StrikeScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var colony = Pulsar4X.Factions.OrbitalStrikeQaStart.TargetColony(game, game.StartingGameData);
            var ship = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                .Single(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design.UniqueID == Pulsar4X.Factions.OrbitalStrikeQaStart.ShipDesignId);
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fireControls = shipComponentInstancesDB.BySlot.Values
                .Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>()).ToList();
            var fc = fireControls.First(f => f.GetChildrenInstances().Length == 1 && (missile
                ? f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>()
                : f.GetChildrenInstances()[0].Design.HasAttribute<GenericBeamWeaponAtb>()));
            var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
            if (missile)
            {
                // The ground attack missile (its suite's Ground Attack guidance, a liquid engine it relights); armoured: the same with
                // 2 mm of titanium over it.
                if (!game.Factions[ship.FactionOwnerID].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfo)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
                var design = factionInfo.MissileDesigns[Pulsar4X.Factions.OrbitalStrikeQaStart.GroundAttackMissileId];
                if (armoured)
                {
                    design = new OrdnanceDesign(factionInfo, design.Name + " (2 mm titanium)", design.WetMass - design.DryMass, design.Components,
                        armor: (game.StartingGameData.Armor["titanium-armor"], 2));
                    Pulsar4X.Storage.CargoTransferProcessor.AddStartingCount(ship, design, 4);
                }
                if (!fc.GetChildrenInstances()[0].GetAbilityState<WeaponState>().AssignOrdnance(design))
                {
                    Log($"{design.Name} does not fit the tube");
                    yield break;
                }
                Log(FormattableString.Invariant($"Loaded {design.Name}: {design.WetMass:0} kg, {design.DeltaV_ms:0} m/s of Δv"));
            }
            var now = game.TimePulse.GameGlobalDateTime;
            if (missile && !armoured)
            {
                // The colony lock against ground clutter (strike-3, item 4): first a one-warehouse outpost of the same faction a degree east,
                // lost in the bare ground its torch spot lights; then the QA colony, which fills the spot and locks.
                var owner = game.Factions[colony.FactionOwnerID];
                if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
                if (!owner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
                var outpost = Pulsar4X.Colonies.ColonyFactory.CreateColony(owner, ownerFactionInfoDB.Species[0], info.PlanetEntity, 10);
                Pulsar4X.Colonies.ColonySites.Place(outpost, info.SiteLatitudeDeg, info.SiteLongitudeDeg + 1);
                if (!outpost.TryGetDataBlob<ComponentInstancesDB>(out var outpostComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                foreach (var c in outpostComponentInstancesDB.BySlot.Values.ToList())
                    outpost.RemoveComponent(c);
                outpost.AddComponent(warehouse.Design, 1);
                var fleetWindow = Pulsar4X.Client.FleetWindow.GetInstance();
                foreach (var (target, slot, name) in new[] { (outpost, (string?)null, "m00a-fire-control-outpost-ground-clutter"), (colony, warehouse.SlotId, "m00b-fire-control-colony-locked") })
                {
                    SetTargetFireControlOrder.CreateCommand(game, game.TimePulse.GameGlobalDateTime, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, target.Id, slot);
                    StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(1));
                    var t = FireControlTracking.Update(ship, fc, game.TimePulse.GameGlobalDateTime);
                    // One more step, so the window's snapshot of the fire control has the track (the clock is paused).
                    StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(1));
                    Log(FormattableString.Invariant($"Fire control on {NameOf(target)}: locked {t.ActiveLock}, SNR {t.SignalToNoise:0.##}, C/N {t.ClutterToNoise:0.#}, lock range {t.LockRange_m / 1000:0} km, {(FireControlTracking.PositionOf(ship) - (target.TryGetDataBlob<PositionDB>(out var targetPositionDB) ? targetPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition).Length() / 1000:0} km away"));
                    fleetWindow.ShowFireControl(ship.Id);
                    yield return SettleFrames;
                    Shot(name);
                    yield return 2;
                }
                fleetWindow.SetActive(false);
                yield return 2;
            }
            now = game.TimePulse.GameGlobalDateTime;
            SetTargetFireControlOrder.CreateCommand(game, now, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId);
            SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
            GroundStrike.TryGetGeometry(ship, colony, out var g, out var block);
            Log(FormattableString.Invariant($"{(missile ? "Missile" : "Laser")} from {NameOf(ship)} at {g.AltitudeM / 1000:0} km, {GroundStrike.ElevationDeg((ship.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition, colony):0.0} deg above {NameOf(colony)}'s horizon ({block}), at its {warehouse.Design.Name}"));
            long impacts = 0;
            var sw = Stopwatch.StartNew();
            if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
            if (!colonyColonyInfoDB.PlanetEntity.TryGetDataBlob<PositionDB>(out var bodyPos)) throw new KeyNotFoundException(nameof(PositionDB));
            if (!colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
            if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>(out var planetEntityMassVolumeDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Galaxy.MassVolumeDB));
            double bodyRadius = planetEntityMassVolumeDB.RadiusInM;
            // Until a strike on an installation keeps a replay of the colony (a beam's pulses on open ground keep none; the colony's
            // turret's hits on the frigate keep the frigate's). The ground attack missile launches at once and coasts round (launch now,
            // burn later: the colony is too close for a burn now) to its de-orbit burn about an hour and a half on, then flies down for
            // about ten minutes; while it coasts the clock runs a minute a step.
            Entity? flown = null;
            double fastest = 0;
            for (int i = 0; i < 3000 && !game.Damage.Replays.Snapshot().Any(r => r.TargetId == colony.Id); i++)
            {
                var flying = missile ? ship.Manager!.GetAllDataBlobsOfType<Pulsar4X.Weapons.MissileGuidanceDB>().FirstOrDefault(m => m.LaunchedById == ship.Id) : null;
                bool coasting = flying?.BurnAt is { } burnAt && burnAt > game.TimePulse.GameGlobalDateTime.AddSeconds(90);
                StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(missile && (coasting || (flying == null && flown == null)) ? 60 : 2));
                impacts = colony.TryGetDataBlob<ColonyStrikeDB>(out var st) ? st.Impacts : 0;
                if (flying?.OwningEntity is { IsValid: true } m)
                {
                    if (flown == null)
                    {
                        if (!m.TryGetDataBlob<PositionDB>(out var mPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                        if (!colony.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
                        Log(FormattableString.Invariant($"Launched at {game.TimePulse.GameGlobalDateTime:HH:mm:ss}, {(mPositionDB.AbsolutePosition - positionDB2.AbsolutePosition).Length() / 1000:0} km from the colony")
                            + (flying.BurnAt is { } at ? FormattableString.Invariant($", coasting to its de-orbit burn at {at:HH:mm:ss} ({flying.PlannedBurn.Length():0} m/s)") : ""));
                    }
                    flown = m;
                    if (!m.TryGetDataBlob<NewtonMoveDB>(out var newtonMoveDB)) throw new KeyNotFoundException(nameof(NewtonMoveDB));
                    double speed = newtonMoveDB.CurrentVector_ms.Length();
                    fastest = Math.Max(fastest, speed);
                    if (i % 10 == 0 || flying.Braking)
                    {
                        if (!m.TryGetDataBlob<PositionDB>(out var positionDB3)) throw new KeyNotFoundException(nameof(PositionDB));
                        Log(FormattableString.Invariant($"   {(positionDB3.AbsolutePosition - bodyPos.AbsolutePosition).Length() - bodyRadius:0} m up, {speed:0} m/s, {flying.Phase}, predicted miss {flying.GroundMissM:0} m, Δv left {(m.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB) ? newtonThrustAbilityDB : throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB))).DeltaV:0} m/s"));
                    }
                }
                yield return 1;
            }
            if (missile)
            {
                Log(FormattableString.Invariant($"Fastest {fastest:0} m/s"));
                foreach (var line in ship.TryGetDataBlob<GameEngine.Engine.Orders.ShipLogDB>(out var shipBook) ? shipBook.Entries.Where(e => e.Text.Contains("Ground Attack")).Take(10) : Enumerable.Empty<GameEngine.Engine.Orders.ShipLogEntry>())
                    Log("   " + line.Text);
            }
            var record = colony.TryGetDataBlob<ColonyStrikeDB>(out var r) ? r : null;
            Log($"Clock at {game.TimePulse.GameGlobalDateTime:HH:mm:ss} after {sw.Elapsed.TotalSeconds:0.0} s: struck {record?.Impacts ?? 0}, killed {record?.Casualties ?? 0:N0}, destroyed {record?.InstallationsDestroyed ?? 0}");
            foreach (var line in colony.TryGetDataBlob<GameEngine.Engine.Orders.ShipLogDB>(out var book) ? book.Entries.TakeLast(6) : Enumerable.Empty<GameEngine.Engine.Orders.ShipLogEntry>())
                Log("   " + line.Text);
            if (impacts == 0)
                yield break;
            var viewer = DamageReplayWindow.GetInstance();
            viewer.SetActive();
            yield return SettleFrames;
            viewer.AutotestToggleMaximised();
            if (!viewer.AutotestSelectNewestCinematic())
            {
                Log("No replay with a cinematic was stored");
                yield break;
            }
            foreach (int w in Cinematic(viewer, missile ? armoured ? "a01-armoured" : "m01-missile" : "l01-beam", missile ? armoured ? "armoured-missile-strike" : "missile-strike" : "beam-strike"))
                yield return w;
        }

        /// <summary>
        /// The missile point defence play test (<see cref="PointDefenceFlag"/>): the Expanse Flashpoint, DamageSim3D for every fight; a Dart
        /// 5 km out closing at 3 km/s on a ship with a point defence mount, and one round of that mount striking it
        /// (<see cref="MissileDamage.PointDefenceRound"/> and <see cref="MissileDamage.Resolve"/>, as <see cref="PointDefenceProcessor"/>
        /// does); then the same on a Dart with 5 mm of stainless steel armour. Each hit's Hit Replay: the 3D X-ray, the plan, an MP4.
        /// </summary>
        IEnumerable<int> PointDefenceScript()
        {
            yield return 30;
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {Scenario}");
            var activation = lifecycle.QuickstartScenario(Scenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            game.Settings.DamageEngineId = DamageEngineRegistry.DamageSim3DEngineId;
            game.Settings.UseSimpleForOutOfViewNpcCombat = false;
            game.Damage.ResetEngines();
            game.Damage.Replays.CaptureAll = true;
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;

            var owner = game.Factions.Values.First(f => f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var i) && i.MissileDesigns.Values.Any(d => d.Name == "Dart"));
            if (!owner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
            var dart = info.MissileDesigns.Values.First(d => d.Name == "Dart");
            var armoured = new OrdnanceDesign(info, "Dart", dart.WetMass - dart.DryMass, dart.Components, armor: (game.StartingGameData.Armor["stainless-steel-armor"], 5));
            Entity? defender = null;
            PointDefenceAtb? mount = null;
            foreach (var s in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Where(s => s.FactionOwnerID != owner.Id))
            {
                if (!s.TryGetDataBlob<ComponentInstancesDB>(out var sComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                mount = sComponentInstancesDB.BySlot.Values.Select(c => c.Design.TryGetAttribute<PointDefenceAtb>(out var a) ? a : null)
                    .FirstOrDefault(a => a is { HasRound: true });
                if (mount != null)
                {
                    defender = s;
                    break;
                }
            }
            if (defender == null || mount == null)
            {
                Log("No ship with a point defence mount that fires a round");
                yield break;
            }
            Log(FormattableString.Invariant($"Defender {NameOf(defender)}: {mount.RoundMass_kg:0.###} kg {mount.RoundMaterialId} round, {mount.RoundCalibre_m * 1000:0} mm, {mount.MuzzleVelocity_ms:0} m/s"));
            var viewer = DamageReplayWindow.GetInstance();
            int n = 0;
            foreach (var design in new[] { dart, armoured })
            {
                n++;
                // A Dart launched by a ship of its side at the defender (the game's own launch), taken 5 km out, nose on, closing at 3 km/s.
                var launch = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Where(s => s.FactionOwnerID == owner.Id && s.Manager == defender.Manager)
                    .SelectMany(s => (s.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Values.Select(c => (ship: s, launcher: c.Design.TryGetAttribute<MissileLauncherAtb>(out var l) ? l : null)))
                    .FirstOrDefault(x => x.launcher != null && x.launcher.CanLoadOrdnance(design));
                if (launch.launcher == null)
                {
                    Log($"No launcher of faction {owner.Id} in {NameOf(defender)}'s system takes {design.Name} ({design.BodyDiameter_m * 1000:0} mm)");
                    continue;
                }
                Pulsar4X.Storage.CargoTransferProcessor.AddStartingCount(launch.ship, design, 1);
                var missile = MissileProcessor.LaunchMissile(launch.ship, defender, launch.launcher, design, 1);
                if (missile == null)
                {
                    Log($"{NameOf(launch.ship)} did not launch {design.Name}");
                    continue;
                }
                if (!missile.TryGetDataBlob<MissileGuidanceDB>(out var missileGuidanceDB)) throw new KeyNotFoundException(nameof(MissileGuidanceDB));
                var facing = missileGuidanceDB.Facing;
                var offset = -facing * 5000;
                var velocity = facing * 3000;
                var round = MissileDamage.PointDefenceRound(missile, mount, offset, velocity, "point defence");
                ulong seed = SeedTree.Derive(MissileImpactBuilder.MakeSeed(defender.Id, game.TimePulse.GameGlobalDateTime.Ticks), "point-defence-strike", n);
                var hit = MissileDamage.Resolve(missile, new[] { round }, defender, "point defence", seed);
                Log(FormattableString.Invariant($"{design.Name}{(design.ArmorThickness_m > 0 ? $" with {design.Armor.thickness:0} mm {design.Armor.type.UniqueID}" : "")}, {design.DryMass:0.0} kg dry: {hit.Describe()} ({hit.EngineId}, {hit.WallTime.TotalMilliseconds:0} ms, replay {hit.ReplaySequence})"));
                missile.Destroy();
                viewer.SetActive();
                yield return SettleFrames;
                if (!viewer.AutotestSelectNewestRecord())
                {
                    Log("No replay was stored");
                    continue;
                }
                string name = design.ArmorThickness_m > 0 ? "pd-armoured" : "pd-bare";
                foreach (var tab in new[] { "Plan", "Modules", "3D X-ray" })
                {
                    viewer.AutotestShowTab(tab);
                    yield return SettleFrames;
                    Shot($"p{n:00}-{name}-{FileSafe(tab)}");
                    yield return 2;
                }
                foreach (int w in Export(viewer, name + "-xray"))
                    yield return w;
            }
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
                    var owner = game.Factions.Values.FirstOrDefault(f => (f.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).ShipDesigns.Values.Any(d => d.Name == name));
                    if (owner == null)
                    {
                        Log($"No faction has the design {name}");
                        continue;
                    }
                    if (!owner.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
                    var design = factionInfoDB2.ShipDesigns.Values.First(d => d.Name == name);
                    var planet = (game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
                        .First().TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).PlanetEntity;
                    // A ship of the design the scenario starts with (the Tanker I is full of methalox), else a new one. The Gunship is
                    // always new, beside the colony as in DamageSim3DPluginTests, so its raking shot is the same line.
                    var ship = (name == "Sanctum Adroit Gunship" ? null : game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
                                   .Where(s => (s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB) ? sShipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Name == name).OrderBy(s => s.Id).FirstOrDefault())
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
                            var fires = record?.Replay?.Modules?.Where(m => m.OnFire).Select(m => m.SlotId).ToList() ?? new List<string>();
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
                .Where(s => (s.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) ? shipInfoDB : throw new KeyNotFoundException(nameof(ShipInfoDB))).Design?.Name == "Truman-class Dreadnought").OrderBy(s => s.Id).FirstOrDefault();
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
                if (!original.TryGetDataBlob<ShipInfoDB>(out var originalShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                if (!original.TryGetDataBlob<Pulsar4X.Movement.PositionDB>(out var originalPositionDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Movement.PositionDB));
                var ship = ShipFactory.CreateShip(originalShipInfoDB.Design!, game.Factions[original.FactionOwnerID],
                    originalPositionDB.Parent!, ejectable ? "Truman (ejectable magazines)" : "Truman (fixed magazines)");
                if (!original.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB));
                var from = cargoStorageDB.TypeStores[Pulsar4X.Damage.MagazineCookOff.OrdnanceStoreTypeId];
                if (!ship.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var cargo)) throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB));
                foreach (var (id, units) in from.CurrentStoreInUnits)
                    add.Invoke(null, new object[] { cargo, from.GetCargoables()[id], units });
                if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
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
                int left = ship.IsValid ? (ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Count : 0;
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
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var hold = componentInstancesDB.BySlot.Values
                .Select(c => c.Design.TryGetAttribute<Pulsar4X.Storage.CargoStorageAtb>(out var atb) ? atb : null)
                .FirstOrDefault(a => a != null && a.StoreTypeID != ShipDesignLayout.FuelStoreTypeId);
            if (hold == null)
                return "no cargo hold";
            var good = (game.Factions.Values.First(f => f.Id == ship.FactionOwnerID).TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).Data.CargoGoods.GetAll().Values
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
            Log("Starting the doom asteroid impact test start (Warp Tech Start, Ellie 3 days out)");
            var activation = lifecycle.QuickstartDoomImpactStart(12345) ?? throw new InvalidOperationException("the scenario gave no game");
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
                         .Where(c => (c.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).PlanetEntity?.Id == doom.TargetBodyId))
            {
                var strike = colony.TryGetDataBlob<Pulsar4X.Weapons.ColonyStrikeDB>(out var st) ? st : null;
                Log($"   {NameOf(colony)}: {(colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB))).Population.Values.Sum():N0} people left; "
                    + $"{(colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).BySlot.Count} installations left; struck {strike?.Impacts ?? 0}, killed directly {strike?.Casualties ?? 0:N0}, destroyed {strike?.InstallationsDestroyed ?? 0}");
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
            {
                if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                foreach (var fc in componentInstancesDB.BySlot.Values.Where(c => c.HasAblity<FireControlAbilityState>()))
                    SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.UniqueID, SetOpenFireControlOrder.FireModes.CeaseFire);
            }
            var target = DamageSim3DTestHit.PickShip(game) ?? throw new InvalidOperationException("no ship to hit");
            if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var at = positionDB.AbsolutePosition;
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
