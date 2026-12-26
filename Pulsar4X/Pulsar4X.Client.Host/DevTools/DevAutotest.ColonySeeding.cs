using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    public sealed partial class DevAutotest
    {
        /// <summary>With <see cref="Flag"/>: the construction-bay-seeding-1219 job's shots (<see cref="ColonySeedingScript"/>).</summary>
        public const string ColonySeedingFlag = "--dev-autotest-colony-seeding";

        static bool ColonySeedingFrom() => Environment.GetCommandLineArgs().Any(a => string.Equals(a, ColonySeedingFlag, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Construction bay seeding 1219, in the Warp Tech quickstart. Shots: the Prefab Construction Office and Prefab Infrastructure
        /// designers with their Power Source dropdown (then with Fuel Cells unlocked); a bare colony on Mars with a Freighter and a
        /// Colony Ship over it; the Colony Ship's Construction Bay refused there, with the reason; the Freighter dropping the
        /// self-setting-up office and infrastructure, then packed prefabs, then colonists by drop pod (the transfer window and the
        /// landings); the colony's Construction tab as the colonists take the posts and the office assembles the prefabs; and the
        /// bay allowed once the assembled Spaceport lifts to orbit.
        /// </summary>
        IEnumerable<int> ColonySeedingScript()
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
            var mars = sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().First(b => (b.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Mars");

            // ---- the scene (before the UI starts, so the fleet tree has the new ships): bare Mars, a loaded Freighter and the Colony Ship over it ----
            var colony = ColonyFactory.CreateColony(faction, info.Species[0], mars, 0);
            if (!colony.TryGetDataBlob<NameDB>(out var colonyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            colonyNameDB.SetName(faction.Id, "Mars Landing");
            Entity ShipOver(string design, string name)
            {
                var shipDesign = info.ShipDesigns.Values.First(d => d.Name == design);
                shipDesign.GetOrCreateLayout(game.StartingGameData);
                if (!mars.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                return ShipFactory.CreateShip(shipDesign, faction, new Orbital.Vector3(massVolumeDB.RadiusInM + 250_000, 0, 0), mars, name);
            }
            var freighter = ShipOver("Freighter", "Freighter Ares");
            var colonyShip = ShipOver("Colony Ship", "Colony Ship Hope");
            // Into the Freight Fleet, so the fleet window lists them.
            var freightFleet = sol.GetAllEntitiesWithDataBlob<FleetDB>().First(f => f.FactionOwnerID == faction.Id && (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Freight Fleet");
            foreach (var ship in new[] { freighter, colonyShip })
                game.OrderHandler.HandleOrder(FleetOrder.AssignShip(faction.Id, freightFleet, ship));
            ComponentInstance Crate(ComponentDesign design)
            {
                CargoTransferProcessor.AddStartingCount(freighter, design, 1);
                if (!freighter.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
                return cargoStorageDB.TypeStores.Values.SelectMany(t => t.GetCargoables().Values).OfType<ComponentInstance>()
                    .Last(c => c.Design == design);
            }
            ComponentDesign Named(string name) => info.ComponentDesigns.Values.First(d => d.Name == name);
            var office = info.ComponentDesigns["default-design-local-construction"];
            var infra = info.ComponentDesigns["default-design-infrastructure-mars"];
            var officeCrate = Crate(office);
            var infraCrate = Crate(infra);
            var packed = new[] { "Prefab Spaceport", "Prefab Factory", "Prefab Auto Mine" }.Select(n => Crate(Named(n))).ToList();
            var people = new SpeciesCargo(info.Species[0]);
            CargoTransferProcessor.AddStartingCount(freighter, people, 30);
            if (!freighter.TryGetDataBlob<CargoStorageDB>(out var freighterCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            long boarded = freighterCargoStorageDB.GetUnitsStored(people, false);
            Log($"Freighter Ares: {boarded} colonists aboard; office {office.MassPerUnit} kg, infrastructure {infra.MassPerUnit} kg");
            Log($"Colony Ship bay over Mars Landing: {LocalConstructionProcessor.MountBlockedReason(colonyShip, colony, faction.Id) ?? "(in range)"}");

            _state.ActivateGameUI(activation);
            MainMenuItems.GetInstance().SetActive(false);
            yield return 60;
            if (_state.WindowManager.TryGetUniqueWindow<OfficerCommsWindow>(out var comms))
                comms.SetActive(false);
            _state.WindowManager.UniqueWindows.Remove(typeof(OfficerCommsWindow));

            // ---- a, b: the designers' Power Source dropdown ----
            ComponentDesignWindow.GetInstance().SetActive();
            yield return SettleFrames;
            ComponentDetailPreview.AutotestShow3D = false;
            foreach (var (template, tag) in new[] { ("local-construction", "a-office"), ("infrastructure", "b-infra") })
            {
                if (!ComponentDesignWindow.SelectTemplate(template))
                {
                    Log($"The {template} template is not in the Component Designer");
                    continue;
                }
                yield return SettleFrames;
                var designer = ComponentDesignDisplay.GetInstance().AutotestDesigner ?? throw new InvalidOperationException("no designer");
                var source = designer.ComponentDesignProperties["Power Source"];
                Log($"{template}: options shown {string.Join(", ", DesignerWidgetHelper.VisibleOptions(info.Data, source, null))}");
                foreach (var option in new[] { "Fold-out solar panels", "RTG" })
                {
                    source.SetValueFromDictionaryExpression(option);
                    yield return SettleFrames;
                    Log(FormattableString.Invariant($"{template} {option}: mass {designer.MassValue:0} kg; ") + string.Join(", ", designer.ComponentDesignProperties.Values
                        .Where(p => p.GuiHint == Pulsar4X.DataStructures.GuiHint.GuiTextDisplay && p.IsEnabled)
                        .Select(p => FormattableString.Invariant($"{p.Name} {p.Value:0.###}"))));
                    Shot($"cs-{tag}-{(option == "RTG" ? "rtg" : "solar")}");
                    yield return 2;
                }
                source.SetValueFromDictionaryExpression("Fold-out solar panels");
            }
            // With Fuel Cells researched the third option shows.
            info.Data.Unlock("fuel-cell");
            if (ComponentDesignWindow.SelectTemplate("local-construction"))
            {
                yield return SettleFrames;
                var designer = ComponentDesignDisplay.GetInstance().AutotestDesigner!;
                designer.ComponentDesignProperties["Power Source"].SetValueFromDictionaryExpression("Fuel cell");
                yield return SettleFrames;
                Shot("cs-a-office-fuel-cell-unlocked");
                yield return 2;
                designer.ComponentDesignProperties["Power Source"].SetValueFromDictionaryExpression("Fold-out solar panels");
            }
            ComponentDesignWindow.GetInstance().SetActive(false);

            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;

            // ---- e: the Colony Ship's Construction Bay cannot work on bare Mars, and says why ----
            var fleet = FleetWindow.GetInstance();
            fleet.ShowConstruction(colonyShip.Id);
            yield return SettleFrames;
            Shot("cs-e-bay-blocked-mars");
            yield return 2;
            fleet.SetActive(false);

            // ---- d: the transfer window over Mars: colonists as drop pod cargo ----
            var transfer = CreateTransferWindow.GetInstance();
            transfer.SetLeft(freighter.Id, activation.SystemId);
            transfer.SetRight(colony.Id);
            transfer.SetActive(true);
            yield return SettleFrames;
            transfer.AutotestSelect(true, people.ID, 30);
            yield return SettleFrames;
            Shot("cs-d-transfer-colonists-selected");
            yield return 2;
            transfer.AutotestSelect(true, officeCrate.ID, 1);
            transfer.AutotestSelect(true, infraCrate.ID, 1);
            yield return SettleFrames;
            Shot("cs-d-transfer-kit-and-colonists-selected");
            yield return 2;

            // ---- c: the self-setting-up kit: the office and the infrastructure ----
            var colonies = ColonyLayoutWindow.GetInstance();
            foreach (var crate in new[] { infraCrate, officeCrate })
            {
                transfer.SetLeft(freighter.Id, activation.SystemId); // clears the selection
                transfer.AutotestSubmit(freighter.Id, colony.Id, crate.ID, 1);
                yield return 30;
                if (crate == officeCrate)
                {
                    Shot("cs-c-transfer-office-accepted");
                    yield return 2;
                }
                if (!RunUntilLanded(game, colony, crate.Design, TimeSpan.FromHours(4)))
                    LogTransferState(freighter, colony);
            }
            transfer.SetActive(false);
            ProductionPanel.GetInstance().SetActive(false);
            colonies.Open(colony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("cs-c-office", new[] { (4.4, "parachutes"), (7.4, "touchdown"), (11.0, "landed") }))
                yield return shot;
            colonies.SetActive(false);
            ProductionPanel.GetInstance().OpenInstallations(colony.Id, activation.SystemId);
            yield return SettleFrames;
            Shot("cs-c-construction-no-workforce");
            yield return 2;

            // ---- the packed prefabs land in the crate list ----
            foreach (var crate in packed)
            {
                transfer.AutotestSubmit(freighter.Id, colony.Id, crate.ID, 1);
                yield return 2;
                if (!RunUntilLanded(game, colony, crate.Design, TimeSpan.FromHours(8)))
                    LogTransferState(freighter, colony);
            }
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var ground)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Log("Packed on Mars Landing: " + string.Join(", ", packed.Select(c => $"{c.Design.Name} {ground.GetUnitsStored(c, false)}")));
            ProductionPanel.GetInstance().SetActive(false);
            colonies.Open(colony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("cs-c-packed-auto-mine", new[] { (7.4, "touchdown"), (11.0, "landed") }))
                yield return shot;
            foreach (var crate in packed)
            {
                if (!game.OrderHandler.HandleOrder(Pulsar4X.Industry.Orders.AddToConstructionQueueOrder.CreateMount(colony, crate)))
                    Log($"Mounting {crate.Design.Name} was refused");
            }
            colonies.SetActive(false);
            ProductionPanel.GetInstance().OpenInstallations(colony.Id, activation.SystemId);
            StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            yield return SettleFrames;
            Shot("cs-c-construction-queued-no-workforce");
            yield return 2;
            colonies.SetActive(false);
            ProductionPanel.GetInstance().SetActive(false);

            // ---- d: the colonists, by drop pod ----
            transfer.SetLeft(freighter.Id, activation.SystemId);
            transfer.SetRight(colony.Id);
            transfer.SetActive(true);
            transfer.AutotestSubmit(freighter.Id, colony.Id, people.ID, 30);
            yield return 30;
            Shot("cs-d-transfer-colonists-accepted");
            yield return 2;
            transfer.SetActive(false);
            var start = game.TimePulse.GameGlobalDateTime;
            while (Workforce.PopulationOf(colony) <= 0 && game.TimePulse.GameGlobalDateTime - start < TimeSpan.FromHours(4))
                StepTo(game, game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(1));
            if (!colony.TryGetDataBlob<DropPodLandingsDB>(out var dropPodLandingsDB)) throw new KeyNotFoundException(nameof(DropPodLandingsDB));
            var landing = dropPodLandingsDB.Landings.LastOrDefault();
            Log($"Colonists on Mars Landing after {(game.TimePulse.GameGlobalDateTime - start).TotalMinutes:0} min: {Workforce.PopulationOf(colony)}; "
                + (landing == null ? "no landing record" : $"record: {landing.Units} x {landing.Name} in {landing.Pods} pods, people {landing.People}"));
            ProductionPanel.GetInstance().SetActive(false);
            colonies.Open(colony.Id, activation.SystemId);
            foreach (var shot in AnimationShots("cs-d-colonists", new[] { (2.6, "reentry"), (4.4, "parachutes"), (7.4, "touchdown"), (11.0, "landed") }))
                yield return shot;

            // ---- c: the colonists take the posts; the office assembles the prefabs ----
            if (!colony.TryGetDataBlob<LocalConstructionDB>(out var queue)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
            foreach (var day in new[] { 1, 3, 6, 10 })
            {
                StepTo(game, start + TimeSpan.FromDays(day));
                Log(FormattableString.Invariant($"Day {day}: Industry staff {Workforce.Share(colony, StaffTier.Industry):0.##}, power {LocalConstructionProcessor.PowerShare(colony):0.##}, rate {LocalConstructionProcessor.ColonyRate(colony):0.##}; ")
                    + $"queue: {string.Join("; ", queue.BuildQueue.Select(j => $"{j.Design.Name} {j.PointsAccumulated}/{j.PointCost}"))}; note: {LocalConstructionProcessor.ColonyRateNote(colony) ?? "(none)"}");
                colonies.SetActive(false);
                ProductionPanel.GetInstance().OpenInstallations(colony.Id, activation.SystemId);
                yield return SettleFrames;
                Shot($"cs-c-construction-day-{day}");
                yield return 2;
            }
            ProductionPanel.GetInstance().SetActive(false);
            colonies.Open(colony.Id, activation.SystemId);
            DropPodLandingAnimation.AutotestTime = null;
            ColonyLayoutDisplay.AutotestReplay = false;
            yield return SettleFrames;
            Shot("cs-c-layout-seeded");
            yield return 2;
            colonies.SetActive(false);
            ProductionPanel.GetInstance().SetActive(false);

            // ---- e: with the Spaceport assembled, the bay can work here ----
            Log($"Colony Ship bay over Mars Landing now: {LocalConstructionProcessor.MountBlockedReason(colonyShip, colony, faction.Id) ?? "(in range)"}");
            fleet.ShowConstruction(colonyShip.Id);
            yield return SettleFrames;
            Shot("cs-e-bay-allowed-mars");
            yield return 2;
            fleet.SetActive(false);
        }
    }
}
