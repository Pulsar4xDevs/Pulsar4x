using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.GroundCombat;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Moving parts about in the designer never makes a hull block that cannot be built, such as a stub wing with no width.</summary>
[TestFixture]
public class GroundHullMovedPartsTests
{
    ModDataStore _data = null!;

    [SetUp]
    public void Basemod()
    {
        _data = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _data);
        RetiredRoster.AddTo(_data);
    }

    GroundDesignBlueprint Draft(GroundCustomHullSpec hull, IEnumerable<string> parts) => GroundDesigner.Draft(new GroundDesignSpec("Test", "", parts.ToList(), 1) { CustomHull = hull }, _data, "test", 1);

    List<string> FanGunship(int pairs) => _data.GroundDesigns["lift-gunship"].Components.Where(c => c != "lift-thruster" && c != "rocket-turbopump")
        .Concat(Enumerable.Repeat("fan-pods", 2 * pairs)).Append("turboshaft-engine").ToList();

    /// <summary>Every block has two levels or more, from the bottom up, each with a length and a width.</summary>
    static void IsBuildable(GroundDesignBlueprint design, string what)
    {
        Assert.That(design.CustomHull, Is.Not.Null, what);
        foreach (var block in design.CustomHull!.Hull.Hull!.Blocks)
        {
            Assert.That(block.Levels.Count, Is.GreaterThanOrEqualTo(2), $"{what}: {block.Name}");
            Assert.That(block.Levels.All(l => l.FrontM > l.RearM && l.HalfWidthM > 0), Is.True, $"{what}: {block.Name} has a length and a width");
            Assert.That(Enumerable.Range(1, block.Levels.Count - 1).All(i => block.Levels[i].ZM > block.Levels[i - 1].ZM), Is.True, $"{what}: {block.Name} goes up");
        }
        Assert.DoesNotThrow(() => GroundHullShape.Faces(design.CustomHull.Hull.Hull.Blocks), what);
    }

    [Test]
    public void ADuctedFanAircraft_KeepsItsHull_WhereverItsPartsAreMoved()
    {
        var skin = new GroundCustomHullSpec { Material = "steel", FrontMm = 1.2, SidesMm = 1.2, RearMm = 1.2, RoofMm = 1.2, BellyMm = 1.2 };
        foreach (var (name, parts) in new[] { ("two pairs", FanGunship(2)), ("four pairs", FanGunship(4)) })
        {
            var start = Draft(skin, parts);
            Assert.That(start.CustomHull!.Hull.Hull!.Blocks.Select(b => b.Name), Does.Contain("stub wing 2"), $"{name}: stub wings as laid out");
            var places = start.CustomHull.Spec.Places;
            int moves = 0;
            foreach (var p in places)
                foreach (double dx in new[] { -6.0, -3, -1, 0, 1, 3, 6 })
                foreach (double dy in new[] { -6.0, -4, -3, -2, -1.5, -1, -0.5, -0.2, 0, 0.2, 0.5, 1, 1.5, 2, 3, 4, 6 })
                foreach (double dz in new[] { -3.0, -1, 0, 1, 3 })
                {
                    moves++;
                    var moved = places.Select(q => q == p ? q with { XM = q.XM + dx, YM = q.YM + dy, ZM = q.ZM + dz } : q).ToList();
                    string what = $"{name}: {p.Component} {p.Number} by ({dx}, {dy}, {dz})";
                    GroundDesignBlueprint design = null!;
                    Assert.DoesNotThrow(() => design = Draft(skin with { Places = moved }, parts), what);
                    IsBuildable(design, what);
                }
            Assert.That(moves, Is.GreaterThan(5000));
        }
    }

    [Test]
    public void PartsOfAnyAircraft_MovedToExtremePlaces_KeepABuildableHull()
    {
        var sets = new Dictionary<string, List<string>>
        {
            ["attack-jet"] = _data.GroundDesigns["attack-jet"].Components.ToList(),
            ["attack-rotorcraft"] = _data.GroundDesigns["attack-rotorcraft"].Components.ToList(),
            ["ornithopter"] = _data.GroundDesigns["attack-rotorcraft"].Components.Where(c => c != "main-rotor").Concat(new[] { "ornithopter-wings", "ornithopter-wings" }).ToList(),
            ["fan gunship"] = FanGunship(2),
            ["tank"] = _data.GroundDesigns["tank"].Components.ToList(),
        };
        var random = new Random(11);
        foreach (var (name, parts) in sets)
        {
            var places = Draft(new GroundCustomHullSpec(), parts).CustomHull!.Spec.Places;
            for (int n = 0; n < 150; n++)
            {
                // One part, or a few, put anywhere within reach, even far outside the hull.
                var moved = places.Select(q => n % 3 == 0 || random.Next(places.Count) == 0
                    ? q with { XM = Math.Round(random.NextDouble() * 30 - 15, 3), YM = Math.Round(random.NextDouble() * 30 - 15, 3), ZM = Math.Round(random.NextDouble() * 12 - 6, 3) }
                    : q).ToList();
                var spec = new GroundCustomHullSpec { Places = moved, FrontSlopeDeg = random.Next(0, 66), ClearanceM = random.Next(0, 5) * 0.05 };
                string what = $"{name} {n}";
                GroundDesignBlueprint design = null!;
                Assert.DoesNotThrow(() => design = Draft(spec, parts), what);
                IsBuildable(design, what);
            }
        }
    }
}
