using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

[TestFixture]
public class CeresSurveyTests
{
    [Test]
    public void PlacedFaction_HasOneGeoSurveyShip_AndNoColony()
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

        var owner = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Strata Survey");
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var ownerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(ownerFactionInfoDB.Colonies, Is.Empty);
        Assert.That(FactionStanceRules.CanTrade(game, player.Id, owner.Id), Is.True);

        var luna = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        Assert.That(FactionStanceRules.CanTrade(game, luna.FactionOwnerID, owner.Id), Is.True);
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB2.Stances.ContainsKey(game.GameMasterFaction.Id), Is.False);

        var ships = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Where(s => s.FactionOwnerID == owner.Id)
            .ToList();
        Assert.That(ships, Has.Count.EqualTo(1));

        var ship = ships[0];
        if (!ship.TryGetDataBlob<NameDB>(out var shipNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(shipNameDB.GetName(owner.Id), Is.EqualTo("Pathfinder"));
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        Assert.That(geoSurveyAbilityDB.Speed, Is.EqualTo(2u));
        Assert.That(ship.HasDataBlob<JPSurveyAbilityDB>(), Is.False);
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.Parent, Is.EqualTo(ceres));

        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        Assert.That(sol.TryGetEntityById(info.CommanderID, out var captain), Is.True);
        Assert.That(captain!.FactionOwnerID, Is.EqualTo(owner.Id));
        if (!captain.TryGetDataBlob<CommanderDB>(out var commanderDB)) throw new KeyNotFoundException(nameof(CommanderDB));
        Assert.That(commanderDB.Type, Is.EqualTo(CommanderTypes.Navy));
        if (!owner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB3.Commanders, Does.Contain(captain));

        var fleet = sol.GetAllEntitiesWithDataBlob<FleetDB>()
            .Single(f => f.FactionOwnerID == owner.Id);
        if (!fleet.TryGetDataBlob<NameDB>(out var fleetNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(fleetNameDB.DefaultName, Is.EqualTo("Survey Flight"));
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        Assert.That(fleetDB.FlagShipID, Is.EqualTo(ship.Id));
        if (!fleet.TryGetDataBlob<FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        Assert.That(fleetFleetDB.GetChildren(), Is.EquivalentTo(new[] { ship }));
    }

    [Test]
    public void PlacedCharts_AreStratas_OnTheDepot_AndLodeCanBuyOne()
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
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        playerFactionInfoDB.KnownSystems.Add("system-sol");

        ColonyFactory.PlaceOwnedColonies(game, store, player, store.Species["species-human"]);
        FactionFactory.PlaceFactions(game, store);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var strata = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.SurveyFactionName);
        var lode = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.MiningFactionName);
        var depotFaction = game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var nameDB2) ? nameDB2 : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == CeresStart.DepotFactionName);
        var depot = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.FactionOwnerID == depotFaction.Id);

        // Mining Flight's standing job buys one chart while it is placed.
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var strataFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(strataFactionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds + CeresStart.ChartAsk));
        if (!lode.TryGetDataBlob<FactionInfoDB>(out var lodeFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(lodeFactionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds - CeresStart.ChartAsk));

        if (!depot.TryGetDataBlob<LogiBaseDB>(out var logiBaseDB)) throw new KeyNotFoundException(nameof(LogiBaseDB));
        var charts = logiBaseDB.Intel.Values
            .Where(row => row.Kind == IntelKind.Geo && row.ForSale)
            .ToList();
        Assert.That(charts, Has.Count.EqualTo(CeresStart.ChartCount));

        int lodeOwned = 0;
        foreach (var row in charts)
        {
            Assert.That(row.Ask, Is.EqualTo(CeresStart.ChartAsk));
            Assert.That(IntelBook.SellerOf(depot, row), Is.EqualTo(strata.Id));
            Assert.That(int.TryParse(row.Subject, out int bodyId), Is.True);
            Assert.That(sol.TryGetEntityById(bodyId, out var body), Is.True);
            if (!body!.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            Assert.That(geo.IsSurveyComplete(strata.Id), Is.True);
            Assert.That(geo.IsSurveyComplete(depotFaction.Id), Is.False);
            if (geo.IsSurveyComplete(lode.Id))
                lodeOwned++;
            if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
            var deposit = mineralsDB.Minerals.Values.First();
            if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(deposit.Amount.GetAccess(factionInfoDB.FactionMask), Is.EqualTo(AccessLevel.Full), "an L2 chart is exact");
            if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var depotFactionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(deposit.Amount.GetAccess(depotFactionFactionInfoDB.FactionMask), Is.EqualTo(AccessLevel.None));
            if (!geo.IsSurveyComplete(lode.Id))
            {
                if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB2)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                Assert.That(deposit.Amount.GetAccess(factionInfoDB2.FactionMask), Is.EqualTo(AccessLevel.None));
            }
        }
        Assert.That(lodeOwned, Is.EqualTo(1));

        var bought = charts.First(row =>
        {
            Assert.That(int.TryParse(row.Subject, out int id), Is.True);
            Assert.That(sol.TryGetEntityById(id, out var body), Is.True);
            if (!body!.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
            return !geoSurveyableDB.IsSurveyComplete(lode.Id);
        });
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB3)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal depotBefore = factionInfoDB3.Money.GetCurrentFunds();
        Assert.That(IntelBook.TryBuy(depot, lode, IntelKind.Geo, bought.Subject, out var reason), Is.True, reason);

        if (!lode.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB4)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB4.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds - (2 * CeresStart.ChartAsk)));
        if (!strata.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB5)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB5.Money.GetCurrentFunds(), Is.EqualTo(CeresStart.StartingFunds + (2 * CeresStart.ChartAsk)));
        if (!depotFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB6)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB6.Money.GetCurrentFunds(), Is.EqualTo(depotBefore));
        Assert.That(int.TryParse(bought.Subject, out int boughtId), Is.True);
        Assert.That(sol.TryGetEntityById(boughtId, out var boughtBody), Is.True);
        if (!boughtBody!.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB2)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geoSurveyableDB2.IsSurveyComplete(lode.Id), Is.True);
        if (!boughtBody.TryGetDataBlob<GeoSurveyableDB>(out var boughtBodyGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(boughtBodyGeoSurveyableDB.IsSurveyComplete(depotFaction.Id), Is.False);
        if (!boughtBody.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB3)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geoSurveyableDB3.IsSurveyComplete(strata.Id), Is.True);
    }
}
