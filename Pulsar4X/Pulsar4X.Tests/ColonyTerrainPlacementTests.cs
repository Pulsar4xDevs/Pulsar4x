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

/// <summary>Item 64 round 3, slice 4: standalone lots placed by the terrain, curved roads and bridges, and regional roads rerouted (<see cref="ColonyPlacement"/>).</summary>
[TestFixture]
public class ColonyTerrainPlacementTests
{
    const int Columns = 200, Rows = 150;
    const double Cell = 20;
    static readonly Vec2 Origin = new(2000, 1500);

    /// <summary>A sloping riverside site: ground rising to the north with a steep hill, a winding river east of the middle, a lake and a lava pool.</summary>
    static double HeightAt(double x, double y)
        => 0.05 * y + 120 * Math.Exp(-((x + 800) * (x + 800) + (y + 250) * (y + 250)) / (200.0 * 200.0)) + 20 * Math.Sin(x / 300);

    static TerrainWater WaterAt(double x, double y)
    {
        if (Math.Abs(x - (500 + 150 * Math.Sin(y / 400))) < 25)
            return TerrainWater.River;
        if ((x + 900) * (x + 900) + (y - 600) * (y - 600) < 200 * 200)
            return TerrainWater.Lake;
        if ((x + 500) * (x + 500) + (y + 750) * (y + 750) < 120 * 120)
            return TerrainWater.Lava;
        if ((x - 1200) * (x - 1200) + (y + 600) * (y + 600) < 100 * 100)
            return TerrainWater.Frozen;
        return TerrainWater.None;
    }

    static ColonyTerrain Riverside(bool flat = false, bool dry = false, List<ColonyRegionalRoad>? roads = null)
    {
        var heights = new float[Columns * Rows];
        var ground = new SurfaceKind[Columns * Rows];
        var wet = new TerrainWater[Columns * Rows];
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
            {
                int i = r * Columns + c;
                double x = (c + 0.5) * Cell - Origin.X, y = (r + 0.5) * Cell - Origin.Y;
                heights[i] = flat ? 0 : (float)HeightAt(x, y);
                wet[i] = dry ? TerrainWater.None : WaterAt(x, y);
                ground[i] = wet[i] == TerrainWater.None ? SurfaceKind.Lowland : SurfaceKind.Ocean;
            }
        return new ColonyTerrain("test", new ColonyFrame(null, null, Origin), Cell, Columns, Rows, heights, ground, wet, new GroundWay[Columns * Rows], regionalRoads: roads);
    }

    /// <summary>A regional road straight across the map from west to east along <paramref name="y"/>, bridged where it is over water.</summary>
    static ColonyRegionalRoad AcrossTheMap(ColonyTerrain terrain, double y)
    {
        var road = new ColonyRegionalRoad { Id = "regional-0", OriginM = new Vec2(-Origin.X + Cell / 2, y), DestinationM = new Vec2(Origin.X - Cell / 2, y) };
        for (double x = road.OriginM.X; x <= road.DestinationM.X + 1e-9; x += Cell)
        {
            road.PointsM.Add(new Vec2(x, y));
            road.Bridge.Add(terrain.WaterAt(new Vec2(x, y)) != TerrainWater.None);
        }
        return road;
    }

    static ColonyPlot Place(ColonyLayoutDB layout, string id, double length = 60, double width = 40, string kind = "factory")
    {
        var plot = ColonyPlacement.PlaceStandalone(layout, id, kind + "-design", kind, new FacilityFootprint(length, width, 10), true, out string? reason);
        Assert.That(plot, Is.Not.Null, reason);
        return plot!;
    }

    static string Json(ColonyLayoutDB db) => JToken.FromObject(db, JsonSerializer.Create(new JsonSerializerSettings { ContractResolver = new NonPublicResolver() })).ToString();

    static double Mod(double a, double m) => ((a % m) + m) % m;

    static double AxisDifference(double a, double b, double period)
    {
        double d = Mod(a - b, period);
        return Math.Min(d, period - d);
    }

    static ColonyLayoutDB Grown(int copies)
    {
        var terrain = Riverside();
        terrain = Riverside(roads: new List<ColonyRegionalRoad> { AcrossTheMap(terrain, -60) });
        var layout = new ColonyLayoutDB(terrain);
        ColonyPlacement.RerouteRegionalRoads(layout);
        for (int i = 0; i < copies; i++)
            Place(layout, "factory-" + i);
        return layout;
    }

    static bool OnBridge(ColonyLayoutRoad road, Vec2 a, Vec2 b)
        => road.Bridges.Any(x => (x.FromM - a).Length < 1e-6 && (x.ToM - b).Length < 1e-6);

    /// <summary>The street or regional road a plot's front runs along: parallel to it and a verge away.</summary>
    static ColonyLayoutRoad? StreetOf(ColonyLayoutDB layout, ColonyPlot plot)
    {
        var door = FacilityPlot.Entrance(plot.Envelope);
        return layout.Roads.FirstOrDefault(r => r.Points.Zip(r.Points.Skip(1)).Any(s =>
            Math.Abs(Distance(s.First, s.Second, door) - r.WidthM / 2 - ColonyTown.VergeM) < 0.1
            && AxisDifference(Math.Atan2(s.Second.Y - s.First.Y, s.Second.X - s.First.X), plot.Envelope.HeadingRad, Math.PI) < 1e-3));
    }

    [Test]
    public void EveryPlot_HasItsFrontOnAStreet_AndTheTownIsBlocksOfThem()
    {
        var layout = Grown(40);
        var lots = layout.Plots.Where(p => p.ComplexId == null).ToList();
        Assert.That(lots, Has.Count.EqualTo(40), "every copy has its own plot");
        var streets = lots.Select(p => StreetOf(layout, p)).ToList();
        Assert.That(streets, Has.None.Null, "every plot's entrance is on a street, facing it");
        Assert.That(streets.GroupBy(s => s!.Id).Max(g => g.Count()), Is.GreaterThanOrEqualTo(6), "plots stand side by side along a street");
        // Building, yard and forecourt are the size the design gives, however it is placed.
        var size = FacilityPlot.Of(new FacilityFootprint(60, 40, 10));
        foreach (var lot in lots)
        {
            Assert.That((lot.Envelope.Length, lot.Envelope.Width), Is.EqualTo((size.LengthM, size.WidthM)));
            Assert.That(lot.Footprint!.Value.Corners().All(lot.Envelope.Contains), "its building stands on its own plot");
        }
        // Compact: the plots fill a good part of the ground they are spread over.
        var middle = new Vec2(lots.Average(p => p.Envelope.Centre.X), lots.Average(p => p.Envelope.Centre.Y));
        double radius = lots.Select(p => (p.Envelope.Centre - middle).Length).OrderBy(d => d).ElementAt(lots.Count * 9 / 10);
        Assert.That(lots.Sum(p => p.Envelope.Area) / (Math.PI * radius * radius), Is.GreaterThan(0.2), $"within {radius:0} m");
    }

    [Test]
    public void NoLot_StandsOnWater_FrozenWater_Lava_OrSteepGround_NorOverlapsAnother()
    {
        var layout = Grown(40);
        var terrain = layout.Terrain;
        var lots = layout.Plots.Where(p => p.ComplexId == null).ToList();
        foreach (var lot in lots)
        {
            var check = terrain.Check(lot.Envelope, ColonyTerrain.BuildingSlopeLimit);
            Assert.That(check.Fits, $"{lot.Envelope}: {check.Problem}");
            // Every corner of the rotated lot, with its bank margin, is dry.
            foreach (var corner in lot.Envelope.Expanded(ColonyTerrain.BankMarginM).Corners())
                Assert.That(terrain.WaterAt(corner), Is.EqualTo(TerrainWater.None), lot.Envelope.ToString());
            Assert.That(terrain.SlopesUnder(lot.Envelope).Local, Is.LessThanOrEqualTo(ColonyTerrain.BuildingSlopeLimit));
            foreach (var other in lots.Where(o => o != lot))
                Assert.That(lot.Envelope.Overlaps(other.Envelope), Is.False, $"{lot.Envelope} and {other.Envelope}");
        }
    }

    [Test]
    public void Roads_CrossRiversOnlyByStraightBridges_AndRunThroughNoLot()
    {
        var layout = Grown(40);
        var terrain = layout.Terrain;
        var lots = layout.Plots.Where(p => p.ComplexId == null).ToList();
        foreach (var road in layout.Roads)
            for (int i = 1; i < road.Points.Count; i++)
            {
                var a = road.Points[i - 1];
                var b = road.Points[i];
                bool bridge = OnBridge(road, a, b);
                int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / 5));
                for (int k = 1; k < n; k++)
                {
                    var p = a + (b - a) * (k / (double)n);
                    var water = terrain.WaterAt(p);
                    if (water != TerrainWater.None)
                    {
                        Assert.That(bridge, $"{road.Id} is over {water} at {p} off a bridge");
                        Assert.That(water, Is.EqualTo(TerrainWater.River), $"{road.Id} crosses {water}");
                    }
                }
                if (road.Kind == LayoutRoadKind.Local && i > 1)
                    foreach (var lot in lots)
                        Assert.That(ColonyGeometry.SegmentHitsPolygon(a, b, lot.Envelope.Corners()), Is.False, $"{road.Id} runs through {lot.Id}");
            }
        foreach (var bridge in layout.Roads.SelectMany(r => r.Bridges))
        {
            Assert.That(terrain.WaterAt(bridge.FromM), Is.EqualTo(TerrainWater.None), "a bridge starts on a dry bank");
            Assert.That(terrain.WaterAt(bridge.ToM), Is.EqualTo(TerrainWater.None), "a bridge ends on a dry bank");
            Assert.That((bridge.ToM - bridge.FromM).Length, Is.LessThanOrEqualTo(ColonyPlacement.MaxBridgeM + Cell * 2));
        }
        // Every street reaches the network: one of its ends lies on another road.
        foreach (var road in layout.Roads.Where(r => r.Kind == LayoutRoadKind.Local))
        {
            bool joins = new[] { road.Points[0], road.Points[^1] }.Any(end => layout.Roads.Where(o => o != road).Any(o => o.Points.Zip(o.Points.Skip(1)).Any(s => Distance(s.First, s.Second, end) < 1)));
            Assert.That(joins, $"{road.Id} is off the network");
        }
    }

    static double Distance(Vec2 a, Vec2 b, Vec2 p)
    {
        var ab = b - a;
        double l2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = l2 < 1e-12 ? 0 : Math.Clamp(((p - a).X * ab.X + (p - a).Y * ab.Y) / l2, 0, 1);
        return (a + ab * t - p).Length;
    }

    [Test]
    public void AddingAndRemovingCopies_NeverMovesAnythingPlaced_AndAFreedLotIsReused()
    {
        var layout = Grown(38);
        var plots = layout.Plots.ToDictionary(p => p.Id, p => p.Envelope);
        var roads = layout.Roads.ToDictionary(r => r.Id, r => r.Points.ToList());

        for (int i = 38; i < 42; i++)
            Place(layout, "factory-" + i);
        var freed = layout.Plots.First(p => p.InstallationId == "factory-3");
        ColonyPlacement.Free(layout, "factory-3");
        ColonyPlacement.Free(layout, "factory-10");
        Assert.That(freed.Status, Is.EqualTo(PlotStatus.Freed));
        var again = Place(layout, "factory-again", 50, 30);
        Assert.That(again.Id, Is.EqualTo(freed.Id), "a later facility that fits takes a freed lot and its road");

        foreach (var (id, envelope) in plots)
            Assert.That(layout.Plots.Single(p => p.Id == id).Envelope, Is.EqualTo(envelope), id);
        foreach (var (id, points) in roads)
            Assert.That(layout.Roads.Single(r => r.Id == id).Points.Take(points.Count), Is.EqualTo(points), id + " only gets longer");
    }

    [Test]
    public void TheSameCommands_GiveTheSameLayout_AndItSurvivesSaveAndLoad()
    {
        string first = Json(Grown(12));
        Assert.That(Json(Grown(12)), Is.EqualTo(first));
        var resolver = new JsonSerializerSettings { ContractResolver = new NonPublicResolver() };
        var loaded = JsonConvert.DeserializeObject<ColonyLayoutDB>(first, resolver)!;
        Assert.That(Json(loaded), Is.EqualTo(first));
        // A loaded layout grows the same way as the one it was saved from.
        var original = Grown(12);
        Place(original, "more");
        Place(loaded, "more");
        Assert.That(Json(loaded), Is.EqualTo(Json(original)));
    }

    [Test]
    public void ARegionalRoad_BlockedByAReservedPlot_GoesRoundIt_FromTheSameOriginToTheSameDestination()
    {
        var dry = Riverside(flat: true, dry: true);
        var regional = AcrossTheMap(dry, 0);
        var layout = new ColonyLayoutDB(Riverside(flat: true, dry: true, roads: new List<ColonyRegionalRoad> { regional }));
        ColonyPlacement.RerouteRegionalRoads(layout);
        var road = layout.Roads.Single(r => r.RegionalRoadId == regional.Id);
        Assert.That(road.Points, Is.EqualTo(regional.PointsM), "an unblocked regional road keeps its path");

        layout.Plots.Add(new ColonyPlot { Id = "reserved", Status = PlotStatus.Reserved, Role = "spaceport", Envelope = new RotatedRect(new Vec2(0, 0), 640, 320, 0.3) });
        Assert.That(ColonyPlacement.Obstructed(layout, road));
        int revision = layout.LayoutRevision;
        Assert.That(ColonyPlacement.RerouteRegionalRoads(layout));
        Assert.That(layout.LayoutRevision, Is.GreaterThan(revision));
        road = layout.Roads.Single(r => r.RegionalRoadId == regional.Id);
        Assert.That(road.Points[0], Is.EqualTo(regional.OriginM));
        Assert.That(road.Points[^1], Is.EqualTo(regional.DestinationM));
        Assert.That((road.OriginM, road.DestinationM), Is.EqualTo(((Vec2?)regional.OriginM, (Vec2?)regional.DestinationM)));
        Assert.That(ColonyPlacement.Obstructed(layout, road), Is.False, "it goes round the plot");
        Assert.That(road.Points.Count, Is.GreaterThan(2));
        Assert.That(layout.Roads.Count(r => r.RegionalRoadId == regional.Id), Is.EqualTo(1), "no stub of the old path is left");
    }

    [Test]
    public void ARegionalRoad_Rerouted_OverARiver_IsBridgedBetweenDryBanks()
    {
        var plain = Riverside(flat: true);
        var regional = AcrossTheMap(plain, -300);
        var layout = new ColonyLayoutDB(Riverside(flat: true, roads: new List<ColonyRegionalRoad> { regional }));
        layout.Plots.Add(new ColonyPlot { Id = "reserved", Status = PlotStatus.Reserved, Role = "spaceport", Envelope = new RotatedRect(new Vec2(-200, -300), 500, 200, 0) });
        ColonyPlacement.RerouteRegionalRoads(layout);
        var road = layout.Roads.Single(r => r.RegionalRoadId == regional.Id);
        Assert.That(ColonyPlacement.Obstructed(layout, road), Is.False);
        Assert.That((road.Points[0], road.Points[^1]), Is.EqualTo((regional.OriginM, regional.DestinationM)));
        Assert.That(road.Bridges, Is.Not.Empty, "the river east of the middle is bridged");
        foreach (var b in road.Bridges)
            Assert.That((layout.Terrain.WaterAt(b.FromM), layout.Terrain.WaterAt(b.ToM)), Is.EqualTo((TerrainWater.None, TerrainWater.None)));
    }

    [Test]
    public void ASeabedMine_StandsOnTheSea_WithADryShoreTerminal_AndOtherLotsStayOffTheSea()
    {
        // Sea over the east of the map, from colony x 700; the rest dry and flat.
        var heights = new float[Columns * Rows];
        var ground = new SurfaceKind[Columns * Rows];
        var wet = new TerrainWater[Columns * Rows];
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
            {
                int i = r * Columns + c;
                wet[i] = (c + 0.5) * Cell - Origin.X > 700 ? TerrainWater.Sea : TerrainWater.None;
                ground[i] = wet[i] == TerrainWater.None ? SurfaceKind.Lowland : SurfaceKind.Ocean;
            }
        var terrain = new ColonyTerrain("test", new ColonyFrame(null, null, Origin), Cell, Columns, Rows, heights, ground, wet, new GroundWay[Columns * Rows]);
        var layout = new ColonyLayoutDB(terrain);
        Place(layout, "works");
        var mine = Place(layout, "mine", 120, 80, ColonyPlacement.OffshoreKind);
        foreach (int cell in terrain.CellsUnder(mine.Envelope.Corners()))
            Assert.That(terrain.Water[cell], Is.EqualTo(TerrainWater.Sea), "the platform is on the sea");
        var shore = layout.Plots.Single(p => p.Id == mine.Id + "-terminal");
        Assert.That(terrain.Check(shore.Envelope, ColonyTerrain.BuildingSlopeLimit).Fits, "the terminal is on dry ground");
        var road = layout.Roads.Last();
        Assert.That(road.Bridges[0], Is.EqualTo(new ColonyBridge(road.Points[0], road.Points[1])), "a pier from the platform to the shore");
        // Every other lot keeps off the water.
        for (int i = 0; i < 6; i++)
            Assert.That(terrain.Check(Place(layout, "more-" + i).Envelope, ColonyTerrain.BuildingSlopeLimit).Fits);
    }

    [Test]
    public void NoRoom_RefusesAndChangesNothing()
    {
        var layout = new ColonyLayoutDB(Riverside(flat: true, dry: true));
        string before = Json(layout);
        var plot = ColonyPlacement.PlaceStandalone(layout, "huge", "d", "mine", new FacilityFootprint(5000, 5000, 10), true, out string? reason);
        Assert.That(plot, Is.Null);
        Assert.That(reason, Does.Contain("No room"));
        Assert.That(Json(layout), Is.EqualTo(before));
    }
}
