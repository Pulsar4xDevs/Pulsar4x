using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// GetSOIParentEntity returns null, not a NullReferenceException, for an entity that is null,
/// never added, parentless, or removed. Clicking a missile the engine had already removed
/// crashed the orbital debug window here.
/// </summary>
[TestFixture]
public class SoiParentEntityTests
{
    [Test]
    public void NullInvalidParentlessAndRemovedEntities_HaveNoParent()
    {
        var (_, sol) = LoadSol();
        var planet = sol.GetAllEntitiesWithDataBlob<OrbitDB>()
            .First(body => (body.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB))).Parent != null);
        var star = sol.GetAllEntitiesWithDataBlob<StarInfoDB>().First();

        Entity? none = null;
        Assert.That(none.GetSOIParentEntity(), Is.Null, "null entity");
        Assert.That(Entity.InvalidEntity.GetSOIParentEntity(), Is.Null, "entity with no manager");
        Assert.That(star.GetSOIParentEntity(), Is.Null, "the star has no parent");
        Assert.That(planet.GetSOIParentEntity(), Is.Not.Null, "a planet has a parent");

        var missile = Entity.Create();
        var pos = new PositionDB();
        sol.AddEntity(missile, new BaseDataBlob[]
        {
            pos,
            MassVolumeDB.NewFromMassAndRadius_m(100, 1),
            new NameDB("missile"),
        });
        pos.SetParent(planet);
        pos.RelativePosition = new Vector3(1e7, 0, 0);
        Assert.That(missile.GetSOIParentEntity(), Is.EqualTo(planet));

        missile.Destroy();
        Assert.That(missile.GetSOIParentEntity(), Is.Null, "tagged for removal");

        sol.RemoveTaggedEntitys();
        Assert.That(sol.TryGetEntityById(missile.Id, out _), Is.False);
        Assert.That(missile.GetSOIParentEntity(), Is.Null, "removed from the system");
    }

    static (Game game, StarSystem sol) LoadSol()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        return (game, game.Systems.Single(system => system.ID == "system-sol"));
    }
}
