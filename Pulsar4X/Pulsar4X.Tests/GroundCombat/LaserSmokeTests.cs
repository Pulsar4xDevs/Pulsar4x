using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Lasers, and the smoke that weakens them, on the field and in rooms.</summary>
[TestFixture]
public class LaserSmokeTests
{
    const string Pulse = "round-laser-pulse", SmokeShell = "round-105mm-smoke";

    [Test]
    public void SmokeWeakensALaser_Evenly()
    {
        var field = new ClashTestField(coarse: true);
        var rules = field.Rules.Smoke;
        var bands = field.Runner.Rules.SpeedBands;
        var through = Enumerable.Range(0, 101).Select(s => GroundBeams.Through(s, rules)).ToList();
        Assert.That(through, Is.Ordered.Descending);
        Assert.That(through[0], Is.EqualTo(1));
        Assert.That(through[100], Is.EqualTo(rules.BeamShare[^1].Share).Within(1e-9));
        // What a hit does on average, by its share of the energy: no steps where the bands meet, and hardly anything in thick smoke.
        var row = Enumerable.Range(0, bands.Count).Select(b => bands[b].SampledShare).ToList();
        double Mean(double share) => GroundBeams.HitShare(share, bands) * Enumerable.Range(0, 1000).Average(i => row[GroundBeams.Band(share, bands, (i + 0.5) / 1000)]);
        var means = through.Select(Mean).ToList();
        Assert.That(means, Is.Ordered.Descending);
        Assert.That(means.Zip(means.Skip(1), (a, b) => a - b).Max(), Is.LessThan(0.03));
        Assert.That(means[100], Is.LessThan(0.05));
        rules.BeamShare.Clear();
        Assert.That(GroundBeams.Through(70, rules), Is.EqualTo(1), "a mod may do without it");
    }

    /// <summary>Made once: a clash does not change its ground.</summary>
    static readonly Lazy<BattleTerrain> Flat = new(() =>
    {
        var terrain = new ClashTestField(coarse: true).Terrain(1);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        return terrain;
    });

    /// <summary>A section with lasers, or another, 500 m from riflemen without ammunition. A strike lands between them in every beat of <paramref name="smoky"/>, too far from both to hurt them.</summary>
    static ClashSetup Range(ClashTestField field, int seed, bool smoky, string shooters = "laser-section", double air = 1.2)
    {
        var red = GroupState.Fresh(1, field.Data.GroundGroups[shooters], 1, new Vec2d(2500, 2000), 0, 0, field.Runner);
        var blue = GroupState.Fresh(101, field.Data.GroundGroups["rifle-section"], 1, new Vec2d(3000, 2000), 180, 0, field.Runner);
        return new((ulong)seed, 0, Flat.Value, air, new Vec2d(2500, 2000), new[]
        {
            new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { red }),
            new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { blue with { Ammo = blue.Ammo.ToDictionary(a => a.Key, _ => 0) } }),
        })
        {
            Strikes = (beat, _) => smoky ? new[] { new StrikeLanding(1, new Vec2d(2750, 2000), "shell", field.Rules.Strike.LethalMPerCubeRootKg * 4, 1) } : Array.Empty<StrikeLanding>(),
        };
    }

    static List<GroupFired> Fire(IEnumerable<ClashReport> reports) => reports.SelectMany(r => r.Events.OfType<GroupFired>()).Where(f => f.GroupId == 1).ToList();
    /// <summary>Those put out of action in the first beats, for each round fired.</summary>
    static double OutPerRound(List<ClashReport> reports)
        => reports.Sum(r => r.Events.OfType<MemberHit>().Count(h => h.ByGroupId == 1 && (h.After & ~h.Before & GroundCondition.Out) != 0)) / (double)Fire(reports).Sum(f => f.Rounds);

    [Test]
    public void OnTheField_SmokeStopsLasers_NotRifles_AndNoneHangsWithoutAir()
    {
        var field = new ClashTestField().InWholeBeats();
        field.Rules.Beats = 12;
        // Only what smoke does to the light: here it neither hides anybody nor spoils the aim (SmokeSpottingTests).
        field.Rules.Smoke.BlocksSightAt = 0;
        field.Rules.Smoke.SightShare.Clear();
        field.Rules.Smoke.HitShare = 1;
        List<ClashReport> Runs(bool smoky, string shooters = "laser-section", double air = 1.2) => Enumerable.Range(1, 60).Select(s => field.Runner.Run(Range(field, s, smoky, shooters, air))).ToList();
        var (clear, smoky, rifles, riflesInSmoke, vacuum) = (Runs(false), Runs(true), Runs(false, "rifle-section"), Runs(true, "rifle-section"), Runs(true, air: 0));
        double Share(List<ClashReport> runs) => Fire(runs).Average(f => f.BeamShare!.Value);
        TestContext.Out.WriteLine(FormattableString.Invariant($"{field.EngineId}; out for 1000 rounds: laser {1000 * OutPerRound(clear):0.0}, in smoke {1000 * OutPerRound(smoky):0.0}, in a vacuum {1000 * OutPerRound(vacuum):0.0}; rifle {1000 * OutPerRound(rifles):0.0}, in smoke {1000 * OutPerRound(riflesInSmoke):0.0}; light {Share(clear):P0}, {Share(smoky):P0}, {Share(vacuum):P0}"));
        Assert.That(Share(clear), Is.EqualTo(Math.Exp(-0.1 * 0.5 * 1.2 / 1.225)).Within(0.01), "only the air");
        Assert.That(Share(smoky), Is.LessThan(0.5));
        Assert.That(Share(vacuum), Is.EqualTo(1).Within(1e-9));
        Assert.That(OutPerRound(smoky), Is.LessThan(0.5 * OutPerRound(clear)));
        Assert.That(vacuum.SelectMany(r => r.Events).OfType<SmokeOnField>(), Is.Empty);
        Assert.That(Fire(rifles).Concat(Fire(riflesInSmoke)), Has.All.Matches<GroupFired>(f => f.BeamShare == null));
        Assert.That(OutPerRound(riflesInSmoke), Is.EqualTo(OutPerRound(rifles)).Within(0.25 * OutPerRound(rifles)));
        Assert.That(ClashLog.Write(smoky[0], field.Data), Does.Match("laser pulse at Blue rifle section.*[0-9]+ % of the light gets there"));

        // Hits of a laser that was weakened can be fired again too.
        var tables = GroundBattleJson.Copy(field.Runner.TablesAgainst(field.Data.GroundDesigns.Keys.ToHashSet()));
        var hits = smoky.SelectMany(r => r.Events).OfType<MemberHit>().Where(h => h.ByGroupId == 1).DistinctBy(h => h.Shot).Take(40).ToList();
        Assert.That(hits.Select(h => h.Shot!.SpeedBand).Distinct().Count(), Is.GreaterThan(1), "of more than one strength");
        foreach (var hit in hits)
            Assert.That(field.NewRunner().Replay(hit, tables, out string problem)?.Effect, Is.EqualTo(hit.Shot!.Effect), problem);
    }

    [Test]
    public void Smoke_Spreads_ThinsOut_AndIsTheSameInAnyOrderAndAfterASave()
    {
        var field = new ClashTestField(coarse: true);
        var setup = Range(field, 3, true);
        var once = setup with { Strikes = (beat, _) => beat == 2 ? setup.Strikes!(beat, Array.Empty<FireCall?>()) : Array.Empty<StrikeLanding>() };
        var smoke = field.Runner.Run(once).Events.OfType<SmokeOnField>().ToList();
        Assert.That(smoke[0].Beat, Is.EqualTo(2));
        Assert.That(smoke[0].Cells, Has.Count.GreaterThan(1), "wider than a cell");
        Assert.That(smoke[0].Cells, Has.Member(setup.Terrain.CellAt(new Vec2d(2750, 2000))));
        var most = smoke.Select(s => s.Levels.Max()).ToList();
        TestContext.Out.WriteLine(string.Join(", ", most));
        Assert.That(most, Is.Ordered.Descending);
        Assert.That(most[1], Is.EqualTo(most[0] * field.Rules.Smoke.KeptPerBeat).Within(1.5));
        Assert.That(smoke[^1].Beat, Is.LessThan(field.Rules.Beats - 1), "in the end it is gone");

        string events = JsonConvert.SerializeObject(field.Runner.Run(setup).Events);
        Assert.That(JsonConvert.SerializeObject(field.NewRunner(backwards: true).Run(setup).Events), Is.EqualTo(events), "last group first");
        var report = field.Runner.Run(setup);
        Assert.That(JsonConvert.SerializeObject(GroundBattleJson.Copy(report).Events), Is.EqualTo(events), "saved and loaded");
        Assert.That(JsonConvert.SerializeObject(ClashPlayback.Frames(report, field.Rules.Beats)[^1].Where(g => g.Side == 1).Select(g => g.State)), Is.EqualTo(JsonConvert.SerializeObject(report.Sides[1].End)), "played back");
    }

    [Test]
    public void ABurningVehicle_Smokes_ForAWhile()
    {
        var field = new ClashTestField(coarse: true);
        var report = Enumerable.Range(1, 40).Select(s => field.Runner.Run(field.Meeting(s)))
            .First(r => r.Events.OfType<MemberHit>().Any(h => field.Data.GroundDesigns[h.DesignId].Species == "" && (h.After & ~h.Before & GroundCondition.Out) != 0 && h.Beat < 10));
        int lost = report.Events.OfType<MemberHit>().First(h => field.Data.GroundDesigns[h.DesignId].Species == "" && (h.After & ~h.Before & GroundCondition.Out) != 0).Beat;
        var smoke = report.Events.OfType<SmokeOnField>().ToList();
        Assert.That(smoke.Select(s => s.Beat), Has.Member(lost + 1).And.Member(lost + field.Rules.Smoke.WreckBeats));
    }

    [Test]
    public void Artillery_WithSmokeShells_LaysThemOnLasers_AndOnNobodyElse()
    {
        var field = new ClashTestField(coarse: true);
        // The lasers stay in sight in their smoke, so that the battery goes on firing at them.
        field.Rules.Smoke.BlocksSightAt = 0;
        ClashReport Run(int seed, string enemy)
        {
            GroupState Group(int id, string design, double x) => GroupState.Fresh(id, field.Data.GroundGroups[design], 1, new Vec2d(x, 2000), id < 100 ? 0 : 180, 0, field.Runner);
            return field.Runner.Run(new((ulong)seed, 0, Flat.Value, 1.2, new Vec2d(3000, 2000), new[]
            {
                new ClashSide("Red", ClashPlan.Hold, new Vec2d(0, 2000), new[] { Group(1, "smoke-howitzer-battery", 700), Group(2, "forward-observer-team", 2400) }),
                new ClashSide("Blue", ClashPlan.Hold, new Vec2d(6000, 2000), new[] { Group(101, enemy, 3200) }),
            }));
        }
        var lasers = Enumerable.Range(1, 5).Select(s => Run(s, "laser-section")).ToList();
        var smoke = lasers.SelectMany(r => r.Events.OfType<GroupShelled>()).Where(s => s.RoundId == SmokeShell).ToList();
        Assert.That(smoke, Is.Not.Empty.And.All.Matches<GroupShelled>(s => s.Hits == 0));
        Assert.That(lasers.SelectMany(r => r.Events.OfType<GroupShelled>()).Any(s => s.RoundId != SmokeShell), Is.True, "with enough of it, high explosive again");
        Assert.That(ClashLog.Write(lasers[0], field.Data), Does.Contain("lays smoke on the lasers of Blue laser section"));
        Assert.That(Enumerable.Range(1, 5).SelectMany(s => Run(s, "rifle-section").Events.OfType<GroupShelled>()), Is.Not.Empty.And.All.Matches<GroupShelled>(s => s.RoundId != SmokeShell));
    }

    /// <summary>Laser troopers and riflemen in one room, with smoke that does not go away as fast as they shoot.</summary>
    [Test]
    public void InARoom_LasersLoseTheirPowerAsSmokeRises()
    {
        var field = new ClashTestField();
        var rules = field.Data.GroundCombatRules[Pulsar4X.Api.CoreIds.GroundCombatRules].Interior!;
        var clash = new InteriorClash(field.Runner);
        var plan = InteriorMaps.Of(field.Data.GroundStructures["habitat-dome"], new RoomAir(21, 80), rules);
        int dome = plan.Rooms.Single(r => r.Name == "dome").Id;
        (double Share, double OutPerHit, double HitPerRound) In(double smoke, string shooters)
        {
            var map = plan with { Rooms = plan.Rooms.Select(r => r.Id == dome ? r with { Air = r.Air with { Smoke = smoke } } : r).ToList() };
            var events = Enumerable.Range(1, 150).SelectMany(seed => clash.Run(clash.Start(SeedTree.Root(seed), map, new[]
            {
                clash.Group(0, dome, GroupState.Fresh(1, field.Data.GroundGroups[shooters], 1, default, 0, 0, field.Runner)),
                clash.Group(1, dome, GroupState.Fresh(101, field.Data.GroundGroups["rifle-section-armoured"], 1, default, 0, 0, field.Runner)),
            }), 1).Events).ToList();
            var fired = events.OfType<GroupFired>().Where(f => f.GroupId == 1).ToList();
            var hits = events.OfType<MemberHit>().Where(h => h.ByGroupId == 1 && h.Shot != null).ToList();
            return (fired.Average(f => f.BeamShare ?? 1), hits.Average(h => (h.Shot!.Effect & GroundCondition.Out) != 0 ? 1.0 : 0), hits.Count / (double)fired.Sum(f => f.Rounds));
        }
        var lasers = new[] { 0.0, 30, 60, 90 }.Select(s => In(s, "laser-section")).ToList();
        var rifles = new[] { 0.0, 90 }.Select(s => In(s, "rifle-section")).ToList();
        TestContext.Out.WriteLine(field.EngineId + "\n" + string.Join("\n", lasers.Concat(rifles).Select(l => FormattableString.Invariant($"share {l.Share:0.00}, out for a hit {l.OutPerHit:0.00}, hits for a round {l.HitPerRound:0.000}"))));
        Assert.That(lasers.Select(l => l.Share), Is.Ordered.Descending);
        Assert.That(lasers.Select(l => l.OutPerHit * l.HitPerRound), Is.Ordered.Descending);
        double left = lasers[^1].OutPerHit * lasers[^1].HitPerRound / (lasers[0].OutPerHit * lasers[0].HitPerRound), leftOfRifle = rifles[1].OutPerHit * rifles[1].HitPerRound / (rifles[0].OutPerHit * rifles[0].HitPerRound);
        Assert.That(left, Is.LessThan(0.5 * leftOfRifle), "a rifle is only harder to aim");
    }
}
