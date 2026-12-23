using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Industry;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>Multi-faction phase 8 small items: bloc specialisations, Luna's fixed deposits, the research category, NPC input supply.</summary>
[TestFixture]
[NonParallelizable]
public class MultiFactionEarthBlocDataTests
{
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";

    Game _game = null!;
    Entity _player = null!;
    Entity _company = null!;
    Entity _ecn = null!;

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
        _company = Colonies().Single(c => c.FactionOwnerID == _player.Id && BodyName(c) == "Earth");
        _ecn = Named("Euro Consortium");
    }

    List<Entity> Colonies() => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();
    static string BodyName(Entity c) => ((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;
    Entity Named(string name) => Colonies().Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);
    static FactionInfoDB Info(Entity c) => c.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    static ColonyCrewPoolDB Pool(Entity c) => ColonyCrewPoolDB.Of(c);
    int Species => (_ecn.TryGetDataBlob<ColonyInfoDB>(out var ecnColonyInfoDB) ? ecnColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population.Keys.First();

    /// <summary>Gets the blocs' first daily pass done (the listing is set up there).</summary>
    void FirstPass()
    {
        foreach (var c in Colonies())
            CrewMarket.RunDay(c, c.StarSysDateTime);
    }


    [Test]
    public void Blocs_KnowTechsInTheirSpecialism_AndNotEachOthers()
    {
        bool Knows(Entity c, string tech) => Info(c).Data.Techs[tech].Level > 0;
        var amc = Named("Americas Compact");
        var spc = Named("Sino-Pacific Coalition");
        Assert.That(Knows(amc, "tech-life-support-efficiency"), "AMC: agriculture");
        Assert.That(Knows(amc, "tech-base-metals"), "AMC: raw materials (Base Metals in place of Mining Production)");
        Assert.That(Knows(amc, "tech-mining-production"), Is.False, "AMC: Base Metals replaces its Mining Production start");
        Assert.That(Knows(spc, "tech-bulk-ore"), "SPC: Bulk Ore");
        Assert.That(Knows(_ecn, "tech-strategic-minerals"), "ECN: Strategic Minerals");
        foreach (var group in new[] { "tech-bulk-ore", "tech-base-metals", "tech-strategic-minerals" })
            Assert.That(Info(_company).Data.Techs.TryGetValue(group, out var t) && t.Level > 0, Is.False, "the player starts with no group tech: " + group);
        Assert.That(Knows(spc, "tech-construction-automation"), "SPC: manufacturing");
        Assert.That(Knows(spc, "tech-factory-max-size"), "SPC: manufacturing");
        Assert.That(Knows(_ecn, "tech-fuel-cells"), "ECN: high tech");
        Assert.That(Knows(_ecn, "tech-reactor-power-density"), "ECN: high tech");
        Assert.That(Knows(amc, "tech-construction-automation"), Is.False, "amc " + "tech-construction-automation");
        Assert.That(Knows(amc, "tech-industrial-energy-efficiency"), Is.False, "amc " + "tech-industrial-energy-efficiency");
        Assert.That(Knows(spc, "tech-life-support-efficiency"), Is.False, "spc " + "tech-life-support-efficiency");
        Assert.That(Knows(spc, "tech-mining-production"), Is.False, "spc " + "tech-mining-production");
        Assert.That(Knows(amc, "tech-reactor-power-density"), Is.False, "amc " + "tech-reactor-power-density");
        Assert.That(Knows(spc, "tech-fuel-cells"), Is.False, "spc " + "tech-fuel-cells");
        Assert.That(Knows(_ecn, "tech-construction-automation"), Is.False, "_ecn " + "tech-construction-automation");
        Assert.That(Knows(_ecn, "tech-life-support-efficiency"), Is.False, "_ecn " + "tech-life-support-efficiency");
    }

    [Test]
    public void Luna_HasAFixedSetOfDeposits_NotJustIron()
    {
        var luna = Named("Luna Concord");
        var names = Info(luna).Data.CargoGoods.GetMineralsList().ToDictionary(m => m.ID, m => m.Name.ToLowerInvariant());
        if (!luna.TryGetDataBlob<ColonyInfoDB>(out var lunaColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        if (!lunaColonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB)) throw new KeyNotFoundException(nameof(MineralsDB));
        var present = mineralsDB.Minerals.Keys
            .Select(id => names[id]).ToList();
        Assert.That(present, Is.SupersetOf(new[] { "iron", "aluminium", "silicon", "titanium" }));
        Assert.That(present.Count, Is.GreaterThanOrEqualTo(6));
        Assert.That(present, Does.Not.Contain("water"), "Luna still buys its water");
    }

    [Test]
    public void AsteroidMiningTech_IsInMining()
    {
        Assert.That(Info(_company).Data.Techs["tech-asteroid-mining"].Category, Is.EqualTo("tech-category-mining"));
    }

    [Test]
    public void Spc_MakesPlastic_SoTheBlocsThatBuyItKeepGettingSome()
    {
        var spc = Named("Sino-Pacific Coalition");
        var amc = Named("Americas Compact");
        // A rate check over ten days (the old 14 x 30-day run took two minutes). SPC makes 150 plastic a day
        // (5,000 -> 5,150 on day 1) and ECN's use is 50 a day, so with SPC's stock only growing and ECN's working
        // stock (20,000 plastic, 20,000 hydrocarbons) far above its floor, neither runs dry over the two years.
        const int days = 10;
        double spcBefore = ColonyNeeds.Stock(spc, "plastic");
        double ecnBefore = ColonyNeeds.Stock(_ecn, "plastic");
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(days));
        Assert.That(_game.TimePulse.LastFault, Is.Null);
        double spcRate = (ColonyNeeds.Stock(spc, "plastic") - spcBefore) / days;
        double ecnRate = (ColonyNeeds.Stock(_ecn, "plastic") - ecnBefore) / days;
        // NPC trade fixes: a short bloc now bids the seed ask, so AMC (10 a day) buys from SPC too, not only ECN
        // (50 a day): SPC's 150 a day less both blocs' use is 90 a day.
        Assert.That(spcRate, Is.GreaterThanOrEqualTo(150 - 50 - 10), "SPC keeps making plastic: its stock grows by its output less both blocs' use");
        Assert.That(ecnRate, Is.GreaterThanOrEqualTo(-60), "ECN uses about 50 plastic a day, not more");
        Assert.That(spcRate + ecnRate, Is.GreaterThan(0), "SPC's output covers ECN's use, so the stock the blocs draw on only grows");
        Assert.That(ColonyNeeds.Stock(_ecn, "plastic"), Is.GreaterThanOrEqualTo(1500), "ECN keeps its working stock of plastic");
        Assert.That(ColonyNeeds.Stock(_ecn, "hydrocarbons"), Is.GreaterThanOrEqualTo(750), "ECN keeps its working stock of hydrocarbons");
        Assert.That(ColonyNeeds.Stock(amc, "plastic"), Is.GreaterThan(0), "AMC gets plastic too");
    }
}
