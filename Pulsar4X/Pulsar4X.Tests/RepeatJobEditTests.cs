using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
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
/// Editing a queued repeat or one-shot job (quantity and Repeat), and loading a save from before the "when stock drops
/// below" stock order was removed (the warehouse sliders do that job now).
/// </summary>
[TestFixture]
public class RepeatJobEditTests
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
    static readonly Lazy<Entity> SharedFaction = new(() => FactionFactory.CreateFaction(Game, "Stock-" + Guid.NewGuid().ToString("N")));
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
        info.IndustryDesigns["plastic"] = (IConstructableDesign)info.Data.CargoGoods.GetAny("plastic")!;
        var system = new StarSystem();
        system.Initialize(Game, "Stock-" + Guid.NewGuid().ToString("N"), -1);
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
            new NameDB("Stock Colony"),
            new ColonyInfoDB { PlanetEntity = planet },
            new CargoStorageDB("general-storage", 1e8),
            new IndustryAbilityDB(lines),
            new ActionQueueDB(),
        });
        return colony;
    }


    static readonly CommandTranslator Translator = new(Game);

    static CommandResult Edit(World world, Entity colony, string lineId, string jobId, int quantity, bool repeat)
        => Translator.Translate(world.Faction, colony, new EditIndustryJobCommand(colony.Id, lineId, jobId, quantity, repeat));

    static List<IndustryJob> Jobs(Entity colony, string lineId)
        => (colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB) ? industryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines[lineId].Jobs;

    static IndustryJob Gizmo(Entity colony) => Jobs(colony, FactoryId).Single();

    static long GizmoStock(World world, Entity colony)
        => (colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB) ? cargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetUnitsStoredByDesign(world.Part, false);

    static void Plastic(World world, Entity colony, long units)
        => (colony.TryGetDataBlob<CargoStorageDB>(out var colonyCargoStorageDB) ? colonyCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).AddCargoByUnit(world.Info.Data.CargoGoods.GetAny("plastic")!, units);

    static void Day(Entity colony) => new IndustryProcessor().ProcessEntity(colony, 86400);

    // ----- editing the quantity mid-batch -----

    static IndustryJob QueuedPlainJob(World world, Entity colony, int quantity, bool repeat)
    {
        Plastic(world, colony, 1000);
        Assert.That(Translator.Translate(world.Faction, colony,
            new QueueIndustryJobCommand(colony.Id, FactoryId, world.Part.UniqueID, quantity, repeat, false)).Accepted, Is.True);
        return Gizmo(colony);
    }

    [Test]
    public void Edit_ARepeatJob_ToLessThanBuilt_StartsANewBatch_InsteadOfStalling()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 5, repeat: true);
        job.NumberCompleted = 3;

        var result = Edit(world, colony, FactoryId, job.JobID, 2, true);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(job.NumberOrdered, Is.EqualTo(2));
        Assert.That(job.NumberCompleted, Is.EqualTo(0), "the count restarts, so it can meet the new quantity");
        Day(colony);
        Assert.That(GizmoStock(world, colony), Is.GreaterThan(0), "the repeat job builds");
        Assert.That(Jobs(colony, FactoryId), Has.Count.EqualTo(1), "and is still on the line");
    }

    [Test]
    public void Edit_ARepeatJob_ToExactlyWhatIsBuilt_AlsoStartsANewBatch()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 5, repeat: true);
        job.NumberCompleted = 3;

        Edit(world, colony, FactoryId, job.JobID, 3, true);

        Assert.That(job.NumberCompleted, Is.EqualTo(0));
        Assert.That(job.NumberOrdered, Is.EqualTo(3));
    }

    [Test]
    public void Edit_ARepeatJob_PartBuilt_KeepsTheProgress()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 5, repeat: true);
        job.NumberCompleted = 4;
        job.ProductionPointsLeft -= 3;
        long left = job.ProductionPointsLeft;

        Edit(world, colony, FactoryId, job.JobID, 2, true);

        Assert.That(job.NumberCompleted, Is.EqualTo(0));
        Assert.That(job.ProductionPointsLeft, Is.EqualTo(left), "the item in progress is not lost");
    }

    [Test]
    public void Edit_AOneShotJob_ToLessThanBuilt_FinishesAndLeavesTheLine()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 5, repeat: false);
        job.NumberCompleted = 3;

        var result = Edit(world, colony, FactoryId, job.JobID, 2, false);

        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        Assert.That(Jobs(colony, FactoryId), Is.Empty, "3 are built and 2 were asked for: done");
    }

    [Test]
    public void Edit_AOneShotJob_PartBuilt_FinishesTheItemInProgress_ThenIsDone()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 5, repeat: false);
        job.NumberCompleted = 3;
        job.ProductionPointsLeft -= 3;

        Edit(world, colony, FactoryId, job.JobID, 2, false);

        Assert.That(job.NumberOrdered, Is.EqualTo(4), "one more: the part-built item");
        Day(colony);
        Assert.That(Jobs(colony, FactoryId), Is.Empty, "it completed and left; it did not stall");
        Assert.That(GizmoStock(world, colony), Is.EqualTo(1));
    }

    // ----- an old save -----

    [Test]
    public void AnOldSave_WithAStockOrder_Loads_AndTheJobRepeatsAsAPlainJob()
    {
        var world = NewWorld();
        var colony = Colony(world);
        var job = QueuedPlainJob(world, colony, 2, repeat: true);
        job.Status = (IndustryJobStatus)4; // Idle, the status an old stock order waited in

        // The job as an old save wrote it: its stock level and batch flag beside the rest.
        string json = Game.Save(Game);
        string jobId = "\"JobID\":\"" + job.JobID + "\"";
        Assert.That(json, Does.Contain(jobId));
        json = json.Replace(jobId, jobId + ",\"StockThreshold\":5,\"StockBatchStarted\":false");

        var loaded = Game.Load(json);

        var loadedColony = loaded.GlobalManagerDictionary.Values
            .Select(m => m.TryGetGlobalEntityById(colony.Id, out var e) ? e : null).First(e => e != null)!;
        if (!loadedColony.TryGetDataBlob<IndustryAbilityDB>(out var loadedColonyIndustryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        var loadedJob = loadedColonyIndustryAbilityDB.ProductionLines[FactoryId].Jobs.Single();
        Assert.That(loadedJob.Status, Is.EqualTo(IndustryJobStatus.Queued), "the idle status is dropped");
        Assert.That(loadedJob.Auto, Is.True, "it carries on as a plain repeat job");
        Assert.That(loadedJob.NumberOrdered, Is.EqualTo(2));
    }
}
