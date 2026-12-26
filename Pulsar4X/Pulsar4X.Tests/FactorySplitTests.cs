using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Factory split: a seated industry head at Industry quality 1.25 splits a large job across eligible
/// lines, weighted by rate and queue load, preserving the original amount. Without the technique,
/// today's fastest-line placement stays.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FactorySplitTests
{
    const string LineA = "factory-a";
    const string LineB = "factory-b";
    const string Yard = "shipyard";
    const int Cost = 10;
    const int FastRate = 100;
    const int SlowRate = 50;

    static readonly Game Game = InitializeGame();

    static Game InitializeGame()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 8, CreatePlayerFaction = false }, store);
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
    public void NoHead_PlacesTheWholeJobOnTheFastestLine()
    {
        var w = World.Build(seatHead: false);
        Queue(w, 30);
        AssertSingleLine(w, LineA, 30);
    }

    [Test]
    public void UnlockThreshold_24Points_KeepsFastestLineBehaviour()
    {
        var w = World.Build(industryPoints: 24);
        Assert.That(CommanderTechniques.FactorySplit.Known(w.HeadDb), Is.False);
        Assert.That(CommanderSkills.Quality(w.HeadDb, SkillDomain.Industry),
            Is.LessThan(CommanderTechniques.FactorySplitIndustryQuality));
        Queue(w, 30);
        AssertSingleLine(w, LineA, 30);
    }

    [Test]
    public void UnlockThreshold_25Points_KnowsFactorySplit()
    {
        var w = World.Build(industryPoints: 25);
        Assert.That(CommanderTechniques.FactorySplit.Known(w.HeadDb), Is.True);
        Assert.That(CommanderSkills.Quality(w.HeadDb, SkillDomain.Industry),
            Is.EqualTo(CommanderTechniques.FactorySplitIndustryQuality));
        Assert.That(CommanderTechniques.KnowsFactorySplit(w.Colony), Is.True);
    }

    [Test]
    public void BelowLargeJobThreshold_StaysOneJobOnTheFastestLine()
    {
        var w = World.Build(industryPoints: 25);
        // 10 batches * 10 points = 100, equal to the fastest rate, not strictly greater.
        Queue(w, 10);
        AssertSingleLine(w, LineA, 10);
    }

    [Test]
    public void TwoEqualFactories_LargeJob_SplitsAndPreservesTheSum()
    {
        var w = World.Build(industryPoints: 25, bRate: FastRate);
        Queue(w, 30);
        var a = AmountOn(w, LineA);
        var b = AmountOn(w, LineB);
        Assert.That(a + b, Is.EqualTo(30), "split amounts sum to the original order");
        Assert.That(a, Is.GreaterThan(0));
        Assert.That(b, Is.GreaterThan(0));
        Assert.That(Math.Abs(a - b), Is.LessThanOrEqualTo(1), "equal rates and empty queues share evenly");
        Assert.That(JobCount(w), Is.EqualTo(2));
    }

    [Test]
    public void BusyFastLineAndIdleSlowerLine_BothGetWork_WeightedByRateAndLoad()
    {
        var w = World.Build(industryPoints: 25, bRate: SlowRate);
        // 5 batches already on the fast line: 50 points, half a day.
        AddOn(w, LineA, 5);
        Queue(w, 15);

        int a = AmountOn(w, LineA) - 5; // new work only
        int b = AmountOn(w, LineB);
        Assert.That(a + b, Is.EqualTo(15), "split amounts sum to the original order");
        Assert.That(a, Is.GreaterThan(0), "the busy fast line still receives some of a large job");
        Assert.That(b, Is.GreaterThan(0), "the idle slower line also receives work");
        // Rate-only (2:1) would give the slow line 5. Equal-finish time gives it more because the
        // fast line already has a queue.
        Assert.That(b, Is.GreaterThan(5), "queue load shifts work toward the idle slower line");
    }

    [Test]
    public void OneEligibleFactory_DoesNotSplit()
    {
        var w = World.Build(industryPoints: 25, includeB: false);
        Queue(w, 30);
        AssertSingleLine(w, LineA, 30);
    }

    [Test]
    public void Shipyard_IsNotGivenAComponentJob()
    {
        var w = World.Build(industryPoints: 25, includeYard: true, includeB: false);
        Queue(w, 30);
        Assert.That(AmountOn(w, Yard), Is.EqualTo(0));
        AssertSingleLine(w, LineA, 30);
    }

    static void Queue(World w, int quantity)
    {
        var job = new IndustryJob(w.Part);
        job.InitialiseJob((ushort)quantity, false);
        Assert.That(IndustryTools.SetJobToFastest(w.Industry, job), Is.True);
    }

    static void AddOn(World w, string lineId, int quantity)
    {
        var job = new IndustryJob(w.Part);
        job.InitialiseJob((ushort)quantity, false);
        IndustryTools.AddJob(w.Industry, lineId, job);
    }

    static int AmountOn(World w, string lineId)
    {
        if (!w.Industry.ProductionLines.TryGetValue(lineId, out var line))
            return 0;
        return line.Jobs.Where(j => j.ItemGuid == w.Part.UniqueID).Sum(j => j.NumberOrdered);
    }

    static int JobCount(World w)
        => w.Industry.ProductionLines.Values.Sum(l => l.Jobs.Count);

    static void AssertSingleLine(World w, string lineId, int amount)
    {
        Assert.That(AmountOn(w, lineId), Is.EqualTo(amount));
        Assert.That(JobCount(w), Is.EqualTo(1));
        foreach (var id in new[] { LineA, LineB, Yard })
        {
            if (id != lineId)
                Assert.That(AmountOn(w, id), Is.EqualTo(0), id);
        }
    }

    sealed class World
    {
        public Entity Colony = null!;
        public CommanderDB HeadDb = null!;
        public ComponentDesign Part = null!;
        public IndustryAbilityDB Industry = null!;

        public static World Build(
            bool seatHead = true,
            int industryPoints = 0,
            int bRate = FastRate,
            bool includeB = true,
            bool includeYard = false)
        {
            var faction = FactionFactory.CreateFaction(Game, "Split-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var system = new StarSystem();
            system.Initialize(Game, "Split-" + Guid.NewGuid().ToString("N"), -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);

            info.Data.Unlock("iron");
            var iron = info.Data.CargoGoods.GetAny("iron")!;
            var part = new ComponentDesign
            {
                UniqueID = "split-part-" + Guid.NewGuid().ToString("N"),
                Name = "Widget",
                IndustryTypeID = "component-construction",
                ComponentMountType = ComponentMountType.ShipComponent,
                CargoTypeID = "general-storage",
                MassPerUnit = 1,
                VolumePerUnit = 1,
                IndustryPointCosts = Cost,
            };
            part.ResourceCosts["iron"] = 1;
            info.IndustryDesigns[part.UniqueID] = part;

            var planet = Entity.Create();
            system.AddEntity(planet, new List<BaseDataBlob>
            {
                new NameDB("Body"),
                new PositionDB(),
                MassVolumeDB.NewFromMassAndRadius_m(1e24, 6e6),
            });

            var lines = new Dictionary<string, IndustryAbilityDB.ProductionLine>
            {
                [LineA] = new()
                {
                    Name = "Factory A",
                    IndustryTypeRates = new() { ["component-construction"] = FastRate },
                },
            };
            if (includeB)
            {
                lines[LineB] = new()
                {
                    Name = "Factory B",
                    IndustryTypeRates = new() { ["component-construction"] = bRate },
                };
            }
            if (includeYard)
            {
                lines[Yard] = new()
                {
                    Name = "Yard",
                    IndustryTypeRates = new()
                    {
                        ["ship-assembly"] = 20,
                        ["component-construction"] = FastRate,
                    },
                };
            }

            var colony = Entity.Create(faction.Id);
            system.AddEntity(colony, new List<BaseDataBlob>
            {
                new NameDB("Factory Colony"),
                new ColonyInfoDB { PlanetEntity = planet },
                new CargoStorageDB("general-storage", 1e8),
                new IndustryAbilityDB(lines),
                new ActionQueueDB(),
            });
            if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            Assert.That(cargoStorageDB.AddCargoByUnit(iron, 200), Is.EqualTo(200));

            CommanderDB? headDb = null;
            if (seatHead)
            {
                var head = CommanderFactory.Create(system, faction.Id, new CommanderDB("Lee", 1, CommanderTypes.Civilian));
                ColonyAdminTestKit.AddHeadSeats(colony);
                Assert.That(IndustrySeat.Seat(colony, head, colony.StarSysDateTime), Is.Null);
                if (!head.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
                headDb = commanderDB;
                if (industryPoints > 0)
                    CommanderSkills.Grant(headDb, SkillDomain.Industry, industryPoints);
            }

            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            return new World
            {
                Colony = colony,
                HeadDb = headDb!,
                Part = part,
                Industry = industryAbilityDB,
            };
        }
    }
}
