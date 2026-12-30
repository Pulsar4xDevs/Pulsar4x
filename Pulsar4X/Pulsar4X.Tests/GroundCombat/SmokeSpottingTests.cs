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

    /// <summary>A target that stays where it is: trucks that could drive would leave when they are shot at.</summary>
    static GroupState Trucks(ClashTestField field)
    {
        var column = Group(field, 101, "supply-column", 3000);
        return column with { Members = column.Members.Select(m => m with { Condition = GroundCondition.MobilityOut }).ToList() };
    }

    static ClashSetup Setup(int seed, GroupState[] red, GroupState[] blue, ClashPlan redPlan = ClashPlan.Hold, ClashPlan bluePlan = ClashPlan.Hold, Vec2d? objective = null)
        => new((ulong)seed, 0, Flat.Value, 1.2, objective ?? new Vec2d(2500, 2000), new[] { new ClashSide("Red", redPlan, new Vec2d(0, 2000), red), new ClashSide("Blue", bluePlan, new Vec2d(6000, 2000), blue) });

    /// <summary>Smoke all over the field, as much in each beat as is asked for and gone in the next.</summary>
    static ClashSetup Under(ClashTestField field, ClashSetup setup, Func<int, double> smoke)
    {
        field.InWholeBeats();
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
            new[] { Trucks(field) }), beat => Thick(beat) ? 50 : 0));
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
            var shots = Shots(Enumerable.Range(1, 150).Select(seed => field.Runner.Run(Under(field, Setup(seed, new[] { Group(field, 1, "anti-tank-gun-team", 2750) }, new[] { Trucks(field) }), _ => smoke))), 1);
            return shots.Sum(s => s.Hits) / (double)shots.Sum(s => s.Rounds);
        }
        // Smoke of 16 over 250 m is a haze of 40.
        double clear = HitsPerRound(0), hazy = HitsPerRound(16), expected = 1 - (1 - field.Rules.Smoke.HitShare) * 0.4;
        TestContext.Out.WriteLine(FormattableString.Invariant($"hits for a round {clear:0.0000}, in thin smoke {hazy:0.0000}"));
        Assert.That(hazy / clear, Is.EqualTo(expected).Within(0.12));
    }

    // ----- thermal sights, and the smoke that hides from them -----

    [Test]
    public void ThermalSights_SeeThroughOrdinarySmoke_NotThroughSmokeThatHidesHeat()
    {
        var field = new ClashTestField(coarse: true);
        List<ClashReport> InSmoke() => Enumerable.Range(1, 10).Select(seed => field.Runner.Run(Under(field, Setup(seed, new[] { Group(field, 1, "rifle-section", 2500), Group(field, 2, "anti-tank-gun-team", 2500, 2100) }, new[] { Trucks(field) }), _ => 40))).ToList();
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
            return (backwards ? other.NewRunner(backwards: true) : other.Runner).Run(Setup(1, new[] { Group(other, 1, "rifle-section", 2700), Group(other, 2, "smoke-howitzer-battery", 700), Group(other, 3, "forward-observer-team", 2500) },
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

    // ----- smoke of one's own -----

    [Test]
    public void SmokeGrenadesAndDischargers_AreEquipment_ThatStockInfantryTanksAndCarriersHave()
    {
        var data = new ClashTestField(coarse: true).Data;
        foreach (var (item, soldiers, designs) in new[]
        {
            ("smoke-grenades", true, new[] { "rifle-soldier", "rifle-soldier-armoured", "machine-gunner", "assault-trooper", "laser-trooper" }),
            ("smoke-dischargers", false, new[] { "tank", "light-scout-tank", "heavy-tank", "troop-carrier" }),
        })
        {
            var component = data.GroundComponents[item];
            Assert.That((GroundDesigner.IsEquipment(component), GroundDesigner.ForSoldiers(component)), Is.EqualTo((true, soldiers)));
            Assert.That(GroundDesigner.Describe(component, data), Does.Match("^1 x smoke (grenade|discharger salvo): a group that is spotted and under fire hides itself in smoke when "));
            foreach (string id in designs)
            {
                var design = data.GroundDesigns[id];
                Assert.That(design.Components.Count(c => c == item), Is.EqualTo(1), id);
                Assert.That(GroundDesigner.Problem(design, 1, data), Is.Null, id);
                var without = new GroundDesignBlueprint { UniqueID = id, Name = design.Name, Species = design.Species, Components = design.Components.Where(c => c != item).ToList(), CustomHull = design.CustomHull, Fittings = design.Fittings };
                Assert.That(GroundSceneBuilder.Build(design, data).Scene.SceneHash, Is.EqualTo(GroundSceneBuilder.Build(without, data).Scene.SceneHash), "it is hit as before");
            }
        }
        var twice = data.GroundDesigns["tank"];
        twice.Components.Add("smoke-dischargers");
        Assert.That(GroundDesigner.Problem(twice, 1, data), Is.EqualTo("There is place on the outside for one set of smoke dischargers."));
    }

    static List<GroupSmoked> Smoked(IEnumerable<ClashReport> reports, int by) => reports.SelectMany(r => r.Events.OfType<GroupSmoked>()).Where(s => s.GroupId == by).ToList();

    [Test]
    public void AGroupThatPullsBackUnderFire_HidesItselfInSmoke_AndIsShotAtLess()
    {
        var field = new ClashTestField(coarse: true);
        ClashSetup Retreat(int seed, bool grenades)
        {
            var section = Group(field, 101, "rifle-section", 2850);
            if (!grenades)
                section = section with { Ammo = section.Ammo.ToDictionary(a => a.Key, a => a.Key == "round-smoke-grenade" ? 0 : a.Value) };
            return Setup(seed, new[] { Group(field, 1, "supported-rifle-section", 2500), Group(field, 2, "supported-rifle-section", 2500, 2100) }, new[] { section }, bluePlan: ClashPlan.Withdraw);
        }
        var with = Enumerable.Range(1, 40).Select(s => field.Runner.Run(Retreat(s, true))).ToList();
        var without = Enumerable.Range(1, 40).Select(s => field.Runner.Run(Retreat(s, false))).ToList();
        var smoked = Smoked(with, 101);
        int At(List<ClashReport> reports) => reports.Sum(r => r.Events.OfType<GroupFired>().Where(f => f.TargetId == 101).Sum(f => f.Rounds));
        TestContext.Out.WriteLine($"smoked {smoked.Count} times; {At(with)} rounds at them, {At(without)} without smoke; {with.Sum(r => ClashTestField.Out(r.Sides[1]))} lost, {without.Sum(r => ClashTestField.Out(r.Sides[1]))} without");
        Assert.That(smoked, Is.Not.Empty.And.All.Matches<GroupSmoked>(s => s.Reason == "it is pulling back" && s.RoundId == "round-smoke-grenade"));
        Assert.That(At(with), Is.LessThan(0.8 * At(without)));
        Assert.That(with.SelectMany(r => r.Events.OfType<GroupSpotted>()).Any(s => s.GroupId == 101 && s.BySmoke));
        foreach (var report in with)
        {
            Assert.That(report.Events.OfType<GroupSmoked>().Where(s => s.GroupId == 101).Sum(s => s.Rounds), Is.LessThanOrEqualTo(10), "one for each man");
            // The smoke is out at the end of the beat, and what it cost is gone in the playback too.
            foreach (var s in report.Events.OfType<GroupSmoked>())
                Assert.That(report.Events.OfType<SmokeOnField>().Any(f => f.Beat == s.Beat));
            Assert.That(JsonConvert.SerializeObject(ClashPlayback.Frames(report, field.Rules.Beats)[^1].Select(g => g.State.Ammo)), Is.EqualTo(JsonConvert.SerializeObject(report.Sides.SelectMany(s => s.End).Select(g => g.Ammo))));
        }
        int seed = with.FindIndex(r => r.Events.OfType<GroupSmoked>().Any()) + 1;
        Assert.That(ClashLog.Write(with[seed - 1], field.Data), Does.Match("Blue rifle section 101 hides itself in smoke with [0-9]+ x smoke grenade: it is pulling back"));
        string events = JsonConvert.SerializeObject(with[seed - 1].Events);
        Assert.That(JsonConvert.SerializeObject(field.NewRunner(backwards: true).Run(Retreat(seed, true)).Events), Is.EqualTo(events), "last group first");
        Assert.That(JsonConvert.SerializeObject(GroundBattleJson.Copy(with[seed - 1]).Events), Is.EqualTo(events), "saved and loaded");
    }

    [Test]
    public void AGroupPinnedOrShakenInTheOpen_HidesItself_NotInCoverNorInATrenchNorInEnoughSmoke()
    {
        var field = new ClashTestField(coarse: true);
        List<GroupSmoked> Runs(double cover = 0, double dugIn = 0, double smoke = 0) => Smoked(Enumerable.Range(1, 15).Select(seed =>
        {
            var setup = Setup(seed, new[] { Group(field, 1, "supported-rifle-section", 2500), Group(field, 2, "supported-rifle-section", 2500, 2100) },
                new[] { Unarmed(Group(field, 101, "tank-squad", 5500)), Group(field, 102, "rifle-section", 2750) with { Suppression = 90, Morale = 90, DugIn = dugIn } });
            var terrain = GroundBattleJson.Copy(setup.Terrain);
            Array.Fill(terrain.Cover, (float)cover);
            field.Rules.Beats = 6;
            return field.Runner.Run((smoke > 0 ? Under(field, setup, _ => smoke) : setup) with { Terrain = terrain });
        }), 102).Where(s => s.Reason != "it is pulling back").ToList();
        Assert.That(Runs(), Is.Not.Empty.And.All.Matches<GroupSmoked>(s => s.Reason is "it is pinned in the open" or "it is shaken in the open"));
        Assert.That(Runs(cover: 0.4), Is.Empty, "in cover");
        Assert.That(Runs(dugIn: 1), Is.Empty, "dug in");
        // They stay in sight, so that only the smoke that is there already holds them back.
        field.Rules.Smoke.BlocksSightAt = 0;
        field.Rules.Smoke.SightShare.Clear();
        Assert.That(Runs(smoke: 10), Is.Not.Empty);
        Assert.That(Runs(smoke: 70), Is.Empty, "there is enough smoke");
        field.Rules.Smoke.OpenCover = 0;
        Assert.That(Runs(), Is.Empty, "a mod may do without it");
    }

    // ----- smoke for others -----

    [Test]
    public void Artillery_ScreensThoseWhoAdvanceOverOpenGround_NotFromAnEnemyInSmokeAlready_NorFromOneItsSideOutguns()
    {
        var field = new ClashTestField(coarse: true);
        List<ClashReport> Runs(ClashPlan plan = ClashPlan.Frontal, int tanks = 0, double cover = 0, bool backwards = false) => Enumerable.Range(1, 12).Select(seed =>
        {
            var red = new[] { Group(field, 1, "smoke-howitzer-battery", 700), Group(field, 2, "forward-observer-team", 2200, 1900), Group(field, 3, "rifle-section", 2300), Group(field, 4, "rifle-section", 2300, 2100) }
                .Concat(Enumerable.Range(0, tanks).Select(i => Group(field, 5 + i, "tank-squad", 2300, 2200 + 60 * i))).ToArray();
            var setup = Setup(seed, red, new[] { Group(field, 101, "supported-rifle-section", 3000), Group(field, 102, "supported-rifle-section", 3000, 2150) }, plan, objective: new Vec2d(3000, 2000));
            var terrain = GroundBattleJson.Copy(setup.Terrain);
            Array.Fill(terrain.Cover, (float)cover);
            return (backwards ? field.NewRunner(backwards: true) : field.Runner).Run(setup with { Terrain = terrain });
        }).ToList();
        List<GroupShelled> Screens(IEnumerable<ClashReport> reports) => reports.SelectMany(r => r.Events.OfType<GroupShelled>()).Where(s => s.ScreensId != null).ToList();

        var reports = Runs();
        var screens = Screens(reports);
        TestContext.Out.WriteLine($"{screens.Count} screens in {reports.Count} clashes; {reports.Sum(r => ClashTestField.Out(r.Sides[0]))} of the attackers lost");
        Assert.That(screens, Is.Not.Empty.And.All.Matches<GroupShelled>(s => s.GroupId == 1 && s.RoundId == SmokeShell && s.TargetId is 101 or 102 && s.ScreensId is 3 or 4 && s.Rounds <= field.Rules.Smoke.ScreenShells && s.Hits == 0));
        Assert.That(screens.SelectMany(s => s.LandedM).Average(p => p.X), Is.EqualTo(3000 - field.Rules.Smoke.ScreenAheadM).Within(30), "before the enemy");
        Assert.That(ClashLog.Write(reports.First(r => Screens(new[] { r }).Count > 0), field.Data), Does.Match("Red howitzer battery with smoke shells 1 lays a smoke screen before Blue supported rifle section 10[12] with [0-9]+ x 105 mm smoke shell, to cover the advance of Red rifle section [34]"));
        foreach (var report in reports)
            foreach (var screen in report.Events.OfType<GroupShelled>().Where(s => s.ScreensId != null))
            {
                // The enemy holds, so it is where it began. Bursts of the same beat come after the decision.
                int cell = Flat.Value.CellAt(new Vec2d(3000, screen.TargetId == 101 ? 2000 : 2150));
                var before = report.Events.OfType<SmokeOnField>().FirstOrDefault(s => s.Beat == screen.Beat - 1);
                int level = before?.Cells.ToList().IndexOf(cell) is >= 0 and var at ? before.Levels[at] : 0;
                Assert.That(level * field.Rules.Smoke.KeptPerBeat, Is.LessThanOrEqualTo(field.Rules.Smoke.EnoughSmoke));
            }
        Assert.That(JsonConvert.SerializeObject(Runs(backwards: true).Select(r => r.Events)), Is.EqualTo(JsonConvert.SerializeObject(reports.Select(r => r.Events))), "last group first");
        Assert.That(JsonConvert.SerializeObject(GroundBattleJson.Copy(reports[0]).Events), Is.EqualTo(JsonConvert.SerializeObject(reports[0].Events)), "saved and loaded");

        Assert.That(Screens(Runs(ClashPlan.Hold)), Is.Empty, "nobody advances");
        Assert.That(Screens(Runs(cover: 0.4)), Is.Empty, "they advance in cover");
        var withTanks = Screens(Runs(tanks: 4));
        TestContext.Out.WriteLine($"with four tank squads {withTanks.Count}");
        Assert.That(withTanks, Has.Count.LessThan(0.2 * screens.Count), "the tanks shoot them to pieces, and want to see them");
        field.Rules.Smoke.ScreenShells = 0;
        Assert.That(Screens(Runs()), Is.Empty, "a mod may do without it");
    }

    [Test]
    public void ACarrierUnderFire_HidesTheSoldiersThatGetOutOfIt()
    {
        var field = new ClashTestField(coarse: true);
        var reports = Enumerable.Range(1, 20).Select(seed => field.Runner.Run(Setup(seed,
            new[] { Group(field, 1, "rifle-section", 500), Group(field, 2, "rifle-section", 500, 2100), Group(field, 3, "troop-carrier-squad", 450, 2050) },
            new[] { Group(field, 101, "tank-squad", 2500), Group(field, 102, "rifle-section", 2300) }, redPlan: ClashPlan.Frontal))).ToList();
        var smoked = Smoked(reports, 3).Where(s => s.Reason == "soldiers get out of it").ToList();
        Assert.That(smoked, Is.Not.Empty.And.All.Matches<GroupSmoked>(s => s.RoundId == "round-smoke-discharger"));
        Assert.That(reports.Any(r => r.Events.OfType<GroupSmoked>().Any(s => s.Reason == "soldiers get out of it" && r.Events.OfType<GroupDismounted>().Any(d => d.TransportId == 3 && d.Beat == s.Beat))));
    }
}
