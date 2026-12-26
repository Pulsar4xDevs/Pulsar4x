using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GameEngine.Engine.Orders;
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

[TestFixture]
public class ColonyConstructionTests
{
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

    [Test]
    public void MountingAStoredFactory_RemovesThatInstance_AndCostsByMass()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 50);
        var design = FactoryDesign();
        design.IndustryPointCosts = 100_000;
        world.Info.InternalComponentDesigns[design.UniqueID] = design;
        var crate = new ComponentInstance(design);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.AddCargoByUnit(crate, 1), Is.EqualTo(1));

        var queued = new CommandTranslator(Game).Translate(
            world.Faction, colony, new InstallComponentCommand(colony.Id, crate.ID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = localConstructionDB.BuildQueue.Peek();
        Assert.That(job.Kind, Is.EqualTo("Mount"));
        Assert.That(job.Instance, Is.SameAs(crate));
        Assert.That(job.PointCost, Is.EqualTo(50));
        Assert.That(job.PointCost, Is.Not.EqualTo(design.IndustryPointCosts));
        Assert.That(job.ResourcesRemaining, Is.Empty);
        Assert.That(MountedCount(colony), Is.EqualTo(0));
        Assert.That(StoredInstances(colony).Single(), Is.SameAs(crate));

        design.IndustryPointCosts = 1_000_000;
        design.MassPerUnit = 1;
        Assert.That(job.PointCost, Is.EqualTo(50));

        var again = new CommandTranslator(Game).Translate(
            world.Faction, colony, new InstallComponentCommand(colony.Id, crate.ID));
        Assert.That(again.Accepted, Is.False);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var colonyLocalConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(colonyLocalConstructionDB.BuildQueue.Count, Is.EqualTo(1));

        var view = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<ConstructionView>();
        Assert.That(view!.BuildQueue.Single().Kind, Is.EqualTo("Mount"));
        Assert.That(view.BuildQueue.Single().PointCost, Is.EqualTo(50));

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.Empty);
        Assert.That(StoredInstances(colony), Is.Empty);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = componentInstancesDB.AllComponents.Values.Single();
        Assert.That(mounted, Is.SameAs(crate));
    }

    [Test]
    public void Mount_DoesNotFinishOnTheFirstDay_WhenTheCostExceedsTheDaysPoints()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 5);
        var design = FactoryDesign();
        world.Info.InternalComponentDesigns[design.UniqueID] = design;
        var crate = new ComponentInstance(design);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        colonyCargoStorageDB.AddCargoByUnit(crate, 1);

        var queued = new CommandTranslator(Game).Translate(
            world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID, crate.ID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = localConstructionDB.BuildQueue.Single();
        Assert.That(job.Instance, Is.SameAs(crate));
        Assert.That(job.PointsAccumulated, Is.EqualTo(5));
        Assert.That(job.IsComplete, Is.False);
        Assert.That(MountedCount(colony), Is.EqualTo(0));
        Assert.That(StoredInstances(colony).Single(), Is.SameAs(crate));
    }

    [Test]
    public void AssemblingAMine_SpendsTheRecipe_AndCostsIndustryPoints()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 20);
        var mine = MineDesign();
        world.Info.InternalComponentDesigns[mine.UniqueID] = mine;
        world.Info.IndustryDesigns[mine.UniqueID] = mine;
        var (iron, copper) = Stock(world, colony, ironUnits: 4, copperUnits: 2);

        var queued = new CommandTranslator(Game).Translate(
            world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, mine.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = localConstructionDB.BuildQueue.Peek();
        Assert.That(job.Kind, Is.EqualTo("Assemble"));
        Assert.That(job.Instance, Is.Null);
        Assert.That(job.PointCost, Is.EqualTo(mine.IndustryPointCosts));
        Assert.That(job.PointCost, Is.EqualTo(20));
        Assert.That(job.ResourcesRemaining["iron"], Is.EqualTo(4));
        Assert.That(job.ResourcesRemaining["copper"], Is.EqualTo(2));

        mine.IndustryPointCosts = 999;
        mine.ResourceCosts["iron"] = 40;
        Assert.That(job.PointCost, Is.EqualTo(20));
        Assert.That(job.ResourcesRemaining["iron"], Is.EqualTo(4));

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(0));
        Assert.That(storage.GetUnitsStored(copper, false), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.Empty);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var mounted = colonyComponentInstancesDB.AllComponents.Values.Single();
        Assert.That(mounted.Design, Is.SameAs(mine));
    }

    [Test]
    public void Assemble_ShortOneInput_LeavesStockUnchanged()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 20);
        var mine = MineDesign();
        world.Info.InternalComponentDesigns[mine.UniqueID] = mine;
        world.Info.IndustryDesigns[mine.UniqueID] = mine;
        var (iron, copper) = Stock(world, colony, ironUnits: 3, copperUnits: 2);

        var queued = new CommandTranslator(Game).Translate(
            world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, mine.UniqueID));
        Assert.That(queued.Accepted, Is.True, queued.RejectionReason);

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(3));
        Assert.That(storage.GetUnitsStored(copper, false), Is.EqualTo(2));
        Assert.That(MountedCount(colony), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = localConstructionDB.BuildQueue.Single();
        Assert.That(job.PointsAccumulated, Is.EqualTo(0));
        Assert.That(job.ResourcesRemaining["iron"], Is.EqualTo(4));
    }

    [Test]
    public void OneUnitInput_IsConsumedOnTheFinishingDay()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 1);
        var mine = MineDesign();
        mine.IndustryPointCosts = 3;
        mine.ResourceCosts = new Dictionary<string, long> { ["iron"] = 1 };
        world.Info.InternalComponentDesigns[mine.UniqueID] = mine;
        world.Info.IndustryDesigns[mine.UniqueID] = mine;
        var (iron, _) = Stock(world, colony, ironUnits: 1, copperUnits: 0);

        Assert.That(new CommandTranslator(Game).Translate(
            world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, mine.UniqueID)).Accepted, Is.True);

        var processor = new LocalConstructionProcessor();
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        processor.ProcessEntity(colony, 0);
        processor.ProcessEntity(colony, 0);
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(1));
        Assert.That(MountedCount(colony), Is.EqualTo(0));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue.Peek().PointsAccumulated, Is.EqualTo(2));

        processor.ProcessEntity(colony, 0);
        Assert.That(storage.GetUnitsStored(iron, false), Is.EqualTo(0));
        Assert.That(MountedCount(colony), Is.EqualTo(1));
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.Empty);
    }

    [Test]
    public void ComponentInstance_HasNoPointCostField()
    {
        var names = typeof(ComponentInstance)
            .GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Select(member => member.Name);
        Assert.That(names, Does.Not.Contain("PointCost"));
        Assert.That(names, Does.Not.Contain("IndustryPointCosts"));
        Assert.That(LocalConstructionJob.MountCost(5_000_000), Is.EqualTo(50));
        Assert.That(LocalConstructionJob.MountCost(1_000), Is.EqualTo(1));
    }

    [Test]
    public void ADesignIdAlone_DoesNotMount()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 100_000);
        var design = FactoryDesign();
        design.IndustryPointCosts = 10;
        var crate = new ComponentInstance(design);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(crate, 1);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        construction.BuildQueue.Enqueue(new LocalConstructionJob(design));
        construction.BuildQueue.Enqueue(new LocalConstructionJob(design, crate));

        new LocalConstructionProcessor().ProcessEntity(colony, 0);

        Assert.That(MountedCount(colony), Is.EqualTo(0));
        Assert.That(StoredInstances(colony).Single(), Is.SameAs(crate));
        Assert.That(construction.BuildQueue.Count, Is.EqualTo(2));
        Assert.That(construction.BuildQueue.Peek().Instance, Is.Null);
        Assert.That(construction.BuildQueue.Peek().PointsAccumulated, Is.EqualTo(0));
        Assert.That(construction.BuildQueue.ElementAt(1).PointsAccumulated, Is.EqualTo(0));

        world.Info.InternalComponentDesigns[design.UniqueID] = design;
        var rejected = new CommandTranslator(Game).Translate(
            world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID));
        Assert.That(rejected.Accepted, Is.False);
        Assert.That(rejected.RejectionReason, Does.Contain("cargo"));

        var free = new ComponentDesign
        {
            UniqueID = "free-site-" + Guid.NewGuid().ToString("N"),
            Name = "Free Site",
            IndustryPointCosts = 0,
            ComponentMountType = ComponentMountType.PlanetInstallation,
        };
        var bare = Colony(world, pointsPerDay: 100);
        if (!bare.TryGetDataBlob<LocalConstructionDB>(out var bareLocalConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        bareLocalConstructionDB.BuildQueue.Enqueue(new LocalConstructionJob(free));
        new LocalConstructionProcessor().ProcessEntity(bare, 0);
        Assert.That(MountedCount(bare), Is.EqualTo(0));
        if (!bare.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue.Count, Is.EqualTo(1));
    }

    [Test]
    public void ConstructionView_ListsCratesAndSiteDesigns()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 5);
        world.Info.Data.Unlock("iron");

        var stored = FactoryDesign();
        stored.Name = "Stored Factory";
        stored.IndustryPointCosts = 100_000;
        var absent = FactoryDesign();
        absent.Name = "Absent Factory";
        var part = new ComponentDesign
        {
            UniqueID = "ship-part-" + Guid.NewGuid().ToString("N"),
            Name = "Ship Part",
            ComponentMountType = ComponentMountType.ShipComponent,
            IndustryPointCosts = 10,
        };
        var mine = MineDesign();
        world.Info.InternalComponentDesigns[stored.UniqueID] = stored;
        world.Info.InternalComponentDesigns[absent.UniqueID] = absent;
        world.Info.InternalComponentDesigns[part.UniqueID] = part;
        world.Info.InternalComponentDesigns[mine.UniqueID] = mine;
        world.Info.IndustryDesigns[mine.UniqueID] = mine;

        var crate = new ComponentInstance(stored);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(crate, 1);

        var view = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<ConstructionView>();
        Assert.That(view!.Crates.Select(item => item.ComponentId), Is.EqualTo(new[] { crate.ID }));
        Assert.That(view.Crates.Single().MountCost, Is.EqualTo(50));
        Assert.That(view.Crates.Select(item => item.DesignId), Does.Not.Contain(absent.UniqueID));
        Assert.That(view.SiteDesigns.Select(item => item.DesignId), Is.EqualTo(new[] { mine.UniqueID }));
        Assert.That(view.SiteDesigns.Single().IndustryPointCosts, Is.EqualTo(20));
        Assert.That(view.SiteDesigns.Single().MissingResources, Does.Contain("Iron"));
        Assert.That(view.SiteDesigns.Select(item => item.DesignId), Does.Not.Contain(part.UniqueID));
        Assert.That(view.SiteDesigns.Select(item => item.DesignId), Does.Not.Contain(stored.UniqueID));

        var cargo = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<CargoStorageView>();
        var item = cargo!.Stores.SelectMany(store => store.Items).Single(row => row.Id == crate.ID);
        Assert.That(item.CanInstall, Is.True);
        Assert.That(item.MountCost, Is.EqualTo(50));

        var ship = Entity.Create(world.Faction.Id);
        var shipCrate = new ComponentInstance(stored);
        world.System.AddEntity(ship, new List<BaseDataBlob>
        {
            new CargoStorageDB("general-storage", 100000),
            new ComponentInstancesDB(),
            new LocalConstructionDB { PointsPerDay = 50 },
        });
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        shipCargoStorageDB.AddCargoByUnit(shipCrate, 1);

        var shipCargo = new GameProjector(Game).ProjectEntity(ship, ship.FactionOwnerID).GetView<CargoStorageView>();
        Assert.That(shipCargo!.Stores.SelectMany(store => store.Items).Single().CanInstall, Is.False);
        var rejected = new CommandTranslator(Game).Translate(
            world.Faction, ship, new InstallComponentCommand(ship.Id, shipCrate.ID));
        Assert.That(rejected.Accepted, Is.False);
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB2)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB2.GetUnitsStored(shipCrate, false), Is.EqualTo(1));
        if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(shipComponentInstancesDB.AllComponents, Is.Empty);
    }

    static (ICargoable Iron, ICargoable Copper) Stock(World world, Entity colony, long ironUnits, long copperUnits)
    {
        world.Info.Data.Unlock("iron");
        world.Info.Data.Unlock("copper");
        var iron = world.Info.Data.CargoGoods.GetAny("iron")!;
        var copper = world.Info.Data.CargoGoods.GetAny("copper")!;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (ironUnits > 0)
            Assert.That(storage.AddCargoByUnit(iron, ironUnits), Is.EqualTo(ironUnits));
        if (copperUnits > 0)
            Assert.That(storage.AddCargoByUnit(copper, copperUnits), Is.EqualTo(copperUnits));
        return (iron, copper);
    }

    [Test]
    public void MoveConstructionJobCommand_MovesTheJobUpAndDown()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);

        var up = translator.Translate(faction, colony, new MoveConstructionJobCommand(colony.Id, 2, MoveUp: true, c.Design.UniqueID));
        Assert.That(up.Accepted, Is.True, up.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { a, c, b }));

        var down = translator.Translate(faction, colony, new MoveConstructionJobCommand(colony.Id, 0, MoveUp: false, a.Design.UniqueID));
        Assert.That(down.Accepted, Is.True, down.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.EqualTo(new[] { c, a, b }));

        // The action queue does not keep them: they ran when sent.
        if (!colony.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList, Is.Empty);
    }

    [Test]
    public void RemoveConstructionJobCommand_RemovesThatJob()
    {
        var (colony, faction, a, b, c) = QueueOfThree();

        var removed = new CommandTranslator(Game).Translate(faction, colony, new RemoveConstructionJobCommand(colony.Id, 1, b.Design.UniqueID));
        Assert.That(removed.Accepted, Is.True, removed.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { a, c }));
    }

    [Test]
    public void MoveConstructionJobToIndexCommand_MovesToTopBottomAndMiddle()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);
        var queue = () => (colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB) ? localConstructionDB : throw new KeyNotFoundException(nameof(LocalConstructionDB))).BuildQueue;

        // The job is named by what the client's view shows for it.
        var view = new GameProjector(Game).ProjectEntity(colony, colony.FactionOwnerID).GetView<ConstructionView>()!;
        var lastJob = view.BuildQueue[2];
        Assert.That(lastJob.DesignId, Is.EqualTo(c.Design.UniqueID));
        Assert.That(lastJob.ComponentId, Is.Null);

        var top = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 2, 0, lastJob.DesignId, lastJob.ComponentId));
        Assert.That(top.Accepted, Is.True, top.RejectionReason);
        Assert.That(queue(), Is.EqualTo(new[] { c, a, b }));

        var bottom = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 0, 2, c.Design.UniqueID));
        Assert.That(bottom.Accepted, Is.True, bottom.RejectionReason);
        Assert.That(queue(), Is.EqualTo(new[] { a, b, c }));

        var middle = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 0, 1, a.Design.UniqueID));
        Assert.That(middle.Accepted, Is.True, middle.RejectionReason);
        Assert.That(queue(), Is.EqualTo(new[] { b, a, c }));

        // The action queue does not keep it: it ran when sent.
        if (!colony.TryGetDataBlob<ActionQueueDB>(out var colonyActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(colonyActionQueueDB.ActionList, Is.Empty);
    }

    [Test]
    public void MoveConstructionJobToIndexCommand_ClampsTheTarget()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);

        var past = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 0, 99, a.Design.UniqueID));
        Assert.That(past.Accepted, Is.True, past.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { b, c, a }));

        var before = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 2, -5, a.Design.UniqueID));
        Assert.That(before.Accepted, Is.True, before.RejectionReason);
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB2)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB2.BuildQueue, Is.EqualTo(new[] { a, b, c }));
    }

    [Test]
    public void MoveConstructionJobToIndexCommand_RefusesAStaleOrMissingJob()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);

        // The client thinks c is at 1, but b is there now.
        var stale = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 1, 0, c.Design.UniqueID));
        Assert.That(stale.Accepted, Is.False);

        // Right design, but the client named a crate where the job assembles.
        var wrongCrate = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 1, 0, b.Design.UniqueID, ComponentId: 12345));
        Assert.That(wrongCrate.Accepted, Is.False);

        var missing = translator.Translate(faction, colony,
            new MoveConstructionJobToIndexCommand(colony.Id, 3, 0, c.Design.UniqueID));
        Assert.That(missing.Accepted, Is.False);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { a, b, c }));
    }

    [Test]
    public void MoveConstructionJobCommand_RefusesAStaleOrMissingJob()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);

        // The client thinks c is at 1, but b is there now.
        var staleUp = translator.Translate(faction, colony,
            new MoveConstructionJobCommand(colony.Id, 1, MoveUp: true, c.Design.UniqueID));
        Assert.That(staleUp.Accepted, Is.False);
        Assert.That(staleUp.RejectionReason, Does.Contain("changed"));

        var staleDown = translator.Translate(faction, colony,
            new MoveConstructionJobCommand(colony.Id, 1, MoveUp: false, a.Design.UniqueID));
        Assert.That(staleDown.Accepted, Is.False);

        // Right design, but the client named a crate where the job assembles.
        var wrongCrate = translator.Translate(faction, colony,
            new MoveConstructionJobCommand(colony.Id, 1, MoveUp: true, b.Design.UniqueID, ComponentId: 12345));
        Assert.That(wrongCrate.Accepted, Is.False);

        var missing = translator.Translate(faction, colony,
            new MoveConstructionJobCommand(colony.Id, 3, MoveUp: true, c.Design.UniqueID));
        Assert.That(missing.Accepted, Is.False);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { a, b, c }));
    }

    [Test]
    public void RemoveConstructionJobCommand_RefusesAStaleOrMissingJob()
    {
        var (colony, faction, a, b, c) = QueueOfThree();
        var translator = new CommandTranslator(Game);

        // The client thinks c is at 1, but b is there now.
        var stale = translator.Translate(faction, colony,
            new RemoveConstructionJobCommand(colony.Id, 1, c.Design.UniqueID));
        Assert.That(stale.Accepted, Is.False);
        Assert.That(stale.RejectionReason, Does.Contain("changed"));

        var wrongCrate = translator.Translate(faction, colony,
            new RemoveConstructionJobCommand(colony.Id, 1, b.Design.UniqueID, ComponentId: 12345));
        Assert.That(wrongCrate.Accepted, Is.False);

        // The queue shrank: the last row the client saw is gone.
        var missing = translator.Translate(faction, colony,
            new RemoveConstructionJobCommand(colony.Id, 3, c.Design.UniqueID));
        Assert.That(missing.Accepted, Is.False);

        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue, Is.EqualTo(new[] { a, b, c }));
    }

    // A colony with an action queue, as a real colony has, and three site-only jobs.
    static (Entity colony, Entity faction, LocalConstructionJob a, LocalConstructionJob b, LocalConstructionJob c) QueueOfThree()
    {
        var world = NewSystem();
        var colony = Colony(world, pointsPerDay: 20);
        colony.SetDataBlob(new ActionQueueDB());
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var queue = localConstructionDB.BuildQueue;
        var a = new LocalConstructionJob(MineDesign());
        var b = new LocalConstructionJob(MineDesign());
        var c = new LocalConstructionJob(MineDesign());
        queue.Enqueue(a);
        queue.Enqueue(b);
        queue.Enqueue(c);
        return (colony, world.Faction, a, b, c);
    }

    static List<ComponentInstance> StoredInstances(Entity colony)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        var store = cargoStorageDB.TypeStores["general-storage"];
        return store.GetCargoables().Values.OfType<ComponentInstance>().ToList();
    }

    static int MountedCount(Entity colony)
        => (colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB) ? componentInstancesDB : throw new KeyNotFoundException(nameof(ComponentInstancesDB))).AllComponents.Count;

    static ComponentDesign FactoryDesign()
    {
        return new ComponentDesign
        {
            UniqueID = "test-factory-" + Guid.NewGuid().ToString("N"),
            Name = "Test Factory",
            CargoTypeID = "general-storage",
            MassPerUnit = 5_000_000,
            VolumePerUnit = 1,
            IndustryPointCosts = 100_000,
            ComponentMountType = ComponentMountType.ShipCargo | ComponentMountType.PlanetInstallation,
        };
    }

    static ComponentDesign MineDesign()
    {
        return new ComponentDesign
        {
            UniqueID = "test-mine-" + Guid.NewGuid().ToString("N"),
            Name = "Mine",
            IndustryPointCosts = 20,
            MassPerUnit = 5_000_000,
            ComponentMountType = ComponentMountType.PlanetInstallation,
            ResourceCosts = new Dictionary<string, long> { ["iron"] = 4, ["copper"] = 2 },
        };
    }

    static World NewSystem()
    {
        var faction = FactionFactory.CreateFaction(Game, "ColonyBuild-" + Guid.NewGuid().ToString("N"));
        var system = new StarSystem();
        system.Initialize(Game, "ColonyBuild-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return new World { System = system, Faction = faction, Info = factionInfoDB };
    }

    static Entity Colony(World world, long pointsPerDay)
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
            new CargoStorageDB("general-storage", 100000),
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
