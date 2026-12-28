using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Automatic sub-jobs (feeder jobs). Civilian industry plan, slice 3: queuing a job chains the feeder jobs for
/// its missing buildable inputs only while the colony has an industry head seated. Plan orders never chain.
/// </summary>
[TestFixture]
public class IndustryChainingTests
{
    const string RefineryId = "refinery-line";
    const string FactoryId = "factory-line";
    const string YardId = "yard-line";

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

    // The game allows 32 factions ever, and each test used to create its own. The whole fixture shares one owner
    // faction and one foreign faction; every test still builds its own star system, colony, designs and people.
    static readonly Lazy<Entity> SharedFaction = new(() => FactionFactory.CreateFaction(Game, "Chain-" + Guid.NewGuid().ToString("N")));
    static readonly Lazy<Entity> ForeignFaction = new(() => FactionFactory.CreateFaction(Game, "Other-" + Guid.NewGuid().ToString("N")));

    [SetUp]
    public void QuietSystems()
    {
        foreach (var sys in Game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
    }

    sealed class World
    {
        public StarSystem System = null!;
        public Entity Faction = null!;
        public FactionInfoDB Info = null!;
        public ComponentDesign Part = null!;   // component-construction, costs 40 plastic
        public ShipDesign Hull = null!;        // ship-assembly, costs 1 Part
    }

    static World NewWorld()
    {
        var faction = SharedFaction.Value;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock("plastic");
        info.Data.Unlock("hydrocarbons");
        var plastic = (Pulsar4X.Industry.ProcessedMaterial)info.Data.CargoGoods.GetAny("plastic")!;
        // The chaining maths is pinned on a small recipe (1 hydrocarbons -> 2 plastic), whatever the data's plastic batch is.
        plastic.ResourceCosts = new Dictionary<string, long> { ["hydrocarbons"] = 1 };
        plastic.OutputAmount = 2;
        plastic.IndustryPointCosts = 5;
        info.IndustryDesigns["plastic"] = plastic;
        var system = new StarSystem();
        system.Initialize(Game, "Chain-" + Guid.NewGuid().ToString("N"), -1);
        system.SetActivityStateInternal(SystemActivityState.Stasis);

        var part = new ComponentDesign
        {
            UniqueID = "chain-part-" + Guid.NewGuid().ToString("N"),
            Name = "Gizmo",
            IndustryTypeID = "component-construction",
            ComponentMountType = ComponentMountType.ShipComponent,
            CargoTypeID = "general-storage",
            MassPerUnit = 100,
            VolumePerUnit = 10,
            IndustryPointCosts = 10,
        };
        part.ResourceCosts["plastic"] = 40;
        info.IndustryDesigns[part.UniqueID] = part;

        info.Data.Unlock("plastic-armor");
        var hull = new ShipDesign(
            info, "Hull Section",
            new List<(ComponentDesign, int)> { (part, 1) },
            (info.Data.Armor["plastic-armor"], 0f));
        hull.Initialise(info);
        hull.ResourceCosts.Clear();
        hull.ResourceCosts[part.UniqueID] = 1;
        info.IndustryDesigns[hull.UniqueID] = hull;
        return new World { System = system, Faction = faction, Info = info, Part = part, Hull = hull };
    }

    static Entity Colony(World world)
    {
        var planet = Entity.Create();
        world.System.AddEntity(planet, new List<BaseDataBlob>
        {
            new NameDB("Body"),
            new PositionDB(),
            MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
        });
        var lines = new Dictionary<string, IndustryAbilityDB.ProductionLine>
        {
            [RefineryId] = new() { Name = "Refinery", IndustryTypeRates = new() { ["refining"] = 500 } },
            [FactoryId] = new() { Name = "Factory", IndustryTypeRates = new() { ["component-construction"] = 100 } },
            [YardId] = new() { Name = "Ship Yard", MaxVolume = 1e9, IndustryTypeRates = new() { ["ship-assembly"] = 100 } },
        };
        var colony = Entity.Create(world.Faction.Id);
        world.System.AddEntity(colony, new List<BaseDataBlob>
        {
            new NameDB("Chain Colony"),
            new ColonyInfoDB { PlanetEntity = planet },
            new CargoStorageDB("general-storage", 1e8),
            new IndustryAbilityDB(lines),
            new ActionQueueDB(),
        });
        return colony;
    }

    static Entity SeatHead(World world, Entity colony, string name = "Lee")
    {
        var person = CommanderFactory.Create(world.System, world.Faction.Id, new CommanderDB(name, 1, CommanderTypes.Civilian));
        ColonyAdminTestKit.AddHeadSeats(colony);
        Assert.That(IndustrySeat.Seat(colony, person, colony.StarSysDateTime), Is.Null);
        return person;
    }

    static CommandResult Queue(World world, Entity colony, string lineId, string designId, int quantity = 1)
        => new CommandTranslator(Game).Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, lineId, designId, quantity, false, false));

    static List<IndustryJob> Jobs(Entity colony, string lineId)
        => (colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines[lineId].Jobs;

    static List<string> IndustryLog(Entity colony)
        => colony.TryGetDataBlob<ShipLogDB>(out var log)
            ? log.Entries.Select(e => e.Text).Where(t => t.StartsWith("Industry (")).ToList()
            : new List<string>();

    [Test]
    public void FactoryJob_ShortOfPlastic_QueuesARefiningJob()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        var result = Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId).Select(j => j.ItemGuid), Is.EqualTo(new[] { world.Part.UniqueID }));
        var plastic = Jobs(colony, RefineryId).Single();
        Assert.That(plastic.ItemGuid, Is.EqualTo("plastic"));
        Assert.That(plastic.NumberOrdered, Is.EqualTo(20), "40 plastic short, 2 made per batch");
        Assert.That(plastic.Auto, Is.False, "a feeder job is one-shot");
    }

    static ComponentDesign Facility(World world, ComponentMountType mount)
    {
        var facility = new ComponentDesign
        {
            UniqueID = "chain-facility-" + Guid.NewGuid().ToString("N"),
            Name = "Outpost",
            IndustryTypeID = "component-construction",
            ComponentMountType = mount,
            CargoTypeID = "general-storage",
            MassPerUnit = 100,
            VolumePerUnit = 10,
            IndustryPointCosts = 10,
        };
        facility.ResourceCosts["plastic"] = 40;
        world.Info.IndustryDesigns[facility.UniqueID] = facility;
        world.Info.InternalComponentDesigns[facility.UniqueID] = facility;
        return facility;
    }

    static CommandResult Install(World world, Entity colony, ComponentDesign design)
        => new CommandTranslator(Game).Translate(world.Faction, colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID));

    /// <summary>
    /// Asking the installation queue for a crate that is not in the warehouse: the industry head has it built on the fastest line
    /// that takes it, with the inputs it is short of, and it is queued for mounting when it is done.
    /// </summary>
    [Test]
    public void InstallingACrateNotInStock_TheHeadHasItBuiltOnTheBestLine_ThenItIsMounted()
    {
        var world = NewWorld();
        var colony = Colony(world);
        colony.Blob<IndustryAbilityDB>().ProductionLines["fast-factory"] = new() { Name = "Big Factory", IndustryTypeRates = new() { ["component-construction"] = 300 } };
        var construction = new LocalConstructionDB { PointsPerDay = 5 };
        colony.SetDataBlob(construction);
        var crate = Facility(world, ComponentMountType.PlanetInstallation | ComponentMountType.ShipCargo);

        var refused = Install(world, colony, crate);
        Assert.That(refused.Accepted, Is.False, "nobody to order it");
        Assert.That(refused.RejectionReason, Does.Contain("industry head"));
        Assert.That(new GameProjector(Game).ProjectEntity(colony, world.Faction.Id).GetView<ConstructionView>()!.MadeToOrder, Is.Empty);

        SeatHead(world, colony);
        var ordered = Install(world, colony, crate);

        Assert.That(ordered.Accepted, Is.True, ordered.RejectionReason);
        Assert.That(Jobs(colony, FactoryId), Is.Empty);
        var job = Jobs(colony, "fast-factory").Single();
        Assert.That(job.ItemGuid, Is.EqualTo(crate.UniqueID));
        Assert.That(job.InstallOn, Is.EqualTo(colony));
        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(20), "and the 40 plastic it needs");
        Assert.That(construction.BuildQueue, Is.Empty, "nothing to mount yet");
        var view = new GameProjector(Game).ProjectEntity(colony, world.Faction.Id).GetView<ConstructionView>()!;
        Assert.That(view.MadeToOrder.Single(o => o.DesignId == crate.UniqueID).OnTheWay, Is.EqualTo(1));

        crate.OnConstructionComplete(colony, colony.Blob<CargoStorageDB>(), "fast-factory", job, crate);
        Assert.That(construction.BuildQueue.Single().Kind, Is.EqualTo("Mount"));

        // One in the warehouse that nothing has claimed is mounted; no other is made.
        colony.Blob<CargoStorageDB>().AddCargoByUnit(new ComponentInstance(crate), 1);
        Assert.That(Install(world, colony, crate).Accepted, Is.True);
        Assert.That(construction.BuildQueue, Has.Count.EqualTo(2));
        Assert.That(Jobs(colony, "fast-factory"), Is.Empty);
    }

    /// <summary>A site-only design is assembled in place: the head makes the inputs the site is short of, for each one queued.</summary>
    [TestCase(true, 40)]
    [TestCase(false, 0)]
    public void AssemblingASiteDesign_ShortOfPlastic_TheHeadMakesItForEach(bool head, int batches)
    {
        var world = NewWorld();
        var colony = Colony(world);
        colony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 5 });
        if (head)
            SeatHead(world, colony);
        var site = Facility(world, ComponentMountType.PlanetInstallation);

        Assert.That(Install(world, colony, site).Accepted, Is.True);
        Assert.That(Install(world, colony, site).Accepted, Is.True);

        Assert.That(colony.Blob<LocalConstructionDB>().BuildQueue, Has.Count.EqualTo(2));
        Assert.That(Jobs(colony, RefineryId).Sum(j => j.NumberOrdered), Is.EqualTo(batches), "two sites, 40 plastic each, 2 a batch");
    }

    [Test]
    public void FactoryJob_OfSeveral_QueuesFeedersForTheWholeOrder()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        var result = Queue(world, colony, FactoryId, world.Part.UniqueID, quantity: 5);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId).Single().NumberOrdered, Is.EqualTo(5));
        var plastic = Jobs(colony, RefineryId).Single();
        Assert.That(plastic.ItemGuid, Is.EqualTo("plastic"));
        Assert.That(plastic.NumberOrdered, Is.EqualTo(100), "5 gizmos need 200 plastic, 2 made per batch");
        var demand = IndustryTools.RemainingResourceDemand(Jobs(colony, FactoryId).Single());
        Assert.That(demand["plastic"], Is.EqualTo(200));
    }

    [Test]
    public void TryAddToExistingJob_EnlargesAnInProgressJob()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        Assert.That(Queue(world, colony, FactoryId, world.Part.UniqueID, quantity: 2).Accepted, Is.True);
        var job = Jobs(colony, FactoryId).Single();
        job.Status = IndustryJobStatus.Processing;
        Assert.That(IndustryTools.ExistingOpenJob(colony, world.Part.UniqueID), Is.SameAs(job));
        Assert.That(IndustryTools.TryAddToExistingJob(colony, world.Part, 3, "a further request", out var updated), Is.True);
        Assert.That(updated.NumberOrdered, Is.EqualTo(5));
        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(1));
        Assert.That(IndustryTools.RemainingResourceDemand(updated)["plastic"], Is.EqualTo(200));
    }

    /// <summary>
    /// A warehouse minimum topped up a batch at a time used to leave one small feeder job per top-up (26 one-batch
    /// Plastic jobs on Earth's Refinery). Each top-up now adds its feeder batches to the open feeder job.
    /// </summary>
    [Test]
    public void WarehouseMinimumToppedUpRepeatedly_KeepsOneFeederJob()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        Assert.That(StockRules.Set(colony, world.Part.UniqueID, 1, null), Is.Null);
        Assert.That(StockRules.QueueTowardMin(colony), Is.EqualTo(1));
        Assert.That(Jobs(colony, FactoryId).Single().NumberOrdered, Is.EqualTo(1));
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 20 }), "40 plastic, 2 a batch");

        for (int min = 2; min <= 6; min++)
        {
            Assert.That(StockRules.Set(colony, world.Part.UniqueID, min, null), Is.Null);
            StockRules.QueueTowardMin(colony);
        }

        Assert.That(Jobs(colony, FactoryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 6 }), "the minimum's own job grew");
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 120 }),
            "one plastic job for all 6 Gizmos (240 plastic), not one per top-up");
    }

    [Test]
    public void RepeatedChaining_AddsToTheOpenFeederJob_ButNotToARepeatJob()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        Assert.That(Queue(world, colony, FactoryId, world.Part.UniqueID).Accepted, Is.True);
        var gizmo = Jobs(colony, FactoryId).Single();
        Assert.That(IndustryTools.TryAddToExistingJob(colony, world.Part, 2, "a further request", out _), Is.True);
        Assert.That(gizmo.NumberOrdered, Is.EqualTo(3));
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 60 }),
            "the extra 80 plastic (40 batches) went onto the first plastic job");

        // A repeat job for the input is the player's standing order: the head leaves it and queues its own feeder.
        var other = Colony(world);
        SeatHead(world, other);
        Assert.That(new CommandTranslator(Game).Translate(world.Faction, other,
            new QueueIndustryJobCommand(other.Id, RefineryId, "plastic", 5, true, false)).Accepted, Is.True);
        var repeat = Jobs(other, RefineryId).Single();
        Assert.That(repeat.Auto, Is.True);
        // 5 repeat batches count as their current batch only, so a Gizmo is still short.
        Assert.That(Queue(world, other, FactoryId, world.Part.UniqueID).Accepted, Is.True);
        Assert.That(repeat.NumberOrdered, Is.EqualTo(5), "the repeat job is not enlarged");
        Assert.That(Jobs(other, RefineryId), Has.Count.EqualTo(2), "a one-shot feeder was queued beside it");
        Assert.That(Jobs(other, RefineryId).Where(j => !j.Auto).Single().Auto, Is.False);
    }

    [Test]
    public void FactoryJob_WithPlasticOnHand_QueuesNoFeeder()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);
        var plastic = world.Info.Data.CargoGoods.GetAny("plastic")!;
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(plastic, 40);

        Assert.That(Queue(world, colony, FactoryId, world.Part.UniqueID).Accepted, Is.True);

        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(1));
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
    }

    /// <summary>
    /// The EarlyTech playthrough's four mines got one Concrete feeder: the first job's feeder counted as supply for
    /// every later job. Each job's feeder now covers its own need on top of what the other queued jobs still need.
    /// </summary>
    [TestCase(0, 160)]
    [TestCase(40, 120)]
    public void FourFactoryJobs_AreFedForAllFour(int plasticOnHand, int plasticQueued)
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);
        var plastic = world.Info.Data.CargoGoods.GetAny("plastic")!;
        if (plasticOnHand > 0)
        {
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            colonyCargoStorageDB.AddCargoByUnit(plastic, plasticOnHand);
        }

        for (int i = 0; i < 4; i++)
            Assert.That(Queue(world, colony, FactoryId, world.Part.UniqueID).Accepted, Is.True);

        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(4), "four separate 40-plastic jobs");
        Assert.That(IndustryTools.QueuedOutput(colony, (IConstructableDesign)plastic), Is.EqualTo(plasticQueued),
            "the feeders and the stock together cover 4 x 40 plastic");
    }

    [Test]
    public void ShipyardJob_ShortOfComponents_QueuesFactoryJobs_Recursively()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        var result = Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, YardId).Select(j => j.ItemGuid), Is.EqualTo(new[] { world.Hull.UniqueID }));
        var part = Jobs(colony, FactoryId).Single();
        Assert.That(part.ItemGuid, Is.EqualTo(world.Part.UniqueID));
        Assert.That(part.NumberOrdered, Is.EqualTo(1));
        var plastic = Jobs(colony, RefineryId).Single();
        Assert.That(plastic.ItemGuid, Is.EqualTo("plastic"));
        Assert.That(plastic.NumberOrdered, Is.EqualTo(20), "40 plastic short, 2 made per batch");
    }

    // ----- the gate -----

    [Test]
    public void NoHead_AFactoryJob_AddsOnlyItself()
    {
        var world = NewWorld();
        var colony = Colony(world);

        var result = Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId).Select(j => j.ItemGuid), Is.EqualTo(new[] { world.Part.UniqueID }));
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
        Assert.That(IndustryLog(colony), Is.Empty);
    }

    [Test]
    public void NoHead_AShipyardJob_AddsOnlyItself()
    {
        var world = NewWorld();
        var colony = Colony(world);

        Assert.That(Queue(world, colony, YardId, world.Hull.UniqueID).Accepted, Is.True);

        Assert.That(Jobs(colony, YardId), Has.Count.EqualTo(1));
        Assert.That(Jobs(colony, FactoryId), Is.Empty);
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
    }

    [Test]
    public void TheJob_StillWaitsOnItsInputs_WithoutAHead()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        new IndustryProcessor().ProcessEntity(colony, 86400);

        var job = Jobs(colony, FactoryId).Single();
        Assert.That(job.Status, Is.EqualTo(IndustryJobStatus.MissingResources));
        Assert.That(job.NumberCompleted, Is.EqualTo(0));
    }

    [Test]
    public void SeatingAHead_StartsChaining_AndUnseatingStopsIt()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Is.Empty, "no head yet");

        var head = SeatHead(world, colony);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Has.Count.EqualTo(1));

        IndustrySeat.Unseat(colony, colony.StarSysDateTime);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Has.Count.EqualTo(1), "the unseated head's chaining stops");
        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(3));
        if (!head.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(commanderDB.AssignedTo, Is.EqualTo(-1));
    }

    [Test]
    public void WithAHead_ChainingStaysOnThisColony()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var neighbour = Colony(world);
        SeatHead(world, colony);

        Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(Jobs(colony, RefineryId), Has.Count.EqualTo(1));
        Assert.That(Jobs(neighbour, RefineryId), Is.Empty);
        Assert.That(Jobs(neighbour, FactoryId), Is.Empty);
        Assert.That(Jobs(neighbour, YardId), Is.Empty);
    }

    [Test]
    public void AHeadElsewhere_DoesNotChainThisColonysJobs()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var other = Colony(world);
        SeatHead(world, other);

        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(Jobs(colony, RefineryId), Is.Empty);
        Assert.That(Jobs(other, RefineryId), Is.Empty);
    }

    [Test]
    public void PlanOrders_DoNotChain_EvenWithAHead()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);
        var job = new IndustryJob(world.Info, world.Part.UniqueID);
        job.InitialiseJob(1, false);
        var order = IndustryOrder2.CreateNewJobOrder(world.Faction.Id, colony, FactoryId, job);
        order.AutoAddSubJobs = false; // what RunIndustryPlan and RunMarketPlan set
        Assert.That(order.IsValidCommand(Game), Is.True);

        order.Execute(colony.StarSysDateTime);

        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(1));
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
        Assert.That(IndustryLog(colony), Is.Empty);
    }

    // ----- the log -----

    [Test]
    public void EachChainedJob_GetsOneIndustryLogLine_InTheHeadsName()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony, "Lee");

        Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(IndustryLog(colony), Is.EqualTo(new[]
        {
            "Industry (Lee) queued 1 Gizmo for Hull Section.",
            "Industry (Lee) queued 20 Plastic for Gizmo.",
        }));
    }

    [Test]
    public void TheLogLine_NamesTheCurrentHead()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony, "Lee");
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Jobs(colony, RefineryId).Clear(); // the plastic was made and used, so the next Gizmo is short again
        SeatHead(world, colony, "Moss");
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(IndustryLog(colony), Is.EqualTo(new[]
        {
            "Industry (Lee) queued 20 Plastic for Gizmo.",
            "Industry (Moss) queued 20 Plastic for Gizmo.",
        }));
    }

    [Test]
    public void TwoIdenticalChainedJobs_BothAreLogged()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony, "Lee");

        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Jobs(colony, RefineryId).Clear(); // the plastic was made and used, so the next Gizmo is short again
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(IndustryLog(colony), Has.Count.EqualTo(2), "an identical line is still written each time");
        Assert.That(Jobs(colony, RefineryId), Has.Count.EqualTo(1));
    }

    [Test]
    public void AChainedJob_NoLineAccepts_IsNotLogged()
    {
        var world = NewWorld();
        var colony = Colony(world);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var colonyIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        colonyIndustryAbilityDB.ProductionLines.Remove(RefineryId);
        SeatHead(world, colony);

        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(1));
        Assert.That(IndustryLog(colony), Is.Empty);
    }

    // ----- the missing-inputs view (slice 5) -----

    static IndustryView View(Entity colony, int? viewer = null)
        => new GameProjector(Game).ProjectEntity(colony, viewer ?? colony.FactionOwnerID).GetView<IndustryView>()!;

    static IReadOnlyList<MissingInputView> Missing(Entity colony, string lineId, int index = 0)
        => View(colony).ProductionLines.Single(l => l.Id == lineId).Jobs[index].MissingInputs;

    static void Stock(World world, Entity colony, string cargoId, long units)
        => Assert.That((colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).AddCargoByUnit(world.Info.Data.CargoGoods.GetAny(cargoId)!, units), Is.EqualTo(units));

    [Test]
    public void MissingRawResource_IsListedButNotBuildable()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, RefineryId, "plastic"); // plastic needs 1 hydrocarbons; none on hand

        var missing = Missing(colony, RefineryId).Single();

        Assert.That(missing.ItemId, Is.EqualTo("hydrocarbons"));
        Assert.That(missing.Name, Is.EqualTo("Hydrocarbons"));
        Assert.That((missing.Required, missing.InStock, missing.Short), Is.EqualTo((1L, 0L, 1L)));
        Assert.That(missing.CanBuild, Is.False);
        Assert.That(missing.DesignId, Is.Empty);
        Assert.That(missing.LineId, Is.Empty);
        Assert.That(missing.LineKind, Is.Empty);
        Assert.That(missing.QueueQuantity, Is.EqualTo(0));
    }

    [Test]
    public void MissingPlastic_IsBuildableAtTheRefinery()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That(missing.ItemId, Is.EqualTo("plastic"));
        Assert.That(missing.Name, Is.EqualTo("Plastic"));
        Assert.That((missing.Required, missing.InStock, missing.Short), Is.EqualTo((40L, 0L, 40L)));
        Assert.That(missing.CanBuild, Is.True);
        Assert.That(missing.DesignId, Is.EqualTo("plastic"));
        Assert.That(missing.LineId, Is.EqualTo(RefineryId));
        Assert.That(missing.LineName, Is.EqualTo("Refinery"));
        Assert.That(missing.LineKind, Is.EqualTo(IndustryLineKinds.Refinery));
        Assert.That(missing.QueueQuantity, Is.EqualTo(20), "40 units short, 2 per batch");
    }

    [Test]
    public void MissingComponent_IsBuildableAtTheFactory_NotTheShipyard()
    {
        var world = NewWorld();
        var colony = Colony(world);
        // A leftover component rate on the yard must not win, as in chaining.
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        industryAbilityDB.ProductionLines[YardId].IndustryTypeRates["component-construction"] = 1000;
        Queue(world, colony, YardId, world.Hull.UniqueID);

        var missing = Missing(colony, YardId).Single();

        Assert.That(missing.ItemId, Is.EqualTo(world.Part.UniqueID));
        Assert.That(missing.Name, Is.EqualTo("Gizmo"));
        Assert.That(missing.CanBuild, Is.True);
        Assert.That(missing.DesignId, Is.EqualTo(world.Part.UniqueID));
        Assert.That(missing.LineId, Is.EqualTo(FactoryId));
        Assert.That(missing.LineKind, Is.EqualTo(IndustryLineKinds.Factory));
        Assert.That(missing.QueueQuantity, Is.EqualTo(1));
    }

    [Test]
    public void AShipyardLine_IsReportedAsAShipyard()
    {
        var world = NewWorld();
        var colony = Colony(world);
        // An input whose industry type is ship assembly, to exercise the kind (stock hulls are not inputs in real data).
        var slipItem = new ComponentDesign
        {
            UniqueID = "chain-slip-" + Guid.NewGuid().ToString("N"),
            Name = "Slip Frame",
            IndustryTypeID = "ship-assembly",
            ComponentMountType = ComponentMountType.ShipComponent,
            CargoTypeID = "general-storage",
            MassPerUnit = 1,
            VolumePerUnit = 1,
            IndustryPointCosts = 1,
        };
        world.Info.IndustryDesigns[slipItem.UniqueID] = slipItem;
        world.Part.ResourceCosts.Clear();
        world.Part.ResourceCosts[slipItem.UniqueID] = 1;
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That(missing.LineId, Is.EqualTo(YardId));
        Assert.That(missing.LineKind, Is.EqualTo(IndustryLineKinds.Shipyard));
    }

    [Test]
    public void StockOnHand_ReducesTheShortfall()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Stock(world, colony, "plastic", 15);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That((missing.Required, missing.InStock, missing.Short), Is.EqualTo((40L, 15L, 25L)));
        Assert.That(missing.QueueQuantity, Is.EqualTo(13), "25 units short, 2 per batch: rounded up");
    }

    /// <summary>
    /// Stock another queued job needs is not free for this one, but it is still in the store: the view carries both,
    /// so the panel can tell reserved stock from an empty store.
    /// </summary>
    [Test]
    public void MissingInput_StockReservedByAnotherJob_IsStillReportedAsStored()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Stock(world, colony, "plastic", 40);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That((missing.Required, missing.InStock, missing.Short), Is.EqualTo((40L, 0L, 40L)),
            "the other job's 40 takes the whole stock");
        Assert.That(missing.Stored, Is.EqualTo(40), "the 40 plastic is still in the store");
        Assert.That(MissingInputsPin.StockText(missing), Is.EqualTo("40 short / 40 required (40 in stock, 0 free after other jobs)"));
    }

    [Test]
    public void NothingMissing_GivesAnEmptyList()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Stock(world, colony, "plastic", 40);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(Missing(colony, FactoryId), Is.Empty);

        // A job with no inputs at all is empty too.
        world.Part.ResourceCosts.Clear();
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Missing(colony, FactoryId, 1), Is.Empty);
    }

    [Test]
    public void AnInputNoLineTakes_IsListedAsNotBuildableHere()
    {
        var world = NewWorld();
        var colony = Colony(world);
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        industryAbilityDB.ProductionLines.Remove(RefineryId);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That(missing.ItemId, Is.EqualTo("plastic"));
        Assert.That(missing.Short, Is.EqualTo(40));
        Assert.That(missing.CanBuild, Is.False, "this colony has no refinery");
        Assert.That(missing.LineId, Is.Empty);
    }

    [Test]
    public void QueueQuantity_IsCappedAtWhatAJobCanHold()
    {
        var world = NewWorld();
        var colony = Colony(world);
        world.Part.ResourceCosts["plastic"] = 200_000;
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var missing = Missing(colony, FactoryId).Single();

        Assert.That(missing.Short, Is.EqualTo(200_000));
        Assert.That(missing.QueueQuantity, Is.EqualTo(ushort.MaxValue));
    }

    [Test]
    public void TheQuantityAndLine_MatchWhatChainingQueues()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Stock(world, colony, "plastic", 15);
        Queue(world, colony, FactoryId, world.Part.UniqueID); // no head: only itself
        var missing = Missing(colony, FactoryId).Single();
        Assert.That(Jobs(colony, RefineryId), Is.Empty);

        SeatHead(world, colony);
        IndustryTools.AutoAddSubJobs(colony, Jobs(colony, FactoryId).Single()); // a head: chains the same shortfall

        var chained = Jobs(colony, RefineryId).Single();
        Assert.That(chained.ItemGuid, Is.EqualTo(missing.DesignId));
        Assert.That(chained.NumberOrdered, Is.EqualTo(missing.QueueQuantity));
    }

    // ----- queued feeders count toward the shortfall (no double Queue) -----

    [Test]
    public void AfterQueuingTheMissingInput_TheViewShowsItCovered_AndNothingMoreToQueue()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        var before = Missing(colony, FactoryId).Single();
        Assert.That((before.Short, before.Queued, before.QueueQuantity), Is.EqualTo((40L, 0L, 20)));

        var result = new CommandTranslator(Game).Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, before.LineId, before.DesignId, before.QueueQuantity, false, false));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);

        var after = Missing(colony, FactoryId).Single();
        Assert.That(after.Short, Is.EqualTo(40), "the stock is still short");
        Assert.That(after.Queued, Is.EqualTo(40));
        Assert.That(after.CanBuild, Is.True);
        Assert.That(after.LineId, Is.EqualTo(RefineryId));
        Assert.That(after.QueueQuantity, Is.EqualTo(0), "a second click would only duplicate the job");
    }

    [Test]
    public void AHalfCoveredShortfall_ViewsAndChainsTheRest()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, RefineryId, "plastic", 10);
        Queue(world, colony, FactoryId, world.Part.UniqueID); // no head: only itself
        var missing = Missing(colony, FactoryId).Single();
        Assert.That((missing.Short, missing.Queued, missing.QueueQuantity), Is.EqualTo((40L, 20L, 10)), "10 queued jobs make 20 units");

        SeatHead(world, colony);
        IndustryTools.AutoAddSubJobs(colony, Jobs(colony, FactoryId).Single());

        var plasticJobs = Jobs(colony, RefineryId);
        Assert.That(plasticJobs, Has.Count.EqualTo(1), "the 10 more (20 units) are added to the 10 already queued");
        Assert.That(plasticJobs[0].NumberOrdered, Is.EqualTo(10 + missing.QueueQuantity),
            "the 10 already queued (20 units) are kept, and the 10 more (20 units) the view said are chained");
    }

    // ----- the recipe's output per batch (chaining orders batches, not units) -----

    [Test]
    public void ARecipeThatMakesTwo_QueuesHalfTheUnitsShort_RoundedUp()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var plastic = (IConstructableDesign)world.Info.Data.CargoGoods.GetAny("plastic")!;
        Assert.That(plastic.OutputAmount, Is.EqualTo(2), "this test is about a two-per-batch recipe");
        SeatHead(world, colony);

        Queue(world, colony, FactoryId, world.Part.UniqueID); // 40 plastic short
        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(20), "20 batches make the 40");
        Assert.That(Missing(colony, FactoryId).Single().Short, Is.EqualTo(40), "Short stays in item units");

        Jobs(colony, RefineryId).Clear();
        world.Part.ResourceCosts["plastic"] = 41;
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(21), "41 units need 21 batches");
    }

    [Test]
    public void TheView_AndChaining_AgreeOnBatches_ForAnOddShortfall()
    {
        var world = NewWorld();
        var colony = Colony(world);
        world.Part.ResourceCosts["plastic"] = 41;
        Queue(world, colony, FactoryId, world.Part.UniqueID); // no head: only itself
        var missing = Missing(colony, FactoryId).Single();
        Assert.That((missing.Short, missing.Queued, missing.QueueQuantity), Is.EqualTo((41L, 0L, 21)));

        SeatHead(world, colony);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(missing.QueueQuantity));
    }

    [Test]
    public void QueuedJobs_CoverUnits_NotJobs()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, RefineryId, "plastic", 10); // 10 batches make 20 units
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        var half = Missing(colony, FactoryId).Single();
        Assert.That((half.Short, half.Queued, half.QueueQuantity), Is.EqualTo((40L, 20L, 10)), "20 units still short: 10 batches");

        Queue(world, colony, RefineryId, "plastic", 10); // 20 batches in all: 40 units
        var covered = Missing(colony, FactoryId).Single();
        Assert.That((covered.Short, covered.Queued, covered.QueueQuantity), Is.EqualTo((40L, 40L, 0)));
        Assert.That(covered.CanBuild, Is.True);
    }

    [Test]
    public void ARepeatJobsQueuedUnits_AreItsRemainingBatchesTimesTheOutput()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Assert.That(new CommandTranslator(Game).Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, RefineryId, "plastic", 10, true, false)).Accepted, Is.True);
        var job = Jobs(colony, RefineryId).Single();
        job.NumberCompleted = 4;
        var plastic = (IConstructableDesign)world.Info.Data.CargoGoods.GetAny("plastic")!;

        Assert.That(IndustryTools.QueuedOutput(colony, plastic), Is.EqualTo(12), "6 batches left x 2 units");
    }

    // A refining recipe of our own with a chosen output per batch, wired in as 7 of the hull's inputs.
    static ProcessedMaterial Widget(World world, ushort outputAmount)
    {
        var widget = new ProcessedMaterial
        {
            UniqueID = "chain-widget-" + Guid.NewGuid().ToString("N"),
            Name = "Widget",
            IndustryTypeID = "refining",
            OutputAmount = outputAmount,
            CargoTypeID = "general-storage",
            MassPerUnit = 1,
            VolumePerUnit = 0.001,
            IndustryPointCosts = 10,
            ResourceCosts = new Dictionary<string, long> { ["hydrocarbons"] = 1 },
        };
        world.Info.IndustryDesigns[widget.UniqueID] = widget;
        world.Hull.ResourceCosts.Clear();
        world.Hull.ResourceCosts[widget.UniqueID] = 7;
        return widget;
    }

    [Test]
    public void AFeederThatMakesThree_NeedsCeilBatches()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Widget(world, 3);
        SeatHead(world, colony);

        Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(3), "7 units at 3 per batch is 3 batches");
        var missing = Missing(colony, YardId).Single();
        Assert.That((missing.Short, missing.Queued, missing.QueueQuantity), Is.EqualTo((7L, 9L, 0)), "3 batches make 9 units, which covers 7");
    }

    [Test]
    public void AnOutputAmountOfZero_CountsAsOne()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var widget = Widget(world, 0);
        SeatHead(world, colony);

        Assert.That(IndustryTools.OutputPerItem(widget), Is.EqualTo(1));
        Assert.That(IndustryTools.OutputPerItem(null), Is.EqualTo(1));
        Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(Jobs(colony, RefineryId).Single().NumberOrdered, Is.EqualTo(7));
        Assert.That(Missing(colony, YardId).Single().Queued, Is.EqualTo(7));
    }

    [Test]
    public void QueuingTheSameItemTwice_WithAHead_FeedsBoth_AndRechainingAddsNothing()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Queue(world, colony, FactoryId, world.Part.UniqueID);

        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(2));
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 40 }),
            "the second Gizmo's 20 plastic batches are added to the first Gizmo's plastic job");
        Assert.That(IndustryLog(colony), Is.EqualTo(new[] { "Industry (Lee) queued 20 Plastic for Gizmo." }),
            "the first feeder is logged as queued");
        Assert.That(colony.Blob<ShipLogDB>().Entries.Select(e => e.Text),
            Does.Contain("Industry: Lee added 20 Plastic to the existing job (inputs for Gizmo); it is now 40."),
            "the top-up is logged as an addition to the existing job");

        foreach (var job in Jobs(colony, FactoryId).ToList())
            IndustryTools.AutoAddSubJobs(colony, job);
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 40 }),
            "chaining either Gizmo again queues nothing more");
    }

    [Test]
    public void ARecursiveChain_QueuedTwice_FeedsBoth_AndRechainingAddsNothing()
    {
        var world = NewWorld();
        var colony = Colony(world);
        SeatHead(world, colony);

        Queue(world, colony, YardId, world.Hull.UniqueID);
        Queue(world, colony, YardId, world.Hull.UniqueID);

        Assert.That(Jobs(colony, FactoryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 2 }),
            "the second hull's missing part is added to the first part job");
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 40 }),
            "and that part job's plastic to the first plastic job");

        foreach (var job in Jobs(colony, YardId).ToList())
            IndustryTools.AutoAddSubJobs(colony, job);
        Assert.That(Jobs(colony, FactoryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 2 }));
        Assert.That(Jobs(colony, RefineryId).Select(j => (int)j.NumberOrdered), Is.EqualTo(new[] { 40 }));
    }

    [Test]
    public void QueuedOutput_CountsTheCurrentBatchOfARepeatJob_AndNotTheParent()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Assert.That(new CommandTranslator(Game).Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, FactoryId, world.Part.UniqueID, 5, true, false)).Accepted, Is.True);
        var job = Jobs(colony, FactoryId).Single();
        job.NumberCompleted = 2;

        Assert.That(IndustryTools.QueuedOutput(colony, world.Part), Is.EqualTo(3), "ordered less completed, for this batch only");
        Assert.That(IndustryTools.QueuedOutput(colony, world.Part, job), Is.EqualTo(0), "the parent job is not its own supply");
        Assert.That(IndustryTools.QueuedOutput(colony, world.Hull), Is.EqualTo(0), "another item");
    }

    [Test]
    public void TheView_CanQueueTheMissingInput_WithTheExistingCommand()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        var missing = Missing(colony, FactoryId).Single();

        var result = new CommandTranslator(Game).Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, missing.LineId, missing.DesignId, missing.QueueQuantity, false, false));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        var queued = Jobs(colony, RefineryId).Single();
        Assert.That(queued.ItemGuid, Is.EqualTo("plastic"));
        Assert.That(queued.NumberOrdered, Is.EqualTo(20));
        Assert.That(queued.Auto, Is.False);
    }

    [Test]
    public void AForeignViewer_SeesNoIndustryView()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        var other = ForeignFaction.Value;

        Assert.That(new GameProjector(Game).ProjectEntity(colony, other.Id).GetView<IndustryView>(), Is.Null);
    }

    // ----- cancel / priority / edit log lines -----

    static List<string> IndustryLines(Entity colony)
        => (colony.TryGetDataBlob<ShipLogDB>(out var shipLogDB) ? shipLogDB : throw new KeyNotFoundException(nameof(ShipLogDB))).Entries.Select(e => e.Text).Where(t => t.StartsWith("Industry:")).ToList();

    [Test]
    public void CancellingAJob_WritesALogLine()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        var id = Jobs(colony, FactoryId).Single().JobID;

        var result = new CommandTranslator(Game).Translate(world.Faction, colony, new CancelIndustryJobCommand(colony.Id, FactoryId, id));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId), Is.Empty);
        Assert.That(IndustryLines(colony), Is.EqualTo(new[]
        {
            "Industry: queued 1 Gizmo on Factory.",
            "Industry: cancelled Gizmo on Factory.",
        }));
    }

    [TestCase(0)]
    [TestCase(1)]
    public void CancellingAJob_WorkedOnOrQueued_TakesOnlyThatJobOffTheLine(int index)
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Queue(world, colony, FactoryId, world.Part.UniqueID, quantity: 3);
        var jobs = Jobs(colony, FactoryId);
        jobs[0].Status = IndustryJobStatus.Processing;
        jobs[0].ProductionPointsLeft /= 2;
        var cancelled = jobs[index].JobID;
        var kept = jobs[1 - index].JobID;

        var result = new CommandTranslator(Game).Translate(world.Faction, colony, new CancelIndustryJobCommand(colony.Id, FactoryId, cancelled));

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId).Select(j => j.JobID), Is.EqualTo(new[] { kept }));
    }

    [Test]
    public void MovingAJob_WritesALogLine_OnlyWhenItMoves()
    {
        var world = NewWorld();
        var colony = Colony(world);
        for (int i = 0; i < 3; i++)
            Queue(world, colony, FactoryId, world.Part.UniqueID);
        var last = Jobs(colony, FactoryId)[2].JobID;
        var translator = new CommandTranslator(Game);

        translator.Translate(world.Faction, colony, new ChangeIndustryJobPriorityCommand(colony.Id, FactoryId, last, -1));
        Assert.That(Jobs(colony, FactoryId)[1].JobID, Is.EqualTo(last));
        Assert.That(IndustryLines(colony).Last(), Is.EqualTo("Industry: moved Gizmo up on Factory."));

        translator.Translate(world.Faction, colony, new ChangeIndustryJobPriorityCommand(colony.Id, FactoryId, last, 1));
        Assert.That(Jobs(colony, FactoryId)[2].JobID, Is.EqualTo(last));
        Assert.That(IndustryLines(colony).Last(), Is.EqualTo("Industry: moved Gizmo down on Factory."));

        int lines = IndustryLines(colony).Count;
        translator.Translate(world.Faction, colony, new ChangeIndustryJobPriorityCommand(colony.Id, FactoryId, last, 1));
        Assert.That(IndustryLines(colony), Has.Count.EqualTo(lines), "already last: it does not move, so no line");
    }

    [Test]
    public void EditingAJob_WritesALogLine()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        var id = Jobs(colony, FactoryId).Single().JobID;

        Assert.That(Game.OrderHandler.HandleOrder(IndustryOrder2.CreateEditJobOrder(world.Faction.Id, colony, FactoryId, id, 10, true)), Is.True);
        Assert.That(IndustryLines(colony).Last(), Is.EqualTo("Industry: changed Gizmo on Factory to 10 (repeating)."));

        Assert.That(Game.OrderHandler.HandleOrder(IndustryOrder2.CreateEditJobOrder(world.Faction.Id, colony, FactoryId, id, 3, false)), Is.True);
        Assert.That(IndustryLines(colony).Last(), Is.EqualTo("Industry: changed Gizmo on Factory to 3."));
        var job = Jobs(colony, FactoryId).Single();
        Assert.That((job.NumberOrdered, job.Auto), Is.EqualTo(((ushort)3, false)));
    }

    [Test]
    public void ChangingAJobThatIsGone_WritesNothing()
    {
        var world = NewWorld();
        var colony = Colony(world);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        int lines = IndustryLines(colony).Count;

        new CommandTranslator(Game).Translate(world.Faction, colony, new CancelIndustryJobCommand(colony.Id, FactoryId, "no-such-job"));

        Assert.That(IndustryLines(colony), Has.Count.EqualTo(lines));
    }

    // ----- a head who is gone (dangling seat) -----

    [Test]
    public void DestroyedHead_ClearsTheSeat_AndJobsStopChaining()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var head = SeatHead(world, colony);
        Assert.That(IndustrySeat.HasHead(colony), Is.True);

        CommanderFactory.DestroyCommander(head);

        Assert.That(IndustrySeat.HasHead(colony), Is.False);
        Assert.That(IndustrySeat.HeadId(colony), Is.EqualTo(-1), "the seat is emptied, not left pointing at a dead id");
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Is.Empty, "no head, no chaining");
        Assert.That(IndustryLog(colony), Is.Empty);
    }

    [Test]
    public void ADanglingHeadId_CountsAsEmpty()
    {
        var world = NewWorld();
        var colony = Colony(world);
        IndustrySeat.Of(colony).HeadId = 987_654_321; // nobody has this id

        Assert.That(IndustrySeat.HasHead(colony), Is.False);
        Assert.That(IndustrySeat.TryGetHead(colony, out _), Is.False);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
    }

    [Test]
    public void AHeadOfAnotherFaction_CountsAsEmpty()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var other = ForeignFaction.Value;
        var stranger = CommanderFactory.Create(world.System, other.Id, new CommanderDB("Stranger", 1, CommanderTypes.Civilian));
        IndustrySeat.Of(colony).HeadId = stranger.Id;

        Assert.That(IndustrySeat.HasHead(colony), Is.False);
        Assert.That(IndustrySeat.TryGetHead(colony, out _), Is.False);
        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Is.Empty);
    }

    [Test]
    public void AfterTheHeadDies_ANewHeadCanBeSeated_AndChainingResumes()
    {
        var world = NewWorld();
        var colony = Colony(world);
        CommanderFactory.DestroyCommander(SeatHead(world, colony, "Old"));

        SeatHead(world, colony, "New");

        Queue(world, colony, FactoryId, world.Part.UniqueID);
        Assert.That(Jobs(colony, RefineryId), Has.Count.EqualTo(1));
        Assert.That(IndustryLog(colony).Single(), Does.StartWith("Industry (New) queued"));
    }
}
