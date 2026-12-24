using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Industry.Orders;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Fixes after phases 3 and 4: the colony mining view lists every known layer with its own depletion,
/// a mantle or seabed facility cannot be built or installed on a body without that layer, and Earth
/// stays exempt from the L1 founding requirement for every faction even once it has a survey record.
/// </summary>
[TestFixture]
public class GeoPhase34FixesTests
{
    // ---- P2: per-layer colony mining view ----

    [Test]
    public void ColonyMiningView_ListsEachKnownLayer_WithItsOwnRateAndDepletion()
    {
        var w = World();
        int ironId = Id(w.Info, "iron");
        if (!w.Body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        Put(minerals.Minerals, ironId, 4_000_000, 0.5, w.Info.FactionMask);
        Put(minerals.MantleMinerals, ironId, 9_000_000, 0.5, w.Info.FactionMask);
        // Seabed is there but unsurveyed: the view must not show it.
        Put(minerals.SeabedMinerals, ironId, 7_000_000, 0.5, AccessLevel.None);

        w.Colony.AddComponent(Mine("crust", 20_000, "p2-crust"));
        w.Colony.AddComponent(Mine("mantle", 10_000, "p2-mantle"));

        var view = new GameProjector(w.Game).ProjectEntity(w.Colony, w.Faction.Id).GetView<ColonyMiningView>()!;
        var crust = view.Minerals.Single(r => r.MineralId == ironId && r.Layer == DepositLayer.Crust);
        var mantle = view.Minerals.Single(r => r.MineralId == ironId && r.Layer == DepositLayer.Mantle);
        Assert.That(view.Minerals.Any(r => r.Layer == DepositLayer.Seabed), Is.False, "unsurveyed seabed is not listed");

        // Access 0.5 on both: 10,000 and 5,000 a day.
        Assert.That(crust.CanMine && mantle.CanMine, Is.True);
        Assert.That(crust.AnnualProduction, Is.EqualTo(365 * 10_000));
        Assert.That(mantle.AnnualProduction, Is.EqualTo(365 * 5_000));
        Assert.That(crust.BodyAnnualProduction, Is.EqualTo(365 * 10_000), "crust body total ignores the mantle mine");
        Assert.That(mantle.BodyAnnualProduction, Is.EqualTo(365 * 5_000), "mantle body total ignores the crust mine");
        Assert.That(crust.AvailableToMine, Is.EqualTo(4_000_000));
        Assert.That(mantle.AvailableToMine, Is.EqualTo(9_000_000));
        Assert.That(crust.YearsToDepletion!.Value, Is.EqualTo(4_000_000.0 / (365 * 10_000)).Within(1e-9));
        Assert.That(mantle.YearsToDepletion!.Value, Is.EqualTo(9_000_000.0 / (365 * 5_000)).Within(1e-9));
    }

    [Test]
    public void ColonyMiningView_ALayerNobodyMines_HasNoYears_AndAnUnknownMantleIsAbsent()
    {
        var w = World();
        int ironId = Id(w.Info, "iron");
        if (!w.Body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        Put(minerals.Minerals, ironId, 4_000_000, 0.5, w.Info.FactionMask);
        Put(minerals.MantleMinerals, ironId, 9_000_000, 0.5, AccessLevel.None);
        w.Colony.AddComponent(Mine("crust", 20_000, "p2-crust-only"));

        var view = new GameProjector(w.Game).ProjectEntity(w.Colony, w.Faction.Id).GetView<ColonyMiningView>()!;
        Assert.That(view.Minerals.Any(r => r.Layer == DepositLayer.Mantle), Is.False);

        // Survey the mantle: the row appears, nothing mines it, so it has no years.
        minerals.GrantLayerAccess(DepositLayer.Mantle, w.Info.FactionMask);
        view = new GameProjector(w.Game).ProjectEntity(w.Colony, w.Faction.Id).GetView<ColonyMiningView>()!;
        var mantle = view.Minerals.Single(r => r.MineralId == ironId && r.Layer == DepositLayer.Mantle);
        Assert.That(mantle.CanMine, Is.False);
        Assert.That(mantle.BodyAnnualProduction, Is.Zero);
        Assert.That(mantle.YearsToDepletion, Is.Null);
        var crust = view.Minerals.Single(r => r.MineralId == ironId && r.Layer == DepositLayer.Crust);
        Assert.That(crust.YearsToDepletion, Is.Not.Null);
    }

    // ---- P3a: layer facilities need the layer on the body ----

    [Test]
    public void InstallRefusal_SeabedNeedsAnOcean_MantleNeedsARockyBody_CrustAlwaysOk()
    {
        var w = World();
        var luna = Luna(w);
        var lunaColony = ColonyFactory.CreateColony(w.Faction, w.Species, luna);
        Assert.That(MiningHelper.HasOcean(luna), Is.False);
        Assert.That(MiningHelper.HasMantle(luna), Is.True);

        Assert.That(GeoSurveyLevels.InstallRefusal(Station("seabed", 10, "s-seabed"), w.Colony), Is.Null, "Earth has an ocean");
        Assert.That(GeoSurveyLevels.InstallRefusal(Mine("seabed", 10_000, "m-seabed"), w.Colony), Is.Null);

        Assert.That(GeoSurveyLevels.InstallRefusal(Station("seabed", 10, "s-seabed"), lunaColony), Does.Contain("ocean"));
        Assert.That(GeoSurveyLevels.InstallRefusal(Mine("seabed", 10_000, "m-seabed"), lunaColony), Does.Contain("ocean"));
        Assert.That(GeoSurveyLevels.InstallRefusal(Mine("mantle", 10_000, "m-mantle"), lunaColony), Is.Null, "a moon has a mantle");
        Assert.That(GeoSurveyLevels.InstallRefusal(Mine("crust", 10_000, "m-crust"), lunaColony), Is.Null);
        Assert.That(GeoSurveyLevels.InstallRefusal(Station("crust", 10, "s-crust"), lunaColony), Is.Null);

        // A gas giant has no mantle layer.
        var giant = NameLookup.GetFirstEntityWithName(w.System, "Jupiter");
        Assert.That(MiningHelper.HasMantle(giant), Is.False);
        var giantColony = ColonyFactory.CreateColony(w.Faction, w.Species, giant);
        Assert.That(GeoSurveyLevels.InstallRefusal(Mine("mantle", 10_000, "m-mantle"), giantColony), Does.Contain("mantle"));
        Assert.That(GeoSurveyLevels.InstallRefusal(Station("mantle", 10, "s-mantle"), giantColony), Does.Contain("mantle"));
    }

    [Test]
    public void QueueingASeabedStation_OnABodyWithoutAnOcean_IsInvalid_AndOnEarthIsFine()
    {
        var w = World();
        var lunaColony = ColonyFactory.CreateColony(w.Faction, w.Species, Luna(w));
        w.Colony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 100 });
        lunaColony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 100 });
        var station = Station("seabed", 10, "q-seabed");
        var mantleStation = Station("mantle", 10, "q-mantle");
        var info = w.Faction.Blob<FactionInfoDB>();
        info.IndustryDesigns[station.UniqueID] = station;
        info.IndustryDesigns[mantleStation.UniqueID] = mantleStation;

        Assert.That(AddToConstructionQueueOrder.CreateAssemble(lunaColony, station).IsValidCommand(w.Game), Is.False);
        Assert.That(AddToConstructionQueueOrder.CreateAssemble(w.Colony, station).IsValidCommand(w.Game), Is.True);
        Assert.That(AddToConstructionQueueOrder.CreateAssemble(lunaColony, mantleStation).IsValidCommand(w.Game), Is.True);
    }

    [Test]
    public void AQueuedSeabedFacility_IsDroppedAtInstall_NotBuiltOnABodyWithoutAnOcean()
    {
        var w = World();
        var lunaColony = ColonyFactory.CreateColony(w.Faction, w.Species, Luna(w));
        lunaColony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 100 });
        if (!lunaColony.TryGetDataBlob<LocalConstructionDB>(out var construction)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var job = new LocalConstructionJob(Mine("seabed", 10_000, "d-seabed"));
        job.ResourcesRemaining.Clear();
        job.PointCost = 1;
        construction.BuildQueue.Enqueue(job);

        new LocalConstructionProcessor().ProcessEntity(lunaColony, 0);

        Assert.That(construction.BuildQueue, Is.Empty, "the job is dropped, not left blocking the queue");
        if (!lunaColony.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.NumberOfMines, Is.Zero, "no seabed mine was installed");
    }

    // ---- P3b: Earth stays exempt from the L1 founding gate ----

    [Test]
    public void Earth_StaysExemptFromTheFoundingGate_ForALaterFaction_EvenWithASurveyRecord()
    {
        var w = World();
        var geo = GeoSurveyLevels.EnsureSurveyRecord(w.Body, w.Game);
        Assert.That(w.Body.HasDataBlob<GeoSurveyableDB>(), Is.True, "a station gave Earth a record");

        var later = FactionFactory.CreateBasicFaction(w.Game, "Late Corp", "LC", 0);
        Assert.That(GeoSurveyLevels.HasLevel(geo, later.Id, GeoSurveyLevels.ReconLevel), Is.False, "no recon for the later faction");
        Assert.That(GeoSurveyLevels.CanFoundColony(w.Body, later.Id), Is.True, "Earth needs no L1 for anyone");

        var species = SpeciesFactory.CreateFromBlueprint(w.System, w.Store.Species["species-human"]);
        species.FactionOwnerID = later.Id;
        if (!later.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        factionInfoDB.Species.Add(species);
        var order = CreateColonyOrder.CreateCommand(later, species, w.Body);
        Assert.That(order.IsValidCommand(w.Game), Is.True, "the founding order is valid without L1");
        order.Execute(w.Body.StarSysDateTime);
        Assert.That(w.Body.TryGetFactionColonyOnBody(later.Id, out _), Is.True, "the later faction founded on Earth");
    }

    [Test]
    public void ARealSurveyRecord_StillGatesFounding_UntilRecon()
    {
        var w = World();
        var luna = Luna(w);
        luna.SetDataBlob(new GeoSurveyableDB { PointsRequired = 100 });
        Assert.That(GeoSurveyLevels.CanFoundColony(luna, w.Faction.Id), Is.False);
        GeoSurveyLevels.GrantRecon(luna, w.Faction.Id);
        Assert.That(GeoSurveyLevels.CanFoundColony(luna, w.Faction.Id), Is.True);
    }

    // ---- helpers ----

    sealed record Scene(Game Game, ModDataStore Store, StarSystem System, Entity Faction, FactionInfoDB Info,
        Entity Species, Entity Colony, Entity Body);

    static Scene World()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);
        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        playerFactionInfoDB.Species.Add(species);
        var earthBody = NameLookup.GetFirstEntityWithName(sol, "Earth");
        var earth = ColonyFactory.CreateFromBlueprint(game, player, species, sol, earthBody, store.Colonies["colony-earth"]);
        if (!earth.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        if (instances.TryGetComponentsByAttribute<MineResourcesAtbDB>(out var mines))
        {
            foreach (var mine in mines.ToList())
                earth.RemoveComponent(mine);
        }
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!earth.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        return new Scene(game, store, sol, player, factionInfoDB, species, earth,
            colonyInfoDB.PlanetEntity);
    }

    static Entity Luna(Scene w) => NameLookup.GetFirstEntityWithName(w.System, "Luna");

    static int Id(FactionInfoDB info, string cargoId) => info.Data.CargoGoods[cargoId].ID;

    static ComponentDesign Mine(string layer, double rate, string id)
    {
        var design = Facility(layer + " mine", id);
        design.AttributesByType[typeof(MineResourcesAtbDB)] =
            new MineResourcesAtbDB(new Dictionary<string, double> { ["iron"] = rate }, layer);
        return design;
    }

    static ComponentDesign Station(string layer, double speed, string id)
    {
        var design = Facility(layer + " station", id);
        design.AttributesByType[typeof(GroundSurveyAtb)] = new GroundSurveyAtb(layer, speed);
        return design;
    }

    static ComponentDesign Facility(string name, string id) => new()
    {
        UniqueID = id,
        Name = name,
        ComponentType = "Facility",
        ComponentMountType = ComponentMountType.PlanetInstallation,
        CrewReq = 0,
        MassPerUnit = 1,
    };

    static void Put(Dictionary<int, MineralDeposit> layer, int id, long amount, double accessibility, int mask)
        => layer[id] = new MineralDeposit
        {
            Accessibility = accessibility,
            HalfOriginalAmount = Math.Max(1, amount / 2),
            Amount = new Masked<long>(amount, mask),
        };

    static void Put(Dictionary<int, MineralDeposit> layer, int id, long amount, double accessibility, AccessLevel access)
        => layer[id] = new MineralDeposit
        {
            Accessibility = accessibility,
            HalfOriginalAmount = Math.Max(1, amount / 2),
            Amount = new Masked<long>(amount, access),
        };
}
