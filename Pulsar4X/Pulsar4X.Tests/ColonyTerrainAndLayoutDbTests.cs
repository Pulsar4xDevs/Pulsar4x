using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>Item 64 round 3, slice 2: the colony's terrain (<see cref="ColonyTerrain"/>) and its saved layout (<see cref="ColonyLayoutDB"/>).</summary>
[TestFixture]
public class ColonyTerrainAndLayoutDbTests
{
    static BodySurface Earth => ColonyGroundPatchTests.Earth;

    /// <summary>The first Lowland site on Earth (in a fixed order) whose colony terrain has a river and a lake.</summary>
    static readonly Lazy<(double Lat, double Lon, ColonyTerrain Terrain)> RiverSite = new(() =>
    {
        foreach (int i in Enumerable.Range(0, 4000))
        {
            var p = BodySurface.FibonacciPoint(i * 1597 % 4000, 4000);
            double lat = Math.Round(Math.Asin(p.z) * 180 / Math.PI, 2), lon = Math.Round(Math.Atan2(p.y, p.x) * 180 / Math.PI, 2);
            if (Earth.Sample(lat, lon).Kind != SurfaceKind.Lowland)
                continue;
            var t = ColonyTerrain.Generate(Earth, lat, lon, ColonyGroundPatchTests.ClashRules.Value);
            if (t.Rivers.Any(r => r.Kind == TerrainWater.River) && t.Water.Contains(TerrainWater.Lake))
                return (lat, lon, t);
        }
        throw new InvalidOperationException("no site on Earth with a river and a lake");
    });

    static JsonSerializerSettings SaveSettings() => new()
    {
        PreserveReferencesHandling = PreserveReferencesHandling.Objects,
        TypeNameHandling = TypeNameHandling.Objects,
        ContractResolver = new NonPublicResolver(),
    };

    static void AssertSameTerrain(ColonyTerrain a, ColonyTerrain b)
    {
        Assert.That((b.Source, b.Frame, b.CellM, b.Columns, b.Rows), Is.EqualTo((a.Source, a.Frame, a.CellM, a.Columns, a.Rows)));
        Assert.That(b.HeightsM, Is.EqualTo(a.HeightsM));
        Assert.That(b.Ground, Is.EqualTo(a.Ground));
        Assert.That(b.Water, Is.EqualTo(a.Water));
        Assert.That(b.Ways, Is.EqualTo(a.Ways));
        Assert.That(JToken.DeepEquals(JToken.FromObject(b.Rivers), JToken.FromObject(a.Rivers)), Is.True, "rivers");
        Assert.That(JToken.DeepEquals(JToken.FromObject(b.RegionalRoads), JToken.FromObject(a.RegionalRoads)), Is.True, "regional roads");
    }

    // A terrain of 10 m cells, 160 by 120, the site at (800, 600) on it, so buildable from -500 to 500 east and -300 to 300 north;
    // heights from a function of the terrain-map point, water by cell.
    static ColonyTerrain Fixture(Func<double, double, double>? height = null, Func<int, int, TerrainWater>? water = null)
    {
        const int columns = 160, rows = 120;
        const double cell = 10;
        var heights = new float[columns * rows];
        var ground = new SurfaceKind[columns * rows];
        var wet = new TerrainWater[columns * rows];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                int i = r * columns + c;
                heights[i] = (float)(height?.Invoke((c + 0.5) * cell, (r + 0.5) * cell) ?? 0);
                wet[i] = water?.Invoke(c, r) ?? TerrainWater.None;
                ground[i] = wet[i] switch { TerrainWater.None => SurfaceKind.Lowland, TerrainWater.Frozen => SurfaceKind.SeaIce, TerrainWater.Lava => SurfaceKind.Lava, _ => SurfaceKind.Ocean };
            }
        return new ColonyTerrain("test", new ColonyFrame(null, null, new Vec2(800, 600)), cell, columns, rows, heights, ground, wet, new GroundWay[columns * rows]);
    }

    // ----- terrain -----

    [Test]
    public void TheSameSite_GivesTheSameTerrain_RiversMasksAndRegionalRoads()
    {
        var (lat, lon, first) = RiverSite.Value;
        var again = ColonyTerrain.Generate(Earth, lat, lon, ColonyGroundPatchTests.ClashRules.Value);
        AssertSameTerrain(first, again);
        Assert.That(first.RegionalRoads, Is.Not.Empty);
    }

    [Test]
    public void TheColonyMap_IsLargerThanABattleMap_AndTheSiteIsItsObjective()
    {
        var rules = ColonyGroundPatchTests.ClashRules.Value;
        var (lat, lon, terrain) = RiverSite.Value;
        var battle = BattleTerrain.Generate(Earth, lat, lon, rules);
        Assert.That((terrain.LengthM, terrain.WidthM), Is.EqualTo((ColonyTerrain.DefaultLengthM, ColonyTerrain.DefaultWidthM)));
        Assert.That(terrain.LengthM, Is.GreaterThan(battle.LengthM));
        Assert.That(terrain.WidthM, Is.GreaterThan(battle.WidthM));
        Assert.That(terrain.CellM, Is.EqualTo(battle.CellM));
        // A battle map keeps its size from the rules.
        Assert.That((battle.LengthM, battle.WidthM), Is.EqualTo((rules.Terrain.LengthM, rules.Terrain.WidthM)));

        // The site is the colony frame's origin, at the middle of a cell, and the map's roads all lead to it from its edge.
        Assert.That(terrain.MiddleOf(terrain.CellAt(new Vec2(0, 0))), Is.EqualTo(new Vec2(0, 0)));
        Assert.That(terrain.Frame.OriginInTerrainM.X, Is.InRange(0.4 * terrain.LengthM, 0.6 * terrain.LengthM));
        Assert.That(terrain.Frame.OriginInTerrainM.Y, Is.InRange(0.4 * terrain.WidthM, 0.6 * terrain.WidthM));
        Assert.That((terrain.Frame.SiteLatitudeDeg, terrain.Frame.SiteLongitudeDeg), Is.EqualTo(((double?)lat, (double?)lon)));
        foreach (var road in terrain.RegionalRoads)
        {
            Assert.That(road.DestinationM, Is.EqualTo(new Vec2(0, 0)), road.Id);
            var from = terrain.ToTerrain(road.OriginM);
            Assert.That(Math.Min(Math.Min(from.X, terrain.LengthM - from.X), Math.Min(from.Y, terrain.WidthM - from.Y)), Is.EqualTo(0).Within(1e-6), road.Id + " starts on the edge");
            Assert.That(road.Bridge.Count, Is.EqualTo(road.PointsM.Count));
        }

        // Colony frame to terrain frame and back.
        foreach (var p in new[] { new Vec2(0, 0), new Vec2(-1234.5, 678.9), new Vec2(4000, -3000) })
        {
            var t = terrain.ToTerrain(p);
            Assert.That(t, Is.EqualTo(p + terrain.Frame.OriginInTerrainM));
            Assert.That(terrain.ToColony(t).X, Is.EqualTo(p.X).Within(1e-9));
            Assert.That(terrain.ToColony(t).Y, Is.EqualTo(p.Y).Within(1e-9));
        }
        var area = terrain.BuildableArea;
        Assert.That(terrain.ToTerrain(new Vec2(area.MinX, area.MinY)), Is.EqualTo(new Vec2(ColonyTerrain.EdgeInsetM, ColonyTerrain.EdgeInsetM)));
        Assert.That(terrain.ToTerrain(new Vec2(area.MaxX, area.MaxY)), Is.EqualTo(new Vec2(terrain.LengthM - ColonyTerrain.EdgeInsetM, terrain.WidthM - ColonyTerrain.EdgeInsetM)));
    }

    [Test]
    public void TheMasks_MatchTheGround_AndTheRiversRunWhereTheirWaterIs()
    {
        var terrain = RiverSite.Value.Terrain;
        for (int cell = 0; cell < terrain.Water.Count; cell++)
        {
            var water = terrain.Water[cell];
            var ground = terrain.Ground[cell];
            if (ground == SurfaceKind.Ocean)
                Assert.That(water, Is.AnyOf(TerrainWater.River, TerrainWater.Lake, TerrainWater.Sea), $"cell {cell}");
            if (water is TerrainWater.River or TerrainWater.Lake or TerrainWater.Sea)
                Assert.That(ground, Is.EqualTo(SurfaceKind.Ocean), $"cell {cell}");
        }
        var river = terrain.Rivers.First(r => r.Kind == TerrainWater.River);
        Assert.That(river.HalfWidthM, Is.GreaterThan(0));
        var onMap = river.CentreM.Where(p => terrain.CellAt(p) >= 0).ToList();
        Assert.That(onMap.Count(p => terrain.WaterAt(p) != TerrainWater.None), Is.GreaterThanOrEqualTo(0.9 * onMap.Count));
    }

    [Test]
    public void WaterAcrossOnlyTheCornerOfATurnedLot_OrItsBank_KeepsTheLotOff()
    {
        // A river one cell wide: terrain x from 700 to 710, colony x from -100 to -90.
        foreach (var kind in new[] { TerrainWater.River, TerrainWater.Frozen, TerrainWater.Lava })
        {
            var terrain = Fixture(water: (c, _) => c == 70 ? kind : TerrainWater.None);
            var expected = kind switch { TerrainWater.Frozen => FootprintProblem.Frozen, TerrainWater.Lava => FootprintProblem.Lava, _ => FootprintProblem.Water };

            // A 100 m square at 45 degrees whose east corner is 5 m beyond the river: only that corner's tip crosses it.
            double half = 50 * Math.Sqrt(2);
            var lot = new RotatedRect(new Vec2(-85 - half, -50), 100, 100, Math.PI / 4);
            Assert.That(lot.Corners().Append(lot.Centre).All(p => terrain.WaterAt(p) == TerrainWater.None), "corners and middle are dry");
            Assert.That(terrain.Check(lot, ColonyTerrain.BuildingSlopeLimit).Problem, Is.EqualTo(expected), kind.ToString());

            // West of the river: 2 m from it is on its bank, 4 m is clear.
            var near = new RotatedRect(new Vec2(-102 - 20, -50), 40, 30, 0);
            var clear = new RotatedRect(new Vec2(-104 - 20, -50), 40, 30, 0);
            Assert.That(terrain.Check(near, ColonyTerrain.BuildingSlopeLimit).Problem, Is.EqualTo(expected), kind + " bank");
            Assert.That(terrain.Check(clear, ColonyTerrain.BuildingSlopeLimit).Fits, Is.True, kind + " clear");
        }
    }

    [Test]
    public void SteepGround_KeepsBuildingsAndRunwaysOff_ByTheirLimits()
    {
        var footprint = new RotatedRect(new Vec2(0, 0), 80, 40, 0.3);
        var gentle = Fixture(height: (x, _) => 0.02 * x);
        var middling = Fixture(height: (x, _) => 0.1 * x);
        var steep = Fixture(height: (x, _) => 0.2 * x);
        Assert.That(gentle.Check(footprint, ColonyTerrain.RunwaySlopeLimit).Fits, Is.True);
        Assert.That(middling.Check(footprint, ColonyTerrain.BuildingSlopeLimit).Fits, Is.True);
        Assert.That(middling.Check(footprint, ColonyTerrain.RunwaySlopeLimit).Problem, Is.EqualTo(FootprintProblem.TooSteep));
        Assert.That(steep.Check(footprint, ColonyTerrain.BuildingSlopeLimit).Problem, Is.EqualTo(FootprintProblem.TooSteep));
        var (local, spread) = middling.SlopesUnder(footprint);
        Assert.That(local, Is.EqualTo(0.1).Within(1e-4));
        // The fall across it: 0.1 over the reach of its turned corners in x, over its longer side.
        Assert.That(spread, Is.EqualTo(0.1 * (80 * Math.Cos(0.3) + 40 * Math.Sin(0.3)) / 80).Within(1e-4));

        // One steep step under a pad that is level on the whole fails by the local slope.
        var step = Fixture(height: (x, _) => x is > 795 and < 805 ? (x - 795) * 0.5 : x >= 805 ? 5 : 0);
        var pad = new RotatedRect(new Vec2(0, 0), 200, 200, 0);
        Assert.That(step.SlopesUnder(pad).Spread, Is.LessThan(ColonyTerrain.BuildingSlopeLimit));
        Assert.That(step.Check(pad, ColonyTerrain.BuildingSlopeLimit).Problem, Is.EqualTo(FootprintProblem.TooSteep));

        // Off the buildable area.
        Assert.That(gentle.Check(new RotatedRect(new Vec2(495, 0), 20, 20, 0), 1).Problem, Is.EqualTo(FootprintProblem.OffMap));
    }

    [Test]
    public void TheContour_RunsAcrossTheSlope_AndFlatGroundHasNone()
    {
        Assert.That(Fixture(height: (x, _) => 0.1 * x).ContourHeadingRad(new Vec2(0, 0)), Is.EqualTo(Math.PI / 2).Within(1e-6));
        Assert.That(Fixture(height: (_, y) => 0.1 * y).ContourHeadingRad(new Vec2(0, 0)), Is.EqualTo(0).Within(1e-6));
        Assert.That(Fixture(height: (x, y) => 0.1 * (x + y)).ContourHeadingRad(new Vec2(0, 0)), Is.EqualTo(3 * Math.PI / 4).Within(1e-6));
        Assert.That(Fixture().ContourHeadingRad(new Vec2(0, 0)), Is.Null);
    }

    [Test]
    public void WithoutLocalTerrain_TheGroundIsFlatAndDry_UnderTheSameRules()
    {
        var flat = ColonyTerrain.Flat(latitudeDeg: 12, longitudeDeg: 34);
        Assert.That(flat.IsFlat, Is.True);
        Assert.That((flat.LengthM, flat.WidthM), Is.EqualTo((ColonyTerrain.DefaultLengthM, ColonyTerrain.DefaultWidthM)));
        Assert.That(flat.Frame.OriginInTerrainM, Is.EqualTo(new Vec2(flat.LengthM / 2, flat.WidthM / 2)));
        Assert.That(flat.Water.All(w => w == TerrainWater.None), Is.True);
        Assert.That(flat.HeightsM.All(h => h == 0), Is.True);
        Assert.That(flat.Rivers, Is.Empty);
        Assert.That(flat.RegionalRoads, Is.Empty);
        Assert.That(flat.ContourHeadingRad(new Vec2(100, 100)), Is.Null);
        Assert.That(flat.Check(new RotatedRect(new Vec2(0, 0), 900, 45, 0.4), ColonyTerrain.RunwaySlopeLimit).Fits, Is.True);
        Assert.That(flat.Check(new RotatedRect(new Vec2(flat.LengthM / 2 - 100, 0), 400, 40, 0), ColonyTerrain.BuildingSlopeLimit).Problem, Is.EqualTo(FootprintProblem.OffMap));
    }

    // ----- geometry -----

    [Test]
    public void TurnedRectangles_AndPolygons_OverlapOnlyWhereTheyShareArea()
    {
        var a = new RotatedRect(new Vec2(0, 0), 20, 10, 0);
        Assert.That(a.Overlaps(a), Is.True, "itself");
        Assert.That(a.Overlaps(new RotatedRect(new Vec2(20, 0), 20, 10, 0)), Is.False, "edge to edge");
        Assert.That(a.Overlaps(new RotatedRect(new Vec2(10, 0), 20, 10, 0)), Is.True, "half over, edges along each other");
        Assert.That(a.Overlaps(new RotatedRect(new Vec2(5, 0), 10, 10, 0)), Is.True, "inside, three edges shared");
        Assert.That(a.Overlaps(new RotatedRect(new Vec2(12, 6), 6, 6, Math.PI / 4)), Is.True, "turned, over the corner");
        Assert.That(a.Overlaps(new RotatedRect(new Vec2(14, 9), 6, 6, Math.PI / 4)), Is.False, "turned, beside the corner");
        Assert.That(a.Contains(new Vec2(9.9, 4.9)), Is.True);
        Assert.That(new RotatedRect(new Vec2(0, 0), 20, 10, Math.PI / 2).Contains(new Vec2(0, 9)), Is.True);

        // An L: a rectangle in its notch shares nothing with it, one over its corner does.
        var ell = new List<Vec2> { new(0, 0), new(30, 0), new(30, 10), new(10, 10), new(10, 30), new(0, 30) };
        Assert.That(ColonyGeometry.IsConvex(ell), Is.False);
        Assert.That(ColonyGeometry.PolygonsOverlap(ell, new RotatedRect(new Vec2(20, 20), 18, 18, 0).Corners()), Is.False);
        Assert.That(ColonyGeometry.PolygonsOverlap(ell, new RotatedRect(new Vec2(12, 12), 8, 8, 0).Corners()), Is.True);
        Assert.That(ColonyGeometry.PolygonsOverlap(ell, new RotatedRect(new Vec2(5, 15), 4, 4, 0).Corners()), Is.True, "wholly inside");

        // Segments: through, along an edge, short of it.
        var box = a.Corners();
        Assert.That(ColonyGeometry.SegmentHitsPolygon(new Vec2(-20, 0), new Vec2(20, 0), box), Is.True);
        Assert.That(ColonyGeometry.SegmentHitsPolygon(new Vec2(-20, 5), new Vec2(20, 5), box), Is.False);
        Assert.That(ColonyGeometry.SegmentHitsPolygon(new Vec2(-20, 0), new Vec2(-11, 0), box), Is.False);
        Assert.That(ColonyGeometry.SegmentHitsPolygon(new Vec2(12, 30), new Vec2(12, 0), ell), Is.True);
        Assert.That(ColonyGeometry.SegmentHitsPolygon(new Vec2(15, 30), new Vec2(15, 12), ell), Is.False);
    }

    // ----- saved layout -----

    static ColonyLayoutDB SampleLayout(ColonyTerrain terrain)
    {
        var db = new ColonyLayoutDB(terrain) { LayoutRevision = 7, AllocationCounter = 42 };
        db.Complexes.Add(new ColonyComplex
        {
            Id = "complex-1", DefinitionId = "spaceport-complex", Transform = new ColonyTransform(new Vec2(10, -20), 0.4), Mirrored = true, Variant = "full",
            ReservedBoundary = new List<Vec2> { new(0, 0), new(600, 0), new(600, 300), new(200, 300), new(200, 500), new(0, 500) },
            GrowthCorridor = new RotatedRect(new Vec2(800, 150), 400, 300, 0.4),
        });
        db.Plots.Add(new ColonyPlot
        {
            Id = "plot-1", Status = PlotStatus.Built, InstallationId = "inst-abc", DesignId = "spaceport", Role = "spaceport", ComplexId = "complex-1",
            Envelope = new RotatedRect(new Vec2(100, 80), 640, 320, 0.4), Footprint = new RotatedRect(new Vec2(90, 80), 316, 158, 0.4),
        });
        db.Plots.Add(new ColonyPlot { Id = "plot-2", Status = PlotStatus.Reserved, Role = "shipyard", ComplexId = "complex-1", Envelope = new RotatedRect(new Vec2(100, -100), 370, 130, 0.4) });
        db.ClearanceZones.Add(new ColonyClearanceZone { Id = "approach-1", Kind = ClearanceKind.Approach, ComplexId = "complex-1", Polygon = new List<Vec2> { new(0, 0), new(300, -40), new(300, 70), new(0, 30) } });
        db.ClearanceZones.Add(new ColonyClearanceZone { Id = "launch-1", Kind = ClearanceKind.LaunchCorridor, Polygon = new List<Vec2> { new(0, 0), new(1, 0), new(1, 1) } });
        db.Roads.Add(new ColonyLayoutRoad
        {
            Id = "road-1", Kind = LayoutRoadKind.Regional, WidthM = 8, Points = new List<Vec2> { new(-500, 0), new(-200, 40), new(0, 0) },
            Bridges = new List<ColonyBridge> { new(new Vec2(-320, 20), new Vec2(-280, 25)) }, RegionalRoadId = "regional-0", OriginM = new Vec2(-500, 0), DestinationM = new Vec2(0, 0),
        });
        db.Roads.Add(new ColonyLayoutRoad { Id = "road-2", Kind = LayoutRoadKind.Local, WidthM = 4, Points = new List<Vec2> { new(0, 0), new(0, 50) } });
        return db;
    }

    static JToken Content(ColonyLayoutDB db) => JToken.FromObject(db, JsonSerializer.Create(new JsonSerializerSettings { ContractResolver = new NonPublicResolver() }));

    [Test]
    public void TheLayout_ComesBackFromASave_AsItWasSaved()
    {
        var terrain = RiverSite.Value.Terrain;
        var db = SampleLayout(terrain);
        var settings = SaveSettings();
        string json = JsonConvert.SerializeObject(db, settings);
        var loaded = JsonConvert.DeserializeObject<ColonyLayoutDB>(json, settings)!;

        Assert.That(JToken.DeepEquals(Content(loaded), Content(db)), Is.True);
        AssertSameTerrain(terrain, loaded.Terrain);
        Assert.That(loaded.Plots[0].Footprint, Is.EqualTo(db.Plots[0].Footprint));
        Assert.That(loaded.Plots[1].Footprint, Is.Null);
        Assert.That(loaded.Roads[0].OriginM, Is.EqualTo(new Vec2(-500, 0)));
        Assert.That(loaded.Frame, Is.EqualTo(terrain.Frame));
        // The same answers from the loaded ground.
        var lot = new RotatedRect(new Vec2(150, -60), 120, 60, 0.7);
        Assert.That(loaded.Terrain.Check(lot, ColonyTerrain.BuildingSlopeLimit), Is.EqualTo(terrain.Check(lot, ColonyTerrain.BuildingSlopeLimit)));
        // The cells are packed: a whole colony map stays well under what its arrays take as numbers.
        Assert.That(json.Length, Is.LessThan(400_000), "saved size");
    }

    [Test]
    public void ACopyOfTheLayout_IsTheSame_AndChangesApartFromIt()
    {
        var db = SampleLayout(Fixture());
        var copy = (ColonyLayoutDB)db.Clone();
        Assert.That(JToken.DeepEquals(Content(copy), Content(db)), Is.True);
        Assert.That(copy.Terrain, Is.SameAs(db.Terrain), "the terrain never changes, so it is shared");

        copy.Plots[0].Status = PlotStatus.Freed;
        copy.Plots.Add(new ColonyPlot { Id = "plot-3" });
        copy.Complexes[0].ReservedBoundary.Add(new Vec2(1, 1));
        copy.ClearanceZones[0].Polygon.Clear();
        copy.Roads[0].Points.Add(new Vec2(9, 9));
        copy.Roads[0].Bridges.Clear();
        copy.LayoutRevision++;
        Assert.That(db.Plots[0].Status, Is.EqualTo(PlotStatus.Built));
        Assert.That(db.Plots, Has.Count.EqualTo(2));
        Assert.That(db.Complexes[0].ReservedBoundary, Has.Count.EqualTo(6));
        Assert.That(db.ClearanceZones[0].Polygon, Has.Count.EqualTo(4));
        Assert.That(db.Roads[0].Points, Has.Count.EqualTo(3));
        Assert.That(db.Roads[0].Bridges, Has.Count.EqualTo(1));
        Assert.That(db.LayoutRevision, Is.EqualTo(7));
    }
}
