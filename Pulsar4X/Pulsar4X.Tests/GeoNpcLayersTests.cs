using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Logistics;
using Pulsar4X.Names;
using Pulsar4X.Storage;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

[TestFixture]
[NonParallelizable]
public class GeoNpcLayersTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    Game _game = null!;
    Entity _player = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), WarpTechStart);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        (_game, _player) = (result!.Value.game, result.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        // These pin NpcGeoPlan, the fallback a faction without a brain runs; FactionAi*Tests cover the brain.
        _game.Settings.FactionAiEnabled = false;
    }

    const string CrustSurvey = "tech-crust-survey";
    const string MantleSurvey = "tech-mantle-survey";
    const string SeabedSurvey = "tech-seabed-survey";
    static readonly string[] GeoTechs =
    {
        "tech-crust-survey", "tech-mantle-survey", "tech-seabed-survey",
        "tech-crust-mining", "tech-mantle-mining", "tech-seabed-mining",
    };

    DateTime Now => _game.TimePulse.GameGlobalDateTime;
    StarSystem Sol => _game.Systems.Single(s => s.ID == "system-sol");
    Entity Earth => NameLookup.GetFirstEntityWithName(Sol, "Earth");
    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    Entity Faction(string name) => _game.Factions.Values.Single(f => f.TryGetDataBlob<NameDB>(out var n) && n.DefaultName == name);
    static FactionInfoDB Info(Entity faction) => faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    Entity Amc => Faction("Americas Compact");
    List<Entity> ColoniesOf(Entity faction) => Colonies().Where(c => c.FactionOwnerID == faction.Id).OrderBy(c => c.Id).ToList();

    static int Level(FactionInfoDB info, string tech)
        => info.Data.Techs.TryGetValue(tech, out var t) ? t.Level : -1;

    ComponentDesign MakeDesign(Entity faction, string id, string template, params (string Key, object Value)[] props)
    {
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = id,
            Name = id,
            TemplateId = template,
            Properties = props.Select(p => new ComponentDesignBlueprint.Property { Key = p.Key, Value = JToken.FromObject(p.Value) }).ToList(),
        };
        ComponentDesigner.StartResearched = true;
        try { return ComponentDesignFromJson.Create(faction, Info(faction).Data, blueprint); }
        finally { ComponentDesigner.StartResearched = false; }
    }

    static AccessLevel Access(Entity body, DepositLayer layer, int mask)
    {
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposits = mineralsDB.For(layer).Values.ToList();
        if (deposits.Count == 0)
            return AccessLevel.None;
        var levels = deposits.Select(d => d.Amount.GetAccess(mask)).Distinct().ToList();
        Assert.That(levels, Has.Count.EqualTo(1), $"{layer} access is uniform for the mask");
        return levels[0];
    }

    static void EnsureDeposit(Entity body, DepositLayer layer, int mineralId, long amount)
    {
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        if (!minerals.For(layer).ContainsKey(mineralId))
            minerals.For(layer)[mineralId] = new MineralDeposit
            {
                Accessibility = 0.5,
                HalfOriginalAmount = amount / 2,
                Amount = new Masked<long>(amount, 0),
            };
    }

    void WantIron()
    {
        // A standing buy listing on Earth so the system "wants" iron. UnmetQuantityPerDay counts it.
        var colony = ColoniesOf(Amc).First();
        MarketBook.TryGet(colony, "iron", out var existing);
        MarketBook.SetListing(colony, new MarketListing
        {
            CargoId = "iron",
            BuyQuantity = 1_000_000,
            Bid = existing?.Bid > 0 ? existing.Bid : 1,
            SellQuantity = existing?.SellQuantity ?? 0,
            Ask = existing?.Ask ?? 0,
        });
        Assert.That(FactionSpawner.UnmetQuantityPerDay(Sol, "iron"), Is.GreaterThan(0));
    }

    void Tick() => FactionSpawner.TickSystem(_game, Sol, Now);

    /// <summary>The faction's labs holding <paramref name="tech"/> in their queue.</summary>
    List<Entity> LabsQueuing(Entity faction, string tech)
        => NpcGeoPlan.Labs(_game, faction.Id).Where(l => (l.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue.Contains(tech)).ToList();

    /// <summary>
    /// Run the lab that queued <paramref name="tech"/> for its last point: the same ResearchProcessor day the player's
    /// labs run, skipping the months of 5 RP days in between.
    /// </summary>
    void FinishResearch(Entity faction, string tech)
    {
        var lab = LabsQueuing(faction, tech).Single();
        var t = Info(faction).Data.Techs[tech];
        t.ResearchProgress = t.ResearchCost - 1;
        new ResearchProcessor().DoResearch(lab, Now);
    }

    /// <summary>Put the materials for <paramref name="units"/> of <paramref name="design"/> in the colony warehouse.</summary>
    static void StockFor(Entity colony, ComponentDesign design, int units = 1)
    {
        if (!colony.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        foreach (var (id, amount) in design.ResourceCosts)
        {
            Assert.That(LocalConstructionProcessor.TryResolve(info, id, out var cargo), Is.True, id);
            storage.AddCargoByUnitUnbounded(cargo, amount * units);
        }
    }

    /// <summary>Stock every design queued on the colony's site, then run its construction days until the queue is empty.</summary>
    static int BuildOut(Entity colony, int maxDays = 20_000)
    {
        if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        var processor = new LocalConstructionProcessor();
        int days = 0;
        while (site.BuildQueue.Count > 0 && days < maxDays)
        {
            processor.ProcessEntity(colony, 86_400);
            days++;
        }
        Assert.That(site.BuildQueue, Is.Empty, "the construction queue finished");
        return days;
    }

    static bool Queued(Entity colony, string designId)
        => colony.TryGetDataBlob<LocalConstructionDB>(out var site) && site.BuildQueue.Any(j => j.Design.UniqueID == designId);

    /// <summary>Month tick that queues <paramref name="tech"/>, then the lab finishes it.</summary>
    void ResearchViaLab(Entity faction, string tech)
    {
        Tick();
        FinishResearch(faction, tech);
        Assert.That(Level(Info(faction), tech), Is.GreaterThanOrEqualTo(1), tech + " researched in a lab");
    }

    // ---------------------------------------------------------------- items 4 and 5: pinned starts

    [Test]
    public void BlueprintFactions_GetEverySurveyAndMiningTech_AtLevelOne()
    {
        foreach (var name in new[] { "Strata Survey", "Lode Mining" })
        {
            var info = Info(Faction(name));
            foreach (var tech in GeoTechs)
                Assert.That(Level(info, tech), Is.GreaterThanOrEqualTo(1), $"{name} has {tech} (blueprint factions get every tech)");
        }
    }

    [Test]
    public void ThePlayerAndTheEarthBlocs_DoNotGetTheLayerTechsOrFacilities()
    {
        foreach (var faction in new[] { _player, Faction("Americas Compact"), Faction("Sino-Pacific Coalition"), Faction("Euro Consortium") })
        {
            var info = Info(faction);
            if (!faction.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string name = nameDB.DefaultName;
            Assert.That(Level(info, MantleSurvey), Is.LessThanOrEqualTo(0), name + " starts without Mantle Survey");
            Assert.That(Level(info, SeabedSurvey), Is.LessThanOrEqualTo(0), name + " starts without Seabed Survey");
            foreach (var tech in new[] { "tech-crust-mining", "tech-mantle-mining", "tech-seabed-mining" })
                Assert.That(Level(info, tech), Is.LessThanOrEqualTo(0), $"{name} starts without {tech}");
            Assert.That(info.ComponentDesigns.Values.Any(d =>
                    d.HasAttribute<GroundSurveyAtb>() || (d.TryGetAttribute<MineResourcesAtbDB>(out var m) && m.Layer != "crust")),
                Is.False, name + " starts with no survey stations or layer mines");
        }
    }

    [Test]
    public void EarthStart_CrustIsKnown_MantleAndSeabedStayHidden_UntilSurveyed()
    {
        foreach (var faction in new[] { _player, Amc, Faction("Sino-Pacific Coalition"), Faction("Euro Consortium") })
        {
            int mask = Info(faction).FactionMask;
            Assert.That(Access(Earth, DepositLayer.Crust, mask), Is.Not.EqualTo(AccessLevel.None), "crust is known");
            Assert.That(Access(Earth, DepositLayer.Mantle, mask), Is.EqualTo(AccessLevel.None), "mantle is hidden");
            Assert.That(Access(Earth, DepositLayer.Seabed, mask), Is.EqualTo(AccessLevel.None), "seabed is hidden");
        }
    }

    // ---------------------------------------------------------------- item 2: HasDeposit(layer)

    [Test]
    public void HasDeposit_ForALayer_NeedsTheReadingAndTheLayerOnTheBody()
    {
        var info = Info(Amc);
        int ironId = info.Data.CargoGoods["iron"].ID;
        var earth = Earth;
        EnsureDeposit(earth, DepositLayer.Mantle, ironId, 5_000_000);
        EnsureDeposit(earth, DepositLayer.Seabed, ironId, 5_000_000);

        Assert.That(FactionSpawner.HasDeposit(info, earth, "iron", DepositLayer.Mantle, out _, out _), Is.False, "unread mantle");
        Assert.That(FactionSpawner.HasDeposit(info, earth, "iron", DepositLayer.Seabed, out _, out _), Is.False, "unread seabed");

        if (!earth.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        minerals.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        Assert.That(FactionSpawner.HasDeposit(info, earth, "iron", DepositLayer.Mantle, out long amount, out double access), Is.True);
        Assert.That(amount, Is.GreaterThan(0));
        Assert.That(access, Is.GreaterThan(0));
        Assert.That(FactionSpawner.HasDeposit(info, earth, "iron", DepositLayer.Seabed, out _, out _), Is.False, "seabed still unread");
        Assert.That(FactionSpawner.HasDeposit(info, earth, "iron", DepositLayer.Crust, out _, out _),
            Is.EqualTo(FactionSpawner.HasDeposit(info, earth, "iron", out _, out _)), "the crust overload is the old check");

        // A body with no ocean has no seabed to read, whatever the minerals say.
        var luna = NameLookup.GetFirstEntityWithName(Sol, "Luna");
        Assert.That(MiningHelper.HasOcean(luna), Is.False);
        if (luna.TryGetDataBlob<MineralsDB>(out var lunaMinerals))
        {
            lunaMinerals.SeabedMinerals[ironId] = new MineralDeposit
            {
                Accessibility = 1, HalfOriginalAmount = 1, Amount = new Masked<long>(10, info.FactionMask),
            };
            Assert.That(FactionSpawner.HasDeposit(info, luna, "iron", DepositLayer.Seabed, out _, out _), Is.False, "no ocean");
        }
    }

    // ---------------------------------------------------------------- item 1: hand-over

    [Test]
    public void HandOverReadings_GrantsFullReadingsOfEveryLayerTheSourceKnows_AndNothingElse()
    {
        var amc = Info(Amc);
        var sino = Info(Faction("Sino-Pacific Coalition"));
        var earth = Earth;
        int ironId = amc.Data.CargoGoods["iron"].ID;
        EnsureDeposit(earth, DepositLayer.Mantle, ironId, 1_000_000);
        EnsureDeposit(earth, DepositLayer.Seabed, ironId, 1_000_000);
        if (!earth.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        minerals.GrantLayerAccess(DepositLayer.Mantle, amc.FactionMask);

        var handed = GeoSurveyLevels.HandOverReadings(minerals, amc.FactionMask, sino.FactionMask);

        Assert.That(handed, Is.EquivalentTo(new[] { DepositLayer.Crust, DepositLayer.Mantle }));
        Assert.That(Access(earth, DepositLayer.Mantle, sino.FactionMask), Is.EqualTo(AccessLevel.Full));
        Assert.That(Access(earth, DepositLayer.Seabed, sino.FactionMask), Is.EqualTo(AccessLevel.None), "the sponsor does not know the seabed");
        Assert.That(GeoSurveyLevels.HandOverReadings(null, amc.FactionMask, sino.FactionMask), Is.Empty);
    }

    [Test]
    public void ACharteredCompany_StartsWithFullReadingsOfEveryLayerItsSponsorKnows()
    {
        var amcColony = ColoniesOf(Amc).First();
        if (!amcColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        var amc = Info(Amc);
        int ironId = amc.Data.CargoGoods["iron"].ID;
        EnsureDeposit(body, DepositLayer.Mantle, ironId, 1_000_000);
        if (!body.TryGetDataBlob<MineralsDB>(out var bodyMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        bodyMineralsDB.GrantLayerAccess(DepositLayer.Mantle, amc.FactionMask);
        bool hasSeabed = MiningHelper.HasOcean(body);
        if (hasSeabed)
            EnsureDeposit(body, DepositLayer.Seabed, ironId, 1_000_000);

        _game.NpcCompanies.LastSpawnBySystem.Remove(Sol.ID);
        var colony = FactionSpawner.TrySpawn(_game, Sol, "iron", amcColony, Now);
        Assert.That(colony, Is.Not.Null);
        var company = Info(colony!.GetFactionOwner);
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var companyBody = colonyColonyInfoDB.PlanetEntity;
        if (companyBody != body)
            Assert.Inconclusive("the iron company was chartered on another body than the sponsor's");

        Assert.That(Access(body, DepositLayer.Crust, company.FactionMask), Is.EqualTo(AccessLevel.Full), "sponsor's crust reading is handed over in full");
        Assert.That(Access(body, DepositLayer.Mantle, company.FactionMask), Is.EqualTo(AccessLevel.Full));
        if (hasSeabed)
            Assert.That(Access(body, DepositLayer.Seabed, company.FactionMask), Is.EqualTo(AccessLevel.None), "the sponsor never read the seabed");
    }

    [Test]
    public void AFoldedCompany_HandsItsLayerReadingsBackToTheSponsor()
    {
        var amcColony = ColoniesOf(Amc).First();
        _game.NpcCompanies.LastSpawnBySystem.Remove(Sol.ID);
        var colony = FactionSpawner.TrySpawn(_game, Sol, "iron", amcColony, Now);
        Assert.That(colony, Is.Not.Null);
        var company = colony!.GetFactionOwner;
        var companyInfo = Info(company);
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        var amc = Info(Amc);
        int ironId = amc.Data.CargoGoods["iron"].ID;
        EnsureDeposit(body, DepositLayer.Mantle, ironId, 1_000_000);
        if (!body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(Access(body, DepositLayer.Mantle, amc.FactionMask), Is.EqualTo(AccessLevel.None));
        // The company surveys the mantle on its own.
        minerals.GrantLayerAccess(DepositLayer.Mantle, companyInfo.FactionMask);

        var funds = companyInfo.Money.GetCurrentFunds();
        if (funds > 0)
            companyInfo.Money.AddExpense(Now, Pulsar4X.Factions.TransactionCategory.Charter, "test drain", funds);
        if (!colony.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(Pulsar4X.Storage.CargoStorageDB));
        foreach (var cargo in companyInfo.Data.CargoGoods.GetAll().Values.ToList())
        {
            long have = storage.GetUnitsStored(cargo, includeEscro: false);
            if (have > 0)
                storage.RemoveCargoByUnit(cargo, have);
        }
        int companyId = company.Id;
        _game.NpcCompanies.Spawned.Single(s => s.FactionId == companyId).BrokeSince = Now.AddDays(-FactionSpawner.FoldDays);

        Tick();

        Assert.That(_game.Factions.ContainsKey(companyId), Is.False, "the company folded");
        Assert.That(Access(body, DepositLayer.Mantle, amc.FactionMask), Is.EqualTo(AccessLevel.Full), "the sponsor now reads the mantle");
    }

    // ---------------------------------------------------------------- item 3: NPC research and building

    [Test]
    public void AnNpcBloc_ResearchesMantleSurveyThenSeabedSurvey_ThenBuildsStationsFromDesignsItHolds()
    {
        var amcFaction = Amc;
        var info = Info(amcFaction);
        Assert.That(Level(info, MantleSurvey), Is.EqualTo(0));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-survey-station"), Is.False, "start pin: no baked mantle designs yet");

        ResearchViaLab(amcFaction, MantleSurvey); // queued on a lab; the lab's level-up grants the baked designs
        Assert.That(info.Data.Techs.ContainsKey("tech-mantle-mining"), Is.True, "Mantle Survey unlocked Mantle Mining");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-survey-station"), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-iron-mine"), Is.True);
        Assert.That(info.ComponentDesigns.Keys.Count(k => k.StartsWith("default-design-mantle-") && k.EndsWith("-mine")), Is.EqualTo(6));

        var earthColony = ColoniesOf(amcFaction).First();
        var mantleStation = info.ComponentDesigns["default-design-mantle-survey-station"];
        Tick(); // short of materials: nothing queued, a buy-and-hold row asked for instead (and Seabed Survey queued)
        Assert.That(Queued(earthColony, mantleStation.UniqueID), Is.False, "nothing is queued without the materials");
        Assert.That(info.Money.GetAllTransactions().Any(t => t.Category == Pulsar4X.Factions.TransactionCategory.Construction), Is.False, "no lump-sum build");
        var shortInput = mantleStation.ResourceCosts.Keys.First(id => StockRules.Get(earthColony, id)?.MarketMin > 0);
        Assert.That(shortInput, Is.Not.Null, "a market minimum asks the market head to buy a missing input");

        StockFor(earthColony, mantleStation);
        Tick(); // the materials are in: the station is queued on Earth's construction site
        Assert.That(Queued(earthColony, mantleStation.UniqueID), Is.True, "queued on the construction site");
        Assert.That(ColoniesOf(amcFaction).Any(c => c.TryGetDataBlob<GroundSurveyAbilityDB>(out var a) && a.SpeedFor(DepositLayer.Mantle) > 0),
            Is.False, "not installed until it is built");
        Tick();
        if (!earthColony.TryGetDataBlob<LocalConstructionDB>(out var localConstructionDB)) throw new KeyNotFoundException(nameof(LocalConstructionDB));
        Assert.That(localConstructionDB.BuildQueue.Count(j => j.Design.UniqueID == mantleStation.UniqueID), Is.EqualTo(1), "not queued twice");
        Assert.That(BuildOut(earthColony), Is.GreaterThan(1), "it takes construction days");
        var stationColonies = ColoniesOf(amcFaction)
            .Where(c => c.TryGetDataBlob<GroundSurveyAbilityDB>(out var a) && a.SpeedFor(DepositLayer.Mantle) > 0).ToList();
        Assert.That(stationColonies, Has.Count.EqualTo(1), "the baked mantle station was installed");
        Assert.That(LabsQueuing(amcFaction, SeabedSurvey), Has.Count.EqualTo(1), "Seabed Survey is next, on a lab");

        FinishResearch(amcFaction, SeabedSurvey);
        Assert.That(Level(info, SeabedSurvey), Is.EqualTo(1));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-seabed-survey-station"), Is.True);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-seabed-copper-mine"), Is.True);
        Assert.That(info.ComponentDesigns.Keys.Count(k => k.StartsWith("default-design-seabed-") && k.EndsWith("-mine")), Is.EqualTo(4));
        StockFor(earthColony, info.ComponentDesigns["default-design-seabed-survey-station"]);
        Tick();
        BuildOut(earthColony);
        Assert.That(ColoniesOf(amcFaction).Sum(c => c.TryGetDataBlob<GroundSurveyAbilityDB>(out var a) ? a.SpeedFor(DepositLayer.Seabed) : 0),
            Is.GreaterThan(0), "Earth has an ocean, so the seabed station is allowed");
        var again = ColoniesOf(amcFaction).Sum(c => c.TryGetDataBlob<GroundSurveyAbilityDB>(out var a) ? a.SpeedFor(DepositLayer.Mantle) : 0);
        if (!stationColonies[0].TryGetDataBlob<GroundSurveyAbilityDB>(out var groundSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GroundSurveyAbilityDB));
        Assert.That(again, Is.EqualTo(groundSurveyAbilityDB.SpeedFor(DepositLayer.Mantle)), "no second station for a layer already covered");
    }

    [Test]
    public void AnNpcBloc_QueuesResearchOnItsOwnLab_ItIsNotGrantedOrPaidForUpFront()
    {
        var amcFaction = Amc;
        var info = Info(amcFaction);
        int researchLinesBefore = info.Money.GetAllTransactions().Count(t => t.Category == Pulsar4X.Factions.TransactionCategory.Research);

        Tick();
        Assert.That(Level(info, MantleSurvey), Is.EqualTo(0), "a month tick does not grant the level");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-survey-station"), Is.False);
        Assert.That(LabsQueuing(amcFaction, MantleSurvey), Has.Count.EqualTo(1), "queued on exactly one of its labs");
        Assert.That(info.Money.GetAllTransactions().Count(t => t.Category == Pulsar4X.Factions.TransactionCategory.Research),
            Is.EqualTo(researchLinesBefore), "no lump-sum research payment");

        Tick();
        Assert.That(LabsQueuing(amcFaction, MantleSurvey), Has.Count.EqualTo(1), "not queued twice while in progress");

        // Points come only from the lab's day, under the player's rules (5 RP/day at funding 1).
        var lab = LabsQueuing(amcFaction, MantleSurvey).Single();
        var tech = info.Data.Techs[MantleSurvey];
        int before = tech.ResearchProgress;
        new ResearchProcessor().DoResearch(lab, Now);
        Assert.That(tech.ResearchProgress, Is.GreaterThan(before), "a lab day adds points");
        if (!lab.TryGetDataBlob<ResearcherDB>(out var labResearcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
        Assert.That(tech.ResearchProgress - before, Is.EqualTo(labResearcherDB.PointsPerDay.GetValue()));

        FinishResearch(amcFaction, MantleSurvey);
        Assert.That(Level(info, MantleSurvey), Is.EqualTo(1));
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-survey-station"), Is.True, "the lab level-up grants the designs");
        Assert.That(LabsQueuing(amcFaction, MantleSurvey), Is.Empty, "dequeued when done");
    }

    [Test]
    public void ThePlayer_UnlockingTheSameTech_GainsNoBakedDesigns()
    {
        var info = Info(_player);
        Assert.That(info.AutoHires, Is.False);
        int mantleBefore = Level(info, MantleSurvey);
        var designsBefore = info.ComponentDesigns.Keys.OrderBy(k => k).ToList();

        // The player can already research this; incrementing it must not add the catalog designs.
        if (info.Data.LockedTechs.ContainsKey(MantleSurvey))
            info.Data.Unlock(MantleSurvey);
        Assert.That(info.Data.Techs.ContainsKey(MantleSurvey), Is.True);
        if (Level(info, MantleSurvey) < 1)
            info.Data.IncrementTechLevel(MantleSurvey);
        var tech = info.Data.Techs[MantleSurvey];
        if (tech.Unlocks != null && tech.Unlocks.TryGetValue(tech.Level, out var unlocked))
            NpcCatalogDesigns.AfterTechLevelUp(_game, info, unlocked);

        Assert.That(Level(info, MantleSurvey), Is.GreaterThanOrEqualTo(1));
        Assert.That(info.Data.ComponentTemplates.ContainsKey("mantle-mine"), Is.True, "the template itself still unlocks");
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-survey-station"), Is.False);
        Assert.That(info.ComponentDesigns.ContainsKey("default-design-mantle-iron-mine"), Is.False);
        Assert.That(info.ComponentDesigns.Keys.OrderBy(k => k).ToList(), Is.EqualTo(designsBefore), "the player's design list is unchanged");
        _ = mantleBefore;
    }

    [Test]
    public void AnNpcBloc_BuildsAMantleMine_ForAMineralTheSystemWants_OnceTheLayerIsRead()
    {
        var amcFaction = Amc;
        var info = Info(amcFaction);
        ResearchViaLab(amcFaction, MantleSurvey); // the lab level-up grants default-design-mantle-iron-mine
        var design = info.ComponentDesigns["default-design-mantle-iron-mine"];
        Assert.That(design.GetAttribute<MineResourcesAtbDB>().Layer, Is.EqualTo("mantle"));
        Assert.That(FactionSpawner.MainMineral(design.GetAttribute<MineResourcesAtbDB>()), Is.EqualTo("iron"));

        var colonies = ColoniesOf(amcFaction);
        var host = colonies.First();
        if (!host.TryGetDataBlob<ColonyInfoDB>(out var hostColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = hostColonyInfoDB.PlanetEntity;
        int ironId = info.Data.CargoGoods["iron"].ID;
        EnsureDeposit(body, DepositLayer.Mantle, ironId, 50_000_000);
        WantIron();

        Tick();
        Assert.That(colonies.Sum(c => MantleMines(c, "iron")), Is.Zero, "the mantle is unread, so no mine");

        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        // Take the station off the table (its layer is read now) and stock the mine's materials.
        StockFor(host, design);
        StockFor(host, info.ComponentDesigns["default-design-mantle-survey-station"]);
        Tick();
        BuildOut(host);
        Tick();
        BuildOut(host);
        Assert.That(colonies.Sum(c => MantleMines(c, "iron")), Is.EqualTo(1), "now it mines the mantle iron");
        var minedOn = colonies.Single(c => MantleMines(c, "iron") == 1);
        if (!minedOn.TryGetDataBlob<MiningDB>(out var miningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(miningDB.BaseRate(DepositLayer.Mantle).ContainsKey(ironId), Is.True);

        StockFor(host, design);
        Tick();
        Assert.That(Queued(host, design.UniqueID), Is.False, "it does not queue a second mine for a mineral it already mines");
        Assert.That(colonies.Sum(c => MantleMines(c, "iron")), Is.EqualTo(1), "it does not stack mines for a mineral it already mines");
    }

    static int MantleMines(Entity colony, string? cargoId = null)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return 0;
        return instances.DesignsAndComponentCount
            .Where(kv => kv.Key.TryGetAttribute<MineResourcesAtbDB>(out var m)
                && m.Layer == "mantle"
                && (cargoId == null || FactionSpawner.MainMineral(m) == cargoId || (m.ResourcesPerEconTick?.ContainsKey(cargoId) ?? false)))
            .Sum(kv => kv.Value);
    }

    [Test]
    public void AnNpc_NeverBuildsASeabedFacility_OnABodyWithoutAnOcean()
    {
        var luna = Faction("Luna Concord");
        var info = Info(luna);
        info.Money.AddIncome(Now, Pulsar4X.Factions.TransactionCategory.Charter, "test funds", 50_000_000m);
        var seabedStation = MakeDesign(luna, "test-seabed-station", "seabed-survey-station", ("Survey Speed", 10));
        var seabedMine = MakeDesign(luna, "test-seabed-iron-mine", "seabed-mine", ("Area", 1_000_000), ("Mineral Type", "iron"));
        MakeDesign(luna, "test-luna-mantle-station", "mantle-survey-station", ("Survey Speed", 10)); // control: this one is allowed
        // As if its labs had researched both survey techs (research itself is covered above).
        foreach (var t in new[] { MantleSurvey, SeabedSurvey })
            if (Level(info, t) < 1)
                info.Data.IncrementTechLevel(t);
        var colony = ColoniesOf(luna).First();
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        Assert.That(MiningHelper.HasOcean(body), Is.False, "Luna has no ocean");
        Assert.That(GeoSurveyLevels.InstallRefusal(seabedStation, colony), Does.Contain("ocean"));
        Assert.That(GeoSurveyLevels.InstallRefusal(seabedMine, colony), Does.Contain("ocean"));

        int ironId = info.Data.CargoGoods["iron"].ID;
        EnsureDeposit(body, DepositLayer.Seabed, ironId, 10_000_000);
        if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB.GrantLayerAccess(DepositLayer.Seabed, info.FactionMask);
        WantIron();

        if (!colony.HasDataBlob<LocalConstructionDB>())
            colony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 500 });
        StockFor(colony, seabedStation);
        StockFor(colony, seabedMine);
        StockFor(colony, info.ComponentDesigns["test-luna-mantle-station"]);
        for (int i = 0; i < 3; i++)
        {
            Tick();
            BuildOut(colony);
        }

        if (!colony.TryGetDataBlob<GroundSurveyAbilityDB>(out var colonyGroundSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GroundSurveyAbilityDB));
        Assert.That(colonyGroundSurveyAbilityDB.SpeedFor(DepositLayer.Mantle), Is.GreaterThan(0), "control: the mantle station went up");
        if (!colony.TryGetDataBlob<GroundSurveyAbilityDB>(out var groundSurveyAbilityDB)) throw new KeyNotFoundException(nameof(GroundSurveyAbilityDB));
        Assert.That(groundSurveyAbilityDB.SpeedFor(DepositLayer.Seabed), Is.Zero);
        Assert.That(colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            && instances.DesignsAndComponentCount.Keys.Any(d => d.UniqueID.StartsWith("test-seabed")), Is.False);
    }

    [Test]
    public void AnNpc_DoesNothingWithoutDesigns_OrWithoutFunds_AndTheHumanPlayerIsNeverTouched()
    {
        // No funds to invest: nothing is researched.
        var sino = Faction("Sino-Pacific Coalition");
        var sinoInfo = Info(sino);
        var funds = sinoInfo.Money.GetCurrentFunds();
        // Player rules: a lab runs only while funds cover its day (10,000 cr at funding 1), so leave less than that.
        sinoInfo.Money.AddExpense(Now, Pulsar4X.Factions.TransactionCategory.Charter, "test drain", funds - 5_000m);
        Tick();
        Assert.That(Level(sinoInfo, MantleSurvey), Is.EqualTo(0), "a poor NPC does not research");
        var poorLab = LabsQueuing(sino, MantleSurvey).SingleOrDefault();
        if (poorLab != null)
        {
            new ResearchProcessor().DoResearch(poorLab, Now);
            Assert.That(sinoInfo.Data.Techs[MantleSurvey].ResearchProgress, Is.Zero, "a lab it cannot pay for adds no points");
        }

        // The human player has the techs and designs to be acted on, but is not an NPC.
        var playerInfo = Info(_player);
        int mantleBefore = Level(playerInfo, MantleSurvey);
        decimal playerFunds = playerInfo.Money.GetCurrentFunds();
        var playerDesigns = playerInfo.ComponentDesigns.Keys.OrderBy(k => k).ToList();
        Tick();
        Assert.That(Level(playerInfo, MantleSurvey), Is.EqualTo(mantleBefore));
        Assert.That(NpcGeoPlan.Labs(_game, _player.Id).Any(l => (l.TryGetDataBlob<ResearcherDB>(out var lResearcherDB) ? lResearcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue.Any()), Is.False, "the player's labs are not queued");
        Assert.That(playerInfo.Money.GetCurrentFunds(), Is.EqualTo(playerFunds));
        Assert.That(playerInfo.ComponentDesigns.Keys.OrderBy(k => k).ToList(), Is.EqualTo(playerDesigns), "a monthly tick never grants the player baked designs");
    }

    // ---------------------------------------------------------------- item 2: charter on a mantle deposit

    [Test]
    public void ACharter_FallsBackToAMantleDeposit_WithTheSponsorsLayerMineDesign_WhenNoCrustDepositWillDo()
    {
        var amcFaction = Amc;
        var info = Info(amcFaction);
        var amcColony = ColoniesOf(amcFaction).First();
        if (!amcColony.TryGetDataBlob<ColonyInfoDB>(out var amcColonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var host = amcColonyColonyInfoDB.PlanetEntity;
        int ironId = info.Data.CargoGoods["iron"].ID;

        // Mantle Survey unlocks the mantle mine template; the hook grants Tweaker's baked mantle mines.
        info.Data.IncrementTechLevel(MantleSurvey);
        var tech = info.Data.Techs[MantleSurvey];
        if (tech.Unlocks != null && tech.Unlocks.TryGetValue(tech.Level, out var unlocked))
            NpcCatalogDesigns.AfterTechLevelUp(_game, info, unlocked);
        const string designId = "default-design-mantle-iron-mine";
        Assert.That(info.ComponentDesigns.ContainsKey(designId), Is.True, "the sponsor now holds the catalog mantle iron mine");
        Assert.That(FactionSpawner.FindLayerMineDesign(_game, info, "iron", DepositLayer.Mantle), Is.EqualTo(designId));
        Assert.That(FactionSpawner.FindLayerMineDesign(_game, info, "iron", DepositLayer.Seabed), Is.Null, "seabed survey is still at 0");
        Assert.That(FactionSpawner.FindLayerMineDesign(_game, info, "copper", DepositLayer.Mantle), Is.EqualTo("default-design-mantle-copper-mine"));

        // No crust iron anywhere in the system; the sponsor has read a big mantle deposit on its own body.
        foreach (var body in Sol.GetAllEntitiesWithDataBlob<MineralsDB>())
        {
            if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
            mineralsDB.Minerals.Remove(ironId);
        }
        EnsureDeposit(host, DepositLayer.Mantle, ironId, 80_000_000);
        if (!host.TryGetDataBlob<MineralsDB>(out var hostMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        hostMineralsDB.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        Assert.That(FactionSpawner.HasDeposit(info, host, "iron", out _), Is.False, "no crust iron");

        _game.NpcCompanies.LastSpawnBySystem.Remove(Sol.ID);
        var colony = FactionSpawner.TrySpawn(_game, Sol, "iron", amcColony, Now);

        Assert.That(colony, Is.Not.Null, "the charter went ahead on the mantle deposit");
        if (!colony!.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        Assert.That(colonyInfoDB.PlanetEntity, Is.EqualTo(host));
        var company = Info(colony.GetFactionOwner);
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        Assert.That(componentInstancesDB.ComponentsByDesign.ContainsKey(designId), Is.True, "the mine is the mantle design");
        Assert.That(Access(host, DepositLayer.Mantle, company.FactionMask), Is.EqualTo(AccessLevel.Full));
        if (!colony.TryGetDataBlob<MiningDB>(out var colonyMiningDB)) throw new KeyNotFoundException(nameof(MiningDB));
        Assert.That(colonyMiningDB.BaseRate(DepositLayer.Mantle).ContainsKey(ironId), Is.True, "and it digs mantle iron");
    }

    [Test]
    public void ACharter_StillRefuses_WhenNeitherCrustNorAMantleDesignCanSupplyTheGood()
    {
        var amcFaction = Amc;
        var info = Info(amcFaction);
        var amcColony = ColoniesOf(amcFaction).First();
        int ironId = info.Data.CargoGoods["iron"].ID;
        foreach (var body in Sol.GetAllEntitiesWithDataBlob<MineralsDB>())
        {
            if (!body.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
            mineralsDB.Minerals.Remove(ironId);
        }
        if (!amcColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var host = colonyInfoDB.PlanetEntity;
        EnsureDeposit(host, DepositLayer.Mantle, ironId, 80_000_000);
        if (!host.TryGetDataBlob<MineralsDB>(out var mineralsDB2)) throw new KeyNotFoundException(nameof(MineralsDB));
        mineralsDB2.GrantLayerAccess(DepositLayer.Mantle, info.FactionMask);
        int companiesBefore = _game.NpcCompanies.Spawned.Count;

        _game.NpcCompanies.LastSpawnBySystem.Remove(Sol.ID);
        var colony = FactionSpawner.TrySpawn(_game, Sol, "iron", amcColony, Now);

        Assert.That(colony, Is.Null, "a deposit alone is not enough: the sponsor holds no mantle mine design");
        Assert.That(_game.NpcCompanies.Spawned.Count, Is.EqualTo(companiesBefore));
    }

    // ---------------------------------------------------------------- phase 5 UI items: projector

    [Test]
    public void TheProjector_ShowsEarthAsCrustL2_WithFullDeposits_ToItsStartOwner()
    {
        var earth = Earth;
        var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(earth, _player.Id);
        var geo = view.GetView<GeoSurveyView>();
        Assert.That(geo, Is.Not.Null);
        Assert.That(geo!.Level, Is.EqualTo(2), "the Earth start owner knows its crust");
        Assert.That(geo.IsSurveyComplete, Is.True);

        var deposits = view.GetView<MineralDepositsView>()!.Deposits.Where(r => r.Layer == DepositLayer.Crust).ToList();
        Assert.That(deposits, Is.Not.Empty);
        Assert.That(deposits.All(r => r.Access == DepositAccess.Full), Is.True);
        if (!earth.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        foreach (var row in deposits)
            Assert.That(row.Amount, Is.EqualTo(minerals.Minerals[row.MineralId].Amount.Actual), "full means the true amount");
    }

    [Test]
    public void TheProjector_ShowsAReconExemptBodyAsAtLeastL1_ToAFactionWithNoColonyThere()
    {
        var luna = Faction("Luna Concord");
        Assert.That(ColoniesOf(luna).Any(c => (c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB) ? cColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == Earth), Is.False);

        var geo = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(Earth, luna.Id).GetView<GeoSurveyView>();

        Assert.That(geo!.Level, Is.EqualTo(1), "recon exempt: at least L1, but not the owner's L2");
        Assert.That(geo.IsSurveyComplete, Is.False);
        // And it stays at the stored level for a body that is not exempt.
        var mars = NameLookup.GetFirstEntityWithName(Sol, "Mars");
        Assert.That(mars.TryGetDataBlob<GeoSurveyableDB>(out var marsGeo) && !marsGeo.ReconExempt, Is.True);
        Assert.That(new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(mars, _player.Id).GetView<GeoSurveyView>()!.Level,
            Is.EqualTo(GeoSurveyLevels.GetLevel(marsGeo!, _player.Id)));
    }

    [Test]
    public void TheProjector_ReadsStoredAccess_PartialAtL1_FullAtL2()
    {
        var mars = NameLookup.GetFirstEntityWithName(Sol, "Mars");
        if (!mars.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        if (!mars.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var viewer = Faction("Euro Consortium"); // no colony or survey on Mars
        int mask = Info(viewer).FactionMask;
        var projector = new Pulsar4X.Engine.Api.GameProjector(_game);
        Assert.That(minerals.Minerals, Is.Not.Empty);

        // L1: recon readings are partial in the engine, and the projector follows the mask.
        GeoSurveyLevels.MarkComplete(geo, viewer.Id, GeoSurveyLevels.ReconLevel);
        minerals.GrantFactionPartialAccess(mask);
        var rows = projector.ProjectEntity(mars, viewer.Id).GetView<MineralDepositsView>()!.Deposits.Where(r => r.Layer == DepositLayer.Crust).ToList();
        Assert.That(rows, Is.Not.Empty);
        Assert.That(rows.All(r => r.Access == DepositAccess.Partial), Is.True, "L1 reads partial");
        Assert.That(minerals.Minerals.Values.All(d => d.Amount.GetAccess(mask) == AccessLevel.Partial), Is.True);

        // L2: the engine grants full readings, and the projector shows those stored amounts.
        GeoSurveyLevels.GrantCrustAccess(minerals, mars, Info(viewer), _game, GeoSurveyLevels.CrustLevel);
        GeoSurveyLevels.MarkComplete(geo, viewer.Id, GeoSurveyLevels.CrustLevel);
        Assert.That(minerals.Minerals.Values.All(d => d.Amount.GetAccess(mask) == AccessLevel.Full), Is.True, "L2 is full in the engine");
        var view = projector.ProjectEntity(mars, viewer.Id);
        rows = view.GetView<MineralDepositsView>()!.Deposits.Where(r => r.Layer == DepositLayer.Crust).ToList();
        Assert.That(rows.All(r => r.Access == DepositAccess.Full), Is.True, "the projector follows the mask");
        foreach (var row in rows)
            Assert.That(row.Amount, Is.EqualTo(minerals.Minerals[row.MineralId].Amount.Actual));
        Assert.That(view.GetView<GeoSurveyView>()!.Level, Is.EqualTo(2));
    }

    // ---------------------------------------------------------------- phase 5 UI items: refusal on construction views

    [Test]
    public void TheConstructionView_GivesARefusal_ForALayerFacilityThatCannotBeBuiltHere()
    {
        var lunaFaction = Faction("Luna Concord");
        var info = Info(lunaFaction);
        var colony = ColoniesOf(lunaFaction).First();
        var seabedStation = MakeDesign(lunaFaction, "ui-seabed-station", "seabed-survey-station", ("Survey Speed", 10));
        var mantleStation = MakeDesign(lunaFaction, "ui-mantle-station", "mantle-survey-station", ("Survey Speed", 10));
        if (!colony.HasDataBlob<LocalConstructionDB>())
            colony.SetDataBlob(new LocalConstructionDB { PointsPerDay = 5 });

        // A crate (cargo-flagged) of a seabed station, parked in the warehouse.
        var crateDesign = new ComponentDesign
        {
            UniqueID = "ui-seabed-crate",
            Name = "Seabed Station Crate",
            CargoTypeID = "general-storage",
            MassPerUnit = 10,
            VolumePerUnit = 1,
            ComponentMountType = ComponentMountType.ShipCargo | ComponentMountType.PlanetInstallation,
        };
        crateDesign.AttributesByType[typeof(GroundSurveyAtb)] = new GroundSurveyAtb("seabed", 10);
        info.InternalComponentDesigns[crateDesign.UniqueID] = crateDesign;
        var crate = new ComponentInstance(crateDesign);
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        cargoStorageDB.AddCargoByUnit(crate, 1);

        var view = new Pulsar4X.Engine.Api.GameProjector(_game).ProjectEntity(colony, lunaFaction.Id).GetView<ConstructionView>();

        Assert.That(view!.Crates.Single(c => c.ComponentId == crate.ID).Refusal, Does.Contain("ocean"));
        Assert.That(view.SiteDesigns.Single(s => s.DesignId == seabedStation.UniqueID).Refusal, Does.Contain("ocean"));
        Assert.That(view.SiteDesigns.Single(s => s.DesignId == mantleStation.UniqueID).Refusal, Is.Null, "a moon has a mantle");
    }
}
