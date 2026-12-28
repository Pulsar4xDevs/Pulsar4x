using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the prefab-drop-pods-exit-1219 job's shots (<see cref="DropPodExitScript"/>).</summary>
        public const string DropPodExitFlag = "--dev-autotest-drop-pod-exit";

        static bool DropPodExitFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DropPodExitFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Prefab drop pods exit 1219. In the Warp Tech quickstart: a bare new colony on Mars and one on Luna, and a stock Freighter in
        /// low orbit (250 km) over each carrying a Prefab Auto Mine (six pods). Each drops its mine with the cargo command; the system
        /// map is shot at set game times into the drop (close by the ship as the pods leave its hatch, then wider with the planet), so
        /// the pods are caught leaving and falling. Last, Mars's colony window, Layout, Side view: the ground landing animation.
        /// </summary>
        IEnumerable<int> DropPodExitScript()
        {
            _window.Maximize();
            yield return 30;
            _state.GameSettings.ShowTutorial = false; // not saved: the run never saves settings
            var lifecycle = GameLifecycle.Instance ?? throw new InvalidOperationException("no game lifecycle");
            Log($"Starting {ColonyScenario}; window {_window.Width} x {_window.Height}");
            var activation = lifecycle.QuickstartScenario(ColonyScenario, 12345) ?? throw new InvalidOperationException("the scenario gave no game");
            var game = lifecycle.Game!;
            game.Settings.EnforceSingleThread = true;
            var faction = lifecycle.Faction ?? throw new InvalidOperationException("no player faction");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var sol = game.Systems.Single(s => s.ID == activation.SystemId);
            Entity BodyNamed(string name) => sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
            var freighter = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter")
                ?? info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()));
            freighter.GetOrCreateLayout(game.StartingGameData);
            var mine = info.ComponentDesigns.Values.FirstOrDefault(d => d.Name == "Prefab Auto Mine")
                ?? throw new InvalidOperationException("no stock Prefab Auto Mine");
            Log(FormattableString.Invariant($"Prefab Auto Mine {mine.MassPerUnit} kg: {DropPods.PodsPerUnit(mine)} pods"));

            (Entity colony, Entity ship, ComponentInstance crate) Setup(string bodyName, string colonyName, string shipName)
            {
                var body = BodyNamed(bodyName);
                var colony = ColonyFactory.CreateColony(faction, info.Species[0], body, 1000);
                if (!colony.TryGetDataBlob<NameDB>(out var colonyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
                colonyNameDB.SetName(faction.Id, colonyName);
                if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                double radius = massVolumeDB.RadiusInM;
                var ship = ShipFactory.CreateShip(freighter, faction, new Orbital.Vector3(radius + 250_000, 0, 0), body, shipName);
                CargoTransferProcessor.AddStartingCount(ship, mine, 1);
                if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                var crate = cargoStorageDB.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).OfType<ComponentInstance>()
                    .Last(c => c.Design == mine);
                return (colony, ship, crate);
            }
            // The ship's latest drop as the map's view sees it: start, gap, fall, pods drawn, still running.
            (DateTime Start, double Gap, double Flight, int Drawn, int Pods, bool Running, bool Air)? Stream(Entity ship)
            {
                if (!ship.TryGetDataBlob<DropPodDropsDB>(out var d) || d.Drops.Count == 0)
                    return null;
                var drop = d.Drops[^1];
                int drawn = Math.Clamp(drop.Pods, 1, DropPodExits.MaxDrawn);
                var (gap, flight) = DropPodExits.Timing(drawn, drop.DurationS());
                return (drop.StartedAt, gap, flight, drawn, drop.Pods, !drop.Done, drop.Atmosphere);
            }
            var drops = new[] { ("mars", Setup("Mars", "Mars Landing", "Freighter Ares")), ("luna", Setup("Luna", "Luna Landing", "Freighter Selene")) };

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;

            foreach (var (tag, (colony, ship, crate)) in drops)
            {
                var leg = SurfaceLaunch.LegOf(ship, colony);
                Log(FormattableString.Invariant($"{NameOf(ship)} over {NameOf(leg.Body ?? colony)}: air {leg.Atmosphere}, drop pods {DropPods.Rate(ship, colony):0.##} kg/s, ordinary {SurfaceLaunch.Rate(ship, colony):0.##} kg/s"));
                if (!CargoTransferOrder.CreateCommands(faction.Id, ship, colony, new List<(ICargoable, long)> { (crate, -1) }))
                {
                    Log($"{tag}: the cargo command refused the drop");
                    continue;
                }
                var limit = game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(30);
                while (!(ship.TryGetDataBlob<DropPodDropsDB>(out var d) && d.Drops.Count > 0) && game.TimePulse.GameGlobalDateTime < limit)
                    StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromSeconds(10));
                if (Stream(ship) is not { } stream)
                {
                    Log($"{tag}: no drop pods on the map");
                    LogTransferState(ship, colony);
                    continue;
                }
                Log(FormattableString.Invariant($"{tag}: stream of {stream.Drawn}/{stream.Pods} pods from {stream.Start:HH:mm:ss}, gap {stream.Gap:0} s, fall {stream.Flight:0} s, air {stream.Air}"));

                // Shots at set times into the stream (seconds from its start), each at a few zooms (pixels per AU).
                var start = stream.Start;
                double gap = stream.Gap, flight = stream.Flight;
                var shots = new (string Name, double AtS, float[] Zooms)[]
                {
                    ("first-out", 0.03 * flight, new[] { 6e11f, 1.5e11f }),
                    ("second-out", gap + 0.035 * flight, new[] { 6e11f, 2e10f }),
                    ("stream", 2 * gap + 0.3 * flight, new[] { 2e10f, 4e8f, 1.2e8f }),
                    ("falling", 3 * gap + 0.55 * flight, new[] { 4e8f, 1.2e8f, 5e7f }),
                    ("entry", 5 * gap + 0.85 * flight, new[] { 4e8f, 1.2e8f, 5e7f }),
                };
                foreach (var (name, atS, zooms) in shots)
                {
                    var at = start + TimeSpan.FromSeconds(atS);
                    if (at > game.TimePulse.GameGlobalDateTime)
                        StepTo(game, at);
                    var now = Stream(ship);
                    Log(FormattableString.Invariant($"{tag}-{name} at +{(game.TimePulse.GameGlobalDateTime - start).TotalSeconds:0} s: ")
                        + (now is not { } n ? "no stream" : FormattableString.Invariant($"running {n.Running}, gap {n.Gap:0} s, fall {n.Flight:0} s"))
                        + $"; landed {colony.TryGetDataBlob<DropPodLandingsDB>(out var l) && l.Landings.Count > 0}");
                    foreach (var zoom in zooms)
                    {
                        _state.Camera.PinToEntity(ship.Id, activation.SystemId, _state);
                        _state.Camera.SetZoomLevel(zoom);
                        yield return 40;
                        Shot($"dpx-{tag}-{name}-{zoom:0.#e0}");
                        yield return 2;
                    }
                }
                if (!RunUntilLanded(game, colony, mine, TimeSpan.FromHours(4)))
                    LogTransferState(ship, colony);
            }

            // ---- the ground landing animation is still there ----
            var colonies = ColonyLayoutWindow.GetInstance();
            colonies.Open(drops[0].Item2.colony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("dpx-mars-side", new[] { (2.6, "reentry-late"), (4.4, "parachutes") }))
                yield return shot;
            DropPodLandingAnimation.AutotestTime = null;
            colonies.SetActive(false);
        }
    }
}
