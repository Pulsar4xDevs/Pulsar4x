using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Tests;

/// <summary>The figures that ship parts are drawn as (<see cref="ShipPartFigures"/>), for every part of the stock factions.</summary>
[TestFixture]
public class ShipPartFigureTests
{
    static List<(string Name, IReadOnlyList<ReplaySolid3D> Solids)> _parts = new();

    [OneTimeSetUp]
    public void StockParts()
    {
        _parts = new[] { "Pulsar4x.Scenario.WarpTechStart", "Pulsar4x.Scenario.ExpanseFlashpoint" }.SelectMany(scenario =>
        {
            var created = GameSetup.NewFromScenario("Data", scenario, 12345);
            var data = created.Game.StartingGameData;
            return created.Faction.Blob<FactionInfoDB>().ComponentDesigns.Values
                .Where(d => d.ComponentMountType.HasFlag(ComponentMountType.ShipComponent) && !HullParts.IsSection(d))
                .Select(d => (d.Name, HullShipModel.SolidsOf(d, data)));
        }).Where(p => p.Item2.Count > 0).ToList();
    }

    [Test]
    public void EveryStockShipPart_HasItsFigure()
    {
        // A zone that gets a new name in a template falls back to plain boxes: this says so.
        var plain = _parts.Where(p => ShipPartFigures.Of(p.Solids, true, new()) == null && p.Solids.All(s => ShipPartFigures.PaintOf(s.Solid) == null)).Select(p => p.Name);
        Assert.That(plain.Distinct(), Is.Empty);
    }

    [Test]
    public void AFigure_StaysInItsPartsOwnBox([Values] bool fine)
    {
        Assert.Multiple(() =>
        {
            foreach (var (name, solids) in _parts)
            {
                if (ShipPartFigures.Of(solids, fine, new()) is not { } placed)
                    continue;
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                foreach (var z in solids.Select(s => s.Solid))
                {
                    var (axis, across, up) = ZoneSolids.Frame(z);
                    Vector3 Along(Vec3d way, double size) => new Vector3((float)Math.Abs(way.X), (float)Math.Abs(way.Y), (float)Math.Abs(way.Z)) * (float)(size / 2);
                    var half = Along(axis, z.LengthM) + Along(across, z.WidthM) + Along(up, z.HeightM) + new Vector3(0.002f);
                    var centre = new Vector3((float)z.CenterM.X, (float)z.CenterM.Y, (float)z.CenterM.Z);
                    min = Vector3.Min(min, centre - half);
                    max = Vector3.Max(max, centre + half);
                }
                var points = Enumerable.Range(0, placed.Figure.Points.Length).Select(placed.Point).ToList();
                Assert.That(points.All(p => Vector3.Max(p, max) == max && Vector3.Min(p, min) == min), Is.True, name);
                Assert.That(placed.Figure.Normals.All(n => Math.Abs(n.Length() - 1) < 1e-3f), Is.True, name + ": normals");
                Assert.That(placed.Figure.Triangles, Has.Length.InRange(50, 8000), name);
            }
        });
    }

    [Test]
    public void PartsOfOneShape_ShareOneFigure()
    {
        var (_, solids) = _parts.First(p => p.Solids.Any(s => s.Solid.ZoneId == "nozzle"));
        var moved = solids.Select(s => s with { Solid = s.Solid with { CenterM = s.Solid.CenterM + new Vec3d(30, -4, 2) } }).ToList();
        var here = ShipPartFigures.Of(solids, true, new())!.Value;
        var there = ShipPartFigures.Of(moved, true, new())!.Value;
        Assert.That(there.Figure, Is.SameAs(here.Figure));
        Assert.That((there.Point(0) - here.Point(0) - new Vector3(30, -4, 2)).Length(), Is.LessThan(1e-3f));
    }

    /// <summary>
    /// The map's near model draws every part that has a figure in the designer as that same figure, in the designer's colours: ships
    /// with no armour, the outside parts of armoured ones, and ships built from hull sections.
    /// </summary>
    [TestCase("Pulsar4x.Scenario.EarlyTech")]
    [TestCase("Pulsar4x.Scenario.WarpTechStart")]
    public void TheNearMapModel_DrawsEachPartAsTheDesignerDoes(string scenario)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var sections = info.ComponentDesigns.Values.Where(HullParts.IsSection).ToList();
        int checkedParts = 0;
        var categories = new HashSet<string>();
        Assert.Multiple(() =>
        {
            foreach (var stock in info.ShipDesigns.Values.Where(d => d.IsValid && !d.Station && d.Hull == null).ToList())
            {
                var bare = new Pulsar4X.Ships.ShipDesign(info, stock.Name, stock.Components, (stock.Armor.type, 0f));
                var armoured = new Pulsar4X.Ships.ShipDesign(info, stock.Name, stock.Components, (stock.Armor.type, 3f));
                foreach (var design in new[] { bare, armoured })
                {
                    design.GetOrCreateLayout(data);
                    var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);
                    var shown = Pulsar4X.Ships.ShipDesignLayout.SlotInputs(design, data)
                        .Where(s => design.IsUnarmoured || Pulsar4X.Ships.Layout.LayoutRules.ClassifyKind(s) != Pulsar4X.Ships.Layout.LayoutMountKind.Internal)
                        .Select(s => s.SlotId).ToHashSet();
                    Check(design, model, shown, design.IsUnarmoured ? 0.5 : 0);
                }

                var spec = HullEdits.Enclose(stock.Components, sections, data);
                if (HullAssembly.Build(spec, id => info.ComponentDesigns.GetValueOrDefault(id), data, out _) is not { } assembly)
                    continue;
                var rows = stock.Components.Concat(assembly.Sections.GroupBy(p => p.Design.UniqueID).Select(g => (g.First().Design, g.Count()))).ToList();
                var hull = new Pulsar4X.Ships.ShipDesign(info, stock.Name, rows, (stock.Armor.type, 3f)) { Hull = spec, Layout = null };
                hull.Initialise(info);
                var layout = hull.GetOrCreateLayout(data);
                var parts = layout.Slots.Select(s => (Slot: s, Part: hull.Components.First(c => c.design.UniqueID == s.ComponentDesignId).design)).ToList();
                var modules = parts.Select(p => HullShipModel.Module(p.Slot.SlotId, p.Part, HullPose.Of(p.Slot.Pose), HullParts.SizeOf(p.Part, data), p.Slot.Fit, data)).ToList();
                var seen = parts.Where(p => p.Slot.Fit is not { Stowed: true } && !HullParts.IsSection(p.Part)).Select(p => p.Slot.SlotId).ToHashSet();
                Check(hull, new ReplayModel3D(new List<Vec3d>(), new List<ReplayPlate3D>(), modules, 0, 0, 0), seen, 0.3);
            }
        });
        Assert.That(checkedParts, Is.GreaterThan(10));
        Assert.That(categories, Is.SupersetOf(new[] { "Engine", "FuelTank", "Bridge", "Reactor" }));

        void Check(Pulsar4X.Ships.ShipDesign design, ReplayModel3D model, HashSet<string> shown, double share)
        {
            var mesh = ShipMapModels.Of(design, data)!.Fine;
            Assert.That(mesh.Colours, Has.Length.EqualTo(mesh.TriangleCount), design.Name);
            var drawn = new HashSet<(Vector3, uint)>();
            for (int t = 0; t < mesh.TriangleCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = 3 * mesh.Triangles[3 * t + k];
                    drawn.Add((new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]), mesh.Colours![t] & 0xFFFFFF));
                }
            var designer = new Pulsar4X.Client.XRayRenderer();
            for (int i = 0; i < model.Modules.Count; i++)
            {
                var module = model.Modules[i];
                if (!shown.Contains(module.SlotId) || module.Solids == null || ShipPartFigures.Of(module.Solids, true, new()) is not { } placed)
                    continue;
                var (points, tris, _) = designer.MeshOf(model, i, new Pulsar4X.Client.XRayOptions())!.Value;
                var side = Pulsar4X.Client.XRayRenderer.CategoryColour(module.Category);
                var paints = placed.Figure.Paints;
                int first = tris.Length - paints.Length, found = 0;
                for (int t = 0; t < paints.Length; t++)
                {
                    var c = ShipPartFigures.Colour(paints[t], side);
                    uint rgb = MeshColour.Of(c.X, c.Y, c.Z, 0);
                    var (a, b, d) = tris[first + t];
                    if (drawn.Contains((points[a], rgb)) && drawn.Contains((points[b], rgb)) && drawn.Contains((points[d], rgb)))
                        found++;
                }
                // What is inside the hull or another part is left out of the map's model.
                if (share == 0 && found == 0 && !Outside(model, module))
                    continue;
                Assert.That(found, Is.GreaterThan(share * paints.Length), $"{design.Name}: {module.SlotId} is drawn as its figure on the map");
                checkedParts++;
                categories.Add(module.Category);
            }
        }
    }

    /// <summary>
    /// Item 47 R2: the Command Room, the Hardened Command Room and the crew quarters, on a stock ship with no armour, where every part shows:
    /// the map's near model draws each as the designer's figure, corner for corner and in the designer's colours. Their skin is sorted
    /// behind the windows on it (<see cref="MeshColour.Backed"/>), and the windows are not. With armour only the Command Room's
    /// raised cab shows (item 47 R5), and the hardened room, inside, does not.
    /// </summary>
    [TestCase("ship-command")]
    [TestCase("ship-command-hardened")]
    [TestCase("crew-quarters")]
    public void TheBridges_AndTheCrewQuarters_AreDrawnOnTheMapAsInTheDesigner(string templateId)
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var part = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(created.Faction, info.Data, new Pulsar4X.Blueprints.ComponentDesignBlueprint
        {
            UniqueID = "drift-" + templateId, Name = templateId, TemplateId = templateId,
            Properties = new List<Pulsar4X.Blueprints.ComponentDesignBlueprint.Property>(),
        });
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        var rows = stock.Components.Where(c => c.design.TemplateID != "ship-command" || templateId == "crew-quarters").Append((part, 1)).ToList();
        foreach (float armour in new[] { 0f, 3f })
        {
            var design = new Pulsar4X.Ships.ShipDesign(info, "drift " + templateId, rows, (stock.Armor.type, armour));
            design.GetOrCreateLayout(data);
            var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);
            string slot = Pulsar4X.Ships.ShipFactory.SlotIdFor(design.Components, design.Components.FindIndex(c => c.design == part), 0);
            int index = model.Modules.ToList().FindIndex(m => m.SlotId == slot);
            var module = model.Modules[index];
            var placed = ShipPartFigures.Of(module.Solids!, true, new());
            Assert.That(placed, Is.Not.Null, templateId + " has its figure");
            var mesh = ShipMapModels.Of(design, data)!.Fine;
            var drawn = new HashSet<(Vector3, uint)>();
            for (int t = 0; t < mesh.TriangleCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    int v = 3 * mesh.Triangles[3 * t + k];
                    drawn.Add((new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]), mesh.Colours![t] & 0xFFFFFF));
                }
            var (points, tris, _) = new Pulsar4X.Client.XRayRenderer().MeshOf(model, index, new Pulsar4X.Client.XRayOptions())!.Value;
            var side = Pulsar4X.Client.XRayRenderer.CategoryColour(module.Category);
            var paints = placed!.Value.Figure.Paints;
            int first = tris.Length - paints.Length, found = 0;
            for (int t = 0; t < paints.Length; t++)
            {
                var c = ShipPartFigures.Colour(paints[t], side);
                uint rgb = MeshColour.Of(c.X, c.Y, c.Z, 0);
                var (a, b, d) = tris[first + t];
                if (drawn.Contains((points[a], rgb)) && drawn.Contains((points[b], rgb)) && drawn.Contains((points[d], rgb)))
                    found++;
            }
            if (armour == 0)
            {
                Assert.That(found, Is.GreaterThan(0.8 * paints.Length), $"{templateId}: drawn on the map as in the designer");
                var lit = ShipPartFigures.Colour(ShipPartPaint.Lit, side);
                uint litRgb = MeshColour.Of(lit.X, lit.Y, lit.Z, 0);
                Assert.That(Enumerable.Range(0, mesh.TriangleCount).Any(t => MeshColour.IsBacked(mesh.Colours![t]) && MeshColour.Face(mesh.Colours[t]) == MeshColour.Body), templateId + ": skin sorted behind its detail");
                Assert.That(Enumerable.Range(0, mesh.TriangleCount).Where(t => (mesh.Colours![t] & 0xFFFFFF) == litRgb).All(t => !MeshColour.IsBacked(mesh.Colours![t])), templateId + ": its windows are not");
            }
            else if (templateId == "ship-command")
            {
                // Item 47 R5: the shared hull wraps the lower block; only the raised cab shows.
                Assert.That(found, Is.GreaterThan(0), "the Command Room's raised cab shows above the hull");
                Assert.That(found, Is.LessThan(0.8 * paints.Length), "the Command Room's lower block is hidden under the hull");
            }
            else if (templateId == "ship-command-hardened")
                Assert.That(found, Is.EqualTo(0), "the Hardened Command Room is inside the hull");
        }
    }

    /// <summary>
    /// Item 47 R3: the Command Room may sit on top of the hull (dorsal) but not under it. Dorsal, on the armoured stock Freighter, it lies
    /// flat clear above the hull, its tower up, with no layout error; the hull wraps its lower block and the map draws its raised cab.
    /// </summary>
    [Test]
    public void TheCommandRoom_MountsDorsal_NotVentral()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var stock = info.ShipDesigns.Values.Single(d => d.Name == "Freighter");
        var design = new Pulsar4X.Ships.ShipDesign(info, "dorsal bridge", stock.Components, (stock.Armor.type, 3f));
        design.GetOrCreateLayout(data);
        int row = design.Components.FindIndex(c => c.design.TemplateID == "ship-command");
        string slot = Pulsar4X.Ships.ShipFactory.SlotIdFor(design.Components, row, 0);
        Assert.That(Pulsar4X.Ships.ShipDesignLayout.SetSpineMount(design, slot, Pulsar4X.Ships.Layout.SpineMount.Ventral, data), Is.False, "not under the hull");
        Assert.That(Pulsar4X.Ships.ShipDesignLayout.SetSpineMount(design, slot, Pulsar4X.Ships.Layout.SpineMount.Dorsal, data), Is.True, "on top of it");
        var placed = design.Layout!.Find(slot)!;
        Assert.That(placed.Spine, Is.EqualTo(Pulsar4X.Ships.Layout.SpineMount.Dorsal));
        Assert.That(design.ValidateLayout(data).Errors.Where(e => e.SlotId == slot), Is.Empty, string.Join("\n", design.LayoutProblems(data)));

        var model = DesignModel3D.From(ShipSceneBuilder.BuildForDesign(design, data)!);
        int index = model.Modules.ToList().FindIndex(m => m.SlotId == slot);
        var module = model.Modules[index];
        // Clear of the hull is the layout's own check (no error above); here it stands on top, not through the hull.
        Assert.That(module.Min.Z, Is.GreaterThan(0.5 * model.Vertices.Max(v => v.Z)), "on top of the hull");
        var deck = module.Solids!.First(s => s.Solid.ZoneId == "observation-deck").Solid;
        var (axis, _, up) = ZoneSolids.Frame(deck);
        Assert.That(Math.Abs(axis.X), Is.GreaterThan(0.99), "lying along the ship");
        Assert.That(up.Z, Is.GreaterThan(0.99), "its tower up");

        var figure = ShipPartFigures.Of(module.Solids!, true, new())!.Value;
        var mesh = ShipMapModels.Of(design, data)!.Fine;
        var drawn = new HashSet<(Vector3, uint)>();
        for (int t = 0; t < mesh.TriangleCount; t++)
            for (int k = 0; k < 3; k++)
            {
                int v = 3 * mesh.Triangles[3 * t + k];
                drawn.Add((new Vector3(mesh.Points[v], mesh.Points[v + 1], mesh.Points[v + 2]), mesh.Colours![t] & 0xFFFFFF));
            }
        var (points, tris, _) = new Pulsar4X.Client.XRayRenderer().MeshOf(model, index, new Pulsar4X.Client.XRayOptions())!.Value;
        var side = Pulsar4X.Client.XRayRenderer.CategoryColour(module.Category);
        var paints = figure.Figure.Paints;
        int first = tris.Length - paints.Length, found = 0;
        for (int t = 0; t < paints.Length; t++)
        {
            var c = ShipPartFigures.Colour(paints[t], side);
            uint rgb = MeshColour.Of(c.X, c.Y, c.Z, 0);
            var (a, b, d) = tris[first + t];
            if (drawn.Contains((points[a], rgb)) && drawn.Contains((points[b], rgb)) && drawn.Contains((points[d], rgb)))
                found++;
        }
        Assert.That(found, Is.GreaterThan(0), "the map draws the dorsal Command Room's raised cab");
        Assert.That(found, Is.LessThan(0.8 * paints.Length), "the map hides the dorsal Command Room's lower block under the hull");
    }

    // Whether an outside part of an armoured ship reaches clear of the hull's box.
    static bool Outside(ReplayModel3D model, ReplayModule3D module)
        => module.Min.X < model.Vertices.Min(v => v.X) - 0.1 || module.Max.X > model.Vertices.Max(v => v.X) + 0.1
            || module.Max.Y > model.Vertices.Max(v => v.Y) + 0.1 || module.Min.Y < model.Vertices.Min(v => v.Y) - 0.1;
}
