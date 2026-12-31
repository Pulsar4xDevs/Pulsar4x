using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>What stands there all through the fight: a ship's hull and deck, a colony's ground and streets, and what is in the rooms by what they are for.</summary>
internal sealed partial class InteriorScene3D
{
    /// <summary>A low wall is no higher than a knee, a high one a little over the heads; and an upper deck lies this high over the others.</summary>
    const float LowWall = 3.6f, HighWall = 14, DoorHigh = 11, DoorHalf = 5.5f, HoleHalf = 6.5f, DeckHigh = 17;
    const int RoundSides = 48;

    /// <summary>Where a door or wall opens into a room, on the edge of that.</summary>
    readonly record struct Way(int Passage, bool IsDoor, Vector2 At, float Half);

    /// <summary>A room as it stands in the picture.</summary>
    sealed class Site
    {
        public required int Room;
        public required float X0, Y0, X1, Y1, Z;
        public required bool Round;
        public required Vector3 Wall;
        /// <summary>How deep the part along the north wall is that has its furniture. The groups stand before it.</summary>
        public required float Depth;
        public readonly List<Way> Ways = new();
        /// <summary>Its floor's four corners, counter-clockwise, turned at the room's saved heading; X0..Y1 hold them.</summary>
        public required Vector2[] Corners;
        public bool Turned => !Round && MathF.Abs(Corners[0].Y - Corners[1].Y) > 1e-3f;
        public Vector3 Middle => new((X0 + X1) / 2, (Y0 + Y1) / 2, Z);
        /// <summary>The middle of where the groups stand.</summary>
        public Vector3 Floor => new((X0 + X1) / 2, (Y0 + Y1 - (Round ? 0 : Depth)) / 2, Z);
        public Vector3 FlagFoot => Round ? Middle + new Vector3(0, 0.8f * (Y1 - Y0) / 2, 0) : new(X1 - 5, Y1 - 5, Z);
        public bool Contains(Vector2 p) => Round ? Vector2.Distance(p, new((X0 + X1) / 2, (Y0 + Y1) / 2)) <= (X1 - X0) / 2
            : Enumerable.Range(0, 4).All(i => Cross(Corners[(i + 1) % 4] - Corners[i], p - Corners[i]) >= 0);

        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        public Vector3 Rim(int i, float off = 0) => Middle + ((X1 - X0) / 2 + off) * new Vector3(MathF.Cos(i * MathF.Tau / RoundSides), MathF.Sin(i * MathF.Tau / RoundSides), 0);
        /// <summary>A place on its floor, always the same for the same number.</summary>
        public Vector3 Somewhere(int n, int salt)
        {
            float u = 0.08f + 0.84f * GroundRelief.Chance(Room * 131 + n, salt), v = 0.08f + 0.84f * GroundRelief.Chance(Room * 131 + n, salt + 1);
            return Round ? Middle + 0.45f * (X1 - X0) * MathF.Sqrt(u) * new Vector3(MathF.Cos(v * MathF.Tau), MathF.Sin(v * MathF.Tau), 0) : new(X0 + u * (X1 - X0), Y0 + v * (Y1 - Y0), Z);
        }
    }

    readonly List<Site> _sites = new();
    /// <summary>The way through each door or wall, on the floor: from its first room to its second, and for one that leads outside from the room outwards. And where the door itself is.</summary>
    readonly List<List<Vector3>> _ways = new();
    readonly List<Vector3> _doors = new();
    readonly HashSet<int> _lasers = new();
    readonly List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Colour)> _things = new(), _obstacles = new();
    /// <summary>What stands high along a room's north wall, which is cut down when one looks from there.</summary>
    readonly List<(Site Site, Vector3 A, Vector3 B, Vector3 C, Vector3 Colour)> _tall = new();
    readonly Vector3[] _ground = new Vector3[4];
    /// <summary>Round the rooms and hull, with room to walk; and what the camera opens with, which has those who wait outside too.</summary>
    (Vector2 Min, Vector2 Max) _bounds, _framed;
    /// <summary>Where faces go now: null for the picture itself, else a list of what stays.</summary>
    Action<Vector3, Vector3, Vector3, Vector3>? _into;

    static (Vector3 Low, Vector3 High) SkyOf(GroundInteriorView view) => view.IsShip || view.OutsideAir == InteriorAir.Vacuum ? (new(0.035f, 0.04f, 0.06f), new(0.012f, 0.014f, 0.025f))
        : view.OutsideAir switch
        {
            InteriorAir.Good => (new(0.46f, 0.55f, 0.64f), new(0.20f, 0.31f, 0.45f)),
            InteriorAir.Thin => (new(0.46f, 0.36f, 0.30f), new(0.24f, 0.17f, 0.15f)),
            _ => (new(0.42f, 0.36f, 0.22f), new(0.24f, 0.19f, 0.11f)),
        };

    // ----- faces -----

    static Vector3 Lift(float z) => new(0, 0, z);
    /// <summary>From the plan, where Y goes down, to the picture.</summary>
    Vector3 At(Vector2 plan, float z) => new(plan.X, _relief.WidthM - plan.Y, z);

    static readonly Vector3 _lamp = Vector3.Normalize(new Vector3(-0.55f, -0.5f, 1));
    /// <summary>Lit from the side that one looks from, unlike the ground of a battle: most of what is seen here are walls.</summary>
    static float Shade(Vector3 normal) => 0.58f + 0.5f * MathF.Max(0, Vector3.Dot(normal, _lamp));

    void Put(Vector3 a, Vector3 b, Vector3 c, Vector3 colour)
    {
        var normal = Vector3.Cross(b - a, c - a);
        if (normal.LengthSquared() < 1e-8f)
            return;
        colour *= Shade(Vector3.Normalize(normal));
        if (_into != null)
            _into(a, b, c, colour);
        else
            _raster.Solid(a, b, c, colour);
    }

    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 colour)
    {
        Put(a, b, c, colour);
        Put(a, c, d, colour);
    }

    /// <param name="up">It is a floor, whichever way round its corners come.</param>
    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 colour, bool up)
    {
        if (up && Vector3.Cross(b - a, c - a).Z < 0)
            Quad(a, d, c, b, colour);
        else
            Quad(a, b, c, d, colour);
    }

    void Level(float x0, float y0, float x1, float y1, float z, Vector3 colour) => Quad(new(x0, y0, z), new(x1, y0, z), new(x1, y1, z), new(x0, y1, z), colour);

    void Box(float x0, float y0, float z0, float x1, float y1, float z1, Vector3 colour, Vector3? top = null)
    {
        Vector3 P(int x, int y, int z) => new(x == 0 ? x0 : x1, y == 0 ? y0 : y1, z == 0 ? z0 : z1);
        Quad(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), top ?? colour);
        Quad(P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1), colour);
        Quad(P(1, 1, 0), P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), colour);
        Quad(P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1), colour);
        Quad(P(0, 1, 0), P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), colour);
    }

    /// <summary>A wall or beam along a line, whose foot can rise.</summary>
    void Bar(Vector2 a, Vector2 b, float half, float footA, float footB, float high, Vector3 colour)
    {
        if (Vector2.Distance(a, b) < 0.05f)
            return;
        var across = Vector2.Normalize(new Vector2(a.Y - b.Y, b.X - a.X)) * half;
        Vector3 P(bool far, int side, float up) => new((far ? b : a) + across * side, (far ? footB : footA) + up);
        Quad(P(false, -1, high), P(true, -1, high), P(true, 1, high), P(false, 1, high), colour);
        Quad(P(false, -1, 0), P(true, -1, 0), P(true, -1, high), P(false, -1, high), colour);
        Quad(P(true, 1, 0), P(false, 1, 0), P(false, 1, high), P(true, 1, high), colour);
        Quad(P(true, -1, 0), P(true, 1, 0), P(true, 1, high), P(true, -1, high), colour);
        Quad(P(false, 1, 0), P(false, -1, 0), P(false, -1, high), P(false, 1, high), colour);
    }

    /// <summary>A pipe, tank, tower or cone from one point to another, with both ends shut.</summary>
    void Tube(Vector3 from, Vector3 to, float radiusFrom, float radiusTo, Vector3 colour, int sides = 10, Vector3? end = null)
    {
        var way = Vector3.Normalize(to - from);
        var across = Vector3.Normalize(Vector3.Cross(MathF.Abs(way.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ, way));
        var up = Vector3.Cross(way, across);
        Vector3 Rim(int i, bool far) => (far ? to : from) + (far ? radiusTo : radiusFrom) * (across * MathF.Cos(i * MathF.Tau / sides) + up * MathF.Sin(i * MathF.Tau / sides));
        for (int i = 0; i < sides; i++)
        {
            Quad(Rim(i, false), Rim(i + 1, false), Rim(i + 1, true), Rim(i, true), colour);
            Put(to, Rim(i, true), Rim(i + 1, true), end ?? colour);
            Put(from, Rim(i + 1, false), Rim(i, false), end ?? colour);
        }
    }

    void Dome(Vector3 foot, float radius, Vector3 colour)
    {
        for (int ring = 0; ring < 4; ring++)
        {
            float a = ring * MathF.PI / 8, b = (ring + 1) * MathF.PI / 8;
            for (int i = 0; i < 14; i++)
            {
                Vector3 P(float up, int n) => foot + radius * new Vector3(MathF.Cos(up) * MathF.Cos(n * MathF.Tau / 14), MathF.Cos(up) * MathF.Sin(n * MathF.Tau / 14), MathF.Sin(up));
                // Darker ribs between its panes.
                Quad(P(a, i), P(a, i + 1), P(b, i + 1), P(b, i), colour * (i % 2 == 0 ? 1 : 0.86f));
            }
        }
    }

    // ----- where things are -----

    float FloorOf(int room) => room < 0 ? 0 : _sites[room].Z;

    Site? RoomAt(Vector2 p) => _sites.Where(s => s.Contains(p)).MinBy(s => s.X1 - s.X0);

    /// <summary>What one stands on at a place.</summary>
    protected override Vector3 On(float x, float y, float above) => new(x, y, (RoomAt(new Vector2(x, y))?.Z ?? 0) + above);

    void Build()
    {
        foreach (var room in _view.Rooms)
        {
            var shape = _layout.Rooms[room.Id];
            // The plan's y runs south and the picture's north, so its corners come back counter-clockwise.
            var corners = shape.Corners().Select(c => Flat(At(c, 0))).Reverse().ToArray();
            Vector2 min = corners.Aggregate(Vector2.Min), max = corners.Aggregate(Vector2.Max);
            bool inside = _layout.Rooms.Where((r, i) => i != room.Id && r.Round && r.Contains(shape.Centre)).Any();
            _sites.Add(new Site
            {
                Room = room.Id, X0 = min.X, Y0 = min.Y, X1 = max.X, Y1 = max.Y, Corners = corners, Round = shape.Round, Z = 0.9f + (inside ? 0.6f : 0) + (_layout.DeckOf(room.Id) > 0 ? DeckHigh : 0),
                Wall = _view.IsShip ? new(0.58f, 0.62f, 0.68f) : WallOf(KindOf(room)), Depth = (_layout.WrapsNames ? InteriorLayout.WrappedLabelPx : InteriorLayout.LabelPx) - 6,
            });
        }
        foreach (var p in _view.Passages)
        {
            var shape = _layout.Passages[p.Id];
            var plan = shape.Round ?? new[] { shape.From, shape.To };
            bool outer = p.RoomA < 0 || p.RoomB < 0;
            float first = FloorOf(outer ? Math.Max(p.RoomA, p.RoomB) : p.RoomA), last = outer ? 0 : FloorOf(p.RoomB), length = plan.Zip(plan.Skip(1)).Sum(s => Vector2.Distance(s.First, s.Second)), gone = 0;
            var way = new List<Vector3>();
            for (int i = 0; i < plan.Length; i++)
            {
                gone += i == 0 ? 0 : Vector2.Distance(plan[i - 1], plan[i]);
                way.Add(At(plan[i], length < 1 ? first : first + (last - first) * gone / length));
            }
            _ways.Add(way);
            var door = At(shape.At, 0);
            _doors.Add(door with { Z = length < 1 ? first : outer ? last : (first + last) / 2 });
            foreach (int room in new[] { p.RoomA, p.RoomB }.Where(r => r >= 0))
                foreach (var end in new[] { way[0], way[^1] })
                    if (OnEdge(_sites[room], Flat(end)))
                    {
                        _sites[room].Ways.Add(new Way(p.Id, p.IsDoor, Flat(end), shape.Round != null ? 4 : p.IsDoor ? DoorHalf + 0.6f : HoleHalf));
                        break;
                    }
        }
        FindLasers();

        var hull = _layout.Hull.Select(p => Flat(At(p, 0))).ToList();
        var points = _sites.SelectMany(s => new[] { new Vector2(s.X0, s.Y0), new Vector2(s.X1, s.Y1) }).Concat(hull).ToList();
        _bounds = (points.Aggregate(Vector2.Min) - new Vector2(16), points.Aggregate(Vector2.Max) + new Vector2(16));
        var waiting = _view.Frames.Count == 0 ? new() : _layout.Places(_view.Frames[0]).Where((_, i) => _view.Frames[0].Groups[i].Room < 0).Select(p => Flat(At(p, 0))).ToList();
        _framed = (waiting.Append(_bounds.Min + new Vector2(30)).Aggregate(Vector2.Min) - new Vector2(30), waiting.Append(_bounds.Max - new Vector2(30)).Aggregate(Vector2.Max) + new Vector2(30));

        _into = (a, b, c, colour) => _things.Add((a, b, c, colour));
        if (_view.IsShip)
            Ship(hull, waiting);
        else
            Ground();
        foreach (var site in _sites)
        {
            _into = (a, b, c, colour) => _things.Add((a, b, c, colour));
            if (_view.IsShip || site.Z > 2)
                Box(site.X0, site.Y0, site.Z > 2 ? 0 : -8, site.X1, site.Y1, site.Z - 0.3f, new(0.30f, 0.33f, 0.38f));
            _into = (a, b, c, colour) => _tall.Add((site, a, b, c, colour));
            Furnish(site);
        }
        _into = null;
        Obstacles();
    }

    /// <summary>
    /// What there is to hide behind on the open floor of a room: the more, the more cover it gives. Never where a group stands or goes
    /// in any beat so far, so it is set out again when a fight goes on.
    /// </summary>
    void Obstacles()
    {
        _obstacles.Clear();
        var trod = _sites.Select(_ => new HashSet<(int, int)>()).ToList();
        for (int n = 0; n < _view.Frames.Count; n++)
        {
            _after = _view.Frames[n];
            var frame = _view.Frames[Math.Max(0, n - 1)];
            Vector3[] from = PlacesIn(frame), to = PlacesIn(_after);
            for (int i = 0; i < to.Length; i++)
            {
                var way = WayBetween(from[i], frame.Groups[i].Room, to[i], _after.Groups[i].Room);
                float length = LengthOf(way);
                for (float far = 0; far <= length + 6; far += 6)
                {
                    var at = Flat(Along(way, MathF.Min(far, length)).At);
                    if (RoomAt(at) is { } site)
                        trod[site.Room].Add(((int)at.X / 6, (int)at.Y / 6));
                }
            }
        }
        _into = (a, b, c, colour) => _obstacles.Add((a, b, c, colour));
        foreach (var site in _sites.Where(s => !s.Round))
        {
            float wide = site.X1 - site.X0 - 24, deep = site.Y1 - site.Y0 - site.Depth - 24;
            if (wide <= 0 || deep <= 0)
                continue;
            int most = Math.Min(16, (int)(_view.Rooms[site.Room].Cover * wide * deep / 900));
            for (int i = 0; i < most; i++)
            {
                float x = site.X0 + 12 + wide * GroundRelief.Chance(site.Room * 57 + i, 101), y = site.Y0 + 12 + deep * GroundRelief.Chance(site.Room * 57 + i, 102);
                if (trod[site.Room].Any(t => MathF.Abs(t.Item1 * 6 + 3 - x) < 28 && MathF.Abs(t.Item2 * 6 + 3 - y) < 20) || _doors.Any(d => Vector2.Distance(Flat(d), new(x, y)) < 22))
                    continue;
                bool along = GroundRelief.Chance(i, 103 + site.Room) > 0.5f;
                if (i % 3 == 0)
                    // A low wall.
                    Box(x - (along ? 9 : 1.5f), y - (along ? 1.5f : 9), site.Z, x + (along ? 9 : 1.5f), y + (along ? 1.5f : 9), site.Z + 5, _concrete * 0.85f);
                else
                    for (int crate = 0; crate < 3; crate++)
                    {
                        float cx = x + (along ? (crate - 1) * 6 : crate * 1.2f), cy = y + (along ? crate * 1.2f : (crate - 1) * 6), high = 4 + 3 * GroundRelief.Chance(i * 3 + crate, 104);
                        Box(cx - 2.6f, cy - 2.6f, site.Z, cx + 2.6f, cy + 2.6f, site.Z + high, _view.IsShip ? new(0.45f, 0.49f, 0.53f) : new(0.50f, 0.42f, 0.28f));
                    }
            }
        }
        _into = null;
        _painted = null;
    }

    static bool OnEdge(Site site, Vector2 p) => site.Round ? MathF.Abs(Vector2.Distance(p, Flat(site.Middle)) - (site.X1 - site.X0) / 2) < 1.5f
        : site.Turned ? Enumerable.Range(0, 4).Any(i => InteriorLayout.Near(p, new[] { site.Corners[i], site.Corners[(i + 1) % 4] }, 1.5f))
        : p.X > site.X0 - 1.5f && p.X < site.X1 + 1.5f && p.Y > site.Y0 - 1.5f && p.Y < site.Y1 + 1.5f && !(p.X > site.X0 + 1.5f && p.X < site.X1 - 1.5f && p.Y > site.Y0 + 1.5f && p.Y < site.Y1 - 1.5f);

    /// <summary>What does not change while the camera rests.</summary>
    void Still()
    {
        if (!_view.IsShip)
            _raster.Terrain(_ground, 2, 2);
        foreach (var (a, b, c, colour) in _things.Concat(_obstacles))
            _raster.Solid(a, b, c, colour);
        foreach (var (site, a, b, c, colour) in _tall)
        {
            // Seen from the north it would hide the room.
            float high = Camera.Ahead.Y < -0.25f ? 0.22f : 1;
            Vector3 Cut(Vector3 p) => p with { Z = site.Z + (p.Z - site.Z) * high };
            _raster.Solid(Cut(a), Cut(b), Cut(c), colour);
        }
    }

    void Stars()
    {
        if (!_view.IsShip && _view.OutsideAir != InteriorAir.Vacuum)
            return;
        for (int i = 0; i < 260; i++)
        {
            float turn = GroundRelief.Chance(i, 1) * MathF.Tau, up = 2 * GroundRelief.Chance(i, 2) - 1, flat = MathF.Sqrt(1 - up * up), bright = GroundRelief.Chance(i, 3);
            _raster.Glow(Camera.Eye + 9000 * new Vector3(flat * MathF.Cos(turn), flat * MathF.Sin(turn), up), 1, 1.6f + bright, new Vector4(0.85f, 0.9f, 1, 0.35f + 0.6f * bright));
        }
    }

    // ----- a ship -----

    void Ship(List<Vector2> hull, List<Vector2> waiting)
    {
        Vector3 plate = new(0.62f, 0.66f, 0.73f), deck = new(0.25f, 0.27f, 0.31f);
        if (hull.Count < 3)
        {
            // Without its design nobody knows the hull: a bare deck under the rooms.
            Vector2 min = _bounds.Min + new Vector2(6), max = _bounds.Max - new Vector2(6);
            hull = new() { min, min with { X = max.X }, max, max with { X = min.X } };
        }
        if (hull.Zip(hull.Skip(1).Append(hull[0])).Sum(e => e.First.X * e.Second.Y - e.First.Y * e.Second.X) < 0)
            hull.Reverse();
        foreach (var (a, b, c) in Triangles(hull))
            Put(new(a, 0), new(b, 0), new(c, 0), deck);
        float middle = (hull.Min(p => p.Y) + hull.Max(p => p.Y)) / 2;
        for (int i = 0; i < hull.Count; i++)
        {
            Vector2 a = hull[i], b = hull[(i + 1) % hull.Count];
            // The belly draws in below the deck; its outside faces show on the near side, and the inside of the hull's upper half on the far side.
            Vector3 Under(Vector2 p, float share, float z) => new(p.X, middle + (p.Y - middle) * share, z);
            Quad(Under(a, 0.86f, -13), Under(b, 0.86f, -13), new(b, 0), new(a, 0), plate);
            Quad(Under(a, 0.5f, -22), Under(b, 0.5f, -22), Under(b, 0.86f, -13), Under(a, 0.86f, -13), plate * 0.8f);
            if (_doors.Where((_, p) => _view.Passages[p].RoomA < 0 || _view.Passages[p].RoomB < 0).Any(d => Vector2.Distance(Flat(d), (a + b) / 2) < 9))
                continue;
            Bar(a, b, 1.3f, 0, 0, 3, plate * 1.15f);
            Quad(new(b, 3), new(b, 13), new(a, 13), new(a, 3), plate * 0.72f);
        }
        foreach (var (min, max) in _layout.Fittings)
        {
            Vector3 a = At(min, 0), b = At(max, 0);
            Box(a.X, b.Y, -7, b.X, a.Y, 6, new(0.45f, 0.49f, 0.56f), new(0.52f, 0.56f, 0.64f));
        }
        foreach (var site in _sites.Where(s => _view.Rooms[s.Room].Straddles && KindOf(_view.Rooms[s.Room]) == "engine"))
        {
            // The nozzle of an engine behind its room.
            float radius = MathF.Min(13, 0.36f * (site.Y1 - site.Y0));
            Vector3 throat = new(site.X0 + 1, (site.Y0 + site.Y1) / 2, site.Z - 2);
            Tube(throat, throat - new Vector3(20, 0, 0), 0.45f * radius, radius, new(0.33f, 0.31f, 0.31f), 14, new(0.10f, 0.08f, 0.08f));
        }
        // The craft that the boarders came in lie alongside.
        foreach (var at in waiting)
        {
            Box(at.X - 23, at.Y - 14, -7, at.X + 23, at.Y + 14, -0.2f, new(0.33f, 0.36f, 0.34f), new(0.27f, 0.30f, 0.29f));
            Box(at.X + 23, at.Y - 8, -6, at.X + 31, at.Y + 8, -1.5f, new(0.40f, 0.44f, 0.42f), new(0.25f, 0.42f, 0.50f));
            foreach (int side in new[] { -1, 1 })
                Tube(new(at.X - 22, at.Y + 10 * side, -4), new(at.X - 29, at.Y + 10 * side, -4), 2, 3.2f, new(0.24f, 0.25f, 0.27f), 8, new(0.35f, 0.65f, 0.95f));
        }
    }

    /// <summary>A polygon that goes round to the left, cut into triangles, one corner after another.</summary>
    internal static List<(Vector2 A, Vector2 B, Vector2 C)> Triangles(IReadOnlyList<Vector2> polygon)
    {
        static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        var left = polygon.Where((p, i) => Vector2.Distance(p, polygon[(i + 1) % polygon.Count]) > 1e-3f).ToList();
        var triangles = new List<(Vector2, Vector2, Vector2)>();
        while (left.Count > 3)
        {
            int cut = -1;
            for (int i = 0; i < left.Count && cut < 0; i++)
            {
                Vector2 a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                if (Side(a, b, c) > 1e-3f && !left.Any(p => p != a && p != b && p != c && Side(a, b, p) >= 0 && Side(b, c, p) >= 0 && Side(c, a, p) >= 0))
                    cut = i;
            }
            if (cut >= 0)
                triangles.Add((left[(cut + left.Count - 1) % left.Count], left[cut], left[(cut + 1) % left.Count]));
            else
                // Nothing left but corners in one line: the straightest goes.
                cut = Enumerable.Range(0, left.Count).MinBy(i => MathF.Abs(Side(left[(i + left.Count - 1) % left.Count], left[i], left[(i + 1) % left.Count])));
            left.RemoveAt(cut);
        }
        if (left.Count == 3)
            triangles.Add((left[0], left[1], left[2]));
        return triangles;
    }

    // ----- a colony -----

    /// <summary>The ground by the air over it, pavement round the buildings, and streets between them with a broken line half way.</summary>
    void Ground()
    {
        int width = (int)_relief.LengthM, height = (int)_relief.WidthM;
        var soil = _view.OutsideAir switch
        {
            InteriorAir.Good => new Vector3(0.33f, 0.39f, 0.22f), InteriorAir.Thin => new(0.56f, 0.35f, 0.23f), InteriorAir.Vacuum => new(0.43f, 0.43f, 0.42f),
            InteriorAir.Poisonous => new(0.50f, 0.44f, 0.22f), _ => new(0.48f, 0.29f, 0.17f),
        };
        var colours = new Vector3[width * height];
        // The colony layout's river, roads and bridges, put where the rooms' centres put the layout, at least 3 wide to show.
        (Vector2 Min, Vector2 Max, bool Bridge) InPicture(ColonyRoadView r)
        {
            Vector2 a = _layout.FromMetres(r.MinX, r.MinY), b = _layout.FromMetres(r.MaxX, r.MaxY);
            Vector2 min = Vector2.Min(a, b), max = Vector2.Max(a, b), grow = Vector2.Max(Vector2.Zero, new Vector2(3) - (max - min)) / 2;
            return (min - grow, max + grow, r.Bridge);
        }
        var roads = _view.Roads.Select(InPicture).ToList();
        var river = _view.River is { } w ? InPicture(w) : ((Vector2 Min, Vector2 Max, bool Bridge)?)null;
        static bool Within(Vector2 p, (Vector2 Min, Vector2 Max, bool Bridge) r) => p.X >= r.Min.X && p.X <= r.Max.X && p.Y >= r.Min.Y && p.Y <= r.Max.Y;
        // With a saved layout: its curved roads, their straight bridge decks, and the terrain's rivers (frozen and lava ones in their own colours).
        var ways = _view.Ways.Select(w => _layout.LineFromMetres(w.Points, w.WidthM / 2)).ToList();
        var bridges = _view.Ways.SelectMany(w => w.Bridges.Select(b => _layout.LineFromMetres(new[] { b.From, b.To }, w.WidthM / 2 + 1))).ToList();
        var rivers = _view.Rivers.Select(r => (Shape: _layout.LineFromMetres(r.Centre, r.HalfWidthM), r.Kind)).ToList();
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                float nearest = float.MaxValue, next = float.MaxValue;
                Vector2 toNearest = default, toNext = default;
                foreach (var shape in _layout.Rooms)
                {
                    var plan = new Vector2(p.X, _relief.WidthM - p.Y);
                    float off = shape.DistanceTo(plan);
                    var to = Vector2.Clamp(plan, shape.Centre - shape.Half, shape.Centre + shape.Half) - plan;
                    if (off < nearest)
                        (nearest, toNearest, next, toNext) = (off, to, nearest, toNearest);
                    else if (off < next)
                        (next, toNext) = (off, to);
                }
                // Half way between two buildings that face each other.
                bool line = nearest > 11 && next - nearest < 1.1f && Vector2.Dot(toNearest, toNext) < -0.9f * toNearest.Length() * toNext.Length();
                float grain = GroundRelief.Noise(p.X / 3, p.Y / 3, 5), patches = GroundRelief.Noise(p.X / 45, p.Y / 45, 6);
                var colour = soil * (0.80f + 0.26f * patches + 0.16f * grain);
                bool town = p.X > _bounds.Min.X && p.X < _bounds.Max.X && p.Y > _bounds.Min.Y && p.Y < _bounds.Max.Y;
                if (nearest < 6.5f)
                    colour = nearest < 5.6f ? new Vector3(0.47f, 0.47f, 0.48f) * (0.94f + 0.1f * grain) : new(0.66f, 0.66f, 0.66f);
                else if (town && nearest < 60)
                    colour = line && (p.X + p.Y) % 18 < 10 ? new(0.80f, 0.79f, 0.70f) : new Vector3(0.235f, 0.24f, 0.255f) * (0.92f + 0.16f * grain);
                else if (_view.OutsideAir == InteriorAir.Vacuum)
                    for (int i = 0; i < 40; i++)
                    {
                        // Small craters, dark on one side and light on the other.
                        var hole = new Vector2(GroundRelief.Chance(i, 7) * width, GroundRelief.Chance(i, 8) * height);
                        float radius = 6 + 18 * GroundRelief.Chance(i, 9) * GroundRelief.Chance(i, 10), off = Vector2.Distance(p, hole) / radius;
                        if (off < 1.15f)
                            colour *= off < 1 ? 0.82f + 0.25f * Vector2.Dot(p - hole, new Vector2(0.7f, 0.7f)) / radius : 1.12f;
                    }
                if (nearest >= 6.5f)
                {
                    var plan = new Vector2(p.X, _relief.WidthM - p.Y);
                    if (river is { } water && Within(plan, water))
                        colour = new Vector3(0.20f, 0.40f, 0.57f) * (0.95f + 0.1f * grain);
                    foreach (var road in roads)
                        if (Within(plan, road))
                            colour = road.Bridge ? new Vector3(0.80f, 0.78f, 0.72f) : new Vector3(0.42f, 0.40f, 0.36f) * (0.95f + 0.1f * grain);
                    foreach (var (shape, kind) in rivers)
                        if (InteriorLayout.Near(plan, shape.Line, shape.Half))
                            colour = kind switch
                            {
                                "Frozen" => new Vector3(0.78f, 0.86f, 0.92f), "Lava" => new(0.85f, 0.32f, 0.08f), _ => new Vector3(0.20f, 0.40f, 0.57f),
                            } * (0.95f + 0.1f * grain);
                    foreach (var (path, half) in ways)
                        if (InteriorLayout.Near(plan, path, half))
                            colour = new Vector3(0.42f, 0.40f, 0.36f) * (0.95f + 0.1f * grain);
                    foreach (var (deck, half) in bridges)
                        if (InteriorLayout.Near(plan, deck, half))
                            colour = new Vector3(0.80f, 0.78f, 0.72f);
                }
                colours[y * width + x] = Vector3.Clamp(colour, Vector3.Zero, Vector3.One);
            }
        });
        _raster.Ground(colours, width, height, new Vector2(_relief.LengthM, _relief.WidthM));
        for (int i = 0; i < 4; i++)
            _ground[i] = new Vector3(i % 2 * _relief.LengthM, i / 2 * _relief.WidthM, 0);
        foreach (var (a, b, c, colour) in _relief.Things(new int[50 * 31]))
            _things.Add((a, b, c, colour * soil * 2));
    }

    // ----- what is in the rooms -----

    /// <summary>What a room is for. The rooms of a building of the data have only a name.</summary>
    static string KindOf(InteriorRoomView room)
    {
        if (room.Kind.Length > 0)
            return room.Kind;
        foreach (var (word, kind) in new[] { ("command", "command"), ("bridge", "bridge"), ("dome", "farm"), ("quarters", "crew"), ("rooms", "crew"), ("plant", "reactor"), ("life support", "reactor"), ("store", "cargo"), ("reactor", "reactor"),
                     ("engine", "engine"), ("cargo", "cargo"), ("tank", "fueltank"), ("airlock", ""), ("entrance", ""), ("corridor", ""), ("hall", "") })
            if (room.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                return kind;
        return "other";
    }

    static Vector3 WallOf(string kind) => kind switch
    {
        "admin" or "command" or "control" or "academy" => new(0.74f, 0.71f, 0.62f),
        "habitat" or "crew" => new(0.76f, 0.66f, 0.54f),
        "farm" => new(0.55f, 0.68f, 0.56f),
        "power" or "fuel" or "reactor" => new(0.64f, 0.66f, 0.70f),
        "research" or "survey" => new(0.62f, 0.69f, 0.76f),
        "spaceport" or "airfield" or "logistics" => new(0.62f, 0.64f, 0.64f),
        _ => new(0.62f, 0.55f, 0.48f),
    };

    /// <summary>
    /// Along the north wall, clear of the groups and the doors: what tells a room from others. In a colony that is the part of the building that still
    /// stands behind the opened hall; in a ship its machines and fittings.
    /// </summary>
    void Furnish(Site site)
    {
        string kind = KindOf(_view.Rooms[site.Room]);
        if (kind.Length == 0)
            return;
        float depth = site.Depth, wide = site.X1 - site.X0 - 6, y1 = site.Y1 - 2.5f, y0 = y1 - depth + 4;
        if (site.Round)
        {
            // Greenery all round under the dome, where no room and no way is.
            for (int i = 0; i < 40; i++)
            {
                var at = site.Somewhere(i, 90);
                if (_sites.Any(s => s != site && at.X > s.X0 - 7 && at.X < s.X1 + 7 && at.Y > s.Y0 - 7 && at.Y < s.Y1 + 7) || Vector3.Distance(at, site.Middle) < 0.33f * (site.X1 - site.X0) || _doors.Any(d => Vector3.Distance(d, at) < 20))
                    continue;
                Tube(at, at + Lift(3), 0.8f, 0.8f, new(0.35f, 0.25f, 0.16f), 5);
                Tube(at + Lift(3), at + Lift(15), 4.5f, 0.3f, new(0.20f, 0.42f, 0.18f), 7);
            }
            return;
        }
        int slots = Math.Max(1, (int)MathF.Round(wide / MathF.Max(24, depth)));
        float slot = wide / slots;
        for (int i = 0; i < slots; i++)
        {
            float x0 = site.X0 + 3 + slot * i + 1.5f, x1 = x0 + slot - 3, x = (x0 + x1) / 2;
            // Nothing stands in a way.
            if (site.Ways.Any(w => w.IsDoor && w.At.X > x0 - 8 && w.At.X < x1 + 8 && w.At.Y > y0 - 7))
            {
                if (x1 - x0 < 30 || site.Ways.Any(w => w.IsDoor && MathF.Abs(w.At.X - x) < (x1 - x0) / 2 - 10 && w.At.Y > y0 - 7))
                    continue;
                (x0, x1) = (x0 + 10, x1 - 10);
            }
            Fitting(kind, i, x0, y0, x1, y1, site.Z);
        }
    }

    static readonly Vector3 _concrete = new(0.62f, 0.62f, 0.61f), _steel = new(0.50f, 0.54f, 0.59f), _dark = new(0.22f, 0.23f, 0.26f);

    /// <summary>One thing by the kind of room, in the space from one corner to the other.</summary>
    void Fitting(string kind, int n, float x0, float y0, float x1, float y1, float z)
    {
        float x = (x0 + x1) / 2, y = (y0 + y1) / 2, wide = x1 - x0, deep = y1 - y0, radius = MathF.Min(wide, deep) / 2 - 0.5f;
        var middle = new Vector3(x, y, z);
        // A block with lit windows in its south and west sides.
        void Block(float a0, float b0, float a1, float b1, float high, Vector3 colour)
        {
            Box(a0, b0, z, a1, b1, z + high, colour, colour * 0.75f);
            for (float up = 4; up + 3.5f < high; up += 6)
            {
                for (float a = a0 + 2; a + 2.6f < a1; a += 4.6f)
                    Quad(new(a, b0 - 0.25f, z + up), new(a + 2.6f, b0 - 0.25f, z + up), new(a + 2.6f, b0 - 0.25f, z + up + 3), new(a, b0 - 0.25f, z + up + 3), Lit(a, up));
                for (float b = b0 + 2; b + 2.6f < b1; b += 4.6f)
                    Quad(new(a0 - 0.25f, b + 2.6f, z + up), new(a0 - 0.25f, b, z + up), new(a0 - 0.25f, b, z + up + 3), new(a0 - 0.25f, b + 2.6f, z + up + 3), Lit(b, up + 1));
            }
        }
        static Vector3 Lit(float a, float up) => GroundRelief.Chance((int)(a * 3), (int)up) > 0.45f ? new(1.35f, 1.1f, 0.62f) : new(0.16f, 0.22f, 0.29f);
        void Containers(float high)
        {
            Vector3[] paints = { new(0.62f, 0.28f, 0.20f), new(0.22f, 0.40f, 0.56f), new(0.66f, 0.55f, 0.22f), new(0.34f, 0.46f, 0.32f) };
            for (int row = 0; row < 2; row++)
                for (float a = x0, i = 0; a + 9 < x1 + 1; a += 10.5f, i++)
                {
                    int stack = 1 + (int)(high * GroundRelief.Chance((int)i + 9 * n + 31 * row, 11 + (int)x0));
                    for (int level = 0; level < stack; level++)
                        Box(a, y0 + row * deep / 2 + 0.8f, z + 5.2f * level, a + 9.4f, y0 + (row + 1) * deep / 2 - 0.8f, z + 5.2f * level + 5, paints[(int)(4 * GroundRelief.Chance((int)i * 7 + row + level * 3, 12 + n)) % 4]);
                }
        }
        switch (kind)
        {
            // ----- of a colony -----
            case "admin" or "command" or "control" or "academy":
                Block(x0, y0 + 0.3f * deep, x1, y1, n % 2 == 0 ? 34 : 22, new(0.70f, 0.69f, 0.64f));
                if (n % 2 == 0)
                    Tube(new(x, y1 - 5, z + 34), new(x, y1 - 5, z + 48), 0.6f, 0.3f, _steel, 5);
                break;
            case "habitat" when n % 3 == 1 && _view.OutsideAir != InteriorAir.Good:
                Dome(middle, radius, new(0.55f, 0.72f, 0.80f));
                break;
            case "habitat":
                Block(x0, y0 + 0.35f * deep, x1, y1, 20 + 9 * GroundRelief.Chance(n, 21), new(0.74f, 0.62f, 0.50f));
                break;
            case "research":
                Block(x0, y0 + 0.4f * deep, x1, y1, 16, new(0.72f, 0.75f, 0.78f));
                if (n % 2 == 0)
                    Dome(new(x, y1 - 0.3f * deep, z + 16), 0.28f * deep, new(0.85f, 0.87f, 0.90f));
                break;
            case "power" when n % 2 == 0:
                Tube(middle, middle + Lift(20), radius, 0.66f * radius, _concrete * 1.15f, 16);
                Tube(middle + Lift(20), middle + Lift(30), 0.66f * radius, 0.74f * radius, _concrete * 1.15f, 16, _dark);
                break;
            case "power":
                Box(x0, y0 + 0.3f * deep, z, x1, y1, z + 11, _concrete, _steel);
                Dome(new(x, y + 0.15f * deep, z + 11), 0.6f * radius, _concrete * 1.2f);
                break;
            case "refinery" or "industry" when n % 2 == 1:
                foreach (float a in new[] { x - 0.25f * wide, x + 0.25f * wide })
                    Tube(new(a, y, z), new(a, y, z + 18), MathF.Min(0.21f * wide, 0.42f * deep), MathF.Min(0.21f * wide, 0.42f * deep), _steel * 1.2f, 12);
                Tube(new(x0, y0 + 2, z + 9), new(x1, y0 + 2, z + 9), 1, 1, new(0.70f, 0.42f, 0.18f), 6);
                break;
            case "refinery" or "industry" or "shipyard" when kind != "shipyard" || n % 2 == 1:
                // A hall with a sawtooth roof, and stacks behind it.
                Box(x0, y0 + 0.35f * deep, z, x1, y1, z + 12, new(0.52f, 0.46f, 0.41f), _dark);
                for (float a = x0; a + 7 < x1 + 1; a += 8)
                {
                    Quad(new(a, y0 + 0.35f * deep, z + 12), new(a + 8, y0 + 0.35f * deep, z + 12), new(a + 8, y1, z + 12), new(a, y1, z + 18), _steel);
                    Quad(new(a, y1, z + 12), new(a, y0 + 0.35f * deep, z + 12), new(a, y0 + 0.35f * deep, z + 18), new(a, y1, z + 18), new(0.45f, 0.60f, 0.68f));
                    Quad(new(a, y0 + 0.35f * deep, z + 18), new(a + 8, y0 + 0.35f * deep, z + 12), new(a + 8, y1, z + 12), new(a, y1, z + 18), _steel);
                    Put(new(a, y0 + 0.35f * deep, z + 12), new(a + 8, y0 + 0.35f * deep, z + 12), new(a, y0 + 0.35f * deep, z + 18), new(0.52f, 0.46f, 0.41f));
                }
                foreach (float a in new[] { x - 0.2f * wide, x + 0.2f * wide })
                {
                    Tube(new(a, y1 - 4, z + 10), new(a, y1 - 4, z + 36), 2.3f, 1.8f, _concrete, 8, _dark);
                    Tube(new(a, y1 - 4, z + 32), new(a, y1 - 4, z + 34), 2.4f, 2.3f, new(0.75f, 0.20f, 0.16f), 8);
                }
                break;
            case "shipyard":
                // A gantry over a hull that is being built.
                foreach (float a in new[] { x0 + 1.5f, x1 - 1.5f })
                    foreach (float b in new[] { y0 + 2, y1 - 2 })
                        Box(a - 1.2f, b - 1.2f, z, a + 1.2f, b + 1.2f, z + 27, new(0.80f, 0.58f, 0.16f));
                foreach (float b in new[] { y0 + 2, y1 - 2 })
                    Box(x0, b - 1.4f, z + 27, x1, b + 1.4f, z + 30, new(0.80f, 0.58f, 0.16f));
                Tube(new(x0 + 5, y, z + 7), new(x1 - 5, y, z + 7), 0.55f * radius, 0.2f * radius, _steel * 1.1f, 10);
                break;
            case "fuel" or "fueltank" or "tank":
                Tube(middle, middle + Lift(17), radius, radius, new(0.78f, 0.79f, 0.80f), 16);
                Tube(middle + Lift(17), middle + Lift(19.5f), radius, 0.3f * radius, new(0.70f, 0.71f, 0.73f), 16);
                Tube(middle + Lift(11), middle + Lift(13), radius + 0.2f, radius + 0.2f, new(0.72f, 0.30f, 0.16f), 16);
                break;
            case "mine":
                if (n % 2 == 0)
                {
                    // A headframe with its wheel.
                    var top = middle + Lift(32);
                    foreach (var foot in new[] { new Vector3(-9, -7, 0), new Vector3(9, -7, 0), new Vector3(9, 7, 0), new Vector3(-9, 7, 0) })
                        Tube(middle + foot, top, 1.1f, 0.8f, new(0.60f, 0.36f, 0.20f), 5);
                    Tube(top + new Vector3(0, -1, 0), top + new Vector3(0, 1, 0), 5, 5, _dark, 12);
                }
                else
                    Tube(middle, middle + Lift(14), radius, 1, new(0.44f, 0.37f, 0.31f), 11);
                break;
            case "farm":
                // Rows of plants under a low glass roof.
                for (float b = y0 + 1; b + 4 < y1; b += 7)
                    Box(x0, b, z, x1, b + 4, z + 3.5f, new(0.36f, 0.26f, 0.17f), new(0.26f + 0.1f * GroundRelief.Chance((int)b, n), 0.56f, 0.20f));
                foreach (float a in new[] { x0, x1 })
                    for (float b = y0; b <= y1; b += deep / 2)
                        Tube(new(a, b, z), new(a, b, z + 12), 0.4f, 0.4f, _steel * 1.3f, 4);
                foreach (float b in new[] { y0, y0 + deep / 2, y1 })
                    Tube(new(x0, b, z + 12), new(x1, b, z + 12), 0.4f, 0.4f, new(0.62f, 0.80f, 0.84f), 4);
                break;
            case "spaceport":
                Tube(middle, middle + Lift(1), radius, radius, new(0.30f, 0.31f, 0.33f), 20);
                Tube(middle + Lift(1), middle + Lift(1.3f), 0.8f * radius, 0.8f * radius, new(0.85f, 0.72f, 0.20f), 20);
                Tube(middle + Lift(1.3f), middle + Lift(1.6f), 0.68f * radius, 0.68f * radius, new(0.30f, 0.31f, 0.33f), 20);
                if (n % 2 == 0)
                    Craft(GroundModel3D.Gunship, middle + Lift(4), radius / 4.6f);
                break;
            case "airfield":
                Box(x0, y0, z, x1, y1, z + 0.5f, new(0.27f, 0.28f, 0.30f));
                if (n % 2 == 0)
                    Craft(GroundModel3D.Jet, middle + Lift(4), radius / 6);
                else
                    Block(x0, y1 - 0.4f * deep, x1, y1, 24, _concrete);
                break;
            case "survey" or "sensorpost":
                Tube(middle, middle + Lift(14), 2.5f, 2, _concrete, 8);
                Tube(middle + Lift(14), middle + new Vector3(-5, -6, 21), 1.5f, 0.75f * radius, new(0.82f, 0.84f, 0.86f), 14, new(0.62f, 0.66f, 0.70f));
                break;
            case "storage" or "logistics":
                Containers(3.9f);
                break;

            // ----- of a ship -----
            case "bridge" or "firecontrol" or "sensor":
                // Desks before a wall of screens.
                Box(x0, y0 + 0.35f * deep, z, x1, y0 + 0.35f * deep + 5, z + 5, _dark, new(0.16f, 0.34f, 0.44f));
                for (float a = x0; a + 7 < x1 + 1; a += 8.5f)
                {
                    Box(a, y1 - 2, z + 4, a + 7.5f, y1, z + 13, _dark);
                    Quad(new(a + 0.6f, y1 - 2.2f, z + 5), new(a + 6.9f, y1 - 2.2f, z + 5), new(a + 6.9f, y1 - 2.2f, z + 12), new(a + 0.6f, y1 - 2.2f, z + 12), GroundRelief.Chance((int)a, 31) > 0.3f ? new(0.35f, 1.15f, 1.3f) : new(1.3f, 0.8f, 0.3f));
                    Box(a + 2.5f, y0 + 1, z, a + 5, y0 + 3.5f, z + 4.5f, new(0.30f, 0.33f, 0.40f));
                }
                break;
            case "crew":
                for (float a = x0; a + 7 < x1 + 1; a += 9)
                    foreach (float up in new[] { 1.2f, 7.2f })
                    {
                        Box(a, y1 - 0.6f * deep, z + up, a + 7, y1, z + up + 1.2f, _steel);
                        Box(a + 0.5f, y1 - 0.6f * deep + 0.5f, z + up + 1.2f, a + 6.5f, y1 - 0.5f, z + up + 2.6f, new(0.30f, 0.40f, 0.55f), new(0.42f, 0.52f, 0.66f));
                    }
                break;
            case "weapon" or "launcher" or "pointdefence":
                // The breech of a gun on its mount.
                Box(x - 0.36f * wide, y - 4, z, x + 0.1f * wide, y + 4, z + 4, _dark);
                Tube(new(x - 0.42f * wide, y, z + 7), new(x + 0.05f * wide, y, z + 7), 4.2f, 4.2f, _steel * 0.9f, 10);
                Tube(new(x + 0.05f * wide, y, z + 7), new(x1, y, z + 7), 2.2f, 1.8f, _steel, 8);
                break;
            case "magazine":
                for (float a = x0 + 2.4f; a + 2 < x1; a += 5)
                    for (float b = y0 + 4; b + 2 < y1; b += 6)
                    {
                        Tube(new(a, b, z), new(a, b, z + 7), 1.8f, 1.8f, new(0.62f, 0.54f, 0.26f), 7);
                        Tube(new(a, b, z + 7), new(a, b, z + 10.5f), 1.8f, 0.3f, new(0.56f, 0.24f, 0.18f), 7);
                    }
                break;
            case "reactor" or "battery":
                Tube(middle, middle + Lift(5), radius, radius, _steel, 14);
                Tube(middle + Lift(5), middle + Lift(7.5f), 0.84f * radius, 0.84f * radius, new(0.35f, 1.3f, 1.35f), 14);
                Tube(middle + Lift(7.5f), middle + Lift(13), radius, 0.7f * radius, _steel * 1.1f, 14);
                break;
            case "engine" or "warpdrive" or "jumpdrive":
                Tube(new(x0, y, z + 0.8f * radius), new(x1, y, z + 0.8f * radius), 0.72f * radius, 0.72f * radius, _steel * 0.9f, 14, _dark);
                foreach (float share in new[] { 0.2f, 0.5f, 0.8f })
                    Tube(new(x0 + share * wide - 1, y, z + 0.8f * radius), new(x0 + share * wide + 1, y, z + 0.8f * radius), 0.8f * radius, 0.8f * radius, kind == "engine" ? new(0.95f, 0.50f, 0.18f) : new(0.55f, 0.45f, 1.1f), 14);
                break;
            case "cargo":
                Containers(_view.IsShip ? 2.9f : 3.9f);
                break;
            default:
                // Cabinets and pipes.
                for (float a = x0; a + 6 < x1 + 1; a += 7.5f)
                    Box(a, y1 - 0.45f * deep, z, a + 6.4f, y1, z + 7 + 5 * GroundRelief.Chance((int)a, 41), _steel * (0.8f + 0.3f * GroundRelief.Chance((int)a, 42)), _dark);
                Tube(new(x0, y0 + 0.4f * deep, z + 2), new(x1, y0 + 0.4f * deep, z + 2), 1.3f, 1.3f, new(0.66f, 0.40f, 0.18f), 6);
                break;
        }
    }

    /// <summary>One of the aircraft of a battle, parked with its nose to the south-east.</summary>
    void Craft(GroundModel3D model, Vector3 at, float size)
    {
        float cos = MathF.Cos(-0.9f), sin = MathF.Sin(-0.9f);
        Vector3 On(Vector3 p) => at + size * new Vector3(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos, p.Z);
        foreach (var face in model.Faces)
            Put(On(face.A), On(face.B), On(face.C), GroundModel3D.Colour(face.Paint, new(0.62f, 0.66f, 0.70f)));
    }
}
