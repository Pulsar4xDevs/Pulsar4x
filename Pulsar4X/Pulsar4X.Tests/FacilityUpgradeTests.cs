using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Upgrading an installed facility to another design of the same template, through the colony's
/// installation queue. The old facility keeps its line working until the job finishes.
/// </summary>
[TestFixture]
public class FacilityUpgradeTests
{
    static readonly Game Game = InitializeGame();
    const string Rate = "component-construction";

    static Game InitializeGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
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

    [Test]
    public void UpgradeTarget_ListsOnlyTheStatsThatDiffer()
    {
        var world = NewSystem();
        world.Info.Data.Unlock("iron");
        var colony = Colony(world, pointsPerDay: 10);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        var same = Facility(world, "Factory Mk1 copy", "test-factory", rate: 10, siteOnly: true);
        better.MassPerUnit = 6_000_000;
        current.ResourceCosts["iron"] = 50;
        better.ResourceCosts["iron"] = 40;
        same.ResourceCosts["iron"] = 50;
        current.DisplayProperties["Heat"] = 2;
        better.DisplayProperties["Heat"] = 3;
        same.DisplayProperties["Heat"] = 2;
        string lineId = Install(colony, current);

        var targets = Line(colony, lineId).UpgradeTargets;
        var changes = targets.Single(t => t.DesignId == better.UniqueID).Changes;
        Assert.That(changes.Select(c => (c.Name, c.Old, c.New, c.BetterDirection)), Is.EquivalentTo(new[]
        {
            ("Mass", 5_000_000d, 6_000_000d, -1),
            (world.Info.Data.GetName(Rate) + " rate", 10d, 30d, 1),
            (world.Info.Data.GetName("iron"), 50d, 40d, -1),
            ("Heat", 2d, 3d, 0),
        }));
        Assert.That(targets.Single(t => t.DesignId == same.UniqueID).Changes, Is.Empty);
    }

    [Test]
    public void Eligibility_ListsOnlyOtherDesignsOfTheSameTemplate()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 10);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        var other = Facility(world, "Refinery", "test-refinery", rate: 30, siteOnly: true);
        var retired = Facility(world, "Factory Mk0", "test-factory", rate: 5, siteOnly: true);
        retired.IsValid = false;
        string lineId = Install(colony, current);

        var line = Line(colony, lineId);
        Assert.That(line.FacilityDesignName, Is.EqualTo("Factory Mk1"));
        Assert.That(line.UpgradeTargets.Select(t => t.DesignId), Is.EqualTo(new[] { better.UniqueID }));
        Assert.That(line.UpgradeTargets.Select(t => t.DesignId), Does.Not.Contain(current.UniqueID));
        Assert.That(line.UpgradeTargets.Select(t => t.DesignId), Does.Not.Contain(other.UniqueID));
        Assert.That(line.UpgradeReason, Is.Empty);
        Assert.That(line.UpgradeInProgress, Is.False);
        Assert.That(line.UpgradeTargets.Single().Kind, Is.EqualTo("Assemble"));
        Assert.That(line.UpgradeTargets.Single().PointCost, Is.EqualTo(better.IndustryPointCosts));

        var lonely = Colony(world, pointsPerDay: 10);
        string refineryLine = Install(lonely, other);
        var none = Line(lonely, refineryLine);
        Assert.That(none.UpgradeTargets, Is.Empty);
        Assert.That(none.UpgradeReason, Is.EqualTo(FacilityUpgrade.NoOtherDesign));

        Assert.That(FacilityUpgrade.Candidates(world.Info, current), Is.EqualTo(new[] { better }));
    }

    [Test]
    public void AssembleUpgrade_SpendsTheNewRecipe_KeepsTheLineWorking_ThenSwapsAndMovesJobs()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 10);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true, maxVolume: 100);
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true, maxVolume: 500);
        better.IndustryPointCosts = 20;
        better.ResourceCosts = new Dictionary<string, long> { ["iron"] = 4 };
        // Massless facilities need no infrastructure, so the line runs at its full rate.
        current.MassPerUnit = 0;
        better.MassPerUnit = 0;
        string lineId = Install(colony, current);
        var iron = StockIron(world, colony, 1000);
        var widgetJob = QueueWidget(world, colony, lineId);

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = construction.BuildQueue.Single();
        Assert.That(job.Kind, Is.EqualTo("Upgrade (Assemble)"));
        Assert.That(job.UpgradeLineId, Is.EqualTo(lineId));
        Assert.That(job.PointCost, Is.EqualTo(20));
        Assert.That(job.ResourcesRemaining["iron"], Is.EqualTo(4));

        var inProgress = Line(colony, lineId);
        Assert.That(inProgress.UpgradeInProgress, Is.True);
        Assert.That(inProgress.UpgradeReason, Is.EqualTo(FacilityUpgrade.InProgress));
        var twice = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(twice.Accepted, Is.False);
        Assert.That(twice.RejectionReason, Is.EqualTo(FacilityUpgrade.InProgress));
        Assert.That(construction.BuildQueue.Count, Is.EqualTo(1));

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long ironBefore = storage.GetUnitsStored(iron, false);
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(job.PointsAccumulated, Is.EqualTo(10));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(ironBefore - 2));
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { current.UniqueID }));

        // The old line keeps its rate and its job while the upgrade is under way.
        long pointsLeft = widgetJob.ProductionPointsLeft;
        new IndustryProcessor().ProcessEntity(colony, 0);
        long oldDay = pointsLeft - widgetJob.ProductionPointsLeft;
        Assert.That(oldDay, Is.GreaterThanOrEqualTo(10).And.LessThan(30));
        pointsLeft = widgetJob.ProductionPointsLeft;

        // The widget line draws iron too. Count the upgrade's second half from here.
        long ironMidway = storage.GetUnitsStored(iron, false);
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(construction.BuildQueue, Is.Empty);
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(ironMidway - 2));
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { better.UniqueID }));

        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var newId = componentInstancesDB.AllComponents.Values.Single().UniqueID;
        Assert.That(industry.ProductionLines.Keys, Is.EqualTo(new[] { newId }));
        var line = industry.ProductionLines[newId];
        Assert.That(line.Name, Is.EqualTo("Factory Mk2"));
        Assert.That(line.IndustryTypeRates[Rate], Is.EqualTo(30));
        Assert.That(line.MaxVolume, Is.EqualTo(500));
        Assert.That(line.Jobs.Single(), Is.SameAs(widgetJob));
        Assert.That(widgetJob.ProductionPointsLeft, Is.EqualTo(pointsLeft));

        new IndustryProcessor().ProcessEntity(colony, 0);
        Assert.That(pointsLeft - widgetJob.ProductionPointsLeft, Is.GreaterThanOrEqualTo(30));
    }

    [Test]
    public void MountUpgrade_CostsByMass_ReturnsTheOldCrate_AndMovesJobs()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: false);
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: false);
        better.MassPerUnit = 3_000_000;
        current.ResourceCosts = new Dictionary<string, long> { ["iron"] = 10 };
        var oldCrate = new ComponentInstance(current);
        colony.AddComponent(oldCrate);
        string lineId = oldCrate.UniqueID;
        var newCrate = new ComponentInstance(better);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.AddCargoByUnit(newCrate, 1), Is.EqualTo(1));
        var iron = StockIron(world, colony, 1000);
        var widgetJob = QueueWidget(world, colony, lineId);

        var target = Line(colony, lineId).UpgradeTargets.Single();
        Assert.That(target.Kind, Is.EqualTo("Mount"));
        Assert.That(target.PointCost, Is.EqualTo(30));
        Assert.That(target.Reason, Is.Empty);

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = localConstructionDB.BuildQueue.Single();
        Assert.That(job.Kind, Is.EqualTo("Upgrade (Mount)"));
        Assert.That(job.Instance, Is.SameAs(newCrate));
        Assert.That(job.PointCost, Is.EqualTo(LocalConstructionJob.MountCost(better.MassPerUnit)));
        Assert.That(job.ResourcesRemaining, Is.Empty);

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var colonyLocalConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(colonyLocalConstructionDB.BuildQueue, Is.Empty);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = colonyComponentInstancesDB.AllComponents.Values.Single();
        Assert.That(mounted, Is.SameAs(newCrate));
        Assert.That(StoredInstances(colony), Is.EqualTo(new[] { oldCrate }));
        // The crate comes back whole, so its recipe is not refunded as well.
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(1000));
        Assert.That(FacilityUpgrade.SiteRefund(world.Info, current), Is.Empty);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industry.ProductionLines.Keys, Is.EqualTo(new[] { newCrate.UniqueID }));
        Assert.That(industry.ProductionLines[newCrate.UniqueID].Name, Is.EqualTo("Factory Mk2"));
        Assert.That(industry.ProductionLines[newCrate.UniqueID].IndustryTypeRates[Rate], Is.EqualTo(30));
        Assert.That(industry.ProductionLines[newCrate.UniqueID].Jobs.Single(), Is.SameAs(widgetJob));
    }

    [Test]
    public void InvalidCommands_AreRejected_AndDoNotSwap()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        var other = Facility(world, "Refinery", "test-refinery", rate: 30, siteOnly: true);
        var crateOnly = Facility(world, "Factory Crate", "test-factory", rate: 30, siteOnly: false);
        string lineId = Install(colony, current);

        var cases = new (GameCommand Command, string Reason)[]
        {
            (new UpgradeFacilityCommand(colony.Id, lineId, other.UniqueID), FacilityUpgrade.NotSameType),
            (new UpgradeFacilityCommand(colony.Id, lineId, current.UniqueID), FacilityUpgrade.SameDesign),
            (new UpgradeFacilityCommand(colony.Id, lineId, crateOnly.UniqueID), FacilityUpgrade.NoCrate),
            (new UpgradeFacilityCommand(colony.Id, "no-such-line", crateOnly.UniqueID), FacilityUpgrade.NoFacility),
        };
        foreach (var (command, reason) in cases)
        {
            var result = Translate(world, colony, command);
            Assert.That(result.Accepted, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(reason));
        }
        Assert.That(Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, "missing-design")).Accepted, Is.False);

        var noPoints = Colony(world, pointsPerDay: 0);
        string idleLine = Install(noPoints, current);
        var refused = Translate(world, noPoints, new UpgradeFacilityCommand(noPoints.Id, idleLine, crateOnly.UniqueID));
        Assert.That(refused.Accepted, Is.False);

        Assert.That(Line(colony, lineId).UpgradeTargets.Single().Reason, Is.EqualTo(FacilityUpgrade.NoCrate));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.Empty);
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { current.UniqueID }));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industryAbilityDB.ProductionLines.Keys, Is.EqualTo(new[] { lineId }));
    }

    [Test]
    public void FinishedUpgrade_ThatCannotReturnTheOldCrate_WaitsWithTheOldFacility()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100, cargoVolume: 10);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: false);
        current.VolumePerUnit = 50;
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: false);
        var oldCrate = new ComponentInstance(current);
        colony.AddComponent(oldCrate);
        string lineId = oldCrate.UniqueID;
        var newCrate = new ComponentInstance(better);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.AddCargoByUnit(newCrate, 1), Is.EqualTo(1));
        var widgetJob = QueueWidget(world, colony, lineId);

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        var job = construction.BuildQueue.Single();
        Assert.That(job.IsComplete, Is.True);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.AllComponents.Values.Single(), Is.SameAs(oldCrate));
        Assert.That(StoredInstances(colony), Is.EqualTo(new[] { newCrate }));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industry.ProductionLines.Keys, Is.EqualTo(new[] { lineId }));
        Assert.That(industry.ProductionLines[lineId].Jobs.Single(), Is.SameAs(widgetJob));

        storage.TypeStores["general-storage"].MaxVolume = 1000;
        storage.TypeStores["general-storage"].FreeVolume += 990;
        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(construction.BuildQueue, Is.Empty);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB2.AllComponents.Values.Single(), Is.SameAs(newCrate));
        Assert.That(StoredInstances(colony), Is.EqualTo(new[] { oldCrate }));
        Assert.That(industry.ProductionLines[newCrate.UniqueID].Jobs.Single(), Is.SameAs(widgetJob));
    }

    [Test]
    public void SiteOnlyUpgrade_ReturnsHalfTheOldRecipe_RoundedDown()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        current.ResourceCosts = new Dictionary<string, long> { ["iron"] = 7, ["copper"] = 4, ["aluminium"] = 1 };
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        string lineId = Install(colony, current);
        world.Info.Data.Unlock("iron");
        world.Info.Data.Unlock("copper");
        var iron = world.Info.Data.CargoGoods.GetAny("iron")!;
        var copper = world.Info.Data.CargoGoods.GetAny("copper")!;
        var widgetJob = QueueWidget(world, colony, lineId);

        var refund = FacilityUpgrade.SiteRefund(world.Info, current).ToDictionary(r => r.Item.UniqueID, r => r.Units);
        Assert.That(refund, Is.EqualTo(new Dictionary<string, long> { ["iron"] = 3, ["copper"] = 2 }));

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        long pointsBefore = construction.PointsPerDay;

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(construction.BuildQueue, Is.Empty);
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { better.UniqueID }));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(3));
        Assert.That(storage.GetUnitsStored(copper, false), Is.EqualTo(2));
        Assert.That(StoredInstances(colony), Is.Empty);
        Assert.That(construction.PointsPerDay, Is.EqualTo(pointsBefore));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var newId = componentInstancesDB.AllComponents.Values.Single().UniqueID;
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var colonyIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(colonyIndustryAbilityDB.ProductionLines[newId].Jobs.Single(), Is.SameAs(widgetJob));
    }

    [Test]
    public void SiteRefund_ThatDoesNotFit_WaitsWithTheOldFacility_ThenSwapsWhenThereIsRoom()
    {
        var world = NewSystem();
        world.Info.Data.Unlock("iron");
        var iron = world.Info.Data.CargoGoods.GetAny("iron")!;
        var colony = Colony(world, pointsPerDay: 100, cargoVolume: iron.VolumePerUnit * 500);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        current.ResourceCosts = new Dictionary<string, long> { ["iron"] = 2001 };
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        string lineId = Install(colony, current);
        var widgetJob = QueueWidget(world, colony, lineId);

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(construction.BuildQueue.Single().IsComplete, Is.True);
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { current.UniqueID }));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industry.ProductionLines.Keys, Is.EqualTo(new[] { lineId }));
        Assert.That(industry.ProductionLines[lineId].Jobs.Single(), Is.SameAs(widgetJob));

        var store = storage.TypeStores[iron.CargoTypeID];
        double extra = iron.VolumePerUnit * 1000;
        store.MaxVolume += extra;
        store.FreeVolume += extra;
        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(construction.BuildQueue, Is.Empty);
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { better.UniqueID }));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(1000));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var newId = componentInstancesDB.AllComponents.Values.Single().UniqueID;
        Assert.That(industry.ProductionLines[newId].Jobs.Single(), Is.SameAs(widgetJob));
    }

    [Test]
    public void SiteRefund_ThatFailsPartWay_IsRolledBack()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        // A recipe part with no volume passes the room check but the warehouse refuses it.
        var weightless = new ComponentDesign
        {
            UniqueID = "test-weightless-" + Guid.NewGuid().ToString("N"),
            Name = "Weightless Part",
            CargoTypeID = "general-storage",
            MassPerUnit = 1,
            VolumePerUnit = 0,
            ComponentMountType = ComponentMountType.ShipCargo,
        };
        world.Info.InternalComponentDesigns[weightless.UniqueID] = weightless;
        world.Info.IndustryDesigns[weightless.UniqueID] = weightless;
        world.Info.Data.Unlock("iron");
        var iron = world.Info.Data.CargoGoods.GetAny("iron")!;
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        current.ResourceCosts = new Dictionary<string, long> { ["iron"] = 8, [weightless.UniqueID] = 2 };
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        string lineId = Install(colony, current);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var oldInstance = componentInstancesDB.AllComponents[lineId];
        var widgetJob = QueueWidget(world, colony, lineId);

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(construction.BuildQueue.Single().IsComplete, Is.True);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB2.AllComponents.Values.Single(), Is.SameAs(oldInstance));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(0));
        Assert.That(storage.GetUnitsStored(weightless, false), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(industry.ProductionLines.Keys, Is.EqualTo(new[] { lineId }));
        Assert.That(industry.ProductionLines[lineId].Name, Is.EqualTo("Factory Mk1"));
        Assert.That(industry.ProductionLines[lineId].Jobs.Single(), Is.SameAs(widgetJob));
    }

    /// <summary>Backlog 32: an upgrade to an obsolete design is flagged and refused; one queued before the
    /// design went obsolete still finishes.</summary>
    [Test]
    public void ObsoleteTarget_IsFlaggedAndRefused_AQueuedUpgradeStillFinishes()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 1000);
        var current = Facility(world, "Factory Mk1", "test-factory", rate: 10, siteOnly: true);
        var better = Facility(world, "Factory Mk2", "test-factory", rate: 30, siteOnly: true);
        current.MassPerUnit = 0;
        better.MassPerUnit = 0;
        current.ResourceCosts = new Dictionary<string, long> { ["iron"] = 4 };
        better.ResourceCosts = new Dictionary<string, long> { ["iron"] = 4 };
        string lineId = Install(colony, current);
        StockIron(world, colony, 1000);
        var command = new UpgradeFacilityCommand(colony.Id, lineId, better.UniqueID);

        better.IsObsolete = true;
        var target = Line(colony, lineId).UpgradeTargets.Single();
        Assert.That(target.IsObsolete, Is.True);
        Assert.That(target.Reason, Is.EqualTo(ObsoleteDesigns.Refusal));
        var refused = Translate(world, colony, command);
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Is.EqualTo(ObsoleteDesigns.Refusal));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.Empty);

        better.IsObsolete = false;
        Assert.That(Line(colony, lineId).UpgradeTargets.Single().IsObsolete, Is.False);
        var queued = Translate(world, colony, command);
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        better.IsObsolete = true;
        new LocalConstructionProcessor().ProcessEntity(colony, 0);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.Empty);
        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { better.UniqueID }));
    }

    [Test]
    public void AnUpgrade_KeepsItsPlotOnTheSavedLayout_AndOneThatDoesNotFitIsRefusedBeforeQueueing()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        var current = Facility(world, "Yard Mk1", "shipyard", rate: 10, siteOnly: false);
        var better = Facility(world, "Yard Mk2", "shipyard", rate: 30, siteOnly: false);
        var huge = Facility(world, "Yard Huge", "shipyard", rate: 50, siteOnly: false);
        huge.VolumePerUnit = 1e9;
        var oldCrate = new ComponentInstance(current);
        colony.AddComponent(oldCrate);
        var layout = new Pulsar4X.Colonies.Layout.ColonyLayoutDB(Pulsar4X.Colonies.Layout.ColonyTerrain.Flat());
        Assert.That(Pulsar4X.Colonies.Layout.ColonyComplexes.ReserveAtFounding(layout, Game.StartingGameData), Is.Null);
        var footprint = Pulsar4X.Colonies.Layout.FacilityFootprints.Of(current, Game.StartingGameData);
        var plot = Pulsar4X.Colonies.Layout.ColonyComplexes.Claim(layout, Game.StartingGameData, oldCrate.UniqueID, current.UniqueID, "shipyard", "shipyard", footprint, true, out _)!;
        colony.SetDataBlob(layout);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        // The huge design's refusal comes from its plot, before any crate is looked for.
        var newCrate = new ComponentInstance(better);
        Assert.That(storage.AddCargoByUnit(newCrate, 1), Is.EqualTo(1));

        var refused = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, oldCrate.UniqueID, huge.UniqueID));
        Assert.That(refused.Accepted, Is.False);
        Assert.That(refused.RejectionReason, Does.Contain("another complex"));

        var queued = Translate(world, colony, new UpgradeFacilityCommand(colony.Id, oldCrate.UniqueID, better.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);
        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(MountedDesigns(colony), Is.EqualTo(new[] { better.UniqueID }));
        Assert.That(plot.InstallationId, Is.EqualTo(newCrate.UniqueID), "the same plot, keyed to the new instance");
        Assert.That(plot.DesignId, Is.EqualTo(better.UniqueID));
        Assert.That(layout.Plots.Any(p => p.InstallationId == oldCrate.UniqueID), Is.False);
    }

    [Test]
    public void ALiveColony_GetsItsLayoutWithTheFoundingComplexFirst_AndAPlotForEveryCopy_ThatNeverMoves()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100);
        // A shipyard installed before any spaceport still goes in the founding complex's yard envelope.
        var yard = Facility(world, "Yard Mk1", "shipyard", rate: 10, siteOnly: false);
        var works = Facility(world, "Works Mk1", "works", rate: 10, siteOnly: false);
        string yardId = Install(colony, yard);
        var ids = Enumerable.Range(0, 38).Select(_ => Install(colony, works)).ToList();
        // Founding attaches it pending (nothing generated yet); a hand-built colony has none until asked for.
        Assert.That(colony.TryGetDataBlob<Pulsar4X.Colonies.Layout.ColonyLayoutDB>(out var pending) ? pending.Pending : true, Is.True, "nothing is made until asked for");

        var layout = Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(colony)!;
        Assert.That(layout, Is.Not.Null);
        Assert.That(layout.Complexes.Single(c => c.Founding).DefinitionId, Is.EqualTo("spaceport-complex"));
        var yardPlot = layout.Plots.Single(p => p.InstallationId == yardId);
        Assert.That(yardPlot.ComplexId, Is.Not.Null);
        foreach (var id in ids)
            Assert.That(layout.Plots.Count(p => p.InstallationId == id), Is.EqualTo(1), "every copy has its own plot, past the old 36-cell lot");
        var lots = layout.Plots.Where(p => p.ComplexId == null).ToList();
        Assert.That(lots, Has.Count.EqualTo(38));
        foreach (var lot in lots)
        {
            var corners = lot.Envelope.Corners();
            foreach (var complex in layout.Complexes)
                Assert.That(Pulsar4X.Colonies.Layout.ColonyGeometry.PolygonsOverlap(corners, complex.ReservedBoundary), Is.False, "no lot on reserved ground");
            foreach (var zone in layout.ClearanceZones)
                Assert.That(Pulsar4X.Colonies.Layout.ColonyGeometry.PolygonsOverlap(corners, zone.Polygon), Is.False, "no lot in an approach zone");
            foreach (var other in layout.Plots.Where(p => p != lot))
                Assert.That(lot.Envelope.Overlaps(other.Envelope), Is.False, "no lot on another plot");
        }
        var before = layout.Plots.Where(p => p.InstallationId != null).ToDictionary(p => p.Id, p => p.Envelope);
        var roads = layout.Roads.ToDictionary(r => r.Id, r => r.Points.ToList());

        // Install and remove through the colony: the layout follows, and nothing placed moves.
        string more = Install(colony, works);
        Assert.That(layout.Plots.Count(p => p.InstallationId == more), Is.EqualTo(1));
        var removed = colony.GetDataBlob<ComponentInstancesDB>().AllComponents[ids[5]];
        colony.RemoveComponent(removed);
        Assert.That(layout.Plots.Any(p => p.InstallationId == ids[5]), Is.False);
        foreach (var (id, envelope) in before)
            Assert.That(layout.Plots.Single(p => p.Id == id).Envelope, Is.EqualTo(envelope), id);
        foreach (var (id, points) in roads)
            Assert.That(layout.Roads.Single(r => r.Id == id).Points, Is.EqualTo(points), id);
        Assert.That(Pulsar4X.Colonies.Layout.ColonyLayouts.Ensure(colony), Is.SameAs(layout));

        // The owner's view reads the saved layout, turned plots and road polylines included, and opening it changes nothing.
        int revision = layout.LayoutRevision;
        var view = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<ColonyLayoutView>()!;
        Assert.That(view.Saved, Is.Not.Null);
        Assert.That(view.Saved!.Revision, Is.EqualTo(revision));
        Assert.That(view.Saved.Plots.Count(p => p.InstallationId != null), Is.EqualTo(layout.Plots.Count(p => p.InstallationId != null)));
        Assert.That(view.Saved.Outlines.Any(o => o.Kind == "Complex"), "the founding complex's reserved outline");
        Assert.That(view.Saved.Roads.Sum(r => r.Points.Count), Is.EqualTo(layout.Roads.Sum(r => r.Points.Count)));
        Assert.That(layout.LayoutRevision, Is.EqualTo(revision), "a view does not change the saved layout");
        string more2 = Install(colony, works);
        var again = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<ColonyLayoutView>()!;
        Assert.That(again.Saved!.Plots.Any(p => p.InstallationId == more2), "the cache follows the layout revision");
    }

    static CommandResult Translate(World world, Entity colony, GameCommand command)
        => new CommandTranslator(Game).Translate(world.Faction, colony, command);

    static ProductionLineView Line(Entity colony, string lineId)
    {
        var view = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<IndustryView>();
        return view!.ProductionLines.Single(l => l.Id == lineId);
    }

    static string Install(Entity colony, ComponentDesign design)
    {
        var instance = new ComponentInstance(design);
        colony.AddComponent(instance);
        return instance.UniqueID;
    }

    static string[] MountedDesigns(Entity colony)
        => (colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Values.Select(c => c.Design.UniqueID).ToArray();

    static List<ComponentInstance> StoredInstances(Entity colony)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var store = cargoStorageDB.TypeStores["general-storage"];
        return store.GetCargoables().Values.OfType<ComponentInstance>().ToList();
    }

    static ICargoable StockIron(World world, Entity colony, long units)
    {
        world.Info.Data.Unlock("iron");
        var iron = world.Info.Data.CargoGoods.GetAny("iron")!;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(colonyCargoStorageDB.AddCargoByUnit(iron, units), Is.EqualTo(units));
        return iron;
    }

    /// <summary>A part the line builds slowly, so a job is still open across the swap.</summary>
    static IndustryJob QueueWidget(World world, Entity colony, string lineId)
    {
        var widget = new ComponentDesign
        {
            UniqueID = "test-widget-" + Guid.NewGuid().ToString("N"),
            Name = "Widget",
            CargoTypeID = "general-storage",
            MassPerUnit = 1,
            VolumePerUnit = 0.001,
            IndustryTypeID = Rate,
            IndustryPointCosts = 1000,
            ComponentMountType = ComponentMountType.ShipCargo,
            ResourceCosts = new Dictionary<string, long> { ["iron"] = 1 },
        };
        world.Info.InternalComponentDesigns[widget.UniqueID] = widget;
        world.Info.IndustryDesigns[widget.UniqueID] = widget;
        var job = new IndustryJob(world.Info, widget.UniqueID);
        job.InitialiseJob(1, false);
        IndustryTools.AddJob(colony, lineId, job);
        return job;
    }

    static ComponentDesign Facility(World world, string name, string template, int rate, bool siteOnly, double maxVolume = double.PositiveInfinity)
    {
        var mount = siteOnly
            ? ComponentMountType.PlanetInstallation
            : ComponentMountType.PlanetInstallation | ComponentMountType.ShipCargo;
        var design = new ComponentDesign
        {
            UniqueID = template + "-" + Guid.NewGuid().ToString("N"),
            Name = name,
            TemplateID = template,
            CargoTypeID = "general-storage",
            MassPerUnit = 5_000_000,
            VolumePerUnit = 1,
            IndustryPointCosts = 100,
            ComponentMountType = mount,
        };
        design.AttributesByType[typeof(IndustryAtb)] =
            new IndustryAtb(new Dictionary<string, double> { [Rate] = rate }, maxVolume);
        world.Info.InternalComponentDesigns[design.UniqueID] = design;
        world.Info.IndustryDesigns[design.UniqueID] = design;
        return design;
    }

    static World NewSystem()
    {
        var faction = FactionFactory.CreateFaction(Game, "FacilityUpgrade-" + Guid.NewGuid().ToString("N"));
        var system = new StarSystem();
        system.Initialize(Game, "FacilityUpgrade-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return new World { System = system, Faction = faction, Info = factionInfoDB };
    }

    static Entity Colony(World world, long pointsPerDay, double cargoVolume = 100000)
    {
        var planet = Entity.Create();
        world.System.AddEntity(planet, new List<BaseDataBlob>
        {
            new NameDB("Body"),
            new PositionDB(),
            MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
        });

        var colony = Entity.Create(world.Faction.Id);
        world.System.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Colony"),
            new ColonyInfoDB { PlanetEntity = planet },
            new CargoStorageDB("general-storage", cargoVolume),
            new ComponentInstancesDB(),
            new LocalConstructionDB { PointsPerDay = pointsPerDay },
        });
        return colony;
    }

    sealed class World
    {
        public StarSystem System = null!;
        public Entity Faction = null!;
        public FactionInfoDB Info = null!;
    }
}
