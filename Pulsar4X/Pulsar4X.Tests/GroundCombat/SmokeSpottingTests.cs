using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What smoke on the field hides, from whom, and who lays it when.</summary>
[TestFixture]
public class SmokeSpottingTests
{
    const string SmokeShell = "round-105mm-smoke";

    /// <summary>Made once: a clash does not change its ground.</summary>
    static readonly Lazy<BattleTerrain> Flat = new(() =>
    {
        var terrain = new ClashTestField(coarse: true).Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        return terrain;
    });

    static GroupState Group(ClashTestField field, int id, string group, double x, double y = 2000)
        => GroupState.Fresh(id, field.Data.GroundGroups[group], 1, new Vec2d(x, y), id < 100 ? 0 : 180, 0, field.Runner);

    static GroupState Unarmed(GroupState g) => g with { Ammo = g.Ammo.ToDictionary(a => a.Key, _ => 0) };

    static ClashSetup Setup(int seed, GroupState[] red, GroupState[] blue, ClashPlan redPlan = ClashPlan.Hold, ClashPlan bluePlan = ClashPlan.Hold, Vec2d? objective = null)
        => new((ulong)seed, 0, Flat.Value, 1.2, objective ?? new Vec2d(2500, 2000), new[] { new ClashSide("Red", redPlan, new Vec2d(0, 2000), red), new ClashSide("Blue", bluePlan, new Vec2d(6000, 2000), blue) });

    /// <summary>Smoke all over the field, as much in each beat as is asked for and gone in the next.</summary>
    static ClashSetup Under(ClashTestField field, ClashSetup setup, Func<int, double> smoke)
    {
        field.Rules.Smoke.KeptPerBeat = 0;
        field.Rules.Smoke.PerCubeRootKg = 1;
        field.Rules.Smoke.RadiusMPerCubeRootKg = 1e5;
        // It bursts far from everybody.
        return setup with { Strikes = (beat, _) => smoke(beat) is > 0 and var amount ? new[] { new StrikeLanding(1, new Vec2d(2750, 300), "shell", field.Rules.Strike.LethalMPerCubeRootKg * amount, 1) } : Array.Empty<StrikeLanding>() };
    }

    static List<GroupFired> Shots(IEnumerable<ClashReport> reports, int by) => reports.SelectMany(r => r.Events.OfType<GroupFired>()).Where(f => f.GroupId == by).ToList();

    /// <summary>Thermal sights for a design; the game has none yet.</summary>
    static void GiveThermalSights(ClashTestField field, string design)
    {
        field.Data.GroundComponents["thermal-sight"] = new GroundComponentBlueprint { UniqueID = "thermal-sight", Name = "Thermal sight", Kind = GroundComponentKind.Equipment, MassKg = 1, SmokeSeeThrough = 0.9 };
        field.Data.GroundDesigns[design].Components.Add("thermal-sight");
        field.Renew();
    }

    // ----- what smoke hides -----

    [Test]
    public void ThinSmoke_ShortensTheRangeOfSight()
    {
        var field = new ClashTestField(coarse: true);
        double Mean(double smoke) => Enumerable.Range(1, 40).Average(seed =>
        {
            // Blue comes from 3000 m away, and Red only watches.
            var report = field.Runner.Run(Under(field, Setup(seed, new[] { Unarmed(Group(field, 1, "rifle-section", 1500)) }, new[] { Unarmed(Group(field, 101, "rifle-section", 4500)) },
                bluePlan: ClashPlan.Frontal, objective: new Vec2d(1500, 2000)), _ => smoke));
            int beat = report.Events.OfType<GroupSpotted>().First(s => s.GroupId == 101 && s.Seen).Beat;
            return report.Events.OfType<GroupMoved>().Last(m => m.GroupId == 101 && m.Beat < beat).ToM.X - 1500;
        });
        double clear = Mean(0), thin = Mean(2);
        TestContext.Out.WriteLine(FormattableString.Invariant($"spotted from {clear:0} m, in thin smoke from {thin:0} m"));
        Assert.That(thin, Is.LessThan(0.9 * clear));
        Assert.That(thin, Is.GreaterThan(100), "but they are spotted");
    }

    [Test]
    public void ThickSmoke_HidesAGroup_FromGunsAndObservers_UntilItIsGone()
    {
        var field = new ClashTestField(coarse: true);
        bool Thick(int beat) => beat is >= 6 and < 10;
        ClashReport Run(int seed) => field.Runner.Run(Under(field, Setup(seed,
            new[] { Group(field, 1, "anti-tank-gun-team", 2500), Group(field, 2, "field-howitzer-battery", 700), Group(field, 3, "forward-observer-team", 2300) },
            new[] { Group(field, 101, "supply-column", 3000) }), beat => Thick(beat) ? 50 : 0));
        var reports = Enumerable.Range(1, 10).Select(Run).ToList();
        foreach (var report in reports)
        {
            var seen = report.Events.OfType<GroupSpotted>().Where(s => s.GroupId == 101).ToList();
            Assert.That(seen[0].Seen && seen[0].Beat < 6);
            Assert.That(seen[1], Is.EqualTo(new GroupSpotted(6, 101, false) { BySmoke = true }));
            Assert.That(seen[2].Seen && seen[2].Beat >= 10, "spotted again when it is gone");
            Assert.That(report.Events.OfType<GroupFired>().Any(f => Thick(f.Beat)), Is.False);
            Assert.That(report.Events.OfType<GroupShelled>().Any(f => Thick(f.Beat)), Is.False);
        }
        Assert.That(Shots(reports, 1), Is.Not.Empty);
        Assert.That(reports.SelectMany(r => r.Events.OfType<GroupShelled>()).Any(s => s.ObserverId == 3));
        Assert.That(ClashLog.Write(reports[0], field.Data), Does.Contain("Blue supply column 101 is lost from sight in the smoke."));

        // A mod whose smoke rules say nothing of sight keeps its smoke as it was.
        field.Rules.Smoke.BlocksSightAt = 0;
        field.Rules.Smoke.SightShare.Clear();
        field.Rules.Smoke.HitShare = 1;
        Assert.That(Run(1).Events.OfType<GroupSpotted>().Where(s => s.GroupId == 101 && !s.Seen), Is.Empty);
    }

    [Test]
    public void ThinSmoke_SpoilsTheAim()
    {
        var field = new ClashTestField(coarse: true);
        field.Rules.Beats = 5;
        double HitsPerRound(double smoke)
        {
            var shots = Shots(Enumerable.Range(1, 150).Select(seed => field.Runner.Run(Under(field, Setup(seed, new[] { Group(field, 1, "anti-tank-gun-team", 2500) }, new[] { Group(field, 101, "supply-column", 3000) }), _ => smoke))), 1);
            return shots.Sum(s => s.Hits) / (double)shots.Sum(s => s.Rounds);
        }
        // Smoke of 8 over 500 m is a haze of 40.
        double clear = HitsPerRound(0), hazy = HitsPerRound(8), expected = 1 - (1 - field.Rules.Smoke.HitShare) * 0.4;
        TestContext.Out.WriteLine(FormattableString.Invariant($"hits for a round {clear:0.0000}, in thin smoke {hazy:0.0000}"));
        Assert.That(hazy / clear, Is.EqualTo(expected).Within(0.12));
    }

    // ----- thermal sights, and the smoke that hides from them -----

    [Test]
    public void ThermalSights_SeeThroughOrdinarySmoke_NotThroughSmokeThatHidesHeat()
    {
        var field = new ClashTestField(coarse: true);
        List<ClashReport> InSmoke() => Enumerable.Range(1, 10).Select(seed => field.Runner.Run(Under(field, Setup(seed, new[] { Group(field, 1, "rifle-section", 2500), Group(field, 2, "anti-tank-gun-team", 2500, 2100) }, new[] { Group(field, 101, "supply-column", 3000) }), _ => 40))).ToList();
        bool AnySpotted(List<ClashReport> reports) => reports.SelectMany(r => r.Events.OfType<GroupSpotted>()).Any(s => s.GroupId == 101 && s.Seen);
        Assert.That(AnySpotted(InSmoke()), Is.False, "plain eyes");
        GiveThermalSights(field, "rifle-soldier");
        var thermal = InSmoke();
        Assert.That(AnySpotted(thermal), "thermal sights");
        Assert.That(Shots(thermal, 2), Is.Empty, "a gun without them does not see what it is told of");
        Assert.That(GroundDesigner.Describe(field.Data.GroundComponents["thermal-sight"], field.Data), Is.EqualTo("sees through 90 % of ordinary smoke"));

        // The howitzers lay it on lasers, 500 m from the riflemen with thermal sights.
        ClashReport Shelled(bool blocksThermal, bool backwards = false)
        {
            var other = new ClashTestField(coarse: true);
            GiveThermalSights(other, "rifle-soldier");
            other.Data.GroundRounds[SmokeShell].BlocksThermal = blocksThermal;
            return (backwards ? other.NewRunner(backwards: true) : other.Runner).Run(Setup(4, new[] { Group(other, 1, "rifle-section", 2700), Group(other, 2, "smoke-howitzer-battery", 700), Group(other, 3, "forward-observer-team", 2500) },
                new[] { Unarmed(Group(other, 101, "laser-section", 3200)) }));
        }
        ClashReport ordinary = Shelled(false), multispectral = Shelled(true);
        Assert.That(ordinary.Events.OfType<SmokeOnField>(), Is.Not.Empty.And.All.Matches<SmokeOnField>(s => s.BlocksThermal == null));
        Assert.That(ordinary.Events.OfType<GroupSpotted>().Any(s => s.GroupId == 101 && s.BySmoke), Is.False, "the thermal sights still see them");
        Assert.That(multispectral.Events.OfType<SmokeOnField>().Any(s => s.BlocksThermal?.Max() > 50), "both kinds are told apart");
        Assert.That(multispectral.Events.OfType<GroupSpotted>().Any(s => s.GroupId == 101 && s.BySmoke), "hidden from thermal sights too");

        string events = JsonConvert.SerializeObject(multispectral.Events);
        Assert.That(JsonConvert.SerializeObject(Shelled(true, backwards: true).Events), Is.EqualTo(events), "last group first");
        Assert.That(JsonConvert.SerializeObject(GroundBattleJson.Copy(multispectral).Events), Is.EqualTo(events), "saved and loaded");
    }
}
