using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A made-up hit with a keyframe cell grid, so the Hit Replay viewer's grid playback can be seen before a grid engine
    /// records real keyframes. A 60 m × 20 m ship, nose left on screen, takes a kinetic round on its port side (+Y, the bottom of the
    /// view) above the reactor: the entry hole grows, hot plasma rings it, debris flies out and integrity falls. Viewer only;
    /// never put in the store.
    /// </summary>
    public static class DamageReplayDemo
    {
        public const int KeyframeCount = 90;
        const double CellM = 0.5;
        const double WidthM = 60, HeightM = 20;
        const double DurationS = 0.09;

        const byte Armor = 0, Structure = 1, Engine = 2, Tank = 3, Magazine = 4, Crew = 5, Reactor = 6, Plasma = 7, Debris = 8;

        static readonly IReadOnlyList<DamageReplayMaterial> Materials = new[]
        {
            new DamageReplayMaterial(DamageMaterials.ArmorKeyPrefix + "demo-steel", BlockContents.Armor),
            new DamageReplayMaterial("demo-structure", BlockContents.Structure),
            new DamageReplayMaterial("component:demo-engine", BlockContents.Machinery),
            new DamageReplayMaterial("component:demo-tank", BlockContents.Fuel),
            new DamageReplayMaterial("component:demo-magazine", BlockContents.Explosive),
            new DamageReplayMaterial("component:demo-crew", BlockContents.Crew),
            new DamageReplayMaterial("component:demo-reactor", BlockContents.Electronics),
            new DamageReplayMaterial("demo-plasma", null),
            new DamageReplayMaterial("demo-debris", null),
        };

        /// <summary>The demo hit. <paramref name="sequence"/> should not clash with the store's (which counts up from 1).</summary>
        public static DamageReplayRecord Build(long sequence, DateTime gameTime)
        {
            var outline = new List<Vec2d> { new(-30, -8), new(15, -8), new(30, 0), new(15, 8), new(-30, 8) };
            var zones = new List<DamageReplayZone>
            {
                new("engine", new Rect2d(-28, -6, 10, 12), BlockShape.Rectangle, BlockContents.Machinery, 0, 0),
                new("tank", new Rect2d(-15, -5, 10, 10), BlockShape.Circle, BlockContents.Fuel, 0, 5),
                new("reactor", new Rect2d(1, -6, 9, 12), BlockShape.Rectangle, BlockContents.Electronics, 0, 0),
                new("magazine", new Rect2d(12, 1, 7, 5), BlockShape.Rectangle, BlockContents.Explosive, 0, 0),
                new("crew", new Rect2d(12, -6, 7, 5), BlockShape.Rectangle, BlockContents.Crew, 0, 0),
            };
            var zoneMaterial = new Dictionary<string, byte>
            {
                ["engine"] = Engine, ["tank"] = Tank, ["reactor"] = Reactor, ["magazine"] = Magazine, ["crew"] = Crew,
            };
            var scene = new DamageReplayScene("demo-grid", WidthM, HeightM, outline, zones, Materials);

            int cols = (int)(WidthM / CellM), rows = (int)(HeightM / CellM);
            var bounds = new Rect2d(-WidthM / 2, -HeightM / 2, WidthM, HeightM);
            Vec2d centreOf(int c, int r) => new(bounds.X + (c + 0.5) * CellM, bounds.Y + (r + 0.5) * CellM);

            // The undamaged ship: armour skin two cells deep, components where their zones are, structure elsewhere.
            var baseCells = new byte[cols * rows];
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                var p = centreOf(c, r);
                byte m = DamageReplayGridRaster.EmptyCell;
                if (Inside(outline, p))
                {
                    m = Structure;
                    foreach (var z in zones)
                    {
                        bool inZone = z.Shape == BlockShape.Circle
                            ? (p - z.BoundsM.Center).Length <= z.RadiusM
                            : z.BoundsM.Contains(p);
                        if (inZone)
                            m = zoneMaterial[z.SlotId];
                    }
                    const double skin = 2 * CellM;
                    if (!Inside(outline, p + new Vec2d(skin, 0)) || !Inside(outline, p + new Vec2d(-skin, 0))
                        || !Inside(outline, p + new Vec2d(0, skin)) || !Inside(outline, p + new Vec2d(0, -skin)))
                        m = Armor;
                }
                baseCells[r * cols + c] = m;
            }

            // The round comes straight down from port onto the reactor.
            var entry = new Vec2d(5, 8);
            var dir = new Vec2d(0, -1);
            var rng = new Random(1234);
            var particles = Enumerable.Range(0, 60).Select(i =>
            {
                // Two thirds go on with the round, spreading; the rest spall back out of the entry hole.
                bool spall = i % 3 == 0;
                double angle = (rng.NextDouble() - 0.5) * (spall ? 2.2 : 1.0);
                double speed = (spall ? 120 : 160) * (0.5 + rng.NextDouble());
                var heading = spall ? new Vec2d(0, 1) : dir;
                double cos = Math.Cos(angle), sin = Math.Sin(angle);
                return (Velocity: new Vec2d(heading.X * cos - heading.Y * sin, heading.X * sin + heading.Y * cos) * speed,
                    Start: rng.NextDouble() * DurationS * 0.4);
            }).ToList();

            var keyframes = new List<ReplayKeyframe>();
            for (int k = 0; k < KeyframeCount; k++)
            {
                double p = k / (double)(KeyframeCount - 1);
                double t = p * DurationS;
                double depth = Math.Min(p * 1.6, 1) * 13;
                double core = 0.4 + 1.6 * p;
                double hot = core + 1.2 * (1 - p) + 0.3;
                double hurt = hot + 3 + 2 * p;
                var cells = (byte[])baseCells.Clone();
                var integrity = new float[cells.Length];
                for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    integrity[i] = 1f;
                    if (cells[i] == DamageReplayGridRaster.EmptyCell)
                        continue;
                    double d = DistanceToSegment(centreOf(c, r), entry, entry + dir * depth);
                    if (d < core)
                        cells[i] = DamageReplayGridRaster.EmptyCell;
                    else if (d < hot)
                    {
                        cells[i] = Plasma;
                        integrity[i] = (float)(0.3 + 0.7 * (1 - p));
                    }
                    else if (d < hurt)
                        integrity[i] = (float)(1 - p * (1 - (d - hot) / (hurt - hot)));
                }
                foreach (var (velocity, start) in particles)
                {
                    if (t < start)
                        continue;
                    var at = entry + velocity * (t - start);
                    int c = (int)Math.Floor((at.X - bounds.X) / CellM), r = (int)Math.Floor((at.Y - bounds.Y) / CellM);
                    if (c < 0 || c >= cols || r < 0 || r >= rows)
                        continue;
                    cells[r * cols + c] = Debris;
                    integrity[r * cols + c] = 0.8f;
                }
                keyframes.Add(new ReplayKeyframe(t, "plan", bounds, cols, rows, cells, integrity));
            }

            var moments = new List<ReplayMoment>
            {
                new(0, "impact on port armour"),
                new(DurationS * 0.12, "armour breached"),
                new(DurationS * 0.3, "reactor hit", "reactor"),
                new(DurationS * 0.62, "round stopped"),
            };
            var replay = new DamageReplay(moments, keyframes, Array.Empty<ReplayFrame>(), Array.Empty<ReplayTrack>());
            var impacts = new List<DamageReplayImpact> { new("Kinetic", new Vec3d(5, 12, 0), new Vec3d(0, -1, 0), 4e7, "demo") };
            var slots = new List<DamageReplaySlot>
            {
                new("engine", "Demo Engine", 1f, 1f, false),
                new("tank", "Demo Fuel Tank", 1f, 1f, false),
                new("reactor", "Demo Reactor", 1f, 0f, true),
                new("magazine", "Demo Magazine", 1f, 0.8f, false),
                new("crew", "Demo Crew Quarters", 1f, 0.9f, false),
            };
            return new DamageReplayRecord(sequence, gameTime, 0, "DEMO grid ship", 0, "demo-grid", DamageStatus.Completed,
                "Demo: a made-up grid replay, not a real hit.", scene, impacts, replay, slots, 2, 1, false);
        }

        /// <summary>Even-odd point in polygon.</summary>
        static bool Inside(IReadOnlyList<Vec2d> poly, Vec2d p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var a = poly[i];
                var b = poly[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        static double DistanceToSegment(Vec2d p, Vec2d a, Vec2d b)
        {
            var ab = b - a;
            double len2 = ab.X * ab.X + ab.Y * ab.Y;
            double u = len2 > 0 ? Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1) : 0;
            return (p - (a + ab * u)).Length;
        }
    }
}
