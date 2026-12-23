using System;
using Pulsar4X.Api;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

[TestFixture]
public class GeoSurveyLevelTests
{
    [Test]
    public void LevelCost_IsOneFifthOfP_WithAFloorOfTen_AndL2IsP()
    {
        Assert.That(GeoSurveyLevels.LevelCost(250, 1), Is.EqualTo(50u), "Luna 250 → L1 50");
        Assert.That(GeoSurveyLevels.LevelCost(250, 2), Is.EqualTo(250u));
        Assert.That(GeoSurveyLevels.LevelCost(575, 1), Is.EqualTo(115u), "Mars 575 → L1 115");
        Assert.That(GeoSurveyLevels.LevelCost(25, 1), Is.EqualTo(10u), "0.2×25 is 5, floor 10");
        Assert.That(GeoSurveyLevels.LevelCost(25, 2), Is.EqualTo(25u));
        Assert.That(GeoSurveyLevels.LevelCost(0, 1), Is.EqualTo(200u), "missing P defaults to 1000");
        Assert.That(GeoSurveyLevels.LevelCost(0, 2), Is.EqualTo(1000u));
    }

    [Test]
    public void HasLevel_TreatsAnOldCompletedSurveyAsLevelTwo()
    {
        var db = new GeoSurveyableDB { PointsRequired = 250 };
        Assert.That(GeoSurveyLevels.GetLevel(db, 1), Is.EqualTo((byte)0));
        Assert.That(db.IsSurveyComplete(1), Is.False);
        Assert.That(db.HasLevel(1, 1), Is.False);

        db.GeoSurveyStatus[1] = 0;
        Assert.That(GeoSurveyLevels.GetLevel(db, 1), Is.EqualTo((byte)2), "old save, no stored level");
        Assert.That(db.IsSurveyComplete(1), Is.True);
        Assert.That(db.HasLevel(1, 2), Is.True);

        var mid = new GeoSurveyableDB { PointsRequired = 250 };
        mid.SurveyLevel[1] = 1;
        Assert.That(mid.IsSurveyComplete(1), Is.False);
        Assert.That(mid.HasLevel(1, 1), Is.True);
    }

    [Test]
    public void NeedsSurvey_DependsOnShipTier()
    {
        var db = new GeoSurveyableDB { PointsRequired = 250 };
        db.SurveyLevel[7] = 1;
        Assert.That(db.NeedsSurvey(7, 1), Is.False, "a recon-only ship is done after L1");
        Assert.That(db.NeedsSurvey(7, 2), Is.True, "a crust-capable ship still has L2 to do");
        db.SurveyLevel[7] = 2;
        Assert.That(db.NeedsSurvey(7, 2), Is.False);
    }

    [Test]
    public void EnsureDerived_CarriesOldInProgressPoints_AgainstL1ThenL2()
    {
        var db = new GeoSurveyableDB { PointsRequired = 250 };
        // old survey half done: 125 of 250 spent. L1 costs 50, so L1 is done and 75 is into L2 (cost 250).
        db.GeoSurveyStatus[3] = 125;
        GeoSurveyLevels.EnsureDerived(db, 3);
        Assert.That(GeoSurveyLevels.GetLevel(db, 3), Is.EqualTo((byte)1));
        Assert.That(db.LevelPointsLeft[3], Is.EqualTo(175u), "250 - 75 into L2");
    }

    [Test]
    public void ShipSurveyTier_IsOneWithoutCrustSurvey_AndTwoWithIt()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "SurveyTier", "ST", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(GeoSurveyLevels.FactionSurveyTierCap(info), Is.EqualTo(1));
        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);
        Assert.That(info.Data.Techs.ContainsKey(GeoSurveyLevels.CrustSurveyTechId), Is.True);
        Assert.That(info.Data.Techs[GeoSurveyLevels.CrustSurveyTechId].Level, Is.GreaterThanOrEqualTo(1));
        Assert.That(GeoSurveyLevels.FactionSurveyTierCap(info), Is.EqualTo(2));
    }

    [Test]
    public void ReconMinAmount_IsFiveTimesTheBodyTypesGenerationFloor()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        Assert.That(game.Settings.ReconSurveyMinAccessibility, Is.EqualTo(0.7).Within(1e-9));
        Assert.That(game.Settings.ReconSurveyMinAmountMultiplier, Is.EqualTo(5.0).Within(1e-9));

        var sys = new StarSystem();
        sys.Initialize(game, "Test", -1);
        var asteroid = Body(sys, BodyType.Asteroid);
        var moon = Body(sys, BodyType.Moon);
        var land = Body(sys, BodyType.Terrestrial);
        // Asteroid: 5 × 50_000 × 0.1 = 25_000. Moon: 5 × 1_000_000 × 0.15 = 750_000.
        // Terrestrial: 5 × 5_000_000 × 0.5 = 12_500_000.
        Assert.That(GeoSurveyLevels.ReconMinAmount(game, asteroid), Is.EqualTo(25_000L));
        Assert.That(GeoSurveyLevels.ReconMinAmount(game, moon), Is.EqualTo(750_000L));
        Assert.That(GeoSurveyLevels.ReconMinAmount(game, land), Is.EqualTo(12_500_000L));
    }

    [Test]
    public void L1Recon_RevealsOnlyRichAndAccessibleDeposits()
    {
        const double minAccess = 0.7;
        const long minAmount = 25_000;
        int mask = 1 << 1;
        var minerals = new MineralsDB();
        minerals.Minerals[1] = Deposit(100_000, 0.9);  // rich and easy
        minerals.Minerals[2] = Deposit(100_000, 0.2);  // rich but poor access
        minerals.Minerals[3] = Deposit(1_000, 0.95);   // easy but poor

        GeoSurveyLevels.GrantReconAccess(minerals, mask, minAccess, minAmount);

        Assert.That(minerals.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Partial),
            "a rich, accessible deposit shows at L1");
        Assert.That(minerals.Minerals[2].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.None),
            "a rich but poorly accessible deposit stays hidden until L2");
        Assert.That(minerals.Minerals[3].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.None),
            "an accessible but poor deposit stays hidden until L2");

        minerals.GrantFactionAccess(mask);
        Assert.That(minerals.Minerals[2].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full), "L2 grants full readings of the rest");
        Assert.That(minerals.Minerals[3].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full));
        Assert.That(minerals.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full));
    }

    [Test]
    public void Processor_StopsAtL1WithoutTheTech_AndGrantsOnlyReconDeposits()
    {
        var (game, sys, faction, info, body, ship) = TinySurvey(giveCrustSurvey: false, speed: 10_000);
        int mask = info.FactionMask;
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        minerals.Minerals[1] = Deposit(100_000, 0.9);
        minerals.Minerals[2] = Deposit(100_000, 0.2);

        new GeoSurveyProcessor(ship, body).ProcessEntity(ship, sys.StarSysDateTime);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLevel(faction.Id, 1), Is.True);
        Assert.That(geo.IsSurveyComplete(faction.Id), Is.False);
        Assert.That(minerals.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Partial));
        Assert.That(minerals.Minerals[2].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.None));
    }

    [Test]
    public void Processor_WithCrustSurvey_CompletesL2_AndRevealsTheRest()
    {
        var (game, sys, faction, info, body, ship) = TinySurvey(giveCrustSurvey: true, speed: 10_000);
        int mask = info.FactionMask;
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        minerals.Minerals[1] = Deposit(100_000, 0.9);
        minerals.Minerals[2] = Deposit(1_000, 0.95);

        new GeoSurveyProcessor(ship, body).ProcessEntity(ship, sys.StarSysDateTime);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.IsSurveyComplete(faction.Id), Is.True);
        Assert.That(minerals.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full), "L2 crust is exact");
        Assert.That(minerals.Minerals[2].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full));
        Assert.That(minerals.Minerals[1].Amount.For(mask), Is.EqualTo(100_000L));
    }

    [Test]
    public void CreateColony_RequiresL1WhenTheBodyHasASurveyRecord_AndGrantsFull()
    {
        var (game, sys, faction, info, body, _) = TinySurvey(giveCrustSurvey: false, speed: 1);
        var species = SpeciesOn(sys, faction);
        var order = CreateColonyOrder.CreateCommand(faction, species, body);
        Assert.That(order.IsValidCommand(game), Is.False, "founding needs L1 on a surveyed-record body");

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        GeoSurveyLevels.MarkComplete(geoSurveyableDB, faction.Id, GeoSurveyLevels.ReconLevel);
        Assert.That(order.IsValidCommand(game), Is.True);

        int mask = info.FactionMask;
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        minerals.Minerals[1] = Deposit(1_000, 0.1);
        var colony = ColonyFactory.CreateColony(faction, species, body, 100);
        Assert.That(colony, Is.Not.Null);
        Assert.That(minerals.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full));
        Assert.That(minerals.Minerals[1].Amount.For(mask), Is.EqualTo(1_000L));
        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var bodyGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(bodyGeoSurveyableDB.IsSurveyComplete(faction.Id), Is.True,
            "founding counts as crust knowledge (full readings, formal L2)");
    }

    [Test]
    public void WarpStart_KnowsEarthsCrust_WithoutRequiringCrustSurvey()
    {
        var (game, faction) = StartLikeTheMenu("Pulsar4x.Scenario.WarpTechStart");
        AssertEarthCrustKnown(game, faction);
    }

    [Test]
    public void WarpStart_PlayersMarsOutpost_IsCrustL2_WithFullReadings()
    {
        var (game, faction) = StartLikeTheMenu("Pulsar4x.Scenario.WarpTechStart");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var mars = NameLookup.GetFirstEntityWithName(sol, "Mars");
        // colony-mars-outpost is placed as "Mars HQ" (player starts use "Planet HQ", not the blueprint name).
        var outpost = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.FactionOwnerID == faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == mars);
        if (!outpost.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(nameDB.DefaultName, Is.EqualTo("Mars HQ"));

        Assert.That(mars.TryGetDataBlob<GeoSurveyableDB>(out var geo), Is.True, "Mars has a survey record");
        Assert.That(GeoSurveyLevels.GetLevel(geo!, faction.Id), Is.EqualTo(GeoSurveyLevels.CrustLevel), "stored level");
        Assert.That(GeoSurveyLevels.ProjectedCrustLevel(mars, geo, faction.Id), Is.EqualTo(GeoSurveyLevels.CrustLevel), "projected level");

        Assert.That(mars.TryGetDataBlob<MineralsDB>(out var minerals), Is.True);
        Assert.That(minerals!.Minerals, Is.Not.Empty);
        foreach (var deposit in minerals.Minerals.Values)
        {
            Assert.That(deposit.Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.Full));
            Assert.That(deposit.Amount.For(info.FactionMask), Is.EqualTo(deposit.Amount.Actual));
        }

        var view = new GameProjector(game).ProjectEntity(mars, faction.Id);
        Assert.That(view.GetView<GeoSurveyView>()!.Level, Is.EqualTo(2));
        var crust = view.GetView<MineralDepositsView>()!.Deposits.Where(r => r.Layer == DepositLayer.Crust).ToList();
        Assert.That(crust, Is.Not.Empty);
        Assert.That(crust.All(r => r.Access == DepositAccess.Full), Is.True);
    }

    [Test]
    public void EarlyStart_WithoutCrustSurvey_KnowsEarthsCrust_ButShipsOnlyDoL1Elsewhere()
    {
        var (game, faction) = StartLikeTheMenu("Pulsar4x.Scenario.EarlyTech");
        game.Settings.EnforceSingleThread = true;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        // Early-tech must not start with Crust Survey researched. Tweaker is moving the tech to
        // StartingResearchable (unlocked at level 0). If the JSON is not loaded yet, the tech is
        // simply absent — still "without Crust Survey".
        if (data.Techs.TryGetValue(GeoSurveyLevels.CrustSurveyTechId, out var crust))
            Assert.That(crust.Level, Is.EqualTo(0), "early-tech opens Crust Survey for research, it does not start researched");
        Assert.That(data.Techs.TryGetValue(GeoSurveyLevels.CrustSurveyTechId, out var researched) && researched.Level >= 1, Is.False,
            "early-tech does not start with Crust Survey researched");
        Assert.That(GeoSurveyLevels.FactionSurveyTierCap(info), Is.EqualTo(1));

        AssertEarthCrustKnown(game, faction);

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var luna = NameLookup.GetFirstEntityWithName(sol, "Luna");
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var sNameDB) ? sNameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(faction.Id) == "Starship I");
        Assert.That(ship.HasDataBlob<GeoSurveyAbilityDB>(), Is.True);
        ParkAtBody(ship, luna);
        if (!ship.TryGetDataBlob<GeoSurveyAbilityDB>(out var geoSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GeoSurveyAbilityDB));
        geoSurveyAbilityDB.Speed = 10_000;
        new GeoSurveyProcessor(ship, luna).ProcessEntity(ship, sol.StarSysDateTime);

        if (!luna.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLevel(faction.Id, 1), Is.True, "the start ship finishes recon on Luna");
        Assert.That(geo.IsSurveyComplete(faction.Id), Is.False, "without Crust Survey the ship cannot do L2");

        if (luna.TryGetDataBlob<MineralsDB>(out var lunaMinerals) && lunaMinerals.Minerals.Count > 0)
        {
            double minAccess = GeoSurveyLevels.ReconMinAccessibility(game);
            long minAmount = GeoSurveyLevels.ReconMinAmount(game, luna);
            foreach (var deposit in lunaMinerals.Minerals.Values)
            {
                var access = deposit.Amount.GetAccess(info.FactionMask);
                if (GeoSurveyLevels.IsReconVisible(deposit, minAccess, minAmount))
                    Assert.That(access, Is.EqualTo(AccessLevel.Partial), "L1 shows only rich, accessible crust");
                else
                    Assert.That(access, Is.EqualTo(AccessLevel.None), "the rest of Luna's crust waits for L2");
            }
        }
    }

    [Test]
    public void CreateColony_DoesNotRequireASurvey_OnABodyWithNoSurveyRecord()
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var sys = new StarSystem();
        sys.Initialize(game, "Test", -1);
        var faction = FactionFactory.CreateBasicFaction(game, "Earthlike", "EL", 0);
        faction.FactionOwnerID = faction.Id;
        var body = Entity.Create();
        sys.AddEntity(body, new Pulsar4X.Datablobs.BaseDataBlob[]
        {
            new NameDB("Earthlike"),
            new MineralsDB(),
            MassVolumeDB.NewFromMassAndRadius_m(1e24, 1_000_000),
        });
        var species = SpeciesOn(sys, faction);
        var order = CreateColonyOrder.CreateCommand(faction, species, body);
        Assert.That(order.IsValidCommand(game), Is.True, "Earth-like bodies without a survey record stay exempt");
    }

    static MineralDeposit Deposit(long amount, double accessibility)
        => new()
        {
            Amount = new Masked<long>(amount, AccessLevel.None),
            HalfOriginalAmount = amount / 2,
            Accessibility = accessibility,
        };

    static Entity Body(StarSystem sys, BodyType type)
    {
        var ent = Entity.Create();
        sys.AddEntity(ent, new Pulsar4X.Datablobs.BaseDataBlob[]
        {
            new SystemBodyInfoDB { BodyType = type },
            new NameDB(type.ToString()),
        });
        return ent;
    }

    static (Game game, StarSystem sys, Entity faction, FactionInfoDB info, Entity body, Entity ship)
        TinySurvey(bool giveCrustSurvey, uint speed)
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        var sys = new StarSystem();
        sys.Initialize(game, "Test", -1);
        var faction = FactionFactory.CreateBasicFaction(game, "Levels", "LV", 0);
        faction.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (giveCrustSurvey)
            GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);

        var minerals = new MineralsDB();
        var body = Entity.Create();
        sys.AddEntity(body, new Pulsar4X.Datablobs.BaseDataBlob[]
        {
            new NameDB("Rock"),
            new SystemBodyInfoDB { BodyType = BodyType.Asteroid },
            new GeoSurveyableDB { PointsRequired = 50 },
            minerals,
            MassVolumeDB.NewFromMassAndRadius_m(1e18, 100_000),
            new Pulsar4X.Movement.PositionDB(),
        });

        var ship = Entity.Create();
        sys.AddEntity(ship, new Pulsar4X.Datablobs.BaseDataBlob[]
        {
            new NameDB("Surveyor"),
            new GeoSurveyAbilityDB { Speed = speed, CrustSpeed = giveCrustSurvey ? speed : 0 },
        });
        ship.FactionOwnerID = faction.Id;
        game.Factions[faction.Id] = faction;
        return (game, sys, faction, info, body, ship);
    }

    static Entity SpeciesOn(StarSystem sys, Entity faction)
    {
        var species = Entity.Create();
        sys.AddEntity(species, new Pulsar4X.Datablobs.BaseDataBlob[] { new NameDB("Human") });
        species.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionFactionInfoDB.Species.Add(species);
        return species;
    }

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }

    static (Game game, Entity faction) StartLikeTheMenu(string scenarioId)
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenarioId);
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        return (result!.Value.game, result.Value.faction);
    }

    static void AssertEarthCrustKnown(Game game, Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        Assert.That(earth.TryGetDataBlob<MineralsDB>(out var earthMinerals), Is.True);
        Assert.That(earthMinerals!.Minerals, Is.Not.Empty, "Earth has crust deposits");
        foreach (var deposit in earthMinerals.Minerals.Values)
        {
            Assert.That(deposit.Amount.GetAccess(info.FactionMask), Is.Not.EqualTo(AccessLevel.None),
                "the scenario / Earth exemption grants L2 crust knowledge, not Crust Survey");
        }
    }

    static void ParkAtBody(Entity ship, Entity body)
    {
        if (ship.HasDataBlob<OrbitDB>())
            ship.RemoveDataBlob<OrbitDB>();
        if (!ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
        pos.SetParent(body);
        pos.RelativePosition = Vector3.Zero;
    }
    /// <summary>
    /// Mod data coupling step 6: the start-known crust follows the body blueprint's KnownCrust flag, not the display
    /// name "Earth". A renamed flagged body is still granted; an unflagged planet-earth is granted (older data); a
    /// body flagged false is not.
    /// </summary>
    [Test]
    public void KnownCrust_FollowsTheBlueprintFlag_NotTheNameEarth()
    {
        var store = LoadWarp();
        store.SystemBodies["fixture-terra"] = new Pulsar4X.Blueprints.SystemBodyBlueprint { UniqueID = "fixture-terra", Name = "Terra", KnownCrust = true };
        store.SystemBodies["fixture-dust"] = new Pulsar4X.Blueprints.SystemBodyBlueprint { UniqueID = "fixture-dust", Name = "Dust", KnownCrust = false };
        store.SystemBodies[CoreIds.EarthBody] = new Pulsar4X.Blueprints.SystemBodyBlueprint { UniqueID = CoreIds.EarthBody, Name = "Old Earth" };
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var sys = new StarSystem();
        sys.Initialize(game, "Test", -1);
        var faction = FactionFactory.CreateBasicFaction(game, "Starters", "ST", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        int mask = factionInfoDB.FactionMask;

        MineralsDB Body(string name)
        {
            var minerals = new MineralsDB();
            minerals.Minerals[1] = Deposit(1_000, 0.5);
            sys.AddEntity(Entity.Create(), new Pulsar4X.Datablobs.BaseDataBlob[] { new NameDB(name), new SystemBodyInfoDB(), minerals });
            return minerals;
        }
        var terra = Body("Terra");
        var oldEarth = Body("Old Earth");
        var dust = Body("Dust");

        GeoSurveyLevels.GrantEarthCrustToStartingFactions(game);

        Assert.That(terra.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full), "flagged, whatever its name");
        Assert.That(oldEarth.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.Full), "planet-earth with the flag unset");
        Assert.That(dust.Minerals[1].Amount.GetAccess(mask), Is.EqualTo(AccessLevel.None), "flagged false");
    }
}
