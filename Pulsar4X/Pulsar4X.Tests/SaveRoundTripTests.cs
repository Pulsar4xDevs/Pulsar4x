using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

[TestFixture]
public class SaveRoundTripTests
{
    [Test]
    public void EarthColony_RoundTripsTheSavedGame()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        sol.UpdateActivityState();
        // The player's colony refines nothing by itself: ask for steel.
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>().First();
        var steel = new IndustryJob(colony.GetFactionOwner.Blob<FactionInfoDB>().IndustryDesigns["stainless-steel"]);
        steel.InitialiseJob(1000, false);
        Assert.That(IndustryTools.SetJobToFastest(colony.Blob<IndustryAbilityDB>(), steel), Is.True);
        game.TimePulse.TimeStep();

        var saved = TakeSnapshot(game);
        string steelType = SteelJobType(game);
        Assert.That(saved.Queues[sol.ID], Is.Not.Empty);
        Assert.That(saved.MinerUnitsPerDay, Is.GreaterThan(0));
        Assert.That(steelType, Is.Not.Empty);

        string json = Game.Save(game);

        var loaded = Game.Load(json);
        var after = TakeSnapshot(loaded);

        Assert.That(after.GlobalDate, Is.EqualTo(saved.GlobalDate));
        Assert.That(after.SystemDates, Is.EqualTo(saved.SystemDates));
        Assert.That(after.Entities, Is.EqualTo(saved.Entities));
        Assert.That(after.LocalHumanFactionId, Is.EqualTo(saved.LocalHumanFactionId));
        Assert.That(after.EntityIdCounter, Is.EqualTo(saved.EntityIdCounter));
        Assert.That(after.NextEntityId, Is.EqualTo(saved.NextEntityId));
        Assert.That(after.Queues, Is.EqualTo(saved.Queues));
        Assert.That(after.MinerUnitsPerDay, Is.EqualTo(saved.MinerUnitsPerDay));
        Assert.That(after.JumpDestinations, Is.EqualTo(saved.JumpDestinations));
        Assert.That(SteelJobType(loaded), Is.EqualTo(steelType));

        foreach (var (managerId, entries) in after.QueueEntities)
        {
            var manager = loaded.GlobalManagerDictionary[managerId];
            foreach (var entity in entries)
            {
                Assert.That(manager.TryGetEntityById(entity.Id, out var canonical), Is.True, $"queue entity {entity.Id} in {managerId}");
                Assert.That(ReferenceEquals(entity, canonical), Is.True, $"queue entity {entity.Id} in {managerId} is a copy");
            }
        }

        var loadedSol = loaded.Systems.Single(s => s.ID == "system-sol");
        Assert.That(loadedSol.ActivityState, Is.EqualTo(SystemActivityState.Background));

        loaded.Settings.EnforceSingleThread = true;
        loaded.TimePulse.TimeStep();

        int created = Entity.Create().Id;
        Assert.That(saved.EntityIds, Does.Not.Contain(created));
    }

    [Test]
    public void ColonyPowerHistory_RoundTripsTheSavedGame()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var colony = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Energy.ColonyPowerDB>().First();
        if (!colony.TryGetDataBlob<Pulsar4X.Energy.ColonyPowerDB>(out var power)) throw new KeyNotFoundException(nameof(Pulsar4X.Energy.ColonyPowerDB));
        var day0 = new DateTime(2100, 1, 1);
        power.RecordDay(new Pulsar4X.Energy.ColonyPowerSample(day0, 300, 400, 250, 0));
        power.RecordDay(new Pulsar4X.Energy.ColonyPowerSample(day0.AddDays(1), 320, 400, 320, 0));
        var saved = power.History.ToList();
        int colonyId = colony.Id;

        string json = Game.Save(game);
        var loaded = Game.Load(json);

        var loadedSol = loaded.Systems.Single(s => s.ID == "system-sol");
        Assert.That(loadedSol.TryGetEntityById(colonyId, out var loadedColony), Is.True);
        if (!loadedColony!.TryGetDataBlob<Pulsar4X.Energy.ColonyPowerDB>(out var colonyPowerDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Energy.ColonyPowerDB));
        Assert.That(colonyPowerDB.History, Is.EqualTo(saved));
    }

    [Test]
    public void PowerByPlantAndLoad_RoundTrips()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var colony = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Energy.ColonyPowerDB>().First();
        Assert.That(colony.TryGetDataBlob<Pulsar4X.Energy.ColonyPowerDB>(out var power), Is.True);
        var day0 = new DateTime(2100, 1, 1);
        power!.RecordDay(new Pulsar4X.Energy.ColonyPowerSample(day0, 300, 400, 250, 0,
            Made_kW: new Dictionary<string, double> { ["plant"] = 200 }, Used_kW: new Dictionary<int, double> { [1] = 50, [4] = 150 }));
        // Two days on: the day between is filled in half way.
        power.RecordDay(new Pulsar4X.Energy.ColonyPowerSample(day0.AddDays(2), 300, 400, 250, 0,
            Made_kW: new Dictionary<string, double> { ["plant"] = 300, ["new"] = 10 }, Used_kW: new Dictionary<int, double> { [1] = 60 }));
        var ship = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>().First();
        Assert.That(ship.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var plant), Is.True);
        plant!.PowerLog.Clear();
        plant.PowerLog.Add(new(day0, day0.AddHours(5), new(1, 2, 3, 4, 5, 6, 7, 8, 9)));

        var loadedSol = Game.Load(Game.Save(game)).Systems.Single(s => s.ID == "system-sol");
        Assert.That(loadedSol.TryGetEntityById(colony.Id, out var loadedColony) & loadedSol.TryGetEntityById(ship.Id, out var loadedShip), Is.True);
        Assert.That(loadedColony!.TryGetDataBlob<Pulsar4X.Energy.ColonyPowerDB>(out var loaded), Is.True);
        Assert.That(loaded!.History[^2].Made_kW, Is.EquivalentTo(new Dictionary<string, double> { ["plant"] = 250, ["new"] = 5 }));
        Assert.That(loaded.History[^2].Used_kW, Is.EquivalentTo(new Dictionary<int, double> { [1] = 55, [4] = 75 }));
        Assert.That(loadedShip!.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var loadedPlant), Is.True);
        Assert.That(loadedPlant!.PowerLog, Is.EqualTo(plant.PowerLog));
    }

    [Test]
    public void LaunchPadFuel_RoundTrips()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        // Earth's Spaceport pads (one per Spaceport launch pad).
        var colony = sol.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.LaunchComplexDB>()
            .First(c => (c.TryGetDataBlob<Pulsar4X.Ships.LaunchComplexDB>(out var launchComplexDB) ? launchComplexDB : throw new KeyNotFoundException(nameof(Pulsar4X.Ships.LaunchComplexDB))).LaunchQueue.Count > 0);
        int colonyId = colony.Id;
        if (!colony.TryGetDataBlob<Pulsar4X.Ships.LaunchComplexDB>(out var colonyLaunchComplexDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Ships.LaunchComplexDB));
        var pads = colonyLaunchComplexDB.Pads;
        Assert.That(pads.Count, Is.EqualTo(4), "the default Spaceport's 4 launch pads");
        foreach (var pad in pads.Values)
            pad.LaunchFuelId = "methalox";
        string picked = pads.Keys.Last();
        pads[picked].PickedFuelId = "hydrolox";

        string json = Game.Save(game);
        Assert.That(json, Does.Contain("\"LaunchFuelId\""));
        Assert.That(json, Does.Contain("\"PadCount\""), "the Spaceport design's pad count is saved");
        var loaded = Game.Load(json);
        var loadedColony = SolEntity(loaded, colonyId);
        if (!loadedColony.TryGetDataBlob<Pulsar4X.Ships.LaunchComplexDB>(out var loadedColonyLaunchComplexDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Ships.LaunchComplexDB));
        var loadedPads = loadedColonyLaunchComplexDB.Pads;
        Assert.That(loadedPads.Keys, Is.EquivalentTo(pads.Keys));
        Assert.That(loadedPads.Where(p => p.Key != picked).Select(p => p.Value.LaunchFuel), Is.All.EqualTo("methalox"));
        Assert.That(loadedPads[picked].LaunchFuel, Is.EqualTo("hydrolox"), "picked for that pad alone");
    }

    static Entity SolEntity(Game game, int id)
    {
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        Assert.That(sol.TryGetEntityById(id, out var entity), Is.True);
        return entity!;
    }

    [Test]
    public void EarthColony_LoadAcceptReadsTheHumanFaction()
    {
        var game = BuildEarth();
        var before = game.Factions[game.LocalHumanFactionId];
        Assert.That(before.TryGetDataBlob<FactionInfoDB>(out var savedInfo), Is.True);
        savedInfo!.KnownSystems.Add("system-sol");
        string json = Game.Save(game);

        string? known = null;
        var loaded = Game.Load(json, candidate =>
        {
            Assert.That(candidate.Factions.TryGetValue(candidate.LocalHumanFactionId, out var faction), Is.True);
            Assert.That(faction!.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
            Assert.That(info!.KnownSystems, Is.EqualTo(new List<string> { "system-sol" }));
            known = info.KnownSystems[0];
            Assert.That(candidate.Systems.Any(system => system.ID == known), Is.True);
        });

        Assert.That(known, Is.EqualTo("system-sol"));
        Assert.That(loaded.Systems.Single(system => system.ID == "system-sol").ActivityState, Is.EqualTo(SystemActivityState.Background));
    }

    [Test]
    public void LoadAcceptThrow_RestoresTheIdCounters()
    {
        var game = BuildEarth();
        string json = Game.Save(game);
        game.EntityIDCounter = 7;
        game.NextEntityID = 11;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            Game.Load(json, _ => throw new InvalidOperationException("rejected")));

        Assert.That(ex!.Message, Is.EqualTo("rejected"));
        Assert.That(game.EntityIDCounter, Is.EqualTo(7), "a rejected load leaves the held game's counters alone");
        Assert.That(game.NextEntityID, Is.EqualTo(11));
        Assert.That(Game.Current, Is.SameAs(game), "and the held game stays the current one on this thread");
    }

    [Test]
    public void FleetGoal_SurvivesSaveAndLoad()
    {
        var game = BuildEarth();
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var fleet = FleetFactory.Create(sol, game.LocalHumanFactionId, "Survey");
        var goal = new Goal(GoalType.SurveyStanding)
        {
            Name = "Survey the belt",
            Status = GoalStatus.Active,
            TargetEntityID = 42,
            ParentGoalId = "parent-goal",
            Message = "two rocks left",
            CargoId = "methalox",
            SourceEntityId = 5,
            DestEntityId = 9,
            UnitShare = 100,
            SupplyMode = SupplyMode.Stockpile,
            Weight = 0.8f,
            PlayerCancelled = true,
        };
        var savedGoals = new GoalsDB { ActiveGoal = goal, GivenGoal = goal };
        var remembered = savedGoals.Remember(MemoryKind.RouteClosed, new DateTime(2100, 1, 1), 5, 9, "methalox");
        fleet.SetDataBlob(savedGoals);

        string json = Game.Save(game);
        var loaded = Game.Load(json);
        var loadedSol = loaded.Systems.Single(s => s.ID == "system-sol");

        Assert.That(loadedSol.TryGetEntityById(fleet.Id, out var loadedFleet), Is.True);
        Assert.That(loadedFleet.TryGetDataBlob<GoalsDB>(out var goals), Is.True);
        Assert.That(goals!.ActiveGoal, Is.SameAs(goals.GivenGoal));
        var entry = goals.Memory!.Find(MemoryKind.RouteClosed, 5, 9, "methalox")!;
        Assert.That(entry.Strength, Is.EqualTo(remembered.Strength));
        Assert.That(entry.At, Is.EqualTo(remembered.At));
        Assert.That(entry.Times, Is.EqualTo(1));
        var back = goals.GivenGoal!;
        Assert.That(back.Id, Is.EqualTo(goal.Id));
        Assert.That(back.ParentGoalId, Is.EqualTo("parent-goal"));
        Assert.That(back.Type, Is.EqualTo(GoalType.SurveyStanding));
        Assert.That(back.TargetEntityID, Is.EqualTo(42));
        Assert.That(back.CargoId, Is.EqualTo("methalox"));
        Assert.That(back.SourceEntityId, Is.EqualTo(5));
        Assert.That(back.DestEntityId, Is.EqualTo(9));
        Assert.That(back.UnitShare, Is.EqualTo(100));
        Assert.That(back.SupplyMode, Is.EqualTo(SupplyMode.Stockpile));
        Assert.That(back.Weight, Is.EqualTo(0.8f));
        Assert.That(back.Name, Is.EqualTo("Survey the belt"));
        Assert.That(back.Status, Is.EqualTo(GoalStatus.Active));
        Assert.That(back.Message, Is.EqualTo("two rocks left"));
        Assert.That(back.PlayerCancelled, Is.True);
    }

    sealed class Snapshot
    {
        public DateTime GlobalDate;
        public Dictionary<string, DateTime> SystemDates = new();
        public Dictionary<string, string> Entities = new();
        public HashSet<int> EntityIds = new();
        public int LocalHumanFactionId;
        public int EntityIdCounter;
        public int NextEntityId;
        public Dictionary<string, List<string>> Queues = new();
        public Dictionary<string, List<Entity>> QueueEntities = new();
        public int MinerUnitsPerDay;
        public Dictionary<int, int> JumpDestinations = new();
    }

    static Snapshot TakeSnapshot(Game game)
    {
        var shot = new Snapshot
        {
            GlobalDate = game.TimePulse.GameGlobalDateTime,
            LocalHumanFactionId = game.LocalHumanFactionId,
            EntityIdCounter = game.EntityIDCounter,
            NextEntityId = game.NextEntityID,
            MinerUnitsPerDay = MinerUnits(game),
        };

        foreach (var system in game.Systems)
            shot.SystemDates[system.ID] = system.StarSysDateTime;

        foreach (var manager in game.GlobalManagerDictionary.Values)
        {
            var rows = new List<string>();
            foreach (var entity in manager.GetFilteredEntities(EntityFilter.Friendly, game.GameMasterFaction.Id).OrderBy(e => e.Id))
            {
                shot.EntityIds.Add(entity.Id);
                var types = manager.GetAllDataBlobTypesForEntity(entity.Id)
                    .Select(type => type.FullName ?? type.Name)
                    .OrderBy(name => name);
                rows.Add(entity.Id + ":" + string.Join(",", types));

                if (entity.TryGetDataBlob<JumpPointDB>(out var jump))
                    shot.JumpDestinations[entity.Id] = jump.DestinationId;
            }
            shot.Entities[manager.ManagerID] = string.Join("|", rows);

            // The queue is time-ordered, and equal times keep their saved order across a load
            // (TimeQueue rebuilds with a stable sort). Compare the sequence exactly.
            var names = new List<string>();
            var entities = new List<Entity>();
            foreach (var entry in manager.ManagerSubpulses.InstanceProcessorsQueue)
            {
                var (processor, entity) = entry.Item;
                names.Add(entry.Time.ToString("O") + " " + processor + ":" + entity.Id);
                entities.Add(entity);
            }
            shot.Queues[manager.ManagerID] = names;
            shot.QueueEntities[manager.ManagerID] = entities;
        }

        return shot;
    }

    static string SteelJobType(Game game)
    {
        foreach (var manager in game.GlobalManagerDictionary.Values)
        {
            foreach (var ability in manager.GetAllDataBlobsOfType<IndustryAbilityDB>())
            {
                foreach (var line in ability.ProductionLines.Values)
                {
                    foreach (var job in line.Jobs)
                    {
                        if (job.ItemGuid == "stainless-steel" && !string.IsNullOrEmpty(job.TypeID))
                            return job.TypeID;
                    }
                }
            }
        }
        throw new InvalidOperationException("The stainless-steel job has no industry type.");
    }

    static int MinerUnits(Game game)
    {
        var faction = game.Factions[game.LocalHumanFactionId];
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            throw new InvalidOperationException("The human faction has no faction info.");
        return info.ComponentDesigns["default-design-asteroid-miner"].GetAttribute<AsteroidMinerAtb>().UnitsPerDay;
    }

    static Game BuildEarth()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        game.LocalHumanFactionId = player.Id;

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;

        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);
        return game;
    }
}
