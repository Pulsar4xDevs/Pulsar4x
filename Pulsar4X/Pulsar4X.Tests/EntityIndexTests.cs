using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// EntityManager.GetAllEntitiesWithDataBlob keeps a per-type index; its answers stay exactly the full scan's, in the
/// same order, through datablob and entity changes.
/// </summary>
[TestFixture]
public class EntityIndexTests
{
    static Game EarlyTechGame()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678));
        Assert.That(created, Is.Not.Null);
        return created!.Value.game;
    }

    static void AssertSame<T>(EntityManager manager, string when) where T : BaseDataBlob
    {
        var indexed = manager.GetAllEntitiesWithDataBlob<T>().Select(e => e.Id).ToArray();
        var scanned = manager.ScanEntitiesWithDataBlob<T>().Select(e => e.Id).ToArray();
        Assert.That(indexed, Is.EqualTo(scanned), $"{typeof(T).Name} {when}: same entities, same order");
        // Asked again (from the index now), still the same.
        Assert.That(manager.GetAllEntitiesWithDataBlob<T>().Select(e => e.Id).ToArray(), Is.EqualTo(scanned), $"{typeof(T).Name} {when}, again");
    }

    static void AssertAll(EntityManager manager, string when)
    {
        AssertSame<SensorProfileDB>(manager, when);
        AssertSame<EnergyGenAbilityDB>(manager, when);
        AssertSame<PositionDB>(manager, when);
        AssertSame<OrbitDB>(manager, when);
        AssertSame<ShipInfoDB>(manager, when);
        AssertSame<NameDB>(manager, when);
        AssertSame<SensorAbilityDB>(manager, when);
    }

    [Test]
    public void TheIndex_MatchesTheFullScan_InOrder_ThroughChanges()
    {
        var game = EarlyTechGame();
        var sol = game.Systems.OrderByDescending(s => s.GetAllEntites().Count).First();
        Assert.That(sol.GetAllEntitiesWithDataBlob<SensorProfileDB>(), Is.Not.Empty);
        AssertAll(sol, "at the start");

        // A datablob removed from one entity and set on another.
        var body = sol.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Last();
        if (!body.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        body.RemoveDataBlob<SensorProfileDB>();
        AssertAll(sol, "after a datablob was removed");
        body.SetDataBlob(profile);
        AssertAll(sol, "after it was set again (now last in its store)");

        // Entities added, one removed (its slot is reused by the next one added).
        var a = Entity.Create();
        sol.AddEntity(a, new BaseDataBlob[] { new NameDB("index test a") });
        var b = Entity.Create();
        sol.AddEntity(b, new BaseDataBlob[] { new NameDB("index test b") });
        AssertAll(sol, "after entities were added");
        a.Destroy();
        sol.RemoveTaggedEntitys();
        AssertAll(sol, "after an entity was removed");
        var c = Entity.Create();
        sol.AddEntity(c, new BaseDataBlob[] { new NameDB("index test c") });
        AssertAll(sol, "after the freed slot was reused");

        // The game runs: whatever the processors change, the answers stay the scan's.
        for (int i = 0; i < 24; i++)
            game.TimePulse.TimeStep();
        foreach (var system in game.Systems)
            AssertAll(system, "after 24 time steps in " + system.ID);
    }

    [Test]
    public void TheList_IsTheCallersOwn()
    {
        var game = EarlyTechGame();
        var sol = game.Systems.OrderByDescending(s => s.GetAllEntites().Count).First();
        var first = sol.GetAllEntitiesWithDataBlob<SensorProfileDB>();
        int count = first.Count;
        first.Clear();
        Assert.That(sol.GetAllEntitiesWithDataBlob<SensorProfileDB>(), Has.Count.EqualTo(count), "clearing a returned list changes nothing");
    }
}
