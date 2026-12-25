using System;
using System.Collections.Generic;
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
using Pulsar4X.Interfaces;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Industry head Industry XP: 1 per completed factory job (the whole batch), capped at 10 per head per game day.
/// </summary>
[TestFixture]
public class IndustryHeadXpTests
{
    const string FactoryId = "factory-line";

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
    public void GrantForCompletedJob_SeatedHead_GetsOneIndustryXp()
    {
        var w = World.Build();
        Assert.That(IndustrySeat.GrantForCompletedJob(w.Colony, w.Colony.StarSysDateTime), Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(1));
        Assert.That(w.HeadDb.Experience, Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Trade), Is.EqualTo(0));
    }

    [Test]
    public void GrantForCompletedJob_NoHead_IsANoOp()
    {
        var w = World.Build(seatHead: false);
        Assert.That(IndustrySeat.GrantForCompletedJob(w.Colony, w.Colony.StarSysDateTime), Is.EqualTo(0));
    }

    [Test]
    public void GrantForCompletedJob_DailyCap_IsTenPerHead_AndResetsNextDay()
    {
        var w = World.Build();
        var day1 = w.Colony.StarSysDateTime;
        int granted = 0;
        for (int i = 0; i < 15; i++)
            granted += IndustrySeat.GrantForCompletedJob(w.Colony, day1.AddHours(i));
        Assert.That(granted, Is.EqualTo(IndustrySeat.JobXpDailyCap));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(10));

        Assert.That(IndustrySeat.GrantForCompletedJob(w.Colony, day1.AddDays(1)), Is.EqualTo(1));
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(11));
    }

    [Test]
    public void ConstructStuff_CompletingAFactoryJob_GrantsTheIndustryHead()
    {
        var w = World.Build();
        QueueOne(w, quantity: 1);
        IndustryTools.ConstructStuff(w.Colony);
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(1));
        Assert.That(Jobs(w), Is.Empty, "the one-item job left the line");
    }

    [Test]
    public void ConstructStuff_AMultiItemJob_GrantsOnceWhenTheBatchFinishes()
    {
        var w = World.Build();
        QueueOne(w, quantity: 3);
        // The line's rate is high enough that one daily pass can finish several 1-point items.
        IndustryTools.ConstructStuff(w.Colony);
        Assert.That(Jobs(w), Is.Empty, "the three-item job finished in one pass");
        Assert.That(CommanderSkills.Get(w.HeadDb, SkillDomain.Industry), Is.EqualTo(1),
            "one XP for the completed job, not one per item");
    }

    [Test]
    public void ConstructStuff_NoHead_GrantsNothing()
    {
        var w = World.Build(seatHead: false);
        QueueOne(w, quantity: 1);
        IndustryTools.ConstructStuff(w.Colony);
        Assert.That(Jobs(w), Is.Empty, "the job still finishes");
    }

    static void QueueOne(World w, int quantity)
    {
        var job = new IndustryJob(w.Part);
        job.InitialiseJob((ushort)quantity, false);
        if (!w.Colony.TryGetDataBlob<IndustryAbilityDB>(out var industryAbilityDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        Assert.That(IndustryTools.SetJobToFastest(industryAbilityDB, job), Is.True);
    }

    static List<IndustryJob> Jobs(World w)
        => (w.Colony.TryGetDataBlob<IndustryAbilityDB>(out var colonyIndustryAbilityDB) ? colonyIndustryAbilityDB : throw new KeyNotFoundException(nameof(IndustryAbilityDB))).ProductionLines[FactoryId].Jobs;

    sealed class World
    {
        public Entity Colony = null!;
        public CommanderDB HeadDb = null!;
        public ComponentDesign Part = null!;

        public static World Build(bool seatHead = true)
        {
            var faction = FactionFactory.CreateFaction(Game, "IndXp-" + Guid.NewGuid().ToString("N"));
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var system = new StarSystem();
            system.Initialize(Game, "IndXp-" + Guid.NewGuid().ToString("N"), -1);
            system.SetActivityStateInternal(SystemActivityState.Stasis);

            info.Data.Unlock("iron");
            var iron = info.Data.CargoGoods.GetAny("iron")!;
            var part = new ComponentDesign
            {
                UniqueID = "xp-part-" + Guid.NewGuid().ToString("N"),
                Name = "Widget",
                IndustryTypeID = "component-construction",
                ComponentMountType = ComponentMountType.ShipComponent,
                CargoTypeID = "general-storage",
                MassPerUnit = 1,
                VolumePerUnit = 1,
                IndustryPointCosts = 1,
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
                [FactoryId] = new()
                {
                    Name = "Factory",
                    IndustryTypeRates = new() { ["component-construction"] = 100 },
                },
            };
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
            Assert.That(cargoStorageDB.AddCargoByUnit(iron, 20), Is.EqualTo(20));

            CommanderDB? headDb = null;
            if (seatHead)
            {
                var head = CommanderFactory.Create(system, faction.Id, new CommanderDB("Lee", 1, CommanderTypes.Civilian));
                ColonyAdminTestKit.AddHeadSeats(colony);
                Assert.That(IndustrySeat.Seat(colony, head, colony.StarSysDateTime), Is.Null);
                if (!head.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
                headDb = commanderDB;
            }

            return new World { Colony = colony, HeadDb = headDb!, Part = part };
        }
    }
}
