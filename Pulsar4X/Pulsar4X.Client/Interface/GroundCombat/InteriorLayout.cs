using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>A room as it is drawn: a box, or a circle for a dome that other rooms stand in.</summary>
internal readonly record struct RoomShape(Vector2 Centre, Vector2 Half, bool Round)
{
    public bool Contains(Vector2 p, float margin = 0) => Round ? Vector2.Distance(p, Centre) <= Half.X + margin
        : MathF.Abs(p.X - Centre.X) <= Half.X + margin && MathF.Abs(p.Y - Centre.Y) <= Half.Y + margin;

    /// <summary>The point of its edge in a direction from its middle.</summary>
    public Vector2 Edge(Vector2 way)
    {
        if (way.LengthSquared() < 1e-6f)
            way = -Vector2.UnitX;
        way = Vector2.Normalize(way);
        return Centre + way * (Round ? Half.X : MathF.Min(Half.X / MathF.Max(1e-4f, MathF.Abs(way.X)), Half.Y / MathF.Max(1e-4f, MathF.Abs(way.Y))));
    }

    public float DistanceTo(Vector2 p) => Round ? MathF.Max(0, Vector2.Distance(p, Centre) - Half.X)
        : Vector2.Max(Vector2.Zero, Vector2.Abs(p - Centre) - Half).Length();
}

/// <summary>A door or wall as it is drawn.</summary>
/// <param name="Way">From its first room to its second, of length one.</param>
/// <param name="From">The two ends of what joins its rooms where they do not touch.</param>
internal readonly record struct PassageShape(Vector2 At, Vector2 Way, Vector2 From, Vector2 To);

/// <summary>
/// Where the rooms, doors and groups of a building or ship go in a picture. The rooms of a building stand as in its plan, north up, and are
/// as large as their floors, but none so small that nobody fits into it. Those of a ship stand in their order (<see cref="Decks"/>).
/// </summary>
internal sealed class InteriorLayout
{
    public static readonly Vector2 Token = new(36, 20);
    const float RoomHeightM = 3, OutsideMargin = 120, Margin = 34, LabelPx = 34, DeckGapPx = 18;
    /// <summary>The least that a room of a ship should be: a name, and a group under it.</summary>
    static readonly Vector2 DeckPx = new(92, 72);

    public RoomShape[] Rooms { get; }
    public PassageShape[] Passages { get; }
    readonly GroundInteriorView _view;
    readonly Vector2 _origin, _size;

    public InteriorLayout(GroundInteriorView view, Vector2 origin, Vector2 size)
    {
        (_view, _origin, _size) = (view, origin, size);
        Rooms = view.IsShip ? Decks() : Floors();

        var passages = new PassageShape[view.Passages.Count];
        foreach (var p in view.Passages.Where(p => p.RoomA >= 0 && p.RoomB >= 0))
        {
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
            int room = Math.Max(p.RoomA, p.RoomB);
            var out_ = Enumerable.Range(0, 24).Select(i => new Vector2(MathF.Cos(i * MathF.PI / 12), MathF.Sin(i * MathF.PI / 12))).MaxBy(way =>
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

    /// <summary>
    /// The rooms of a ship, its bow to the right. Its components lie too close to one another to be drawn to scale with people in them, so
    /// they stand in columns from the stern to the bow, in each from port to starboard, as large as the picture has room for. None overlap.
    /// </summary>
    RoomShape[] Decks()
    {
        var space = _size - new Vector2(OutsideMargin + Margin, 2 * Margin);
        int count = _view.Rooms.Count, rows = Math.Max(1, (int)(space.Y / DeckPx.Y));
        int columns = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(count * space.X * DeckPx.Y / (space.Y * DeckPx.X))), (count + rows - 1) / rows, count);
        var fromStern = _view.Rooms.OrderBy(r => r.XM).ThenBy(r => r.Id).ToList();
        double largest = fromStern.Max(r => r.VolumeM3);
        var decks = Enumerable.Range(0, columns).Select(c => fromStern.Skip(count * c / columns).Take(count * (c + 1) / columns - count * c / columns).OrderByDescending(r => r.YM).ThenBy(r => r.Id).ToList()).ToList();

        RoomShape[] Shapes()
        {
            var shapes = new RoomShape[count];
            for (int c = 0; c < columns; c++)
            {
                var cell = new Vector2(space.X / columns, space.Y / decks[c].Count);
                for (int i = 0; i < decks[c].Count; i++)
                {
                    // Smaller rooms a little smaller, but with room for a name and a group.
                    float share = 0.75f + 0.25f * MathF.Sqrt((float)(decks[c][i].VolumeM3 / largest));
                    var half = Vector2.Min(Vector2.Max(cell * share, DeckPx), new Vector2(230, 170)) / 2;
                    half = Vector2.Min(half, cell / 2 - new Vector2(DeckGapPx / 2));
                    shapes[decks[c][i].Id] = new RoomShape(_origin + new Vector2(OutsideMargin, Margin) + cell * new Vector2(c + 0.5f, i + 0.5f), half, false);
                }
            }
            return shapes;
        }

        // Rooms of a column change places while that keeps more of the doors, and then of the walls, from being drawn across other rooms.
        var best = Shapes();
        int crossed = Crossed(best);
        for (bool better = true; better && crossed > 0;)
        {
            better = false;
            foreach (var deck in decks)
                for (int a = 0; a < deck.Count; a++)
                    for (int b = a + 1; b < deck.Count; b++)
                    {
                        (deck[a], deck[b]) = (deck[b], deck[a]);
                        var other = Shapes();
                        if (Crossed(other) is var now && now < crossed)
                            (best, crossed, better) = (other, now, true);
                        else
                            (deck[a], deck[b]) = (deck[b], deck[a]);
                    }
        }
        return best;
    }

    public bool IsOf(GroundInteriorView view, Vector2 origin, Vector2 size) => (view, origin, size) == (_view, _origin, _size);

    /// <summary>How many rooms the ways between others lead across; a door counts as many walls.</summary>
    int Crossed(RoomShape[] shapes)
    {
        int crossed = 0;
        foreach (var p in _view.Passages.Where(p => p.RoomA >= 0 && p.RoomB >= 0))
        {
            Vector2 from = shapes[p.RoomA].Centre, to = shapes[p.RoomB].Centre;
            for (int r = 0; r < shapes.Length; r++)
                if (r != p.RoomA && r != p.RoomB && Enumerable.Range(1, 15).Any(i => shapes[r].Contains(Vector2.Lerp(from, to, i / 16f))))
                    crossed += p.IsDoor ? 10 : 1;
        }
        return crossed;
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
            // A full room is shared out, so that neither side hides the other.
            int theirs = all <= cells.Count ? attackers : attackers == 0 ? 0 : attackers == all ? cells.Count : Math.Clamp((int)Math.Round((double)cells.Count * attackers / all), Math.Min(1, cells.Count - 1), Math.Max(1, cells.Count - 1));
            foreach (var (_, i) in room)
            {
                bool attacker = _view.Groups[i].Side == 0;
                int n = attacker ? first++ : last++, share = Math.Max(1, attacker ? theirs : cells.Count - theirs);
                places[i] = cells[attacker ? n % share : cells.Count - 1 - n % share] + new Vector2(n / share * 6, n / share * 5);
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
        var (min, max) = room < 0 ? (_origin + new Vector2(6, 34), _origin + _size - new Vector2(6)) : (Rooms[room].Centre - Rooms[room].Half + new Vector2(3), Rooms[room].Centre + Rooms[room].Half - new Vector2(3));
        if (room >= 0 && !Rooms[room].Round)
            min.Y += LabelPx;
        int columns = Math.Max(1, (int)((max.X - min.X) / step.X)), rows = Math.Max(1, (int)((max.Y - min.Y) / step.Y));
        var from = (min + max) / 2 - new Vector2(columns - 1, rows - 1) * step / 2;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
            {
                var c = from + new Vector2(column, row) * step;
                var corners = new[] { c - Token / 2, c + Token / 2, c + new Vector2(Token.X, -Token.Y) / 2, c + new Vector2(-Token.X, Token.Y) / 2 };
                bool inside = room < 0 ? Rooms.All(r => corners.All(p => !r.Contains(p, 12)))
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
