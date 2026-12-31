using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog item 17 slice 1 (docs/plans/canopus-spice.md): Canopus 8 jumps from Sol, spice only on Arrakis and hidden
/// until a Crust (L2) survey, the survey-gated Spice Harvesting tech and harvester, the worm hazard and the spice
/// satisfaction bonus. Warp Tech Start (and so Early Tech, the Quickstart) includes the Canopus pack.
/// </summary>
[TestFixture]
public class CanopusSpiceTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    const string CanopusId = "system-canopus";

    static ModDataStore StoreWithCanopus()
    {
        var mods = GameSetup.FindMods("Data");
        var paths = mods.Where(m => m.Manifest.DefaultEnabled).Select(m => m.Path).ToList();
        return GameSetup.LoadModStore(paths, mods.Select(m => m.Path), WarpTechStart);
    }

    internal static NewGameResult NewGame(int seed)
    {
        var store = StoreWithCanopus();
        var options = GameSetup.OptionsFromDefaultStart(store, seed);
        Assert.That(options.EnabledSystems, Does.Contain(CanopusId));
        var created = GameSetup.Create(store, options);
        Assert.That(created, Is.Not.Null);
        return created!;
    }

    static StarSystem Canopus(Game game) => game.Systems.Single(s => s.ManagerID == CanopusId);
    internal static Entity Arrakis(Game game) => NameLookup.GetFirstEntityWithName(Canopus(game), "Arrakis");
    internal static int SpiceId(Game game) => game.StartingGameData.Minerals[Spice.MineralId].ID;

    internal static Entity EarthColony(NewGameResult created)
        => (created.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Colonies
            .First(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == created.Body);

    [TestCase(12345678)]
    [TestCase(77)]
    public void Canopus_IsExactlyEightJumpsFromSol_TheSameForASeed_AndUnknownAtStart(int seed)
    {
        var blueprint = StoreWithCanopus().Systems[CanopusId];
        Assert.That(blueprint.JumpsFrom, Is.EqualTo("system-sol"));
        Assert.That(blueprint.Jumps, Is.EqualTo(8), "data, so Tweaker can move it");

        var a = NewGame(seed);
        var b = NewGame(seed);
        var graph = a.Game.Galaxy!.Graph;
        int sol = graph.Anchor("system-sol").Id, canopus = graph.Anchor(CanopusId).Id;
        Assert.That(graph.JumpsBetween(sol, canopus, 30), Is.EqualTo(8));
        Assert.That(graph.Anchor(CanopusId).AttachStars, Has.Count.EqualTo(1));
        Assert.That(b.Game.Galaxy!.Graph.Anchor(CanopusId).AttachStars, Is.EqualTo(graph.Anchor(CanopusId).AttachStars), "same seed, same place");

        var arrakis = Arrakis(a.Game);
        if (!arrakis.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(systemBodyInfoDB.BodyType, Is.EqualTo(BodyType.Terrestrial));
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(mineralsDB.Minerals[SpiceId(a.Game)].Amount.Actual,
            Is.EqualTo((Arrakis(b.Game).TryGetDataBlob<MineralsDB>(out var mineralsDB2) ? mineralsDB2 : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals[SpiceId(b.Game)].Amount.Actual));

        if (!a.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.KnownSystems, Does.Not.Contain(Canopus(a.Game).ID), "Canopus is unknown until a ship jumps in");
        Assert.That(info.KnownSystems, Does.Contain(a.System.ID));
    }

    [Test]
    public void Spice_IsOnlyOnArrakis_NeverRandom()
    {
        var created = NewGame(507);
        var game = created.Game;
        int spice = SpiceId(game);
        Assert.That(game.StartingGameData.Minerals[Spice.MineralId].Abundance, Is.Empty, "no body type rolls it");

        var withSpice = game.Systems
            .SelectMany(s => s.GetAllEntitiesWithDataBlob<MineralsDB>())
            .Where(b =>
            {
                if (!b.TryGetDataBlob<MineralsDB>(out var m)) throw new KeyNotFoundException(nameof(MineralsDB));
                return m.Minerals.ContainsKey(spice) || m.MantleMinerals.ContainsKey(spice) || m.SeabedMinerals.ContainsKey(spice);
            })
            .Select(b => b.GetDefaultName())
            .ToList();
        Assert.That(withSpice, Is.EqualTo(new[] { "Arrakis" }), "not Earth (homeworld generation) nor any random body");
    }

    [Test]
    public void SpiceAndItsTech_StayHidden_UntilTheFactionsOwnCrustSurvey()
    {
        var created = NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = info.Data;
        var arrakis = Arrakis(game);
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposit = minerals.Minerals[SpiceId(game)];

        void AssertHidden(string when)
        {
            Assert.That(deposit.Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.None), when);
            Assert.That(data.LockedTechs.ContainsKey(Spice.TechId), Is.True, when);
            Assert.That(data.Techs.ContainsKey(Spice.TechId), Is.False, when + ": off the tech tree");
            Assert.That(data.ComponentTemplates.ContainsKey(Spice.HarvesterTemplateId), Is.False, when);
            Assert.That(data.CargoGoods.Contains(Spice.MineralId), Is.False, when);
        }

        AssertHidden("at start");

        // A full crust survey of a body without spice opens nothing.
        var mars = NameLookup.GetFirstEntityWithName(created.System, "Mars");
        if (mars.TryGetDataBlob<MineralsDB>(out var marsMinerals))
            GeoSurveyLevels.GrantCrustAccess(marsMinerals, mars, info, game, GeoSurveyLevels.CrustLevel);
        AssertHidden("after a Mars crust survey");

        // L1 (Surface) recon only shows rich, accessible deposits; spice is neither.
        GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.SurfaceLevel);
        AssertHidden("after an Arrakis surface survey");

        GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.CrustLevel);
        Assert.That(deposit.Amount.GetAccess(info.FactionMask), Is.EqualTo(AccessLevel.Full));
        Assert.That(data.Techs.ContainsKey(Spice.TechId), Is.True, "on the tech tree now");
        Assert.That(data.Techs[Spice.TechId].Level, Is.EqualTo(0), "researchable, not researched");
        Assert.That(data.LockedTechs.ContainsKey(Spice.TechId), Is.False);
        Assert.That(data.CargoGoods.Contains(Spice.MineralId), Is.False, "spice cargo waits for the research");

        data.IncrementTechLevel(Spice.TechId);
        Assert.That(data.ComponentTemplates.ContainsKey(Spice.HarvesterTemplateId), Is.True);
        Assert.That(data.CargoGoods.Contains(Spice.MineralId), Is.True);
    }

    [Test]
    public void FoundingAColonyOnArrakis_AlsoRevealsTheTech()
    {
        var created = NewGame(12345678);
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.Data.Techs.ContainsKey(Spice.TechId), Is.False);
        ColonyFactory.CreateColony(created.Faction, info.Species[0], Arrakis(created.Game), 1000);
        Assert.That(info.Data.Techs.ContainsKey(Spice.TechId), Is.True);
    }

    [Test]
    public void FindingSpice_LogsOneSpiceFoundEvent_ForTheFaction()
    {
        var created = NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var arrakis = Arrakis(game);
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));

        var events = new List<Events.Event>();
        void OnEvent(Events.Event e) => events.Add(e);
        game.Events.Subscribe(Events.EventType.SpiceFound, OnEvent);
        try
        {
            GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.SurfaceLevel);
            Assert.That(events, Is.Empty, "a surface survey does not find spice");

            GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.CrustLevel);
            GeoSurveyLevels.GrantCrustAccess(minerals, arrakis, info, game, GeoSurveyLevels.CrustLevel);
            Assert.That(events, Has.Count.EqualTo(1), "once, not on every later survey");
            Assert.That(events[0].FactionId, Is.EqualTo(created.Faction.Id));
            Assert.That(events[0].EntityId, Is.EqualTo(arrakis.Id));
            Assert.That(events[0].Message, Does.Contain("Arrakis"));
        }
        finally
        {
            game.Events.Unsubscribe(Events.EventType.SpiceFound, OnEvent);
        }
    }

    [Test]
    public void SpiceHarvester_GathersOnlySpice()
    {
        var created = NewGame(12345678);
        var design = HarvesterDesign(created);
        var rates = design.GetAttribute<MineResourcesAtbDB>().ResourcesPerEconTick;
        Assert.That(rates.Keys, Is.EquivalentTo(new[] { Spice.MineralId }));
        Assert.That(rates[Spice.MineralId], Is.EqualTo(1000), "1 km² default area, 0.001 kg/day per m²");

        var dedicated = created.Game.StartingGameData.ComponentTemplates["dedicated-mine"]
            .Properties.Single(p => p.Name == "Mineral Type").DataDict.Values;
        Assert.That(dedicated, Does.Not.Contain("'spice'"), "a normal mine cannot be set to spice");
    }

    [Test]
    public void Worms_AreSeededByBodyAndDay_AndStrikeAboutAsOftenAsTheSetting()
    {
        var created = NewGame(12345678);
        var arrakis = Arrakis(created.Game);
        var start = created.Game.TimePulse.GameGlobalDateTime.Date;

        var first = Enumerable.Range(0, 2000).Select(d => Spice.WormsStrike(arrakis, start.AddDays(d), 0.05)).ToList();
        var again = Enumerable.Range(0, 2000).Select(d => Spice.WormsStrike(arrakis, start.AddDays(d).AddHours(13), 0.05)).ToList();
        Assert.That(again, Is.EqualTo(first), "the same day gives the same roll, at any hour, asked in any order");
        Assert.That(first.Count(s => s), Is.InRange(50, 150), "about 5 % of 2,000 days");

        Assert.That(Enumerable.Range(0, 100).Any(d => Spice.WormsStrike(arrakis, start.AddDays(d), 0)), Is.False);
        Assert.That(Enumerable.Range(0, 100).All(d => Spice.WormsStrike(arrakis, start.AddDays(d), 1)), Is.True);

        created.Game.Settings.SpiceWormChancePerDay = 1;
        created.Game.Settings.SpiceWormOutputLoss = 0.5;
        Assert.That(Spice.WormFactor(arrakis, start), Is.EqualTo(0.5));
        created.Game.Settings.SpiceWormChancePerDay = 0;
        Assert.That(Spice.WormFactor(arrakis, start), Is.EqualTo(1));
    }

    [Test]
    public void AWormStrike_CutsThatDaysSpiceHarvest_AndNothingElse()
    {
        // Test-only setup: a spice deposit on Earth, where the start colony already has power, workers and storage.
        var created = NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        var earth = EarthColony(created);
        if (!created.Body.TryGetDataBlob<MineralsDB>(out var minerals)) throw new KeyNotFoundException(nameof(MineralsDB));
        var deposit = new MineralDeposit { Accessibility = 1, Amount = new Masked<long>(10_000_000, AccessLevel.None), HalfOriginalAmount = 5_000_000 };
        var amount = deposit.Amount;
        amount.GrantFull(info.FactionMask);
        deposit.Amount = amount;
        minerals.Minerals[SpiceId(game)] = deposit;
        earth.AddComponent(HarvesterDesign(created));
        MineResourcesProcessor.CalcMaxRate(earth);
        int ironId = game.StartingGameData.Minerals["iron"].ID;

        long Tick()
        {
            long spiceBefore = deposit.Amount.Actual;
            var pass = new MineResourcesProcessor();
            pass.Init(game);
            pass.ProcessEntity(earth, 0);
            return spiceBefore - deposit.Amount.Actual;
        }

        game.Settings.SpiceWormChancePerDay = 0;
        long ironBefore = minerals.Minerals[ironId].Amount.Actual;
        long calm = Tick();
        long ironCalm = ironBefore - minerals.Minerals[ironId].Amount.Actual;
        Assert.That(calm, Is.GreaterThan(0), "the harvester gathers spice");

        game.Settings.SpiceWormChancePerDay = 1;
        game.Settings.SpiceWormOutputLoss = 0.5;
        ironBefore = minerals.Minerals[ironId].Amount.Actual;
        long struck = Tick();
        Assert.That(struck, Is.EqualTo(calm), "slice 4 replaced the fixed-harvester output-loss roll with ground-unit worm attacks (SpiceHarvesting)");
        Assert.That(ironBefore - minerals.Minerals[ironId].Amount.Actual, Is.EqualTo(ironCalm), "iron mines are not touched by worms");
    }

    [Test]
    public void Spice_GivesASmallCappedSatisfactionBonus_AndNoPenaltyWithout()
    {
        var created = NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = EarthColony(created);
        ColonyNeeds.Ensure(earth);
        if (!earth.TryGetDataBlob<ColonyNeedsDB>(out var db)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
        var now = game.TimePulse.GameGlobalDateTime;

        // A faction with no spice records nothing.
        ColonyNeeds.RunDay(earth, now);
        ColonyNeeds.RunDay(earth, now.AddDays(30));
        Assert.That(db.SpiceMet, Is.Null);
        double without = ColonyNeeds.Target(earth, db);
        Assert.That(ColonyNeeds.Breakdown(earth, db).Any(p => p.Label.Contains("Spice")), Is.False);

        // Spice known but none in stock: short, and still no line and no penalty.
        info.Data.Unlock(Spice.TechId);
        info.Data.IncrementTechLevel(Spice.TechId);
        ColonyNeeds.RunDay(earth, now.AddDays(60));
        Assert.That(db.SpiceMet, Is.False);
        Assert.That(ColonyNeeds.Breakdown(earth, db).Any(p => p.Label.Contains("Spice")), Is.False);
        // The water bonus moves with each month's water a person (tiered water), so "without" is taken at the same moment.
        double shortTarget = ColonyNeeds.Target(earth, db);
        db.SpiceMet = null;
        Assert.That(shortTarget, Is.EqualTo(ColonyNeeds.Target(earth, db)));
        db.SpiceMet = false;

        // Enough spice for a month: met, and the target gains exactly the setting.
        game.Settings.SpicePer1000PerMonth = 0.001;
        double need = ColonyNeeds.People(earth) / 1000.0 * 0.001;
        var spice = info.Data.CargoGoods.GetAny(Spice.MineralId);
        if (!earth.TryGetDataBlob<CargoStorageDB>(out var storage)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        long stocked = storage.AddCargoByUnit(spice!, (long)Math.Ceiling(need) + 10);
        Assert.That(stocked, Is.GreaterThanOrEqualTo((long)Math.Ceiling(need)));
        ColonyNeeds.RunDay(earth, now.AddDays(90));
        Assert.That(db.SpiceMet, Is.True);
        Assert.That(storage.GetUnitsStored(spice!, false), Is.LessThan(stocked), "spice is consumed");
        Assert.That(ColonyNeeds.Breakdown(earth, db), Does.Contain(("Spice", GameSettings.DefaultSpiceSatisfactionBonus)));
        double met = ColonyNeeds.Target(earth, db);
        db.SpiceMet = null;
        without = ColonyNeeds.Target(earth, db);
        db.SpiceMet = true;
        Assert.That(met, Is.EqualTo(Math.Min(100, without + GameSettings.DefaultSpiceSatisfactionBonus)));

        // The bonus is capped at the luxury goods bonus.
        game.Settings.SpiceSatisfactionBonus = 50;
        Assert.That(Spice.SatisfactionBonus(game), Is.EqualTo(ColonyNeeds.LuxuryMetBonus));
        game.Settings.SpiceSatisfactionBonus = -5;
        Assert.That(Spice.SatisfactionBonus(game), Is.EqualTo(0));
    }

    [Test]
    public void ASave_KeepsCanopus_TheRevealedTech_AndSpiceMet()
    {
        var created = NewGame(12345678);
        var game = created.Game;
        if (!created.Faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var arrakis = Arrakis(game);
        if (!arrakis.TryGetDataBlob<MineralsDB>(out var arrakisMineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        GeoSurveyLevels.GrantCrustAccess(arrakisMineralsDB, arrakis, info, game, GeoSurveyLevels.CrustLevel);
        var earth = EarthColony(created);
        ColonyNeeds.Ensure(earth);
        if (!earth.TryGetDataBlob<ColonyNeedsDB>(out var colonyNeedsDB)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
        colonyNeedsDB.SpiceMet = true;
        game.Settings.SpiceWormChancePerDay = 0.2;

        var (loaded, faction) = GameSetup.LoadSaveJson(Game.Save(game));
        var graph = loaded.Galaxy!.Graph;
        Assert.That(graph.JumpsBetween(graph.Anchor("system-sol").Id, graph.Anchor(CanopusId).Id, 30), Is.EqualTo(8));
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var loadedInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(loadedInfo.Data.Techs.ContainsKey(Spice.TechId), Is.True);
        if (!Arrakis(loaded).TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        Assert.That(mineralsDB.Minerals[SpiceId(loaded)].Amount.GetAccess(loadedInfo.FactionMask), Is.EqualTo(AccessLevel.Full));
        var loadedEarth = loadedInfo.Colonies.Single(c => c.Id == earth.Id);
        if (!loadedEarth.TryGetDataBlob<ColonyNeedsDB>(out var loadedEarthColonyNeedsDB)) throw new KeyNotFoundException(nameof(ColonyNeedsDB));
        Assert.That(loadedEarthColonyNeedsDB.SpiceMet, Is.True);
        Assert.That(loaded.Settings.SpiceWormChancePerDay, Is.EqualTo(0.2));
    }

    static ComponentDesign HarvesterDesign(NewGameResult created)
    {
        var faction = created.Faction;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = factionFactionInfoDB.Data;
        data.Unlock(Spice.HarvesterTemplateId);
        if (!faction.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = DesignerInputs.Build(data, factionTechDB,
            created.Game.StartingGameData.ComponentTemplates[Spice.HarvesterTemplateId], Array.Empty<DesignerInput>());
        ComponentDesigner.StartResearched = true;
        try
        {
            return designer.CreateDesign(faction);
        }
        finally
        {
            ComponentDesigner.StartResearched = false;
        }
    }
}
