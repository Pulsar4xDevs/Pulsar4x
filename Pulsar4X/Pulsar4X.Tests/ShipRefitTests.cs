using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

[TestFixture]
public class ShipRefitTests
{
    const string LineId = "yard-line";

    static readonly Game Game = InitializeGame();

    static Game InitializeGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 4, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        return game;
    }

    [SetUp]
    public void QuietSystems()
    {
        foreach (var sys in Game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
    }

    /// <summary>A yard rate that finishes a one- or two-part refit of these light test parts in a single day.</summary>
    const long OneDayRefit = 50;

    [Test]
    public void Yard_SwapsOneComponent_AndCopiesTheRefitCost()
    {
        var world = NewSystem();
        var design = Hull(world, "Light Hull", 1000);
        var colony = Colony(world, design.MassPerUnit, refitPoints: 5);
        var ship = Ship(world, colony, design);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = componentInstancesDB.AllComponents.Values.Single();
        var incoming = Part(world, "Spare", 1000);
        var spare = new ComponentInstance(incoming);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));
        long expected = ShipRefitJob.SetupCost + ShipRefitJob.PartCost(mounted.MassPerUnit) + ShipRefitJob.PartCost(spare.MassPerUnit);
        var office = MountColonyPart(colony);
        colony.RemoveDataBlob<InfrastructureDB>(); // the stand-in office would otherwise demand capacity the test yard lacks
        int ships = ShipCount(world);
        var translator = new CommandTranslator(Game);

        var queued = translator.Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, new[] { mounted.ID }, new[] { spare.ID }));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        var job = Refits(colony).Single();
        Assert.That(job.Refit!.PointCost, Is.EqualTo(expected));
        Assert.That(job.ProductionPointsCost, Is.EqualTo(expected));
        Assert.That(job.ProductionPointsCost, Is.EqualTo(24), "20 setup plus the 2-point minimum for each 1 t part");
        var blocked = translator.Translate(world.Faction, ship, new AddToConstructionQueueCommand(ship.Id, "no-such-design"));
        Assert.That(blocked.Accepted, Is.False);
        Assert.That(blocked.RejectionReason, Does.Contain("in refit"));
        var stored = translator.Translate(world.Faction, ship, new UninstallComponentCommand(ship.Id, "not-a-part"));
        Assert.That(stored.RejectionReason, Does.Not.Contain("in refit"));

        var shipView = new GameProjector(Game).ProjectEntity(ship, ship.FactionOwnerID).GetView<ShipRefitView>();
        Assert.That(shipView, Is.Not.Null);
        Assert.That(shipView!.PointCost, Is.EqualTo(expected));
        Assert.That(shipView.Removing, Does.Contain(mounted.Name));
        Assert.That(shipView.Mounting, Does.Contain(spare.Name));
        var line = YardLine(world, colony);
        Assert.That(line.RefitPointsPerDay, Is.EqualTo(5));
        var listed = line.Jobs.Single();
        Assert.That(listed.IsRefit, Is.True);
        Assert.That(listed.Refit!.ShipEntityId, Is.EqualTo(ship.Id));
        Assert.That(listed.Refit.Removing, Does.Contain(mounted.Name));
        Assert.That(listed.Refit.Mounting, Does.Contain(spare.Name));
        Assert.That(listed.ProductionPointsLeft, Is.EqualTo(expected));
        Assert.That(listed.PercentComplete, Is.EqualTo(0));
        Assert.That(listed.NumberOrdered, Is.EqualTo(1));
        Assert.That(line.RefitJobs, Is.Empty);

        // 24 points at 5 a day: four days leave 4 points to go, the fifth finishes it.
        for (int day = 0; day < 4; day++)
            new IndustryProcessor().ProcessEntity(colony, 0);
        Assert.That(Refits(colony).Single().ProductionPointsLeft, Is.EqualTo(4));
        Assert.That(ShipRefitJob.OnShip(ship, mounted.ID), Is.True, "the parts move only when the points are paid");
        new IndustryProcessor().ProcessEntity(colony, 0);

        Assert.That(Refits(colony), Is.Empty, Refits(colony).FirstOrDefault()?.Status + " " + Refits(colony).FirstOrDefault()?.WaitReason + " left " + Refits(colony).FirstOrDefault()?.ProductionPointsLeft);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.Empty);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(colonyCargoStorageDB.GetUnitsStored(mounted, false), Is.EqualTo(1));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(spare, false), Is.EqualTo(0));
        Assert.That(ShipRefitJob.OnShip(ship, spare.ID), Is.True);
        Assert.That(ShipRefitJob.OnShip(ship, mounted.ID), Is.False);
        Assert.That(ShipRefitJob.OnShip(colony, office.ID), Is.True);
        Assert.That(ShipCount(world), Is.EqualTo(ships));
        Assert.That(new GameProjector(Game).ProjectEntity(ship, ship.FactionOwnerID).GetView<ShipRefitView>(), Is.Null);
        var after = translator.Translate(world.Faction, ship, new AddToConstructionQueueCommand(ship.Id, "no-such-design"));
        Assert.That(after.RejectionReason, Does.Not.Contain("in refit"));
    }

    [Test]
    public void Office_WithOnlyInstallation_RejectsTheRefit()
    {
        var world = NewSystem();
        var design = Hull(world, "Light Hull", 1000);
        var colony = Colony(world, design.MassPerUnit, refitPoints: 0, installationPoints: 5);
        var ship = Ship(world, colony, design);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = shipComponentInstancesDB.AllComponents.Values.Single();
        var spare = new ComponentInstance(Part(world, "Spare", 1000));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));

        var refused = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, new[] { mounted.ID }, new[] { spare.ID }));

        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("refit"));
        Assert.That(Refits(colony), Is.Empty);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var colonyLocalConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(colonyLocalConstructionDB.PointsPerDay, Is.EqualTo(5));
    }

    [Test]
    public void ShipOverTheSlip_IsRejected()
    {
        var world = NewSystem();
        var design = Hull(world, "Light Hull", 1000);
        var colony = Colony(world, design.MassPerUnit - 1, refitPoints: 5);
        var ship = Ship(world, colony, design);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = componentInstancesDB.AllComponents.Values.Single();
        var spare = new ComponentInstance(Part(world, "Spare", 1000));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));
        var translator = new CommandTranslator(Game);
        var command = new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, new[] { mounted.ID }, new[] { spare.ID });

        var refused = translator.Translate(world.Faction, colony, command);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("slip"));
        Assert.That(Refits(colony), Is.Empty);
        Assert.That(YardLine(world, colony).RefitShips.Single().OverSlip, Is.True);

        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        industryAbilityDB.ProductionLines[LineId].MaxVolume = design.MassPerUnit;
        var fits = translator.Translate(world.Faction, colony, command);
        Assert.That(fits.Accepted, Is.True, fits.RejectionReason);
        Assert.That(Refits(colony), Has.Count.EqualTo(1));
    }

    [Test]
    public void ColonyInstallation_IsRejected()
    {
        var world = NewSystem();
        var design = Hull(world, "Light Hull", 1000);
        var colony = Colony(world, design.MassPerUnit, refitPoints: 5);
        var ship = Ship(world, colony, design);
        var crate = new ComponentInstance(new ComponentDesign
        {
            UniqueID = "refit-office-" + Guid.NewGuid().ToString("N"),
            Name = "Office",
            MassPerUnit = 1000,
            VolumePerUnit = 1,
            CargoTypeID = "general-storage",
            ComponentMountType = ComponentMountType.PlanetInstallation,
        });
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(crate, 1), Is.EqualTo(1));

        var refused = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, Array.Empty<int>(), new[] { crate.ID }));

        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("installation"));
        Assert.That(Refits(colony), Is.Empty);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(crate, false), Is.EqualTo(1));
    }

    [Test]
    public void Freighter_RefitToColonyShip_KeepsTheSensorAndTank()
    {
        var world = NewSystem();
        var sensorFlags = Game.StartingGameData.ComponentTemplates["passive-sensor"].MountType;
        var tankFlags = Game.StartingGameData.ComponentTemplates["fuel-tank"].MountType;
        var bayFlags = Game.StartingGameData.ComponentTemplates["ship-construction"].MountType;
        Assert.That(sensorFlags.HasFlag(ComponentMountType.PlanetInstallation), Is.True);
        Assert.That(tankFlags.HasFlag(ComponentMountType.PlanetInstallation), Is.True);

        var sensor = FlaggedPart(world, "Passive Sensor S50", sensorFlags);
        var tank = FlaggedPart(world, "Fuel Tank 1500m^3", tankFlags);
        var bay = FlaggedPart(world, "Construction Bay", bayFlags);
        world.Info.Data.Unlock("plastic");
        world.Info.Data.Unlock("plastic-armor");
        var armor = (world.Info.Data.Armor["plastic-armor"], 0f);
        var freighter = new ShipDesign(
            world.Info, "Freighter", new List<(ComponentDesign, int)> { (sensor, 1), (tank, 1) }, armor);
        freighter.Initialise(world.Info);
        freighter.ResourceCosts.Clear();
        var colonyShip = new ShipDesign(
            world.Info, "Colony Ship",
            new List<(ComponentDesign, int)> { (sensor, 1), (tank, 1), (bay, 1) }, armor);
        colonyShip.Initialise(world.Info);
        colonyShip.ResourceCosts.Clear();

        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: 5);
        var ship = Ship(world, colony, freighter);
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));

        var line = YardLine(world, colony);
        var aboard = line.RefitShips.Single();
        Assert.That(aboard.Parts.Select(part => part.DesignId), Is.EquivalentTo(new[] { sensor.UniqueID, tank.UniqueID }));
        var target = line.RefitTargets.Single(view => view.DesignId == colonyShip.UniqueID);
        var diff = RefitDesignDiff.Compute(target, aboard.Parts, line.RefitCargo);
        Assert.That(diff.RemoveInstanceIds, Is.Empty);
        Assert.That(diff.MountInstanceIds, Is.EqualTo(new[] { spare.ID }));
        Assert.That(diff.Missing, Is.Empty);

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, diff.RemoveInstanceIds, diff.MountInstanceIds, colonyShip.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
    }

    [Test]
    public void ColonyShipDiff_MountsTheBayWhenItIsInCargo()
    {
        var freighter = Game.StartingGameData.ShipDesigns["default-ship-design-freighter"];
        var colonyShip = Game.StartingGameData.ShipDesigns["default-ship-design-colony-ship"];
        static bool SizedPerDesign(string id) => id.StartsWith("default-design-crew-quarters") || id.StartsWith("default-design-reactor")
            || id.StartsWith("default-design-shuttlebay") || id.StartsWith("default-design-alcubierre") || id.StartsWith("default-design-battery");
        var onShip = new List<RefitPartView>();
        int next = 1;
        foreach (var part in freighter.Components)
        {
            // Passenger quarters are on the freighter only, and each design has its own size of crew quarters, reactor,
            // shuttlebay, warp drives and battery count (two-tier warp, 24 Dec 2026). This diff is about the construction bay, so the ship here already carries the colony ship's.
            if (part.Id == "default-design-passenger-hold" || SizedPerDesign(part.Id))
                continue;
            for (int i = 0; i < part.Amount; i++)
                onShip.Add(new RefitPartView(next++, part.Id, 1, 1) { DesignId = part.Id });
        }
        foreach (var part in colonyShip.Components.Where(part => SizedPerDesign(part.Id)))
            for (int i = 0; i < part.Amount; i++)
                onShip.Add(new RefitPartView(next++, part.Id, 1, 1) { DesignId = part.Id });
        var target = new RefitTargetView(colonyShip.UniqueID, colonyShip.Name)
        {
            Parts = colonyShip.Components
                .Select(part => new RefitTargetPartView(part.Id, part.Id, (int)part.Amount))
                .ToList(),
        };
        var bay = new RefitPartView(next, "Construction Bay", 5000, 1)
        {
            DesignId = "default-design-ship-construction",
        };

        var withCargo = RefitDesignDiff.Compute(target, onShip, new[] { bay });
        Assert.That(withCargo.RemoveInstanceIds, Is.Empty);
        Assert.That(withCargo.MountInstanceIds, Is.EqualTo(new[] { bay.ComponentId }));
        Assert.That(withCargo.Missing, Is.Empty);

        var without = RefitDesignDiff.Compute(target, onShip, Array.Empty<RefitPartView>());
        Assert.That(without.RemoveInstanceIds, Is.Empty);
        Assert.That(without.MountInstanceIds, Is.Empty);
        Assert.That(without.Missing, Has.Count.EqualTo(1));
        Assert.That(without.Missing[0].DesignId, Is.EqualTo("default-design-ship-construction"));
        Assert.That(without.Missing[0].Count, Is.EqualTo(1));
    }

    [Test]
    public void MissingBay_QueuesAComponentJobAndNotARefit()
    {
        var world = NewSystem();
        var bay = new ComponentDesign
        {
            UniqueID = "bay-" + Guid.NewGuid().ToString("N"),
            Name = "Construction Bay",
            IndustryTypeID = "component-construction",
            ComponentMountType = ComponentMountType.ShipComponent | ComponentMountType.ShipCargo,
            CargoTypeID = "general-storage",
            MassPerUnit = 5000,
            VolumePerUnit = 500,
            IndustryPointCosts = 5000,
        };
        world.Info.IndustryDesigns[bay.UniqueID] = bay;
        var colony = Colony(world, 1_000_000, refitPoints: 5);
        const string FactoryLineId = "factory-line";
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var colonyIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        colonyIndustryAbilityDB.ProductionLines[FactoryLineId] = new IndustryAbilityDB.ProductionLine
        {
            Name = "Factory",
            IndustryTypeRates = new Dictionary<string, int> { ["component-construction"] = 100 },
        };

        var onYard = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueIndustryJobCommand(
            colony.Id, LineId, bay.UniqueID, 1, false, false));
        Assert.That(onYard.Accepted, Is.False);
        Assert.That(onYard.RejectionReason, Does.Contain("Shipyards build only ships"));

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueIndustryJobCommand(
            colony.Id, FactoryLineId, bay.UniqueID, 1, false, false));

        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        Assert.That(Refits(colony), Is.Empty);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var job = industryAbilityDB.ProductionLines[FactoryLineId].Jobs.Single();
        Assert.That(job.ItemGuid, Is.EqualTo(bay.UniqueID));
        Assert.That(job.InstallOn, Is.Null);
        Assert.That(YardLine(world, colony).Constructibles.Select(item => item.DesignId), Does.Not.Contain(bay.UniqueID));
        var factoryLine = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<IndustryView>()!
            .ProductionLines.Single(line => line.Id == FactoryLineId);
        Assert.That(factoryLine.Constructibles.Select(item => item.DesignId), Does.Contain(bay.UniqueID));
    }

    [Test]
    public void AutoAddSubJobs_QueuesMissingComponentsAtAFactory_NotTheShipyard()
    {
        var world = NewSystem();
        var part = new ComponentDesign
        {
            UniqueID = "part-" + Guid.NewGuid().ToString("N"),
            Name = "Part",
            IndustryTypeID = "component-construction",
            ComponentMountType = ComponentMountType.ShipComponent,
            CargoTypeID = "general-storage",
            MassPerUnit = 100,
            VolumePerUnit = 10,
            IndustryPointCosts = 10,
        };
        world.Info.IndustryDesigns[part.UniqueID] = part;
        world.Info.Data.Unlock("plastic");
        world.Info.Data.Unlock("plastic-armor");
        var ship = new ShipDesign(
            world.Info, "Hull",
            new List<(ComponentDesign, int)> { (part, 1) },
            (world.Info.Data.Armor["plastic-armor"], 0f));
        ship.Initialise(world.Info);
        Assert.That(ship.ResourceCosts.ContainsKey(part.UniqueID), Is.True);

        var colony = Colony(world, 1_000_000, refitPoints: 5);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var lines = industryAbilityDB.ProductionLines;
        // A leftover component-construction rate on the yard must not win the sub-job.
        lines[LineId].IndustryTypeRates["component-construction"] = 1000;
        const string FactoryLineId = "factory-line";
        lines[FactoryLineId] = new IndustryAbilityDB.ProductionLine
        {
            Name = "Factory",
            IndustryTypeRates = new Dictionary<string, int> { ["component-construction"] = 10 },
        };

        var job = new IndustryJob(world.Info, ship.UniqueID);
        job.InitialiseJob(1, false);
        IndustryTools.AutoAddSubJobs(colony, job);

        Assert.That(lines[LineId].Jobs.Select(j => j.ItemGuid), Does.Not.Contain(part.UniqueID));
        Assert.That(lines[FactoryLineId].Jobs.Single().ItemGuid, Is.EqualTo(part.UniqueID));
    }

    [Test]
    public void TargetDesign_AdoptsTheDesignWhenThePartsMatch()
    {
        var world = NewSystem();
        var (freighter, colonyShip, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: OneDayRefit);
        var ship = Ship(world, colony, freighter);
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, Array.Empty<int>(), new[] { spare.ID }, colonyShip.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        Assert.That(Refits(colony).Single().Refit!.TargetDesignId, Is.EqualTo(colonyShip.UniqueID));

        new IndustryProcessor().ProcessEntity(colony, 0);

        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.UniqueID, Is.EqualTo(colonyShip.UniqueID));
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipShipInfoDB.Tanker, Is.False);
    }

    [Test]
    public void ManualRefit_KeepsTheOldDesign()
    {
        var world = NewSystem();
        var (freighter, _, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, freighter.MassPerUnit, refitPoints: OneDayRefit);
        var ship = Ship(world, colony, freighter);
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, Array.Empty<int>(), new[] { spare.ID }));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        new IndustryProcessor().ProcessEntity(colony, 0);

        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.UniqueID, Is.EqualTo(freighter.UniqueID));
        Assert.That(ShipRefitJob.OnShip(ship, spare.ID), Is.True);
    }

    [Test]
    public void TargetDesign_LeavesTheNameWhenThePartsDoNotMatch()
    {
        var world = NewSystem();
        var (freighter, colonyShip, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: OneDayRefit);
        var ship = Ship(world, colony, freighter);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var kept = componentInstancesDB.AllComponents.Values.Single();
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, new[] { kept.ID }, new[] { spare.ID }, colonyShip.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        new IndustryProcessor().ProcessEntity(colony, 0);

        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.UniqueID, Is.EqualTo(freighter.UniqueID));
        Assert.That(ShipRefitJob.OnShip(ship, spare.ID), Is.True);
        Assert.That(ShipRefitJob.OnShip(ship, kept.ID), Is.False);
    }

    /// <summary>Backlog 32: a new refit toward an obsolete design is refused; marking it current allows it again.</summary>
    [Test]
    public void TargetDesign_Obsolete_IsRefused_AndAllowedAfterMarkedCurrent()
    {
        var world = NewSystem();
        var (freighter, colonyShip, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: 5);
        var ship = Ship(world, colony, freighter);
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));
        var translator = new CommandTranslator(Game);
        var command = new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, Array.Empty<int>(), new[] { spare.ID }, colonyShip.UniqueID);

        var marked = translator.Translate(world.Faction, world.Faction,
            new SetShipDesignObsoleteCommand(world.Faction.Id, colonyShip.UniqueID));
        Assert.That(marked.Accepted, Is.True, marked.RejectionReason);
        Assert.That(YardLine(world, colony).RefitTargets.Single(t => t.DesignId == colonyShip.UniqueID).IsObsolete, Is.True);
        Assert.That(YardLine(world, colony).RefitTargets.Single(t => t.DesignId == freighter.UniqueID).IsObsolete, Is.False);

        var refused = translator.Translate(world.Faction, colony, command);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Is.EqualTo(ObsoleteDesigns.Refusal));
        Assert.That(Refits(colony), Is.Empty);

        var current = translator.Translate(world.Faction, world.Faction,
            new SetShipDesignObsoleteCommand(world.Faction.Id, colonyShip.UniqueID, Obsolete: false));
        Assert.That(current.Accepted, Is.True, current.RejectionReason);
        var queued = translator.Translate(world.Faction, colony, command);
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        Assert.That(Refits(colony).Single().Refit!.TargetDesignId, Is.EqualTo(colonyShip.UniqueID));
    }

    /// <summary>Backlog 32: a refit queued before its target went obsolete still runs and adopts the design.</summary>
    [Test]
    public void TargetDesign_MarkedObsoleteAfterQueueing_TheRefitStillFinishes()
    {
        var world = NewSystem();
        var (freighter, colonyShip, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: OneDayRefit);
        var ship = Ship(world, colony, freighter);
        var spare = new ComponentInstance(bay);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));
        var translator = new CommandTranslator(Game);

        var queued = translator.Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, Array.Empty<int>(), new[] { spare.ID }, colonyShip.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        var marked = translator.Translate(world.Faction, world.Faction,
            new SetShipDesignObsoleteCommand(world.Faction.Id, colonyShip.UniqueID));
        Assert.That(marked.Accepted, Is.True, marked.RejectionReason);

        new IndustryProcessor().ProcessEntity(colony, 0);

        Assert.That(Refits(colony), Is.Empty);
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(shipInfoDB.Design.UniqueID, Is.EqualTo(colonyShip.UniqueID));
        Assert.That(ShipRefitJob.OnShip(ship, spare.ID), Is.True);
    }

    // The basemod shipyard at its default 2000 crew: Ship Assembly Points = Crew x 0.2, Refit Points = Crew x 0.005.
    const long DefaultAssemblyPerDay = 400;
    const long DefaultRefitPerDay = 10;

    /// <summary>Swapping one 2 t part used to cost 2 points (under a day). It now pays the setup and takes days.</summary>
    [Test]
    public void RefitCost_MinorSwap_TakesDaysAtADefaultYard()
    {
        var world = NewSystem();
        var battery = Part(world, "Battery", 2_000);

        long cost = ShipRefitJob.RefitCost(
            new[] { new ComponentInstance(battery) }, new[] { new ComponentInstance(battery) });

        Assert.That(cost, Is.EqualTo(24), "20 setup, 2 off, 2 on");
        Assert.That(Days(cost, DefaultRefitPerDay), Is.EqualTo(3));
    }

    /// <summary>
    /// Replacing every part of an 80 t ship costs about half of assembling a new hull of that mass,
    /// and runs through the processor in the days the cost says.
    /// </summary>
    [Test]
    public void RefitCost_MajorRefit_IsASubstantialShareOfANewBuild_AndCompletesThroughTheProcessor()
    {
        var world = NewSystem();
        world.Info.Data.Unlock("plastic");
        world.Info.Data.Unlock("plastic-armor");
        var oldPart = Part(world, "Old Module", 8_000);
        var newPart = Part(world, "New Module", 8_000);
        var design = new ShipDesign(
            world.Info, "Hauler", new List<(ComponentDesign, int)> { (oldPart, 10) },
            (world.Info.Data.Armor["plastic-armor"], 0f));
        design.Initialise(world.Info);
        design.ResourceCosts.Clear();
        var colony = Colony(world, design.MassPerUnit * 2, refitPoints: DefaultRefitPerDay);
        var ship = Ship(world, colony, design);
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var removeIds = componentInstancesDB.AllComponents.Values.Select(part => part.ID).ToList();
        var mountIds = new List<int>();
        for (int i = 0; i < 10; i++)
        {
            var spare = new ComponentInstance(newPart);
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(cargoStorageDB.AddCargoByUnit(spare, 1), Is.EqualTo(1));
            mountIds.Add(spare.ID);
        }

        var line = YardLine(world, colony);
        long preview = line.RefitSetupCost
            + line.RefitShips.Single().Parts.Where(part => removeIds.Contains(part.ComponentId)).Sum(part => part.Cost)
            + line.RefitCargo.Where(part => mountIds.Contains(part.ComponentId)).Sum(part => part.Cost);

        var queued = new CommandTranslator(Game).Translate(world.Faction, colony, new QueueShipRefitCommand(
            colony.Id, LineId, ship.Id, removeIds, mountIds));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        long cost = Refits(colony).Single().ProductionPointsCost;
        Assert.That(cost, Is.EqualTo(20 + 20 * 5), "setup plus 8000 / 1600 for each of 20 parts");
        Assert.That(preview, Is.EqualTo(cost), "the refit pane's preview matches the queued cost");

        long refitDays = Days(cost, DefaultRefitPerDay);
        long newBuildDays = Days(design.IndustryPointCosts, DefaultAssemblyPerDay);
        Assert.That(refitDays, Is.EqualTo(12));
        Assert.That(newBuildDays, Is.EqualTo(21));
        Assert.That((double)refitDays / newBuildDays, Is.InRange(0.4, 0.8), "a full refit is a substantial share of a new hull");

        int days = 0;
        while (Refits(colony).Count > 0 && days < 100)
        {
            new IndustryProcessor().ProcessEntity(colony, 0);
            days++;
        }
        Assert.That(Refits(colony), Is.Empty, "the refit completed");
        Assert.That(days, Is.EqualTo(refitDays));
        Assert.That(mountIds.All(id => ShipRefitJob.OnShip(ship, id)), Is.True);
        Assert.That(removeIds.Any(id => ShipRefitJob.OnShip(ship, id)), Is.False);
    }

    /// <summary>A part still to be built is counted in the queued cost and in the pane's missing-part preview.</summary>
    [Test]
    public void RefitCost_CountsWantedParts_AndTheDiffCarriesTheirCost()
    {
        var world = NewSystem();
        var (freighter, colonyShip, bay) = FreighterAndColonyShip(world);
        var colony = Colony(world, Math.Max(freighter.MassPerUnit, colonyShip.MassPerUnit), refitPoints: 5);
        var ship = Ship(world, colony, freighter);

        var line = YardLine(world, colony);
        var target = line.RefitTargets.Single(view => view.DesignId == colonyShip.UniqueID);
        var diff = RefitDesignDiff.Compute(target, line.RefitShips.Single().Parts, line.RefitCargo);
        var missing = diff.Missing.Single();
        Assert.That(missing.Cost, Is.EqualTo(ShipRefitJob.PartCost(bay.MassPerUnit)));

        Assert.That(ShipRefitJob.RefitCost(
                Array.Empty<ComponentInstance>(), Array.Empty<ComponentInstance>(), new[] { bay }),
            Is.EqualTo(line.RefitSetupCost + missing.Cost * missing.Count));
    }

    static long Days(long points, long perDay) => (points + perDay - 1) / perDay;

    static (ShipDesign Freighter, ShipDesign ColonyShip, ComponentDesign Bay) FreighterAndColonyShip(World world)
    {
        world.Info.Data.Unlock("plastic");
        world.Info.Data.Unlock("plastic-armor");
        var armor = (world.Info.Data.Armor["plastic-armor"], 0f);
        var kept = Part(world, "Kept", 1000);
        var bay = Part(world, "Bay", 1000);
        var freighter = new ShipDesign(world.Info, "Freighter", new List<(ComponentDesign, int)> { (kept, 1) }, armor);
        freighter.Initialise(world.Info);
        freighter.ResourceCosts.Clear();
        var colonyShip = new ShipDesign(
            world.Info, "Colony Ship", new List<(ComponentDesign, int)> { (kept, 1), (bay, 1) }, armor);
        colonyShip.Initialise(world.Info);
        colonyShip.ResourceCosts.Clear();
        return (freighter, colonyShip, bay);
    }

    static ComponentInstance MountColonyPart(Entity colony)
    {
        var office = new ComponentInstance(new ComponentDesign
        {
            UniqueID = "refit-mounted-office-" + Guid.NewGuid().ToString("N"),
            Name = "Office",
            MassPerUnit = 1000,
            VolumePerUnit = 1,
            CargoTypeID = "general-storage",
            ComponentMountType = ComponentMountType.PlanetInstallation,
        });
        colony.AddComponent(office);
        return office;
    }

    static ComponentDesign Part(World world, string name, long mass)
        => FlaggedPart(world, name, ComponentMountType.ShipComponent, mass);

    static ComponentDesign FlaggedPart(World world, string name, ComponentMountType mount, long mass = 1000)
    {
        return new ComponentDesign
        {
            UniqueID = "refit-part-" + Guid.NewGuid().ToString("N"),
            Name = name,
            MassPerUnit = mass,
            VolumePerUnit = 1,
            CargoTypeID = "general-storage",
            ComponentMountType = mount,
        };
    }

    static ShipDesign Hull(World world, string name, long partMass)
    {
        world.Info.Data.Unlock("plastic");
        world.Info.Data.Unlock("plastic-armor");
        var part = Part(world, "Part", partMass);
        var design = new ShipDesign(
            world.Info,
            name,
            new List<(ComponentDesign, int)> { (part, 1) },
            (world.Info.Data.Armor["plastic-armor"], 0f));
        design.Initialise(world.Info);
        design.ResourceCosts.Clear();
        return design;
    }

    static Entity Ship(World world, Entity colony, ShipDesign design)
    {
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var planet = colonyInfoDB.PlanetEntity;
        var ship = ShipFactory.CreateShip(design, world.Faction, planet, "Refit Ship");
        ship.SetDataBlob(new CargoStorageDB());
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.TransferRangeDv_mps = 1e12;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.TransferRangeDv_mps = 1e12;
        return ship;
    }

    static Entity Colony(World world, double slip, long refitPoints, long installationPoints = 0)
    {
        var planet = Entity.Create();
        world.System.AddEntity(planet, new List<BaseDataBlob>
        {
            new NameDB("Body"),
            new PositionDB(0, 0, 0),
            new OrbitDB(),
            MassVolumeDB.NewFromMassAndRadius_m(6.565e24, 6_000_000), // Earth's climb to orbit: slip and pad ratings count as they are
            new SystemBodyInfoDB { LengthOfDay = TimeSpan.FromHours(24) },
        });

        var line = new IndustryAbilityDB.ProductionLine
        {
            Name = "Ship Yard",
            MaxVolume = slip,
            IndustryTypeRates = new Dictionary<string, int> { ["ship-assembly"] = 100 },
        };
        var colony = Entity.Create(world.Faction.Id);
        if (!planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        world.System.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Yard"),
            new ColonyInfoDB { PlanetEntity = planet },
            new PositionDB(new Vector3(massVolumeDB.RadiusInM, 0, 0), planet),
            new CargoStorageDB("general-storage", 1e8),
            new IndustryAbilityDB(LineId, line),
            new ComponentInstancesDB(),
            new LocalConstructionDB { RefitPointsPerDay = refitPoints, PointsPerDay = installationPoints },
        });
        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        nameDB.SetName(world.Faction.Id, "Yard");
        return colony;
    }

    static List<IndustryJob> Refits(Entity colony)
        => ShipRefitJob.JobsOf(colony).Select(found => found.Job).ToList();

    static ProductionLineView YardLine(World world, Entity colony)
        => new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<IndustryView>()!
            .ProductionLines.Single(line => line.Id == LineId);

    static int ShipCount(World world)
        => world.System.GetAllEntitiesWithDataBlob<ShipInfoDB>().Count;

    static World NewSystem()
    {
        var faction = FactionFactory.CreateFaction(Game, "Refit-" + Guid.NewGuid().ToString("N"));
        var system = new StarSystem();
        system.Initialize(Game, "Refit-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return new World { System = system, Faction = faction, Info = factionInfoDB };
    }

    sealed class World
    {
        public StarSystem System = null!;
        public Entity Faction = null!;
        public FactionInfoDB Info = null!;
    }
}
