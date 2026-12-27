using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The unit designer's 3D view: what it shows is what the damage engine shoots at.</summary>
public partial class ArmyTests
{
    static readonly string[] _guardedSoldier = { "chest-plates", "uniform", "rifle", "rifle-magazines" };

    static GroundDesignPreview Preview(World world, string species, IEnumerable<string> parts, out string problem)
        => world.Game.GroundCombat.Preview(world.Game.GroundCombat.Draft(new GroundDesignSpec("", species, parts.ToList(), 1)), out problem)!;

    [Test]
    public void ThePreview_IsTheVeryModelThatATestShotGoesInto_AndTheShotIsOneOfTheTables()
    {
        BattleTests.FullField();
        var world = new World(_start);
        var service = world.Game.GroundCombat;
        var designs = world.Game.StartingGameData.GroundDesigns;
        foreach (var (shooter, spec) in new[] { ("rifle-soldier", new GroundDesignSpec("", "species-human", _guardedSoldier, 1)), ("anti-tank-gun", new GroundDesignSpec("", "", _heavyTank, 1)) })
        {
            var design = service.Draft(spec);
            var preview = service.Preview(design, out string problem)!;
            Assert.That((problem, preview.Exact, preview.Missing), Is.EqualTo(("", true, "")));
            Assert.That(preview.Plates, Has.Count.EqualTo(preview.Model.Plates.Count));
            Assert.That(preview.Model.Modules.Select(m => m.SlotId), Is.EquivalentTo(preview.Target.Roles.Keys), "the weapon in his hands and the barrel are not in the model");
            Assert.That(preview.Gear, Is.Not.Empty);
            var round = service.RoundsOf(designs[shooter])[0];
            foreach (var aspect in Enum.GetValues<GroundAspect>())
            {
                var row = service.TestTable(round, design).Row(aspect, GroundExposure.Open, 1, service.Rules);
                // The first that did harm, and one that is fired after the early stop.
                foreach (int number in new[] { row.Results.IndexOfAny("123456789:;<=>?@ABCDEFGHIJKLMNO".ToCharArray()), row.Shots - 1 }.Where(n => n >= 0))
                {
                    var shot = service.TestShot(round, design, aspect, number, out problem)!;
                    Assert.That(problem, Is.Empty);
                    Assert.That((shot.Number, shot.Shot.Effect, shot.Results.Count), Is.EqualTo((number, shot.Results[number], row.Shots)), $"{shooter} {aspect} {number}");
                    Assert.That(DuelRow.ResultOf(shot.Shot.Effect), Is.EqualTo(row.Results[number]));
                    var hit = shot.Shot.Result.Replay!.Model!;
                    Assert.That(hit.Vertices, Is.EqualTo(preview.Model.Vertices));
                    Assert.That(hit.Plates.Select(p => p with { Hits = 0 }), Is.EqualTo(preview.Model.Plates));
                    Assert.That(GroundDesignViewer.Report(shot), Does.StartWith($"Shot {number + 1} of {row.Shots}, ").And.Contain(shot.Words));
                }
            }
        }
    }

    [Test]
    public void ThePreview_FollowsTheDesign_AndTellsWhatEachPlateIs()
    {
        BattleTests.FullField();
        var world = new World(_start);
        Dictionary<string, GroundPlateInfo> Plates(params string[] worn)
        {
            var preview = Preview(world, "species-human", worn.Concat(new[] { "uniform", "rifle", "rifle-magazines" }), out string problem);
            Assert.That(problem, Is.Empty);
            // The outermost of each place, the best of them: its corners can have a layer less.
            return preview.Plates.Where((_, i) => preview.Model.Plates[i] is { Layer: 0, Bulkhead: false }).GroupBy(p => p.Place).ToDictionary(g => g.Key, g => g.MaxBy(p => p.SteelMm)!);
        }
        var plain = Plates();
        var chest = Plates("chest-plates");
        var limbs = Plates("limb-plates", "heavy-helmet");
        TestContext.Out.WriteLine(string.Join("\n", limbs.Values.Select(p => $"{p.Place}: {string.Join(", ", p.Layers)} = {p.SteelMm:0.0} mm")));
        Assert.That(plain.Keys, Is.SupersetOf(new[] { "Head", "Torso, front", "Torso, back", "Arms, side", "Legs, front", "Legs, back", "Legs, side" }));
        Assert.That(chest["Torso, front"].Layers[0], Is.EqualTo("6 mm hard steel"));
        Assert.That(chest["Torso, front"].SteelMm, Is.GreaterThan(plain["Torso, front"].SteelMm + 5));
        Assert.That(chest["Legs, front"].SteelMm, Is.EqualTo(plain["Legs, front"].SteelMm).Within(1e-6));
        Assert.That(chest["Head"].SteelMm, Is.EqualTo(plain["Head"].SteelMm).Within(1e-6));
        Assert.That(limbs["Head"].Layers.Take(2), Is.EqualTo(new[] { "5 mm hard steel", "9 mm aramid" }));
        Assert.That(limbs["Legs, front"].SteelMm, Is.GreaterThan(plain["Legs, front"].SteelMm + 4));
        Assert.That(limbs["Torso, front"].SteelMm, Is.EqualTo(plain["Torso, front"].SteelMm).Within(1e-6));
    }

    [Test]
    public void ThePreview_ShowsASoldierWhoseHeavyGearStacksDownPastHisFeet()
    {
        var world = new World(_start);
        // Supplies add up: four 20 kg supply packs stack down the back until the lowest is below the hull's lowest station.
        var packs = Enumerable.Repeat("supply-pack", 4);
        GroundDesignPreview? preview = null;
        Assert.DoesNotThrow(() => preview = Preview(world, "species-human", _guardedSoldier.Concat(packs), out _));
        Assert.That(preview!.Gear.Count(g => g.SlotId.StartsWith("gear.equipment.")), Is.EqualTo(4));
        // And with the supplies taken off again.
        Assert.DoesNotThrow(() => Preview(world, "species-human", _guardedSoldier, out _));
    }

    [Test]
    public void ThePreview_ShowsWhatThereIs_OfAnUnfinishedDesign()
    {
        var world = new World(_start);
        // No chassis: nothing to see, and it says why.
        Assert.That(Preview(world, "", new[] { "tank-engine" }, out string problem), Is.Null);
        Assert.That(problem, Does.Contain("one hull"));
        // A bare chassis, and one with more engines than it has room for.
        Assert.That(Preview(world, "", new[] { "heavy-tank-hull" }, out problem).Model.Plates, Is.Not.Empty);
        Assert.That(problem, Is.Empty);
        var full = Preview(world, "", _heavyTank.Concat(Enumerable.Repeat("tank-engine", 12)), out problem);
        Assert.That(full.Missing, Is.EqualTo(problem).And.Contain("does not fit"));
        Assert.That(full.Target.Roles.Keys.Count(k => k.Contains("crewman")), Is.EqualTo(4), "all that has room is there");
        // Nothing on at all.
        Assert.That(Preview(world, "species-human", Array.Empty<string>(), out problem).Gear, Is.Empty);
        // An engine that fights on a flat plan has no model of its own: just the shape.
        world.Game.Settings.DamageEngineId = Pulsar4X.Damage.SimpleDamageEngine.EngineId;
        var coarse = Preview(world, "", _heavyTank, out problem);
        Assert.That((coarse.Exact, coarse.Plates.All(p => p.Layers.Count == 0)), Is.EqualTo((false, true)));
        Assert.That(coarse.Model.Plates, Is.Not.Empty);
    }
}
