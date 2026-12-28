using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

[TestFixture]
public class LodeMiningTests
{
    [Test]
    public void PlacedFaction_HasOneMiner_AtCeres_AndNoColony()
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
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.KnownSystems.Add("system-sol");

        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var ceres = NameLookup.GetFirstEntityWithName(sol, "Ceres");
        var owner = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Lode Mining");
        var survey = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Strata Survey");

        if (!owner.TryGetDataBlob<FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(ownerFactionInfoDB.Colonies, Is.Empty);
        Assert.That(FactionStanceRules.CanTrade(game, player.Id, owner.Id), Is.True);
        Assert.That(FactionStanceRules.CanTrade(game, survey.Id, owner.Id), Is.True);
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Stances.ContainsKey(game.GameMasterFaction.Id), Is.False);

        var ships = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Where(s => s.FactionOwnerID == owner.Id)
            .ToList();
        Assert.That(ships, Has.Count.EqualTo(1));

        var ship = ships[0];
        if (!ship.TryGetDataBlob<NameDB>(out var shipNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(shipNameDB.GetName(owner.Id), Is.EqualTo("Prospector"));
        Assert.That(ship.HasDataBlob<AsteroidMineAbilityDB>(), Is.True);
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.Parent, Is.EqualTo(ceres));

        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(sol.TryGetEntityById(info.CommanderID, out var captain), Is.True);
        Assert.That(captain!.FactionOwnerID, Is.EqualTo(owner.Id));
        if (!captain.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(commanderDB.Type, Is.EqualTo(CommanderTypes.Navy));

        var fleet = sol.GetAllEntitiesWithDataBlob<FleetDB>()
            .Single(f => f.FactionOwnerID == owner.Id);
        if (!fleet.TryGetDataBlob<NameDB>(out var fleetNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(fleetNameDB.DefaultName, Is.EqualTo("Mining Flight"));
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        Assert.That(fleetDB.FlagShipID, Is.EqualTo(ship.Id));
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        Assert.That(fleetFleetDB.GetChildren(), Is.EquivalentTo(new[] { ship }));
    }
}
