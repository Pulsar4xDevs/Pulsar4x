using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

[TestFixture]
public class MarsColonyTests
{
    [Test]
    public void PlayerMarsOutpost_IsOwnedByTheStartFaction_AndSupported()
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

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);

        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(
            game, player, species, sol, earth, store.Colonies["colony-earth"]);
        ColonyFactory.PlacePlayerColonies(game, store, player, species, "colony-earth");

        var mars = NameLookup.GetFirstEntityWithName(sol, "Mars");
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == mars);

        Assert.That(colony.FactionOwnerID, Is.EqualTo(player.Id));
        if (!colony.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.EqualTo("Mars HQ"));
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyColonyInfoDB.Population[species.Id], Is.EqualTo(1000));
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(playerFactionInfoDB.Colonies, Does.Contain(colony));

        if (!colony.TryGetDataBlob<InfrastructureDB>(out var infra)) throw new KeyNotFoundException(nameof(InfrastructureDB));
        Assert.That(infra.CapacityProvided, Is.GreaterThan(0));
        Assert.That(infra.Efficiency, Is.EqualTo(1.0));
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(
            componentInstancesDB.GetPopulationSupportValue(mars),
            Is.GreaterThanOrEqualTo(4000));

        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var techs = factionInfoDB2.Data.Techs;
        Assert.That(techs["tech-infra-gravity-min-extension"].Level, Is.EqualTo(1));
    }
}
