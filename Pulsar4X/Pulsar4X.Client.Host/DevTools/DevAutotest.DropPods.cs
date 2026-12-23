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
        /// <summary>With <see cref="Flag"/>: the prefab-drop-pods-1219 job's shots (<see cref="DropPodsScript"/>).</summary>
        public const string DropPodsFlag = "--dev-autotest-drop-pods";

        static bool DropPodsFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, DropPodsFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Prefab drop pods 1219. In the Warp Tech quickstart: a bare new colony on Mars and one on Luna (no installations, no
        /// warehouse), and a stock Freighter (Shuttlebay 6 Standard, 1,500 m/s) in low orbit over each, carrying stock prefabs. Shots:
        /// the cargo transfer window over Mars refusing ordinary cargo, then offering and taking the drop pods; a Prefab Auto Mine
        /// (a six-pod salvo) and then a Prefab Spaceport coming down on Mars (reentry, parachutes, touchdown, landed), the colony now
        /// lifting through its Spaceport; then the same window and a retro-rocket landing on Luna. The animation is frozen at set
        /// times for the shots (<see cref="DropPodLandingAnimation.AutotestTime"/>).
        /// </summary>
        IEnumerable<int> DropPodsScript()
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
            var mars = BodyNamed("Mars");
            var luna = BodyNamed("Luna");

            var freighter = info.ShipDesigns.Values.FirstOrDefault(d => d.Name == "Freighter")
                ?? info.ShipDesigns.Values.First(d => d.Components.Any(c => c.design.HasAttribute<CargoTransferAtb>()));
            freighter.GetOrCreateLayout(game.StartingGameData);
            ComponentDesign Prefab(string name) => info.ComponentDesigns.Values.FirstOrDefault(d => d.Name == name)
                ?? throw new InvalidOperationException("no stock design " + name);
            var spaceport = Prefab("Prefab Spaceport");
            var mine = Prefab("Prefab Auto Mine");
            Log(FormattableString.Invariant($"Prefab Spaceport {spaceport.MassPerUnit} kg: {DropPods.PodsPerUnit(spaceport)} pods; Prefab Auto Mine {mine.MassPerUnit} kg: {DropPods.PodsPerUnit(mine)} pods"));

            (Entity colony, Entity ship) Setup(Entity body, string colonyName, string shipName)
            {
                var colony = ColonyFactory.CreateColony(faction, info.Species[0], body, 1000);
                if (!colony.TryGetDataBlob<NameDB>(out var names)) throw new KeyNotFoundException(nameof(NameDB));
                names.SetName(faction.Id, colonyName);
                if (!body.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                double radius = massVolumeDB.RadiusInM;
                var ship = ShipFactory.CreateShip(freighter, faction, new Orbital.Vector3(radius + 250_000, 0, 0), body, shipName);
                return (colony, ship);
            }
            var (marsColony, marsShip) = Setup(mars, "Mars Landing", "Freighter Ares");
            var (lunaColony, lunaShip) = Setup(luna, "Luna Landing", "Freighter Selene");
            ComponentInstance Crate(Entity ship, ComponentDesign design)
            {
                CargoTransferProcessor.AddStartingCount(ship, design, 1);
                if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                return cargoStorageDB.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).OfType<ComponentInstance>()
                    .Last(c => c.Design == design);
            }
            var marsCrates = new[] { Crate(marsShip, mine), Crate(marsShip, spaceport) };
            var lunaCrate = Crate(lunaShip, spaceport);
            var iron = info.Data.CargoGoods.GetAny("iron");
            if (iron != null)
                CargoTransferProcessor.AddStartingCount(marsShip, iron, 500);
            foreach (var (colony, ship) in new[] { (marsColony, marsShip), (lunaColony, lunaShip) })
            {
                var leg = SurfaceLaunch.LegOf(ship, colony);
                if (!ship.TryGetDataBlob<CargoStorageDB>(out var hold)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                Log(FormattableString.Invariant($"{NameOf(ship)} over {NameOf(leg.Body ?? colony)}: way down {leg.Dv_mps:0} m/s, deorbit {leg.DeorbitDv_mps:0} m/s, air {leg.Atmosphere}; ")
                    + FormattableString.Invariant($"ship bays {hold.TransferRate:0.##} kg/s to {hold.TransferRangeDv_mps:0} m/s; ordinary rate {SurfaceLaunch.Rate(ship, colony):0.##} kg/s, drop pods {DropPods.Rate(ship, colony):0.##} kg/s; ")
                    + $"ordinary cargo: {SurfaceLaunch.BlockedReason(ship, colony, faction.Id) ?? "(not blocked)"}");
            }

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));
            // A minute of game time, so the client's snapshots have the new colonies (and their names) and the freighters' holds.
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;

            // ---- the cargo transfer window over Mars ----
            var transfer = CreateTransferWindow.GetInstance();
            transfer.SetLeft(marsShip.Id, activation.SystemId);
            transfer.SetRight(marsColony.Id);
            transfer.SetActive(true);
            yield return SettleFrames;
            Shot("dp-transfer-mars-offered");
            yield return 2;
            if (iron != null)
            {
                transfer.AutotestSubmit(marsShip.Id, marsColony.Id, iron.ID, 100);
                yield return 30;
                Shot("dp-transfer-mars-iron-refused");
                yield return 2;
            }
            transfer.AutotestSelect(true, marsCrates[1].ID, 1);
            yield return SettleFrames;
            Shot("dp-transfer-mars-spaceport-selected");
            yield return 2;
            transfer.SetLeft(marsShip.Id, activation.SystemId); // clears the selection
            transfer.AutotestSubmit(marsShip.Id, marsColony.Id, marsCrates[0].ID, 1);
            yield return 30;
            Shot("dp-transfer-mars-mine-accepted");
            yield return 2;
            transfer.SetActive(false);

            // ---- the six-pod salvo of a Prefab Auto Mine onto bare Mars ----
            var colonies = ColonyLayoutWindow.GetInstance();
            if (!RunUntilLanded(game, marsColony, mine, TimeSpan.FromMinutes(30)))
                Log("The Prefab Auto Mine did not land");
            colonies.Open(marsColony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("dp-mars-mine", new[] { (0.9, "reentry"), (2.6, "reentry-late"), (4.4, "parachutes"), (7.4, "touchdown"), (11.0, "landed") }))
                yield return shot;

            // ---- then the Prefab Spaceport (two pods), which sets itself up and lifts cargo from then on ----
            transfer.SetLeft(marsShip.Id, activation.SystemId);
            transfer.SetRight(marsColony.Id);
            transfer.SetActive(true);
            transfer.AutotestSubmit(marsShip.Id, marsColony.Id, marsCrates[1].ID, 1);
            yield return 30;
            Shot("dp-transfer-mars-spaceport-accepted");
            yield return 2;
            transfer.SetActive(false);
            if (!RunUntilLanded(game, marsColony, spaceport, TimeSpan.FromMinutes(30)))
            {
                Log("The Prefab Spaceport did not land");
                LogTransferState(marsShip, marsColony);
            }
            Log(FormattableString.Invariant($"Mars Landing after the drop: lifts {SurfaceLaunch.Rate(marsColony, marsShip):0.##} kg/s to orbit; ordinary cargo down {SurfaceLaunch.Rate(marsShip, marsColony):0.##} kg/s; ")
                + $"lift blocked: {SurfaceLaunch.BlockedReason(marsColony, marsShip, faction.Id) ?? "(no)"}");
            colonies.Open(marsColony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("dp-mars-spaceport", new[] { (1.0, "reentry"), (4.0, "parachutes"), (7.6, "touchdown") }))
                yield return shot;

            // ---- Luna: the window, then retro-rockets ----
            colonies.SetActive(false);
            transfer.SetLeft(lunaShip.Id, activation.SystemId);
            transfer.SetRight(lunaColony.Id);
            transfer.SetActive(true);
            transfer.AutotestSelect(true, lunaCrate.ID, 1);
            yield return SettleFrames;
            Shot("dp-transfer-luna-spaceport-selected");
            yield return 2;
            transfer.SetLeft(lunaShip.Id, activation.SystemId);
            transfer.AutotestSubmit(lunaShip.Id, lunaColony.Id, lunaCrate.ID, 1);
            yield return 30;
            Shot("dp-transfer-luna-accepted");
            yield return 2;
            transfer.SetActive(false);
            if (!RunUntilLanded(game, lunaColony, spaceport, TimeSpan.FromMinutes(30)))
                Log("The Prefab Spaceport did not land on Luna");
            colonies.Open(lunaColony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("dp-luna-spaceport", new[] { (1.2, "retro-high"), (4.0, "retro-low"), (6.0, "retro-dust"), (7.8, "touchdown") }))
                yield return shot;
            DropPodLandingAnimation.AutotestTime = null;
            colonies.SetActive(false);
        }

        /// <summary>What a stalled transfer looks like: both ends' queues, transfer blobs, escrow and rates.</summary>
        void LogTransferState(Entity ship, Entity colony)
        {
            foreach (var end in new[] { ship, colony })
            {
                string queue = end.TryGetDataBlob<GameEngine.Engine.Orders.ActionQueueDB>(out var q)
                    ? string.Join("; ", q.ActionList.Select(a => $"{a.Name} {a.Status} running {a.IsRunning}")) : "(no queue)";
                Log($"{NameOf(end)}: transfer blob {end.HasDataBlob<CargoTransferDB>()}; queue: {queue}");
                if (end.TryGetDataBlob<CargoTransferDB>(out var t))
                {
                    var held = t.GetItemsToTransfer();
                    Log($"  items to transfer: {string.Join(", ", held.Select(h => $"{h.item?.Name} {h.unitCount}"))}");
                }
            }
            var leg = SurfaceLaunch.LegOf(ship, colony);
            if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Log(FormattableString.Invariant($"  leg {leg.Dv_mps:0} m/s, deorbit {leg.DeorbitDv_mps:0}; pod rate {DropPods.EndRate(ship, shipCargoStorageDB, ship, colony, leg):0.##}; ordinary {SurfaceLaunch.Rate(ship, colony):0.##}"));
        }

        /// <summary>Steps the game a minute at a time until <paramref name="design"/> is installed on <paramref name="colony"/> (or stored there).</summary>
        bool RunUntilLanded(Game game, Entity colony, ComponentDesign design, TimeSpan limit)
        {
            var start = game.TimePulse.GameGlobalDateTime;
            bool Landed() => (colony.TryGetDataBlob<ComponentInstancesDB>(out var ci) && ci.ComponentsByDesign.TryGetValue(design.UniqueID, out var list) && list.Count > 0)
                || (colony.TryGetDataBlob<DropPodLandingsDB>(out var pods) && pods.Landings.Any(l => l.Name == design.Name));
            while (!Landed() && game.TimePulse.GameGlobalDateTime - start < limit)
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            var record = colony.TryGetDataBlob<DropPodLandingsDB>(out var landings) ? landings.Landings.LastOrDefault() : null;
            Log(FormattableString.Invariant($"{design.Name} on {NameOf(colony)} after {(game.TimePulse.GameGlobalDateTime - start).TotalMinutes:0} min: landed {Landed()}; ")
                + (record == null ? "no landing record" : $"record: {record.Units} x {record.Name} in {record.Pods} pods, air {record.Atmosphere}, set up {record.Deployed}"));
            return Landed();
        }

        /// <summary>The landing animation frozen at each time for a shot, after the colony window's Layout tab has had frames to pick the landing up.</summary>
        IEnumerable<int> AnimationShots(string tag, (double Seconds, string Name)[] times)
        {
            DropPodLandingAnimation.AutotestTime = 0;
            ColonyLayoutDisplay.AutotestReplay = true;
            yield return SettleFrames * 2;
            foreach (var (seconds, name) in times)
            {
                DropPodLandingAnimation.AutotestTime = seconds;
                yield return 6;
                Shot($"{tag}-{name}");
                yield return 2;
            }
        }
    }
}
