using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Logistics;
using Pulsar4X.Modding;
using Pulsar4X.Names;

namespace Pulsar4X.Tests;

/// <summary>
/// Multi-faction Earth, phase 0: the company shares Earth with three NPC blocs in both starts,
/// a second faction can found on a body another faction already holds, and every placed faction
/// is Friendly with Trade and Positions both ways.
/// </summary>
[TestFixture]
public class MultiFactionEarthTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";
    const string WarpTechStart = "Pulsar4x.Scenario.WarpTechStart";
    static readonly string[] Blocs = { "Americas Compact", "Sino-Pacific Coalition", "Euro Consortium" };

    static (Game game, Entity player) Start(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        return (result!.Value.game, result.Value.faction);
    }

    static List<Entity> Colonies(Game game) =>
        game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).ToList();

    static string BodyName(Entity colony) =>
        ((colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName;

    static Entity Faction(Game game, string name) =>
        game.Factions.Values.Single(f => (f.TryGetDataBlob<NameDB>(out var fNameDB) ? fNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == name);

    static long Pop(Entity colony) => (colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB) ? colonyColonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).Population.Values.Sum();

    [TestCase(WarpTechStart, "default-design-fission-plant-75", 5569)]
    [TestCase(EarlyTech, "default-design-thermal-plant-75", 5525)]
    public void BothStarts_PlaceThreeBlocsOnEarth_BesideTheSmallCompany(string scenario, string plant, long expectedCrewReq)
    {
        var (game, player) = Start(scenario);
        var earth = Colonies(game).Where(c => BodyName(c) == "Earth").ToList();
        Assert.That(earth, Has.Count.EqualTo(4), "company + three blocs");

        var company = earth.Single(c => c.FactionOwnerID == player.Id);
        Assert.That(Pop(company), Is.EqualTo(8000));
        Assert.That(ColonyCrewPoolDB.Of(company).Total, Is.EqualTo(100));
        if (!player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(factionInfoDB.Money.GetCurrentFunds(), Is.EqualTo(25_000_000m));

        // §5.4 staffing shrink, with starter mines, then the 15 MW warp Earth plant (power balance, 5 Dec 2026):
        // 6,110 CrewReq on warp-tech Earth's installations (it was 6,127 with the 75 MW plant).
        // Early-tech swaps the 75 MW thermal plant (37.5 crew, 37 as a long) for a 7 MW
        // plant (still the template floor of 10 crew), so the company is 6,100.
        // Since then the sensor rework's crew formula (14 Dec: a 250 t sensor needs 34, it was about 558) and the Launch
        // Complex folded into the Spaceport (19 Dec, its 50 crew gone): 5,569 on warp-tech Earth, 5,525 on early-tech.
        if (!company.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        long crewReq = componentInstancesDB.ComponentsByDesign.Values
            .SelectMany(list => list).Sum(i => (long)i.Design.CrewReq);
        TestContext.Out.WriteLine($"{scenario} company Earth CrewReq = {crewReq}");
        Assert.That(crewReq, Is.EqualTo(expectedCrewReq));
        // The 2,000-crew stock yard keeps its 400 assembly points; yards build only ships (no component points).
        if (!company.TryGetDataBlob<ComponentInstancesDB>(out var companyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var yard = companyComponentInstancesDB.ComponentsByDesign["default-design-shipyard"].Single().Design;
        Assert.That(yard.CrewReq, Is.EqualTo(2000));
        var points = yard.GetAttribute<Pulsar4X.Industry.IndustryAtb>().IndustryPoints;
        Assert.That(points.ContainsKey("component-construction"), Is.False);
        // Components still come from factories on the company's Earth colony.
        if (!company.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB2)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        long componentPoints = componentInstancesDB2.ComponentsByDesign.Values
            .SelectMany(list => list)
            .Where(i => i.Design.HasAttribute<Pulsar4X.Industry.IndustryAtb>())
            .Select(i => i.Design.GetAttribute<Pulsar4X.Industry.IndustryAtb>())
            .Where(a => a.IndustryPoints.ContainsKey("component-construction"))
            .Sum(a => (long)a.IndustryPoints["component-construction"]);
        TestContext.Out.WriteLine($"{scenario} company component-construction points = {componentPoints}");
        Assert.That(componentPoints, Is.GreaterThan(0), "the company can still build components somewhere");
        Assert.That(points["ship-assembly"], Is.EqualTo(400));

        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerInfo)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        foreach (var name in Blocs)
        {
            var bloc = Faction(game, name);
            var colony = earth.Single(c => c.FactionOwnerID == bloc.Id);
            if (!colony.TryGetDataBlob<NameDB>(out var colonyNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            Assert.That(colonyNameDB.DefaultName, Is.EqualTo(name));
            Assert.That(Pop(colony), Is.EqualTo(1_000_000), name);
            Assert.That(ColonyCrewPoolDB.Of(colony).Total, Is.EqualTo(200), name);
            if (!bloc.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.Money.GetCurrentFunds(), Is.EqualTo(50_000_000m), name);
            Assert.That(colony.HasDataBlob<LogiBaseDB>(), Is.True, name + " has a market (logistics) office");
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var colonyComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var designs = colonyComponentInstancesDB.ComponentsByDesign.Keys;
            Assert.That(designs, Does.Contain(plant), name);
            Assert.That(designs, Does.Not.Contain("default-design-shipyard"), name + ": the yard is the company's niche");

            // StartingItems, not UnlockAll: whatever the company has not researched is locked for the bloc too.
            Assert.That(info.Data.LockedTechs.Keys, Is.Not.Empty, name);
            // A bloc may know techs the company lacks in its specialisation (AMC agriculture/raw, SPC manufacturing,
            // ECN high tech), but nothing in the company's niche (warp, engines, jump points).
            var extras = playerInfo.Data.LockedTechs.Keys.Except(info.Data.LockedTechs.Keys).ToList();
            Assert.That(extras, Has.None.Contain("alcubierre"), name);
            // (A bloc that starts with Nuclear Power also starts with Nuclear Theory and Nuclear Engines, and that opens the nuclear
            // engine line for it: those are the one engine step a bloc may have that the company lacks.)
            // Chemical Rocketry is tech-conventional-engine; a bloc that has it in StartingItems opens the
            // tech-conventional-engine-* follow-ons. The early-tech company only has that foundation researchable,
            // so those ids would otherwise trip the "engine" substring. They are not a company-niche engine tech.
            Assert.That(extras.Where(id => !id.StartsWith("tech-nuclear-") && !id.StartsWith("tech-conventional-engine")),
                Has.None.Contain("engine"), name);
            Assert.That(extras, Has.None.Contain("jumppoint"), name);
            Assert.That(info.Data.LockedTechs.Keys, Is.SupersetOf(playerInfo.Data.LockedTechs.Keys.Except(extras)), name);
        }
        if (scenario == EarlyTech)
        {
            // Earth's company and three blocs, and Luna Concord, back in Early Tech since 22 Dec 2026 (c5c0a5d9c).
            Assert.That(Colonies(game), Has.Count.EqualTo(5), "no modern blocs or outposts left in Early Tech");
            Assert.That(Colonies(game).Count(c => BodyName(c) == "Luna"), Is.EqualTo(1), "Luna Concord");
        }
    }

    [Test]
    public void PlacedFactions_AreAllFriendly_WithTradeAndPositionsBothWays()
    {
        var (game, player) = Start(WarpTechStart);
        var placed = Blocs.Select(n => Faction(game, n)).Append(Faction(game, "Luna Concord")).Append(player).ToList();
        foreach (var a in placed)
        foreach (var b in placed)
        {
            if (a == b) continue;
            if (!a.TryGetDataBlob<NameDB>(out var aNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            if (!b.TryGetDataBlob<NameDB>(out var bNameDB)) throw new KeyNotFoundException(nameof(NameDB));
            string pair = aNameDB.DefaultName + " -> " + bNameDB.DefaultName;
            if (!a.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            Assert.That(info.Stances.TryGetValue(b.Id, out var stance) ? stance : (FactionStance?)null,
                Is.EqualTo(FactionStance.Friendly), pair);
            Assert.That(FactionStanceRules.Granted(game, a.Id, b.Id, FactionGrants.Positions), Is.True, pair);
            Assert.That(FactionStanceRules.CanTrade(game, a.Id, b.Id), Is.True, pair);
        }
    }

    [Test]
    public void ASecondFaction_CanFoundOnAHeldBody_ButNoFactionFoundsTwice()
    {
        var (game, player) = Start(WarpTechStart);
        var luna = Colonies(game).Single(c => (c.TryGetDataBlob<NameDB>(out var cNameDB) ? cNameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Luna Concord");
        if (!luna.TryGetDataBlob<ColonyInfoDB>(out var lunaColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var lunaBody = lunaColonyInfoDB.PlanetEntity;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var playerFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var species = playerFactionInfoDB.Species[0];
        Assert.That(lunaBody.TryGetFactionColonyOnBody(player.Id, out _), Is.False);
        Assert.That(lunaBody.ColoniesOnBody(), Has.Count.EqualTo(1));

        // Founding on Luna (which has a survey record) needs at least L1 recon.
        Assert.That(lunaBody.TryGetDataBlob<GeoSurveyableDB>(out var lunaSurvey), Is.True);
        GeoSurveyLevels.MarkComplete(lunaSurvey!, player.Id, GeoSurveyLevels.ReconLevel);

        Assert.That(game.OrderHandler.HandleOrder(CreateColonyOrder.CreateCommand(player, species, lunaBody)), Is.True);
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + System.TimeSpan.FromHours(1));

        Assert.That(lunaBody.TryGetFactionColonyOnBody(player.Id, out var founded), Is.True, "the company founded beside Luna Concord");
        Assert.That(founded, Is.Not.EqualTo(luna));
        Assert.That(lunaBody.ColoniesOnBody(), Has.Count.EqualTo(2));

        // The same faction cannot found again on a body it holds (Luna now, Earth from the start).
        Assert.That(game.OrderHandler.HandleOrder(CreateColonyOrder.CreateCommand(player, species, lunaBody)), Is.False);
        var earthBody = (Colonies(game).Single(c => c.FactionOwnerID == player.Id && BodyName(c) == "Earth").TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        Assert.That(game.OrderHandler.HandleOrder(CreateColonyOrder.CreateCommand(player, species, earthBody)), Is.False);
        Assert.That(earthBody.ColoniesOnBody(), Has.Count.EqualTo(4));
    }
}
