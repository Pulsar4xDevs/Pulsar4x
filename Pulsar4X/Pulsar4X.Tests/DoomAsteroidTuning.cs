using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using DS = DamageSim3D.Core.Planet;

namespace Pulsar4X.Tests;

/// <summary>
/// The doom asteroid sweep of docs/plans/colony-impact.md ("Doom asteroid tuning"): Ellie at a few sizes, speeds and angles, through
/// DamageSim3D's colony model (closed form) and, for the angle sweep's sizes, its planet model (coarse preset), with a Pulsar-side
/// estimate of the global effects DamageSim3D does not model. Explicit; writes <c>DOOM_OUT</c>/doom-sweep.md.
/// <para>What it computes, per case:</para>
/// <list type="bullet">
/// <item>Direct effects on a world whose people and installations are spread evenly over the whole sphere (no land map): the sphere
/// cut into rings round the impact point, each ring one DamageSim3D colony site at its middle distance with the Earth colony's
/// structure mix (kind, hardness, burial, occupancy as <see cref="ColonyImpact"/> maps them), weighted by the ring's area.</item>
/// <item>Global effects (dust, soot, cold and famine, global fires): not in DamageSim3D. Estimated as a share of the people left
/// after the direct effects, <see cref="GlobalDeathShare"/>, a logistic curve in log energy through two points from memory
/// (verify both): about a quarter of humanity at the global-catastrophe threshold, about 3e5 Mt (a 1.5–2 km rock; Chapman and
/// Morrison 1994), and about 95 % at 1e7 Mt (a 5 km rock, where the ejecta's re-entry heats the sky worldwide; Toon et al. 1997).</item>
/// <item>The game's Earth colony itself (<see cref="ColonyImpact.Run"/>, not applied) at a few distances from ground zero.</item>
/// </list>
/// </summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class DoomAsteroidTuning
{
    /// <summary>Global deaths at the global-catastrophe threshold: about a quarter at 3e5 Mt (Chapman and Morrison 1994; verify).</summary>
    public const double ThresholdMt = 3e5, ThresholdShare = 0.25;
    /// <summary>About 95 % dead at 1e7 Mt, worldwide fires from ejecta re-entry (Toon et al. 1997; verify).</summary>
    public const double SevereMt = 1e7, SevereShare = 0.95;
    /// <summary>Chicxulub, for scale: about 1e8 Mt (verify). The sweep stays well below it.</summary>
    public const double ChicxulubMt = 1e8;

    /// <summary>Share of the people left after the direct effects that the global effects kill (Pulsar's estimate, see the class remarks).</summary>
    public static double GlobalDeathShare(double energyMt)
    {
        if (!(energyMt > 0))
            return 0;
        static double Logit(double p) => Math.Log(p / (1 - p));
        double x1 = Math.Log10(ThresholdMt), x2 = Math.Log10(SevereMt);
        double w = (x2 - x1) / (Logit(SevereShare) - Logit(ThresholdShare));
        double x50 = x1 - w * Logit(ThresholdShare);
        return 1 / (1 + Math.Exp(-(Math.Log10(energyMt) - x50) / w));
    }

    /// <summary>Ring edges round the impact point, metres: fine near it, out to the antipode.</summary>
    static double[] RingEdges(double radiusM)
    {
        var edges = new List<double> { 0 };
        double r = 200;
        while (r < Math.PI * radiusM)
        {
            edges.Add(r);
            r *= 1.08;
        }
        edges.Add(Math.PI * radiusM);
        return edges.ToArray();
    }

    public sealed record WorldResult(double DirectDeathShare, double StructuresDestroyedShare, double StructuresDamagedShare, double IntactBeyondM, double HalfDestroyedWithinM);

    /// <summary>Direct effects on an evenly spread world with <paramref name="mix"/> as its structures (see the class remarks).</summary>
    public static WorldResult World(DS.ColonyImpactContext ctx, IReadOnlyList<DS.ColonyStructure> mix, double radiusM)
    {
        var edges = RingEdges(radiusM);
        double total = 4 * Math.PI * radiusM * radiusM;
        double dead = 0, destroyed = 0, damaged = 0, intact = 0, half = 0;
        for (int i = 0; i + 1 < edges.Length; i++)
        {
            double a = edges[i] / radiusM, b = edges[i + 1] / radiusM;
            double area = 2 * Math.PI * radiusM * radiusM * (Math.Cos(a) - Math.Cos(b));
            double mid = radiusM * Math.Acos((Math.Cos(a) + Math.Cos(b)) / 2);
            var (lat, lon) = DS.ColonyGeometry.Destination(0, 0, mid, 90, radiusM);
            var site = new DS.ColonySite
            {
                Name = "ring", LatitudeDeg = lat, LongitudeDeg = lon, FootprintRadiusM = 0, Population = 1_000_000,
                Structures = mix.Select(s => s.Clone()).ToList(),
            };
            var r = DS.ColonyDamageModel.Evaluate(ctx, site);
            double w = area / total;
            dead += w * r.CasualtyFraction;
            destroyed += w * r.StructuresDestroyedFraction;
            damaged += w * r.StructuresDamagedFraction;
            if (r.StructuresDestroyedFraction >= 0.01)
                intact = edges[i + 1];
            if (r.StructuresDestroyedFraction >= 0.5)
                half = edges[i + 1];
        }
        return new WorldResult(dead, destroyed, damaged, intact, half);
    }

    /// <summary>The Earth colony's structures as <see cref="ColonyImpact"/> maps them, one per layout cell.</summary>
    static List<DS.ColonyStructure> MixOf(Entity colony, bool air)
    {
        var instances = colony.GetDataBlob<ComponentInstancesDB>();
        var site = ColonySite3DBuilder.Build(colony);
        var list = new List<DS.ColonyStructure>();
        foreach (var cell in site.Cells)
        {
            var design = instances.BySlot[cell.SlotIds[0]].Design;
            double occ = cell.SlotIds.Count * (design.TryGetAttribute<PopulationSupportAtbDB>(out var ps) ? ps.PopulationCapacity : 0);
            list.Add(ColonyImpact.StructureOf(cell, ColonyImpact.HardnessOf(site, cell), occ, air));
        }
        return list;
    }

    public sealed record Case(string Label, double DiameterM, double SpeedMs, double AngleDeg);

    [Test]
    public void Sweep()
    {
        string outDir = Environment.GetEnvironmentVariable("DOOM_OUT") ?? Path.Combine(Path.GetTempPath(), "doom-sweep");
        bool planet = Environment.GetEnvironmentVariable("DOOM_PLANET") != "0";
        Directory.CreateDirectory(outDir);
        var ci = CultureInfo.InvariantCulture;

        // The scenario as it is: Ellie's speed, the Earth, its colony, the rock's PartMat.
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.DoomAsteroidImpact", 12345);
        var game = created.Game;
        var doom = created.System.GetAllDataBlobsOfType<DoomsdayAsteroidDB>().Single();
        var earth = created.Body;
        double radius = earth.GetDataBlob<MassVolumeDB>().RadiusInM;
        double g = earth.TryGetDataBlob<SystemBodyInfoDB>(out var bi) && bi.Gravity > 0 ? bi.Gravity : 9.81;
        var colony = created.System.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
            .Where(c => c.FactionOwnerID == created.Faction.Id && c.GetDataBlob<ColonyInfoDB>().PlanetEntity?.Id == earth.Id)
            .OrderByDescending(c => c.TryGetDataBlob<ComponentInstancesDB>(out var x) ? x.BySlot.Count : 0).First();
        double density = game.StartingGameData.ParticleMaterials["rock"].Density;
        var mix = MixOf(colony, air: true);
        long colonyPeople = colony.GetDataBlob<ColonyInfoDB>().Population.Values.Sum();
        double ellieSpeed = doom.ImpactSpeedMs;

        var text = new StringBuilder();
        text.AppendLine(string.Create(ci, $"# Doom asteroid sweep\n\nScenario as found: Ellie {2 * doom.RadiusM:0} m, {doom.MassKg:0.00e0} kg ({doom.MassKg / (4.0 / 3 * Math.PI * Math.Pow(doom.RadiusM, 3)):0} kg/m³), {doom.ImpactSpeedMs:0} m/s, angle {doom.ImpactAngleDeg:0}°. Earth radius {radius / 1000:0} km, g {g:0.00}. Rock PartMat density {density:0} kg/m³. Earth colony {colony.GetOwnersName()}: {mix.Sum(s => s.Count)} installations in {mix.Count} cells, {colonyPeople:N0} people.\n"));
        text.AppendLine("World: people and installations spread evenly over the sphere (the Earth colony's mix everywhere). Direct = DamageSim3D's colony model (Collins closed form). Global = Pulsar's estimate (verify). Survivors = (1 − direct) × (1 − global).\n");
        text.AppendLine("| Case | Diameter | Speed | Angle | Energy (Mt) | × Chicxulub | Crater Ø | Light / heavy blast radius | 3rd-degree burns | Fireball below horizon beyond | Half the installations destroyed within | Installations untouched beyond | Direct deaths (world) | Installations destroyed (world, direct) | Global deaths (of the rest) | Survivors |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        var cases = new List<Case>();
        foreach (double d in new[] { 1000.0, 1500, 2000, 3000, 4000, 5000, 5500, 6000 })
            cases.Add(new Case("size", d, ellieSpeed, 45));
        foreach (double a in new[] { 90.0, 30, 15 })
            cases.Add(new Case("angle", 5500, ellieSpeed, a));
        foreach (double v in new[] { 12000.0, 20000, 25000 })
            cases.Add(new Case("speed", 5500, v, 45));
        var rows = new List<(Case C, double Mt, double Survivors)>();
        foreach (var c in cases)
        {
            var spec = new ColonyImpactSpec(c.Label, c.DiameterM, c.SpeedMs, 0, 0, c.AngleDeg, density);
            var ctx = ColonyImpact.ContextOf(spec, radius, g);
            var crater = ColonyImpact.CraterOf(ctx);
            var r = ctx.Effects.Radii();
            var w = World(ctx, mix, radius);
            double mt = spec.EnergyJ / ColonyImpact.JPerMt;
            double global = GlobalDeathShare(mt);
            double survivors = (1 - w.DirectDeathShare) * (1 - global);
            rows.Add((c, mt, survivors));
            text.AppendLine(string.Create(ci,
                $"| {c.Label} | {c.DiameterM / 1000:0.0} km | {c.SpeedMs / 1000:0.0} km/s | {c.AngleDeg:0}° | {mt:0.00e0} | {mt / ChicxulubMt:0.000} | {2 * crater.RadiusM / 1000:0.0} km | {r.LightStructuresDestroyedM / 1000:0} / {r.HeavyStructuresDestroyedM / 1000:0} km | {r.ThirdDegreeBurnsM / 1000:0} km | {r.FireballHorizonM / 1000:0} km | {w.HalfDestroyedWithinM / 1000:0} km | {w.IntactBeyondM / 1000:0} km | {w.DirectDeathShare:P2} | {w.StructuresDestroyedShare:P2} | {global:P1} | {survivors:P1} |"));
        }

        // The game's Earth colony at a few distances from ground zero, for the chosen-size candidates (not applied).
        text.AppendLine("\n## The game's Earth colony at a distance from ground zero (ColonyImpact.Run, not applied)\n");
        text.AppendLine("| Diameter | Angle | Distance | Installations destroyed | Damaged | Killed (direct) | Main causes |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (double d in new[] { 4000.0, 5500 })
            foreach (double km in new[] { 0.0, 100, 300, 600, 1000, 2000, 5000 })
            {
                var spec = new ColonyImpactSpec("doom", d, ellieSpeed, km * 1000, 0, 45, density);
                var o = ColonyImpact.Run(colony, spec, new ColonyImpactOptions { Apply = false, CaptureReplay = false });
                int destroyed = o.Fates.Sum(f => f.Destroyed);
                int damaged = o.Fates.Sum(f => f.SlotHealthAfter.Count(h => h > 0 && h < 1));
                var causes = string.Join(", ", o.Fates.Where(f => f.Cause != "").GroupBy(f => f.Cause).OrderByDescending(x => x.Count()).Select(x => $"{x.Key} {x.Count()}"));
                text.AppendLine(string.Create(ci, $"| {d / 1000:0.0} km | 45° | {km:0} km | {destroyed} of {o.Fates.Sum(f => f.SlotIds.Count)} | {damaged} | {o.Killed:N0} of {o.Population:N0} | {causes} |"));
            }

        // DamageSim3D's planet model (coarse) for the sizes round the target, with the same world as colonies.
        if (planet)
        {
            text.AppendLine("\n## DamageSim3D planet model (coarse preset, 1 km blocks, ocean planet), 45°\n");
            text.AppendLine("| Diameter | Wall s | Stop | Transient crater Ø | Final crater Ø | Ejecta law amplitude (sim / Collins) | Direct deaths (world) | Installations destroyed (world) |");
            text.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (double d in new[] { 1000.0, 3000, 5500 })
            {
                double rr = d / 2;
                double mass = 4.0 / 3 * Math.PI * rr * rr * rr * density;
                var cfg = DS.PlanetConfig.Preset("coarse");
                cfg.ImpactorMassKg = mass;
                cfg.ImpactorRadiusM = rr;
                cfg.ImpactSpeed = ellieSpeed;
                cfg.ImpactAngleDeg = 45;
                // The fine zone must hold the crater: about 10 rock diameters across (verify).
                cfg.FinestRadiusM = cfg.FineRadiusM = Math.Max(8_000, 6 * d);
                cfg.DynamicRadiusM = Math.Max(60_000, 40 * d);
                cfg.MaxWallSeconds = 300;
                var sim = new DS.PlanetImpactSim(cfg);
                while (sim.Step()) { }
                sim.Finish();
                var ctx = sim.ColonyContext();
                var fit = sim.EjectaFit();
                var w = World(ctx, mix, radius);
                text.AppendLine(string.Create(ci,
                    $"| {d / 1000:0.0} km | {sim.WallSeconds:0.0} | {sim.StopReason} | {2 * sim.TransientCrater.RadiusM / 1000:0.0} km | {2 * sim.FinalCrater.RadiusM / 1000:0.0} km | {fit.SimAmplitudeM4:0.0e0} / {fit.CollinsAmplitudeM4:0.0e0} m⁴ | {w.DirectDeathShare:P2} | {w.StructuresDestroyedShare:P2} |"));
                TestContext.Out.WriteLine($"planet {d} m: {sim.WallSeconds:0.0} s, {sim.StopReason}, transient {sim.TransientCrater.RadiusM:0} m");
            }
        }
        File.WriteAllText(Path.Combine(outDir, "doom-sweep.md"), text.ToString());
        TestContext.Out.WriteLine(text.ToString());
    }

    [Test]
    public void GlobalDeathShare_GoesThroughItsTwoPoints()
    {
        Assert.That(GlobalDeathShare(ThresholdMt), Is.EqualTo(ThresholdShare).Within(1e-9));
        Assert.That(GlobalDeathShare(SevereMt), Is.EqualTo(SevereShare).Within(1e-9));
        Assert.That(GlobalDeathShare(1e3), Is.LessThan(0.01));
    }
}
