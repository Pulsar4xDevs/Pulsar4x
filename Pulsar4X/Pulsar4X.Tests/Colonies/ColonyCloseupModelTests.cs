using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// The map's close-up of a colony (<see cref="ColonyGroundPatchBuilder"/>) and every other 3D view of a facility (<see cref="ColonySite3DBuilder"/>:
/// the designer, the 3D layout, a siege) are of the same building, on the plot the layout reserves for it.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class ColonyCloseupModelTests
{
    ModDataStore _store = null!;
    readonly List<ComponentDesign> _designs = new();

    [OneTimeSetUp]
    public void EveryStockFacility()
    {
        _store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", _store);
        new ModLoader().LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", _store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, _store);
        var faction = FactionFactory.CreateBasicFaction(game, "Closeup", "CU", 0);
        var data = faction.GetDataBlob<FactionInfoDB>().Data;
        foreach (var good in data.LockedCargoGoods.GetAll().Values.Select(cargo => cargo.UniqueID).ToList())
            data.Unlock(good);
        ComponentDesigner.StartResearched = true;
        try
        {
            foreach (var blueprint in _store.ComponentDesigns.Values)
                if (_store.ComponentTemplates.TryGetValue(blueprint.TemplateId, out var template) && template.MountType.HasFlag(ComponentMountType.PlanetInstallation)
                    && !template.MountType.HasFlag(ComponentMountType.ShipComponent))
                {
                    data.Unlock(blueprint.TemplateId);
                    _designs.Add(ComponentDesignFromJson.Create(faction, data, blueprint));
                }
        }
        finally { ComponentDesigner.StartResearched = false; }
    }

    // Level ground, 8 by 8 km, the site in its middle.
    static ColonyGroundView Level()
    {
        const int side = 160, cells = side * side;
        return new ColonyGroundView(new GroundMapView(side, side, 50, new float[cells], new float[cells], Enumerable.Repeat(Api.Surfaces.SurfaceKind.Lowland, cells).ToArray(),
            new float[cells], new int[cells], new int[cells]), 80.5 * 50, 80.5 * 50, "level");
    }

    [Test]
    public void EveryStockFacility_IsInTheCloseUp_TheSizeItsModelIs()
    {
        Assert.That(_designs, Has.Count.GreaterThan(30));
        var ground = Level();
        const double turn = 0.5;
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        Assert.Multiple(() =>
        {
            foreach (var design in _designs)
            {
                var footprint = FacilityFootprints.Of(design, _store);
                // The ones no plot of a colony can hold are not on the map (reported by the layout as too large).
                if (Math.Max(footprint.LengthM, footprint.WidthM) > 3000)
                    continue;
                var model = ColonySite3DBuilder.Facility(design, FacilityFootprints.ShapeOf(design, _store), footprint, _store);
                var pieces = model.Pieces.Where(p => p.Max.Z > 0).ToList();
                var size = FacilityPlot.Of(footprint);
                var plot = new RotatedRect(new Ships.Layout.Vec2(60, -40), size.LengthM, size.WidthM, turn);
                var stands = size.On(plot);

                var layout = new ColonyLayout(footprint.LengthM, footprint.WidthM, new[] { model.Layout.Lots[0] });
                var view = ColonyLayoutViews.Of(layout, _store) with
                {
                    Saved = new ColonySavedLayoutView(1, new List<ColonyPlotView>
                    {
                        new("p", "Built", "x", null, "i", design.UniqueID, new(plot.Centre.X, plot.Centre.Y), plot.Length, plot.Width, turn, new(stands.Centre.X, stands.Centre.Y), stands.Length, stands.Width),
                    }, new List<ColonyWayView>(), new List<ColonyWaterLineView>(), new List<ColonyOutlineView>()),
                };
                var patch = ColonyGroundPatchBuilder.Build(view, null, ground);

                // What stands on the plot, along and across the building from its middle.
                double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue, top = 0;
                var m = patch.Mesh;
                for (int i = 3 * (patch.GroundTriangles + patch.WayTriangles); i < m.Triangles.Length; i++)
                {
                    int at = 3 * m.Triangles[i];
                    double up = m.Points[at + 2] - ColonyGroundPatchBuilder.ApronHeightM;
                    // Not the paving and the pits, which are flat; a heap's foot is on the ground but its sides are not.
                    int face = i - i % 3;
                    if (Enumerable.Range(face, 3).Max(k => (double)m.Points[3 * m.Triangles[k] + 2]) - ColonyGroundPatchBuilder.ApronHeightM < 0.05)
                        continue;
                    double dx = m.Points[at] - stands.Centre.X, dy = m.Points[at + 1] - stands.Centre.Y, x = dx * cos + dy * sin, y = dy * cos - dx * sin;
                    (minX, maxX, minY, maxY, top) = (Math.Min(minX, x), Math.Max(maxX, x), Math.Min(minY, y), Math.Max(maxY, y), Math.Max(top, up));
                }
                string name = design.UniqueID;
                Assert.That(pieces, Is.Not.Empty, name + " has a model");
                Assert.That(top, Is.EqualTo(pieces.Max(p => p.Max.Z)).Within(0.1), name + ": height");
                Assert.That(minX, Is.EqualTo(pieces.Min(p => p.Min.X)).Within(Tolerance(footprint.LengthM)), name + ": west end");
                Assert.That(maxX, Is.EqualTo(pieces.Max(p => p.Max.X)).Within(Tolerance(footprint.LengthM)), name + ": east end");
                Assert.That(minY, Is.EqualTo(pieces.Min(p => p.Min.Y)).Within(Tolerance(footprint.WidthM)), name + ": front");
                Assert.That(maxY, Is.EqualTo(pieces.Max(p => p.Max.Y)).Within(Tolerance(footprint.WidthM)), name + ": back");
                Assert.That(maxX - minX <= stands.Length + 0.1 && maxY - minY <= stands.Width + 0.1, name + " is inside the footprint its plot was reserved for");
            }
        });

        // A round piece is drawn with ten or fourteen sides, whose corners do not all reach the box round it.
        static double Tolerance(double side) => 0.05 + 0.03 * side;
    }
}
