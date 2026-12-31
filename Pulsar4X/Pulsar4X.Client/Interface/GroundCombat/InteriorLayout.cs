using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>A room as it is drawn: a box, or a circle for a dome that other rooms stand in.</summary>
internal readonly record struct RoomShape(Vector2 Centre, Vector2 Half, bool Round, float Turn = 0)
{
    /// <summary>Its own axes in the plan: <see cref="Half"/>.X along the first, .Y along the second, turned by <see cref="Turn"/> (radians, plan frame).</summary>
    Vector2 AxisX => new(MathF.Cos(Turn), MathF.Sin(Turn));
    Vector2 AxisY => new(-MathF.Sin(Turn), MathF.Cos(Turn));

    /// <summary>A plan point in its own unturned frame about its middle.</summary>
    public Vector2 Local(Vector2 p) => new(Vector2.Dot(p - Centre, AxisX), Vector2.Dot(p - Centre, AxisY));

    /// <summary>The plan point of a point in its own frame (<see cref="Local"/>).</summary>
    public Vector2 Plan(Vector2 local) => Centre + AxisX * local.X + AxisY * local.Y;

    /// <summary>Its four corners in the plan, counter-clockwise in its own frame from the corner at -Half.</summary>
    public Vector2[] Corners()
    {
        Vector2 x = AxisX * Half.X, y = AxisY * Half.Y;
        return new[] { Centre - x - y, Centre + x - y, Centre + x + y, Centre - x + y };
    }

    public bool Contains(Vector2 p, float margin = 0) => Round ? Vector2.Distance(p, Centre) <= Half.X + margin
        : MathF.Abs(Local(p).X) <= Half.X + margin && MathF.Abs(Local(p).Y) <= Half.Y + margin;

    /// <summary>The point of its edge in a direction from its middle.</summary>
    public Vector2 Edge(Vector2 way)
    {
        if (way.LengthSquared() < 1e-6f)
            way = -Vector2.UnitX;
        way = Vector2.Normalize(way);
        var own = new Vector2(Vector2.Dot(way, AxisX), Vector2.Dot(way, AxisY));
        return Centre + way * (Round ? Half.X : MathF.Min(Half.X / MathF.Max(1e-4f, MathF.Abs(own.X)), Half.Y / MathF.Max(1e-4f, MathF.Abs(own.Y))));
    }

    /// <summary>Whether a line leads over it, more than along its edge.</summary>
    public bool Meets(Vector2 from, Vector2 to)
    {
        // How much of the line is between its sides, and between its top and bottom.
        float first = 0, last = 1;
        foreach (var (axis, halfOf) in new[] { (AxisX, Half.X), (AxisY, Half.Y) })
        {
            float start = Vector2.Dot(from - Centre, axis), way = Vector2.Dot(to - from, axis), half = halfOf - 0.5f;
            if (MathF.Abs(way) < 1e-4f)
            {
                if (MathF.Abs(start) >= half)
                    return false;
                continue;
            }
            float a = (-half - start) / way, b = (half - start) / way;
            (first, last) = (MathF.Max(first, MathF.Min(a, b)), MathF.Min(last, MathF.Max(a, b)));
        }
        return first < last;
    }

    public float DistanceTo(Vector2 p) => Round ? MathF.Max(0, Vector2.Distance(p, Centre) - Half.X)
        : Vector2.Max(Vector2.Zero, Vector2.Abs(Local(p)) - Half).Length();
}

/// <summary>A door or wall as it is drawn.</summary>
/// <param name="Way">From its first room to its second, of length one.</param>
/// <param name="From">The two ends of what joins its rooms where they do not touch.</param>
internal readonly record struct PassageShape(Vector2 At, Vector2 Way, Vector2 From, Vector2 To)
{
    /// <summary>The corners of a way that goes round other rooms, from <see cref="From"/> to <see cref="To"/>; null for a straight one.</summary>
    public Vector2[]? Round { get; init; }
}

/// <summary>
/// Where the rooms, doors and groups of a building or ship go in a picture. The rooms of a building stand as in its plan, north up, and are
/// as large as their floors, but none so small that nobody fits into it. Those of a ship stand as in its design (<see cref="ShipPlan"/>),
/// and a colony's facilities as they are laid out, put in place in the same way: the largest can be hundreds of times as long as the smallest.
/// </summary>
internal sealed class InteriorLayout
{
    public static readonly Vector2 Token = new(36, 20);
    const float RoomHeightM = 3, OutsideMargin = 120, Margin = 34;
    /// <summary>The height of a room's label, over which no group stands, and that when its name takes two lines.</summary>
    public const float LabelPx = 34, WrappedLabelPx = 48;

    public RoomShape[] Rooms { get; }
    public PassageShape[] Passages { get; }
    /// <summary>A ship's hull, closed; empty for a building.</summary>
    public Vector2[] Hull => _plan?.Hull ?? Array.Empty<Vector2>();
    /// <summary>What stands on a ship's hull and is no room.</summary>
    public IReadOnlyList<(Vector2 Min, Vector2 Max)> Fittings => _plan?.Fittings ?? Array.Empty<(Vector2, Vector2)>();
    /// <summary>1 for a ship's room above another, -1 for one below, 0 for the rest.</summary>
    public int DeckOf(int room) => _plan?.Decks[room] ?? 0;
    /// <summary>Whether a name that is too long for its room goes on in a second line: there is room for it in a colony's facilities.</summary>
    public bool WrapsNames { get; }
    readonly GroundInteriorView _view;
    readonly ShipPlan? _plan;
    readonly Vector2 _origin, _size;

    public InteriorLayout(GroundInteriorView view, Vector2 origin, Vector2 size)
    {
        (_view, _origin, _size) = (view, origin, size);
        bool facilities = WrapsNames = !view.IsShip && view.Rooms.Any(r => r.LengthM > 0);
        // The attackers of a colony stand to the west of it.
        var aside = new Vector2(OutsideMargin - Margin, 0);
        _plan = view.IsShip ? new ShipPlan(view, origin, size) : facilities ? new ShipPlan(view, origin + aside, size - aside) : null;
        Rooms = _plan?.Rooms ?? Floors();

        var passages = new PassageShape[view.Passages.Count];
        foreach (var p in view.Passages.Where(p => p.RoomA >= 0 && p.RoomB >= 0))
        {
            if (_plan != null)
            {
                passages[p.Id] = Joined(p);
                continue;
            }
            RoomShape a = Rooms[p.RoomA], b = Rooms[p.RoomB];
            var way = Vector2.Normalize(b.Centre - a.Centre is var d && d.LengthSquared() > 1e-6f ? d : Vector2.UnitX);
            // The door of a room in the dome is in that room's own wall.
            var (from, to) = a.Round && a.Contains(b.Centre) ? (b.Edge(-way), b.Edge(-way)) : b.Round && b.Contains(a.Centre) ? (a.Edge(way), a.Edge(way)) : (a.Edge(way), b.Edge(-way));
            passages[p.Id] = new PassageShape((from + to) / 2, way, from, to);
        }
        // What leads outside is where there is most room for it, and to the west if it can be: the attackers stand there.
        var placed = view.Passages.Where(p => p.RoomA >= 0 && p.RoomB >= 0).Select(p => passages[p.Id].At).ToList();
        float enough = 0.12f * size.Y;
        foreach (var p in view.Passages.Where(p => p.RoomA < 0 || p.RoomB < 0))
        {
            if (Hull.Length > 0)
            {
                passages[p.Id] = Outer(p, placed);
                continue;
            }
            int room = Math.Max(p.RoomA, p.RoomB);
            var ways = Enumerable.Range(0, 24).Select(i => new Vector2(MathF.Cos(i * MathF.PI / 12), MathF.Sin(i * MathF.PI / 12))).ToList();
            // Of a facility, on a side from which one gets out of the colony without going over another.
            if (facilities && new[] { -Vector2.UnitX, Vector2.UnitY, -Vector2.UnitY, Vector2.UnitX }.Where(way => !Rooms.Where((_, i) => i != room)
                    .Any(r => r.Meets(Rooms[room].Edge(way), Rooms[room].Edge(way) + way * size.Length()))).ToList() is { Count: > 0 } free)
                ways = free;
            var out_ = ways.MaxBy(way =>
            {
                var at = Rooms[room].Edge(way) + way * 4;
                float free = Rooms.Where((_, i) => i != room).Select(r => r.DistanceTo(at)).Concat(placed.Select(o => Vector2.Distance(o, at))).DefaultIfEmpty(enough).Min();
                return MathF.Min(free, enough) - 0.35f * enough * way.X - 0.02f * MathF.Abs(way.Y);
            });
            var edge = Rooms[room].Edge(out_);
            passages[p.Id] = new PassageShape(edge, p.RoomA < 0 ? -out_ : out_, edge, edge);
            placed.Add(edge);
        }
        Passages = passages;
    }

    public bool IsOf(GroundInteriorView view, Vector2 origin, Vector2 size) => (view, origin, size) == (_view, _origin, _size);

    /// <summary>
    /// The way between two rooms of a ship: straight across where they face each other. One that would lead over another room goes round it,
    /// beside or above the rooms in its way.
    /// </summary>
    PassageShape Joined(InteriorPassageView p)
    {
        RoomShape a = Rooms[p.RoomA], b = Rooms[p.RoomB];
        Vector2 low = Vector2.Max(a.Centre - a.Half, b.Centre - b.Half), high = Vector2.Min(a.Centre + a.Half, b.Centre + b.Half);
        var facing = high - low;
        Vector2 from, to;
        if (facing.Y > 12 || facing.X > 12)
        {
            // The middle of the wall that both have, and the sides of the rooms there.
            var middle = (low + high) / 2;
            bool abreast = facing.Y <= 12;
            Vector2 Side(RoomShape of, RoomShape other) => abreast ? new(middle.X, of.Centre.Y + MathF.CopySign(of.Half.Y, other.Centre.Y - of.Centre.Y))
                : new(of.Centre.X + MathF.CopySign(of.Half.X, other.Centre.X - of.Centre.X), middle.Y);
            (from, to) = (Side(a, b), Side(b, a));
        }
        else
            (from, to) = (a.Edge(b.Centre - a.Centre), b.Edge(a.Centre - b.Centre));
        var way = Vector2.Normalize(b.Centre - a.Centre);
        if (Vector2.Distance(from, to) > 1)
            way = Vector2.Normalize(to - from);
        var straight = new PassageShape((from + to) / 2, way, from, to);
        List<RoomShape> Crossed(params Vector2[] path) => Rooms.Where((r, i) => i != p.RoomA && i != p.RoomB && path.Zip(path.Skip(1)).Any(s => r.Meets(s.First, s.Second))).ToList();
        var inTheWay = Crossed(from, to);
        if (inTheWay.Count == 0)
            return straight;

        var past = inTheWay.Append(a).Append(b).ToList();
        const float beside = 5;
        var (best, crossed, length) = (straight, inTheWay.Count, 0f);
        foreach (int side in new[] { -1, 1 })
            foreach (bool upright in new[] { true, false })
            {
                var axis = upright ? Vector2.UnitX : Vector2.UnitY;
                float line = past.Select(r => Vector2.Dot(r.Centre, axis) + side * (Vector2.Dot(r.Half, axis) + beside)).MaxBy(x => x * side);
                Vector2 start = a.Centre + side * axis * a.Half, end = b.Centre + side * axis * b.Half;
                Vector2 On(Vector2 at) => upright ? at with { X = line } : at with { Y = line };
                Vector2 c = On(start), d = On(end);
                if (Vector2.Distance(c, d) < 1)
                    continue;
                int over = Crossed(start, c, d, end).Count;
                float far = Vector2.Distance(start, c) + Vector2.Distance(c, d) + Vector2.Distance(d, end);
                if (over < crossed || over == crossed && far < length)
                    (best, crossed, length) = (new PassageShape((c + d) / 2, Vector2.Normalize(d - c), start, end) { Round = new[] { start, c, d, end } }, over, far);
            }
        return best;
    }

    /// <summary>A door or wall in the hull of a ship: straight out from its room by the shortest way that is free, or round the rooms about it when none is.</summary>
    PassageShape Outer(InteriorPassageView p, List<Vector2> placed)
    {
        int room = Math.Max(p.RoomA, p.RoomB);
        PassageShape best = default;
        float least = float.MaxValue;
        var shape = Rooms[room];
        foreach (var way in new[] { Vector2.UnitY, -Vector2.UnitY, -Vector2.UnitX, Vector2.UnitX })
        foreach (float along in new[] { 0, -0.6f, 0.6f })
        {
            Vector2 from = shape.Centre + shape.Half * (way + along * new Vector2(MathF.Abs(way.Y), MathF.Abs(way.X))), to = from;
            for (int n = 0; n < 400 && _plan!.InHull(to + way); n++)
                to += way * 3;
            float cost = Vector2.Distance(from, to) + (Rooms.Where((_, r) => r != room).Any(r => r.Meets(from, to + way * 14)) ? 10000 : 0)
                + placed.Sum(o => 4 * MathF.Max(0, 34 - Vector2.Distance(o, to))) + (along == 0 ? 0 : 3);
            if (cost < least)
                (least, best) = (cost, new PassageShape(to, p.RoomA < 0 ? -way : way, from, to));
        }
        if (least >= 10000)
        {
            // Rooms stand on all sides of it: out into the space between them, along that past the ones in the way, and then straight out.
            const float beside = 4.5f;
            var others = Rooms.Where((_, r) => r != room).ToList();
            foreach (var way in new[] { Vector2.UnitY, -Vector2.UnitY, -Vector2.UnitX, Vector2.UnitX })
            {
                var axis = new Vector2(MathF.Abs(way.Y), MathF.Abs(way.X));
                Vector2 from = shape.Centre + shape.Half * way, turn = from + way * beside;
                foreach (float line in Rooms.SelectMany(r => new[] { -1, 1 }.Select(side => Vector2.Dot(r.Centre, axis) + side * (Vector2.Dot(r.Half, axis) + beside))))
                {
                    Vector2 corner = turn + axis * (line - Vector2.Dot(turn, axis)), to = corner;
                    for (int n = 0; n < 400 && _plan!.InHull(to + way); n++)
                        to += way * 3;
                    float cost = beside + Vector2.Distance(turn, corner) + Vector2.Distance(corner, to) + placed.Sum(o => 4 * MathF.Max(0, 34 - Vector2.Distance(o, to)));
                    if (cost < least && !others.Any(r => r.Meets(from, turn) || r.Meets(turn, corner) || r.Meets(corner, to + way * 14)))
                        (least, best) = (cost, new PassageShape(to, p.RoomA < 0 ? -way : way, from, to) { Round = new[] { from, turn, corner, to } });
                }
            }
        }
        placed.Add(best.At);
        return best;
    }

    Vector2 _floorCorner, _floorMin;
    float _floorScale = 1;

    /// <summary>
    /// A place of the colony layout, east and north in metres, where the rooms' centres put it in this picture (Y down). Rooms are drawn at
    /// their own sizes about those centres, so a road or bridge of the layout lands between them as it does in the Layout tab only roughly.
    /// </summary>
    public Vector2 FromMetres(double xM, double yM) => _floorCorner + (new Vector2((float)xM, -(float)yM) - _floorMin) * _floorScale;

    /// <summary>A curved line of the saved layout (a road's or a river's middle, colony frame) in this picture, with its half width there, at least 1.5 to show.</summary>
    public (Vector2[] Line, float Half) LineFromMetres(IEnumerable<ColonyPointView> points, double halfWidthM)
        => (points.Select(p => FromMetres(p.X, p.Y)).ToArray(), MathF.Max(1.5f, (float)halfWidthM * _floorScale));

    /// <summary>Whether a point of the picture is within <paramref name="half"/> of a polyline.</summary>
    public static bool Near(Vector2 p, Vector2[] line, float half)
    {
        for (int i = 1; i < line.Length; i++)
        {
            Vector2 a = line[i - 1], ab = line[i] - a;
            float t = ab.LengthSquared() < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
            if (Vector2.DistanceSquared(p, a + ab * t) <= half * half)
                return true;
        }
        return line.Length == 1 && Vector2.DistanceSquared(p, line[0]) <= half * half;
    }

    RoomShape[] Floors()
    {
        var (view, origin, size) = (_view, _origin, _size);
        var middles = view.Rooms.Select(r => new Vector2((float)r.XM, -(float)r.YM)).ToArray();
        var sides = view.Rooms.Select(r => MathF.Sqrt((float)r.VolumeM3 / RoomHeightM)).ToArray();
        // The largest is a dome when it is so high that others stand under its roof.
        int largest = Enumerable.Range(0, sides.Length).MaxBy(i => sides[i]);
        float dome = MathF.Cbrt((float)view.Rooms[largest].VolumeM3 * 3 / (2 * MathF.PI));
        bool round = middles.Where((m, i) => i != largest && Vector2.Distance(m, middles[largest]) < dome).Any();
        // Drawn wider than it is, for the people between the other rooms.
        dome *= 1.35f;
        Vector2 Half(int i, float least) => round && i == largest ? new(dome) : new(MathF.Max(sides[i], least) / 2);
        (Vector2 Min, Vector2 Max) Bounds(float least) => (middles.Select((m, i) => m - Half(i, least)).Aggregate(Vector2.Min), middles.Select((m, i) => m + Half(i, least)).Aggregate(Vector2.Max));
        var (min, max) = Bounds(0);
        float least = 0.17f * MathF.Max(max.X - min.X, max.Y - min.Y);
        // Rooms side by side keep their walls apart.
        for (int a = 0; a < middles.Length; a++)
            for (int b = a + 1; b < middles.Length; b++)
                if (!(round && (a == largest || b == largest)))
                    least = MathF.Min(least, 0.92f * MathF.Max(MathF.Abs(middles[a].X - middles[b].X), MathF.Abs(middles[a].Y - middles[b].Y)));
        (min, max) = Bounds(least);
        float scale = MathF.Max(0.1f, MathF.Min((size.X - OutsideMargin - Margin) / (max.X - min.X), (size.Y - 2 * Margin) / (max.Y - min.Y)));
        var corner = origin + new Vector2(OutsideMargin + (size.X - OutsideMargin - Margin - (max.X - min.X) * scale) / 2, (size.Y - (max.Y - min.Y) * scale) / 2);
        (_floorCorner, _floorMin, _floorScale) = (corner, min, scale);
        return middles.Select((m, i) => new RoomShape(corner + (m - min) * scale, Half(i, least) * scale, round && i == largest)).ToArray();
    }

    /// <summary>
    /// Where each group of a frame stands: in its room beside the others, the attackers on the side of the way in and the defenders away from
    /// it. More than fit in lie over one another.
    /// </summary>
    public Vector2[] Places(InteriorFrame frame)
    {
        var places = new Vector2[frame.Groups.Count];
        var entry = _view.Passages.Where(p => p.RoomA < 0 || p.RoomB < 0).OrderByDescending(p => p.IsDoor).Select(p => Passages[p.Id].At).First();
        foreach (var room in frame.Groups.Select((g, i) => (g, i)).GroupBy(g => g.g.Room))
        {
            var cells = Cells(room.Key).OrderBy(c => Vector2.Distance(c, entry)).ToList();
            if (cells.Count == 0)
                cells.Add(room.Key < 0 ? entry : Rooms[room.Key].Centre);
            int attackers = room.Count(g => _view.Groups[g.i].Side == 0), all = room.Count(), first = 0, last = 0;
            if (_plan != null && cells.Count == 1 && room.Key >= 0 && attackers > 0 && attackers < all)
            {
                // Room for one, and both sides are there: at its two ends, so that both show.
                var shape = Rooms[room.Key];
                var aside = shape.Plan(new Vector2(shape.Half.X - Token.X / 2 - 1, 0)) - shape.Centre;
                cells = new[] { cells[0] - aside, cells[0] + aside }.OrderBy(c => Vector2.Distance(c, entry)).ToList();
            }
            // A full room is shared out, so that neither side hides the other.
            int theirs = all <= cells.Count ? attackers : attackers == 0 ? 0 : attackers == all ? cells.Count : Math.Clamp((int)Math.Round((double)cells.Count * attackers / all), Math.Min(1, cells.Count - 1), Math.Max(1, cells.Count - 1));
            foreach (var (_, i) in room)
            {
                bool attacker = _view.Groups[i].Side == 0;
                int n = attacker ? first++ : last++, share = Math.Max(1, attacker ? theirs : cells.Count - theirs);
                var cell = cells[attacker ? n % share : cells.Count - 1 - n % share];
                // The pile stays in its room, which in a ship can be small.
                int deep = ((attacker ? attackers : all - attackers) - 1) / share;
                if (_plan == null || room.Key < 0 || deep == 0)
                {
                    places[i] = cell + n / share * new Vector2(6, 5);
                    continue;
                }
                // In the room's own frame, which a facility of the saved layout turns.
                var own = Rooms[room.Key];
                var step = Vector2.Clamp((own.Half - new Vector2(4) - own.Local(cell)) / deep, Vector2.Zero, new Vector2(6, 5));
                places[i] = own.Plan(own.Local(cell) + n / share * step);
            }
        }
        return places;
    }

    /// <summary>Where a group is on its way between two places, a share of it done: through the door that joins its rooms, if one does.</summary>
    public Vector2 Between(Vector2 a, int roomA, Vector2 b, int roomB, float share)
    {
        if (roomA == roomB || _view.Passages.Where(p => (p.RoomA, p.RoomB) == (roomA, roomB) || (p.RoomA, p.RoomB) == (roomB, roomA)).Select(p => (Vector2?)Passages[p.Id].At)
                .OrderBy(p => Vector2.Distance(a, p!.Value) + Vector2.Distance(p.Value, b)).FirstOrDefault() is not { } door)
            return Vector2.Lerp(a, b, share);
        float half = Vector2.Distance(a, door), way = share * (half + Vector2.Distance(door, b));
        return way <= half ? Vector2.Lerp(a, door, way / MathF.Max(1e-3f, half)) : Vector2.Lerp(door, b, (way - half) / MathF.Max(1e-3f, Vector2.Distance(door, b)));
    }

    IEnumerable<Vector2> Cells(int room)
    {
        var step = Token + new Vector2(5, 5);
        // A room's cells are laid out in its own frame, which a facility of the saved layout turns.
        var (min, max) = room < 0 ? (_origin + new Vector2(6, 34), _origin + _size - new Vector2(6)) : (-Rooms[room].Half + new Vector2(3), Rooms[room].Half - new Vector2(3));
        if (room >= 0 && !Rooms[room].Round)
            min.Y += WrapsNames ? WrappedLabelPx : LabelPx;
        int columns = Math.Max(1, (int)((max.X - min.X) / step.X)), rows = Math.Max(1, (int)((max.Y - min.Y) / step.Y));
        var from = (min + max) / 2 - new Vector2(columns - 1, rows - 1) * step / 2;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                var c = from + new Vector2(column, row) * step;
                if (room >= 0)
                    c = Rooms[room].Plan(c);
                var corners = new[] { c - Token / 2, c + Token / 2, c + new Vector2(Token.X, -Token.Y) / 2, c + new Vector2(-Token.X, Token.Y) / 2 };
                bool inside = room < 0 ? Rooms.All(r => corners.All(p => !r.Contains(p, 12))) && (Hull.Length == 0 || corners.All(p => !_plan!.InHull(p)))
                    : !Rooms[room].Round || corners.All(p => Rooms[room].Contains(p, -4)) && c.Y > Rooms[room].Centre.Y - Rooms[room].Half.Y + LabelPx + 14
                        && Rooms.Where((_, i) => i != room).All(r => corners.All(p => !r.Contains(p, 8)));
                if (inside)
                    yield return c;
            }
    }
}

/// <summary>The playhead of an assault's playback. Beat n goes from <see cref="GroundInteriorView.Frames"/> n to n + 1.</summary>
internal sealed class InteriorPlayer
{
    public GroundInteriorView View { get; private set; }
    public double At { get; private set; }
    public bool Playing { get; private set; }
    public double BeatsPerSecond { get; set; } = 1;
    /// <summary>Stays with a fight that goes on: new beats are played as they are fought.</summary>
    public bool Follows { get; private set; }

    public InteriorPlayer(GroundInteriorView view)
    {
        View = view;
        // One that goes on is shown as it is now, one that is over from its beginning.
        (At, Follows) = view.Over ? (0, false) : (view.Beats, true);
    }

    public int Beat => Math.Clamp((int)At, 0, Math.Max(0, View.Beats - 1));
    public bool AtEnd => At >= View.Beats;
    public InteriorFrame Before => View.Frames[Beat];
    public InteriorFrame After => View.Frames[Math.Min(Beat + 1, View.Beats)];
    /// <summary>How far it is from <see cref="Before"/> to <see cref="After"/>, 0 to 1.</summary>
    public float Share => (float)Math.Clamp(At - Beat, 0, 1);

    public string TimeText(double beats)
    {
        var time = TimeSpan.FromSeconds(Math.Floor(beats * View.BeatSeconds + 1e-6));
        return $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    /// <summary>The same fight, some beats later.</summary>
    public void Update(GroundInteriorView view)
    {
        View = view;
        if (Follows && !AtEnd)
            Playing = true;
    }

    public void Play()
    {
        if (AtEnd && View.Over)
            At = 0;
        Follows = !View.Over;
        Playing = !AtEnd;
    }

    public void Pause() => (Playing, Follows) = (false, false);

    public void Seek(double at)
    {
        At = Math.Clamp(at, 0, View.Beats);
        Playing = false;
        Follows = !View.Over && AtEnd;
    }

    public void Step(int direction) => Seek(direction > 0 ? Math.Floor(At + 1e-6) + 1 : Math.Ceiling(At - 1e-6) - 1);

    public void Advance(double seconds)
    {
        if (!Playing)
            return;
        At = Math.Min(View.Beats, At + seconds * BeatsPerSecond);
        Playing = !AtEnd;
    }
}
