using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.DoomAsteroid.PlanetImpact;

namespace Pulsar4X.Tests;

/// <summary>
/// The adaptive block layer under the whole-planet impact: splits and merges keep every mass and energy unit, the
/// undisturbed planet stays still, and a short coarse impact is exact and deterministic. The full run is
/// <see cref="PlanetImpactRun"/>. See docs/plans/planet-impact-adaptive-blocks.md.
/// </summary>
[TestFixture]
public class PlanetImpactTests
{
    static readonly PlanetImpactConfig Coarse = new() { MaxLevel = 6, ReportEvery = 1000 };

    [Test]
    public void ShareOut_HandsOutEveryUnit_WithinTheCaps()
    {
        var parts = new long[4];
        BlockGrid.ShareOut(1_000_003, new long[] { 3, 1, 1, 1 }, parts, default);
        Assert.That(parts.Sum(), Is.EqualTo(1_000_003));
        Assert.That(parts[0], Is.EqualTo(500_002), "the floor share and the unit left over go to the largest weight");

        BlockGrid.ShareOut(10, new long[] { 1, 1, 1, 1 }, parts, new long[] { 1, 2, 3, 4 });
        Assert.That(parts.Sum(), Is.EqualTo(10));
        Assert.That(parts, Is.EqualTo(new long[] { 1, 2, 3, 4 }));
    }

    [Test]
    public void SplitThenMerge_GivesBackTheSameUnits()
    {
        var grid = new BlockGrid(PlanetModel.Earth(), 400_000, 17, 34, 8);
        var root = grid.Leaf(0, 0, 32)!; // on the axis, holding the surface at the pole
        root.Mass[PlanetModel.Impactor] += 12_345;
        root.Tag[Block.Melted * Block.S + PlanetModel.Crust] = root.Mass[PlanetModel.Crust] / 3;
        root.Energy = 987_654_321;
        root.Settled = 55_555;
        root.MomZ = -4.2e18;
        long[] mass = (long[])root.Mass.Clone(), refs = (long[])root.Ref.Clone(), tags = (long[])root.Tag.Clone();

        Assert.That(grid.Split(root), Is.True);
        var kids = grid.Children(0, 0, 32)!;
        for (int s = 0; s < Block.S; s++)
        {
            Assert.That(kids.Sum(k => k.Mass[s]), Is.EqualTo(mass[s]));
            Assert.That(kids.Sum(k => k.Ref[s]), Is.EqualTo(refs[s]));
        }
        Assert.That(kids.Sum(k => k.Energy), Is.EqualTo(987_654_321));
        Assert.That(kids.Sum(k => k.Settled), Is.EqualTo(55_555));
        Assert.That(kids.All(k => Enumerable.Range(0, Block.S).All(s => k.Tag[Block.Melted * Block.S + s] <= k.Mass[s])), Is.True);

        var back = grid.Merge(kids);
        Assert.That(back.Mass, Is.EqualTo(mass));
        Assert.That(back.Ref, Is.EqualTo(refs));
        Assert.That(back.Tag, Is.EqualTo(tags));
        Assert.That(back.Energy, Is.EqualTo(987_654_321));
        Assert.That(back.Settled, Is.EqualTo(55_555));
        Assert.That(back.MomZ, Is.EqualTo(-4.2e18).Within(1e6));
    }

    [Test]
    public void SplittingTheUndisturbedPlanet_LeavesItAtRest_AndBalanced()
    {
        var grid = new BlockGrid(PlanetModel.Earth(), 400_000, 17, 34, 7);
        long before = grid.Leaves.Sum(b => b.TotalMass);
        for (int pass = 0; pass < 7; pass++)
            foreach (var b in grid.Leaves.ToList())
                if (b.R1 < 50_000 && Math.Abs(b.Z2 - 6.371e6) < 200_000) grid.Split(b);

        Assert.That(grid.Count, Is.GreaterThan(17 * 34 + 50));
        Assert.That(grid.Leaves.Sum(b => b.TotalMass), Is.EqualTo(before));
        Assert.That(grid.Leaves.All(b => b.AtReference()), Is.True, "a split of an undisturbed block gives undisturbed children");
        foreach (var b in grid.Leaves)
        foreach (var (di, dj) in BlockGrid.Directions)
            for (int up = 2; up <= b.Level; up++)
                Assert.That(grid.Leaf(b.Level - up, (b.I + di) >> up, (b.J + dj) >> up), Is.Null, $"{b} touches a leaf {up} levels coarser");
    }

    [Test]
    public void ThePlanetAlone_DoesNotMove()
    {
        var sim = PlanetImpactSim.AtRest(Coarse with { MaxSteps = 20 });
        Assert.That(sim.Run(), Is.EqualTo("resolved"));
        Assert.That(sim.Grid.Leaves.All(b => b.AtReference()), Is.True);
    }

    [Test]
    public void ACoarseImpact_KeepsEveryUnit_AndIsDeterministic()
    {
        var config = Coarse with { MaxSteps = 150, Threads = 4 };
        var a = new PlanetImpactSim(config);
        a.Run();
        var b = new PlanetImpactSim(config with { Threads = 1 });
        b.Run();

        TestContext.Out.WriteLine($"t {a.TimeS:F1} s, {a.Steps} steps, leaves {a.Grid.Count} (peak {a.PeakLeaves}), splits {a.Splits}, merges {a.Merges}, " +
                                  $"ejected {a.EjectedMass} units, crater {a.Crater(60_000)}");
        Assert.That(a.TotalMassNow(), Is.EqualTo(a.MassIn), "mass ledger");
        Assert.That(a.TotalEnergyNow(), Is.EqualTo(a.EnergyIn), "energy ledger");
        Assert.That(a.Splits, Is.GreaterThan(0));
        Assert.That(b.StateHash(), Is.EqualTo(a.StateHash()), "same state on 1 and 4 threads");
    }
    /// <summary>The at-rest planet with 1.5 km blocks under the impact point, and every solid unit taken out of the blocks within
    /// 4 km of the axis and 3.2 km under the sea floor (those that fit wholly inside). Returns the solid volume taken, and the
    /// radius of the emptied blocks.</summary>
    static double DigAHole(out PlanetImpactSim sim, out double holeRadiusM)
    {
        sim = PlanetImpactSim.AtRest(Coarse with { MaxLevel = 8 });
        double rs = sim.Planet.RadiusM, seabed = rs - 4000;
        bool any = true;
        while (any)
        {
            any = false;
            foreach (var b in sim.Grid.Leaves.ToList())
                if (b.Level < 8 && b.R1 < 12_000 && b.Z1 < rs + 2000 && b.Z2 > seabed - 12_000 && sim.Grid.Leaf(b.Level, b.I, b.J) != null)
                    any |= sim.Grid.Split(b);
        }
        double removed = 0;
        holeRadiusM = 0;
        foreach (var b in sim.Grid.Leaves.Where(b => b.R2 <= 4000 && b.Z2 <= seabed && b.Z1 >= seabed - 3200))
            for (int s = 0; s < Block.S; s++)
            {
                if (s == PlanetModel.Water) continue;
                holeRadiusM = Math.Max(holeRadiusM, b.R2);
                removed += b.Mass[s] * BlockGrid.MassUnitKg / PlanetModel.Materials[s].Rho0;
                b.Mass[s] = 0;
            }
        return removed;
    }

    [Test]
    public void TheCraterMeasure_ReadsZero_OnTheUndisturbedPlanet()
    {
        var sim = PlanetImpactSim.AtRest(Coarse);
        var crater = sim.Crater();
        Assert.That(crater.DepthM, Is.LessThan(0.01));
        Assert.That(crater.VolumeM3, Is.LessThan(1e3));
    }

    [Test]
    public void TheCraterMeasure_FindsADugHole_AndIgnoresMassMovedWithinTheColumn()
    {
        double removed = DigAHole(out var sim, out double holeRadius);
        var crater = sim.Crater();
        TestContext.Out.WriteLine($"removed {removed / 1e9:F2} km3, measured {crater}");
        Assert.That(removed, Is.GreaterThan(1e10));
        Assert.That(crater.VolumeM3, Is.EqualTo(removed).Within(2).Percent);
        Assert.That(crater.DepthM, Is.EqualTo(removed / (Math.PI * holeRadius * holeRadius)).Within(10).Percent);
        Assert.That(crater.RadiusM, Is.EqualTo(holeRadius).Within(1563), "within one 1.56 km block of the hole's edge");

        // Rock moved up or down inside the same column (compaction, a slump to the floor) is not excavation: the reading holds.
        double seabed = sim.Planet.RadiusM - 4000;
        var low = sim.Grid.Leaves.First(b => b.R2 <= 1600 && b.Zc < seabed - 4000 && b.Zc > seabed - 6000);
        var high = sim.Grid.LeafAt(low.Rc, seabed - 800)!;
        long moved = low.Mass[PlanetModel.Crust] / 2;
        low.Mass[PlanetModel.Crust] -= moved;
        high.Mass[PlanetModel.Crust] += moved;
        var after = sim.Crater();
        Assert.That(after.VolumeM3, Is.EqualTo(crater.VolumeM3).Within(1).Percent);
        Assert.That(after.RadiusM, Is.EqualTo(crater.RadiusM));
    }
}
