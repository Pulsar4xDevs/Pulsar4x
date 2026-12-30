using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The Ground Combat Test scenario: everything there is to see can be seen at once, or minutes later.</summary>
[TestFixture]
[NonParallelizable]
public class GroundCombatTestStartTests
{
    const string Scenario = "Pulsar4x.Scenario.GroundCombatTest";

    static void Run(Game game, TimeSpan time)
    {
        game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime + time);
        Assert.That(game.TimePulse.LastFault, Is.Null, "the clock runs without a fault");
    }

    [TestCase(NewGameRequests.DefaultMasterSeed)]
    [TestCase(7)]
    public void AClashIsThereToPlayBack_TheNextBeginsInMinutes_AndTheShipFiresInIt(int seed)
    {
        var created = GameSetup.NewFromScenario("Data", Scenario, seed);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        using var server = new EngineGameServer(game);
        var session = server.Connect(new ConnectRequest { PlayerName = "Tester", FactionId = created.Faction.Id }).Session!;
        var start = game.TimePulse.GameGlobalDateTime;

        var forces = server.GetGroundForces(session);
        var battle = forces.Battles.Single();
        var company = forces.Armies.Single(a => a.Name == GroundCombatTestStart.PlayerCompany);
        Assert.That((battle.Over, battle.YourSide, battle.Clashes.Count), Is.EqualTo((false, (int?)0, 1)));
        Assert.That(forces.Armies.Where(a => a != company).Select(a => (a.Name, a.BattleId)), Is.EqualTo(new[] { (GroundCombatTestStart.PlayerArmy, battle.Id), (GroundCombatTestStart.PlayerRelief, -1), (GroundCombatTestStart.PlayerGuard, -1) }));
        var clash = server.GetGroundClash(session, battle.Id, 0);
        TestContext.Out.WriteLine($"{battle.Name} on {battle.BodyName}: {battle.Clashes[0].Text}");
        foreach (int side in new[] { 0, 1 })
            Assert.That(clash.Groups.Where(g => g.Side == side).Select(g => g.Kind), Is.SupersetOf(new[] { GroundUnitKind.Infantry, GroundUnitKind.Armour }), "infantry and tanks on both sides");
        // Each side falls back to where it came from, and these lie opposite one another.
        var (ours, theirs) = (clash.Homes.First(h => h.Side == 0), clash.Homes.First(h => h.Side == 1));
        double awayX = ours.XM - clash.ObjectiveXM, awayY = ours.YM - clash.ObjectiveYM;
        Assert.That(awayX * (theirs.XM - clash.ObjectiveXM) + awayY * (theirs.YM - clash.ObjectiveYM), Is.Negative);
        var back = Enumerable.Range(1, clash.Beats).SelectMany(n => clash.Groups.Select((g, i) => (g.Side, Before: clash.Frames[n - 1][i], After: clash.Frames[n][i])))
            // For the whole of the beat: one that turns back in it may have gone forwards in the steps before.
            .Where(g => g.Before.Motion is GroundMotion.Withdrawing or GroundMotion.Routing && g.After.Motion is GroundMotion.Withdrawing or GroundMotion.Routing)
            // The last stretch along the edge to where they leave the map can go any way.
            .Where(g => !clash.Homes.Any(h => h.Side == g.Side && Math.Abs(h.XM - g.After.XM) < 1 && Math.Abs(h.YM - g.After.YM) < 1))
            .Select(g => (g.Side, East: g.After.XM - g.Before.XM, North: g.After.YM - g.Before.YM)).Where(g => g.East != 0 || g.North != 0).ToList();
        var motions = clash.Frames.SelectMany(f => f.Zip(clash.Groups)).GroupBy(g => (g.Second.Side, g.First.Motion)).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
        TestContext.Out.WriteLine($"homes {string.Join("; ", clash.Homes)}; group-beats {string.Join(", ", motions)}");
        foreach (var side in back.GroupBy(g => g.Side))
            TestContext.Out.WriteLine($"side {side.Key} goes back {side.Count()} times, to the {string.Join(", ", side.GroupBy(g => GroundCompass.Name(g.East, g.North)).Select(g => $"{g.Key} ({g.Count()})"))}");
        Assert.That(back.Select(g => (g.East * awayX + g.North * awayY) * (g.Side == 0 ? 1 : -1)), Has.All.Positive);
        var hits = clash.Log.SelectMany(l => l.Hits).Where(h => h.CanReplay).ToList();
        Assert.That(hits, Has.Count.GreaterThan(10));
        var hit = server.ReplayGroundHit(session, battle.Id, 0, hits[0].Event);
        Assert.That((hit.Reason, hit.Matches), Is.EqualTo(("", true)));

        var fleet = forces.Fleets.Single(f => f.Name == GroundCombatTestStart.FleetName);
        Assert.That((fleet.CanSupport, fleet.SystemId), Is.EqualTo((true, battle.SystemId)));
        var order = server.SubmitCommand(session, new SupportGroundBattleCommand(fleet.Id, battle.Id));
        Assert.That(order.Accepted, Is.True, order.RejectionReason);

        var manager = created.Faction.Manager!.Game.Systems.Single(s => s.GetAllEntitiesWithDataBlob<GroundBattleDB>().Any());
        var db = manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Blob<GroundBattleDB>();
        Assert.That((db.Battle.WindowOpen, db.Battle.WindowOpens), Is.EqualTo((false, start + GroundCombatTestStart.UntilNextClash)));
        // It is the same after a save.
        using var saved = new MemoryStream();
        Game.Save(game, saved);

        // The dome on the Moon is stormed at once.
        Run(game, TimeSpan.FromSeconds(90));
        var siege = server.GetGroundForces(session).Sieges.Single();
        Assert.That((siege.Over, siege.YourSide, siege.BodyName), Is.EqualTo((false, (int?)0, "Luna")));
        var inside = server.GetGroundInterior(session, siege.ColonyId);
        Assert.That((inside.Reason, inside.OutsideAir, inside.Over), Is.EqualTo(("", InteriorAir.Vacuum, false)));
        Run(game, GroundCombatTestStart.UntilNextClash - TimeSpan.FromSeconds(30));
        siege = server.GetGroundForces(session).Sieges.Single();
        inside = server.GetGroundInterior(session, siege.ColonyId);
        TestContext.Out.WriteLine($"{siege.Building}: {siege.State} after {inside.Beats} beats, {inside.Charges.Count} charges");
        Assert.That(inside.Beats, Is.GreaterThan(5), "there is something to watch");
        Assert.That(inside.Charges, Is.Not.Empty);
        Assert.That(db.Battle.WindowOpen, Is.True, "the second clash is under way");
        Run(game, TimeSpan.FromHours(4));
        siege = server.GetGroundForces(session).Sieges.Single();
        Assert.That((siege.Over, siege.Occupation != null), Is.EqualTo((true, true)), "the company has taken the dome");
        Assert.That(server.GetGroundForces(session).Battles.Single().Clashes, Has.Count.EqualTo(2));
        int landed = db.Battle.Reports[1].Events.OfType<StrikeLanded>().Count();
        TestContext.Out.WriteLine($"{landed} rounds of the ship landed in the second clash; {server.GetGroundForces(session).Battles.Single().Clashes[1].Text}");
        Assert.That(landed, Is.GreaterThan(0));
        Assert.That(db.Battle.Armies.Select(a => a.Name), Is.SupersetOf(new[] { GroundCombatTestStart.PlayerRelief, GroundCombatTestStart.EnemyRelief }), "the second armies have come");
        Assert.That(db.Battle.Reports[1].Events.OfType<GroupFired>().Count(), Is.GreaterThan(20), "and there is a fight to see");

        var loaded = Game.Load(new MemoryStream(saved.ToArray()));
        loaded.Settings.EnforceSingleThread = true;
        Run(loaded, TimeSpan.FromHours(4) + GroundCombatTestStart.UntilNextClash + TimeSpan.FromMinutes(1));
        var again = loaded.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<GroundBattleDB>()).Single().Blob<GroundBattleDB>().Battle;
        Assert.That(again.Reports[1].Events.OfType<StrikeLanded>().Count(), Is.EqualTo(landed));
    }
}
