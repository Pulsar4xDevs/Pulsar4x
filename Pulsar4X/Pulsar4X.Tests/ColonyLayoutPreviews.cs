using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 64 round 3, slice 5: pictures of the saved colony layout (<see cref="ColonyLayoutDB"/>) on its saved terrain (<see cref="ColonyTerrain"/>),
/// for looking at. Contours and steep ground, water in blue, turned lots coloured by kind, curved roads in grey, bridges in pale stone and the
/// reserved complex, corridor and approach outlines faint, earthworks-graded pads pale with a brown embankment, the colony's middle a yellow
/// dot. The terrain is as generated, not softened. Written to <c>ITEM64_PREVIEW_DIR</c> (default /tmp). Explicit: it checks nothing.
/// </summary>
[TestFixture, Explicit]
public class ColonyLayoutPreviews
{
    const int Width = 1600, Height = 1100;

    [Test]
    public void WritePreviews()
    {
        foreach (var scene in Scenes())
            Write(scene);
    }

    /// <summary>A colony laid out for a picture: its colony, the ground it was generated with and the layout made on it.</summary>
    internal sealed record Scene(string Name, Entity Colony, ColonyTerrain Terrain, ColonyLayoutDB Layout, int Refused);

    /// <summary>The colonies of the pictures: small, medium, large, by a river, on constrained ground and on the hilliest ground found.</summary>
    internal static List<Scene> Scenes()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        TestContext.Out.WriteLine($"game: laid out in {watch.ElapsedMilliseconds} ms with every colony");
        var game = created.Game;
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == created.Faction.Id).MaxBy(c => c.GetDataBlob<ComponentInstancesDB>().AllComponents.Count)!;
        var info = colony.GetDataBlob<ColonyInfoDB>();
        var surface = BodySurfaces.SurfaceFor(info.PlanetEntity);
        var rules = game.StartingGameData.GroundCombatRules[CoreIds.GroundCombatRules].Clash!;
        var all = colony.GetDataBlob<ComponentInstancesDB>().ComponentsByDesign.SelectMany(kv => kv.Value).ToList();
        string KindOf(ComponentInstance i) => FacilityFootprints.KindOf(i.Design, FacilityFootprints.ShapeOf(i.Design, game.StartingGameData));
        foreach (var group in all.GroupBy(i => i.Design.Name))
            TestContext.Out.WriteLine($"{group.Key} ({KindOf(group.First())}, {group.First().Design.TemplateID}) x{group.Count()}");
        bool OfTemplate(ComponentInstance i, string template) => (i.Design.TemplateID ?? "").Contains(template, StringComparison.OrdinalIgnoreCase);
        var spaceport = all.First(i => OfTemplate(i, "spaceport"));
        var airfield = all.FirstOrDefault(i => OfTemplate(i, "airfield"));
        var shipyard = all.FirstOrDefault(i => OfTemplate(i, "shipyard"));
        var others = all.Where(i => i != spaceport && i != airfield && i != shipyard).ToList();

        // Sites near the colony's own, scored for each picture.
        var sites = new List<(double Lat, double Lon, ColonyTerrain Terrain)>();
        double lat0 = info.SiteLatitudeDeg ?? 0, lon0 = info.SiteLongitudeDeg ?? 0;
        // Only sites where the founding Spaceport Complex fits, as a colony would be founded: the generated relief as it is, earthworks
        // grading the runway and pads where the natural fall is at most 0.08.
        for (int i = 0; i < 60 && sites.Count < 12; i++)
        {
            double lat = Math.Clamp(lat0 + (i % 6 - 2.5) * 4, -60, 60), lon = lon0 + (i / 6 - 4.5) * 7;
            var generated = ColonyTerrain.Generate(surface, lat, lon, rules);
            // A trial on a copy: reserving grades the terrain it is given.
            string? why = ColonyComplexes.ReserveAtFounding(new ColonyLayoutDB(Copy(generated)), game.StartingGameData);
            TestContext.Out.WriteLine($"site {lat:0.0}, {lon:0.0}: {generated.Rivers.Count} rivers, wet {generated.Water.Count(w => w != TerrainWater.None) / (double)generated.Water.Count:P0}: {why ?? "founding complex fits"}");
            if (why == null)
                sites.Add((lat, lon, generated));
        }
        Assert.That(sites, Is.Not.Empty, "no site fits a founding complex");
        static double WetShare(ColonyTerrain t) => t.Water.Count(w => w != TerrainWater.None) / (double)t.Water.Count;
        static double Rough(ColonyTerrain t) => Enumerable.Range(0, t.Water.Count).Average(t.SteepnessAt);
        var dry = sites.Where(s => WetShare(s.Terrain) < 0.02).DefaultIfEmpty(sites[0]).ToList();
        var rolling = dry.MaxBy(s => Rough(s.Terrain) is var r && r < 0.08 ? r : 0);
        var river = sites.Where(s => s.Terrain.Rivers.Any(r => r.Kind == TerrainWater.River)).DefaultIfEmpty(sites[0])
            .MaxBy(s => s.Terrain.RegionalRoads.Count + s.Terrain.Rivers.Count);
        var tight = sites.OrderByDescending(s => WetShare(s.Terrain) + Rough(s.Terrain)).First();

        var inner = new List<ComponentInstance> { spaceport };
        if (airfield != null) inner.Add(airfield);
        if (shipyard != null) inner.Add(shipyard);
        var many = others.Concat(others).ToList();
        var hilly = sites.Where(s => WetShare(s.Terrain) < 0.15).DefaultIfEmpty(sites[0]).MaxBy(s => Rough(s.Terrain));
        var scenes = new List<Scene>();
        void Write(string name, Entity at, ColonyTerrain ground, List<ComponentInstance> facilities) => scenes.Add(Lay(name, at, ground, facilities));
        Write("small", colony, sites[0].Terrain, new List<ComponentInstance> { spaceport });
        Write("medium", colony, rolling.Terrain, inner.Concat(others.Take(18)).ToList());
        Write("large", colony, sites[0].Terrain, inner.Concat(many.Take(90)).ToList());
        Write("river", colony, river.Terrain, inner.Concat(others.Take(30)).ToList());
        Write("constrained", colony, tight.Terrain, inner.Concat(others.Take(24)).ToList());
        Write("hilly", colony, hilly.Terrain, inner.Concat(others.Take(40)).ToList());
        return scenes;
    }

    /// <summary>The same ground as generated, in arrays of its own, for each picture to grade its own copy.</summary>
    static ColonyTerrain Copy(ColonyTerrain t)
        => new(t.Source, t.Frame, t.CellM, t.Columns, t.Rows, t.HeightsM.ToArray(), t.Ground.ToArray(), t.Water.ToArray(), t.Ways.ToArray(),
            t.Rivers, t.RegionalRoads);

    static Scene Lay(string name, Entity colony, ColonyTerrain terrain, List<ComponentInstance> facilities)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var data = colony.Manager!.Game!.StartingGameData;
        var layout = new ColonyLayoutDB(Copy(terrain));
        // As ColonyLayouts.Ensure makes a colony's layout.
        ColonyComplexes.ReserveAtFounding(layout, data);
        ColonyPlacement.RerouteRegionalRoads(layout);
        foreach (var complex in layout.Complexes.Where(c => c.Founding))
            ColonyPlacement.ConnectComplex(layout, complex);
        int refused = 0;
        // A fresh instance per copy, as a live install would have: the same design may be placed many times.
        foreach (var facility in facilities)
            if (ColonyLayouts.Place(colony, layout, new ComponentInstance(facility.Design), true, out string? reason) == null)
            {
                refused++;
                TestContext.Out.WriteLine($"{name}: {facility.Design.Name} refused: {reason}");
            }
        TestContext.Out.WriteLine($"{name}: laid out in {watch.ElapsedMilliseconds} ms");
        return new Scene(name, colony, terrain, layout, refused);
    }

    internal static void Write(Scene scene)
    {
        var (name, _, terrain, layout, refused) = scene;
        string dir = Environment.GetEnvironmentVariable("ITEM64_PREVIEW_DIR") ?? "/tmp";
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"item64-v6-{name}.png");
        TestContext.Out.WriteLine($"{path}: {terrain.Source}, {terrain.Rivers.Count} rivers, {layout.Plots.Count} plots ({layout.Plots.Count(p => p.Status == PlotStatus.Built)} built, "
            + $"{refused} refused), {layout.Roads.Count} roads, {layout.Roads.Sum(r => r.Bridges.Count)} bridges, complexes {string.Join(", ", layout.Complexes.Select(c => c.Variant))}");
        var canvas = new Canvas(Width, Height);
        Draw(canvas, layout, name);
        Save(path, canvas.Pixels, Width, Height);
    }

    static void Draw(Canvas canvas, ColonyLayoutDB layout, string name)
    {
        var terrain = layout.Terrain;
        // Frame what is built and reserved, with room round it, kept on the map.
        var points = layout.Plots.SelectMany(p => p.Envelope.Corners()).Concat(layout.Complexes.SelectMany(c => c.ReservedBoundary))
            .Concat(layout.ClearanceZones.SelectMany(z => z.Polygon)).ToList();
        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X), minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        double margin = Math.Max(150, 0.12 * Math.Max(maxX - minX, maxY - minY));
        minX -= margin; maxX += margin; minY -= margin; maxY += margin;
        // The map's own extent, colony frame. The view is kept on it: past its edge there are no cells, and sampling there would only
        // repeat the edge cells (HeightAt clamps), drawing streaks.
        double mapMinX = -terrain.Frame.OriginInTerrainM.X, mapMaxX = mapMinX + terrain.LengthM;
        double mapMinY = -terrain.Frame.OriginInTerrainM.Y, mapMaxY = mapMinY + terrain.WidthM;
        (minX, maxX) = (Math.Max(minX, mapMinX), Math.Min(maxX, mapMaxX));
        (minY, maxY) = (Math.Max(minY, mapMinY), Math.Min(maxY, mapMaxY));
        double scale = Math.Min(Width / (maxX - minX), Height / (maxY - minY));
        // The picture's other axis shows more than the frame: slide it back onto the map where the map is wide enough.
        static double OnMap(double centre, double half, double lo, double hi) => hi - lo <= 2 * half ? (lo + hi) / 2 : Math.Clamp(centre, lo + half, hi - half);
        double cx = OnMap((minX + maxX) / 2, Width / 2.0 / scale, mapMinX, mapMaxX), cy = OnMap((minY + maxY) / 2, Height / 2.0 / scale, mapMinY, mapMaxY);
        (double X, double Y) Px(Vec2 p) => (Width / 2.0 + (p.X - cx) * scale, Height / 2.0 - (p.Y - cy) * scale);
        Vec2 World(int x, int y) => new(cx + (x + 0.5 - Width / 2.0) / scale, cy - (y + 0.5 - Height / 2.0) / scale);
        bool OffMap(Vec2 w) => w.X < mapMinX || w.X > mapMaxX || w.Y < mapMinY || w.Y > mapMaxY;

        // The ground: height tint with a hill shade, 5 m contours, steep ground reddish, water by kind.
        var heights = new double[Width * Height];
        double lo = double.MaxValue, hi = double.MinValue;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (OffMap(World(x, y)))
                    continue;
                double h = terrain.HeightAt(World(x, y));
                heights[y * Width + x] = h;
                lo = Math.Min(lo, h);
                hi = Math.Max(hi, h);
            }
        double step = Math.Max(2, Math.Round((hi - lo) / 25));
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                var w = World(x, y);
                if (OffMap(w))
                {
                    canvas.Set(x, y, 90, 90, 90, 1);
                    continue;
                }
                double h = heights[y * Width + x];
                double t = hi > lo ? (h - lo) / (hi - lo) : 0.5;
                // A neighbour off the map is taken as level with this pixel, so the map's edge draws neither a shade nor a contour.
                double east = x + 1 < Width && !OffMap(World(x + 1, y)) ? heights[y * Width + x + 1] : h;
                double south = y + 1 < Height && !OffMap(World(x, y + 1)) ? heights[(y + 1) * Width + x] : h;
                double hx = east - h, hy = south - h;
                double shade = Math.Clamp(1 - (hx - hy) * scale * 0.6, 0.75, 1.15);
                var (r, g, b) = (150 + 60 * t, 175 + 35 * t, 120 + 40 * t);
                int cell = terrain.CellAt(w);
                if (cell >= 0 && terrain.SteepnessAt(cell) > ColonyTerrain.BuildingSlopeLimit)
                    (r, g, b) = (r * 0.6 + 190 * 0.4, g * 0.6 + 120 * 0.4, b * 0.6 + 100 * 0.4);
                var water = terrain.WaterAt(w);
                if (water == TerrainWater.River || water == TerrainWater.Lake)
                    (r, g, b, shade) = (70, 130, 210, 1);
                else if (water == TerrainWater.Sea)
                    (r, g, b, shade) = (45, 95, 175, 1);
                else if (water == TerrainWater.Frozen)
                    (r, g, b, shade) = (200, 225, 240, 1);
                else if (water == TerrainWater.Lava)
                    (r, g, b, shade) = (230, 90, 30, 1);
                else if (water != TerrainWater.None)
                    (r, g, b, shade) = (55, 110, 190, 1);
                else if (Math.Floor(h / step) != Math.Floor(east / step) || Math.Floor(h / step) != Math.Floor(south / step))
                    (r, g, b) = (r * 0.7, g * 0.7, b * 0.65);
                canvas.Set(x, y, r * shade, g * shade, b * shade, 1);
            }
        foreach (var river in terrain.Rivers)
        {
            var colour = river.Kind == TerrainWater.Lava ? (230.0, 90.0, 30.0) : river.Kind == TerrainWater.Frozen ? (200.0, 225.0, 240.0) : (60.0, 120.0, 205.0);
            canvas.Line(river.CentreM.Select(Px).ToList(), Math.Max(2, 2 * river.HalfWidthM * scale), colour, 1);
        }

        // Reserved ground: faint fills and outlines for the complexes, corridors and approach zones.
        foreach (var complex in layout.Complexes)
        {
            var poly = complex.ReservedBoundary.Select(Px).ToList();
            canvas.Fill(poly, (255, 255, 255), 0.12);
            canvas.Outline(poly, 2, (255, 255, 255), 0.75);
            if (complex.GrowthCorridor is { } corridor)
            {
                var c = corridor.Corners().Select(Px).ToList();
                canvas.Fill(c, (250, 220, 120), 0.10);
                canvas.Outline(c, 1.5, (250, 220, 120), 0.6);
            }
        }
        foreach (var zone in layout.ClearanceZones)
        {
            var poly = zone.Polygon.Select(Px).ToList();
            var colour = zone.Kind == ClearanceKind.Approach ? (240.0, 110.0, 110.0) : (240.0, 160.0, 230.0);
            canvas.Fill(poly, colour, 0.14);
            canvas.Outline(poly, 1.5, colour, 0.7);
        }

        // Roads, then bridges over them.
        foreach (var road in layout.Roads.OrderBy(r => r.Kind == LayoutRoadKind.Regional ? 0 : 1))
        {
            double width = Math.Max(road.Kind == LayoutRoadKind.Regional ? 3 : 2, road.WidthM * scale);
            var grey = road.Kind == LayoutRoadKind.Regional ? (95.0, 95.0, 100.0) : road.Kind == LayoutRoadKind.Taxiway ? (75.0, 75.0, 80.0) : (120.0, 120.0, 125.0);
            canvas.Line(road.Points.Select(Px).ToList(), width + 1.5, (50, 50, 55), 0.8);
            canvas.Line(road.Points.Select(Px).ToList(), width, grey, 1);
            foreach (var bridge in road.Bridges)
            {
                var deck = new List<(double, double)> { Px(bridge.FromM), Px(bridge.ToM) };
                canvas.Line(deck, width + 4, (90, 80, 65), 1);
                canvas.Line(deck, width + 1.5, (225, 215, 190), 1);
            }
        }

        // Earthworks: each graded pad level and pale, with a brown cut-and-fill embankment round it.
        foreach (var graded in terrain.Graded)
        {
            var pad = graded.Pad.Expanded(terrain.CellM / 2).Corners().Select(Px).ToList();
            canvas.Fill(pad, (205, 190, 150), 0.55);
            canvas.Outline(pad, 3, (130, 95, 55), 0.85);
        }

        // Plots: the shared runway, reserved member slots faint, built lots filled by kind at their saved angles.
        foreach (var plot in layout.Plots.OrderBy(p => p.Role == ColonyComplexes.RunwayRole ? 0 : 1))
        {
            var envelope = plot.Envelope.Corners().Select(Px).ToList();
            if (plot.Role == ColonyComplexes.RunwayRole)
            {
                bool drawn = layout.Plots.Any(p => p.ComplexId == plot.ComplexId && p.Status == PlotStatus.Built && (p.Role == "spaceport" || p.Role == "airfield"));
                canvas.Fill(envelope, (60, 60, 65), drawn ? 1 : 0.25);
                if (drawn)
                    canvas.Line(new List<(double, double)> { Px(plot.Envelope.Centre - plot.Envelope.Along * plot.Envelope.Length * 0.45),
                        Px(plot.Envelope.Centre + plot.Envelope.Along * plot.Envelope.Length * 0.45) }, 1.5, (240, 240, 240), 0.9);
                continue;
            }
            if (plot.Status != PlotStatus.Built || plot.Footprint is not { } footprint)
            {
                canvas.Outline(envelope, 1.5, (255, 255, 255), 0.55);
                continue;
            }
            var colour = ColourOf(plot);
            if (plot.ComplexId != null)
                canvas.Outline(envelope, 1, (255, 255, 255), 0.4);
            var corners = footprint.Corners().Select(Px).ToList();
            canvas.Fill(corners, colour, 1);
            canvas.Outline(corners, 1.2, (30, 30, 30), 0.9);
            // The entrance side, so the turn reads.
            var front = footprint.Centre + footprint.Across * (footprint.Width / 2);
            canvas.Line(new List<(double, double)> { Px(footprint.Centre), Px(front) }, 1.5, (30, 30, 30), 0.6);
        }
        foreach (var complex in layout.Complexes)
            foreach (var pad in complex.LaunchPads)
            {
                var at = Px(pad.PositionM);
                canvas.Disc(at, 4, (250, 250, 250), 1);
                var to = Px(pad.PositionM + new Vec2(Math.Cos(pad.DownrangeRad), Math.Sin(pad.DownrangeRad)) * (60 / Math.Max(scale, 0.05) * scale + 40));
                canvas.Line(new List<(double, double)> { at, to }, 1.5, (250, 250, 250), 0.7);
            }

        // The colony's middle (the site), so the edge placement reads.
        canvas.Disc(Px(new Vec2(0, 0)), 6, (20, 20, 20), 1);
        canvas.Disc(Px(new Vec2(0, 0)), 3, (250, 230, 60), 1);

        // A scale bar of 500 m.
        double bar = 500 * scale;
        canvas.Line(new List<(double, double)> { (20, Height - 20), (20 + bar, Height - 20) }, 4, (20, 20, 20), 1);
    }

    static (double, double, double) ColourOf(ColonyPlot plot)
    {
        switch (plot.Role)
        {
            case "spaceport": return (235, 235, 245);
            case "airfield": return (130, 170, 235);
            case "shipyard": return (240, 170, 60);
        }
        // Each kind its own colour, steady from run to run.
        uint hash = 2166136261;
        foreach (char c in plot.Role + "|" + plot.DesignId)
            hash = (hash ^ c) * 16777619;
        double hue = hash % 360;
        return Hsv(hue, 0.6, 0.9);
    }

    static (double, double, double) Hsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return ((r + m) * 255, (g + m) * 255, (b + m) * 255);
    }

    sealed class Canvas
    {
        readonly int _w, _h;
        public readonly byte[] Pixels;

        public Canvas(int w, int h)
        {
            _w = w;
            _h = h;
            Pixels = new byte[w * h * 4];
        }

        public void Set(int x, int y, double r, double g, double b, double a)
        {
            if (x < 0 || y < 0 || x >= _w || y >= _h)
                return;
            int i = (y * _w + x) * 4;
            Pixels[i] = (byte)Math.Clamp(Pixels[i] * (1 - a) + r * a, 0, 255);
            Pixels[i + 1] = (byte)Math.Clamp(Pixels[i + 1] * (1 - a) + g * a, 0, 255);
            Pixels[i + 2] = (byte)Math.Clamp(Pixels[i + 2] * (1 - a) + b * a, 0, 255);
            Pixels[i + 3] = 255;
        }

        /// <summary>Fills a simple polygon, even-odd, scan line by scan line.</summary>
        public void Fill(List<(double X, double Y)> poly, (double R, double G, double B) c, double a)
        {
            if (poly.Count < 3)
                return;
            int y0 = Math.Max(0, (int)Math.Floor(poly.Min(p => p.Y))), y1 = Math.Min(_h - 1, (int)Math.Ceiling(poly.Max(p => p.Y)));
            var xs = new List<double>();
            for (int y = y0; y <= y1; y++)
            {
                double sy = y + 0.5;
                xs.Clear();
                for (int i = 0; i < poly.Count; i++)
                {
                    var p = poly[i];
                    var q = poly[(i + 1) % poly.Count];
                    if ((p.Y <= sy) != (q.Y <= sy))
                        xs.Add(p.X + (sy - p.Y) / (q.Y - p.Y) * (q.X - p.X));
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                    for (int x = Math.Max(0, (int)Math.Round(xs[k])); x < Math.Min(_w, (int)Math.Round(xs[k + 1])); x++)
                        Set(x, y, c.R, c.G, c.B, a);
            }
        }

        public void Outline(List<(double X, double Y)> poly, double width, (double, double, double) c, double a)
        {
            if (poly.Count < 2)
                return;
            Line(poly.Append(poly[0]).ToList(), width, c, a);
        }

        /// <summary>A polyline of the given width, each piece a quad and each joint a disc.</summary>
        public void Line(List<(double X, double Y)> points, double width, (double, double, double) c, double a)
        {
            for (int i = 0; i + 1 < points.Count; i++)
            {
                var p = points[i];
                var q = points[i + 1];
                double dx = q.X - p.X, dy = q.Y - p.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9)
                    continue;
                double nx = -dy / len * width / 2, ny = dx / len * width / 2;
                Fill(new List<(double, double)> { (p.X + nx, p.Y + ny), (q.X + nx, q.Y + ny), (q.X - nx, q.Y - ny), (p.X - nx, p.Y - ny) }, c, a);
                if (i > 0 && width > 2.5)
                    Disc(p, width / 2, c, a);
            }
        }

        public void Disc((double X, double Y) at, double radius, (double R, double G, double B) c, double a)
        {
            for (int y = (int)(at.Y - radius); y <= (int)(at.Y + radius) + 1; y++)
                for (int x = (int)(at.X - radius); x <= (int)(at.X + radius) + 1; x++)
                    if ((x + 0.5 - at.X) * (x + 0.5 - at.X) + (y + 0.5 - at.Y) * (y + 0.5 - at.Y) <= radius * radius)
                        Set(x, y, c.R, c.G, c.B, a);
        }
    }

    static void Save(string path, byte[] rgba, int width, int height)
    {
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            var surface = SDL.CreateSurfaceFrom(width, height, SDL.PixelFormat.ABGR8888, handle.AddrOfPinnedObject(), width * 4);
            Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
            SDL.DestroySurface(surface);
        }
        finally
        {
            handle.Free();
        }
    }
}
