using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

[TestFixture]
public class GroundSurveyTests
{
    [Test]
    public void AtbConstrArgs_StringAndDoubleOrInt_BuildGroundSurveyAtb()
    {
        var fromDouble = new GroundSurveyAtb("Mantle", 10.5);
        Assert.That(fromDouble.Layer, Is.EqualTo("mantle"));
        Assert.That(fromDouble.Speed, Is.EqualTo(10.5));
        Assert.That(fromDouble.GetType().FullName, Is.EqualTo("Pulsar4X.GeoSurveys.GroundSurveyAtb"));

        // GuiSelectionMaxMinInt often boxes as int; Tweaker's AtbConstrArgs('<layer>', PropertyValue('Survey Speed')) must still bind.
        var fromInt = (GroundSurveyAtb)Activator.CreateInstance(typeof(GroundSurveyAtb), new object[] { "seabed", 10 })!;
        Assert.That(fromInt.Layer, Is.EqualTo("seabed"));
        Assert.That(fromInt.Speed, Is.EqualTo(10));

        var viaFormula = DesignFromAtbFormula("mantle", 15);
        var atb = viaFormula.GetAttribute<GroundSurveyAtb>();
        Assert.That(atb.Layer, Is.EqualTo("mantle"));
        Assert.That(atb.Speed, Is.EqualTo(15));
    }

    [Test]
    public void MantleStation_SurveysTheBody_AndGrantsTheLayer()
    {
        // Founding would MarkComplete L2 if a survey record is already present. Attach the
        // record after founding so this can show mantle completing without crust L2.
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Terrestrial, points: 50, surveyRecordBeforeFounding: false);
        AttachSurvey(body, 50);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.MantleMinerals[1] = Deposit(100_000, 0.5);
        colony.AddComponent(Station("mantle", 10_000, "test-mantle"));

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Mantle), Is.True);
        if (!body.TryGetDataBlob<MineralsDB>(out var bodyMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(bodyMineralsDB.MantleMinerals[1].Amount.GetAccess(info.FactionMask),
            Is.EqualTo(AccessLevel.Full));
        Assert.That(geo.HasLevel(faction.Id, 2), Is.False, "mantle is a sibling of crust, not L3");
    }

    [Test]
    public void SeabedStation_OnLuna_IsRejectedByTheOceanGate()
    {
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Moon, points: 50, ocean: false);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.SeabedMinerals[1] = Deposit(100_000, 0.5);
        var design = Station("seabed", 10_000, "test-seabed", drawKw: 100);
        colony.AddComponent(design);

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(MiningHelper.HasOcean(body), Is.False);
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Seabed), Is.False);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB2)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(mineralsDB2.SeabedMinerals[1].Amount.GetAccess(info.FactionMask),
            Is.EqualTo(AccessLevel.None));
        Assert.That(ColonyPowerProcessor.SurveyWorking(colony, design.GetAttribute<GroundSurveyAtb>()), Is.False);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var instance = componentInstancesDB.GetComponentsBySpecificDesign(design.UniqueID).Single();
        Assert.That(ColonyPowerProcessor.IdleShare(colony, design, instance),
            Is.EqualTo(ColonyPowerProcessor.SurveyIdleShare));
    }

    [Test]
    public void MantleStation_OnAnAsteroidColony_IsRejected()
    {
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Asteroid, points: 50);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.MantleMinerals[1] = Deposit(100_000, 0.5);
        colony.AddComponent(Station("mantle", 10_000, "test-mantle-asteroid"));

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        Assert.That(MiningHelper.HasMantle(body), Is.False);
        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geoSurveyableDB.HasLayer(faction.Id, DepositLayer.Mantle), Is.False);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB2)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(mineralsDB2.MantleMinerals[1].Amount.GetAccess(info.FactionMask),
            Is.EqualTo(AccessLevel.None));
    }

    [Test]
    public void TwoStations_AddTheirSpeed()
    {
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Terrestrial, points: 50);
        // Mantle costs 4P = 200. One station at 10 would leave 190; two leave 180.
        colony.AddComponent(Station("mantle", 10, "test-mantle-a"));
        colony.AddComponent(Station("mantle", 10, "test-mantle-b"));

        if (!colony.TryGetDataBlob<GroundSurveyAbilityDB>(out var groundSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GroundSurveyAbilityDB));
        Assert.That(groundSurveyAbilityDB.SpeedFor(DepositLayer.Mantle), Is.EqualTo(20));
        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Mantle), Is.False);
        Assert.That(geo.MantlePointsLeft[faction.Id], Is.EqualTo(180u));
    }

    [Test]
    public void UnpoweredStation_Stalls()
    {
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Terrestrial, points: 50);
        // Tweaker's stations use PowerConsumerAtb(..., 5) — Mining tier.
        colony.AddComponent(Station("mantle", 10_000, "test-mantle-power", drawKw: 10_000, powerTier: 5));
        ColonyPowerProcessor.Recalc(colony);
        Assert.That(ColonyPowerProcessor.Satisfaction(colony, PowerTier.Mining), Is.EqualTo(0).Within(1e-9),
            "no generation and a Mining-tier draw should leave the station unpowered");

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Mantle), Is.False);
        Assert.That(geo.MantlePointsLeft.ContainsKey(faction.Id), Is.False, "an unpowered station applies no points");
    }

    [Test]
    public void CrustStation_IsFasterThanAShip_AndRespectsTheTechCap()
    {
        // CreateColony marks L2 when a survey record already exists; attach it after founding
        // so the crust station still has work, as a faster colony-only alternative to a ship.
        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Terrestrial, points: 250, surveyRecordBeforeFounding: false);
        AttachSurvey(body, 250);
        colony.AddComponent(Station("crust", 100, "test-crust"));

        var ship = Entity.Create();
        sys.AddEntity(ship, new BaseDataBlob[] { new NameDB("Surveyor"), new GeoSurveyAbilityDB { Speed = 10 } });
        ship.FactionOwnerID = faction.Id;

        var sameBody = Entity.Create();
        sys.AddEntity(sameBody, new BaseDataBlob[]
        {
            new NameDB("Twin"),
            new SystemBodyInfoDB { BodyType = BodyType.Terrestrial },
            MassVolumeDB.NewFromMassAndRadius_m(6e24, 6_371_000),
            new MineralsDB(),
            new GeoSurveyableDB { PointsRequired = 250 },
            new PositionDB(),
        });

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);
        new GeoSurveyProcessor(ship, sameBody).ProcessEntity(ship, sys.StarSysDateTime);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var stationGeo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        if (!sameBody.TryGetDataBlob<GeoSurveyableDB>(out var shipGeo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(GeoSurveyLevels.PointsApplied(stationGeo, faction.Id),
            Is.GreaterThan(GeoSurveyLevels.PointsApplied(shipGeo, faction.Id)));
        Assert.That(stationGeo.HasLevel(faction.Id, 1), Is.True, "100 points finishes L1 (50) and banks leftover");
        Assert.That(stationGeo.HasLevel(faction.Id, 2), Is.False, "no tech-crust-survey: the station caps at L1");
        Assert.That(shipGeo.HasLevel(faction.Id, 1), Is.False, "the slower ship is still on L1");

        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);
        var afterTech = Entity.Create();
        sys.AddEntity(afterTech, new BaseDataBlob[]
        {
            new NameDB("WithTech"),
            new SystemBodyInfoDB { BodyType = BodyType.Terrestrial },
            MassVolumeDB.NewFromMassAndRadius_m(6e24, 6_371_000),
            new MineralsDB(),
            new PositionDB(),
        });
        // Re-install a fresh crust station on a new colony so one tick with the tech can finish L2 (P + 0.2P = 300).
        var species = SpeciesOn(sys, faction);
        // Don't put the survey record on afterTech until after founding, or CreateColony marks L2.
        var colony2 = ColonyFactory.CreateColony(faction, species, afterTech, 0);
        afterTech.SetDataBlob(new GeoSurveyableDB { PointsRequired = 250 });
        colony2.AddComponent(Station("crust", 10_000, "test-crust-tech"));
        new GroundSurveyProcessor().ProcessEntity(colony2, 86400);
        if (!afterTech.TryGetDataBlob<GeoSurveyableDB>(out var afterTechGeoSurveyableDB)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(afterTechGeoSurveyableDB.HasLevel(faction.Id, 2), Is.True,
            "with tech-crust-survey the station advances past L1");
    }

    [Test]
    public void Earth_CanSurveyItsMantleAndSeabed()
    {
        var (game, faction) = StartLikeTheMenu("Pulsar4x.Scenario.WarpTechStart");
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        Assert.That(MiningHelper.HasMantle(earth), Is.True);
        Assert.That(MiningHelper.HasOcean(earth), Is.True);
        var colony = sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Single(c => c.FactionOwnerID == faction.Id && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == earth);

        // No PowerConsumerAtb: Earth already has a grid; these in-test designs just need raw speed.
        colony.AddComponent(Station("mantle", 100_000, "test-earth-mantle"));
        colony.AddComponent(Station("seabed", 100_000, "test-earth-seabed"));
        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!earth.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.PointsRequired, Is.EqualTo(250u), "Earth had no GeoSurveyPointsRequired");
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Mantle), Is.True);
        Assert.That(geo.HasLayer(faction.Id, DepositLayer.Seabed), Is.True);
        if (!earth.TryGetDataBlob<MineralsDB>(out var earthMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (earthMineralsDB.MantleMinerals.Count > 0)
        {
            if (!earth.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
            Assert.That(mineralsDB.MantleMinerals.Values.All(d =>
                d.Amount.GetAccess(info.FactionMask) == AccessLevel.Full));
        }
        if (!earth.TryGetDataBlob<MineralsDB>(out var mineralsDB2)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (mineralsDB2.SeabedMinerals.Count > 0)
        {
            if (!earth.TryGetDataBlob<MineralsDB>(out var mineralsDB3)) throw new KeyNotFoundException(nameof(MineralsDB));
            Assert.That(mineralsDB3.SeabedMinerals.Values.All(d =>
                d.Amount.GetAccess(info.FactionMask) == AccessLevel.Full));
        }
    }

    [Test]
    public void TweakerTemplates_WhenPresent_DesignAStationAndRunASurvey()
    {
        var store = LoadWarp();
        if (store.ComponentTemplates == null
            || !store.ComponentTemplates.ContainsKey("mantle-survey-station"))
        {
            Assert.Ignore("Tweaker's mantle-survey-station template is not in this tree");
        }

        var (game, sys, faction, info, body, colony) = ColonyOn(BodyType.Terrestrial, points: 50, store: store);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.MantleMinerals[1] = Deposit(100_000, 0.5);
        GeoSurveyLevels.EnsureCrustSurveyTech(info.Data);
        if (info.Data.LockedTechs != null && info.Data.LockedTechs.ContainsKey("tech-mantle-survey"))
            info.Data.Unlock("tech-mantle-survey");
        if (info.Data.Techs.TryGetValue("tech-mantle-survey", out var tech) && tech.Level < 1)
            info.Data.IncrementTechLevel(tech);
        else if (!info.Data.Techs.ContainsKey("tech-mantle-survey"))
        {
            // Unlock may have researched it; if the tech is still missing, this tree isn't Tweaker's data.
            Assert.Ignore("tech-mantle-survey is not available");
        }

        info.Data.Unlock("mantle-survey-station");
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        ComponentDesigner.StartResearched = true;
        ComponentDesign design;
        try
        {
            var designer = DesignerInputs.Build(
                info.Data, techs, store.ComponentTemplates["mantle-survey-station"],
                new[] { new DesignerInput("Survey Speed", NumericValue: 10) });
            design = designer.CreateDesign(faction);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }

        var atb = design.GetAttribute<GroundSurveyAtb>();
        Assert.That(atb.Layer, Is.EqualTo("mantle"));
        Assert.That(atb.Speed, Is.EqualTo(10));
        colony.AddComponent(design);
        // The real template has a Mining-tier power draw; give the colony enough power to run.
        PowerTheColony(colony);

        new GroundSurveyProcessor().ProcessEntity(colony, 86400);

        if (!body.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(geo.MantlePointsLeft[faction.Id], Is.EqualTo(190u), "4P=200, speed 10");
    }

    // ---- helpers ----

    static ComponentDesign Station(string layer, double speed, string id, double drawKw = 0, double powerTier = 5)
    {
        var design = new ComponentDesign
        {
            UniqueID = id,
            Name = layer + " station",
            ComponentType = "Facility",
            ComponentMountType = ComponentMountType.PlanetInstallation,
            CrewReq = 0,
            MassPerUnit = 1,
        };
        design.AttributesByType[typeof(GroundSurveyAtb)] = new GroundSurveyAtb(layer, speed);
        if (drawKw > 0)
            design.AttributesByType[typeof(PowerConsumerAtb)] = new PowerConsumerAtb(drawKw, powerTier);
        return design;
    }

    static ComponentDesign DesignFromAtbFormula(string layer, double speed)
    {
        var store = LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        var faction = FactionFactory.CreateBasicFaction(game, "Atb", "AT", 0);
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionInfoDB.Data;
        if (!faction.TryGetDataBlob<FactionTechDB>(out var techs)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var template = new ComponentTemplateBlueprint
        {
            UniqueID = "test-ground-survey-atb",
            Name = "Test Ground Survey Atb",
            Formulas = new Dictionary<string, string>
            {
                ["Description"] = "'test'",
                ["Mass"] = "1",
                ["Volume"] = "1",
                ["HTK"] = "1",
                ["CrewReq"] = "0",
                ["ResearchCost"] = "0",
                ["CreditCost"] = "0",
                ["BuildPointCost"] = "1",
            },
            ResourceCost = new Dictionary<string, string>(),
            ComponentType = "Facility",
            MountType = ComponentMountType.PlanetInstallation,
            CargoTypeID = "None",
            IndustryTypeID = "installation-construction",
            Properties = new List<ComponentTemplatePropertyBlueprint>
            {
                new()
                {
                    Name = "Survey Speed",
                    GuiHint = GuiHint.GuiSelectionMaxMinInt,
                    MaxFormula = "100",
                    MinFormula = "1",
                    StepFormula = "1",
                    PropertyFormula = "1",
                },
                new()
                {
                    Name = "DBargs",
                    GuiHint = GuiHint.None,
                    PropertyFormula = "AtbConstrArgs('" + layer + "', PropertyValue('Survey Speed'))",
                    AttributeType = "Pulsar4X.GeoSurveys.GroundSurveyAtb",
                },
            },
        };
        ComponentDesigner.StartResearched = true;
        try
        {
            var designer = DesignerInputs.Build(data, techs, template,
                new[] { new DesignerInput("Survey Speed", NumericValue: speed) });
            return designer.CreateDesign(faction);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }

    static (Game game, StarSystem sys, Entity faction, FactionInfoDB info, Entity body, Entity colony)
        ColonyOn(BodyType type, uint points, bool ocean = false, ModDataStore? store = null, bool surveyRecordBeforeFounding = true)
    {
        store ??= LoadWarp();
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        var sys = new StarSystem();
        sys.Initialize(game, "StationTest", -1);
        var faction = FactionFactory.CreateBasicFaction(game, "Stations", "ST", 0);
        faction.FactionOwnerID = faction.Id;
        game.Factions[faction.Id] = faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var blobs = new List<BaseDataBlob>
        {
            new NameDB(type.ToString()),
            new SystemBodyInfoDB { BodyType = type, Ocean = ocean },
            MassVolumeDB.NewFromMassAndRadius_m(6e24, 6_371_000),
            new MineralsDB(),
            new PositionDB(),
        };
        if (surveyRecordBeforeFounding)
            blobs.Add(new GeoSurveyableDB { PointsRequired = points });

        var body = Entity.Create();
        sys.AddEntity(body, blobs);

        var species = SpeciesOn(sys, faction);
        if (surveyRecordBeforeFounding)
            GeoSurveyLevels.GrantRecon(body, faction.Id);
        var colony = ColonyFactory.CreateColony(faction, species, body, 0);
        return (game, sys, faction, info, body, colony);
    }

    static GeoSurveyableDB AttachSurvey(Entity body, uint points)
    {
        var geo = new GeoSurveyableDB { PointsRequired = points };
        body.SetDataBlob(geo);
        return geo;
    }

    static void PowerTheColony(Entity colony)
    {
        // Tweaker's stations have CrewReq and a Mining-tier PowerConsumerAtb. CreateColony
        // already attached a workforce record (Employed = 0) and AddComponent recalcs it,
        // so an unstaffed Mining share is 0 and the station would stall. Give the colony
        // enough people, staff it fully, and mark the grid satisfied so this test can
        // exercise the real template's survey tick.
        if (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) && colonyInfo.Population.Count > 0)
        {
            Workforce.Recalc(colony);
            long need = 1000;
            if (colony.TryGetDataBlob<ColonyWorkforceDB>(out var workforce))
                need = Math.Max(need, workforce.Required + 100);
            int speciesId = colonyInfo.Population.Keys.First();
            colonyInfo.Population[speciesId] = Math.Max(colonyInfo.Population[speciesId], need);
            Workforce.Recalc(colony, initial: true);
        }

        ColonyPowerProcessor.Recalc(colony);
        if (colony.TryGetDataBlob<ColonyPowerDB>(out var power))
        {
            foreach (var tier in power.DemandByTier.Keys.ToList())
                power.TierSatisfaction[tier] = 1;
            power.TierSatisfaction[PowerTier.Mining] = 1;
        }
    }

    static MineralDeposit Deposit(long amount, double accessibility)
        => new()
        {
            Amount = new Masked<long>(amount, AccessLevel.None),
            HalfOriginalAmount = amount / 2,
            Accessibility = accessibility,
        };

    static Entity SpeciesOn(StarSystem sys, Entity faction)
    {
        var species = Entity.Create();
        sys.AddEntity(species, new BaseDataBlob[] { new NameDB("Human") });
        species.FactionOwnerID = faction.Id;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionFactionInfoDB.Species.Add(species);
        return species;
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

    static ModDataStore LoadWarp()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        return store;
    }
}
