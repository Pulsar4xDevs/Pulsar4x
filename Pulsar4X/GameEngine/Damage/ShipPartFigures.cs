using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Damage
{
    /// <summary>What a face of a ship part's figure is made of; the view gives each its colour (<see cref="ShipPartFigures.Colour"/>).</summary>
    public enum ShipPartPaint : byte
    {
        /// <summary>The colour of the part's category, and darker and paler shades of it.</summary>
        Side, SideDark, SidePale,
        Metal, Steel, Dark, Copper, Foil, Burnt, White, Hazard,
        /// <summary>A window with no light behind it, one with, a sensor's or laser's lens, a solar cell.</summary>
        Glass, Lit, Lens, Cell,
        /// <summary>A reactor's or drive's glow.</summary>
        Glow,
        /// <summary>The second liquid of a tank of two.</summary>
        Oxidiser,
    }

    /// <summary>
    /// How a ship part looks: nozzles, tanks with their bands and valves, racks of missiles, rows of windows, worked out from the part's zones
    /// (<see cref="ZoneSolid3D.ZoneId"/>), so it has the part's own size and stays inside its zones' box. For the views only: the damage
    /// model, the fit and the picking go by the solids themselves.
    /// <para>Parts of the same shape share one figure (<see cref="Of"/>), made once in the part's own frame: X aft to fore, Y across, Z up.</para>
    /// </summary>
    public static class ShipPartFigures
    {
        /// <summary>A figure in the part's own frame, metres: each corner once, and each triangle's corners (counter-clockwise from outside), normal and paint.</summary>
        public sealed record Figure(Vector3[] Points, (int A, int B, int C)[] Triangles, Vector3[] Normals, ShipPartPaint[] Paints);

        /// <summary>A figure where the part stands: the middle of its first zone and the ways its own X, Y and Z point.</summary>
        public readonly record struct Placed(Figure Figure, Vector3 Origin, Vector3 Axis, Vector3 Across, Vector3 Up)
        {
            public Vector3 Point(int i) => Origin + Turn(Figure.Points[i]);
            public Vector3 Normal(int triangle) => Turn(Figure.Normals[triangle]);
            Vector3 Turn(Vector3 v) => Axis * v.X + Across * v.Y + Up * v.Z;
        }

        /// <summary>The zones that have a look here. A part with any other keeps its plain solids: a building, a ground vehicle's parts, a hull section.</summary>
        static readonly HashSet<string> Known = new(StringComparer.Ordinal)
        {
            "wall", "contents", "tank-shell", "racks", "cargo-handling",
            "pressure-hull", "berths", "cabins", "life-support", "bridge", "computer-core", "observation-deck", "blast-shell",
            "nozzle", "magnetic-nozzle", "chamber", "reactor-core", "turbopumps", "shadow-shield", "magnets", "plasma-chamber", "rf-generators",
            "ion-optics", "discharge-chamber", "propellant-feed", "power-processing",
            "field-coils-port", "field-coils-starboard", "power-core", "field-projector", "capacitor-banks", "containment", "field-generator",
            "shield", "core", "coolant-loop", "power-conversion", "casing", "cells", "busbars", "battery-management",
            "fins-port", "fins-starboard", "thermocouples", "heat-source", "converter", "housing", "fuel-feed", "stack", "power-conditioning",
            "pressure-vessel", "steam-loop", "turbine", "generator", "condenser", "vacuum-vessel", "blanket",
            "electronics", "aperture", "fire-control-computer", "power-supply", "cold-plate", "spectrometer", "transmitter", "radar-antenna",
            "isolation-mount", "gradiometer", "cryocooler",
            "capacitors", "magazine", "rails", "breech", "barrel", "barrels", "mount-drive", "fire-director", "tracking-sensor", "turret",
            "heat-sink", "cavity", "autoloader", "launch-tube", "exhaust-plenum",
            "power-control", "ore-processing", "drive-motors", "drill-head", "bay", "work-pods", "truss", "grapples",
            "hangar", "shuttle", "gantry-frame", "fabrication-machinery", "stores", "control-room",
        };

        /// <summary>The zone ids of solids that are drawn as they are, in one paint: a warp drive's ring, the plate that a part is mounted on, a solar array.</summary>
        public const string Ring = "ring", RingBlock = "ring-block", RingPylon = "ring-pylon", MountPlate = "mount-plate", SolarHub = "solar-hub", SolarBoom = "solar-boom", SolarCells = "solar-cells";
        /// <summary>A station's frame, and a plain body of one.</summary>
        public const string Frame = "station-frame", Body = "station-body";

        /// <summary>
        /// Item 47 R3: whether a solid is one the officers look out of, out in the open (a Command Room's observation deck or tower). The
        /// map draws such a part whole, over the hull moulded round it (<see cref="ShipMapModels"/>).
        /// </summary>
        public static bool IsOutInTheOpen(ZoneSolid3D solid) => solid.ZoneId is "observation-deck";

        /// <summary>What such a solid is made of; null for any other.</summary>
        public static ShipPartPaint? PaintOf(ZoneSolid3D solid) => solid.ZoneId switch
        {
            Ring => ShipPartPaint.SideDark,
            RingBlock or Body => ShipPartPaint.Side,
            RingPylon or MountPlate or SolarBoom or Frame => ShipPartPaint.Steel,
            SolarHub or "gimbal" => ShipPartPaint.Metal,
            SolarCells or "panels" => ShipPartPaint.Cell,
            _ => null,
        };

        /// <summary>One figure for each shape of part. Dropped when there are many: a design whose part is being resized makes a new one at every step.</summary>
        static readonly ConcurrentDictionary<string, Figure> Cache = new(StringComparer.Ordinal);
        const int MostKept = 600;

        /// <summary>
        /// The figure of a placed part, or null when it has none and is drawn as its solids. The solids that the figure does not stand for go
        /// in <paramref name="rest"/>: a warp drive's ring, the plate that a part is mounted on.
        /// </summary>
        /// <param name="fine">With all its small detail; else what can be seen of a part a few pixels across.</param>
        public static Placed? Of(IReadOnlyList<ReplaySolid3D> solids, bool fine, List<ReplaySolid3D> rest)
        {
            rest.Clear();
            ZoneSolid3D? first = null;
            (Vec3d Axis, Vec3d Across, Vec3d Up) frame = default;
            var zones = new List<Zone>();
            var key = new StringBuilder(fine ? "f" : "c");
            ZoneSolid3D? last = null;
            foreach (var s in solids)
            {
                var z = s.Solid;
                if (z.ZoneId is not { } id || z.BendM != null || PaintOf(z) != null)
                {
                    rest.Add(s);
                    continue;
                }
                if (!Known.Contains(id) && !BayDoorSpans.IsDoorZone(id))
                    return null;
                if (first == null)
                {
                    first = z;
                    frame = ZoneSolids.Frame(z);
                }
                else if (frame.Axis.Dot(ZoneSolids.Frame(z).Axis) < 0.9999)
                {
                    rest.Add(s);
                    continue;
                }
                // A zone of several materials is several solids, each a span of the one.
                if (ReferenceEquals(z, last) || last != null && z == last)
                {
                    if (s.IsContents)
                        zones[^1].Liquids++;
                    continue;
                }
                last = z;
                var d = z.CenterM - first.CenterM;
                var zone = new Zone(id, z, (float)d.Dot(frame.Axis), (float)d.Dot(frame.Across), (float)d.Dot(frame.Up)) { Liquids = s.IsContents ? 1 : 0 };
                zones.Add(zone);
            }
            if (first == null || zones.Any(z => !(z.L > 1e-3f && z.W > 1e-3f && z.H > 1e-3f)))
                return null;
            foreach (var z in zones)
                z.AddKey(key);
            string shape = key.ToString();
            if (!Cache.TryGetValue(shape, out var figure))
            {
                if (Cache.Count >= MostKept)
                    Cache.Clear();
                figure = Cache.GetOrAdd(shape, new Maker(zones, fine).Make());
            }
            return new Placed(figure, V(first.CenterM), V(frame.Axis), V(frame.Across), V(frame.Up));
        }

        /// <summary>
        /// What a part is drawn as, in every view: its figure, if it has one, and the solids drawn as they are. <see cref="Painted"/>
        /// when its faces have paints (<see cref="Colour"/>); else the part is in its category's one colour.
        /// </summary>
        public readonly record struct Look(Placed? Figure, IReadOnlyList<ReplaySolid3D> Solids, bool Painted)
        {
            /// <summary>What one of <see cref="Solids"/> is made of.</summary>
            public static ShipPartPaint PaintOf(ReplaySolid3D solid) => ShipPartFigures.PaintOf(solid.Solid) ?? ShipPartPaint.Side;
        }

        /// <summary>
        /// The one choice of how a part looks, for the designers' 3D views and the map's near model alike.
        /// <paramref name="rest"/> is scratch for the solids beside the figure.
        /// </summary>
        public static Look LookOf(IReadOnlyList<ReplaySolid3D> solids, bool fine, List<ReplaySolid3D> rest)
        {
            var figure = Of(solids, fine, rest);
            IReadOnlyList<ReplaySolid3D> drawn = figure == null ? solids : rest;
            bool painted = figure != null;
            for (int i = 0; !painted && i < drawn.Count; i++)
                painted = PaintOf(drawn[i].Solid) != null;
            return new Look(figure, drawn, painted);
        }

        /// <summary>The colour of a ship part's category (<see cref="DesignModel3D.CategoryOf"/>); null for a word that is no ship part's.</summary>
        public static Vector3? CategoryColour(string category) => category switch
        {
            "Reactor" => new Vector3(0.70f, 0.45f, 0.95f),
            "Engine" => new Vector3(0.95f, 0.50f, 0.15f),
            "FuelTank" => new Vector3(0.25f, 0.80f, 0.35f),
            "Magazine" => new Vector3(0.95f, 0.30f, 0.80f),
            "Bridge" => new Vector3(0.30f, 0.55f, 1.00f),
            "Sensor" => new Vector3(0.25f, 0.85f, 0.90f),
            "Weapon" => new Vector3(0.90f, 0.20f, 0.25f),
            "Cargo" => new Vector3(0.60f, 0.45f, 0.28f),
            // Structural supports: bright, as they are thin.
            "Structure" => new Vector3(1.00f, 0.85f, 0.30f),
            // Hull sections, and a part being dragged onto one (HullAssemblyEditor).
            "HullSection" => new Vector3(0.72f, 0.76f, 0.84f),
            "HullSectionGood" => new Vector3(0.35f, 0.95f, 0.55f),
            "HullSectionTight" => new Vector3(1.00f, 0.65f, 0.20f),
            "HullSectionLoose" => new Vector3(0.65f, 0.70f, 0.80f),
            "GhostGood" => new Vector3(0.35f, 0.95f, 0.55f),
            "GhostTight" => new Vector3(1.00f, 0.65f, 0.20f),
            "GhostLoose" => new Vector3(0.65f, 0.70f, 0.80f),
            "Other" => new Vector3(0.58f, 0.60f, 0.66f),
            _ => null,
        };

        /// <summary>The colour of a face of a part whose category has <paramref name="side"/>.</summary>
        public static Vector3 Colour(ShipPartPaint paint, Vector3 side) => paint switch
        {
            ShipPartPaint.Side => Vector3.Lerp(side, new Vector3(0.5f), 0.12f),
            ShipPartPaint.SideDark => Vector3.Lerp(side, new Vector3(0.10f, 0.11f, 0.13f), 0.48f),
            ShipPartPaint.SidePale => Vector3.Lerp(side, new Vector3(0.93f), 0.50f),
            ShipPartPaint.Metal => new(0.66f, 0.69f, 0.74f),
            ShipPartPaint.Steel => new(0.42f, 0.45f, 0.50f),
            ShipPartPaint.Dark => new(0.17f, 0.18f, 0.21f),
            ShipPartPaint.Copper => new(0.80f, 0.48f, 0.28f),
            ShipPartPaint.Foil => new(0.86f, 0.70f, 0.34f),
            ShipPartPaint.Burnt => new(0.36f, 0.27f, 0.26f),
            ShipPartPaint.White => new(0.88f, 0.89f, 0.90f),
            ShipPartPaint.Hazard => new(0.95f, 0.74f, 0.12f),
            ShipPartPaint.Glass => new(0.09f, 0.15f, 0.24f),
            ShipPartPaint.Lit => new(1.00f, 0.90f, 0.62f),
            ShipPartPaint.Lens => new(0.30f, 0.62f, 0.98f),
            ShipPartPaint.Cell => new(0.13f, 0.20f, 0.46f),
            ShipPartPaint.Glow => new(0.55f, 0.95f, 1.00f),
            _ => new(0.36f, 0.58f, 0.88f),
        };

        static Vector3 V(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

        /// <summary>One zone in the part's own frame: its middle and size.</summary>
        sealed class Zone
        {
            public readonly string Id;
            public readonly ZoneSolid3D Solid;
            public readonly float X, Y, Z, L, W, H;
            /// <summary>How many liquids or other contents fill it.</summary>
            public int Liquids;

            public Zone(string id, ZoneSolid3D solid, float x, float y, float z)
            {
                (Id, Solid, X, Y, Z) = (id, solid, x, y, z);
                (L, W, H) = ((float)solid.LengthM, (float)solid.WidthM, (float)solid.HeightM);
            }

            public float Aft => X - L / 2;
            public float Fore => X + L / 2;
            /// <summary>The smaller of its width and height.</summary>
            public float S => Math.Min(W, H);
            /// <summary>Along it, 0 at the aft end to 1 at the fore end.</summary>
            public float At(float share) => Aft + share * L;
            public bool Round => Solid.Section == null && (Solid.Form != SolidForm.Cuboid || Solid.Elliptic);

            public void AddKey(StringBuilder key)
            {
                key.Append('|').Append(Id).Append((int)Solid.Form).Append(Solid.Elliptic ? 'e' : '-').Append(Solid.Domed ? 'd' : '-').Append(Solid.Dish ? 'h' : '-')
                    .Append(Solid.HollowLengthM > 0 ? 's' : '-').Append(Liquids);
                foreach (float v in new[] { X, Y, Z, L, W, H })
                    key.Append(',').Append(((int)MathF.Round(v * 1000)).ToString(CultureInfo.InvariantCulture));
                foreach (var p in Solid.Section ?? (IReadOnlyList<Vec2d>)Array.Empty<Vec2d>())
                    key.Append(';').Append((int)Math.Round(p.X * 1000)).Append(' ').Append((int)Math.Round(p.Y * 1000));
            }
        }

        sealed class Maker
        {
            readonly List<Zone> _zones;
            readonly bool _fine;
            readonly int _sides;
            readonly List<Vector3> _points = new();
            readonly Dictionary<Vector3, int> _at = new();
            readonly List<(int, int, int)> _tris = new();
            readonly List<Vector3> _normals = new();
            readonly List<ShipPartPaint> _paints = new();
            readonly Vector3 _min = new(float.MaxValue), _max = new(float.MinValue);

            public Maker(List<Zone> zones, bool fine)
            {
                (_zones, _fine, _sides) = (zones, fine, fine ? 20 : 8);
                foreach (var z in zones)
                {
                    var half = new Vector3(z.L, z.W, z.H) / 2;
                    _min = Vector3.Min(_min, new Vector3(z.X, z.Y, z.Z) - half);
                    _max = Vector3.Max(_max, new Vector3(z.X, z.Y, z.Z) + half);
                }
            }

            public Figure Make()
            {
                foreach (var z in _zones)
                    if (!_zones.Any(o => o != z && Hides(o, z)))
                        Draw(z);
                return new Figure(_points.ToArray(), _tris.ToArray(), _normals.ToArray(), _paints.ToArray());
            }

            /// <summary>Whether a zone is wholly inside a closed one: the works inside a housing.</summary>
            static bool Hides(Zone o, Zone z)
            {
                if (o.Id == "gantry-frame" || !(o.Solid.HollowLengthM > 0) && o.Id is not ("tank-shell" or "magnets"))
                    return false;
                const float t = 0.01f;
                return z.Aft >= o.Aft - t && z.Fore <= o.Fore + t && Math.Abs(z.Y - o.Y) + z.W / 2 <= o.W / 2 + t && Math.Abs(z.Z - o.Z) + z.H / 2 <= o.H / 2 + t;
            }

            bool Has(string id) => _zones.Any(z => z.Id == id);

            void Draw(Zone z)
            {
                switch (z.Id)
                {
                    case "wall" when Has("racks"): MissileRack(z); break;
                    case "wall" when Has("cargo-handling"): CargoHold(z); break;
                    case "wall" or "tank-shell" or "contents": Tank(z); break;
                    case "bay": CargoHold(z); break;
                    case "hangar": Hangar(z); break;
                    case "gantry-frame": Frame(z); break;
                    case "stores": Capacitors(z); break;
                    case "truss": OpenFrame(z); break;
                    case "pressure-hull" when Has("observation-deck"): CommandRoom(z); break;
                    case "pressure-hull": Habitat(z, Has("bridge")); break;
                    case "observation-deck": ObservationDeck(Lowered(z)); break;
                    case "blast-shell": BlastShell(z); break;

                    case "nozzle" or "magnetic-nozzle": Nozzle(z); break;
                    case "chamber" or "plasma-chamber" or "discharge-chamber": Chamber(z); break;
                    case "turbopumps" or "rf-generators" or "power-processing": Pumps(z); break;
                    case "ion-optics": Grid(z); break;
                    case "magnets" or "field-coils-port" or "field-coils-starboard": Coils(z); break;
                    case "field-projector" or "containment": Orb(z, ShipPartPaint.Side, ShipPartPaint.Glow); break;
                    case "capacitor-banks" or "capacitors": Capacitors(z); break;

                    case "shield" or "reactor-core" or "power-core" or "pressure-vessel": Vessel(z); break;
                    case "vacuum-vessel": Tokamak(z); break;
                    case "turbine": Fins(z, ShipPartPaint.Metal, 7); break;
                    case "generator" or "drive-motors" or "heat-sink": Fins(z, ShipPartPaint.SideDark, 10); break;
                    case "casing": Battery(z); break;
                    case "housing" when Has("stack"): Fins(z, ShipPartPaint.Foil, 14); break;
                    case "thermocouples": Fins(z, ShipPartPaint.SideDark, 12); break;
                    case "condenser" or "cold-plate" or "shadow-shield": Plate(z); break;

                    case "housing": Instrument(z); break;
                    case "aperture" when z.Solid.Dish: Dish(z); break;
                    case "aperture": Orb(z, ShipPartPaint.White, ShipPartPaint.Lens); break;

                    case "magazine": Magazine(z); break;
                    case "autoloader" or "breech": Breech(z); break;
                    case "rails": Rails(z); break;
                    case "barrel": Barrel(z); break;
                    case "barrels": Barrels(z); break;
                    case "turret": Turret(z); break;
                    case "launch-tube": LaunchTubes(z); break;
                    case "fire-director" or "tracking-sensor": Director(z); break;
                    case "drill-head": Drill(z); break;
                    default: Machine(z); break;
                }
            }

            // ---- shapes ----

            void Tri(Vector3 a, Vector3 b, Vector3 c, ShipPartPaint paint)
            {
                // Nothing reaches out of the part's box.
                a = Vector3.Clamp(a, _min, _max);
                b = Vector3.Clamp(b, _min, _max);
                c = Vector3.Clamp(c, _min, _max);
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-14f)
                    return;
                _tris.Add((Corner(a), Corner(b), Corner(c)));
                _normals.Add(Vector3.Normalize(normal));
                _paints.Add(paint);
            }

            int Corner(Vector3 p)
            {
                if (!_at.TryGetValue(p, out int i))
                {
                    _at[p] = i = _points.Count;
                    _points.Add(p);
                }
                return i;
            }

            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, ShipPartPaint paint)
            {
                Tri(a, b, c, paint);
                Tri(a, c, d, paint);
            }

            /// <summary>The section of a zone, counter-clockwise from the fore end, about its middle: its own polygon, round, or a box with its corners cut.</summary>
            Vector2[] Outline(Zone z)
            {
                if (z.Solid.Section is { Count: >= 3 } own)
                    return own.Select(p => new Vector2((float)p.X, (float)p.Y)).ToArray();
                return z.Round ? Ellipse(z.W, z.H, _sides) : Box(z.W, z.H, z.S * 0.07f);
            }

            static Vector2[] Ellipse(float w, float h, int sides)
                => Enumerable.Range(0, sides).Select(k => MathF.SinCos(2 * MathF.PI * k / sides)).Select(t => new Vector2(t.Cos * w / 2, t.Sin * h / 2)).ToArray();

            static Vector2[] Box(float w, float h, float cut)
            {
                float a = w / 2, b = h / 2, c = cut;
                return c <= 0 ? new Vector2[] { new(a, -b), new(a, b), new(-a, b), new(-a, -b) }
                    : new Vector2[] { new(a, c - b), new(a, b - c), new(a - c, b), new(c - a, b), new(-a, b - c), new(-a, c - b), new(c - a, -b), new(a - c, -b) };
            }

            /// <summary>A section drawn out along the part, <c>Scale</c> times its size at each station (aft to fore), closed at the ends; seen from inside when <paramref name="inside"/>.</summary>
            void Loft(Vector2[] o, float y, float z, ShipPartPaint paint, bool inside, params (float X, float Scale)[] at)
            {
                int n = o.Length;
                Vector3 P(int i, int k) => new(at[i].X, y + o[k % n].X * at[i].Scale, z + o[k % n].Y * at[i].Scale);
                for (int i = 0; i + 1 < at.Length; i++)
                    for (int k = 0; k < n; k++)
                        if (inside)
                            Quad(P(i, k), P(i + 1, k), P(i + 1, k + 1), P(i, k + 1), paint);
                        else
                            Quad(P(i, k), P(i, k + 1), P(i + 1, k + 1), P(i + 1, k), paint);
                if (inside)
                    return;
                Vector3 aft = new(at[0].X, y, z), fore = new(at[^1].X, y, z);
                for (int k = 0; k < n; k++)
                {
                    if (at[0].Scale > 0)
                        Tri(aft, P(0, k + 1), P(0, k), paint);
                    if (at[^1].Scale > 0)
                        Tri(fore, P(at.Length - 1, k), P(at.Length - 1, k + 1), paint);
                }
            }

            void Loft(Zone z, ShipPartPaint paint, params (float X, float Scale)[] at) => Loft(Outline(z), z.Y, z.Z, paint, false, at);

            /// <summary>A band round a zone, <paramref name="width"/> long about <paramref name="x"/>.</summary>
            void Hoop(Zone z, float x, float width, float scale, ShipPartPaint paint)
            {
                float a = Math.Clamp(x - width / 2, z.Aft, z.Fore - width);
                Loft(z, paint, (a, scale), (a + width, scale));
            }

            /// <summary>A band that is open in the middle, for one round a part's open end.</summary>
            void OpenHoop(Vector2[] o, Zone z, float x0, float x1, float k0, float k1, float inner, ShipPartPaint paint)
                => Shell(o, z, paint, new[] { (x0, inner), (x0, k0), (x1, k1), (x1, inner) });

            /// <summary>A block with its middle at a point.</summary>
            void Block(float x, float y, float z, float l, float w, float h, ShipPartPaint paint)
                => Loft(Box(w, h, 0), y, z, paint, false, (x - l / 2, 1), (x + l / 2, 1));

            /// <summary>A round bar from one point to another, as thick at each end as told (its diameter).</summary>
            void Rod(Vector3 a, Vector3 b, float da, float db, ShipPartPaint paint, int sides = 0)
            {
                sides = sides > 0 ? sides : _fine ? 8 : 5;
                var way = b - a;
                if (way.LengthSquared() < 1e-10f)
                    return;
                way = Vector3.Normalize(way);
                var u = Vector3.Normalize(Vector3.Cross(Math.Abs(way.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ, way));
                var v = Vector3.Cross(way, u);
                Vector3 P(Vector3 c, float d, int k)
                {
                    var (sin, cos) = MathF.SinCos(2 * MathF.PI * (k % sides) / sides);
                    return c + (u * cos + v * sin) * (d / 2);
                }
                for (int k = 0; k < sides; k++)
                {
                    Quad(P(a, da, k), P(a, da, k + 1), P(b, db, k + 1), P(b, db, k), paint);
                    Tri(a, P(a, da, k + 1), P(a, da, k), paint);
                    Tri(b, P(b, db, k), P(b, db, k + 1), paint);
                }
            }

            /// <summary>Where a ray from the middle of a section at an angle (degrees, 0 across, 90 up) leaves it.</summary>
            static Vector2 Ray(Vector2[] o, float degrees)
            {
                var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);
                var way = new Vector2(cos, sin);
                for (int i = 0; i < o.Length; i++)
                {
                    Vector2 p = o[i], e = o[(i + 1) % o.Length] - p;
                    float det = way.X * -e.Y + way.Y * e.X;
                    if (Math.Abs(det) < 1e-9f)
                        continue;
                    float t = (p.X * -e.Y + p.Y * e.X) / det, s = (way.X * p.Y - way.Y * p.X) / det;
                    if (t > 0 && s >= -1e-4f && s <= 1.0001f)
                        return way * t;
                }
                return o[0];
            }

            /// <summary>A panel lying on a zone's skin, from angle to angle (degrees) and between two stations: it stands from <paramref name="k0"/> to <paramref name="k1"/> times the section's size.</summary>
            void Panel(Zone z, float x0, float x1, float from, float to, float k0, float k1, ShipPartPaint paint)
            {
                var o = Outline(z);
                var angles = new List<float> { from, to };
                foreach (var p in o)
                {
                    float a = MathF.Atan2(p.Y, p.X) * 180 / MathF.PI;
                    for (a -= 720; a < to - 0.5f; a += 360)
                        if (a > from + 0.5f)
                            angles.Add(a);
                }
                angles.Sort();
                var rim = angles.Select(a => Ray(o, a)).ToList();
                Vector3 P(float x, int i, float k) => new(x, z.Y + rim[i].X * k, z.Z + rim[i].Y * k);
                for (int i = 0; i + 1 < rim.Count; i++)
                {
                    Quad(P(x0, i, k1), P(x0, i + 1, k1), P(x1, i + 1, k1), P(x1, i, k1), paint);
                    Quad(P(x0, i, k0), P(x0, i + 1, k0), P(x0, i + 1, k1), P(x0, i, k1), paint);
                    Quad(P(x1, i, k1), P(x1, i + 1, k1), P(x1, i + 1, k0), P(x1, i, k0), paint);
                }
                int l = rim.Count - 1;
                Quad(P(x0, 0, k0), P(x0, 0, k1), P(x1, 0, k1), P(x1, 0, k0), paint);
                Quad(P(x0, l, k1), P(x0, l, k0), P(x1, l, k0), P(x1, l, k1), paint);
            }

            /// <summary>A point on a zone's skin.</summary>
            Vector3 Skin(Zone z, float x, float degrees, float scale)
            {
                var p = Ray(Outline(z), degrees) * scale;
                return new Vector3(x, z.Y + p.X, z.Z + p.Y);
            }

            /// <summary>How many pieces about <paramref name="each"/> long go into a length.</summary>
            static int Count(float length, float each, int least, int most) => Math.Clamp((int)MathF.Round(length / Math.Max(each, 1e-3f)), least, most);

            /// <summary>The angles in the middles of a box's or bay's big sides; of a round part, eight even ones.</summary>
            static readonly float[] Eight = { 22.5f, 67.5f, 112.5f, 157.5f, 202.5f, 247.5f, 292.5f, 337.5f };

            // ---- tanks, holds and rooms ----

            /// <summary>A tank: rounded ends with a valve at each, weld bands, two feed pipes, a gauge and a manhole; a tank of two liquids in two colours.</summary>
            void Tank(Zone z)
            {
                var liquids = _zones.FirstOrDefault(c => c.Id == "contents" && c.Liquids > 1);
                float r = z.S / 2, stub = Math.Min(0.03f * z.L, 0.12f * r);
                float head = z.Solid.Domed ? Math.Min(0.5f * r, z.L / 4) : Math.Min(0.16f * r, z.L / 8);
                const float body = 0.965f;
                (float, float)[] End(bool fore)
                {
                    int rings = _fine ? 5 : 3;
                    var end = Enumerable.Range(0, rings + 1).Select(i => MathF.SinCos(MathF.PI / 2 * i / rings))
                        .Select(t => (X: head * (1 - t.Sin), K: body * t.Cos)).Reverse();
                    return fore ? end.Reverse().Select(e => (z.Fore - stub - e.X, e.K)).ToArray() : end.Select(e => (z.Aft + stub + e.X, e.K)).Reverse().Reverse().ToArray();
                }
                var aft = End(false).OrderBy(e => e.Item1).ToArray();
                var fore = End(true).OrderBy(e => e.Item1).ToArray();
                float split = z.At(0.5f);
                Loft(z, ShipPartPaint.Side, aft.Append((split, body)).ToArray());
                Loft(z, liquids != null ? ShipPartPaint.Oxidiser : ShipPartPaint.Side, fore.Prepend((split, body)).ToArray());
                float a = z.Aft + stub + head, b = z.Fore - stub - head;
                int bands = Count(b - a, 0.55f * z.S, 2, 7);
                float wide = Math.Max(0.012f * z.L, 0.02f * z.S);
                for (int i = 0; i <= bands; i++)
                    Hoop(z, a + (b - a) * i / bands, wide, i == 0 || i == bands ? 1f : 0.985f, i == 0 || i == bands ? ShipPartPaint.Metal : ShipPartPaint.SideDark);
                // The valves, on a flange at each pole.
                foreach (var (x0, x1) in new[] { (z.Aft, z.Aft + stub + 0.25f * head), (z.Fore - stub - 0.25f * head, z.Fore) })
                {
                    Loft(Ellipse(0.34f * z.S, 0.34f * z.S, 12), z.Y, z.Z, ShipPartPaint.Metal, false, (x0 + stub * 0.5f, 1), (x1 - stub * 0.5f, 1));
                    Loft(Ellipse(0.16f * z.S, 0.16f * z.S, 10), z.Y, z.Z, ShipPartPaint.Copper, false, (x0, 1), (x1, 1));
                }
                foreach (float angle in new[] { 62f, 118f })
                    Rod(Skin(z, a, angle, 0.975f), Skin(z, b, angle, 0.975f), 0.035f * z.S, 0.035f * z.S, ShipPartPaint.Metal, 6);
                foreach (int side in new[] { 0, 180 })
                {
                    // The gauge up the middle of each side, and the manhole beside it.
                    float x = z.At(side == 0 ? 0.40f : 0.60f), l = 0.05f * z.S;
                    Panel(z, x - l, x + l, side - 32, side + 32, 0.95f, 0.982f, ShipPartPaint.SidePale);
                    x = z.At(side == 0 ? 0.62f : 0.38f);
                    l = 0.11f * z.S;
                    Panel(z, x - l, x + l, side - 12, side + 12, 0.95f, 0.984f, ShipPartPaint.Metal);
                    Panel(z, x - 0.7f * l, x + 0.7f * l, side - 8.5f, side + 8.5f, 0.95f, 0.994f, ShipPartPaint.SideDark);
                }
            }

            /// <summary>A hold: containers behind a frame of rings and corner posts, and a pair of doors at each end.</summary>
            void CargoHold(Zone z)
            {
                var o = Outline(z);
                int bays = Count(z.L, 0.42f * z.S, 2, 8);
                float ring = 0.035f * z.S, bay = (z.L - ring) / bays;
                Loft(z, ShipPartPaint.SideDark, (z.Aft + 0.3f * ring, 0.90f), (z.Fore - 0.3f * ring, 0.90f));
                for (int i = 0; i <= bays; i++)
                    OpenHoop(o, z, z.Aft + i * bay, z.Aft + i * bay + ring, 1f, 1f, 0.86f, i == 0 || i == bays ? ShipPartPaint.Metal : ShipPartPaint.Steel);
                // Posts along the corners that are corners, not those of a round hold.
                bool round = o.Length >= 12;
                if (!round)
                    for (int k = 0; k < o.Length; k++)
                    {
                        Vector2 p = o[k] * 0.975f;
                        Rod(new Vector3(z.Aft + ring / 2, z.Y + p.X, z.Z + p.Y), new Vector3(z.Fore - ring / 2, z.Y + p.X, z.Z + p.Y), 0.03f * z.S, 0.03f * z.S, ShipPartPaint.Steel, 4);
                    }
                // The containers, side by side round the hold.
                var spans = new List<(float From, float To)>();
                if (round || o.Length > 8)
                    spans.AddRange(Enumerable.Range(0, 8).Select(k => (k * 45f + 2, k * 45f + 43)));
                else
                    for (int k = 0; k < o.Length; k++)
                    {
                        Vector2 p = o[k], q = o[(k + 1) % o.Length];
                        if ((q - p).Length() < 0.2f * z.S)
                            continue;
                        int across = Count((q - p).Length(), 0.5f * z.S, 1, 3);
                        for (int j = 0; j < across; j++)
                        {
                            Vector2 from = Vector2.Lerp(p, q, (j + 0.05f) / across), to = Vector2.Lerp(p, q, (j + 0.95f) / across);
                            float a = MathF.Atan2(from.Y, from.X) * 180 / MathF.PI, b = MathF.Atan2(to.Y, to.X) * 180 / MathF.PI;
                            spans.Add((a, b < a ? b + 360 : b));
                        }
                    }
                for (int i = 0; i < bays; i++)
                    for (int k = 0; k < spans.Count; k++)
                    {
                        float x0 = z.Aft + ring * 1.4f + i * bay, x1 = z.Aft - ring * 0.4f + (i + 1) * bay;
                        var paint = ((i * 5 + k * 3) % 7) switch { 0 => ShipPartPaint.SidePale, 3 => ShipPartPaint.Steel, 5 => ShipPartPaint.SideDark, _ => ShipPartPaint.Side };
                        Panel(z, x0, x1, spans[k].From, spans[k].To, 0.88f, 0.955f, paint);
                        if (!_fine)
                            continue;
                        // Two ribs on each.
                        for (int j = 1; j <= 2; j++)
                        {
                            float x = x0 + (x1 - x0) * j / 3, w = 0.03f * (x1 - x0), pad = 0.08f * (spans[k].To - spans[k].From);
                            Panel(z, x - w, x + w, spans[k].From + pad, spans[k].To - pad, 0.94f, 0.97f, ShipPartPaint.SideDark);
                        }
                    }
                EndDoors(z, ring);
            }

            /// <summary>A pair of doors in each end of a hold, with their bars.</summary>
            void EndDoors(Zone z, float ring)
            {
                foreach (int end in new[] { -1, 1 })
                {
                    float x = end < 0 ? z.Aft + 0.35f * ring : z.Fore - 0.35f * ring;
                    foreach (int side in new[] { -1, 1 })
                        Block(x, z.Y + side * 0.165f * z.W, z.Z, 0.5f * ring, 0.31f * z.W, 0.62f * z.H, ShipPartPaint.Side);
                    foreach (float y in new[] { -0.24f, -0.09f, 0.09f, 0.24f })
                        Rod(new Vector3(x + end * 0.25f * ring, z.Y + y * z.W, z.Z - 0.29f * z.H), new Vector3(x + end * 0.25f * ring, z.Y + y * z.W, z.Z + 0.29f * z.H), 0.18f * ring, 0.18f * ring, ShipPartPaint.Metal, 4);
                    Block(x, z.Y, z.Z + 0.33f * z.H, 0.6f * ring, 0.66f * z.W, 0.02f * z.H, ShipPartPaint.Hazard);
                }
            }

            /// <summary>A shuttle's bay: a ribbed hull with a big door in each side, striped round its edge.</summary>
            void Hangar(Zone z)
            {
                var o = Outline(z);
                float ring = 0.035f * z.S;
                Loft(z, ShipPartPaint.Side, (z.Aft + 0.3f * ring, 0.93f), (z.Fore - 0.3f * ring, 0.93f));
                int bays = Count(z.L, 0.35f * z.S, 3, 8);
                for (int i = 0; i <= bays; i++)
                {
                    bool end = i == 0 || i == bays;
                    float x = z.Aft + (z.L - ring) * i / bays, k = end ? 1f : 0.965f;
                    OpenHoop(o, z, x, x + ring, k, k, 0.88f, end ? ShipPartPaint.Metal : ShipPartPaint.SideDark);
                }
                foreach (var door in _zones.Where(d => BayDoorSpans.IsDoorZone(d.Id)))
                {
                    int side = door.Y > z.Y ? 0 : 180;
                    float x0 = Math.Max(door.Aft, z.At(0.05f)), x1 = Math.Min(door.Fore, z.At(0.95f)), edge = 0.05f * z.S;
                    float half = MathF.Atan2(0.36f * z.H, z.W / 2) * 180 / MathF.PI;
                    Panel(z, x0, x1, side - half, side + half, 0.9f, 0.975f, ShipPartPaint.Hazard);
                    // Two leaves, each with its ribs.
                    foreach (int up in new[] { -1, 1 })
                    {
                        float a = side + (up < 0 ? -0.9f : 0.03f) * half, b = side + (up < 0 ? -0.03f : 0.9f) * half;
                        Panel(z, x0 + edge, x1 - edge, a, b, 0.9f, 0.988f, ShipPartPaint.Steel);
                        for (int k = 1; k <= 4; k++)
                        {
                            float x = x0 + (x1 - x0) * k / 5;
                            Panel(z, x - 0.012f * z.S, x + 0.012f * z.S, a, b, 0.9f, 1f, ShipPartPaint.Dark);
                        }
                    }
                }
                EndDoors(z, ring);
            }

            /// <summary>A magazine that ships carry their missiles in: end walls, posts and shelves, and the missiles lying between them.</summary>
            void MissileRack(Zone z)
            {
                var o = Outline(z);
                float end = 0.03f * z.L;
                Loft(z, ShipPartPaint.Side, (z.Aft, 1), (z.Aft + end, 1));
                Loft(z, ShipPartPaint.Side, (z.Fore - end, 1), (z.Fore, 1));
                foreach (float s in new[] { 0.35f, 0.65f })
                    Loft(z, ShipPartPaint.SideDark, (z.At(s) - 0.4f * end, 0.99f), (z.At(s) + 0.4f * end, 0.99f));
                if (o.Length < 12)
                    foreach (var p in o)
                        Rod(new Vector3(z.Aft, z.Y + 0.97f * p.X, z.Z + 0.97f * p.Y), new Vector3(z.Fore, z.Y + 0.97f * p.X, z.Z + 0.97f * p.Y), 0.04f * z.S, 0.04f * z.S, ShipPartPaint.Metal, 4);
                Missiles(z, o, z.Aft + end, z.Fore - end, _fine ? 5 : 3);
            }

            /// <summary>Missiles lying side by side in a section: only the outer ones, which are those that can be seen.</summary>
            void Missiles(Zone z, Vector2[] o, float x0, float x1, int across)
            {
                float d = z.S / (across + 0.4f);
                int ny = Math.Max(1, (int)(z.W * 0.97f / d)), nz = Math.Max(1, (int)(z.H * 0.97f / d));
                bool Fits(int i, int j) => i >= 0 && j >= 0 && i < ny && j < nz && At(i, j) is var p && (p.Length() < 1e-3f || Ray(o, MathF.Atan2(p.Y, p.X) * 180 / MathF.PI).Length() * 0.99f > p.Length() + 0.3f * d);
                Vector2 At(int i, int j) => new((i - (ny - 1) / 2f) * d, (j - (nz - 1) / 2f) * d);
                float dia = 0.82f * d, nose = Math.Min(1.6f * dia, 0.3f * (x1 - x0));
                for (int i = 0; i < ny; i++)
                    for (int j = 0; j < nz; j++)
                    {
                        if (!Fits(i, j) || Fits(i - 1, j) && Fits(i + 1, j) && Fits(i, j - 1) && Fits(i, j + 1))
                            continue;
                        var p = At(i, j);
                        var circle = Ellipse(dia, dia, _fine ? 8 : 6);
                        Loft(circle, z.Y + p.X, z.Z + p.Y, ShipPartPaint.White, false, (x0, 1), (x1 - nose, 1));
                        Loft(circle, z.Y + p.X, z.Z + p.Y, ShipPartPaint.Side, false, (x1 - nose, 1), (x1 - 0.4f * nose, 0.72f), (x1, 0));
                        if (_fine)
                            Loft(circle, z.Y + p.X, z.Z + p.Y, ShipPartPaint.Hazard, false, (x1 - 1.5f * nose, 1.05f), (x1 - 1.35f * nose, 1.05f));
                    }
            }

            /// <summary>Rooms with air in them: a hull with ring frames, rows of windows, a hatch at each end and pipes along the top; a bridge has a band of big windows forward.</summary>
            void Habitat(Zone z, bool bridge)
            {
                const float skin = 0.94f;
                float dome = Math.Min(0.10f * z.L, 0.35f * z.S);
                Loft(z, ShipPartPaint.Side, (z.Aft + 0.02f * z.L, 0.55f), (z.Aft + 0.4f * dome, 0.80f), (z.Aft + dome, skin), (z.Fore - dome, skin), (z.Fore - 0.4f * dome, 0.80f), (z.Fore - 0.02f * z.L, 0.55f));
                float a = z.Aft + dome, b = z.Fore - dome, frame = 0.03f * z.S;
                // Bays about as long as a cabin, but never so many that they run together.
                int bays = Count(b - a, Math.Max(2.2f, 0.36f * z.S), 2, 6);
                float bay = (b - a) / bays;
                for (int i = 0; i <= bays; i++)
                    Hoop(z, a + i * bay, frame, i == 0 || i == bays ? 1f : 0.985f, i == 0 || i == bays ? ShipPartPaint.Metal : ShipPartPaint.SidePale);
                int big = bridge ? Math.Max(1, bays / 2) : 0;
                for (int i = 0; i < bays - big; i++)
                    Windows(z, a + i * bay + frame, a + (i + 1) * bay - frame, i);
                if (big > 0)
                {
                    float x0 = b - big * bay + 0.10f * bay, x1 = b - 0.08f * bay;
                    Panel(z, x0, x1, -34, 214, 0.92f, 0.965f, ShipPartPaint.Dark);
                    int panes = _fine ? 9 : 5;
                    for (int k = 0; k < panes; k++)
                    {
                        float from = -30 + 240f * k / panes, to = -30 + 240f * (k + 1) / panes;
                        Panel(z, x0 + 0.12f * (x1 - x0), x1 - 0.12f * (x1 - x0), from + 3, to - 3, 0.92f, 0.993f, k % 4 == 1 ? ShipPartPaint.Lit : ShipPartPaint.Lens);
                    }
                }
                // The air plant's pipes and boxes along the top and the keel.
                float end = big > 0 ? b - big * bay : b;
                foreach (float angle in new[] { 78f, 102f, 262f, 278f })
                    Rod(Skin(z, a, angle, 0.97f), Skin(z, angle < 180 ? end : b, angle, 0.97f), 0.03f * z.S, 0.03f * z.S, angle < 180 ? ShipPartPaint.Metal : ShipPartPaint.Copper, 5);
                Panel(z, a + 0.25f * bay, a + 0.75f * bay, 70, 110, 0.94f, 0.995f, ShipPartPaint.Steel);
                // A hatch in each end.
                foreach (int way in new[] { -1, 1 })
                {
                    float x0 = way < 0 ? z.Aft : z.Fore - 0.03f * z.L, x1 = x0 + 0.03f * z.L, tip = way < 0 ? 0.010f * z.L : 0;
                    Loft(Ellipse(0.42f * z.S, 0.42f * z.S, 14), z.Y, z.Z, ShipPartPaint.Metal, false, (x0 + tip, 1), (x1 - 0.010f * z.L + tip, 1));
                    Loft(Ellipse(0.30f * z.S, 0.30f * z.S, 12), z.Y, z.Z, ShipPartPaint.SideDark, false, (x0, 1), (x1, 1));
                }
            }

            /// <summary>
            /// Item 47 R3: a habitat bay's windows, two decks of them down each side, between two stations. Near, each is an upright pane
            /// in a frame of four bars laid round it, not under it, so no face covers another and the map's depth sort cannot put the
            /// frame over the glass. Seen from further off (not fine) each deck of a bay is one strip of glass, which still reads as a
            /// row of windows a few pixels high. One window in three is dark: somebody is asleep.
            /// </summary>
            void Windows(Zone z, float x0, float x1, int bayIndex)
            {
                const float pane = 0.975f, bar = 0.985f, sill = 0.992f;
                // A window about a metre high, half as wide, on any size of room; the bars a tenth of it.
                float degrees = Math.Clamp(0.5f / (z.S / 2) * 57.3f, 4.5f, 8.5f);
                float high = z.S / 2 * degrees / 57.3f, wide = 0.55f * high, fa = 0.22f * degrees, fx = 0.22f * high;
                foreach (float row in new[] { 24f, -8f, 156f, 188f })
                {
                    if (!_fine)
                    {
                        var paint = (bayIndex + (int)row) % 3 == 0 ? ShipPartPaint.Glass : ShipPartPaint.Lit;
                        Panel(z, x0 + 0.08f * (x1 - x0), x1 - 0.08f * (x1 - x0), row - degrees, row + degrees, 0.92f, pane, paint);
                        continue;
                    }
                    int lights = Count(x1 - x0, Math.Max(3.2f * wide, 0.85f), 1, 4);
                    for (int j = 0; j < lights; j++)
                    {
                        float x = x0 + (j + 0.5f) / lights * (x1 - x0);
                        var glass = (bayIndex * 7 + j * 3 + (int)row) % 3 == 0 ? ShipPartPaint.Glass : ShipPartPaint.Lit;
                        Panel(z, x - wide, x + wide, row - degrees, row + degrees, 0.92f, pane, glass);
                        // The frame: a post each side, a head above and a deeper sill below, each beside the pane.
                        Panel(z, x - wide - fx, x - wide, row - degrees - 1.6f * fa, row + degrees + fa, 0.92f, bar, ShipPartPaint.Metal);
                        Panel(z, x + wide, x + wide + fx, row - degrees - 1.6f * fa, row + degrees + fa, 0.92f, bar, ShipPartPaint.Metal);
                        Panel(z, x - wide, x + wide, row + degrees, row + degrees + fa, 0.92f, bar, ShipPartPaint.Metal);
                        Panel(z, x - wide, x + wide, row - degrees - 1.6f * fa, row - degrees, 0.92f, sill, ShipPartPaint.SidePale);
                    }
                }
            }

            /// <summary>How much of a Command Room's height its room and deck take, below the control tower on its roof.</summary>
            const float RoomShare = (float)ShipSceneBuilder.BridgeRoomShare;

            /// <summary>A zone of a Command Room as low in its box as the room stands under the tower (<see cref="RoomShare"/>).</summary>
            static Zone Lowered(Zone z)
                => new(z.Id, z.Solid with { HeightM = z.H * RoomShare }, z.X, z.Y, z.Z - z.H * (1 - RoomShare) / 2);

            /// <summary>
            /// Item 47 R3: a Command Room: the room low in its box (the habitat, its bridge windows forward), and a control tower standing on
            /// its roof over the bridge: a short stalk, a cab glazed all round under a roof that overhangs it, and a mast with a beacon.
            /// All of it is inside the room's own box, so the damage model's solid is the room and the tower alike.
            /// </summary>
            void CommandRoom(Zone z)
            {
                var room = Lowered(z);
                Habitat(room, true);
                var bridge = _zones.FirstOrDefault(o => o.Id == "bridge") ?? z;
                float top = z.Z + z.H / 2, roof = room.Z + room.H / 2, up = top - roof;
                // Item 47 R4: industrial faceted polygonal bridge cab with wide chunky-framed wraparound windows
                // and a subtle open-plan deck with console shapes visible through the glass. Stays strictly inside z's box.
                float maxHalfL = Math.Min(z.Fore - bridge.X, bridge.X - z.Aft);
                float hl = Math.Min(Math.Min(0.48f * bridge.L, 0.30f * z.L), Math.Max(0.1f, maxHalfL - 0.02f * z.L));
                float hw = 0.44f * z.W;
                float cx = bridge.X, cy = z.Y;

                // 8-sided chamfered industrial polygon (angled prow + wide side wings + flat armoured aft bulkhead).
                static Vector2[] CabPoly(float halfL, float halfW) => new[]
                {
                    new Vector2( halfL,        -0.46f * halfW), // 0: front-starboard corner
                    new Vector2( halfL,         0.46f * halfW), // 1: front-port corner
                    new Vector2( 0.42f * halfL, halfW),         // 2: mid-fore port wing
                    new Vector2(-0.46f * halfL, halfW),         // 3: mid-aft port wing
                    new Vector2(-halfL,         0.56f * halfW), // 4: aft-port corner
                    new Vector2(-halfL,        -0.56f * halfW), // 5: aft-starboard corner
                    new Vector2(-0.46f * halfL,-halfW),         // 6: mid-aft starboard wing
                    new Vector2( 0.42f * halfL,-halfW),         // 7: mid-fore starboard wing
                };

                void Prism(Vector2[] poly, float z0, float z1, ShipPartPaint sidePaint, ShipPartPaint capPaint, bool caps = true)
                {
                    int n = poly.Length;
                    for (int k = 0; k < n; k++)
                    {
                        var p0 = poly[k];
                        var p1 = poly[(k + 1) % n];
                        Quad(
                            new Vector3(cx + p0.X, cy + p0.Y, z0),
                            new Vector3(cx + p1.X, cy + p1.Y, z0),
                            new Vector3(cx + p1.X, cy + p1.Y, z1),
                            new Vector3(cx + p0.X, cy + p0.Y, z1),
                            sidePaint);
                    }
                    if (!caps) return;
                    var botC = new Vector3(cx, cy, z0);
                    var topC = new Vector3(cx, cy, z1);
                    for (int k = 0; k < n; k++)
                    {
                        var p0 = poly[k];
                        var p1 = poly[(k + 1) % n];
                        Tri(botC, new Vector3(cx + p1.X, cy + p1.Y, z0), new Vector3(cx + p0.X, cy + p0.Y, z0), capPaint);
                        Tri(topC, new Vector3(cx + p0.X, cy + p0.Y, z1), new Vector3(cx + p1.X, cy + p1.Y, z1), capPaint);
                    }
                }

                float stalkTop = roof + 0.16f * up;
                float sillTop = stalkTop + 0.14f * up;
                float headerBot = top - 0.22f * up;
                float roofTop = top - 0.11f * up;

                // 1. Chamfered octagonal pedestal stalk + metal collar
                Prism(CabPoly(0.54f * hl, 0.52f * hw), roof, stalkTop, ShipPartPaint.SideDark, ShipPartPaint.SideDark, caps: false);
                Prism(CabPoly(0.62f * hl, 0.60f * hw), stalkTop - 0.04f * up, stalkTop, ShipPartPaint.Metal, ShipPartPaint.Metal, caps: true);

                // 2. Polygonal lower deck bulkhead & chunky overhanging metal sill
                var deckPoly = CabPoly(hl, hw);
                var sillPoly = CabPoly(Math.Min(maxHalfL, 1.03f * hl), Math.Min(0.495f * z.W, 1.03f * hw));
                Prism(deckPoly, stalkTop, sillTop - 0.035f * up, ShipPartPaint.Side, ShipPartPaint.SideDark, caps: true);
                Prism(sillPoly, sillTop - 0.035f * up, sillTop, ShipPartPaint.Metal, ShipPartPaint.Metal, caps: true);

                // 3. Open-plan interior deck + subtle console shapes (no room dividers) visible behind the wraparound glass
                var innerPoly = CabPoly(0.84f * hl, 0.84f * hw);
                Prism(innerPoly, sillTop, sillTop + 0.04f * up, ShipPartPaint.SidePale, ShipPartPaint.SidePale, caps: true);
                // Small aft-centre tactical core / lift shaft (open plan around front and sides)
                Block(cx - 0.42f * hl, cy, (sillTop + headerBot) / 2, 0.36f * hl, 0.42f * hw, headerBot - sillTop, ShipPartPaint.SideDark);
                if (_fine)
                {
                    // Central command dais + 3 angled forward console shapes on the open deck
                    float conH = 0.36f * (headerBot - sillTop);
                    float conZ = sillTop + 0.04f * up + conH / 2;
                    Block(cx + 0.02f * hl, cy, conZ, 0.24f * hl, 0.34f * hw, conH, ShipPartPaint.SideDark);
                    Block(cx + 0.05f * hl, cy, sillTop + 0.04f * up + conH + 0.015f * up, 0.18f * hl, 0.28f * hw, 0.03f * up, ShipPartPaint.Lit);
                    foreach (var (fx, fy) in new[] { (0.48f, 0f), (0.34f, 0.46f), (0.34f, -0.46f) })
                    {
                        Block(cx + fx * hl, cy + fy * hw, conZ, 0.16f * hl, 0.20f * hw, conH * 0.85f, ShipPartPaint.SideDark);
                        Block(cx + fx * hl, cy + fy * hw, sillTop + 0.04f * up + conH * 0.88f, 0.12f * hl, 0.16f * hw, 0.03f * up, ShipPartPaint.Lit);
                    }
                }

                // 4. Wide wraparound window band with chunky angled frames (non-overlapping posts and panes for clean painter's sort)
                float winH = headerBot - sillTop;
                float postDepth = 0.08f * Math.Min(hl, hw);
                var glassPoly = CabPoly(0.95f * hl, 0.95f * hw);
                var postOutPoly = CabPoly(hl, hw);
                int pn = deckPoly.Length;
                for (int k = 0; k < pn; k++)
                {
                    var p0 = postOutPoly[k];
                    var p1 = postOutPoly[(k + 1) % pn];
                    var g0 = glassPoly[k];
                    var g1 = glassPoly[(k + 1) % pn];
                    var edge = p1 - p0;
                    float edgeLen = edge.Length();
                    if (edgeLen < 1e-4f) continue;

                    // Edge 4 is the aft bulkhead: solid armoured wall with heavy ribs
                    if (k == 4)
                    {
                        Quad(
                            new Vector3(cx + p0.X, cy + p0.Y, sillTop),
                            new Vector3(cx + p1.X, cy + p1.Y, sillTop),
                            new Vector3(cx + p1.X, cy + p1.Y, headerBot),
                            new Vector3(cx + p0.X, cy + p0.Y, headerBot),
                            ShipPartPaint.Side);
                        continue;
                    }

                    // Wide front/port/starboard facets get 2 window bays with a chunky centre mullion; angled chamfers get 1 wide bay.
                    int bays = (_fine && (k == 0 || k == 2 || k == 6)) ? 2 : 1;
                    float postFrac = Math.Clamp(0.14f / bays, 0.06f, 0.18f);
                    for (int b = 0; b <= bays; b++)
                    {
                        float tMid = (float)b / bays;
                        float tA = Math.Max(0f, tMid - postFrac * (b == 0 || b == bays ? 1.15f : 0.7f));
                        float tB = Math.Min(1f, tMid + postFrac * (b == 0 || b == bays ? 1.15f : 0.7f));
                        var aOut = Vector2.Lerp(p0, p1, tA);
                        var bOut = Vector2.Lerp(p0, p1, tB);
                        var aIn = Vector2.Lerp(g0, g1, tA);
                        var bIn = Vector2.Lerp(g0, g1, tB);
                        // Outer face of chunky post + side jambs (no face behind the glass)
                        Quad(new Vector3(cx + aOut.X, cy + aOut.Y, sillTop), new Vector3(cx + bOut.X, cy + bOut.Y, sillTop),
                             new Vector3(cx + bOut.X, cy + bOut.Y, headerBot), new Vector3(cx + aOut.X, cy + aOut.Y, headerBot),
                             ShipPartPaint.SideDark);
                        if (b < bays)
                            Quad(new Vector3(cx + bOut.X, cy + bOut.Y, sillTop), new Vector3(cx + bIn.X, cy + bIn.Y, sillTop),
                                 new Vector3(cx + bIn.X, cy + bIn.Y, headerBot), new Vector3(cx + bOut.X, cy + bOut.Y, headerBot),
                                 ShipPartPaint.Metal);
                        if (b > 0)
                            Quad(new Vector3(cx + aIn.X, cy + aIn.Y, sillTop), new Vector3(cx + aOut.X, cy + aOut.Y, sillTop),
                                 new Vector3(cx + aOut.X, cy + aOut.Y, headerBot), new Vector3(cx + aIn.X, cy + aIn.Y, headerBot),
                                 ShipPartPaint.Metal);
                    }
                    for (int b = 0; b < bays; b++)
                    {
                        float t0 = (float)b / bays + postFrac * (b == 0 ? 1.15f : 0.7f);
                        float t1 = (float)(b + 1) / bays - postFrac * (b == bays - 1 ? 1.15f : 0.7f);
                        if (t1 <= t0 + 0.02f) continue;
                        var w0 = Vector2.Lerp(g0, g1, t0);
                        var w1 = Vector2.Lerp(g0, g1, t1);
                        var paint = (k == 0 || (k + b) % 3 == 1) ? ShipPartPaint.Lit : ShipPartPaint.Lens;
                        Quad(new Vector3(cx + w0.X, cy + w0.Y, sillTop + 0.04f * winH),
                             new Vector3(cx + w1.X, cy + w1.Y, sillTop + 0.04f * winH),
                             new Vector3(cx + w1.X, cy + w1.Y, headerBot - 0.04f * winH),
                             new Vector3(cx + w0.X, cy + w0.Y, headerBot - 0.04f * winH),
                             paint);
                    }
                }

                // 5. Overhanging chamfered armoured brow/roof + top equipment plate + comms mast & beacon
                var browPoly = CabPoly(Math.Min(maxHalfL, 1.04f * hl), Math.Min(0.495f * z.W, 1.04f * hw));
                Prism(browPoly, headerBot, roofTop, ShipPartPaint.SideDark, ShipPartPaint.SideDark, caps: true);
                Prism(CabPoly(0.66f * hl, 0.64f * hw), roofTop, roofTop + 0.035f * up, ShipPartPaint.Steel, ShipPartPaint.Steel, caps: true);
                float mastX = cx - 0.42f * hl;
                Rod(new Vector3(mastX, cy, roofTop + 0.03f * up), new Vector3(mastX, cy, top - 0.03f * up), 0.07f * hl, 0.04f * hl, ShipPartPaint.Metal, 5);
                Block(mastX, cy, top - 0.025f * up, 0.08f * hl, 0.08f * hl, 0.045f * up, ShipPartPaint.Lit);
            }

            /// <summary>
            /// A Command Room's observation deck, out past the armour: a deck whose nose slopes in under a band of big windows all round it,
            /// a frame where the slope starts, a row of windows down each side, a plate on the roof and glass across its front.
            /// </summary>
            void ObservationDeck(Zone z)
            {
                const float skin = 0.96f, nose = 0.72f;
                float a = z.Aft, slope = z.Fore - 0.32f * z.L, front = z.Fore - 0.012f * z.L;
                Loft(z, ShipPartPaint.Side, (a, skin), (slope, skin), (front, nose));
                Hoop(z, slope, 0.03f * z.L, 1f, ShipPartPaint.Metal);
                // The windows round the slope, in steps as it narrows: panes of glass, one in four with the lights on behind it.
                int steps = _fine ? 4 : 2, panes = _fine ? 10 : 6;
                for (int i = 0; i < steps; i++)
                {
                    float x0 = slope + 0.02f * z.L + (front - slope - 0.04f * z.L) * i / steps, x1 = slope + 0.02f * z.L + (front - slope - 0.04f * z.L) * (i + 1) / steps;
                    float k = skin + (nose - skin) * ((x0 + x1) / 2 - slope) / (front - slope);
                    for (int p = 0; p < panes; p++)
                    {
                        float from = -40 + 260f * p / panes, to = -40 + 260f * (p + 1) / panes;
                        Panel(z, x0, x1, from + 2, to - 2, k - 0.03f, k + 0.012f, p % 4 == 1 ? ShipPartPaint.Lit : ShipPartPaint.Lens);
                    }
                }
                Loft(Outline(z), z.Y, z.Z, ShipPartPaint.Glass, false, (front - 0.004f * z.L, 0.6f), (z.Fore, 0.6f));
                // A row of windows down each side, and the roof plate.
                int lights = Count(slope - a, Math.Max(0.8f, 0.2f * z.S), 1, 6);
                for (int j = 0; j < lights; j++)
                {
                    float x = a + (j + 0.5f) * (slope - a) / lights, half = Math.Min(0.3f * (slope - a) / lights, 0.12f * z.S);
                    foreach (float row in new[] { 8f, 172f })
                        Panel(z, x - half, x + half, row - 7, row + 7, skin - 0.03f, skin + 0.03f, j % 3 == 0 ? ShipPartPaint.Glass : ShipPartPaint.Lit);
                }
                Panel(z, a + 0.08f * (slope - a), slope - 0.08f * (slope - a), 70, 110, skin - 0.02f, skin + 0.03f, ShipPartPaint.Steel);
            }

            /// <summary>A hardened Command Room's blast shell: a plain box under heavy armoured bands and plates, and no windows.</summary>
            void BlastShell(Zone z)
            {
                const float skin = 0.95f;
                float bevel = Math.Min(0.06f * z.L, 0.12f * z.S);
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.8f), (z.Aft + bevel, skin), (z.Fore - bevel, skin), (z.Fore, 0.8f));
                int bands = Count(z.L - 2 * bevel, Math.Max(1.2f, 0.4f * z.S), 2, 6);
                for (int i = 0; i <= bands; i++)
                    Hoop(z, z.Aft + bevel + (z.L - 2 * bevel) * i / bands, 0.05f * z.L, 1f, ShipPartPaint.SideDark);
                // Bolted plates on each face between the bands.
                for (int i = 0; i < bands; i++)
                {
                    float x0 = z.Aft + bevel + (z.L - 2 * bevel) * (i + 0.18f) / bands, x1 = z.Aft + bevel + (z.L - 2 * bevel) * (i + 0.82f) / bands;
                    foreach (float angle in Eight.Where((_, k) => k % 2 == 0))
                        Panel(z, x0, x1, angle + 12, angle + 78, skin - 0.02f, skin + 0.025f, ShipPartPaint.Steel);
                }
            }

            /// <summary>A towing rig: an open frame, its bars crossed, round the grapples.</summary>
            void OpenFrame(Zone z)
            {
                float d = 0.06f * z.S;
                int bays = Count(z.L, z.S, 2, 5);
                Vector3 P(float x, int k)
                {
                    float hw = z.W / 2 - d / 2, hh = z.H / 2 - d / 2;
                    return new Vector3(x, z.Y + ((k + 1) % 4 < 2 ? hw : -hw), z.Z + (k % 4 < 2 ? hh : -hh));
                }
                for (int i = 0; i <= bays; i++)
                {
                    float x = z.Aft + d / 2 + (z.L - d) * i / bays, next = z.Aft + d / 2 + (z.L - d) * (i + 1) / bays;
                    for (int k = 0; k < 4; k++)
                    {
                        Rod(P(x, k), P(x, k + 1), d, d, ShipPartPaint.Steel, 4);
                        if (i == bays)
                            continue;
                        Rod(P(x, k), P(next, k), d, d, ShipPartPaint.Side, 4);
                        Rod(P(i % 2 == 0 ? x : next, k), P(i % 2 == 0 ? next : x, k + 1), 0.7f * d, 0.7f * d, ShipPartPaint.Metal, 4);
                    }
                }
                // The grapples: two arms on a drum, their claws forward.
                float r = 0.5f * z.S;
                Loft(Ellipse(r, r, 12), z.Y, z.Z, ShipPartPaint.Hazard, false, (z.At(0.12f), 1), (z.At(0.40f), 1));
                foreach (int side in new[] { -1, 1 })
                {
                    Vector3 root = new(z.At(0.4f), z.Y + side * 0.12f * z.W, z.Z), elbow = new(z.At(0.68f), z.Y + side * 0.32f * z.W, z.Z), claw = new(z.At(0.95f), z.Y + side * 0.08f * z.W, z.Z);
                    Rod(root, elbow, 0.12f * z.S, 0.10f * z.S, ShipPartPaint.Metal);
                    Rod(elbow, claw, 0.12f * z.S, 0.05f * z.S, ShipPartPaint.Hazard);
                }
            }

            // ---- engines ----

            /// <summary>A nozzle, from its lip at the aft end: burnt skin, cooling pipes down it, stiffening bands, and dark and hot inside.</summary>
            void Nozzle(Zone z)
            {
                var profile = z.Solid.Profile is { Count: >= 2 } own ? own.Select(p => ((float)p.X, (float)p.Y)).ToArray() : new[] { (0f, 1f), (0.6f, 0.45f), (1f, 0.3f) };
                float Width(float s)
                {
                    for (int i = 1; i < profile.Length; i++)
                        if (s <= profile[i].Item1)
                            return profile[i - 1].Item2 + (profile[i].Item2 - profile[i - 1].Item2) * (s - profile[i - 1].Item1) / Math.Max(1e-6f, profile[i].Item1 - profile[i - 1].Item1);
                    return profile[^1].Item2;
                }
                var o = Ellipse(z.W, z.H, _fine ? 24 : 10);
                var stations = profile.Select(p => (X: z.At(p.Item1), K: p.Item2)).ToArray();
                // The skin in two paints, the lip end burnt; open at the lip.
                int cut = Math.Max(1, Array.FindIndex(profile, p => p.Item1 >= 0.4f));
                Shell(o, z, ShipPartPaint.Burnt, stations.Take(cut + 1).ToArray());
                Shell(o, z, ShipPartPaint.Metal, stations.Skip(cut).ToArray());
                Loft(o, z.Y, z.Z, ShipPartPaint.Dark, true, stations.Select(p => (p.X, p.K * 0.94f)).ToArray());
                // The lip between the skin and the inside.
                for (int k = 0; k < o.Length; k++)
                {
                    Vector2 p = o[k], q = o[(k + 1) % o.Length];
                    Vector3 P(Vector2 v, float s) => new(z.Aft, z.Y + v.X * s * stations[0].K, z.Z + v.Y * s * stations[0].K);
                    Quad(P(p, 0.94f), P(q, 0.94f), P(q, 1), P(p, 1), ShipPartPaint.Metal);
                }
                float throat = profile.Min(p => p.Item2);
                float neck = profile.First(p => p.Item2 <= throat + 1e-4f).Item1;
                Loft(Ellipse(z.W, z.H, 12), z.Y, z.Z, z.Id == "nozzle" ? ShipPartPaint.Lit : ShipPartPaint.Glow, false, (z.At(Math.Max(0.02f, neck - 0.04f)), throat * 0.8f), (z.At(neck), throat * 0.8f));
                foreach (float s in _fine ? new[] { 0.06f, 0.22f, 0.42f } : new[] { 0.06f })
                    OpenHoop(o, z, z.At(s - 0.022f), z.At(s + 0.022f), Math.Min(1, Width(s - 0.022f) + 0.03f), Math.Min(1, Width(s + 0.022f) + 0.03f), Width(s + 0.022f) - 0.02f,
                        s < 0.1f ? ShipPartPaint.Metal : ShipPartPaint.Side);
                if (!_fine)
                    return;
                for (int k = 0; k < 12; k++)
                {
                    float angle = 2 * MathF.PI * (k + 0.5f) / 12;
                    var way = new Vector2(MathF.Cos(angle) * z.W / 2, MathF.Sin(angle) * z.H / 2);
                    Vector3 At(float s) => new(z.At(s), z.Y + way.X * Width(s), z.Z + way.Y * Width(s));
                    for (float s = 0.06f; s < neck - 0.05f; s += 0.2f)
                        Rod(At(s), At(Math.Min(neck, s + 0.2f)), 0.028f * z.S, 0.028f * z.S, ShipPartPaint.Copper, 4);
                }
            }

            /// <summary>The outside of a zone between stations, <c>K</c> times its section's size at each, without ends.</summary>
            void Shell(Vector2[] o, Zone z, ShipPartPaint paint, (float X, float K)[] at)
            {
                for (int i = 0; i + 1 < at.Length; i++)
                    for (int k = 0; k < o.Length; k++)
                    {
                        Vector2 p = o[k], q = o[(k + 1) % o.Length];
                        Vector3 P(Vector2 v, int s) => new(at[s].X, z.Y + v.X * at[s].K, z.Z + v.Y * at[s].K);
                        Quad(P(p, i), P(q, i), P(q, i + 1), P(p, i + 1), paint);
                    }
            }

            /// <summary>A thrust chamber: narrow at the throat, banded, with a manifold and the pipes that feed it.</summary>
            void Chamber(Zone z)
            {
                Loft(z, ShipPartPaint.Metal, (z.Aft, 0.45f), (z.At(0.22f), 0.70f), (z.At(0.92f), 0.74f), (z.Fore, 0.60f));
                foreach (var (s, k, paint) in new[] { (0.10f, 0.72f, ShipPartPaint.Copper), (0.45f, 0.80f, ShipPartPaint.Side), (0.70f, 0.80f, ShipPartPaint.Side), (0.93f, 0.95f, ShipPartPaint.Steel) })
                    Hoop(z, z.At(s), 0.07f * z.L, k, paint);
                for (int k = 0; k < (_fine ? 6 : 3); k++)
                {
                    float angle = 30 + k * (_fine ? 60 : 120);
                    Rod(Skin(z, z.At(0.10f), angle, 0.72f), Skin(z, z.At(0.32f), angle, 0.90f), 0.08f * z.S, 0.08f * z.S, ShipPartPaint.Copper, 6);
                    Rod(Skin(z, z.At(0.32f), angle, 0.90f), Skin(z, z.Fore, angle, 0.90f), 0.08f * z.S, 0.08f * z.S, ShipPartPaint.Copper, 6);
                }
            }

            /// <summary>What stands ahead of a thrust chamber: pumps round a middle shaft, on the frame that takes the thrust.</summary>
            void Pumps(Zone z)
            {
                Loft(z, ShipPartPaint.Steel, (z.At(0.02f), 0.42f), (z.At(0.88f), 0.42f));
                Loft(z, ShipPartPaint.SideDark, (z.At(0.86f), 1f), (z.Fore, 1f));
                Hoop(z, z.At(0.83f), 0.05f * z.L, 0.90f, ShipPartPaint.Metal);
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.62f), (z.At(0.10f), 0.62f));
                int pods = _fine ? 5 : 4;
                float d = 0.38f * z.S;
                for (int k = 0; k < pods; k++)
                {
                    float angle = 90 + 360f * k / pods;
                    var c = Skin(z, 0, angle, 0.60f);
                    var circle = Ellipse(d, d, _fine ? 12 : 7);
                    bool pump = k % 2 == 0;
                    Loft(circle, c.Y, c.Z, pump ? ShipPartPaint.Side : ShipPartPaint.SidePale, false, (z.At(0.12f), 0.55f), (z.At(0.22f), 1), (z.At(0.62f), 1), (z.At(0.74f), 0.6f), (z.At(0.86f), 0.6f));
                    if (!_fine)
                        continue;
                    Loft(circle, c.Y, c.Z, ShipPartPaint.Metal, false, (z.At(0.38f), 1.07f), (z.At(0.44f), 1.07f));
                    // A pipe from each pump to the next, and a strut out to the frame between them.
                    float half = 180f / pods;
                    Rod(Skin(z, z.At(0.30f), angle, 0.80f), Skin(z, z.At(0.55f), angle + 2 * half, 0.80f), 0.07f * z.S, 0.07f * z.S, ShipPartPaint.Copper, 6);
                    Rod(Skin(z, z.At(0.06f), angle + half, 0.58f), Skin(z, z.At(0.88f), angle + half, 0.93f), 0.05f * z.S, 0.05f * z.S, ShipPartPaint.Metal, 5);
                }
            }

            /// <summary>An ion engine's grids: a rim round a plate of glowing holes.</summary>
            void Grid(Zone z)
            {
                Loft(z, ShipPartPaint.Steel, (z.At(0.25f), 0.98f), (z.Fore, 1f));
                Loft(z, ShipPartPaint.Glow, (z.At(0.12f), 0.84f), (z.At(0.3f), 0.84f));
                foreach (float angle in Eight.Take(_fine ? 8 : 4))
                    Rod(Skin(z, z.At(0.12f), angle, 0.05f), Skin(z, z.At(0.12f), angle, 0.92f), 0.05f * z.S, 0.05f * z.S, ShipPartPaint.Dark, 4);
                Loft(z, ShipPartPaint.Metal, (z.At(0.02f), 0.28f), (z.At(0.3f), 0.28f));
            }

            /// <summary>Windings on a core.</summary>
            void Coils(Zone z)
            {
                Loft(z, ShipPartPaint.SideDark, (z.At(0.02f), 0.72f), (z.At(0.98f), 0.72f));
                int n = _fine ? Count(z.L, 0.45f * z.S, 4, 12) : 4;
                for (int i = 0; i < n; i++)
                {
                    float x = z.At((i + 0.5f) / n), w = 0.32f * z.L / n;
                    Loft(z, i % 3 == 1 ? ShipPartPaint.Side : ShipPartPaint.Copper, (x - w, 0.86f), (x - 0.7f * w, 1f), (x + 0.7f * w, 1f), (x + w, 0.86f));
                }
                foreach (float s in new[] { 0.03f, 0.97f })
                    Hoop(z, z.At(s), 0.04f * z.L, 0.92f, ShipPartPaint.Metal);
                Rod(new Vector3(z.At(0.02f), z.Y, z.Z + 0.46f * z.H), new Vector3(z.At(0.98f), z.Y, z.Z + 0.46f * z.H), 0.10f * z.S, 0.10f * z.S, ShipPartPaint.Steel, 5);
            }

            /// <summary>The sphere's stations from one share of its length to another.</summary>
            (float, float)[] Ball(Zone z, float from, float to, float scale, int rings)
                => Enumerable.Range(0, rings + 1).Select(i => from + (to - from) * i / rings).Select(s => (z.X + (s - 0.5f) * z.L * scale, scale * MathF.Sqrt(Math.Max(0, 1 - (2 * s - 1) * (2 * s - 1))))).ToArray();

            /// <summary>A round vessel in a cage, with something that shines at its fore end: a field generator, a sensor's ball.</summary>
            void Orb(Zone z, ShipPartPaint paint, ShipPartPaint eye)
            {
                int rings = _fine ? 8 : 5;
                Loft(z, paint, Ball(z, 0, 0.82f, 0.94f, rings));
                Loft(z, eye, Ball(z, 0.82f, 1, 0.94f, _fine ? 4 : 2));
                Hoop(z, z.X, 0.07f * z.L, 1f, ShipPartPaint.Metal);
                float K(float s) => MathF.Sqrt(1 - (2 * s - 1) * (2 * s - 1));
                Loft(z, ShipPartPaint.Steel, (z.At(0.80f), K(0.80f) + 0.02f), (z.At(0.85f), K(0.85f) + 0.03f));
                if (!_fine)
                    return;
                foreach (float angle in Eight)
                    for (int i = 0; i < 4; i++)
                    {
                        float a = 0.06f + 0.19f * i, b = a + 0.19f;
                        Rod(Skin(z, z.At(a), angle, 0.97f * K(a)), Skin(z, z.At(b), angle, 0.97f * K(b)), 0.035f * z.S, 0.035f * z.S, ShipPartPaint.Steel, 4);
                    }
            }

            /// <summary>Cans standing in a rack, joined by busbars.</summary>
            void Capacitors(Zone z)
            {
                Loft(z, ShipPartPaint.SideDark, (z.Aft, 0.96f), (z.At(0.04f), 0.96f));
                Loft(z, ShipPartPaint.SideDark, (z.At(0.96f), 0.96f), (z.Fore, 0.96f));
                Block(z.X, z.Y, z.Z, z.L * 0.94f, z.W * 0.86f, z.H * 0.42f, ShipPartPaint.Side);
                int along = Count(z.L, 0.34f * z.W, 2, _fine ? 7 : 3), across = Count(z.W, 0.34f * z.W, 2, 3);
                float dx = 0.90f * z.L / along, dy = 0.94f * z.W / across, d = 0.84f * Math.Min(dx, dy);
                for (int i = 0; i < along; i++)
                    for (int j = 0; j < across; j++)
                    {
                        float x = z.X + (i - (along - 1) / 2f) * dx, y = z.Y + (j - (across - 1) / 2f) * dy;
                        foreach (int up in new[] { 1, -1 })
                        {
                            Rod(new Vector3(x, y, z.Z + up * 0.18f * z.H), new Vector3(x, y, z.Z + up * 0.45f * z.H), d, d, ShipPartPaint.SidePale, _fine ? 10 : 6);
                            if (_fine)
                                Rod(new Vector3(x, y, z.Z + up * 0.45f * z.H), new Vector3(x, y, z.Z + up * 0.475f * z.H), 0.5f * d, 0.5f * d, ShipPartPaint.Copper, 6);
                        }
                    }
                if (_fine)
                    for (int j = 0; j < across; j++)
                        foreach (int up in new[] { 1, -1 })
                            Block(z.X, z.Y + (j - (across - 1) / 2f) * dy, z.Z + up * 0.485f * z.H, 0.90f * z.L, 0.16f * dy, 0.03f * z.H, ShipPartPaint.Copper);
            }

            // ---- power ----

            /// <summary>A reactor: a flanged vessel with rounded heads, its coolant pipes down the outside between two manifolds, and a glow at the core.</summary>
            void Vessel(Zone z)
            {
                bool whole = z.Id == "shield";
                float a = z.Aft, l = z.L;
                Loft(z, ShipPartPaint.Side, (a + 0.02f * l, 0.30f), (a + 0.05f * l, 0.58f), (a + 0.12f * l, 0.76f), (a + 0.20f * l, 0.80f), (a + 0.34f * l, 0.80f));
                Loft(z, ShipPartPaint.Glow, (a + 0.34f * l, 0.74f), (a + 0.44f * l, 0.74f));
                Loft(z, ShipPartPaint.Side, (a + 0.44f * l, 0.80f), (a + 0.62f * l, 0.80f));
                // The fore half of a whole power plant is its turbine and generator; of a core alone, more of the vessel.
                if (whole)
                {
                    Loft(z, ShipPartPaint.Metal, (a + 0.62f * l, 0.62f), (a + 0.70f * l, 0.72f), (a + 0.82f * l, 0.56f));
                    Loft(z, ShipPartPaint.SideDark, (a + 0.80f * l, 0.70f), (a + 0.98f * l, 0.70f));
                    for (int i = 0; _fine && i < 4; i++)
                        Hoop(z, a + (0.83f + 0.04f * i) * l, 0.016f * l, 0.76f, ShipPartPaint.Copper);
                }
                else
                    Loft(z, ShipPartPaint.Side, (a + 0.62f * l, 0.80f), (a + 0.88f * l, 0.78f), (a + 0.98f * l, 0.50f));
                foreach (float s in new[] { 0.20f, 0.34f, 0.46f, 0.62f })
                    Hoop(z, a + s * l, 0.035f * l, 0.88f, ShipPartPaint.Metal);
                foreach (float s in new[] { 0.09f, 0.76f })
                    Hoop(z, a + s * l, 0.045f * l, 1f, ShipPartPaint.Steel);
                for (int k = 0; k < (_fine ? 8 : 4); k++)
                {
                    float angle = 22.5f + k * (_fine ? 45 : 90);
                    Rod(Skin(z, a + 0.09f * l, angle, 0.93f), Skin(z, a + 0.76f * l, angle, 0.93f), 0.07f * z.S, 0.07f * z.S, k % 2 == 0 ? ShipPartPaint.Copper : ShipPartPaint.SidePale, 6);
                }
                // The feet it stands on.
                foreach (float s in new[] { 0.16f, 0.68f })
                    Panel(z, a + s * l, a + (s + 0.05f) * l, 250, 290, 0.75f, 1f, ShipPartPaint.Dark);
                Loft(Ellipse(0.30f * z.S, 0.30f * z.S, 10), z.Y, z.Z, ShipPartPaint.Metal, false, (a, 1), (a + 0.05f * l, 1));
                Loft(Ellipse(0.34f * z.S, 0.34f * z.S, 10), z.Y, z.Z, ShipPartPaint.Metal, false, (a + 0.95f * l, 1), (z.Fore, 1));
            }

            /// <summary>A fusion reactor: a round vessel with its big coils standing round it like the ribs of a pumpkin.</summary>
            void Tokamak(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.At(0.12f), 0.55f), (z.At(0.25f), 0.84f), (z.At(0.75f), 0.84f), (z.At(0.88f), 0.55f));
                Loft(z, ShipPartPaint.Glow, (z.At(0.46f), 0.87f), (z.At(0.54f), 0.87f));
                foreach (float angle in Eight)
                {
                    Panel(z, z.At(0.14f), z.At(0.86f), angle - 6, angle + 6, 0.5f, 1f, ShipPartPaint.Copper);
                    if (_fine)
                        Panel(z, z.At(0.40f), z.At(0.60f), angle - 9, angle + 9, 0.5f, 0.97f, ShipPartPaint.Metal);
                }
                Loft(z, ShipPartPaint.Steel, (z.Aft, 0.60f), (z.At(0.13f), 0.60f));
                Loft(z, ShipPartPaint.Steel, (z.At(0.87f), 0.60f), (z.Fore, 0.60f));
            }

            /// <summary>A machine that sheds heat or is stacked from plates: rows of them on a body.</summary>
            void Fins(Zone z, ShipPartPaint fin, int most)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.80f), (z.Fore, 0.80f));
                int n = _fine ? most : Math.Min(4, most);
                for (int i = 0; i < n; i++)
                    Hoop(z, z.At(0.10f + 0.80f * (i + 0.5f) / n), 0.42f * z.L / n, 0.97f, fin);
                foreach (float s in new[] { 0.03f, 0.97f })
                    Hoop(z, z.At(s), 0.06f * z.L, 1f, ShipPartPaint.Metal);
                foreach (float angle in new[] { 45f, 135f })
                    Rod(Skin(z, z.At(0.02f), angle, 0.93f), Skin(z, z.At(0.98f), angle, 0.93f), 0.07f * z.S, 0.07f * z.S, ShipPartPaint.Copper, 5);
            }

            /// <summary>A battery bank: cells in rows in an open frame, with copper bars over them.</summary>
            void Battery(Zone z)
            {
                Frame(z);
                int along = Count(z.L, 0.32f * z.W, 3, _fine ? 7 : 4), layers = 2;
                float dx = 0.82f * z.L / along, dz = 0.88f * z.H / layers;
                for (int i = 0; i < along; i++)
                    for (int k = 0; k < layers; k++)
                    {
                        float x = z.At(0.05f) + (i + 0.5f) * dx, h = z.Z + (k - 0.5f) * dz;
                        Block(x, z.Y, h, 0.86f * dx, 0.92f * z.W, 0.90f * dz, i % 2 == 0 ? ShipPartPaint.Side : ShipPartPaint.SidePale);
                        if (!_fine)
                            continue;
                        foreach (int side in new[] { -1, 1 })
                            Block(x, z.Y + side * 0.46f * z.W, h, 0.5f * dx, 0.03f * z.W, 0.18f * dz, ShipPartPaint.Lit);
                    }
                foreach (float y in new[] { -0.22f, 0.22f })
                    Block(z.At(0.45f), z.Y + y * z.W, z.Z + 0.465f * z.H, 0.82f * z.L, 0.07f * z.W, 0.05f * z.H, ShipPartPaint.Copper);
                Block(z.At(0.925f), z.Y, z.Z, 0.09f * z.L, 0.80f * z.W, 0.80f * z.H, ShipPartPaint.Dark);
                Block(z.At(0.975f), z.Y, z.Z + 0.12f * z.H, 0.02f * z.L, 0.40f * z.W, 0.25f * z.H, ShipPartPaint.Lit);
            }

            /// <summary>The twelve edges of a box as bars.</summary>
            void Frame(Zone z)
            {
                float d = 0.05f * z.S, hw = z.W / 2 - d / 2, hh = z.H / 2 - d / 2;
                foreach (int a in new[] { -1, 1 })
                    foreach (int b in new[] { -1, 1 })
                    {
                        Block(z.X, z.Y + a * hw, z.Z + b * hh, z.L, d, d, ShipPartPaint.Metal);
                        Block(a < 0 ? z.Aft + d / 2 : z.Fore - d / 2, z.Y, z.Z + b * hh, d, z.W, d, ShipPartPaint.Metal);
                        Block(a < 0 ? z.Aft + d / 2 : z.Fore - d / 2, z.Y + b * hw, z.Z, d, d, z.H, ShipPartPaint.Metal);
                    }
            }

            /// <summary>A thick plate with a rim: a shadow shield, a condenser.</summary>
            void Plate(Zone z)
            {
                Loft(z, ShipPartPaint.SideDark, (z.Aft, 0.93f), (z.Fore, 0.93f));
                Loft(z, ShipPartPaint.Metal, (z.At(0.2f), 1f), (z.At(0.8f), 1f));
                if (_fine && !z.Round)
                    for (int i = 0; i < 6; i++)
                        Rod(new Vector3(z.At(0.96f), z.Y - 0.42f * z.W, z.Z + (i - 2.5f) * 0.15f * z.H), new Vector3(z.At(0.96f), z.Y + 0.42f * z.W, z.Z + (i - 2.5f) * 0.15f * z.H), 0.05f * z.H, 0.05f * z.H, ShipPartPaint.Copper, 5);
            }

            // ---- sensors ----

            /// <summary>The electronics of a sensor or a computer: a box or drum in foil, with ribs, a connector panel and, when it sees out of its own housing, lenses in its fore end.</summary>
            void Instrument(Zone z)
            {
                Loft(z, Has("aperture") ? ShipPartPaint.Foil : ShipPartPaint.Side, (z.At(0.02f), 0.92f), (z.At(0.96f), 0.92f));
                foreach (float s in new[] { 0.03f, 0.36f, 0.66f, 0.95f })
                    Hoop(z, z.At(s), 0.035f * z.L, s is > 0.1f and < 0.9f ? 0.96f : 1f, s is > 0.1f and < 0.9f ? ShipPartPaint.SideDark : ShipPartPaint.Metal);
                foreach (int side in new[] { 0, 180 })
                {
                    Panel(z, z.At(0.09f), z.At(0.31f), side - 24, side + 24, 0.9f, 0.965f, ShipPartPaint.Dark);
                    for (int k = -1; _fine && k <= 1; k++)
                        Panel(z, z.At(0.12f), z.At(0.28f), side + k * 14 - 4, side + k * 14 + 4, 0.9f, 0.985f, k == 0 ? ShipPartPaint.Lit : ShipPartPaint.Copper);
                    // Cooling slots.
                    for (int k = 0; _fine && k < 4; k++)
                        Panel(z, z.At(0.42f + 0.05f * k), z.At(0.44f + 0.05f * k), side - 26, side + 26, 0.9f, 0.945f, ShipPartPaint.Dark);
                }
                Panel(z, z.At(0.42f), z.At(0.60f), 65, 115, 0.9f, 1f, ShipPartPaint.Steel);
                // A dish has its electronics behind it.
                if (_zones.Any(a => a.Id == "aperture" && a.Aft >= z.Fore - 0.01f))
                    return;
                float d = 0.62f * z.S;
                Loft(Ellipse(d, d, 14), z.Y, z.Z, ShipPartPaint.Metal, false, (z.At(0.94f), 1), (z.At(0.985f), 1));
                Loft(Ellipse(0.8f * d, 0.8f * d, 14), z.Y, z.Z, ShipPartPaint.Lens, false, (z.At(0.95f), 1), (z.Fore, 0.8f));
                foreach (int side in new[] { -1, 1 })
                {
                    float y = z.Y + side * (z.W / 2 - 0.12f * z.S), e = 0.14f * z.S;
                    if (z.W < 1.15f * z.H)
                        continue;
                    Loft(Ellipse(e, e, 8), y, z.Z + 0.24f * z.H, ShipPartPaint.Glass, false, (z.At(0.94f), 1), (z.At(0.99f), 1));
                    Loft(Ellipse(e, e, 8), y, z.Z - 0.24f * z.H, ShipPartPaint.Lit, false, (z.At(0.94f), 1), (z.At(0.99f), 1));
                }
            }

            /// <summary>A dish, its rim at the fore end: ribs behind it, and the feed on three legs in front.</summary>
            void Dish(Zone z)
            {
                var o = Ellipse(z.W, z.H, _fine ? 24 : 10);
                int rings = _fine ? 6 : 3;
                var back = Enumerable.Range(0, rings + 1).Select(i => (float)i / rings).Select(s => (X: z.At(0.08f + 0.60f * s), K: 0.12f + 0.88f * MathF.Sqrt(s))).ToArray();
                Shell(o, z, ShipPartPaint.Side, back);
                Loft(o, z.Y, z.Z, ShipPartPaint.White, true, back.Select(b => (b.X + 0.025f * z.L, b.K * 0.985f)).ToArray());
                Loft(o, z.Y, z.Z, ShipPartPaint.Metal, false, (z.Aft, 0.20f), (z.At(0.14f), 0.16f));
                // The rim, a ring that is open in the middle.
                float rim = z.At(0.68f);
                Shell(o, z, ShipPartPaint.Metal, new[] { (rim - 0.02f * z.L, 1f), (rim + 0.035f * z.L, 1f) });
                Shell(o, z, ShipPartPaint.Metal, new[] { (rim + 0.035f * z.L, 1f), (rim + 0.035f * z.L, 0.965f) });
                float feed = z.At(0.96f);
                Vector3 focus = new(feed, z.Y, z.Z);
                foreach (float angle in new[] { 90f, 210f, 330f })
                    Rod(Skin(z, rim, angle, 0.96f), focus, 0.018f * z.S, 0.018f * z.S, ShipPartPaint.Steel, 4);
                Loft(Ellipse(0.11f * z.S, 0.11f * z.S, 8), z.Y, z.Z, ShipPartPaint.Copper, false, (z.At(0.88f), 1.2f), (z.At(0.92f), 0.8f), (z.Fore, 0.8f));
                if (!_fine)
                    return;
                foreach (float angle in Eight)
                    for (int i = 1; i < rings; i++)
                        Rod(Skin(z, back[i].X - 0.015f * z.L, angle, back[i].K), Skin(z, back[i + 1].X - 0.015f * z.L, angle, 0.985f * back[i + 1].K), 0.022f * z.S, 0.022f * z.S, ShipPartPaint.Steel, 4);
            }

            // ---- weapons ----

            /// <summary>A gun's magazine: rounds lying in a frame; a launcher's: missiles.</summary>
            void Magazine(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.98f), (z.At(0.10f), 0.98f));
                Loft(z, ShipPartPaint.Side, (z.At(0.90f), 0.98f), (z.Fore, 0.98f));
                Frame(z);
                if (Has("launch-tube"))
                {
                    Missiles(z, Box(0.94f * z.W, 0.94f * z.H, 0), z.At(0.10f), z.At(0.90f), 3);
                    return;
                }
                // The rounds lie across the gun, nose to one side, in layers with a tray between.
                int along = Count(z.L, 0.17f * z.H, 3, _fine ? 10 : 4), layers = _fine ? 4 : 2;
                float dx = 0.80f * z.L / along, dz = 0.92f * z.H / layers, d = 0.86f * Math.Min(dx, dz);
                for (int k = 0; k < layers; k++)
                {
                    float h = z.Z + (k - (layers - 1) / 2f) * dz;
                    Block(z.X, z.Y, h - 0.47f * dz, 0.82f * z.L, 0.94f * z.W, 0.08f * dz, ShipPartPaint.SideDark);
                    for (int i = 0; i < along; i++)
                    {
                        float x = z.At(0.10f) + (i + 0.5f) * dx, y = 0.47f * z.W;
                        Rod(new Vector3(x, z.Y - y, h), new Vector3(x, z.Y + 0.6f * y, h), d, d, ShipPartPaint.Foil, 6);
                        Rod(new Vector3(x, z.Y + 0.6f * y, h), new Vector3(x, z.Y + y, h), d, 0.2f * d, ShipPartPaint.Side, 6);
                    }
                }
            }

            /// <summary>A breech or a loader: a heavy block with recoil cylinders along its top, bolts and a warning stripe.</summary>
            void Breech(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.90f), (z.At(0.75f), 0.90f), (z.Fore, 0.70f));
                Hoop(z, z.At(0.06f), 0.08f * z.L, 1f, ShipPartPaint.Metal);
                Hoop(z, z.At(0.62f), 0.12f * z.L, 0.96f, ShipPartPaint.SideDark);
                foreach (int side in new[] { -1, 1 })
                {
                    Rod(new Vector3(z.At(0.1f), z.Y + side * 0.25f * z.W, z.Z + 0.42f * z.H), new Vector3(z.Fore, z.Y + side * 0.25f * z.W, z.Z + 0.42f * z.H), 0.14f * z.S, 0.14f * z.S, ShipPartPaint.Metal);
                    Block(z.At(0.33f), z.Y + side * 0.455f * z.W, z.Z, 0.34f * z.L, 0.04f * z.W, 0.50f * z.H, ShipPartPaint.Dark);
                    Block(z.At(0.33f), z.Y + side * 0.475f * z.W, z.Z + 0.17f * z.H, 0.30f * z.L, 0.03f * z.W, 0.07f * z.H, ShipPartPaint.Hazard);
                }
            }

            /// <summary>A railgun's rails: two copper bars either side of the bore, held by clamps, the last one a muzzle.</summary>
            void Rails(Zone z)
            {
                foreach (int up in new[] { -1, 1 })
                    Block(z.At(0.495f), z.Y, z.Z + up * 0.24f * z.H, 0.97f * z.L, 0.34f * z.W, 0.22f * z.H, ShipPartPaint.Copper);
                Block(z.At(0.48f), z.Y, z.Z, 0.94f * z.L, 0.20f * z.W, 0.28f * z.H, ShipPartPaint.Dark);
                foreach (int side in new[] { -1, 1 })
                    Block(z.At(0.48f), z.Y + side * 0.27f * z.W, z.Z, 0.94f * z.L, 0.13f * z.W, 0.44f * z.H, ShipPartPaint.Side);
                int clamps = _fine ? Count(z.L, 0.75f * z.S, 5, 14) : 4;
                var o = Box(0.88f * z.W, 0.88f * z.H, 0.20f * z.S);
                for (int i = 0; i < clamps; i++)
                {
                    float x = z.At(0.02f + 0.94f * i / (clamps - 1)), w = Math.Min(0.18f * z.S, 0.3f * z.L / clamps);
                    Loft(o, z.Y, z.Z, i == clamps - 1 ? ShipPartPaint.Metal : i % 3 == 0 ? ShipPartPaint.SideDark : ShipPartPaint.Steel, false, (x, 1), (x + (i == clamps - 1 ? 1.4f : 1) * w, 1));
                }
                Rod(new Vector3(z.Aft, z.Y, z.Z + 0.46f * z.H), new Vector3(z.At(0.95f), z.Y, z.Z + 0.46f * z.H), 0.08f * z.S, 0.08f * z.S, ShipPartPaint.SidePale, 5);
            }

            /// <summary>A gun barrel: thick at the breech, stepped down, with a muzzle brake and a dark bore.</summary>
            void Barrel(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 1f), (z.At(0.10f), 1f), (z.At(0.14f), 0.78f), (z.At(0.38f), 0.74f));
                Loft(z, ShipPartPaint.Steel, (z.At(0.38f), 0.60f), (z.At(0.88f), 0.50f));
                foreach (float s in _fine ? new[] { 0.38f, 0.55f, 0.72f } : new[] { 0.38f })
                    Hoop(z, z.At(s), 0.02f * z.L, 0.78f, ShipPartPaint.Metal);
                Loft(z, ShipPartPaint.Metal, (z.At(0.86f), 0.80f), (z.At(0.92f), 0.88f));
                Loft(z, ShipPartPaint.Dark, (z.At(0.92f), 0.46f), (z.At(0.95f), 0.46f));
                Loft(z, ShipPartPaint.Metal, (z.At(0.95f), 0.88f), (z.At(0.99f), 0.80f));
                Loft(z, ShipPartPaint.Dark, (z.At(0.98f), 0.38f), (z.Fore, 0.38f));
            }

            /// <summary>Six barrels in a ring, held by two collars.</summary>
            void Barrels(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.92f), (z.At(0.12f), 0.92f));
                for (int k = 0; k < 6; k++)
                {
                    var c = Skin(z, 0, 60 * k + 30, 0.62f);
                    float d = 0.27f * z.S;
                    Loft(Ellipse(d, d, _fine ? 8 : 5), c.Y, c.Z, ShipPartPaint.Steel, false, (z.Aft, 1), (z.At(0.985f), 1));
                    Loft(Ellipse(d, d, 6), c.Y, c.Z, ShipPartPaint.Dark, false, (z.At(0.98f), 0.6f), (z.Fore, 0.6f));
                }
                foreach (float s in new[] { 0.42f, 0.90f })
                    Hoop(z, z.At(s), 0.07f * z.L, 0.96f, ShipPartPaint.Metal);
            }

            /// <summary>A ball turret: its ring and trunnions, plates on its sides, and a laser's lens when that is what it aims.</summary>
            void Turret(Zone z)
            {
                bool laser = Has("cavity");
                int rings = _fine ? 9 : 5;
                Loft(z, ShipPartPaint.Side, Ball(z, 0, laser ? 0.80f : 1, 0.95f, rings));
                // The ring that it turns in stands across the gun's own axis.
                Hoop(z, z.At(0.16f), 0.12f * z.L, 0.86f, ShipPartPaint.Metal);
                foreach (int side in new[] { -1, 1 })
                {
                    var c = new Vector3(z.X, z.Y + side * 0.40f * z.W, z.Z);
                    Rod(c, c with { Y = z.Y + side * 0.5f * z.W }, 0.34f * z.S, 0.30f * z.S, ShipPartPaint.Metal, _fine ? 12 : 6);
                    Rod(c, c with { Y = z.Y + side * 0.495f * z.W }, 0.42f * z.S, 0.36f * z.S, ShipPartPaint.SideDark, _fine ? 12 : 6);
                }
                float K(float s) => MathF.Sqrt(1 - (2 * s - 1) * (2 * s - 1));
                Loft(z, ShipPartPaint.SideDark, (z.At(0.47f), 0.975f), (z.At(0.53f), 0.975f));
                if (!laser)
                {
                    Loft(z, ShipPartPaint.Dark, (z.At(0.86f), K(0.86f)), (z.At(0.97f), 0.52f));
                    return;
                }
                Loft(z, ShipPartPaint.Metal, (z.At(0.78f), K(0.78f) - 0.02f), (z.At(0.90f), 0.74f));
                Loft(z, ShipPartPaint.Dark, (z.At(0.89f), 0.66f), (z.At(0.92f), 0.66f));
                Loft(z, ShipPartPaint.Lens, (z.At(0.91f), 0.56f), (z.At(0.96f), 0.44f), (z.Fore, 0.18f));
            }

            /// <summary>A launcher's cells, each with its muzzle: as many as its front is wide in proportion to its height.</summary>
            void LaunchTubes(Zone z)
            {
                var o = Box(z.W, z.H, 0.06f * z.S);
                Loft(o, z.Y, z.Z, ShipPartPaint.Side, false, (z.Aft, 0.90f), (z.At(0.97f), 0.90f));
                int ribs = _fine ? Count(z.L, 0.7f * z.S, 3, 7) : 3;
                for (int i = 0; i <= ribs; i++)
                    Loft(o, z.Y, z.Z, i == ribs ? ShipPartPaint.Metal : ShipPartPaint.SideDark, false, (z.At(0.955f * i / ribs), 1), (z.At(0.955f * i / ribs + 0.03f), 1));
                int ny = z.W >= z.H ? Math.Max(1, (int)MathF.Round(2 * z.W / z.H)) : 2, nz = z.W >= z.H ? 2 : Math.Max(1, (int)MathF.Round(2 * z.H / z.W));
                (ny, nz) = (Math.Min(ny, 4), Math.Min(nz, 4));
                float dy = 0.86f * z.W / ny, dz = 0.86f * z.H / nz, d = 0.82f * Math.Min(dy, dz);
                for (int i = 0; i < ny; i++)
                    for (int j = 0; j < nz; j++)
                    {
                        float y = z.Y + (i - (ny - 1) / 2f) * dy, h = z.Z + (j - (nz - 1) / 2f) * dz;
                        Loft(Ellipse(d, d, _fine ? 12 : 6), y, h, ShipPartPaint.Steel, false, (z.At(0.95f), 1), (z.At(0.993f), 1));
                        Loft(Ellipse(0.8f * d, 0.8f * d, _fine ? 12 : 6), y, h, (i + j) % 3 == 1 ? ShipPartPaint.White : ShipPartPaint.Dark, false, (z.At(0.95f), 1), (z.Fore, 1));
                    }
                foreach (int side in new[] { -1, 1 })
                    Rod(new Vector3(z.At(0.05f), z.Y + side * 0.36f * z.W, z.Z + 0.46f * z.H), new Vector3(z.At(0.9f), z.Y + side * 0.36f * z.W, z.Z + 0.46f * z.H), 0.07f * z.S, 0.07f * z.S, ShipPartPaint.Metal, 5);
            }

            /// <summary>The small sight that aims a turret: a box with its eye forward.</summary>
            void Director(Zone z)
            {
                Loft(z, ShipPartPaint.SidePale, (z.Aft, 0.92f), (z.At(0.88f), 0.92f));
                Hoop(z, z.At(0.85f), 0.12f * z.L, 1f, ShipPartPaint.Steel);
                Loft(Ellipse(0.6f * z.S, 0.6f * z.S, 10), z.Y, z.Z, ShipPartPaint.Lens, false, (z.At(0.88f), 1), (z.Fore, 0.75f));
            }

            /// <summary>A miner's drill: teeth in rings on a stepped cone.</summary>
            void Drill(Zone z)
            {
                Loft(z, ShipPartPaint.Steel, (z.Aft, 0.80f), (z.At(0.25f), 0.90f), (z.At(0.55f), 0.70f), (z.At(0.80f), 0.45f), (z.At(0.97f), 0.12f));
                foreach (var (s, k) in new[] { (0.22f, 0.97f), (0.50f, 0.80f), (0.76f, 0.55f) })
                    for (int i = 0; i < (_fine ? 10 : 6); i++)
                    {
                        float angle = 360f * i / (_fine ? 10 : 6) + 90 * s;
                        Rod(Skin(z, z.At(s - 0.04f), angle, k - 0.10f), Skin(z, z.At(s + 0.16f), angle + 8, k), 0.12f * z.S, 0.02f * z.S, ShipPartPaint.Hazard, 4);
                    }
                Hoop(z, z.At(0.04f), 0.08f * z.L, 0.96f, ShipPartPaint.Metal);
            }

            /// <summary>Any other machine: a cased body with flanges, a cover on its sides and a pipe along it.</summary>
            void Machine(Zone z)
            {
                Loft(z, ShipPartPaint.Side, (z.Aft, 0.88f), (z.Fore, 0.88f));
                foreach (float s in new[] { 0.05f, 0.95f })
                    Hoop(z, z.At(s), 0.09f * z.L, 0.98f, ShipPartPaint.Metal);
                Hoop(z, z.At(0.5f), 0.06f * z.L, 0.93f, ShipPartPaint.SideDark);
                foreach (int side in new[] { 0, 180 })
                {
                    Panel(z, z.At(0.16f), z.At(0.42f), side - 25, side + 25, 0.85f, 0.95f, ShipPartPaint.SideDark);
                    Panel(z, z.At(0.60f), z.At(0.84f), side - 18, side + 18, 0.85f, 0.94f, ShipPartPaint.Steel);
                }
                Rod(Skin(z, z.At(0.03f), 90, 0.90f), Skin(z, z.At(0.97f), 90, 0.90f), 0.09f * z.S, 0.09f * z.S, ShipPartPaint.Copper, 6);
            }
        }
    }
}
