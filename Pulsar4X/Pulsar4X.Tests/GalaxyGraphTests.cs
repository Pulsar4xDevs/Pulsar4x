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

    static GalaxyGraphSettings Settings(int stars = 500, double extra = 1.0, int min = 3, int max = 8)
        => new() { StarCount = stars, ExtraLinksPerStar = extra, MinStartSeparationJumps = min, MaxStartSeparationJumps = max };

    static readonly AnchorRequest[] Anchors =
    {
        new("Sol", IsStartingSystem: true, Links: 2),
        new("Alpha Centauri"),
        new("start:Vega", IsStartingSystem: true, Links: 3),
        new("start:Tau Ceti", IsStartingSystem: true, Links: 2),
        new("blueprint:Barnard", Links: 1),
    };

    static List<string> Describe(GalaxyGraph g)
    {
        var lines = new List<string>();
        for (int i = 0; i < g.StarCount; i++)
            lines.Add($"{i} seed={g.SystemSeed(i)} parent={g.Parent(i)} links={string.Join(",", g.LinksOf(i))}");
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
            var g = new GalaxyGraph(seed, Settings(extra: 2.5), Anchors);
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
    public void TreeLinks_AreAlwaysPresent_AndAZeroDensityGalaxyIsExactlyTheTree()
    {
        var tree = new GalaxyGraph(7, Settings(extra: 0));
        int degreeSum = 0;
        for (int i = 0; i < tree.StarCount; i++)
        {
            degreeSum += tree.LinksOf(i).Count;
            if (i > 0)
            {
                Assert.That(tree.Parent(i), Is.InRange(0, i - 1));
                Assert.That(tree.LinksOf(i), Does.Contain(tree.Parent(i)));
            }
        }
        Assert.That(degreeSum / 2, Is.EqualTo(tree.StarCount - 1), "a pure tree has N-1 links");
    }

    [Test]
    public void LinkDensity_GivesRoughlyTheRequestedExtraLinksPerStar()
    {
        foreach (double extra in new[] { 0.5, 1.0, 3.0 })
        {
            var g = new GalaxyGraph(99, Settings(stars: 2000, extra: extra));
            double degreeSum = Enumerable.Range(0, g.StarCount).Sum(i => g.LinksOf(i).Count);
            double treeDegree = 2.0 * (g.StarCount - 1) / g.StarCount;
            double measuredExtra = degreeSum / g.StarCount - treeDegree;
            Assert.That(measuredExtra, Is.EqualTo(extra).Within(0.15 + extra * 0.1), $"extra {extra}");
        }
    }

    [Test]
    public void EveryStarAndAnchor_IsReachable()
    {
        foreach (int seed in Seeds)
            foreach (double extra in new[] { 0.0, 1.0 })
            {
                var g = new GalaxyGraph(seed, Settings(extra: extra), Anchors);
                var seen = new HashSet<int> { 0 };
                var queue = new Queue<int>();
                queue.Enqueue(0);
                while (queue.Count > 0)
                    foreach (int n in g.LinksOf(queue.Dequeue()))
                        if (seen.Add(n)) queue.Enqueue(n);
                Assert.That(seen.Count, Is.EqualTo(g.StarCount + g.Anchors.Count), $"seed {seed} extra {extra}");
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

    [TestCase(3, 8)]
    [TestCase(5, 6)] // tight band: forces rehashing
    public void StartingSystems_RespectTheJumpBand(int min, int max)
    {
        var starts = Enumerable.Range(0, 6).Select(i => new AnchorRequest($"start:{i}", true, 2)).ToList();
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

    [Test]
    public void LargestGalaxy_IsFastEnough()
    {
        var settings = Settings(stars: GalaxyGraphSettings.MaxStarCount, extra: 2.0);
        var starts = Enumerable.Range(0, 8).Select(i => new AnchorRequest($"start:{i}", true, 3)).Append(new AnchorRequest("Sol")).ToList();

        var sw = Stopwatch.StartNew();
        var g = new GalaxyGraph(2026, settings, starts);
        double buildMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        for (int i = 0; i < 200; i++) g.LinksOf((int)(SeedTree.Mix((ulong)i) % (ulong)g.StarCount));
        double perStarMs = sw.Elapsed.TotalMilliseconds / 200;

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
        double wholeGalaxyMs = sw.Elapsed.TotalMilliseconds;

        TestContext.Progress.WriteLine(
            $"GalaxyGraph N={g.StarCount}: construct+place {starts.Count} anchors {buildMs:F0} ms (attempts {string.Join(",", g.Anchors.Select(a => a.Attempt))}), " +
            $"LinksOf uncached {perStarMs:F3} ms/star, every star's links {wholeGalaxyMs:F0} ms, visited {visited}");

        Assert.That(visited, Is.EqualTo(g.StarCount + g.Anchors.Count));
        Assert.That(perStarMs, Is.LessThan(20), "one star's links should be well under a frame");
        Assert.That(buildMs, Is.LessThan(10_000));
    }
}
