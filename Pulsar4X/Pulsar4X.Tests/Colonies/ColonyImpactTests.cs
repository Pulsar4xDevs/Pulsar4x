using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.DoomAsteroid.PlanetImpact;
using Pulsar4X.Engine;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Colonies;

/// <summary>A rock thrown at a colony (docs/plans/colony-impact.md): the 3D site, its place on the body, the planet model's surface loads, the scaled section and the result written back.</summary>
[TestFixture]
[NonParallelizable]
public class ColonyImpactTests
{
    internal static (Game Game, Entity Colony) Quickstart()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        var (game, faction) = (created!.Value.game, created.Value.faction);
        game.Settings.EnforceSingleThread = true;
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>()).First(c => c.FactionOwnerID == faction.Id);
        return (game, colony);
    }

    Game _game = null!;
    Entity _colony = null!;

    [OneTimeSetUp]
    public void Setup() => (_game, _colony) = Quickstart();

    [Test]
    public void Site_StandsEveryCellOnItsPlanPlace_WithTheInstallationsMass_AndPartlyBuried()
    {
        var site = ColonySite3DBuilder.Build(_colony);
        var instances = _colony.GetDataBlob<ComponentInstancesDB>();
        var layout = site.Layout;
        Assert.That(site.Cells.Count, Is.EqualTo(layout.Lots.Sum(l => l.Cells.Count)));
        foreach (var cell in site.Cells)
        {
            foreach (var p in cell.Pieces)
            {
                Assert.That(p.Min.X, Is.GreaterThanOrEqualTo(cell.Min.X - 1e-6), cell.Name);
                Assert.That(p.Max.Y, Is.LessThanOrEqualTo(cell.Max.Y + 1e-6), cell.Name);
                Assert.That(p.MassKg, Is.GreaterThan(0), cell.Name);
                Assert.That(p.VolumeM3, Is.GreaterThan(0), cell.Name);
                Assert.That(site.Materials.Any(m => m.Key == p.MaterialKey), Is.True, p.MaterialKey);
            }
        }
        // Structure (not stored goods) weighs what the installations do.
        double structure = site.Pieces.Where(p => p.Contents is not (BlockContents.Fuel or BlockContents.Cargo)).Sum(p => p.MassKg);
        double designs = instances.BySlot.Values.Sum(c => c.Design.MassPerUnit);
        Assert.That(structure, Is.EqualTo(designs).Within(0.01 * designs));
        // The mines dig pits; something stands below the ground; the ground is regolith on rock, deeper than the deepest dig.
        Assert.That(site.Digs.Any(d => d.Kind == RiseForm.Pit), Is.True);
        Assert.That(site.Pieces.Any(p => p.Buried), Is.True);
        Assert.That(site.Ground.Select(g => g.MaterialKey), Is.EqualTo(new[] { "regolith", "rock" }));
        Assert.That(site.BottomM, Is.LessThan(site.Digs.Min(d => d.Min.Z)));
        Assert.That(site.Pieces.Select(p => p.Solid).Distinct().Count(), Is.GreaterThanOrEqualTo(4), "boxes, cylinders, domes, frames...");

        var again = ColonySite3DBuilder.Build(_colony);
        Assert.That(again.Pieces.Select(p => (p.SlotId, p.Min, p.Max, p.MassKg)), Is.EqualTo(site.Pieces.Select(p => (p.SlotId, p.Min, p.Max, p.MassKg))));
    }

    [Test]
    public void VolumeOf_IsTheSolidLessItsHollow()
    {
        Assert.That(ColonySite3DBuilder.VolumeOf(SiteSolid.Dome, 10, 10, 5, false, 0), Is.EqualTo(Math.PI / 6 * 500).Within(1e-9));
        Assert.That(ColonySite3DBuilder.VolumeOf(SiteSolid.Box, 10, 10, 10, true, 1), Is.EqualTo(1000 - 8 * 8 * 9).Within(1e-9));
        Assert.That(ColonySite3DBuilder.VolumeOf(SiteSolid.Fence, 10, 10, 2, false, 1), Is.EqualTo((40 - 4) * 2).Within(1e-9));
    }

    [Test]
    public void Patch_PutsTheSiteOnItsBody_FollowingTheCurve()
    {
        var patch = ColonySurfacePatch.Of(_colony);
        Assert.That(patch.BodyRadiusM, Is.GreaterThan(6.3e6).And.LessThan(6.4e6), "the quickstart colony is on Earth");
        var centre = patch.ToBody(Vec3d.Zero);
        Assert.That(centre.Length, Is.EqualTo(patch.BodyRadiusM).Within(1e-3));
        Assert.That(patch.ToBody(new Vec3d(2500, 0, 10)).Length, Is.EqualTo(patch.BodyRadiusM + 10).Within(1e-3));
        Assert.That(patch.SurfaceDistanceM(Vec3d.Zero, new Vec3d(1000, 0, 0)), Is.EqualTo(1000).Within(0.01));
        Assert.That(patch.CurvatureDropM(2500), Is.EqualTo(0.49).Within(0.01));
        var (r, z) = patch.OnImpactAxis(new Vec3d(0, 3000, 0), Vec3d.Zero);
        Assert.That(r, Is.EqualTo(3000).Within(0.1));
        Assert.That(z, Is.EqualTo(patch.BodyRadiusM).Within(1));
    }

    [Test]
    public void SurfaceLoads_JoinTheUndisturbedPlanet_AndItStaysAtRest()
    {
        var config = new PlanetImpactConfig { MaxLevel = 6, ImpactorMassKg = 0, RefineRadiusM = 20_000, Threads = 2,
            SurfaceLoads = new[] { new SurfaceLoad(500, 3e9), new SurfaceLoad(4000, 2e9) } };
        var bare = new PlanetImpactSim(config with { SurfaceLoads = null }, ColonyImpact.LandPlanet(6.371e6));
        var loaded = new PlanetImpactSim(config, ColonyImpact.LandPlanet(6.371e6));
        Assert.That(loaded.LoadMassUnits, Is.EqualTo(5000));
        Assert.That(loaded.MassIn - bare.MassIn, Is.EqualTo((Int128)5000));
        for (int i = 0; i < 20; i++)
            loaded.Step();
        Assert.That(loaded.Grid.Leaves.Max(b => b.Level), Is.EqualTo(6), "the kept fine zone splits at the first regrid");
        Assert.That(loaded.Grid.Leaves.All(b => b.MomR == 0 && b.MomZ == 0), Is.True, "loads on the reference do not move");
        Assert.That(loaded.TotalMassNow(), Is.EqualTo(loaded.MassIn));
    }

    [Test]
    public void Section_IsCutThroughTheImpactPoint_AndScaledToATwoMetreRock()
    {
        var data = _game.StartingGameData;
        var layout = ColonyLayoutBuilder.Build(_colony.GetDataBlob<ComponentInstancesDB>(), data);
        var lot = layout.Lots.First(l => l.Kind == "mine");
        var at = lot.Cells[0].RectM.Centre;
        var section = ColonyImpactSection.Build(layout, data, null, at.X, at.Y, 50, "t", null);
        Assert.That(section.Scale, Is.EqualTo(2.0 / 50).Within(1e-12));
        var blocks = section.Scene.Slices[0].Blocks;
        Assert.That(blocks.Any(b => b.SlotId == lot.Cells[0].SlotIds[0]), Is.True, "the struck mine is in the section");
        var full = ColonyImpactSection.Build(layout, data, null, at.X, at.Y, 2, "t", null);
        Assert.That(full.Scale, Is.EqualTo(1));
        var scaled = ColonyImpactSection.ScaleScene(full.Scene, 0.5);
        Assert.That(scaled.Slices[0].Blocks.Sum(b => b.MassKg), Is.EqualTo(full.Scene.Slices[0].Blocks.Sum(b => b.MassKg) / 8).Within(1e-6 * full.Scene.Slices[0].Blocks.Sum(b => b.MassKg)));
        Assert.That(scaled.SceneHash, Is.Not.EqualTo(full.Scene.SceneHash));
    }

    [Test]
    public void Rules_Blast_AndEjecta()
    {
        double mt = ColonyImpact.JPerMt;
        Assert.That(ColonyImpact.R5M(mt), Is.EqualTo(1100).Within(1e-6));
        Assert.That(ColonyImpact.BlastLoss(mt, 1100, true), Is.EqualTo(0.8).Within(1e-9));
        Assert.That(ColonyImpact.BlastLoss(mt, 1100, false), Is.EqualTo(0));
        Assert.That(ColonyImpact.EjectaLoss(5, 10), Is.EqualTo(0.5));
        Assert.That(ColonyImpact.LevelFor(200), Is.EqualTo(12));
        Assert.That(ColonyImpact.LevelFor(10), Is.EqualTo(15));
    }

    [Test]
    public void ABigRockOnTheColony_DestroysWhatIsInTheCrater_AndWritesItBack()
    {
        var (game, colony) = Quickstart();
        var instances = colony.GetDataBlob<ComponentInstancesDB>();
        int before = instances.BySlot.Count;
        var spec = new ColonyImpactSpec("test", 200, 17000, 0, 0);
        var outcome = ColonyImpact.Run(colony, spec, new ColonyImpactOptions { PlanetSimS = 2, SectionEngineId = SimpleDamageEngine.EngineId });
        TestContext.Out.WriteLine($"crater {outcome.Crater} wall {outcome.PlanetWallS:0.0} s, destroyed {outcome.InstallationsDestroyed}, killed {outcome.Killed}");
        Assert.That(outcome.Crater.RadiusM, Is.GreaterThan(500));
        var near = outcome.Fates.OrderBy(f => f.DistanceM).First();
        Assert.That(near.Destroyed, Is.True);
        Assert.That(near.Cause, Is.EqualTo("crater"));
        foreach (var slot in near.SlotIds)
            Assert.That(instances.BySlot.ContainsKey(slot), Is.False, "destroyed installations are removed");
        Assert.That(instances.BySlot.Count, Is.EqualTo(before - outcome.InstallationsDestroyed));
        Assert.That(colony.IsValid, Is.True, "a colony outlives its installations");
        Assert.That(colony.GetDataBlob<ColonyStrikeDB>().Impacts, Is.EqualTo(1));
        Assert.That(outcome.ReplaySequence, Is.GreaterThanOrEqualTo(0));
        var record = game.Damage.Replays.Snapshot().Single(r => r.Sequence == outcome.ReplaySequence);
        Assert.That(record.Replay!.Model!.Modules.Count, Is.EqualTo(outcome.Site.Pieces.Count()));
        Assert.That(record.Replay.Modules!.Any(m => m.HpAfter == 0), Is.True);
        Assert.That(record.Replay.Model.Plates.Any(p => p.Zone == "Crater"), Is.True);
    }
}

/// <summary>The colony impact runs of the report: 10, 50 and 200 m rocks on the quickstart colony and a near miss. Explicit, slow. Writes to CI_OUT.</summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class ColonyImpactRun
{
    [Test, Explicit, Category("Slow")]
    public void Rocks()
    {
        string outDir = Environment.GetEnvironmentVariable("CI_OUT") ?? Path.Combine(Path.GetTempPath(), "colony-impact");
        double simS = double.Parse(Environment.GetEnvironmentVariable("CI_SIMS") ?? "20");
        Directory.CreateDirectory(outDir);
        var table = new StringBuilder();
        table.AppendLine("| Rock | Where | Energy | Planet level (block) | Sim s / wall s | Crater depth x diameter | Rim | Section (scale, engine, wall) | Section hole depth x half-width | Destroyed | Damaged | Killed |");
        table.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        var details = new StringBuilder();
        (Game, Entity) probe = ColonyImpactTests.Quickstart();
        var layout = ColonySite3DBuilder.Build(probe.Item2);
        double edge = layout.MaxX;
        var specs = new[]
        {
            new ColonyImpactSpec("10 m on the colony centre", 10, 17000, 0, 0),
            new ColonyImpactSpec("50 m on the colony centre", 50, 17000, 0, 0),
            new ColonyImpactSpec("200 m on the colony centre", 200, 17000, 0, 0),
            new ColonyImpactSpec("50 m near miss, 1.5 km east of the edge", 50, 17000, edge + 1500, 0),
        };
        foreach (var spec in specs)
        {
            var (game, colony) = ColonyImpactTests.Quickstart();
            game.Settings.DamageEngineId = DamageEngineRegistry.SandSimEngineId;
            game.Damage.ResetEngines();
            var o = ColonyImpact.Run(colony, spec, new ColonyImpactOptions { PlanetSimS = simS, PlanetWallS = 900 });
            table.AppendLine(FormattableString.Invariant(
                $"| {spec.RockDiameterM:0} m | {spec.Name} | {spec.EnergyJ:0.00e0} J ({spec.EnergyJ / ColonyImpact.JPerMt:0.###} Mt) | {o.PlanetLevel} ({o.PlanetBlockM:0} m) | {o.PlanetSimS:0.0} / {o.PlanetWallS:0} | {o.Crater.DepthM:0} m x {2 * o.Crater.RadiusM:0} m | {o.Crater.RimM:0} m | 1:{1 / o.SectionScale:0}, {o.SectionEngine} {o.SectionStatus}, {o.SectionWallS:0.0} s | {o.SectionCrater.DepthM:0.0} m x {o.SectionCrater.RadiusM:0} m | {o.InstallationsDestroyed} | {o.InstallationsDamaged} | {o.Killed:N0} |"));
            details.AppendLine($"## {spec.Name}");
            details.AppendLine();
            details.AppendLine("| Facility | Installations | Distance | Health | Cause | Ejecta pile | Blast loss | Section health |");
            details.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var f in o.Fates.OrderBy(f => f.DistanceM))
                details.AppendLine(FormattableString.Invariant(
                    $"| {f.Name} | {f.SlotIds.Count} | {f.DistanceM:0} m | {f.HealthBefore:0.00} → {f.HealthAfter:0.00} | {f.Cause} | {f.EjectaM:0.0} m | {f.BlastLoss:0.00} | {(f.SectionHealth is float s ? s.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "-")} |"));
            details.AppendLine();
            TestContext.Out.WriteLine($"{spec.Name}: crater {o.Crater}, wall {o.PlanetWallS:0} s, section {o.SectionEngine} {o.SectionWallS:0.0} s");
        }
        File.WriteAllText(Path.Combine(outDir, "results.md"), "# Colony impact runs\n\n" + table + "\n" + details);
    }
}
