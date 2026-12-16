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
        /// <summary>With <see cref="Flag"/>: the Orbital Strike QA frigate's missile on the hostile colony, and its cinematic (<see cref="StrikeScript"/>).</summary>
        public const string MissileFlag = "--dev-autotest-missile-strike";
        /// <summary>With <see cref="Flag"/>: the Orbital Strike QA frigate's laser on the hostile colony, and its cinematic (<see cref="StrikeScript"/>).</summary>
        public const string BeamFlag = "--dev-autotest-beam-strike";
        /// <summary>With <see cref="Flag"/> and <see cref="MissileFlag"/>: the missile comes down at its real speed, with a skin of titanium armour on it.</summary>
        public const string ArmouredFlag = "--dev-autotest-armoured";
        /// <summary>With <see cref="Flag"/>: a point defence round on a bare Dart and on an armoured one, through DamageSim3D (<see cref="PointDefenceScript"/>).</summary>
        public const string PointDefenceFlag = "--dev-autotest-missile-pd";
        const string StrikeScenario = "Pulsar4x.Scenario.OrbitalStrikeQA";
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

        public DevAutotest(PulsarMainWindow window, string folder, bool colonyImpact = false, bool doomImpact = false, bool bombard = false,
            bool missile = false, bool beam = false, bool armoured = false, bool pointDefence = false)
        {
            _window = window;
            _state = window.State;
            _folder = folder;
            Directory.CreateDirectory(folder);
            _log = new StreamWriter(Path.Combine(folder, "autotest.log"), append: false) { AutoFlush = true };
            _script = (pointDefence ? PointDefenceScript() : missile ? StrikeScript(true, armoured) : beam ? StrikeScript(false) : bombard ? BombardScript() : doomImpact ? DoomScript() : colonyImpact ? ColonyScript() : Script()).GetEnumerator();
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
            int installations = colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count;
            yield return 30;
            var site = Pulsar4X.Colonies.Impact.ColonySite3DBuilder.Build(colony);
            var hall = site.Cells.FirstOrDefault(c => c.Kind == "admin") ?? site.Cells[0];

            // The shooter, as the Orbital Strike QA start places its frigate.
            var body = colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity;
            var faction = game.Factions[colony.FactionOwnerID];
            // Any ship design will do (the shooter only gives the position and velocity); the player's faction may have none of its own.
            var design = game.Factions.Values.Where(f => f.HasDataBlob<Pulsar4X.Factions.FactionInfoDB>())
                .SelectMany(f => f.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>().ShipDesigns.Values).First();
            double bodyRadius = body.GetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>().RadiusInM, bodyMass = body.GetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>().MassDry;
            var siteUp = Pulsar4X.Orbital.Vector3.Normalise(colony.GetDataBlob<PositionDB>().RelativePosition);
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
            Log(FormattableString.Invariant($"Shooter {g.AltitudeM / 1000:0} km up at {g.ShooterVelocity.Length():0} m/s, {GroundStrike.ElevationDeg(ship.GetDataBlob<PositionDB>().AbsolutePosition, colony):0.0} deg above the colony's horizon; ")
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
            Log(FormattableString.Invariant($"Bombard {NameOf(colony)}: {mass:N0} kg tungsten rod (r {radius:0.00} m, {mass / (tungsten * Math.PI * radius * radius):0.0} m long, C_D {drag}) at {v.Length():0} m/s, {angle:0.0} deg from {from:0}, aimed at {hall.Name}: {outcome}; installations {colony.GetDataBlob<ComponentInstancesDB>().BySlot.Count} of {installations}"));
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
                .Single(s => s.GetDataBlob<ShipInfoDB>().Design.UniqueID == Pulsar4X.Factions.OrbitalStrikeQaStart.ShipDesignId);
            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 30;
            var fireControls = ship.GetDataBlob<ComponentInstancesDB>().BySlot.Values
                .Where(c => c.HasAblity<FireControlAbilityState>()).Select(c => c.GetAbilityState<FireControlAbilityState>()).ToList();
            var fc = fireControls.First(f => f.GetChildrenInstances().Length == 1 && (missile
                ? f.GetChildrenInstances()[0].Design.HasAttribute<MissileLauncherAtb>()
                : f.GetChildrenInstances()[0].Design.HasAttribute<GenericBeamWeaponAtb>()));
            var warehouse = GroundStrike.Installations(colony).First(i => i.Design.Name == "Warehouse");
            var now = game.TimePulse.GameGlobalDateTime;
            SetTargetFireControlOrder.CreateCommand(game, now, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, colony.Id, warehouse.SlotId);
            SetOpenFireControlOrder.CreateCmd(game, ship.FactionOwnerID, ship.Id, fc.ComponentInstance.UniqueID, SetOpenFireControlOrder.FireModes.OpenFire);
            GroundStrike.TryGetGeometry(ship, colony, out var g, out var block);
            Log(FormattableString.Invariant($"{(missile ? "Missile" : "Laser")} from {NameOf(ship)} at {g.AltitudeM / 1000:0} km, {GroundStrike.ElevationDeg(ship.GetDataBlob<PositionDB>().AbsolutePosition, colony):0.0} deg above {NameOf(colony)}'s horizon ({block}), at its {warehouse.Design.Name}"));
            long impacts = 0;
            var sw = Stopwatch.StartNew();
            var bodyPos = colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity.GetDataBlob<PositionDB>();
            double bodyRadius = colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity.GetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>().RadiusInM;
            // Until a strike on an installation keeps a replay of the colony (a beam's pulses on open ground keep none; the colony's
            // turret's hits on the frigate keep the frigate's).
            for (int i = 0; i < 300 && !game.Damage.Replays.Snapshot().Any(r => r.TargetId == colony.Id); i++)
            {
                StepTo(game, game.TimePulse.GameGlobalDateTime.AddSeconds(2));
                impacts = colony.TryGetDataBlob<ColonyStrikeDB>(out var st) ? st.Impacts : 0;
                // The game's missiles fly straight, without the planet's gravity, so on the arc they are launched along they pass
                // over the colony and miss (REPORT). For the cinematic the frigate's own missile is set off as it comes down past
                // 140 km, through the game's impact sink, along its own path. At the 9 km/s it really has, its casing burns through
                // high up and nothing reaches the ground (MissileEntryTests), so it is set off at 3 km/s along that path, as if a
                // terminal burn had braked it: the speed a stock missile survives.
                var flying = missile ? ship.Manager.GetAllDataBlobsOfType<Pulsar4X.Weapons.MissileGuidanceDB>().FirstOrDefault(m => m.LaunchedById == ship.Id) : null;
                if (flying?.OwningEntity is { IsValid: true } m && (m.GetDataBlob<PositionDB>().AbsolutePosition - bodyPos.AbsolutePosition).Length() - bodyRadius < 140_000)
                {
                    var p0 = m.GetDataBlob<PositionDB>().AbsolutePosition - colony.GetDataBlob<PositionDB>().AbsolutePosition;
                    var t0 = game.TimePulse.GameGlobalDateTime;
                    StepTo(game, t0.AddSeconds(1));
                    if (!m.IsValid)
                        continue;
                    var p1 = m.GetDataBlob<PositionDB>().AbsolutePosition - colony.GetDataBlob<PositionDB>().AbsolutePosition;
                    var path = (p1 - p0) / (game.TimePulse.GameGlobalDateTime - t0).TotalSeconds;
                    // Armoured: at the speed it really has, with 2 mm of titanium over it (as if the frigate's missile were designed so).
                    double speed = armoured ? path.Length() : 3000;
                    var rel = Pulsar4X.Orbital.Vector3.Normalise(path) * speed;
                    Log(FormattableString.Invariant($"Missile {m.Id} at {(m.GetDataBlob<PositionDB>().AbsolutePosition - bodyPos.AbsolutePosition).Length() - bodyRadius:0} m up, {p1.Length():0} m from the colony, {path.Length():0} m/s along its path: set off at {speed:0} m/s along that path"));
                    var factionInfo = game.Factions[ship.FactionOwnerID].GetDataBlob<Pulsar4X.Factions.FactionInfoDB>();
                    var bare = factionInfo.MissileDesigns[Pulsar4X.Factions.OrbitalStrikeQaStart.MissileId];
                    var design = bare;
                    if (armoured)
                    {
                        design = new OrdnanceDesign(factionInfo, design.Name + " (2 mm titanium)", design.WetMass - design.DryMass, design.Components,
                            armor: (game.StartingGameData.Armor["titanium-armor"], 2));
                    }
                    var when = game.TimePulse.GameGlobalDateTime;
                    var result = Pulsar4X.Weapons.MissileImpactBuilder.Build(new Pulsar4X.Weapons.MissileDetonationContext
                    {
                        MissileEntityId = m.Id,
                        TargetEntityId = colony.Id,
                        LaunchedByEntityId = flying.LaunchedById,
                        FactionId = m.FactionOwnerID,
                        TargetFactionId = colony.FactionOwnerID,
                        SystemId = m.Manager.ManagerID,
                        MissileCount = m.TryGetDataBlob<Pulsar4X.Weapons.ProjectileInfoDB>(out var info) ? info.Count : 1,
                        Trigger = Pulsar4X.Weapons.MissileDetonationTrigger.Contact,
                        DetonationTime = when,
                        DetonationPoint_m = colony.GetDataBlob<PositionDB>().AbsolutePosition,
                        RelativeVelocity_ms = rel,
                        Facing = flying.Facing,
                        MissileMass_kg = armoured ? design.WetMass : m.GetDataBlob<Pulsar4X.Galaxy.MassVolumeDB>().MassTotal,
                        MissileRadius_m = flying.BodyRadius_m,
                        MissileLength_m = flying.BodyLength_m,
                        Warheads = flying.Warheads,
                        Seed = Pulsar4X.Weapons.MissileImpactBuilder.MakeSeed(m.Id, when.Ticks),
                        TargetRadius_m = GroundStrike.MissileFuzeRadiusM,
                    });
                    // As DamageMissileImpactSink.OnGround, but landed on the aimed warehouse: in the game a missile strikes the whole
                    // colony (its aim is not carried, plans/space-to-ground-combat.md question 6), mostly its open ground, which keeps
                    // no cinematic.
                    var up = Pulsar4X.Orbital.Vector3.Normalise(colony.GetDataBlob<PositionDB>().AbsolutePosition - bodyPos.AbsolutePosition);
                    var patch = Pulsar4X.Colonies.Impact.ColonySurfacePatch.At(colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity.Id, "", 1, 1,
                        new Pulsar4X.Damage.Abstractions.Vec3d(up.X, up.Y, up.Z));
                    var (angle, from) = patch.Incoming(new Pulsar4X.Damage.Abstractions.Vec3d(rel.X, rel.Y, rel.Z));
                    var air = Pulsar4X.Colonies.Impact.EntryAir.Of(colony.GetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().PlanetEntity)!;
                    var fall = Pulsar4X.Weapons.MissileEntry.Run(air, design, game.StartingGameData, design.WetMass - design.DryMass, rel.Length(), angle);
                    if (armoured)
                    {
                        var bareFall = Pulsar4X.Weapons.MissileEntry.Run(air, bare, game.StartingGameData, bare.WetMass - bare.DryMass, rel.Length(), angle);
                        Log(FormattableString.Invariant($"   bare, the same way: {(bareFall.Survives ? "survives" : bareFall.Fall.BrokeUp ? "breaks up" : "burns through")} at {bareFall.FailAltitudeM / 1000:0.0} km"));
                    }
                    Log(FormattableString.Invariant($"   its fall: {angle:0.0} deg from {from:0}; {(fall.Survives ? "survives" : fall.Fall.BrokeUp ? "breaks up" : "burns through")} at {fall.FailAltitudeM / 1000:0.0} km; ground {fall.Fall.EndSpeedMs:0} m/s, ablated {fall.Fall.AblatedMassKg:0.##} kg of a {fall.Casing.CasingKg:0.##} kg {fall.Casing.PartMat} casing"));
                    var events = Pulsar4X.Weapons.DamageMissileImpactSink.GroundEvents(result, fall);
                    var approach = new GroundApproach(from, angle) { CameThroughTheAir = true, MissileSpeedMs = rel.Length(), MissileFall = fall };
                    var landed = GroundStrike.Land(colony, events, warehouse.SlotId, 0, ship, design.Name, when, approach);
                    Log($"   landed on the {warehouse.Design.Name}: {landed}");
                    m.Destroy();
                    impacts = colony.TryGetDataBlob<ColonyStrikeDB>(out var st2) ? st2.Impacts : 0;
                }
                yield return 1;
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
            var info = owner.GetDataBlob<Pulsar4X.Factions.FactionInfoDB>();
            var dart = info.MissileDesigns.Values.First(d => d.Name == "Dart");
            var armoured = new OrdnanceDesign(info, "Dart", dart.WetMass - dart.DryMass, dart.Components, armor: (game.StartingGameData.Armor["stainless-steel-armor"], 5));
            Entity? defender = null;
            PointDefenceAtb? mount = null;
            foreach (var s in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Where(s => s.FactionOwnerID != owner.Id))
            {
                mount = s.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Select(c => c.Design.TryGetAttribute<PointDefenceAtb>(out var a) ? a : null)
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
                    .SelectMany(s => s.GetDataBlob<ComponentInstancesDB>().BySlot.Values.Select(c => (ship: s, launcher: c.Design.TryGetAttribute<MissileLauncherAtb>(out var l) ? l : null)))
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
                var facing = missile.GetDataBlob<MissileGuidanceDB>().Facing;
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
