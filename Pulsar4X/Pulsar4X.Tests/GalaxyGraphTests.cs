using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

/// <summary>
/// The lazy galaxy graph: the same seed gives the same graph whatever order stars are asked about, links are two-way,
/// every star is reachable, and anchored systems land deterministically inside the starting-system jump band.
/// </summary>
[TestFixture]
public class GalaxyGraphTests
{
    static readonly int[] Seeds = { 1, 2, 12345, 987654321 };

    static GalaxyGraphSettings Settings(int stars = 500, int minLinks = 1, int maxLinks = 6, double avgLinks = 2.5, int min = 3, int max = 8)
        => new()
        {
            StarCount = stars, MinLinks = minLinks, MaxLinks = maxLinks, AverageLinks = avgLinks,
            MinStartSeparationJumps = min, MaxStartSeparationJumps = max,
        };

    static readonly AnchorRequest[] Anchors =
    {
        new("system-sol", IsStartingSystem: true, Links: 2),
        new("Alpha Centauri"),
        new("start:Vega", IsStartingSystem: true, Links: 3),
        new("start:Tau Ceti", IsStartingSystem: true, Links: 2),
        new("blueprint:Barnard", Links: 1),
    };

    static List<string> Describe(GalaxyGraph g)
    {
        var lines = new List<string>();
        for (int i = 0; i < g.StarCount; i++)
            lines.Add($"{i} seed={g.SystemSeed(i)} parent={g.Parent(i)} target={g.TargetLinks(i)} links={string.Join(",", g.LinksOf(i))}");
        foreach (var a in g.Anchors)
            lines.Add($"{a.Name} id={a.Id} start={a.IsStartingSystem} attempt={a.Attempt} attach={string.Join(",", a.AttachStars)}");
        return lines;
    }

    [Test]
    public void SeedTree_PreHashedDomainOverload_MatchesStringForm()
    {
        ulong root = SeedTree.Root(42);
        foreach (long key in new long[] { 0, 1, -1, 123456789, long.MaxValue })
            Assert.That(SeedTree.Derive(root, SeedTree.Hash("link"), key), Is.EqualTo(SeedTree.Derive(root, "link", key)));
    }

    [Test]
    public void SameSeed_GivesTheSameGraph()
    {
        foreach (int seed in Seeds)
        {
            var a = Describe(new GalaxyGraph(seed, Settings(), Anchors));
            var b = Describe(new GalaxyGraph(seed, Settings(), Anchors));
            Assert.That(b, Is.EqualTo(a), $"seed {seed}");
        }
    }

    [Test]
    public void DifferentSeed_GivesADifferentGraph()
    {
        var a = Describe(new GalaxyGraph(1, Settings(), Anchors));
        var b = Describe(new GalaxyGraph(2, Settings(), Anchors));
        int differing = a.Zip(b).Count(p => p.First != p.Second);
        Assert.That(differing, Is.GreaterThan(a.Count / 2));
    }

    [Test]
    public void QueryOrder_DoesNotChangeLinks()
    {
        // Scanning A then B must give what B then A gives, and what a fresh graph asked in any other order gives.
        var forward = new GalaxyGraph(12345, Settings());
        var backward = new GalaxyGraph(12345, Settings());
        var shuffled = new GalaxyGraph(12345, Settings());

        var ab = (A: forward.LinksOf(17).ToList(), B: forward.LinksOf(300).ToList());
        var bb = backward.LinksOf(300).ToList();
        var ba = backward.LinksOf(17).ToList();
        Assert.That(ba, Is.EqualTo(ab.A));
        Assert.That(bb, Is.EqualTo(ab.B));

        var order = Enumerable.Range(0, 500).OrderBy(i => SeedTree.Mix((ulong)i)).ToList();
        var fromShuffled = new Dictionary<int, List<int>>();
        foreach (int i in order) fromShuffled[i] = shuffled.LinksOf(i).ToList();
        for (int i = 499; i >= 0; i--)
            Assert.That(backward.LinksOf(i), Is.EqualTo(forward.LinksOf(i)).And.EqualTo(fromShuffled[i]), $"star {i}");
    }

    [Test]
    public void Links_AreSymmetric_AndCountEachPairOnce()
    {
        foreach (int seed in Seeds)
        {
            var g = new GalaxyGraph(seed, Settings(maxLinks: 8, avgLinks: 4), Anchors);
            var ids = Enumerable.Range(0, g.StarCount).Concat(g.Anchors.Select(a => a.Id));
            foreach (int a in ids)
            {
                var links = g.LinksOf(a);
                Assert.That(links, Is.Unique, $"seed {seed} star {a}");
                Assert.That(links, Does.Not.Contain(a));
                foreach (int b in links)
                    Assert.That(g.LinksOf(b), Does.Contain(a), $"seed {seed}: {a}->{b} but not back");
            }
        }
    }

    [Test]
    public void TreeLinks_AreAlwaysPresent_AndOneLinkEachIsExactlyTheTree()
    {
        var tree = new GalaxyGraph(7, Settings(minLinks: 1, maxLinks: 1, avgLinks: 1));
        int degreeSum = 0;
        for (int i = 0; i < tree.StarCount; i++)
        {
            degreeSum += tree.LinksOf(i).Count;
            if (i != tree.TreeRoot)
                Assert.That(tree.LinksOf(i), Does.Contain(tree.Parent(i)));
            // Every parent chain ends at the tree root.
            int s = i, steps = 0;
            while (s != tree.TreeRoot && steps++ <= tree.StarCount) s = tree.Parent(s);
            Assert.That(s, Is.EqualTo(tree.TreeRoot), $"star {i}");
        }
        Assert.That(tree.Parent(tree.TreeRoot), Is.EqualTo(-1));
        Assert.That(degreeSum / 2, Is.EqualTo(tree.StarCount - 1), "a pure tree has N-1 links");
    }

    [TestCase(1, 6, 2.5)]
    [TestCase(2, 5, 3.0)]
    [TestCase(3, 3, 3.0)]
    public void EveryStar_HasAtLeastMinLinks_AndAtLeastItsOwnTarget(int minLinks, int maxLinks, double avg)
    {
        foreach (int seed in Seeds)
        {
            var g = new GalaxyGraph(seed, Settings(stars: 1000, minLinks: minLinks, maxLinks: maxLinks, avgLinks: avg));
            for (int i = 0; i < g.StarCount; i++)
            {
                Assert.That(g.TargetLinks(i), Is.InRange(minLinks, maxLinks));
                Assert.That(g.LinksOf(i).Count, Is.GreaterThanOrEqualTo(g.TargetLinks(i)), $"seed {seed} star {i}");
            }
        }
    }

    [Test]
    public void Defaults_KeepToMaxLinks_HitTheAverage_AndLeaveSomeDeadEnds()
    {
        var defaults = new GalaxyGraphSettings { StarCount = 1000 };
        foreach (int seed in Seeds)
        {
            var g = new GalaxyGraph(seed, defaults);
            var degrees = Enumerable.Range(0, g.StarCount).Select(i => g.LinksOf(i).Count).ToList();
            double meanTarget = Enumerable.Range(0, g.StarCount).Average(g.TargetLinks);
            Assert.That(meanTarget, Is.EqualTo(defaults.AverageLinks).Within(0.15), $"seed {seed} mean target");
            Assert.That(degrees.Average(), Is.EqualTo(defaults.AverageLinks).Within(0.5), $"seed {seed} mean degree");
            Assert.That(degrees.Max(), Is.LessThanOrEqualTo(defaults.MaxLinks), $"seed {seed} max degree");
            double deadEnds = degrees.Count(d => d == 1) / (double)g.StarCount;
            Assert.That(deadEnds, Is.InRange(0.01, 0.25), $"seed {seed} dead-end share");
        }
    }

    [Test]
    public void TreeOrder_IsShuffled_SoLowIdsAreNotHubs()
    {
        var roots = new HashSet<int>();
        double star0 = 0, everyone = 0;
        foreach (int seed in Enumerable.Range(1, 20))
        {
            var g = new GalaxyGraph(seed, Settings());
            roots.Add(g.TreeRoot);
            star0 += g.LinksOf(0).Count;
            everyone += Enumerable.Range(0, g.StarCount).Average(i => g.LinksOf(i).Count);
            // Parents point anywhere, not only at lower ids.
            int higherParents = Enumerable.Range(0, g.StarCount).Count(i => g.Parent(i) > i);
            Assert.That(higherParents, Is.GreaterThan(g.StarCount / 4), $"seed {seed}");
        }
        Assert.That(roots.Count, Is.GreaterThan(15), "the tree root should move with the seed");
        Assert.That(star0 / 20, Is.LessThan(everyone / 20 + 1.0), "star 0 should not be a hub");
    }

    [Test]
    public void DegreeStats_AtTheLargestSize()
    {
        var defaults = new GalaxyGraphSettings { StarCount = GalaxyGraphSettings.MaxStarCount };
        foreach (int seed in new[] { 1, 12345678 })
        {
            var g = new GalaxyGraph(seed, defaults);
            var degrees = Enumerable.Range(0, g.StarCount).Select(i => g.LinksOf(i).Count).ToList();
            var histogram = degrees.GroupBy(d => d).OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Count()}");
            int overTarget = Enumerable.Range(0, g.StarCount).Count(i => degrees[i] > g.TargetLinks(i));
            TestContext.Progress.WriteLine(FormattableString.Invariant(
                $"GalaxyGraph seed {seed} N={g.StarCount} ({defaults}): degree histogram {string.Join(" ", histogram)}; mean {degrees.Average():F2}, max {degrees.Max()}, dead ends {degrees.Count(d => d == 1)} ({100.0 * degrees.Count(d => d == 1) / g.StarCount:F1}%), above own target {overTarget}, above MaxLinks {degrees.Count(d => d > defaults.MaxLinks)}"));
            Assert.That(degrees.Min(), Is.GreaterThanOrEqualTo(defaults.MinLinks));
        }
    }

    [Test]
    public void EveryStarAndAnchor_IsReachable()
    {
        foreach (int seed in Seeds)
            foreach (double avg in new[] { 1.0, 2.5 })
            {
                var g = new GalaxyGraph(seed, Settings(maxLinks: avg == 1.0 ? 1 : 6, avgLinks: avg), Anchors);
                var seen = new HashSet<int> { 0 };
                var queue = new Queue<int>();
                queue.Enqueue(0);
                while (queue.Count > 0)
                    foreach (int n in g.LinksOf(queue.Dequeue()))
                        if (seen.Add(n)) queue.Enqueue(n);
                Assert.That(seen.Count, Is.EqualTo(g.StarCount + g.Anchors.Count), $"seed {seed} avg {avg}");
            }
    }

    [Test]
    public void AnchoredPlacement_IsDeterministic_AndIndependentOfRequestOrder()
    {
        foreach (int seed in Seeds)
        {
            var a = new GalaxyGraph(seed, Settings(), Anchors);
            var b = new GalaxyGraph(seed, Settings(), Anchors.Reverse());
            Assert.That(Describe(b), Is.EqualTo(Describe(a)), $"seed {seed}");
            Assert.That(a.Anchors.Select(x => x.Id), Has.All.LessThan(0));
            foreach (var anchor in a.Anchors)
            {
                var request = Anchors.Single(r => r.Name == anchor.Name);
                Assert.That(anchor.AttachStars.Count, Is.LessThanOrEqualTo(request.Links).And.GreaterThan(0));
                Assert.That(a.LinksOf(anchor.Id), Is.EqualTo(anchor.AttachStars));
            }
        }
    }

    [Test]
    public void AnchoredSystems_DoNotChangeProceduralLinks()
    {
        var plain = new GalaxyGraph(5, Settings());
        var anchored = new GalaxyGraph(5, Settings(), Anchors);
        for (int i = 0; i < plain.StarCount; i++)
            Assert.That(anchored.ProceduralLinksOf(i), Is.EqualTo(plain.LinksOf(i)), $"star {i}");
    }

    [TestCase(3, 8, 6)]
    [TestCase(5, 7, 4)] // tight band: forces rehashing
    public void StartingSystems_RespectTheJumpBand(int min, int max, int count)
    {
        var starts = Enumerable.Range(0, count).Select(i => new AnchorRequest($"start:{i}", true, 2)).ToList();
        int rehashed = 0;
        foreach (int seed in Seeds)
        {
            var g = new GalaxyGraph(seed, Settings(min: min, max: max), starts);
            var placed = g.Anchors.Where(a => a.IsStartingSystem).ToList();
            rehashed += placed.Count(a => a.Attempt > 0);
            for (int i = 0; i < placed.Count; i++)
                for (int j = i + 1; j < placed.Count; j++)
                {
                    int? jumps = g.JumpsBetween(placed[i].Id, placed[j].Id, max + 10);
                    Assert.That(jumps, Is.Not.Null.And.InRange(min, max), $"seed {seed}: {placed[i].Name}-{placed[j].Name}");
                }
        }
        if (min == 5) Assert.That(rehashed, Is.GreaterThan(0), "the tight band should have forced at least one rehash");
    }

    [Test]
    public void ImpossibleBand_ThrowsAClearError()
    {
        var starts = Enumerable.Range(0, 3).Select(i => new AnchorRequest($"start:{i}", true)).ToList();
        var settings = Settings(stars: 3, min: 50, max: 60);
        settings.MaxAnchorAttempts = 50;
        Assert.That(() => new GalaxyGraph(1, settings, starts), Throws.InvalidOperationException);
    }

    [Test]
    public void JumpPointSeeds_AreOnePerLink_AndIndependentOfQueryOrder()
    {
        var a = new GalaxyGraph(3, Settings(), Anchors);
        var b = new GalaxyGraph(3, Settings(), Anchors);
        var seedsA = new Dictionary<(int, int), ulong>();
        for (int i = 0; i < a.StarCount; i++)
            foreach (int o in a.LinksOf(i)) seedsA[(i, o)] = a.JumpPointSeed(i, o);
        for (int i = b.StarCount - 1; i >= 0; i--)
            foreach (int o in b.LinksOf(i)) Assert.That(b.JumpPointSeed(i, o), Is.EqualTo(seedsA[(i, o)]));
        Assert.That(seedsA.Values.Distinct().Count(), Is.EqualTo(seedsA.Count));
        Assert.That(() => a.JumpPointSeed(0, 0), Throws.ArgumentException);
    }

    [Test]
    public void CosmeticPosition_IsDeterministic_AndInsideTheDisc()
    {
        var a = new GalaxyGraph(8, Settings());
        var b = new GalaxyGraph(8, Settings());
        for (int i = 0; i < a.StarCount; i++)
        {
            var p = a.CosmeticPosition(i);
            Assert.That(b.CosmeticPosition(i), Is.EqualTo(p));
            Assert.That(p.X * p.X + p.Y * p.Y, Is.LessThanOrEqualTo(1.0));
        }
    }

    [TestCase(GalaxyGraphSettings.MaxStarCount, 200)]
    [TestCase(GalaxyGraphSettings.GeneratorStarLimit, 3000)] // sanity check well past the setting's cap
    public void LargestGalaxy_IsFastEnough(int stars, double budgetMs)
    {
        // Starting systems must all sit within the band of each other, which gets harder as the galaxy grows.
        var settings = new GalaxyGraphSettings { StarCount = stars, MaxStartSeparationJumps = stars > 1000 ? 16 : 8 };
        var starts = Enumerable.Range(0, 8).Select(i => new AnchorRequest($"start:{i}", true, 3)).Append(new AnchorRequest("system-sol", true, 2)).ToList();

        var sw = Stopwatch.StartNew();
        new GalaxyGraph(2026, settings, starts); // JIT warm-up
        sw.Restart();
        var g = new GalaxyGraph(2027, settings, starts);
        double buildMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        int visited = 0;
        var seen = new HashSet<int> { 0 };
        var queue = new Queue<int>(new[] { 0 });
        while (queue.Count > 0)
        {
            visited++;
            foreach (int n in g.LinksOf(queue.Dequeue()))
                if (seen.Add(n)) queue.Enqueue(n);
        }
        double walkMs = sw.Elapsed.TotalMilliseconds;

        TestContext.Progress.WriteLine(FormattableString.Invariant(
            $"GalaxyGraph N={g.StarCount}: whole graph + {starts.Count} starting systems {buildMs:F1} ms (attempts {string.Join(",", g.Anchors.Select(a => a.Attempt))}), walk every link {walkMs:F1} ms, visited {visited}"));

        Assert.That(visited, Is.EqualTo(g.StarCount + g.Anchors.Count));
        Assert.That(buildMs, Is.LessThan(budgetMs));
    }

    // ---- blueprint jump override (phase 3) ----

    [Test]
    public void DefaultStartBand_IsTwoToSix()
    {
        var d = new GalaxyGraphSettings();
        Assert.That((d.MinStartSeparationJumps, d.MaxStartSeparationJumps), Is.EqualTo((2, 6)));
    }

    static AnchorRequest[] WithAlpha(int jumps) =>
    [
        new("system-sol", IsStartingSystem: true, Links: 2),
        new("system-alpha-centauri", JumpsFrom: "system-sol", Jumps: jumps),
        new("start:Vega", IsStartingSystem: true, Links: 3),
        new("blueprint:Barnard"),
    ];

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(4)]
    public void BlueprintOverride_PlacesExactlyThatManyJumpsFromItsReference(int jumps)
    {
        foreach (int seed in new[] { 1, 2, 3, 7, 12345, 987654321 })
        {
            var g = new GalaxyGraph(seed, Settings(stars: 300, min: 2, max: 6), WithAlpha(jumps));
            var sol = g.Anchor("system-sol");
            var alpha = g.Anchor("system-alpha-centauri");
            Assert.That(g.JumpsBetween(sol.Id, alpha.Id, 20), Is.EqualTo(jumps), $"seed {seed}");
            Assert.That(g.LinksOf(alpha.Id), Has.Count.EqualTo(1), "an override gets one link");
            if (jumps == 1)
            {
                Assert.That(g.LinksOf(alpha.Id), Is.EqualTo(new[] { sol.Id }));
                Assert.That(g.LinksOf(sol.Id), Does.Contain(alpha.Id), "linked both ways");
            }
            foreach (int n in g.LinksOf(sol.Id)) Assert.That(g.LinksOf(n), Does.Contain(sol.Id), "symmetric");
        }
    }

    [Test]
    public void BlueprintOverride_IsOrderIndependent_AndLeavesTheRestAlone()
    {
        var a = new GalaxyGraph(42, Settings(), WithAlpha(1));
        var b = new GalaxyGraph(42, Settings(), WithAlpha(1).Reverse());
        Assert.That(Describe(b), Is.EqualTo(Describe(a)));
        // Procedural stars and the other anchors are where they would be without the override.
        var plain = new GalaxyGraph(42, Settings(), WithAlpha(1).Select(r => r with { JumpsFrom = null, Jumps = null }));
        Assert.That(a.Anchor("start:Vega").AttachStars, Is.EqualTo(plain.Anchor("start:Vega").AttachStars));
        Assert.That(a.Anchor("system-sol").AttachStars, Is.EqualTo(plain.Anchor("system-sol").AttachStars));
        for (int i = 0; i < a.StarCount; i++) Assert.That(a.TargetLinks(i), Is.EqualTo(plain.TargetLinks(i)));
    }

    [Test]
    public void BlueprintOverride_MissingReferenceOrLoop_Throws()
    {
        Assert.Throws<ArgumentException>(() => new GalaxyGraph(1, Settings(), new[] { new AnchorRequest("x", JumpsFrom: "nope", Jumps: 1) }));
        Assert.Throws<ArgumentException>(() => new GalaxyGraph(1, Settings(), new[]
        {
            new AnchorRequest("x", JumpsFrom: "y", Jumps: 1), new AnchorRequest("y", JumpsFrom: "x", Jumps: 1),
        }));
    }
}
