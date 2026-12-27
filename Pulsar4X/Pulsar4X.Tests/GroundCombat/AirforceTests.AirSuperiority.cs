using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What is over a battlefield and stays there: altitudes, fighters, and scouts that direct fire.</summary>
public partial class AirforceTests
{
    const string FighterFlight = "fighter-jet-flight", ScoutFlight = "recon-jet-flight", LiftFighterFlight = "lift-interceptor-flight", LiftScoutFlight = "lift-scout-flight";

    GroundAirRulesBlueprint AirRules => _field.Data.GroundCombatRules[CoreIds.GroundCombatRules].Air!;

    // ----- roles and altitudes -----

    [Test]
    public void WhatItCarries_MakesItsRole_AndItsLiftHowHighItFlies()
    {
        (GroundAirRole, GroundAirBand) Task(string group) => GroundFlight.TaskOf(_field.Data.GroundGroups[group].Members.Keys, _field.Data);
        Assert.That(Task(JetFlight), Is.EqualTo((GroundAirRole.Strike, GroundAirBand.Low)));
        Assert.That(Task(FighterFlight), Is.EqualTo((GroundAirRole.Fighter, GroundAirBand.High)));
        Assert.That(Task(ScoutFlight), Is.EqualTo((GroundAirRole.Recon, GroundAirBand.Medium)));
        Assert.That(Task(LiftFighterFlight), Is.EqualTo((GroundAirRole.Fighter, GroundAirBand.Medium)), "thrusters do not take it so high");
        Assert.That(Task(LiftScoutFlight), Is.EqualTo((GroundAirRole.Recon, GroundAirBand.Medium)));

        foreach (string design in new[] { "fighter-jet", "recon-jet", "lift-interceptor", "lift-scout" })
        {
            Assert.That(GroundDesigner.Problem(_field.Data.GroundDesigns[design], 1, _field.Data), Is.Null, design);
            TestContext.Out.WriteLine($"{design}: Earth {Rate(design, FlightWorld.Earth)}, Moon {Rate(design, Moon)}");
            Assert.That((Rate(design, FlightWorld.Earth).Problem, Rate(design, Moon).Problem == ""), Is.EqualTo(("", design.StartsWith("lift"))), design);
        }
        var tank = _field.Data.GroundDesigns["anti-air-gun-truck"].Components.Select(c => c == "anti-air-gun-30mm" ? "fighter-cannon-30mm" : c).ToList();
        Assert.That(GroundDesigner.Problem(GroundDesigner.Draft(new GroundDesignSpec("Test", "", tank, 1), _field.Data, "draft", 1), 1, _field.Data), Does.Contain("is for an aircraft"));
    }

    [Test]
    public void Guns_ReachLow_AndMissilesAtAnyAltitude()
    {
        // The same scout at each altitude, over the same defenders.
        (int Rounds, int Hits) Fired(string defender, GroundAirBand band)
        {
            var normal = AirRules.ReconBand;
            AirRules.ReconBand = band;
            try
            {
                var fired = new List<AirFired>();
                for (int seed = 1; seed <= 10; seed++)
                {
                    var report = _field.Runner.Run(Setup(seed, new[] { Air(ScoutFlight, 0) }, new[] { (defender, new Vec2d(-50, -150)), (defender, new Vec2d(-50, 150)) }));
                    Assert.That(report.Events.OfType<SortieMoved>().Select(m => m.Band), Is.All.EqualTo(band));
                    fired.AddRange(report.Events.OfType<AirFired>());
                }
                return (fired.Sum(f => f.Rounds), fired.Sum(f => f.Hits));
            }
            finally { AirRules.ReconBand = normal; }
        }
        var bands = new[] { GroundAirBand.Low, GroundAirBand.Medium, GroundAirBand.High };
        var guns = bands.Select(b => Fired("anti-air-gun-section", b)).ToList();
        var missiles = bands.Select(b => Fired("surface-to-air-section", b)).ToList();
        TestContext.Out.WriteLine($"guns {string.Join(", ", guns)}\nmissiles {string.Join(", ", missiles)}");
        Assert.That(guns[0].Hits, Is.Positive);
        Assert.That(guns[1].Hits, Is.LessThan(guns[0].Hits / 2), "medium is at the end of their reach");
        Assert.That(guns[2], Is.EqualTo((0, 0)), "and high is out of it");
        Assert.That(missiles.Select(m => m.Rounds), Is.All.Positive);
        Assert.That(missiles[1].Hits + missiles[2].Hits, Is.Positive);
    }

    [Test]
    public void WhoCircles_GoesAlongAWay_WithoutJumps_AndHomeWhenItsTimeIsUp()
    {
        var report = _field.Runner.Run(Setup(1, new[] { Air(FighterFlight, 0), Air(ScoutFlight, 0, 1) }));
        foreach (var air in report.Air)
        {
            Assert.That(air.Sorties, Is.InRange(2, 3), air.Name);
            Assert.That(air.Lost, Is.Zero);
            foreach (var came in report.Events.OfType<SortieArrived>().Where(a => a.AirId == air.Id))
            {
                var way = report.Events.OfType<SortieMoved>().Where(m => m.AirId == air.Id && m.Beat >= came.Beat).TakeWhile((m, i) => m.Beat == came.Beat + i).ToList();
                foreach (var (a, b) in way.Zip(way.Skip(1)))
                    Assert.That((a.ToM - b.FromM).Length, Is.Zero);
                Assert.That(way, Has.Count.EqualTo(AirRules.LoiterBeats + 1).Or.Matches<List<SortieMoved>>(w => w[^1].Beat == _field.Rules.Beats - 1), "until its time is up, or the clash is over");
                Assert.That(way.Skip(1).Select(m => (m.ToM - report.ObjectiveM).Length), Is.All.LessThanOrEqualTo(AirRules.LoiterM + AirRules.PatrolBackM + 1));
            }
        }
    }

    // ----- fighters -----

    /// <summary>What becomes of the attacks of side 0, over some seeds, with these also in the air.</summary>
    (int Sorties, int Attacked, int DrivenOff, int Lost, int FightersLost) Contest(string attackers, int seeds, params ClashAir[] others)
    {
        var sum = (0, 0, 0, 0, 0);
        for (int seed = 1; seed <= seeds; seed++)
        {
            var report = _field.Runner.Run(Setup(seed, others.Append(Air(attackers, 0, 9))));
            var strike = report.Air.Single(a => a.Id == ClashAir.FirstId + 9);
            sum = (sum.Item1 + strike.Sorties, sum.Item2 + report.Events.OfType<SortieWentHome>().Count(h => h.AirId == strike.Id && h.Attacked), sum.Item3 + report.Events.OfType<SortieDrivenOff>().Count(o => o.AirId == strike.Id),
                sum.Item4 + strike.Lost, sum.Item5 + report.Air.Where(a => a.Side == 1).Sum(a => a.Lost));
            // Who meets a fighter and does not get away attacks nobody.
            foreach (var off in report.Events.OfType<SortieDrivenOff>())
                Assert.That(report.Events.OfType<SortieAttacked>().Any(a => a.Beat == off.Beat && a.AirId == off.AirId), Is.False);
            foreach (var fired in report.Events.OfType<SortieFired>())
                Assert.That((report.Air.Single(a => a.Id == fired.AirId).Role, _field.Data.GroundRounds.ContainsKey(fired.RoundId)), Is.EqualTo((GroundAirRole.Fighter, true)));
            foreach (var hit in report.Events.OfType<SortieHit>())
                Assert.That((ClashAir.IsAir(hit.ByGroupId), hit.Shot.Shot >= 0), Is.EqualTo((true, true)), "each from a shot in the duel tables");
        }
        return sum;
    }

    [Test]
    public void Fighters_MeetAirAttacks_AndAnEscortKeepsThemBusy()
    {
        var alone = Contest(JetFlight, 30);
        var met = Contest(JetFlight, 30, Air(FighterFlight, 1));
        var escorted = Contest(JetFlight, 30,Air(FighterFlight, 1), Air(FighterFlight, 0, 1), Air(FighterFlight, 0, 2));
        TestContext.Out.WriteLine($"alone {alone}\nmet by fighters {met}\nwith an escort {escorted}");
        Assert.That((alone.DrivenOff, alone.Lost), Is.EqualTo((0, 0)));
        Assert.That(met.Lost, Is.Positive);
        Assert.That(met.DrivenOff, Is.Positive);
        Assert.That(met.FightersLost, Is.Zero, "bombs are no use against them");
        double Share((int Sorties, int Attacked, int, int, int) of) => (double)of.Attacked / of.Sorties;
        TestContext.Out.WriteLine($"get to attack: {Share(alone):0%}, {Share(met):0%}, {Share(escorted):0%}");
        Assert.That(Share(met), Is.InRange(0.1, 0.8 * Share(alone)), "it is a chance, and no wall");
        Assert.That(Share(escorted), Is.GreaterThan(Share(met)));
    }

    [Test]
    public void TheSideWithFightersLeft_HasAirSuperiority()
    {
        // Two flights against one.
        int beats = _field.Rules.Beats, many = 0, few = 0, manyLost = 0, fewLost = 0;
        ClashReport? contested = null;
        for (int seed = 1; seed <= 12; seed++)
        {
            var report = _field.Runner.Run(Setup(seed, new[] { Air(FighterFlight, 0), Air(FighterFlight, 0, 1), Air(FighterFlight, 1, 2) }));
            many += AirSuperiority.BeatsHeld(report, 0, beats);
            few += AirSuperiority.BeatsHeld(report, 1, beats);
            manyLost += report.Air.Where(a => a.Side == 0).Sum(a => a.Lost);
            fewLost += report.Air.Where(a => a.Side == 1).Sum(a => a.Lost);
            var told = report.Events.OfType<AirSuperiority>().ToList();
            Assert.That(told[0].Beat, Is.EqualTo(1));
            foreach (var (a, b) in told.Zip(told.Skip(1)))
                Assert.That((b.Side, b.Contested), Is.Not.EqualTo((a.Side, a.Contested)), "told only when it changes");
            if (told.Any(t => t.Side != null) && report.Events.OfType<SortieShotDown>().Any())
                contested ??= report;
        }
        TestContext.Out.WriteLine($"two flights hold it for {many} beats and lose {manyLost} aircraft, one for {few} and loses {fewLost}");
        Assert.That(many, Is.GreaterThan(few));
        Assert.That(fewLost, Is.Positive);
        Assert.That((double)manyLost / 2, Is.LessThan(fewLost));

        // With nobody to fight it is theirs from the start, until they go home.
        var free = _field.Runner.Run(Setup(1, new[] { Air(FighterFlight, 1) }));
        Assert.That(free.Events.OfType<AirSuperiority>().First(), Is.EqualTo(new AirSuperiority(1, 1, false)));
        Assert.That(free.Events.OfType<SortieFired>(), Is.Empty);
        Assert.That(AirSuperiority.BeatsHeld(free, 1, beats), Is.InRange(AirRules.LoiterBeats, beats - 1));
        Assert.That(AirSuperiority.BeatsHeld(free, 0, beats), Is.Zero);

        // The log and the reports tell of it.
        string log = ClashLog.Write(contested!, _field.Data), summary = BattleLog.Summary(contested!, _field.Data);
        TestContext.Out.WriteLine(string.Join("\n", ClashLog.Lines(contested!, _field.Data).Where(l => contested!.Events[l.Event] is AirEvent or AirSuperiority).Select(l => $"{l.Beat}: {l.Text}")) + "\n" + summary);
        Assert.That(log, Does.Contain("HAS AIR SUPERIORITY").And.Contain("patrols over the battlefield at high altitude").And.Contain("SHOOTS DOWN one of"));
        Assert.That(summary, Does.Contain("Had air superiority for").And.Contain("aircraft shot down"));
        var sides = AfterActionReport.OfBattle(new[] { contested! }, new[] { "Red", "Blue" }, new Dictionary<int, string>(), _field.Data);
        Assert.That(sides.Select(s => s.MinutesOfAirSuperiority), Is.EqualTo(new[] { 0, 1 }.Select(s => (double?)(AirSuperiority.BeatsHeld(contested!, s, beats) * contested!.BeatMinutes))));
        Assert.That(sides.Select(s => s.AircraftShotDown), Is.EqualTo(new[] { 1, 0 }.Select(s => contested!.Air.Where(a => a.Side == s).Sum(a => a.Lost))));
        var without = AfterActionReport.OfBattle(new[] { _field.Runner.Run(Setup(1)) }, new[] { "Red", "Blue" }, new Dictionary<int, string>(), _field.Data);
        Assert.That(without.Select(s => s.MinutesOfAirSuperiority), Is.All.Null, "nothing of it where there were no fighters");
    }

    // ----- scouts -----

    static readonly Vec2d EnemyAt = new(3000, 2000);

    /// <summary>A battery on one side of a hill, and an enemy without ammunition on the other, whom nobody on the ground sees.</summary>
    ClashSetup OverTheHill(int seed, IEnumerable<ClashAir> air, params (string Group, Vec2d At)[] blue)
    {
        var terrain = _field.Terrain(seed);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        for (double x = 1525; x < 1800; x += terrain.CellM)
            for (double y = 25; y < terrain.WidthM; y += terrain.CellM)
                terrain.HeightM[terrain.CellAt(new Vec2d(x, y))] = 60;
        var section = Placed("rifle-section", 101, EnemyAt);
        return new ClashSetup((ulong)seed, 0, terrain, 1.2, EnemyAt, new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { Placed("field-howitzer-battery", 1, new Vec2d(700, 2000), 0) }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), blue.Select((b, i) => Placed(b.Group, 150 + i, b.At)).Prepend(section with { Ammo = section.Ammo.ToDictionary(a => a.Key, _ => 0) }).ToList()),
        }) { Air = air.ToList() };
    }

    /// <summary>The beats in which an air group is over the battlefield and stays there.</summary>
    static HashSet<int> There(ClashReport report, int airId)
    {
        var beats = report.Events.OfType<SortieMoved>().Where(m => m.AirId == airId).Select(m => m.Beat).ToHashSet();
        beats.ExceptWith(report.Events.OfType<SortieDrivenOff>().Where(o => o.AirId == airId).Select(o => o.Beat));
        beats.ExceptWith(report.Events.OfType<SortieWentHome>().Where(o => o.AirId == airId).Select(o => o.Beat));
        return beats;
    }

    [Test]
    public void AScout_FindsWhoIsBehindAHill_AndDirectsArtillery_UntilItIsGone()
    {
        const int scout = ClashAir.FirstId;
        Assert.That(_field.Runner.Run(OverTheHill(1, Array.Empty<ClashAir>())).Events.OfType<GroupShelled>(), Is.Empty, "nobody sees them");
        (int Shelled, int Beats) Directed(params (string, Vec2d)[] blue)
        {
            var sum = (0, 0);
            for (int seed = 1; seed <= 8; seed++)
            {
                var report = _field.Runner.Run(OverTheHill(seed, new[] { Air(ScoutFlight, 0) }, blue));
                var there = There(report, scout);
                var found = report.Events.OfType<GroupSpotted>().Where(s => s is { Seen: true, GroupId: > 100 }).ToList();
                if (blue.Length == 0)
                    Assert.That(found, Is.Not.Empty);
                Assert.That(found.Select(f => f.ByAirId), Is.All.EqualTo(scout), "nobody else can");
                Assert.That(found.Select(f => f.Beat).Distinct(), Is.SubsetOf(there));
                var shelled = report.Events.OfType<GroupShelled>().ToList();
                Assert.That(shelled.Select(s => s.ObserverId), Is.All.EqualTo(-scout));
                Assert.That(shelled.Select(s => s.Beat).Distinct(), Is.SubsetOf(there), "without it they are blind");
                sum = (sum.Item1 + shelled.Count, sum.Item2 + there.Count);
                if (seed == 1 && blue.Length == 0)
                {
                    string log = ClashLog.Write(report, _field.Data);
                    Assert.That(log, Does.Contain("is spotted from the air by Red Flight 1").And.Contain("directed by Red Flight 1"));
                    var row = AfterActionReport.OfBattle(new[] { report }, new[] { "Red", "Blue" }, new Dictionary<int, string>(), _field.Data)[0].Groups.Single(g => g.Force == "Air group");
                    Assert.That(row.Note, Does.Contain("directed fire").And.Contain("found the enemy"));
                }
            }
            return sum;
        }
        var alone = Directed();
        var missiles = Directed(("surface-to-air-section", new Vec2d(3400, 1800)), ("surface-to-air-section", new Vec2d(3400, 2200)));
        TestContext.Out.WriteLine($"alone {alone}, over missiles {missiles}");
        Assert.That(alone.Shelled, Is.GreaterThan(20));
        Assert.That(missiles.Beats, Is.LessThan(0.6 * alone.Beats), "shot down or driven off");
        Assert.That(missiles.Shelled, Is.LessThan(alone.Shelled));
    }

    [Test]
    public void AScout_IsNoWorseThanAnObserverOnTheGround_AndFightersDriveItOff()
    {
        // Both sides see the enemy; only a scout brings the shells closer.
        double Off(bool directed)
        {
            var off = new List<double>();
            for (int seed = 1; seed <= 6; seed++)
            {
                var setup = OverTheHill(seed, directed ? new[] { Air(ScoutFlight, 0) } : Array.Empty<ClashAir>());
                var spotter = Placed("rifle-section", 2, EnemyAt - new Vec2d(450, 0), 0);
                var red = setup.Sides[0] with { Groups = setup.Sides[0].Groups.Append(spotter with { Ammo = spotter.Ammo.ToDictionary(a => a.Key, _ => 0) }).ToList() };
                var report = _field.Runner.Run(setup with { Sides = new[] { red, setup.Sides[1] } });
                off.AddRange(report.Events.OfType<GroupShelled>().Where(s => s.ObserverId != null == directed).SelectMany(s => s.LandedM.Select(l => (l - EnemyAt).Length)));
            }
            Assert.That(off, Has.Count.GreaterThan(20));
            return off.Average();
        }
        double with = Off(true), without = Off(false);
        TestContext.Out.WriteLine($"shells land {with:0} m off with a scout, {without:0} m without");
        Assert.That(with, Is.LessThan(0.7 * without));

        int Watched(params ClashAir[] fighters) => Enumerable.Range(1, 10).Sum(seed => There(_field.Runner.Run(OverTheHill(seed, fighters.Append(Air(ScoutFlight, 0, 5)))), ClashAir.FirstId + 5).Count);
        int alone = Watched(), hunted = Watched(Air(FighterFlight, 1));
        TestContext.Out.WriteLine($"watches for {alone} beats, and for {hunted} with fighters about");
        Assert.That(hunted, Is.LessThan(0.5 * alone));
    }

    [Test]
    public void AScout_CallsInAirAttacks_AndBringsTheBombsCloser()
    {
        double Off(bool scouted)
        {
            var off = new List<double>();
            for (int seed = 1; seed <= 8; seed++)
            {
                var report = _field.Runner.Run(Setup(seed, scouted ? new[] { Air(JetFlight, 0), Air(ScoutFlight, 0, 1) } : new[] { Air(JetFlight, 0) }));
                foreach (var attack in report.Events.OfType<SortieAttacked>().Where(a => a.ObserverId != null))
                    Assert.That((attack.ObserverId, There(report, ClashAir.FirstId + 1).Contains(attack.Beat)), Is.EqualTo(((int?)-ClashAir.FirstId - 1, true)));
                off.AddRange(report.Events.OfType<SortieAttacked>().Where(a => a.LandedM.Count > 0 && a.ObserverId != null == scouted).SelectMany(a => a.LandedM.Select(l => (l - a.AtM).Length)));
            }
            Assert.That(off, Has.Count.GreaterThan(8));
            return off.Average();
        }
        double with = Off(true), without = Off(false);
        TestContext.Out.WriteLine($"bombs land {with:0} m off with a scout, {without:0} m without");
        Assert.That(with, Is.LessThan(0.8 * without));
    }

    // ----- determinism, saves and replay -----

    [Test]
    public void AClashWithFightersAndScouts_IsTheSameEachTime_AndInASave()
    {
        ClashSetup All() => Setup(4, new[] { Air(JetFlight, 0), Air(FighterFlight, 0, 1), Air(ScoutFlight, 0, 2), Air(FighterFlight, 1, 3), Air(LiftScoutFlight, 1, 4) }, Battery);
        var report = _field.Runner.Run(All());
        string first = JsonConvert.SerializeObject(report);
        Assert.That(JsonConvert.SerializeObject(_field.NewRunner(backwards: true).Run(All())), Is.EqualTo(first));

        var battle = _field.Battle(4);
        battle.OpenWindow(_field.Runner);
        foreach (var (flight, side) in new[] { (FighterFlight, 0), (ScoutFlight, 0), (FighterFlight, 1) })
            battle.Air.Add(Air(flight, side, battle.Air.Count) with { Id = battle.AirNumber("test:" + battle.Air.Count) });
        battle.CloseWindow(_field.Runner);
        Assert.That(battle.Reports[0].Events.OfType<SortieMoved>(), Is.Not.Empty);
        var copy = GroundBattleJson.Copy(battle);
        Assert.That(JsonConvert.SerializeObject(copy.Reports), Is.EqualTo(JsonConvert.SerializeObject(battle.Reports)));
        Assert.That(copy.Reports[0].Events.Select(e => e.GetType()), Is.EqualTo(battle.Reports[0].Events.Select(e => e.GetType())));
    }

    /// <summary>With PULSAR_AIR_PICTURES set to a folder, pictures of it all are left there.</summary>
    [Test]
    public void TheClient_ShowsFightersAndScouts_OnTheirWay_In2DAnd3D()
    {
        var world = new ArmyTests.World(_world.Value).War();
        world.Game.Settings.FreeArmies = true;
        Entity home = WithAirfield(world, "Red home"), enemy = WithAirfield(world, "Blue home");
        void Raise(Entity at, params string[] groups)
        {
            foreach (string group in groups)
                Airfields.Raise(at, $"{group} {Airfields.GroupsAt(at).Count + 1}", world.Game.StartingGameData.GroundGroups[group]);
        }
        Raise(home, FighterFlight, ScoutFlight, JetFlight);
        Raise(enemy, FighterFlight, FighterFlight, JetFlight, ScoutFlight);
        world.Run(TimeSpan.FromHours(26));
        for (int i = 0; (world.Battles.Count == 0 || world.Battles[0].Reports.Count == 0) && i < 60; i++)
            world.Run(TimeSpan.FromMinutes(30));

        string? pictures = Environment.GetEnvironmentVariable("PULSAR_AIR_PICTURES");
        using var screen = new HeadlessClient(world.Game, home.FactionOwnerID);
        int battle = home.Manager.GetAllEntitiesWithDataBlob<GroundBattleDB>().Single().Id;
        var clash = screen.Client.GetGroundClash(battle, 0);
        var report = world.Battles[0].Reports[0];
        TestContext.Out.WriteLine(string.Join("\n", clash.Sorties.Select(s => $"{clash.Air[s.Air].Name} {s.Number}: beats {s.Beat} to {s.EndBeat}, {s.End}, {s.Lost.Count} of {s.Aircraft} lost, {s.Fights.Count} fights, {s.Found.Count} found")));
        Assert.That(clash.Air.Select(a => a.Role).Distinct(), Is.EquivalentTo(Enum.GetValues<GroundAirRole>()));
        Assert.That(clash.Sorties.Sum(s => s.Fights.Count), Is.EqualTo(report.Events.OfType<SortieFired>().Count()).And.Positive);
        Assert.That(clash.Sorties.Sum(s => s.Found.Count), Is.EqualTo(report.Events.OfType<GroupSpotted>().Count(s => s.ByAirId != null)));
        Assert.That(clash.Sorties.Sum(s => s.Lost.Count), Is.EqualTo(report.Air.Sum(a => a.Lost)));
        foreach (var sortie in clash.Sorties.Where(s => s.Loiters))
        {
            Assert.That(sortie.Path.Select(p => p.Beat), Is.EqualTo(Enumerable.Range(sortie.Beat, sortie.EndBeat - sortie.Beat + 2)), "a place for the start of each beat");
            Assert.That(sortie.End, Is.EqualTo(GroundSortieEnd.Patrolled).Or.EqualTo(GroundSortieEnd.DrivenOff).Or.EqualTo(GroundSortieEnd.ShotDown));
        }

        var player = new GroundClashPlayer(clash);
        var scene = new GroundScene3D(player);
        var objective = new System.Numerics.Vector2((float)clash.ObjectiveXM, (float)clash.ObjectiveYM);
        for (int s = 0; s < clash.Sorties.Count; s++)
        {
            var sortie = clash.Sorties[s];
            System.Numerics.Vector3? before = null;
            for (double at = sortie.Beat; at < sortie.EndBeat + 1; at += 0.01)
            {
                var now = GroundAir3D.Lead(scene.Relief, sortie, GroundLift.Wings, objective, at);
                if (before is { } was)
                    Assert.That(System.Numerics.Vector3.Distance(was, now), Is.LessThan(210), $"sortie {s} at {at:0.00}");
                before = now;
            }
            for (int beat = sortie.Beat; beat <= sortie.EndBeat; beat++)
                foreach (float t in new[] { 0.05f, 0.3f, 0.95f })
                {
                    player.Seek(beat + t);
                    scene.Paint(160, 100, t, 1, 0, -1);
                    int gone = sortie.Lost.Count(l => l.Beat < beat), falling = sortie.Lost.Count(l => l.Beat == beat);
                    Assert.That(scene.Aircraft.Count(a => a.Sortie == s), Is.EqualTo(sortie.Aircraft - gone - (t > 0.9f ? falling : 0)), $"sortie {s} at {beat + t}");
                }
        }

        var forces = GroundForcesWindow.GetInstance();
        forces.Open(GroundForcesWindow.View.Air);
        screen.Frame(3);
        if (pictures != null)
            screen.Save(Path.Combine(pictures, "roles.png"));
        forces.SetActive(false);
        var window = GroundBattleWindow.GetInstance();
        window.Open(battle, 0);
        screen.Frame(3);
        var shown = (GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!;
        var view = typeof(GroundBattleWindow).GetField("_view", HeadlessClient.Any)!;
        int fight = clash.Sorties.SelectMany(s => s.Fights).MaxBy(f => f.Hits)!.Beat;
        foreach (var (name, beat) in new[] { ("fight", fight), ("found", clash.Sorties.SelectMany(s => s.Found).Select(f => f.Beat).FirstOrDefault(fight)) })
            foreach (int kind in new[] { 0, 1 })
                foreach (double t in new[] { 0.25, 0.45 })
                {
                    view.SetValue(window, kind);
                    shown.Seek(beat + t);
                    screen.Frame(3);
                    if (pictures != null)
                        screen.Save(Path.Combine(pictures, $"{name}-{(kind == 0 ? "2d" : "3d")}-{t:0.00}.png"));
                }
        window.SetActive(false);
    }
}
