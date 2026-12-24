using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Guided missiles, of troops and from orbit, and what they are aimed at: straight, at a vehicle's roof, or at those who are dug in.</summary>
[TestFixture]
public class MissileProfileTests
{
    /// <summary>Made once: a clash does not change its ground.</summary>
    static readonly Lazy<BattleTerrain> Flat = new(() =>
    {
        var terrain = new ClashTestField(coarse: true).Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        return terrain;
    });

    static readonly Vec2d Mark = new(1000, 1000);

    /// <summary>Clashes of a few beats: what comes after the hits is not looked at.</summary>
    static ClashTestField Short(int beats, bool coarse = false)
    {
        var field = new ClashTestField(coarse);
        field.Rules.Beats = beats;
        return field;
    }

    /// <summary>One group far from everything but the missile that comes down 10 m from its middle in the first beat.</summary>
    static ClashReport Struck(ClashTestField field, int seed, string group, double dugIn, AttackProfile profile, double blastKg = 20, bool backwards = false)
    {
        var target = GroupState.Fresh(1, field.Data.GroundGroups[group], 1, Mark, 0, dugIn, field.Runner);
        var far = GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(5900, 3900), 0, 0, field.Runner);
        // As the battle does it with an entry of its ledger.
        var battle = new GroundBattle { AirDensityKgM3 = 1.2 };
        var strike = field.Rules.Strike;
        double size = Math.Cbrt(blastKg * profile switch { AttackProfile.TopAttack => strike.TopAttackBlastShare, AttackProfile.BunkerBuster => strike.BunkerBusterBlastShare, _ => 1 });
        return (backwards ? field.NewRunner(backwards: true) : field.Runner).Run(new ClashSetup((ulong)seed, 0, Flat.Value, battle.AirDensityKgM3, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 0), new[] { target }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 4000), new[] { far }),
        })
        {
            Strikes = (beat, _) => beat == 0 ? new[] { new StrikeLanding(1, Mark + new Vec2d(10, 0), "missile", strike.LethalMPerCubeRootKg * size, strike.SuppressionMPerCubeRootKg * size) { Profile = profile } } : Array.Empty<StrikeLanding>(),
        });
    }

    static int OutIn(ClashReport report) => report.Events.OfType<MemberHit>().Count(h => h.GroupId == 1 && (h.After & ~h.Before & GroundCondition.Out) != 0);

    [Test]
    public void AMissileFromOrbit_OnTheRoof_StopsTanksThatItsBlastDoesNot_AndTheHitCanBeFiredAgain()
    {
        var field = Short(2);
        int direct = 0, top = 0, roof = 0;
        for (int seed = 1; seed <= 100; seed++)
        {
            direct += OutIn(Struck(field, seed, "tank-squad", 0, AttackProfile.Direct));
            var report = GroundBattleJson.Copy(Struck(field, seed, "tank-squad", 0, AttackProfile.TopAttack));
            top += OutIn(report);
            var hits = report.Events.OfType<MemberHit>().Where(h => h.Shot != null).ToList();
            roof += hits.Count;
            Assert.That(hits, Has.All.Matches<MemberHit>(h => h.ByGroupId == -2 && h.RoundId == "round-top-attack" && h.Shot!.Aspect == GroundAspect.Roof));
            if (hits.Count == 0)
                continue;
            string log = ClashLog.Write(report, field.Data);
            Assert.That(log, Does.Contain("missile (top attack) from Blue").And.Contain("Missiles come down from above on the roofs of "));
            var again = field.Runner.Replay(hits[0], field.Runner.TablesAgainst(field.Data.GroundDesigns.Keys.ToHashSet()), out string problem);
            Assert.That(again?.Effect, Is.EqualTo(hits[0].Shot!.Effect), problem);
            Assert.That(again!.ElevationDeg, Is.GreaterThan(45), "it comes from above");
        }
        TestContext.Out.WriteLine($"{field.EngineId}, 100 missiles of 20 kg at 3 tanks: direct {direct} knocked out, top attack {top}, {roof} on a roof");
        Assert.That(roof, Is.EqualTo(100 * field.Rules.Strike.SeekerHitChance).Within(15));
        Assert.That(top, Is.GreaterThan(3 * Math.Max(1, direct)));
        // Nobody has a roof here.
        Assert.That(Enumerable.Range(1, 20).SelectMany(s => Struck(field, s, "rifle-section", 0, AttackProfile.TopAttack).Events.OfType<MemberHit>()), Has.All.Matches<MemberHit>(h => h.Shot == null));
    }

    [Test]
    public void ABunkerBuster_HitsThoseWhoAreDugIn_AndWrecksWhatTheyHaveDug()
    {
        var field = Short(1, coarse: true);
        double Lost(AttackProfile profile, double dugIn) => Enumerable.Range(1, 400).Sum(s => OutIn(Struck(field, s, "rifle-section", dugIn, profile))) / 400.0;
        var (direct, buster, open, openBuster) = (Lost(AttackProfile.Direct, 3), Lost(AttackProfile.BunkerBuster, 3), Lost(AttackProfile.Direct, 0), Lost(AttackProfile.BunkerBuster, 0));
        TestContext.Out.WriteLine(FormattableString.Invariant($"of 10 people dug in at level 3, direct {direct:0.00} out, bunker buster {buster:0.00}; in the open {open:0.00} and {openBuster:0.00}"));
        Assert.That(buster, Is.GreaterThan(1.3 * direct));
        Assert.That(openBuster, Is.LessThan(open), "in the open the whole blast is better");

        var level = Struck(field, 1, "rifle-section", 3, AttackProfile.BunkerBuster).Events.OfType<GroupPressed>().First(p => p.GroupId == 1).DugIn;
        Assert.That(level, Is.LessThan(3));
        Assert.That(Struck(field, 1, "rifle-section", 3, AttackProfile.Direct).Events.OfType<GroupPressed>().First(p => p.GroupId == 1).DugIn, Is.EqualTo(3));
    }

    [Test]
    public void ABattle_KeepsTheProfileOfAStrike_ThroughASave_AndTheTrenchesAreGone()
    {
        var field = new ClashTestField(coarse: true);
        foreach (var profile in Enum.GetValues<AttackProfile>())
        {
            var battle = field.Battle(3);
            battle.OpenWindow(field.Runner);
            for (int i = 0; i < 6; i++)
                battle.StrikeLedger.Add(new StrikeEntry(battle.WindowOpens.AddMinutes(30 + i), 0, "missile", 1e8, 3000, 80, 0, default, 20) { Profile = profile });
            for (int cell = 0; cell < battle.Terrain.Trench.Length; cell++)
                battle.Terrain.Trench[cell] = 2;
            battle = GroundBattleJson.Copy(battle);
            battle.CloseWindow(field.Runner);
            var landed = battle.Reports[0].Events.OfType<StrikeLanded>().Select(s => s.Landing).ToList();
            Assert.That(landed, Is.Not.Empty.And.All.Matches<StrikeLanding>(l => l.Profile == profile));
            var trenches = landed.Where(l => battle.Terrain.OnMap(l.AtM) == l.AtM).Select(l => battle.Terrain.Trench[battle.Terrain.CellAt(l.AtM)]).ToList();
            Assert.That(trenches, Is.Not.Empty);
            if (profile == AttackProfile.BunkerBuster)
                Assert.That(trenches, Has.All.EqualTo(0));
            else
                Assert.That(trenches, Has.All.GreaterThan(0));
        }
    }

    /// <summary>A team of missile gunners before one group of the enemy, who cannot shoot back.</summary>
    static ClashSetup Duel(ClashTestField field, int seed, string enemy, double dugIn, double rangeM = 1200)
    {
        var team = GroupState.Fresh(1, field.Data.GroundGroups["guided-missile-team"], 1, new Vec2d(1500, 2000), 0, 0, field.Runner);
        var target = GroupState.Fresh(101, field.Data.GroundGroups[enemy], 1, new Vec2d(1500 + rangeM, 2000), 180, dugIn, field.Runner);
        return new((ulong)seed, 0, Flat.Value, 1.2, new Vec2d(3000, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { team }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { target with { Ammo = target.Ammo.ToDictionary(a => a.Key, _ => 0) } }),
        });
    }

    [Test]
    public void AMissileTeam_ComesDownOnTheRoof_AndKnocksOutMoreTanksThanStraightAhead()
    {
        double Lost(params AttackProfile[] profiles)
        {
            var field = Short(12);
            field.Data.GroundComponents["guided-missile-launcher"].Profiles = profiles.ToList();
            field.Renew();
            var reports = Enumerable.Range(1, 60).Select(s => field.Runner.Run(Duel(field, s, "tank-squad", 0))).ToList();
            var fired = reports.SelectMany(r => r.Events.OfType<GroupFired>()).Where(f => f.RoundId == "round-guided-missile").ToList();
            Assert.That(fired, Is.Not.Empty);
            Assert.That(fired, Has.All.Matches<GroupFired>(f => f.Profile == profiles[0] && (f.Aspect == GroundAspect.Roof) == (profiles[0] == AttackProfile.TopAttack)));
            if (profiles[0] == AttackProfile.TopAttack)
                Assert.That(ClashLog.Write(reports[0], field.Data), Does.Contain("guided missile at Blue tank squad").And.Contain("from above"));
            return reports.Average(r => r.Events.OfType<MemberHit>().Count(h => h.GroupId == 101 && (h.After & ~h.Before & GroundCondition.Out) != 0));
        }
        double top = Lost(AttackProfile.TopAttack, AttackProfile.Direct, AttackProfile.BunkerBuster), straight = Lost(AttackProfile.Direct);
        TestContext.Out.WriteLine(FormattableString.Invariant($"of 3 tanks, {top:0.00} knocked out from above, {straight:0.00} straight ahead"));
        Assert.That(top, Is.GreaterThan(straight));
    }

    [Test]
    public void AMissileTeam_TakesTheWayThatDoesTheMost_AndTheOrderOfGroupsDoesNotMatter()
    {
        var field = new ClashTestField(coarse: true);
        var dugIn = Duel(field, 1, "anti-tank-gun-team", 3, 400);
        var fired = field.Runner.Run(dugIn).Events.OfType<GroupFired>().Where(f => f.RoundId == "round-guided-missile").Select(f => f.Profile).Distinct().ToList();
        TestContext.Out.WriteLine("at a dug-in gun: " + string.Join(", ", fired));
        Assert.That(fired, Is.Not.Empty.And.No.Member(AttackProfile.Direct), "straight ahead is the worst way at those who are dug in");
        foreach (var profile in Enum.GetValues<AttackProfile>())
            Assert.That(JsonConvert.SerializeObject(Struck(field, 5, "tank-squad", 1, profile, backwards: true).Events), Is.EqualTo(JsonConvert.SerializeObject(Struck(field, 5, "tank-squad", 1, profile).Events)));
    }
}
