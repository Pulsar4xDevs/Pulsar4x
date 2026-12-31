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
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Colonies;

/// <summary>A rock thrown at a colony (docs/plans/colony-impact.md): the 3D site, its place on the body, the scaled section and the result written back.</summary>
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

    /// <summary>
    /// The site from the strip layout, as a colony without a saved layout has it: a player's colony has its saved layout from game start
    /// (item 64 R4), so it is taken off for the build and put back.
    /// </summary>
    static ColonySite3D StripSite(Entity colony)
    {
        var saved = colony.Blob<ColonyLayoutDB>();
        colony.RemoveDataBlob<ColonyLayoutDB>();
        try
        {
            return ColonySite3DBuilder.Build(colony);
        }
        finally
        {
            colony.SetDataBlob(saved);
        }
    }

    [Test]
    public void WithASavedLayout_TheSiteStandsEachCellOnItsSavedFootprint()
    {
        var (_, colony) = Quickstart();
        var before = StripSite(colony);
        var saved = ColonyLayouts.Saved(colony)!;
        Assert.That(saved, Is.Not.Null, "a player's colony has its saved layout from game start");
        var parts = colony.Blob<ComponentInstancesDB>();
        var footprints = saved.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null)
            .ToDictionary(p => parts.AllComponents[p.InstallationId!] is var part ? part.SlotId ?? part.UniqueID : "", p => p.Footprint!.Value);
        var site = ColonySite3DBuilder.Build(colony);

        Assert.That(site.Cells, Has.Count.EqualTo(before.Cells.Count(c => c.SlotIds.Any(footprints.ContainsKey))), "a cell for each that is built");
        Assert.That(footprints.Values.Any(f => Math.Abs(Math.Sin(2 * f.HeadingRad)) > 1e-3), Is.True, "some are turned");
        foreach (var cell in site.Cells)
        {
            var box = footprints[cell.SlotIds.First(footprints.ContainsKey)].Bounds();
            Assert.That((cell.Min.X, cell.Min.Y, cell.Max.X, cell.Max.Y), Is.EqualTo((box.MinX, box.MinY, box.MaxX, box.MaxY)), cell.Name);
            Assert.That(site.MinX <= cell.Min.X && site.MaxX >= cell.Max.X && site.MinY <= cell.Min.Y && site.MaxY >= cell.Max.Y, Is.True, $"{cell.Name} is on the ground");
        }
        // An installation that found no room on the ground is not in the site.
        double placed = before.Cells.Where(c => c.SlotIds.Any(footprints.ContainsKey)).Sum(c => c.Pieces.Sum(p => p.MassKg));
        Assert.That(site.Pieces.Sum(p => p.MassKg), Is.EqualTo(placed).Within(1e-6 * placed), "the same installations");
    }

    [Test]
    public void Site_StandsEveryCellOnItsPlanPlace_WithTheInstallationsMass_AndPartlyBuried()
    {
        var site = StripSite(_colony);
        if (!_colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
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

        var again = StripSite(_colony);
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
    public void Section_IsCutThroughTheImpactPoint_AndScaledToATwoMetreRock()
    {
        var data = _game.StartingGameData;
        if (!_colony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var layout = ColonyLayoutBuilder.Build(componentInstancesDB, data);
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
    public void Installations_MapOntoDamageSim3DStructures_FromTheModData()
    {
        var site = ColonySite3DBuilder.Build(_colony);
        if (!_colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        // Every facility with a Site in the base mod has one; installations without a Site (a sensor mount) are Medium.
        int withSite = 0;
        foreach (var cell in site.Cells)
        {
            var shape = site.Layout.Lots[cell.Lot].Shape;
            TestContext.Out.WriteLine($"{cell.Name}: {shape.Site?.Kind ?? "(no site)"} {shape.Site?.Hardness}");
            Assert.That(ColonyImpact.HardnessOf(site, cell), Is.EqualTo(shape.Site?.Hardness));
            if (shape.Site == null)
                continue;
            withSite++;
            Assert.That(shape.Site.Hardness, Is.Not.Null.And.Not.Empty, cell.Name);
            Assert.That(ColonyImpact.HardnessOf(shape.Site.Hardness).ToString(), Is.EqualTo(shape.Site.Hardness), cell.Name);
        }
        Assert.That(withSite, Is.GreaterThan(site.Cells.Count / 2));
        Assert.That(ColonyImpact.HardnessOf((string?)null), Is.EqualTo(DamageSim3D.Core.Planet.StructureHardness.Medium));
        Assert.That(ColonyImpact.HardnessOf("hardened"), Is.EqualTo(DamageSim3D.Core.Planet.StructureHardness.Hardened));
        // A mine's open pit gives no cover; a cell of buried pieces does.
        var pit = site.Cells.First(c => c.Pieces.Any(p => p.Rise == RiseForm.Pit));
        Assert.That(ColonyImpact.BurialOf(pit), Is.EqualTo(0));
        var bunker = new SiteCell(0, "d", "Bunker", "admin", new Vec3d(0, 0, -20), new Vec3d(10, 10, 1), new[] { "s" }, new[]
        {
            new SitePiece("s", 0, 0, "vault", RiseForm.Hall, SiteSolid.Box, new Vec3d(0, 0, -20), new Vec3d(10, 10, -5), true, 1, "rock", BlockContents.Structure, 900, 1),
            new SitePiece("s", 0, 1, "hatch", RiseForm.Block, SiteSolid.Box, new Vec3d(0, 0, 0), new Vec3d(1, 1, 1), false, 0, "rock", BlockContents.Structure, 100, 1),
        });
        Assert.That(ColonyImpact.BurialOf(bunker), Is.EqualTo(5));
        var s = ColonyImpact.StructureOf(bunker, null, 30, air: false);
        Assert.That(s.BurialDepthM, Is.EqualTo(5));
        Assert.That(s.Occupancy, Is.EqualTo(30));
        Assert.That(s.BlastStrengthPa, Is.EqualTo(double.PositiveInfinity), "no air, no blast");
        Assert.That(ColonyImpact.StructureOf(bunker, null, 0, air: true).BlastStrengthPa, Is.Null);
    }

    [Test]
    public void Split_DestroysWholeInstallations_AndSpreadsTheRestOfTheLoss()
    {
        Assert.That(ColonyImpact.Split(4, 0, 0), Is.EqualTo((0, 1.0)));
        Assert.That(ColonyImpact.Split(4, 1, 1), Is.EqualTo((4, 0.0)));
        var (k, keep) = ColonyImpact.Split(4, 0.5, 0.5);
        Assert.That(k, Is.EqualTo(2));
        Assert.That(keep, Is.EqualTo(1));
        (k, keep) = ColonyImpact.Split(1, 0.2, 0.6);
        Assert.That(k, Is.EqualTo(0));
        // Expected loss 0.2 + 0.25 × 0.4 = 0.3.
        Assert.That(keep, Is.EqualTo(0.7).Within(1e-12));
        (k, keep) = ColonyImpact.Split(4, 0.5, 1);
        // Expected loss 0.625 of 4 = 2.5; 2 destroyed, the other two keep 0.75.
        Assert.That(k, Is.EqualTo(2));
        Assert.That(keep, Is.EqualTo(0.75).Within(1e-12));
        Assert.That(ColonyImpact.Split(1, 0, 0.01).SurvivorKeep, Is.EqualTo(1), "losses under a per cent are dropped");
    }

    [Test]
    public void ABigRockOnTheColony_DestroysWhatIsInTheCrater_AndWritesItBack()
    {
        var (game, colony) = Quickstart();
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        int before = instances.BySlot.Count;
        var spec = new ColonyImpactSpec("test", 200, 17000, 0, 0);
        var outcome = ColonyImpact.Run(colony, spec);
        TestContext.Out.WriteLine($"crater {outcome.Crater}, destroyed {outcome.InstallationsDestroyed}, killed {outcome.Killed}, {outcome.Timings}");
        Assert.That(outcome.Crater.RadiusM, Is.GreaterThan(1000), "Collins: a 200 m stony rock at 17 km/s makes a crater a few km across (verify)");
        var near = outcome.Fates.OrderBy(f => f.DistanceM).First();
        Assert.That(near.AllDestroyed, Is.True);
        Assert.That(near.Cause, Is.EqualTo("crater"));
        Assert.That(outcome.Killed, Is.EqualTo(outcome.Population), "everyone is inside the crater");
        foreach (var slot in near.SlotIds)
            Assert.That(instances.BySlot.ContainsKey(slot), Is.False, "destroyed installations are removed");
        Assert.That(instances.BySlot.Count, Is.EqualTo(before - outcome.InstallationsDestroyed));
        Assert.That(colony.IsValid, Is.True, "a colony outlives its installations");
        if (!colony.TryGetDataBlob<ColonyStrikeDB>(out var colonyStrikeDB)) throw new KeyNotFoundException(nameof(ColonyStrikeDB));
        Assert.That(colonyStrikeDB.Impacts, Is.EqualTo(1));
        Assert.That(outcome.ReplaySequence, Is.GreaterThanOrEqualTo(0));
        var record = game.Damage.Replays.Snapshot().Single(r => r.Sequence == outcome.ReplaySequence);
        Assert.That(record.Replay!.Model!.Modules.Count, Is.EqualTo(outcome.Site.Pieces.Count()));
        Assert.That(record.Replay.Modules!.Any(m => m.HpAfter == 0), Is.True);
        Assert.That(record.Replay.Model.Plates.Any(p => p.Zone == "Crater"), Is.True);
        Assert.That(record.EngineId, Is.EqualTo(ColonyImpact.EngineId));
        Assert.That(record.ComponentsDestroyed, Is.EqualTo(outcome.InstallationsDestroyed));
    }

    [Test]
    public void ASmallRockFarAway_HurtsLess_ThanOneOnTheColony()
    {
        var (_, a) = Quickstart();
        var (_, b) = Quickstart();
        // DamageSim3D's fall-off with distance: without the air (through it, a 10 m rock bursts 34 km up and hurts nothing, below).
        var dry = new ColonyImpactOptions { CaptureReplay = false, AtmosphericEntry = false };
        var on = ColonyImpact.Run(a, new ColonyImpactSpec("on", 10, 17000, 0, 0), dry);
        var far = ColonyImpact.Run(b, new ColonyImpactSpec("far", 10, 17000, 20_000, 0), dry);
        TestContext.Out.WriteLine($"on: {on.InstallationsDestroyed} destroyed, {on.Killed} killed; 20 km: {far.InstallationsDestroyed} destroyed, {far.Killed} killed");
        Assert.That(far.Killed, Is.LessThan(on.Killed));
        Assert.That(far.InstallationsDestroyed, Is.LessThanOrEqualTo(on.InstallationsDestroyed));
        Assert.That(far.Fates.All(f => f.DistanceM > 15_000), Is.True);
        // Deterministic.
        var (_, c) = Quickstart();
        var again = ColonyImpact.Run(c, new ColonyImpactSpec("on", 10, 17000, 0, 0), dry);
        Assert.That(again.Killed, Is.EqualTo(on.Killed));
        Assert.That(again.Fates.Select(f => f.HealthAfter), Is.EqualTo(on.Fates.Select(f => f.HealthAfter)));
    }

    [Test]
    public void TheAir_BreaksUpSmallRocks_SoTheyBurstAboveTheColony_AndDigNoCrater()
    {
        var (_, a) = Quickstart();
        var (_, b) = Quickstart();
        var (_, c) = Quickstart();
        var ten = ColonyImpact.Run(a, new ColonyImpactSpec("10 m", 10, 17000, 0, 0), new ColonyImpactOptions { CaptureReplay = false });
        var fifty = ColonyImpact.Run(b, new ColonyImpactSpec("50 m", 50, 17000, 0, 0), new ColonyImpactOptions { CaptureReplay = false });
        var big = ColonyImpact.Run(c, new ColonyImpactSpec("200 m", 200, 17000, 0, 0), new ColonyImpactOptions { CaptureReplay = false });
        foreach (var o in new[] { ten, fifty, big })
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{o.Spec.Name}: burst {o.Entry!.BurstAltitudeM / 1000:0.0} km, DamageSim3D given {o.Entry.Effective.RockDiameterM:0.#} m at {o.Entry.Effective.SpeedMs / 1000:0.00} km/s ({o.Entry.Effective.EnergyJ / ColonyImpact.JPerMt:0.###} Mt, was {o.Spec.EnergyJ / ColonyImpact.JPerMt:0.###}); crater {o.Crater.RadiusM:0} m; {o.InstallationsDestroyed} destroyed, {o.Killed} killed"));
        Assert.That(ten.Entry!.AirBurst && ten.Entry.BurstAltitudeM > 25_000, Is.True, "a 10 m stony rock bursts high");
        Assert.That(ten.InstallationsDestroyed, Is.EqualTo(0));
        Assert.That(fifty.Entry!.AirBurst, Is.True, "a 50 m stony rock bursts too, lower");
        Assert.That(fifty.Crater.RadiusM, Is.EqualTo(0), "an air burst digs no crater");
        Assert.That(fifty.InstallationsDestroyed, Is.GreaterThan(0), "but its blast still flattens much of the colony under it");
        // The fates keep the distance along the ground (DamageSim3D was given the slant distance from the burst).
        Assert.That(fifty.Fates.Max(f => f.DistanceM), Is.LessThan(fifty.Entry.BurstAltitudeM));
        Assert.That(big.Entry!.AirBurst, Is.False, "a 200 m rock reaches the ground");
        Assert.That(big.Entry.Effective.SpeedMs, Is.LessThan(17000));
        Assert.That(big.Crater.RadiusM, Is.GreaterThan(0));
    }
}

/// <summary>The colony impact runs of the report: 10, 50 and 200 m rocks on the quickstart colony and a near miss (DamageSim3D's colony model). Explicit. Writes CI_OUT/results.md.</summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class ColonyImpactRun
{
    [Test, Explicit, Category("Slow")]
    public void Rocks()
    {
        string outDir = Environment.GetEnvironmentVariable("CI_OUT") ?? Path.Combine(Path.GetTempPath(), "colony-impact");
        Directory.CreateDirectory(outDir);
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var table = new StringBuilder();
        table.AppendLine("| Rock | Energy | Crater (destroying radius) | Transient / final diameter | Light / medium / heavy half destroyed by blast | 3rd-degree burns | Destroyed | Damaged | Killed |");
        table.AppendLine("|---|---|---|---|---|---|---|---|---|");
        var details = new StringBuilder();
        var probe = ColonyImpactTests.Quickstart();
        double edge = ColonySite3DBuilder.Build(probe.Colony).MaxX;
        foreach (var spec in ColonyImpactTiming.Specs(edge))
        {
            var (game, colony) = ColonyImpactTests.Quickstart();
            var o = ColonyImpact.Run(colony, spec);
            var r = o.Radii;
            table.AppendLine(FormattableString.Invariant(
                $"| {spec.Name} | {spec.EnergyJ:0.00e0} J ({spec.EnergyJ / ColonyImpact.JPerMt:0.###} Mt) | {o.Crater.RadiusM:0} m | {o.Crater.TransientDiameterM:0} / {o.Crater.FinalDiameterM:0} m | {r.LightStructuresDestroyedM:0} / {r.MediumStructuresDestroyedM:0} / {r.HeavyStructuresDestroyedM:0} m | {r.ThirdDegreeBurnsM:0} m | {o.InstallationsDestroyed} | {o.InstallationsDamaged} | {o.Killed:N0} of {o.Population:N0} |"));
            details.AppendLine($"## {spec.Name}");
            details.AppendLine();
            details.AppendLine("| Facility | Installations | Hardness | Cover | Distance | Health | Destroyed | Cause | Overpressure | Heat | Mercalli | Ejecta | People | Killed |");
            details.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var f in o.Fates.OrderBy(f => f.DistanceM))
                details.AppendLine(string.Create(ci,
                    $"| {f.Name} | {f.SlotIds.Count} | {f.Hardness} | {f.BurialM:0} m | {f.DistanceM:0} m | {f.HealthBefore:0.00} → {f.HealthAfter:0.00} | {f.Destroyed} | {f.Cause} | {f.OverpressurePa / 1000:0.#} kPa | {f.ThermalJPerM2 / 1e6:0.##} MJ/m² | {f.Mercalli:0.0} | {f.EjectaM:0.###} m | {f.People:N0} | {f.Killed:N0} |"));
            details.AppendLine();
            TestContext.Out.WriteLine($"{spec.Name}: crater {o.Crater}, destroyed {o.InstallationsDestroyed}, killed {o.Killed}, {o.Timings}");
        }
        File.WriteAllText(Path.Combine(outDir, "results.md"), "# Colony impact runs (DamageSim3D colony model)\n\n" + table + "\n" + details);
    }
}
