using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Fire and movement in a group on land: part of it dashes while the rest cover, and on average it gets on about as it did before.</summary>
[TestFixture]
public class ClashDashTests
{
    static ClashTestField Field(bool dashes = true)
    {
        var field = new ClashTestField(coarse: true);
        // By itself: the contact drill makes an advance faster or slower by the threat.
        field.Rules.Drill = null;
        if (!dashes)
            field.Rules.Dash = null;
        field.Renew();
        return field;
    }

    static List<GroundComponentBlueprint> Parts(ClashTestField field, string design) => field.Data.GroundDesigns[design].PartsIn(field.Data).ToList();
    static double DashOf(ClashTestField field, string design) => field.Runner.PieceOf(design).DashMs;

    /// <summary>One group of Red's on a plain, and one of Blue's that can neither shoot nor go anywhere.</summary>
    static ClashReport Run(ClashTestField field, int seed, string group, ClashPlan plan, Vec2d enemyAt, Vec2d objective, int members = 0, string enemy = "supply-column")
    {
        var terrain = field.Terrain(1);
        Array.Fill(terrain.Ground, SurfaceKind.Lowland);
        Array.Clear(terrain.Cover);
        Array.Clear(terrain.ObstacleM);
        Array.Clear(terrain.HeightM);
        var red = GroupState.Fresh(1, field.Data.GroundGroups[group], 1, new Vec2d(500, 2000), 0, 0, field.Runner);
        if (members > 0)
            red = red with { Members = new[] { red.Members[0] with { Count = members } } };
        var blue = GroupState.Fresh(101, field.Data.GroundGroups[enemy], 1, enemyAt, 180, 0, field.Runner);
        blue = blue with { Ammo = blue.Ammo.ToDictionary(a => a.Key, _ => 0), Members = blue.Members.Select(m => m with { Condition = GroundCondition.MobilityOut }).ToList() };
        return field.Runner.Run(new ClashSetup((ulong)seed, 0, terrain, 1.2, objective, new[]
        {
            new ClashSide("Red", plan, new Vec2d(plan == ClashPlan.Withdraw ? terrain.LengthM : 0, 2000), new[] { red }), new ClashSide("Blue", ClashPlan.Hold, new Vec2d(terrain.LengthM, 3900), new[] { blue }),
        }));
    }

    static readonly Vec2d Corner = new(5900, 3900), Far = new(5500, 2000);
    static List<GroupMoved> Moves(ClashReport report) => report.Events.OfType<GroupMoved>().Where(m => m.GroupId == 1 && m.FromM != m.ToM).ToList();

    [Test]
    public void SoldiersRun_AndVehiclesDashByTheirPower_UpToALimit()
    {
        var field = Field();
        Assert.That(DashOf(field, "rifle-soldier"), Is.EqualTo(3));
        Assert.That(new[] { "tank", "supply-truck" }.Select(d => DashOf(field, d) * 3.6), Is.All.InRange(28, 32), "typical vehicles");
        foreach (string design in new[] { "anti-tank-gun", "gunboat" })
            Assert.That(DashOf(field, design), Is.Zero, design);

        // The tank with an engine for so many kW a tonne.
        double With(double kwPerTonne)
        {
            var parts = Parts(field, "tank").Select(p => p.Copy()).ToList();
            foreach (var p in parts)
                p.HaulsKg = p.Kind == GroundComponentKind.Engine ? kwPerTonne / 10 * parts.Sum(o => o.MassKg) / parts.Count(o => o.Kind == GroundComponentKind.Engine) : 0;
            return ClashRunner.DashMsOf(parts, false, field.Rules) * 3.6;
        }
        TestContext.Out.WriteLine(string.Join(", ", new[] { 5, 10, 12.5, 20, 30, 40 }.Select(kw => $"{kw} kW/t: {With(kw):0.0} km/h")));
        Assert.That(With(12.5), Is.EqualTo(30).Within(0.1));
        Assert.That(With(5), Is.EqualTo(With(10) / 2).Within(1e-9));
        Assert.That(new[] { 5, 10, 12.5, 20, 29 }.Select(With), Is.Ordered.Ascending.And.Unique);
        Assert.That((With(31), With(60)), Is.EqualTo((With(30), With(30))).Using<double>((a, b) => Math.Abs(a - b) < 0.1 ? 0 : 1));
    }

    [Test]
    public void OnAverage_AnAdvanceIsAsFastAsBefore_InEverySituation_AndSoAreThoseWhoLeave()
    {
        var field = Field();
        var dash = field.Rules.Dash!;
        foreach (var how in new[] { dash.Unlikely, dash.Possible, dash.UnderFire })
            foreach (var (design, person) in new[] { ("rifle-soldier", true), ("tank", false), ("supply-truck", false) })
                Assert.That(ClashRunner.AdvanceMs(DashOf(field, design), person, how.Share, how, field.Rules), Is.EqualTo(ClashRunner.SpeedOf(Parts(field, design), person, field.Rules)).Within(3).Percent, design);
        Assert.That(new[] { dash.Unlikely, dash.Possible, dash.UnderFire }.Select(s => s.Share), Is.EqualTo(new[] { 1, 0.5, 0.33 }));

        // An attack for half an hour, with an enemy who has been seen, and a withdrawal.
        var before = Field(dashes: false);
        foreach (string group in new[] { "rifle-section", "tank-squad" })
            foreach (var plan in new[] { ClashPlan.Frontal, ClashPlan.Withdraw })
            {
                double Way(ClashTestField of) => Moves(Run(of, 1, group, plan, Corner, Far)).TakeWhile(m => m.Beat < 3).Sum(m => (m.ToM - m.FromM).Length);
                Assert.That(Way(field), Is.EqualTo(Way(before)).Within(3).Percent, $"{group}, {plan}");
            }
    }

    [Test]
    public void OneThatIsAlone_MovesAndHaltsByTurns_AndGetsAsFar()
    {
        var field = Field();
        field.Rules.SpotRangeM = 1e6;
        field.Rules.Beats = 7;
        field.Rules.Steps.HoldBeats = 100_000;
        // Seen, and nearer than contact is possible.
        field.Rules.Dash!.PossibleWithinM = 1e4;
        List<int> Steps(int members, out double way)
        {
            // Without ammunition, so that nobody disturbs them.
            foreach (var gun in field.Data.GroundComponents.Values.Where(c => c.Kind == GroundComponentKind.Gun))
                gun.RoundsPerBeat = 0;
            field.Renew();
            var moves = Moves(Run(field, 1, "tank-squad", ClashPlan.Frontal, Corner, Far, members)).Where(m => m.Beat > 0).ToList();
            way = moves.Sum(m => (m.ToM - m.FromM).Length);
            return moves.GroupBy(m => m.Beat).Select(m => m.Count()).ToList();
        }
        var (squad, alone) = (Steps(3, out double together), Steps(1, out double single));
        TestContext.Out.WriteLine($"steps with a move in a beat: three {string.Join(" ", squad)}, one {string.Join(" ", alone)}; {together:0} and {single:0} m");
        Assert.That(squad, Is.All.EqualTo(5));
        Assert.That(alone, Is.All.InRange(2, 3));
        Assert.That(alone.Sum(), Is.EqualTo(squad.Sum() / 2));
        Assert.That(single, Is.EqualTo(together).Within(5).Percent);
    }

    [Test]
    public void ThoseWhoCover_FireInFull_AndThoseWhoseTurnItIs_ALittle()
    {
        var field = Field();
        (field.Rules.SpotRangeM, field.Rules.Beats) = (1e6, 1);
        double Rounds(ClashPlan plan) => Enumerable.Range(1, 300).Average(s => (double)Run(field, s, "rifle-section", plan, new Vec2d(1050, 2000), Far, enemy: "rifle-section").Events.OfType<GroupFired>().Where(f => f.GroupId == 1).Sum(f => f.Rounds));
        double halted = Rounds(ClashPlan.Hold);
        // Beyond contact, where attackers do not wait for each other.
        field.Rules.ContactM = 0;
        double moving = Rounds(ClashPlan.Frontal), share = field.Rules.Dash!.Possible.Share;
        TestContext.Out.WriteLine($"{halted:0.0} rounds from a halt, {moving:0.0} in dashes");
        Assert.That(moving / halted, Is.EqualTo(1 - share + share * field.Rules.Dash.MovingFireShare).Within(0.05));
    }

    [Test]
    public void AVehicleInADash_IsHarderToHit_TheFasterAndFurtherAwayItIs()
    {
        var field = Field();
        var gun = field.Data.GroundDesigns["tank"].PartsIn(field.Data).First(p => p.Kind == GroundComponentKind.Gun && !p.Secondary);
        var round = field.Data.GroundRounds[gun.Round];
        double Hit(double dashMs, double range) => ClashState.HitChance(6, gun, round, range, false, false, field.Rules, field.Rules.Dash!.LeadErrorShare * dashMs * range / round.MuzzleSpeedMs);
        TestContext.Out.WriteLine($"at 1000 m: halted {Hit(0, 1000):P0}, in a dash of 30 km/h {Hit(8.33, 1000):P0}, of 45 km/h {Hit(12.5, 1000):P0}");
        Assert.That(Hit(0, 1000), Is.EqualTo(ClashState.HitChance(6, gun, round, 1000, false, false, field.Rules)));
        Assert.That(new[] { 0, 5, 8.33, 12.5 }.Select(v => Hit(v, 1000)), Is.Ordered.Descending.And.Unique);
        Assert.That(Hit(8.33, 1500) / Hit(0, 1500), Is.LessThan(Hit(8.33, 500) / Hit(0, 500)));
    }

    /// <summary>Data without dashes, as in the saves of older games. That their clashes come out to the last shot as before was checked with ClashMeasurements.</summary>
    [Test]
    public void OldData_KeepTheirSpeeds()
    {
        Assert.That(JsonConvert.DeserializeObject<GroundClashRulesBlueprint>("{ \"PersonSpeedMs\": 0.8 }")!.Dash, Is.Null);
        var old = Field(dashes: false);
        Assert.That((DashOf(old, "tank"), DashOf(old, "rifle-soldier")), Is.EqualTo((0.0, 0.0)));
        Assert.That(ClashRunner.AdvanceMs(Parts(old, "tank"), false, old.Rules), Is.EqualTo(old.Rules.VehicleSpeedMs));
        Assert.That((Moves(Run(old, 1, "rifle-section", ClashPlan.Withdraw, Corner, Far))[0] is var first ? (first.ToM - first.FromM).Length : 0), Is.EqualTo(old.Rules.PersonSpeedMs * old.Rules.BeatMinutes * 60).Within(1e-6));
    }
}
