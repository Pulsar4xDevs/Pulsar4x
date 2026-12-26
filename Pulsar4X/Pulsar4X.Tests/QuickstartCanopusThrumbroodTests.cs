using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Tests;

/// <summary>
/// Quickstart (Early Tech Start) and Warp Tech Start as shipped: Canopus with Arrakis and its spice 8 jumps from Sol, and
/// the Thrumbrood nest (a queen and three larvae) in a procedural system 3 jumps from Sol, seeded when that system is
/// first built (ThrumbroodStart). Each game is made as the Quickstart makes it (BuildQuickstartRequest, CreateGameCore).
/// </summary>
[TestFixture]
[NonParallelizable]
public class QuickstartCanopusThrumbroodTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const int Seed = 12345678;

    static (Game Game, Entity Player) Quickstart(string scenario, int seed = Seed)
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), seed));
        Assert.That(result, Is.Not.Null);
        result!.Value.game.Settings.EnforceSingleThread = true;
        return (result.Value.game, result.Value.faction);
    }

    static Entity Brood(Game game) => game.Factions.Values.Single(f => f.HasDataBlob<ThrumbroodFactionDB>());

    static List<Entity> Creatures(Game game) => game.Systems
        .SelectMany(s => s.GetAllEntitiesWithDataBlob<ThrumbroodDB>())
        .Where(e => e.IsValid)
        .OrderBy(e => e.Id)
        .ToList();

    /// <summary>Builds the nest's system as a survey reveal would (between steps) and returns it.</summary>
    static StarSystem BuildNest(Game game)
    {
        if (!Brood(game).TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        int nest = thrumbroodFactionDB.NestStar!.Value;
        game.Galaxy!.RequestBuild(nest);
        game.Galaxy.RunPendingBuilds();
        return game.Galaxy.SystemFor(nest)!;
    }

    static void RunDays(Game game, int days)
    {
        var target = game.TimePulse.GameGlobalDateTime.AddDays(days);
        for (int step = 0; step < 50 * days && game.TimePulse.GameGlobalDateTime < target; step++)
        {
            game.TimePulse.TimeStep(target);
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.Report);
        }
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(target));
    }

    [TestCase(EarlyTech)]
    [TestCase(WarpTechStart)]
    public void Canopus_WithArrakisAndItsSpice_IsEightJumpsFromSol(string scenario)
    {
        var (game, player) = Quickstart(scenario);
        var graph = game.Galaxy!.Graph;
        int sol = graph.Anchor("system-sol").Id, canopus = graph.Anchor("system-canopus").Id;
        Assert.That(graph.JumpsBetween(sol, canopus, 30), Is.EqualTo(8));
        Assert.That(graph.LinksOf(canopus), Has.Count.EqualTo(1), "a dead end off the star 7 jumps out");
        Assert.That(graph.JumpsBetween(sol, graph.LinksOf(canopus)[0], 30), Is.EqualTo(7));

        var system = game.Systems.Single(s => s.ManagerID == "system-canopus");
        Assert.That(game.Galaxy.GraphIdOf(system), Is.EqualTo(canopus));
        var arrakis = NameLookup.GetFirstEntityWithName(system, "Arrakis");
        if (!arrakis.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(systemBodyInfoDB.BodyType, Is.EqualTo(BodyType.Terrestrial));
        int spice = game.StartingGameData.Minerals[Spice.MineralId].ID;
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(mineralsDB.Minerals[spice].Amount.Actual, Is.GreaterThan(0));
        var withSpice = game.Systems
            .SelectMany(s => s.GetAllEntitiesWithDataBlob<MineralsDB>())
            .Where(b => (b.TryGetDataBlob<MineralsDB>(out var bMineralsDB) ? bMineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals.ContainsKey(spice))
            .Select(b => b.GetDefaultName());
        Assert.That(withSpice, Is.EqualTo(new[] { "Arrakis" }));

        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.KnownSystems, Does.Not.Contain(system.ID), "unknown until a ship jumps in");
        Assert.That(game.Galaxy.BuiltIds, Has.All.LessThan(0), "only the pre-made systems are built at the start");
    }

    [TestCase(EarlyTech)]
    [TestCase(WarpTechStart)]
    public void Thrumbrood_NestIsThreeJumpsFromSol_AndSeededOnlyWhenItsSystemIsBuilt(string scenario)
    {
        var (game, _) = Quickstart(scenario);
        var brood = Brood(game);
        if (!brood.TryGetDataBlob<ThrumbroodFactionDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(brood.GetDefaultName(), Is.EqualTo("The Thrumbrood"));
        var graph = game.Galaxy!.Graph;
        int nest = db.NestStar!.Value;
        Assert.That(nest, Is.GreaterThanOrEqualTo(0), "a procedural star, not a pre-made system");
        Assert.That(db.Settings.MinStartJumps, Is.EqualTo(3), "the scenario's ThrumbroodJumps");
        Assert.That(graph.JumpsBetween(graph.Anchor("system-sol").Id, nest, 30), Is.EqualTo(3), "at least three, and this galaxy has a star at three");
        Assert.That(Creatures(game), Is.Empty, "nothing until the nest's system is built; Sol starts quiet");

        var system = BuildNest(game);
        Assert.That(db.NestStar, Is.Null, "seeded once");
        var creatures = Creatures(game);
        Assert.That(creatures, Has.Count.EqualTo(4), "a queen and three larvae");
        Assert.That(creatures.All(c => c.Manager == system), Is.True, "all in the nest's system, none in Sol");
        var queen = ThrumbroodFactory.QueenIn(system, brood.Id);
        Assert.That(queen, Is.Not.Null);
        Assert.That(creatures.Count(c => (c.TryGetDataBlob<ThrumbroodDB>(out var thrumbroodDB) ? thrumbroodDB : throw new KeyNotFoundException(nameof(ThrumbroodDB))).IsQueen), Is.EqualTo(1));
        if (!brood.TryGetDataBlob<FactionInfoDB>(out var broodFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(broodFactionInfoDB.KnownSystems, Does.Contain(system.ID));

        var projector = new GameProjector(game);
        foreach (var creature in creatures)
        {
            Assert.That(creature.FactionOwnerID, Is.EqualTo(brood.Id));
            if (!creature.TryGetDataBlob<ShipInfoDB>(out var ship)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            Assert.That(ship.Design, Is.Not.Null);
            if (!creature.TryGetDataBlob<ThrumbroodDB>(out var creatureDB)) throw new KeyNotFoundException(nameof(ThrumbroodDB));
            Assert.That(creatureDB.Stage, Is.EqualTo(creatureDB.IsQueen ? db.Settings.StageCount : 1), "the queen starts full size (slice G)");
            if (!creature.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var parent = positionDB.Parent;
            Assert.That(parent, Is.Not.Null);
            Assert.That(parent!.Manager, Is.EqualTo(system));
            Assert.That(creature.HasDataBlob<OrbitDB>() || creature.HasDataBlob<OrbitUpdateOftenDB>(), Is.True, creature.GetDefaultName());
            var view = projector.ProjectEntity(creature, brood.Id).GetView<ShipView>()!;
            Assert.That((view.CommanderPortraitRole, view.CommanderPortraitSpecies),
                Is.EqualTo((creature == queen ? "queen" : "stage-1", "thrumbrood")));
        }
    }

    [TestCase(EarlyTech)]
    [TestCase(WarpTechStart)]
    public void BothStarts_RunAMonth_WithTheNestBuilt(string scenario)
    {
        var (game, _) = Quickstart(scenario);
        RunDays(game, 3);
        var system = BuildNest(game);
        RunDays(game, 31);

        var creatures = Creatures(game);
        Assert.That(creatures, Is.Not.Empty);
        Assert.That(creatures.All(c => c.Manager == system), Is.True);
        Assert.That(ThrumbroodFactory.QueenIn(system, Brood(game).Id), Is.Not.Null);
        Assert.That(game.Systems.Single(s => s.ManagerID == "system-sol").GetAllEntitiesWithDataBlob<ThrumbroodDB>(), Is.Empty);
    }

    [Test]
    public void TheNest_IsTheSameForASeed_AndSurvivesASaveBeforeItIsBuilt()
    {
        var (a, _) = Quickstart(EarlyTech);
        var (b, _) = Quickstart(EarlyTech);
        string Describe(Game game) => string.Join("; ", Creatures(game).Select(c =>
            $"{c.GetDefaultName()} @ {(c.TryGetDataBlob<PositionDB>(out var cPositionDB) ? cPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).Parent!.GetDefaultName()} {(c.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).RelativePosition}"));

        string save = Game.Save(a);
        var (loaded, _) = GameSetup.LoadSaveJson(save);
        loaded.Settings.EnforceSingleThread = true;
        if (!Brood(loaded).TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        if (!Brood(a).TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB2)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(thrumbroodFactionDB.NestStar, Is.EqualTo(thrumbroodFactionDB2.NestStar));

        BuildNest(a);
        BuildNest(b);
        BuildNest(loaded);
        Assert.That(Describe(a), Is.Not.Empty);
        Assert.That(Describe(b), Is.EqualTo(Describe(a)));
        Assert.That(Describe(loaded), Is.EqualTo(Describe(a)));

        var (other, _) = Quickstart(EarlyTech, 77);
        if (!Brood(other).TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB3)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        Assert.That(thrumbroodFactionDB3.NestStar, Is.Not.Null);
    }
}
