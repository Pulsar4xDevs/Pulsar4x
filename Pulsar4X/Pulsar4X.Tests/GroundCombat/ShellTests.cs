using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Tanks carry several kinds of shell and a machine gun, and use the one that does most to what they shoot at.</summary>
[TestFixture]
public class ShellTests
{
    const string Sabot = "round-75mm-sabot", Explosive = "round-75mm-he", Fragments = "round-75mm-frag", Solid = "round-75mm-ap", MachineGun = "round-machine-gun";

    /// <summary>Red's three tank squads 400 m from one kind of Blue's groups, on flat open ground, for half an hour.</summary>
    static ClashSetup Range(ClashTestField field, int seed, string targets, double dugIn)
    {
        field.Rules.Beats = 6;
        var line = ClashTests.FiringLine(field, seed, dugIn, false);
        return line with
        {
            Sides = new[]
            {
                line.Sides[0] with { Groups = line.Sides[0].Groups.Where(g => g.GroupDesignId == "tank-squad").Select(g => g with { PositionM = g.PositionM + new Vec2d(200, 0) }).ToList() },
                line.Sides[1] with { Groups = line.Sides[1].Groups.Where(g => g.GroupDesignId == targets).ToList() },
            },
        };
    }

    static List<string> Fired(ClashTestField field, string targets, double dugIn, int beats = 6) => Enumerable.Range(1, 20)
        .SelectMany(seed => field.Runner.Run(Range(field, seed, targets, dugIn)).Events.OfType<GroupFired>()).Where(f => f.GroupId < 100 && f.Beat < beats).Select(f => f.RoundId).ToList();

    [Test]
    public void ATank_TakesTheShellForTheTarget([Values] bool coarse)
    {
        var field = new ClashTestField(coarse).InWholeBeats();
        Assert.That(Fired(field, "tank-squad", 0), Is.All.EqualTo(Sabot), "at tanks, and the machine gun keeps quiet");

        // While there are enough of them: 15 fragmentation shells a tank last three beats.
        var open = Fired(field, "rifle-section", 0);
        Assert.That(open.Count(r => r == Fragments), Is.GreaterThan(open.Count(r => r == Explosive)), "at people in the open");
        Assert.That(open, Does.Contain(MachineGun));
        var dugIn = Fired(field, "rifle-section", 2, 3);
        Assert.That(dugIn.Count(r => r == Explosive), Is.GreaterThan(dugIn.Count(r => r == Fragments)), "at people dug in, before it runs out");
        Assert.That(open.Concat(dugIn), Does.Not.Contain(Solid), "it has none");
    }

    [Test]
    public void EachKindOfRound_IsCounted_RunsOut_AndIsResupplied()
    {
        var field = new ClashTestField();
        var start = Range(field, 1, "rifle-section", 2);
        Assert.That(start.Sides[0].Groups[0].Ammo, Is.EquivalentTo(new Dictionary<string, int> { [Sabot] = 90, [Explosive] = 45, [Fragments] = 45, [MachineGun] = 3600, ["round-smoke-discharger"] = 3, [ClashRunner.Fuel] = 1500 }));

        // With high explosive only: when it is gone they have no shell left for people but the sabot.
        var few = start.Sides[0].Groups.Select(g => g with { Ammo = new Dictionary<string, int> { [Sabot] = 90, [Explosive] = 20, [MachineGun] = 0 } }).ToList();
        var alone = start with { Sides = new[] { start.Sides[0] with { Groups = few }, start.Sides[1] } };
        field.Rules.Beats = 12;
        var report = field.Runner.Run(alone);
        foreach (var g in report.Sides[0].End)
        {
            var shots = report.Events.OfType<GroupFired>().Where(f => f.GroupId == g.Id).ToList();
            Assert.That(shots.Select(f => f.RoundId).Distinct(), Is.EqualTo(new[] { Explosive, Sabot }), "the best first, then what is left");
            foreach (string round in new[] { Sabot, Explosive })
                Assert.That(g.Ammo[round], Is.EqualTo(few[0].Ammo[round] - shots.Where(f => f.RoundId == round).Sum(f => f.Rounds)));
            Assert.That(g.Ammo[Explosive], Is.Zero);
        }

        var truck = field.Force(1, new Vec2d(2600, 2000), true, 0).Single(g => g.GroupDesignId == "supply-column") with { PositionM = few[1].PositionM + new Vec2d(-50, 0) };
        var supplied = field.Runner.Run(alone with { Sides = new[] { alone.Sides[0] with { Groups = few.Append(truck).ToList() }, alone.Sides[1] } });
        var given = supplied.Events.OfType<GroupResupplied>().Select(e => e.RoundId).Distinct().ToList();
        Assert.That(given, Is.SupersetOf(new[] { Explosive, Fragments, MachineGun }));
        Assert.That(supplied.Sides[0].End.Single(g => g.Id == truck.Id).Ammo[ClashRunner.Supplies], Is.LessThan(truck.Ammo[ClashRunner.Supplies]));
    }

    [Test]
    public void AgainstInfantry_ShellsDoFarMoreThanSolidShot_WhichADesignCanStillHave()
    {
        (double Out, double Suppression) Fight(double dugIn, bool solid)
        {
            var field = new ClashTestField();
            if (solid)
                field.Data.GroundDesigns["tank"] = GroundDesigner.Draft(new GroundDesignSpec("Tank", "", field.Data.GroundDesigns["tank"].Components.Where(c => c != "coaxial-machine-gun" && c != "machine-gun-belts")
                    .Select(c => c.StartsWith("shell-rack-75mm") ? "shell-rack-75mm" : c == "tank-gun-75mm" ? "gun-75mm" : c).ToList(), 1) { CustomHull = field.Data.GroundDesigns["tank"].CustomHull!.Asked }, field.Data, "tank", 1);
            var ends = Enumerable.Range(1, 100).Select(seed => field.Runner.Run(Range(field, seed, "rifle-section", dugIn))).ToList();
            Assert.That(ends[0].Events.OfType<GroupFired>().Any(f => f.RoundId == Solid), Is.EqualTo(solid));
            return (ends.Average(r => ClashTestField.Out(r.Sides[1])), ends.Average(r => r.Sides[1].End.Average(g => g.Suppression)));
        }
        foreach (double dugIn in new[] { 0.0, 2 })
        {
            var (solid, shells) = (Fight(dugIn, true), Fight(dugIn, false));
            TestContext.Out.WriteLine(FormattableString.Invariant($"9 tanks on 4 sections for half an hour, dug in {dugIn}: solid shot {solid.Out:0.00} out, suppression {solid.Suppression:0}; shells and machine gun {shells.Out:0.00} out, suppression {shells.Suppression:0}"));
            // With a gunner's sight solid shot hits people more often too: it was 5 times without.
            Assert.That(shells.Out, Is.GreaterThan(2 * solid.Out));
        }
    }
}
