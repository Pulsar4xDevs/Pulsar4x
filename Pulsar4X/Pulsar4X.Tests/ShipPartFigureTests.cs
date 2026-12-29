using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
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
}
