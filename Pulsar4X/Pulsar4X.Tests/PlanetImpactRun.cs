using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.DoomAsteroid.PlanetImpact;

namespace Pulsar4X.Tests;

/// <summary>
/// The full whole-planet impact run: long (minutes to hours), so it is Explicit and Slow and never part of a normal test run.
/// Settings come from environment variables (all optional):
/// PI_OUT output folder (log, summary, pictures), PI_LEVEL deepest split level, PI_WALL wall-clock cap in seconds, PI_TMAX
/// simulated-time cap in seconds, PI_STEPS step cap, PI_EVERY steps per progress line, PI_THREADS thread count, PI_SNAPS
/// simulated times (s, comma separated) of the mid-impact pictures. The state hash is logged every 200000 steps, so runs on
/// different thread counts can be compared even if a wall-clock cap stops them at different steps.
/// See docs/plans/planet-impact-adaptive-blocks.md.
/// </summary>
[TestFixture, Explicit, Category("Slow")]
public class PlanetImpactRun
{
    static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) ?? fallback;

    [Test, Explicit, Category("Slow")]
    public void WholeEarthImpact()
    {
        string outDir = Env("PI_OUT", Path.Combine(Path.GetTempPath(), "planet-impact"));
        Directory.CreateDirectory(outDir);
        var config = new PlanetImpactConfig
        {
            MaxLevel = int.Parse(Env("PI_LEVEL", "11")),
            MaxWallS = double.Parse(Env("PI_WALL", "1800")),
            MaxSimTimeS = double.Parse(Env("PI_TMAX", "21600")),
            MaxSteps = long.Parse(Env("PI_STEPS", long.MaxValue.ToString())),
            ReportEvery = int.Parse(Env("PI_EVERY", "4000")),
            Threads = int.Parse(Env("PI_THREADS", Environment.ProcessorCount.ToString())),
        };
        var snapTimes = Env("PI_SNAPS", "10,60,300,1800").Split(',').Select(double.Parse).ToList();
        using var log = new StreamWriter(Path.Combine(outDir, "run.log"));
        var sim = new PlanetImpactSim(config) { Log = log };
        log.WriteLine($"config {config}");

        // Near field: 30 km each side of the impact point, 25 km down to 5 km up. Far field: the whole planet.
        double rs = sim.Planet.RadiusM;
        PlanetImpactPicture Near() => PlanetImpactPicture.Section(sim, 600, 300, 30e3, rs - 25e3, rs + 5e3, true);
        var near = new List<PlanetImpactPicture> { Near() };
        var before = PlanetImpactPicture.Section(sim, 400, 400, 7e6, -7e6, 7e6, true);

        string why = "resolved";
        while (sim.Step())
        {
            if (snapTimes.Count > 0 && sim.TimeS >= snapTimes[0])
            {
                snapTimes.RemoveAt(0);
                near.Add(Near());
                log.WriteLine($"picture at {sim.TimeS:F1} s");
            }
            if (sim.Steps % 200_000 == 0) log.WriteLine($"hash at step {sim.Steps}: {sim.StateHash()}");
            if (sim.TimeS >= config.MaxSimTimeS) { why = "simulated-time cap"; break; }
            if (sim.WallS >= config.MaxWallS) { why = "wall-clock cap"; break; }
            if (sim.Steps >= config.MaxSteps) { why = "step cap"; break; }
        }
        near.Add(Near());
        var crater = sim.Crater();

        int fine = sim.Grid.Leaves.Count(b => b.Level > 0);
        long escaped = sim.EscapedMass.Sum(), orbit = sim.OrbitMass.Sum(), inFlight = sim.InFlight.Sum(p => p.TotalMass);
        long blocks = sim.Grid.Leaves.Sum(b => b.TotalMass);
        long melted = sim.Grid.Leaves.Sum(b => Enumerable.Range(0, Block.S).Sum(s => b.Tag[Block.Melted * Block.S + s]));
        long vapour = sim.Grid.Leaves.Sum(b => Enumerable.Range(0, Block.S).Sum(s => b.Tag[Block.Vaporised * Block.S + s]));
        long escapedVapour = Enumerable.Range(0, Block.S).Sum(s => sim.EscapedTag[Block.Vaporised * Block.S + s]);
        long escapedMelt = Enumerable.Range(0, Block.S).Sum(s => sim.EscapedTag[Block.Melted * Block.S + s]);
        double unitKg = BlockGrid.MassUnitKg, unitJ = BlockGrid.EnergyUnitJ;
        var lines = new List<string>
        {
            $"end: {why}",
            $"simulated {sim.TimeS:F1} s, wall {sim.WallS:F1} s, steps {sim.Steps}, threads {config.Threads}",
            $"blocks: final {sim.Grid.Count} (coarse {sim.Grid.Count - fine}, fine {fine}); peak {sim.PeakLeaves} (fine {sim.PeakFineLeaves}); " +
            $"peak active fine {sim.PeakActiveFine}, peak active coarse {sim.PeakActiveCoarse}; deepest level {sim.DeepestLevelSeen}; " +
            $"splits {sim.Splits}, merges {sim.Merges}, settles {sim.SettledBlocks}, re-referenced {sim.Rereferenced}",
            $"ejecta: in flight {sim.ParcelsInFlight} parcels ({inFlight * unitKg:E3} kg), peak {sim.PeakParcels} parcels; ejected {sim.EjectedMass * unitKg:E3} kg, " +
            $"landed {sim.LandedMass * unitKg:E3} kg, escaped {escaped * unitKg:E3} kg (vapour {escapedVapour * unitKg:E3}, melt {escapedMelt * unitKg:E3}), orbiting {orbit * unitKg:E3} kg",
            $"impactor {sim.ImpactorMassUnits * unitKg:E3} kg; fractions of it: ejected {(double)sim.EjectedMass / sim.ImpactorMassUnits:F3}, " +
            $"landed {(double)sim.LandedMass / sim.ImpactorMassUnits:F3}, escaped {(double)escaped / sim.ImpactorMassUnits:F3}, in flight {(double)inFlight / sim.ImpactorMassUnits:F3}",
            $"melted in blocks {melted * unitKg:E3} kg, vaporised in blocks {vapour * unitKg:E3} kg",
            $"crater now: {crater}; largest so far: {sim.MaxCrater} (depth peak at {sim.MaxCraterAtS:F1} s)",
            $"mass units: in {sim.MassIn}, now {sim.TotalMassNow()} (drift {sim.TotalMassNow() - sim.MassIn}); blocks {blocks}, in flight {inFlight}, escaped {escaped}, orbiting {orbit}",
            $"energy units (1e7 J): in {sim.EnergyIn}, now {sim.TotalEnergyNow()} (drift {sim.TotalEnergyNow() - sim.EnergyIn}); " +
            $"blocks {sim.Grid.Leaves.Sum(b => b.Energy)}, settled {sim.Grid.Leaves.Sum(b => b.Settled)}, in flight {sim.InFlight.Sum(p => p.Energy)}, " +
            $"escaped {sim.EscapedEnergy}, orbiting {sim.OrbitEnergy}, radiated {sim.RadiatedEnergy}, vacuum {sim.VacuumEnergy}, gravity work {sim.GravityWork} (of it landing ejecta {sim.LandingGravityWork})",
            $"impact energy {0.5 * config.ImpactorMassKg * config.ImpactSpeedMs * config.ImpactSpeedMs:E3} J",
            $"state hash {sim.StateHash()}",
        };
        foreach (var b in sim.Grid.Leaves.Where(b => !b.AtReference()).OrderByDescending(b => b.Level).Take(8))
            lines.Add($"still moving: {b} v {b.MomR / Math.Max(1, b.TotalMass * unitKg):F2},{b.MomZ / Math.Max(1, b.TotalMass * unitKg):F2} m/s " +
                      $"mass {b.TotalMass} ref {b.TotalRef} calm {b.CalmS:F1} s");
        foreach (var l in lines) log.WriteLine(l);
        File.WriteAllLines(Path.Combine(outDir, "summary.txt"), lines);

        var after = PlanetImpactPicture.Section(sim, 400, 400, 7e6, -7e6, 7e6, true);
        PlanetImpactPicture.Grid(new[] { new[] { before, after } }).WritePng(Path.Combine(outDir, "planet.png"));
        PlanetImpactPicture.Grid(near.Chunk(2).Select(c => (IReadOnlyList<PlanetImpactPicture>)c).ToList()).WritePng(Path.Combine(outDir, "snaps.png"));
        PlanetImpactPicture.Grid(new[] { new[] { near[0], near[^1] } }).WritePng(Path.Combine(outDir, "final.png"));
        TestContext.Out.WriteLine(lines[0] + "; " + lines[1]);
    }
}
