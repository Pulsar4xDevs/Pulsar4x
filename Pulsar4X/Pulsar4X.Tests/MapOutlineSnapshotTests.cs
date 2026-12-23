using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The snapshot carries what the map needs to draw true-scale outlines: each ship's design hull outline (shared per
/// design, so projections compare equal) and each missile's body size and design plan (outline, seams, nozzle), shared per design. Uses the Sol Flashpoint fight at Ceres.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MapOutlineSnapshotTests
{
    [Test, Timeout(600_000)]
    public void ShipsCarryTheirHullOutline_AndMissilesTheirBodySize()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        var medina = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        var projector = new Pulsar4X.Engine.Api.GameProjector(game);

        game.TimePulse.TimeStep(start.AddSeconds(5));
        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);

        var first = projector.ProjectSystem(system, medina.FactionOwnerID);
        var second = projector.ProjectSystem(system, medina.FactionOwnerID);

        var ships = first.Entities.Where(e => e.HasView<ShipView>()).ToList();
        Assert.That(ships, Is.Not.Empty);
        foreach (var ship in ships)
        {
            var view = ship.GetView<ShipView>()!;
            Assert.That(view.HullOutlineM, Is.Not.Null, $"ship {ship.Id} {view.DesignName} ({ship.Relation}) has a hull outline");
            Assert.That(view.HullOutlineM!.Count, Is.GreaterThanOrEqualTo(6));
            Assert.That(view.HullOutlineM.Count % 2, Is.EqualTo(0), "flat x,y pairs");
            Assert.That(view.HullLengthM, Is.GreaterThan(1), "metres, true scale");
            Assert.That(view.HullWidthM, Is.GreaterThan(0.5));
            var again = second.Entities.Single(e => e.Id == ship.Id).GetView<ShipView>()!;
            Assert.That(ReferenceEquals(view.HullOutlineM, again.HullOutlineM), Is.True, "the outline array is shared across projections");
        }
        TestContext.Out.WriteLine(string.Join(", ", ships.Select(s => s.GetView<ShipView>()!).Select(v => $"{v.DesignName} {v.HullLengthM:F1}x{v.HullWidthM:F1} m")));

        // External parts: shared per design, only from surface, external or straddling slots, and a straddler only outside the hull.
        var data = game.StartingGameData;
        int withParts = 0;
        foreach (var entity in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
        {
            var snap = first.Entities.SingleOrDefault(e => e.Id == entity.Id);
            var view = snap?.GetView<ShipView>();
            if (view == null)
                continue;
            if (!entity.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            Assert.That(view.ExternalParts, Is.Not.Null, $"{view.DesignName} has a layout, so a parts list");
            var again = second.Entities.Single(e => e.Id == entity.Id).GetView<ShipView>()!;
            Assert.That(ReferenceEquals(view.ExternalParts, again.ExternalParts), Is.True, "the parts array is shared across projections");
            var twin = first.Entities.Where(e => e.Id != entity.Id && e.GetView<ShipView>() is { } v && v.HullOutlineM == view.HullOutlineM)
                .Select(e => e.GetView<ShipView>()!).FirstOrDefault();
            if (twin != null)
                Assert.That(ReferenceEquals(view.ExternalParts, twin.ExternalParts), Is.True, "ships of one design share the parts array");
            if (view.ExternalParts!.Count > 0)
                withParts++;

            var inputs = ShipDesignLayout.SlotInputs(design, data).ToDictionary(i => i.SlotId);
            var exposed = design.Layout!.Slots.Where(s => LayoutRules.ClassifyKind(inputs[s.SlotId]) != LayoutMountKind.Internal).ToList();
            var hull = view.HullOutlineM!.ToArray();
            var mesh = Pulsar4X.Client.Rendering.HullMesh.Build(hull);
            Assert.That(mesh.Strips && mesh.Indices.Length > 0, Is.True, $"{view.DesignName}: the hull is shaded in cross-section strips");
            var protruding = new System.Collections.Generic.HashSet<string>();
            foreach (var part in view.ExternalParts)
            {
                var (minX, minY, maxX, maxY) = Pulsar4X.Client.Rendering.Polygon.Bounds(part.PolygonM);
                Assert.That(exposed.Any(s => minX >= s.RectM.MinX - 1e-6 && maxX <= s.RectM.MaxX + 1e-6 && minY >= s.RectM.MinY - 1e-6 && maxY <= s.RectM.MaxY + 1e-6),
                    Is.True, $"{view.DesignName}: a {part.Kind} part lies within a non-internal slot");
                if (part.OverHull)
                    continue;
                // The outer part of a straddler: a corner is outside the hull (even-odd along the line through it).
                for (int i = 0; i < part.PolygonM.Length; i += 2)
                    if (Pulsar4X.Client.Rendering.Polygon.CrossingsAlongY(hull, part.PolygonM[i + 1]).Count(x => x < part.PolygonM[i]) % 2 == 0)
                        protruding.Add(part.SlotId!);
            }
            // One zone may lie inside: a part is cut off flat where the armour crosses it, and a nose slopes.
            foreach (var part in view.ExternalParts.Where(p => !p.OverHull))
                Assert.That(protruding, Does.Contain(part.SlotId), $"{view.DesignName}: {part.SlotId} protrudes");
            TestContext.Out.WriteLine($"{view.DesignName}: {view.ExternalParts.Count} parts ({string.Join(", ", view.ExternalParts.GroupBy(p => (p.Kind, p.OverHull)).Select(g => $"{g.Key.Kind}{(g.Key.OverHull ? " over" : "")} x{g.Count()}"))})");
        }
        Assert.That(withParts, Is.GreaterThan(0), "some ship shows external parts");

        var missiles = first.Entities.Where(e => e.HasView<ProjectileView>()).ToList();
        Assert.That(missiles, Is.Not.Empty, "Medina launched missiles");
        foreach (var m in missiles)
        {
            var p = m.GetView<ProjectileView>()!;
            Assert.That(p.BodyLengthM, Is.GreaterThan(0.1));
            Assert.That(p.BodyRadiusM, Is.GreaterThan(0.01));

            // The design's plan, like a ship's: casing outline at the body's true size, seams and outside parts, shared per design.
            Assert.That(p.BodyOutlineM, Is.Not.Null, $"missile {m.Id} carries its design's outline");
            var (length, width) = Pulsar4X.Client.Rendering.TrueScaleOutline.Extent(p.BodyOutlineM!.ToArray());
            Assert.That(length, Is.EqualTo(p.BodyLengthM).Within(1e-9));
            Assert.That(width, Is.EqualTo(2 * p.BodyRadiusM).Within(1e-9));
            Assert.That(p.SectionSeamsM, Is.Not.Null);
            Assert.That(p.ExternalParts, Is.Not.Null);
            Assert.That(p.ExternalParts!.Any(part => part.Kind == ExternalPartKind.Engine), Is.True, "the engine nozzle shows");
            var again = second.Entities.Single(e => e.Id == m.Id).GetView<ProjectileView>()!;
            Assert.That(ReferenceEquals(p.BodyOutlineM, again.BodyOutlineM) && ReferenceEquals(p.ExternalParts, again.ExternalParts), Is.True,
                "the plan is shared across projections");
            Assert.That(again, Is.EqualTo(p), "an unchanged missile projects equal");
        }
        // Missiles of one design (one owner, one name) share one outline array.
        foreach (var group in missiles.GroupBy(m => (m.FactionId, m.GetView<NameView>()?.Name)))
            Assert.That(group.Select(m => m.GetView<ProjectileView>()!.BodyOutlineM).Distinct().Count(), Is.EqualTo(1), $"{group.Key}");
    }
}
