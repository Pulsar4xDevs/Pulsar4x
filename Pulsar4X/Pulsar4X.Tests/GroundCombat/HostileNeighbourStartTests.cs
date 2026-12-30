using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The Hostile Neighbour scenario: the Early Tech start with an enemy as large as the player about 1,000 km away over land.</summary>
[TestFixture]
[NonParallelizable]
public class HostileNeighbourStartTests
{
    const string Scenario = "Pulsar4x.Scenario.HostileNeighbour", RivalName = "Red Coast Combine", IndustrialBase = "tech-industry-basics";

    static (Game Game, StarSystem System, Entity Player, Entity Home, Entity Rival, Entity Camp) Start(int seed)
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, seed);
        created.Game.Settings.EnforceSingleThread = true;
        var colonies = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>();
        var rival = created.Game.Factions.Values.Single(f => f.GetDefaultName() == RivalName);
        return (created.Game, created.System, created.Faction, colonies.Single(c => c.FactionOwnerID == created.Faction.Id), rival, colonies.Single(c => c.FactionOwnerID == rival.Id));
    }

    static List<Entity> ShipsOf(StarSystem system, Entity faction) => system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == faction.Id).ToList();
    static List<Entity> ArmiesOf(StarSystem system, Entity faction) => system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.FactionOwnerID == faction.Id).ToList();
    static long People(Entity colony) => colony.Need<ColonyInfoDB>().Population.Values.Sum();

    static void Run(Game game, int days, Action<int> eachDay)
    {
        for (int day = 1; day <= days; day++)
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddDays(1));
            Assert.That(game.TimePulse.LastFault, Is.Null, $"the clock runs without a fault on day {day}");
            eachDay(day);
        }
    }

    [TestCase(NewGameRequests.DefaultMasterSeed)]
    [TestCase(7)]
    [TestCase(2024)]
    public void BothStartAlike_AThousandKmApart_AndHostile_ButOnlyThePlayerHasAShip(int seed)
    {
        var (game, system, player, home, rival, camp) = Start(seed);

        // Where they are.
        var body = home.Need<ColonyInfoDB>().PlanetEntity;
        Assert.That(camp.Need<ColonyInfoDB>().PlanetEntity, Is.EqualTo(body));
        double radius = GroundArmies.RadiusM(body);
        RoutePoint ours = GroundArmies.SiteOf(home)!.Value, theirs = GroundArmies.SiteOf(camp)!.Value;
        var road = LandRoutes.Find(BodySurfaces.SurfaceFor(body), ours, theirs, game.GroundCombat.Rules);
        Assert.That(road, Is.Not.Null, "land joins them");
        TestContext.Out.WriteLine($"{home.GetDefaultName()} at {ours}, {camp.GetDefaultName()} at {theirs}: {LandRoutes.DistanceKm(ours, theirs, radius):F0} km, {LandRoutes.LengthKm(road!, radius):F0} km over land");
        Assert.That(LandRoutes.DistanceKm(ours, theirs, radius), Is.InRange(1000, 1200));
        Assert.That(LandRoutes.LengthKm(road!, radius), Is.InRange(1000, 1200));
        // The other colonies on Earth take their places after these two, away from them.
        foreach (var other in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>().Where(c => c != home && c != camp && c.Need<ColonyInfoDB>().PlanetEntity == body))
        {
            Assert.That(other.Id, Is.GreaterThan(camp.Id));
            Assert.That(new[] { ours, theirs }.Min(site => LandRoutes.DistanceKm(site, GroundArmies.SiteOf(other)!.Value, radius)), Is.GreaterThan(499), other.GetDefaultName());
        }

        // What they know: Industrial Base with what it opens, and nothing after it.
        FactionInfoDB us = player.Need<FactionInfoDB>(), them = rival.Need<FactionInfoDB>();
        var stock = game.StartingGameData.Techs;
        foreach (var info in new[] { us, them })
        {
            Assert.That(info.Data.Techs.Values.Where(t => t.Level > 0 && stock.ContainsKey(t.UniqueID)).Select(t => (t.UniqueID, t.Level)), Is.EqualTo(new[] { (IndustrialBase, 1) }));
            foreach (string opened in stock[IndustrialBase].Unlocks[1])
                Assert.That(stock.ContainsKey(opened) ? info.Data.IsResearchable(opened) : info.Data.ComponentTemplates.ContainsKey(opened), Is.True, opened);
        }

        // At war, for both of them, and nobody else is.
        Assert.That((us.Stances[rival.Id], them.Stances[player.Id]), Is.EqualTo((FactionStance.Hostile, FactionStance.Hostile)));
        Assert.That(us.Stances.Where(s => s.Value == FactionStance.Hostile).Select(s => s.Key), Is.EqualTo(new[] { rival.Id }));
        Assert.That(GroundArmies.Hostile(game, player.Id, rival.Id) && GroundArmies.Hostile(game, rival.Id, player.Id), Is.True);
        Assert.That(FactionStanceRules.Granted(game, rival.Id, player.Id, FactionGrants.Trade), Is.False);

        // What they have.
        static Dictionary<string, int> Installations(Entity colony) => colony.Need<ComponentInstancesDB>().AllComponents.Values.GroupBy(c => c.Design.Name).ToDictionary(g => g.Key, g => g.Count());
        Assert.That(People(camp), Is.EqualTo(People(home)));
        Assert.That(them.Money.GetCurrentFunds(), Is.EqualTo(us.Money.GetCurrentFunds()));
        Assert.That(Installations(camp), Is.EquivalentTo(Installations(home)));
        foreach (string good in new[] { "food", "water", "iron", "structural-steel", "light-structure", "precision-assembly", "fluid-system", "hydrocarbons", "electronics" })
            Assert.That(ArmyRaising.StockKg(camp, good), Is.GreaterThan(0).And.EqualTo(ArmyRaising.StockKg(home, good)), good);
        Assert.That((GroundTraining.TrainedSoldiers(home), GroundTraining.TrainedSoldiers(camp)), Is.EqualTo((200, 200)));
        Assert.That(ArmiesOf(system, player).Concat(ArmiesOf(system, rival)), Is.Empty, "no army is given to either");
        Assert.That(game.Settings.FreeArmies, Is.False);
        Assert.That(ShipsOf(system, player).Select(s => s.GetDefaultName()), Is.EqualTo(new[] { "Starship I" }));
        Assert.That(game.Systems.SelectMany(s => ShipsOf(s, rival)), Is.Empty);
        Assert.That(them.NpcEconomy && NpcGroundCombatAi.IsNpcGroundFaction(game, rival), Is.True);
    }

    /// <summary>Its riflemen walk for a month. They have the supply and fuel trucks for that with them, so they arrive fed and go in at once.</summary>
    [Test]
    public void TheNeighbour_RunsItsEconomy_AndStormsABaseThatNobodyGuards()
    {
        var (game, system, player, home, rival, camp) = Start(NewGameRequests.DefaultMasterSeed);
        var info = rival.Need<FactionInfoDB>();
        int raised = 0, marched = 0, stormed = 0;
        double hungry = 0, lowest = 100;
        string went = "";
        Run(game, 60, day =>
        {
            var armies = ArmiesOf(system, rival);
            if (raised == 0 && armies.Count > 0) raised = day;
            if (marched == 0 && armies.FirstOrDefault(a => a.Need<ArmyDB>().Marching) is { } first)
                (marched, went) = (day, string.Join(", ", first.Need<ArmyDB>().Groups.GroupBy(g => g.GroupDesignId).Select(g => $"{g.Count()} {g.Key}")));
            if (stormed == 0 && home.HasDataBlob<InteriorFightDB>()) stormed = day;
            if (stormed == 0)
                foreach (var g in armies.SelectMany(a => a.Need<ArmyDB>().Groups))
                    (hungry, lowest) = (Math.Max(hungry, g.HungryDays), Math.Min(lowest, g.Morale));
        });
        TestContext.Out.WriteLine($"raised on day {raised}, on the march on day {marched} with {went}, in the base on day {stormed}; the base is {(home.FactionOwnerID == rival.Id ? "lost" : "held")}; funds {info.Money.GetCurrentFunds():N0}");
        foreach (var decision in rival.Need<FactionAiDB>().Log)
            TestContext.Out.WriteLine($"  {decision}");

        Assert.That(raised, Is.InRange(14, 30), "it leaves the player some time");
        Assert.That(marched, Is.GreaterThanOrEqualTo(raised));
        Assert.That(went, Does.Contain("rifle-section").And.Contain("supply-column").And.Contain("fuel-column"));
        Assert.That(stormed, Is.InRange(marched + 25, marched + 35), "a month on foot");
        Assert.That((hungry, lowest), Is.EqualTo((0.0, 100.0)), "it does not go hungry on the way");
        Assert.That(info.Money.GetCurrentFunds(), Is.Positive);
        Assert.That(info.Data.Techs.Values.Sum(t => t.ResearchProgress), Is.Positive, "its laboratory works");
        Assert.That(rival.Need<FactionAiDB>().Faults, Is.Zero);
    }

    /// <summary>The AI goes only for what it is a tenth stronger than.</summary>
    [Test]
    public void AGuardOfTheTrainedSoldiers_KeepsTheNeighbourAtHome()
    {
        var (game, system, player, home, rival, _) = Start(NewGameRequests.DefaultMasterSeed);
        var guard = new Dictionary<string, int> { ["rifle-section"] = 20 };
        var cost = ArmyRaising.CostOf(guard, game.StartingGameData);
        Assert.That(ArmyRaising.Refusal(home, cost, game.GroundCombat.Rules.Raising!), Is.Null, "the start has what an army needs");
        ArmyRaising.Pay(home, cost);
        GroundArmies.Raise(home, "Home Guard", guard, ArmyPosture.Defend, cost.MusterTime(game.GroundCombat.Rules.Raising!));
        Run(game, 60, _ => { });
        foreach (var army in system.GetAllEntitiesWithDataBlob<ArmyDB>().Where(a => a.FactionOwnerID == player.Id || a.FactionOwnerID == rival.Id))
            TestContext.Out.WriteLine($"{army.GetDefaultName()}: strength {NpcGroundCombatAi.EstimateStrength(army.Need<ArmyDB>().Groups, game.StartingGameData):F0}, battle {army.Need<ArmyDB>().BattleId}, marching {army.Need<ArmyDB>().Marching}");
        Assert.That(home.FactionOwnerID, Is.EqualTo(player.Id));
        Assert.That(ArmiesOf(system, rival), Is.Not.Empty);
        Assert.That(ArmiesOf(system, rival).Any(a => a.Need<ArmyDB>().Marching), Is.False);
    }

    /// <summary>Each side has one Ground Training Base with power and staff. It trains new people once the first 200 soldiers are in an army, and the neighbour raises more from them.</summary>
    [Test]
    public void BothTrainNewSoldiers_AndTheNeighbourRaisesASecondArmyFromThem()
    {
        var (game, system, player, home, rival, camp) = Start(NewGameRequests.DefaultMasterSeed);
        const string trainingBase = "default-design-ground-training-base";
        foreach (var colony in new[] { home, camp })
        {
            Assert.That(colony.Need<ComponentInstancesDB>().GetComponentsBySpecificDesign(trainingBase).Count(c => c.IsEnabled), Is.EqualTo(1), colony.GetDefaultName());
            Assert.That(GroundTraining.HousingCapacity(colony), Is.EqualTo(200), colony.GetDefaultName());
        }
        var guard = new Dictionary<string, int> { ["rifle-section"] = 20 };
        var cost = ArmyRaising.CostOf(guard, game.StartingGameData);
        ArmyRaising.Pay(home, cost);
        GroundArmies.Raise(home, "Home Guard", guard, ArmyPosture.Defend, cost.MusterTime(game.GroundCombat.Rules.Raising!));
        Assert.That(GroundTraining.TrainedSoldiers(home), Is.Zero);

        int trainees = 0, refilled = 0, secondArmy = 0;
        double leastPower = 1, leastStaff = 1;
        Run(game, 75, day =>
        {
            foreach (var colony in new[] { home, camp })
            {
                leastPower = Math.Min(leastPower, ColonyPowerProcessor.Satisfaction(colony, PowerTier.Control));
                leastStaff = Math.Min(leastStaff, Workforce.Share(colony, StaffTier.Control));
            }
            trainees = Math.Max(trainees, GroundTraining.InTraining(camp));
            if (refilled == 0 && GroundTraining.TrainedSoldiers(home) == 200) refilled = day;
            if (secondArmy == 0 && ArmiesOf(system, rival).Count > 1) secondArmy = day;
            if (day % 5 == 0)
                TestContext.Out.WriteLine($"day {day}: home {GroundTraining.TrainedSoldiers(home)} trained, {GroundTraining.InTraining(home)} in training; camp {GroundTraining.TrainedSoldiers(camp)}, {GroundTraining.InTraining(camp)}; its armies: {string.Join(", ", ArmiesOf(system, rival).Select(a => $"{a.GetDefaultName()} {a.Need<ArmyDB>().Groups.Count} groups, marching {a.Need<ArmyDB>().Marching}"))}");
        });
        TestContext.Out.WriteLine($"refilled on day {refilled}, second army on day {secondArmy}, most trainees {trainees}, least power {leastPower:P0}, least staff {leastStaff:P0}, its funds {rival.Need<FactionInfoDB>().Money.GetCurrentFunds():N0}");

        Assert.That((leastPower, leastStaff), Is.EqualTo((1.0, 1.0)), "power and staff for the bases of both, every day");
        Assert.That(refilled, Is.InRange(30, 35), "a course takes a month");
        Assert.That(trainees, Is.EqualTo(200), "the neighbour trains too");
        Assert.That(secondArmy, Is.GreaterThan(15), "and uses whom it trained");
    }
}
