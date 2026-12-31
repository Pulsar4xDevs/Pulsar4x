using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// A fight inside a ship or a colony in 3D, at the moment that an <see cref="InteriorPlayer"/> shows: rooms with the roof off, their doors and walls, the hull
/// or the streets round them, soldiers, fire, blasts, smoke and air that rushes out. Everything is where the plan from above
/// (<see cref="InteriorLayout"/>) has it. X is to the right of that plan and Y up it, in its pixels, of which a soldier is 12 tall. It only
/// reads, and needs no window.
/// </summary>
internal sealed partial class InteriorScene3D : GroundPainter3D
{
    /// <summary>A group in the picture.</summary>
    /// <param name="Foot">The middle of it on the floor, and <paramref name="Top"/> over its heads.</param>
    internal sealed record Placed(int Index, Vector3 Foot, Vector3 Top, bool Moves)
    {
        internal List<Figure> Figures { get; } = new();
    }

    /// <summary>Soldiers drawn for a group at most; up to that each is one person.</summary>
    internal const int MostFigures = 10;
    /// <summary>From this suppression on they lie down, as in <c>GroundCombatRules.Clash.PinnedAt</c>.</summary>
    const double PinnedAt = 70;
    /// <summary>What happens when in a beat, as shares of it: charges that were set go off, then groups move, and then they shoot. That is the order in which it is fought.</summary>
    const float BlastsEnd = 0.45f, WalkFrom = 0.08f, WalkTo = 0.48f, ShotsFrom = 0.44f;
    /// <summary>From here on in a beat a group is as the beat leaves it.</summary>
    internal const float FallsAt = 0.75f;

    GroundInteriorView _view;
    InteriorLayout _layout;
    readonly Dictionary<InteriorFrame, Vector3[]> _places = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<int, Placed> _placed = new();
    object? _painted;
    InteriorFrame _before = null!, _after = null!;
    float _share;

    /// <summary>The groups in the last picture, by their place in the fight.</summary>
    public IReadOnlyDictionary<int, Placed> Groups => _placed;

    /// <summary>The plan is made for this many pixels: wide enough for the rooms that there are.</summary>
    static Vector2 PlanSize(GroundInteriorView view) => new Vector2(1000, 620) * MathF.Max(1, MathF.Sqrt(view.Rooms.Count / 18f));

    static InteriorLayout LayoutOf(GroundInteriorView view) => new(view, default, PlanSize(view));

    /// <summary>Level ground, a cell to 20 pixels of the plan.</summary>
    static GroundRelief Level(Vector2 size)
    {
        const int columns = 50, rows = 31, cells = columns * rows;
        return new GroundRelief(new GroundMapView(columns, rows, size.X / columns, new float[cells], new float[cells], new Pulsar4X.Api.Surfaces.SurfaceKind[cells], new float[cells], new int[cells], new int[cells]));
    }

    public InteriorScene3D(GroundInteriorView view) : base(Level(PlanSize(view)), new GroundRaster3D { SkyColours = SkyOf(view) })
    {
        _view = view;
        _layout = LayoutOf(view);
        _size = 3.2f;
        Build();
        Reset();
    }

    /// <summary>Whether a view is of the same rooms, so that only what happens in them is new.</summary>
    public bool IsOf(GroundInteriorView view) => ReferenceEquals(view, _view) || view.ColonyId == _view.ColonyId && view.Started == _view.Started && view.IsShip == _view.IsShip
        && view.Rooms.SequenceEqual(_view.Rooms) && view.Passages.SequenceEqual(_view.Passages) && view.Groups.Count == _view.Groups.Count;

    /// <summary>The same fight, some beats later. The camera stays.</summary>
    public void Update(GroundInteriorView view)
    {
        if (ReferenceEquals(view, _view))
            return;
        _view = view;
        _layout = LayoutOf(view);
        _places.Clear();
        FindLasers();
        Obstacles();
    }

    /// <summary>The groups that have fired a laser so far: they are drawn with it.</summary>
    void FindLasers()
    {
        foreach (var shot in _view.Shots.Where(s => s.BeamShare != null))
            _lasers.Add(shot.Group);
    }

    // ----- views -----

    /// <summary>All of it, from the south and so steep that one sees into every room.</summary>
    public void Reset() => Camera.Frame(_framed.Min, _framed.Max, _view.IsShip ? -96 : -103, 47);
    public void Overview() => Camera.Frame(_framed.Min, _framed.Max, -90, 78);
    public void Closer(Vector2 at) => Camera.Look(at, -108, 33, 230);

    /// <summary>Where the fighting of the beat under the playhead is, or else the first objective.</summary>
    public Vector2 Action(InteriorPlayer player)
    {
        int beat = ShownBeat(player);
        if (_view.Shots.Where(s => s.Beat == beat).OrderByDescending(s => s.Hits).FirstOrDefault() is { } shot && _placed.TryGetValue(shot.Target, out var target))
            return new Vector2(target.Foot.X, target.Foot.Y);
        if (_view.Charges.FirstOrDefault(c => c.Beat == beat) is { } charge)
            return Flat(BlastAt(charge));
        return Flat(_sites[(_view.Rooms.FirstOrDefault(r => r.Objective) ?? _view.Rooms[0]).Id].Middle);
    }

    static Vector2 Flat(Vector3 p) => new(p.X, p.Y);

    /// <summary>The beat whose fire is shown: while the playhead rests between two beats that of the one before, whose end the picture shows.</summary>
    static int ShownBeat(InteriorPlayer player) => Rests(player) ? (int)Math.Round(player.At) - 1 : player.Beat;

    static bool Rests(InteriorPlayer player) => !player.Playing && Math.Abs(player.At - Math.Round(player.At)) < 1e-6;

    // ----- painting -----

    /// <summary>Paints the moment under the playhead.</summary>
    /// <param name="now">The place as it is now, without a fight, instead.</param>
    /// <param name="seconds">A clock for what always moves, and for the fire that is shown over and over while the playhead rests.</param>
    /// <param name="picked">The group picked, or -1.</param>
    public void Paint(int width, int height, InteriorPlayer player, InteriorFrame? now, double seconds, int picked)
    {
        if (Camera.Size != new Vector2(width, height))
            Camera.Resize(new Vector2(width, height));
        var camera = (width, height, Camera.Eye, Camera.Target);
        _raster.Begin(Camera, width, height, !camera.Equals(_painted), Still);
        _painted = camera;

        (_before, _after, _share) = now != null ? (now, now, 1) : (player.Before, player.After, player.Share);
        float clock = (float)(seconds % 1000);
        bool rests = now != null || Rests(player);
        Stars();
        foreach (var site in _sites)
            Room(site, clock);
        foreach (var p in _view.Passages)
            Passage(p, clock);
        _placed.Clear();
        if (now == null)
        {
            int beat = ShownBeat(player);
            Place(beat, clock, player.Playing);
            Fallen(player);
            foreach (var group in _placed.Values)
                Group(group, group.Index == picked);
            Charges(player);
            float shots = rests ? (float)(seconds * 0.4 % 1) : (_share - ShotsFrom) / (1 - ShotsFrom);
            // When all is over nobody shoots any more.
            if (shots >= 0 && !(player.AtEnd && _view.Over))
                Fire(beat, shots);
        }
        _raster.Paint();
    }

    double Now(Func<InteriorRoomFrame, double> of, int room) => of(_before.Rooms[room]) + (of(_after.Rooms[room]) - of(_before.Rooms[room])) * _share;

    /// <summary>What a door or wall is like: charges set in the beat before go off as a beat begins.</summary>
    InteriorPassageFrame StateOf(int passage) => (_share > 0.06f ? _after : _before).Passages[passage];

    // ----- rooms -----

    static Vector3 AirTint(InteriorRoomFrame f)
    {
        var good = Rgb(GroundSiegeWindow.AirColour(InteriorAir.Good));
        // Fuller and thinner air within one kind too, or a slow leak would not show.
        return f.Air == InteriorAir.Good ? Vector3.Lerp(Rgb(GroundSiegeWindow.AirColour(InteriorAir.Vacuum)), good, Math.Clamp((float)f.PressureKPa / 100, 0.3f, 1)) : Rgb(GroundSiegeWindow.AirColour(f.Air));
    }

    void Room(Site site, float clock)
    {
        InteriorRoomFrame before = _before.Rooms[site.Room], after = _after.Rooms[site.Room];
        float smoke = (float)Now(f => f.Smoke, site.Room) / 100, fire = (float)Now(f => f.Fire, site.Room) / 100, damage = (float)Now(f => f.Damage, site.Room) / 100;
        var floor = Vector3.Lerp(Vector3.Lerp(AirTint(before), AirTint(after), _share) * 1.7f, new Vector3(0.40f, 0.42f, 0.45f), 0.38f);
        floor = Vector3.Lerp(floor, new Vector3(0.10f, 0.08f, 0.07f), 0.7f * Math.Clamp(damage, 0, 1));
        var holder = Rgb(GroundSymbols.Side(_share < 0.7f ? before.HeldBy : after.HeldBy, _view.YourSide));
        if (site.Round)
            for (int i = 0; i < RoundSides; i++)
            {
                Put(site.Middle, site.Rim(i), site.Rim(i + 1), floor);
                Quad(site.Rim(i, -3) + Lift(0.2f), site.Rim(i) + Lift(0.2f), site.Rim(i + 1) + Lift(0.2f), site.Rim(i + 1, -3) + Lift(0.2f), holder * 0.8f);
            }
        else if (site.Turned)
        {
            // A turned room: its floor between its corners, and whose it is round the floor's edge.
            var c = site.Corners.Select(p => new Vector3(p, site.Z)).ToArray();
            var middle = (c[0] + c[1] + c[2] + c[3]) / 4;
            Quad(c[0], c[1], c[2], c[3], floor);
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = c[i], b = c[(i + 1) % 4];
                float inA = MathF.Min(1, 1.8f / MathF.Max(1e-3f, Vector3.Distance(a, middle))), inB = MathF.Min(1, 1.8f / MathF.Max(1e-3f, Vector3.Distance(b, middle)));
                Quad(a + Lift(0.3f), b + Lift(0.3f), Vector3.Lerp(b, middle, inB) + Lift(0.3f), Vector3.Lerp(a, middle, inA) + Lift(0.3f), holder * 0.8f);
            }
        }
        else
        {
            Level(site.X0, site.Y0, site.X1, site.Y1, site.Z, floor);
            for (float x = site.X0 + 12; x < site.X1 - 2; x += 12)
                Level(x - 0.35f, site.Y0, x + 0.35f, site.Y1, site.Z + 0.15f, floor * 0.8f);
            for (float y = site.Y0 + 12; y < site.Y1 - 2; y += 12)
                Level(site.X0, y - 0.35f, site.X1, y + 0.35f, site.Z + 0.15f, floor * 0.8f);
            // Whose it is runs round the floor.
            float z = site.Z + 0.3f, wide = 1.8f;
            Level(site.X0, site.Y0, site.X1, site.Y0 + wide, z, holder * 0.8f);
            Level(site.X0, site.Y1 - wide, site.X1, site.Y1, z, holder * 0.8f);
            Level(site.X0, site.Y0, site.X0 + wide, site.Y1, z, holder * 0.8f);
            Level(site.X1 - wide, site.Y0, site.X1, site.Y1, z, holder * 0.8f);
        }
        Walls(site);
        if (_view.Rooms[site.Room].Objective)
            Flag(site.FlagFoot, holder);
        for (int i = 0; i < (int)MathF.Ceiling(4 * damage); i++)
            Disc(site.Somewhere(i, 60), 5 + 4 * GroundRelief.Chance(site.Room, i), new Vector4(0.03f, 0.02f, 0.02f, 0.6f), 9);

        if (fire > 0)
            for (int i = 0; i < 3 + (int)(fire * 7); i++)
            {
                var foot = site.Somewhere(i, 70);
                float leaps = 0.75f + 0.25f * MathF.Sin(clock * 11 + i * 2.1f);
                _raster.Glow(foot + Lift(2), (4 + 3 * fire) * leaps, 3, new Vector4(1, 0.72f, 0.25f, 0.95f));
                _raster.Glow(foot + Lift(5), (8 + 6 * fire) * leaps, 4, new Vector4(1, 0.36f, 0.08f, 0.8f));
                for (int puff = 0; puff < 3; puff++)
                {
                    float rise = (clock * 0.22f + puff / 3f + GroundRelief.Chance(i, site.Room)) % 1;
                    _raster.Cloud(foot + new Vector3(5 * rise, 3 * rise, 6 + 34 * rise), 3 + 8 * rise, new Vector4(0.13f, 0.12f, 0.12f, 0.55f * MathF.Min(1, rise * 6) * (1 - rise)), GroundRelief.Chance(puff, i));
                }
            }
        if (smoke > 0.01f)
        {
            int clouds = Math.Clamp((int)((site.X1 - site.X0) * (site.Y1 - site.Y0) / 420), 3, 26);
            for (int i = 0; i < clouds; i++)
            {
                float swing = clock * 0.25f + 20 * GroundRelief.Chance(i, site.Room);
                _raster.Cloud(site.Somewhere(i, 80) + new Vector3(2 * MathF.Sin(swing), 2 * MathF.Cos(swing), 5 + 7 * GroundRelief.Chance(i, 81)), 11 + 5 * GroundRelief.Chance(i, 82),
                    new Vector4(0.72f, 0.73f, 0.75f, 0.06f + 0.42f * MathF.Min(1, smoke)), GroundRelief.Chance(i, 83));
            }
        }
    }

    /// <summary>
    /// The walls of a room as one sees into it: low all round, and high only where one looks at them from inside, so that those on the near side never
    /// hide what is in it. With a way through where there is a door, or a hole.
    /// </summary>
    void Walls(Site site)
    {
        var colour = site.Wall;
        void Stretch(Vector2 a, Vector2 b, float high)
        {
            if (Vector2.Distance(a, b) < 0.2f)
                return;
            Bar(a, b, 0.9f, site.Z, site.Z, LowWall, colour);
            Quad(new Vector3(a, site.Z + LowWall), new Vector3(b, site.Z + LowWall), new Vector3(b, site.Z + high), new Vector3(a, site.Z + high), colour * 0.92f);
        }
        bool Gap(Way way) => way.IsDoor || StateOf(way.Passage).State == InteriorDoor.Breached;
        var gaps = site.Ways.Where(Gap).ToList();
        if (site.Round)
        {
            for (int i = 0; i < RoundSides; i++)
            {
                Vector2 a = Flat(site.Rim(i)), b = Flat(site.Rim(i + 1));
                if (!gaps.Any(g => Vector2.Distance(g.At, (a + b) / 2) < 7))
                    Stretch(a, b, 20);
            }
            return;
        }
        var corners = site.Corners;
        for (int side = 0; side < 4; side++)
        {
            Vector2 from = corners[side], to = corners[(side + 1) % 4], along = Vector2.Normalize(to - from);
            float length = Vector2.Distance(from, to), at = 0;
            foreach (var gap in gaps.Select(g => (T: Vector2.Dot(g.At - from, along), Off: MathF.Abs(Vector2.Dot(g.At - from, new Vector2(-along.Y, along.X))), g.Half))
                         .Where(g => g.Off < 1.5f && g.T > -1 && g.T < length + 1).OrderBy(g => g.T))
            {
                if (gap.T - gap.Half > at)
                    Stretch(from + along * at, from + along * (gap.T - gap.Half), HighWall);
                at = MathF.Max(at, gap.T + gap.Half);
            }
            if (at < length)
                Stretch(from + along * at, to, HighWall);
        }
    }

    // ----- doors and holes -----

    static Vector3 ColourOf(InteriorDoor state) => state switch
    {
        InteriorDoor.Open => new(0.30f, 0.80f, 0.45f),
        InteriorDoor.Closed => new(0.80f, 0.83f, 0.88f),
        InteriorDoor.Locked => new(0.95f, 0.68f, 0.20f),
        _ => new(0.90f, 0.25f, 0.20f),
    };

    void Passage(InteriorPassageView p, float clock)
    {
        var state = StateOf(p.Id);
        var shape = _layout.Passages[p.Id];
        bool breached = state.State == InteriorDoor.Breached, narrow = shape.Round != null;
        var path = _ways[p.Id];
        float half = narrow ? 3.2f : p.IsDoor ? DoorHalf : HoleHalf;
        // A wall that is whole is only a wall.
        if (p.IsDoor || breached)
        {
            for (int i = 1; i < path.Count; i++)
                if (Vector3.Distance(path[i - 1], path[i]) > 1)
                {
                    Vector2 a = Flat(path[i - 1]), b = Flat(path[i]), across = Vector2.Normalize(new Vector2(a.Y - b.Y, b.X - a.X));
                    float up = 0.45f;
                    Quad(new Vector3(a - across * half, path[i - 1].Z + up), new Vector3(a - across * half, path[i - 1].Z + up) + (path[i] - path[i - 1]), new Vector3(b + across * half, path[i].Z + up), new Vector3(a + across * half, path[i - 1].Z + up), _view.IsShip ? new(0.42f, 0.45f, 0.50f) : new(0.52f, 0.52f, 0.52f), up: true);
                    foreach (int side in new[] { -1, 1 })
                        Bar(a + across * (half + 0.5f) * side, b + across * (half + 0.5f) * side, 0.5f, path[i - 1].Z, path[i].Z, narrow ? 1.2f : 2.4f, new(0.34f, 0.37f, 0.42f));
                }
        }
        var way = Vector2.Normalize(new Vector2(shape.Way.X, -shape.Way.Y));
        var abreast = new Vector2(-way.Y, way.X);
        var at = _doors[p.Id];
        Vector2 left = Flat(at) - abreast * half, right = Flat(at) + abreast * half;
        if (breached)
        {
            // Jagged ends, and what was there on the floor.
            foreach (var (end, inward) in new[] { (left, abreast), (right, -abreast) })
                for (int i = 0; i < 3; i++)
                    Bar(end + inward * i * 1.1f, end + inward * (i + 1) * 1.1f, 0.8f, at.Z, at.Z, 10 - 3.1f * i, new Vector3(0.22f, 0.16f, 0.14f));
            for (int i = 0; i < 6; i++)
            {
                var bit = Flat(at) + abreast * half * (1.6f * GroundRelief.Chance(p.Id, i) - 0.8f) + way * 14 * (GroundRelief.Chance(p.Id, i + 10) - 0.5f);
                float big = 0.7f + 1.1f * GroundRelief.Chance(p.Id, i + 20);
                Box(bit.X - big, bit.Y - big, at.Z, bit.X + big, bit.Y + big, at.Z + 1.3f * big, new(0.30f, 0.26f, 0.24f));
            }
            Disc(at, 10, new Vector4(0.02f, 0.02f, 0.02f, 0.5f), 12);
            _raster.Line(new Vector3(left, at.Z + 10), new Vector3(left, at.Z), new Vector4(ColourOf(state.State), 0.9f), new Vector4(ColourOf(state.State), 0.4f), 2);
            _raster.Line(new Vector3(right, at.Z + 10), new Vector3(right, at.Z), new Vector4(ColourOf(state.State), 0.9f), new Vector4(ColourOf(state.State), 0.4f), 2);
        }
        else if (p.IsDoor)
        {
            var paint = ColourOf(state.State);
            foreach (var end in new[] { left, right })
                Bar(end - abreast * 0.7f, end + abreast * 0.7f, 1.1f, at.Z, at.Z, DoorHigh + 1.4f, new(0.24f, 0.26f, 0.30f));
            Bar(left, right, 1.1f, at.Z + DoorHigh, at.Z + DoorHigh, 1.4f, paint);
            // An open one is slid into the wall; a battered one is darker.
            var leaf = Vector3.Lerp(new Vector3(0.25f, 0.12f, 0.10f), paint * 0.72f, 0.35f + 0.65f * (float)Math.Clamp(state.Strength, 0, 1));
            Bar(left, state.State == InteriorDoor.Open ? left + abreast * 1.6f : right, 0.5f, at.Z, at.Z, DoorHigh, leaf);
        }
        else if (state.Strength < 0.995)
            Disc(at, 6, new Vector4(0.6f, 0.15f, 0.08f, 0.5f), 10);

        if (Math.Abs(state.FlowKPa) < 0.5)
            return;
        // Air that rushes through.
        var blows = state.FlowKPa > 0 ? way : -way;
        float strong = Math.Clamp((float)Math.Abs(state.FlowKPa) / 60, 0.25f, 1), reach = 26 + 44 * strong;
        for (int i = 0; i < 14; i++)
        {
            float t = (clock * (0.9f + 0.6f * strong) + i * 0.377f) % 1, off = (i % 5 - 2) * 2.2f * (1 + 1.3f * t);
            var start = new Vector3(Flat(at) + blows * (reach * (t * 1.35f - 0.35f)) + abreast * off, at.Z + 2.5f + i % 3 * 2.5f);
            _raster.Line(start, start + new Vector3(blows * (6 + 9 * strong), 0), new Vector4(0.72f, 0.9f, 1, 0), new Vector4(0.8f, 0.94f, 1, (1 - t) * (0.45f + 0.5f * strong)), 1.8f);
        }
    }

    // ----- groups -----

    /// <summary>Where each group of a frame stands.</summary>
    Vector3[] PlacesIn(InteriorFrame frame)
    {
        if (!_places.TryGetValue(frame, out var places))
            _places[frame] = places = _layout.Places(frame).Select((p, i) => At(p, FloorOf(frame.Groups[i].Room))).ToArray();
        return places;
    }

    /// <summary>The way between two places in rooms that a door or hole joins: through that. Outside it goes round the ship or colony.</summary>
    internal List<Vector3> WayBetween(Vector3 a, int roomA, Vector3 b, int roomB)
    {
        var way = new List<Vector3> { a };
        if (roomA != roomB && _view.Passages.Where(p => (p.RoomA, p.RoomB) == (roomA, roomB) || (p.RoomA, p.RoomB) == (roomB, roomA)).Select(p => p.Id)
                .OrderBy(p => _after.Passages[p].State is InteriorDoor.Open or InteriorDoor.Breached ? 0 : 1).ThenBy(p => Vector3.Distance(a, _doors[p]) + Vector3.Distance(_doors[p], b)).Cast<int?>().FirstOrDefault() is { } id)
        {
            // A way that leads outside is kept from its room outwards, and any other from its first room on.
            var p = _view.Passages[id];
            bool outer = p.RoomA < 0 || p.RoomB < 0, reversed = outer ? roomA < 0 : p.RoomA != roomA;
            var through = reversed ? Enumerable.Reverse(_ways[id]).ToList() : _ways[id];
            if (!outer)
                way.AddRange(through);
            else
            {
                var shape = _layout.Passages[id];
                var out_ = new Vector2(shape.Way.X, -shape.Way.Y) * (p.RoomB < 0 ? 1 : -1);
                var gate = Flat(_doors[id]);
                for (int n = 0; n < 400 && gate.X > _bounds.Min.X && gate.X < _bounds.Max.X && gate.Y > _bounds.Min.Y && gate.Y < _bounds.Max.Y; n++)
                    gate += out_ * 3;
                if (roomA < 0)
                {
                    way.AddRange(Round(Flat(a), gate));
                    way.AddRange(through);
                }
                else
                {
                    way.AddRange(through);
                    way.AddRange(Round(gate, Flat(b)));
                }
            }
        }
        way.Add(b);
        return way;
    }

    /// <summary>Along the edge of the ground that the rooms take up, the shorter way round.</summary>
    IEnumerable<Vector3> Round(Vector2 from, Vector2 to)
    {
        var (min, max) = _bounds;
        var size = max - min;
        // The edge from 0 to 4, a side each, from the south-west corner by the south-east one.
        float On(Vector2 p)
        {
            var q = (Vector2.Clamp(p, min, max) - min) / size;
            float[] off = { q.Y * size.Y, (1 - q.X) * size.X, (1 - q.Y) * size.Y, q.X * size.X };
            return Array.IndexOf(off, off.Min()) switch { 0 => q.X, 1 => 1 + q.Y, 2 => 3 - q.X, _ => 4 - q.Y };
        }
        Vector3 Corner(float s) => new(min + size * (((int)MathF.Floor(s) % 4 + 4) % 4 is var side && s - MathF.Floor(s) is var t ? side switch { 0 => new(t, 0), 1 => new(1, t), 2 => new(1 - t, 1), _ => new Vector2(0, 1 - t) } : default), 0);
        float a = On(from), b = On(to), on = ((b - a) % 4 + 4) % 4;
        yield return Corner(a);
        if (on <= 2)
            for (float s = MathF.Floor(a) + 1; s < a + on; s++)
                yield return Corner(s);
        else
            for (float s = MathF.Ceiling(a) - 1; s > a + on - 4; s--)
                yield return Corner(s);
        yield return Corner(b);
    }

    internal static float LengthOf(IReadOnlyList<Vector3> way) => way.Zip(way.Skip(1)).Sum(p => Vector3.Distance(p.First, p.Second));

    /// <summary>The place so far along a way, and which way it goes there.</summary>
    internal static (Vector3 At, Vector2 Ahead) Along(IReadOnlyList<Vector3> way, float far)
    {
        var ahead = Vector2.UnitX;
        for (int i = 1; i < way.Count; i++)
        {
            float length = Vector3.Distance(way[i - 1], way[i]);
            if (length > 0.01f && Flat(way[i] - way[i - 1]) is var on && on.Length() > 0.01f)
                ahead = Vector2.Normalize(on);
            if (far <= length)
                return (length < 0.01f ? way[i] : Vector3.Lerp(way[i - 1], way[i], far / length), ahead);
            far -= length;
        }
        return (way[^1], ahead);
    }

    internal static int Figures(int fit, int strength)
    {
        int most = Math.Min(strength, MostFigures);
        return strength <= 0 ? 0 : Math.Min(most, (int)Math.Ceiling((double)fit * most / strength));
    }

    /// <summary>Where a soldier stands in the group: two lines of five, which fit in the group's place whichever way they look.</summary>
    static Vector2 Off(int group, int figure) => new((figure % 5 - 2) * 6.6f + 2.2f * (GroundRelief.Chance(group * 31 + figure, 3) - 0.5f), (0.5f - figure / 5) * 9 + 2.6f * (GroundRelief.Chance(group * 31 + figure, 4) - 0.5f));

    /// <summary>Where a soldier of a group that stands at a place is: in a room that is full of groups not in its wall.</summary>
    Vector3 Standing(int group, int figure, Vector3 middle, int room)
    {
        var at = middle + new Vector3(Off(group, figure), 0);
        if (room < 0 || _sites[room] is not { Round: false } site)
            return at;
        // 3 m inside its floor's sides, which a facility of the saved layout turns.
        Vector2 corner = site.Corners[0], along = site.Corners[1] - corner, across = site.Corners[3] - corner;
        float Share(Vector2 side) => Math.Clamp(Vector2.Dot(Flat(at) - corner, side) / side.LengthSquared(), MathF.Min(0.5f, 3 / side.Length()), MathF.Max(0.5f, 1 - 3 / side.Length()));
        var on = corner + Share(along) * along + Share(across) * across;
        return new Vector3(on.X, on.Y, at.Z);
    }

    void Place(int beat, float clock, bool playing)
    {
        Vector3[] from = PlacesIn(_before), to = PlacesIn(_after);
        for (int i = 0; i < _view.Groups.Count; i++)
        {
            InteriorGroupFrame a = _before.Groups[i], b = _after.Groups[i], state = _share < FallsAt ? a : b;
            if (state.Fit <= 0)
                continue;
            var way = WayBetween(from[i], a.Room, to[i], b.Room);
            float length = LengthOf(way), share = Math.Clamp((_share - WalkFrom) / (WalkTo - WalkFrom), 0, 1);
            bool moves = length > 1 && share is > 0 and < 1;
            // How far the last of them is behind the first.
            float tail = MathF.Min(0.4f * length, 45);
            var foot = Along(way, Math.Clamp(share * (length + tail) - tail / 2, 0, length)).At;
            var heading = Heading(i, beat, foot, share >= 1 ? to : from, share >= 1 ? _after : _before);
            var model = _lasers.Contains(i) ? GroundModel3D.LaserTeam : GroundModel3D.Rifleman;
            // The crew of a laser is one figure of two soldiers.
            int figures = Figures(state.Fit, _view.Groups[i].Strength);
            if (_lasers.Contains(i))
                figures = (figures + 1) / 2;
            bool flat = !moves && state.InFight && state.Suppression >= PinnedAt && !_lasers.Contains(i);
            float size = 2 * _size;
            var group = new Placed(i, foot, foot + Lift(2.4f * size), moves);
            for (int n = 0; n < figures; n++)
            {
                // They go one after another, close together through the door, and spread out where they stop.
                float own = Math.Clamp(share * (length + tail) - tail * n / Math.Max(1, figures), 0, length);
                var (at, ahead) = Along(way, own);
                float spread = Math.Clamp(1 - MathF.Min(own, length - own) / 14, 0, 1);
                var stands = own < length / 2 ? Standing(i, n, from[i], a.Room) - from[i] : Standing(i, n, to[i], b.Room) - to[i];
                stands = at + stands * (length > 1 ? spread : 1);
                bool walks = moves && own > 0.5f && own < length - 0.5f;
                if (walks && playing)
                    stands.Z += MathF.Abs(MathF.Sin(clock * 8 + n * 2)) * 0.12f * size;
                var forward = new Vector3(walks ? ahead : heading, 0);
                var left = Vector3.Cross(Vector3.UnitZ, forward);
                group.Figures.Add(flat ? new Figure(model, stands + Lift(0.3f * size), -Vector3.UnitZ * size, left * size, forward * size, 0) : new Figure(model, stands, forward * size, left * size, Vector3.UnitZ * size, 0));
            }
            _placed[i] = group;
        }
    }

    /// <summary>Which way those of a group look: at whom they fire, at the door they blow in, or at the nearest enemy.</summary>
    Vector2 Heading(int group, int beat, Vector3 from, Vector3[] places, InteriorFrame frame)
    {
        Vector3? to = null;
        if (_view.Shots.Where(s => s.Beat == beat && s.Group == group).OrderByDescending(s => s.Hits).FirstOrDefault() is { } shot)
            to = WayBetween(places[group], frame.Groups[group].Room, places[shot.Target], frame.Groups[shot.Target].Room) is { Count: > 2 } way ? way[1] : places[shot.Target];
        else if (frame.Groups[group].SetsAt is >= 0 and var passage)
            to = _doors[passage];
        else if (Enumerable.Range(0, places.Length).Where(i => _view.Groups[i].Side != _view.Groups[group].Side && frame.Groups[i].InFight).Select(i => (Vector3?)places[i]).MinBy(p => Vector3.Distance(p!.Value, from)) is { } enemy)
            to = enemy;
        return to is { } at && Flat(at - from) is var way_ && way_.Length() > 0.5f ? Vector2.Normalize(way_) : _view.Groups[group].Side == 0 ? Vector2.UnitX : -Vector2.UnitX;
    }

    void Group(Placed group, bool picked)
    {
        var view = _view.Groups[group.Index];
        var state = (_share < FallsAt ? _before : _after).Groups[group.Index];
        var bright = Rgb(GroundSymbols.Side(view.Side, _view.YourSide));
        bool gave = state.Status == "surrendered";
        // Deeper than on the plan, where it is a line's colour. Who has given up is pale.
        var side = gave ? Vector3.Lerp(bright, Vector3.One, 0.6f) : bright * bright * 0.95f;
        float alpha = state.InFight || gave ? 1 : 0.4f;
        foreach (var figure in group.Figures)
        {
            Disc(figure.Foot, 3.4f, new Vector4(0, 0, 0, 0.4f * alpha), 8);
            Model(figure, side, alpha);
        }
        if (!group.Moves)
            foreach (var (grow, paint) in picked ? new[] { (1f, new Vector4(bright, 0.7f * alpha)), (3f, new Vector4(1, 1, 1, 0.95f)) } : new[] { (1f, new Vector4(bright, 0.7f * alpha)) })
            {
                Vector2 half = InteriorLayout.Token / 2 + new Vector2(grow), min = Flat(group.Foot) - half, max = Flat(group.Foot) + half;
                // In a room that is full of groups not beyond its walls.
                if (RoomAt(Flat(group.Foot)) is { Round: false } site)
                    (min, max) = (Vector2.Max(min, new(site.X0 + 1, site.Y0 + 1)), Vector2.Min(max, new(site.X1 - 1, site.Y1 - 1)));
                Outline(new Vector3((min + max) / 2, group.Foot.Z), (max - min) / 2, 1.3f, paint);
            }
        // Who holds a room does so from behind what stands in it.
        if (view.Side == 1 && state.InFight && !group.Moves && group.Figures.Count > 0 && RoomAt(Flat(group.Foot)) is { } room && _view.Rooms[room.Room].Cover is > 0.05 and var cover)
        {
            Vector2 ahead = Vector2.Normalize(Flat(group.Figures[0].Model.HeightM < 1.9f && group.Figures[0].Up.Z <= 0 ? group.Figures[0].Up : group.Figures[0].Ahead)), across = new(-ahead.Y, ahead.X);
            float reach = MathF.Abs(ahead.X) > MathF.Abs(ahead.Y) ? 17 : 10, half = MathF.Abs(ahead.X) > MathF.Abs(ahead.Y) ? 9 : 15;
            int crates = 2 + (int)Math.Round(3 * cover);
            for (int i = 0; i < crates; i++)
            {
                var middle = Flat(group.Foot) + ahead * reach + across * half * (crates == 1 ? 0 : 2f * i / (crates - 1) - 1);
                float big = 2 + 0.8f * GroundRelief.Chance(group.Index, i);
                Box(middle.X - big, middle.Y - big, group.Foot.Z, middle.X + big, middle.Y + big, group.Foot.Z + 4 + 2 * GroundRelief.Chance(group.Index, i + 5), new(0.42f, 0.37f, 0.25f));
            }
        }
    }

    /// <summary>A frame on the floor.</summary>
    void Outline(Vector3 middle, Vector2 half, float wide, Vector4 colour)
    {
        void Flat_(float x0, float y0, float x1, float y1)
        {
            Vector3 P(float x, float y) => middle + new Vector3(x, y, 0.6f);
            _raster.Flat(P(x0, y0), P(x1, y0), P(x1, y1), colour);
            _raster.Flat(P(x0, y0), P(x1, y1), P(x0, y1), colour);
        }
        Flat_(-half.X, -half.Y, half.X, -half.Y + wide);
        Flat_(-half.X, half.Y - wide, half.X, half.Y);
        Flat_(-half.X, -half.Y + wide, -half.X + wide, half.Y - wide);
        Flat_(half.X - wide, -half.Y + wide, half.X, half.Y - wide);
    }

    /// <summary>Those who have fallen so far lie where their group was.</summary>
    void Fallen(InteriorPlayer player)
    {
        int beats = player.AtEnd ? _view.Beats : player.Beat + (_share >= FallsAt ? 1 : 0);
        for (int beat = 0; beat < beats; beat++)
        {
            InteriorFrame a = _view.Frames[beat], b = _view.Frames[beat + 1];
            for (int i = 0; i < _view.Groups.Count; i++)
            {
                int before = Figures(a.Groups[i].Fit, _view.Groups[i].Strength), after = Figures(b.Groups[i].Fit, _view.Groups[i].Strength);
                for (int n = after; n < before; n++)
                {
                    var foot = Standing(i, n, PlacesIn(b)[i], b.Groups[i].Room);
                    float turn = GroundRelief.Chance(i * 41 + n, beat) * MathF.Tau, size = 2 * _size;
                    Vector3 ahead = new(MathF.Cos(turn), MathF.Sin(turn), 0), left = Vector3.Cross(Vector3.UnitZ, ahead);
                    Disc(foot, 5, new Vector4(0.16f, 0.02f, 0.02f, 0.45f), 8);
                    var bright = Rgb(GroundSymbols.Side(_view.Groups[i].Side, _view.YourSide));
                    Model(new Figure(GroundModel3D.Rifleman, foot + Lift(0.25f * size), -Vector3.UnitZ * size, left * size, ahead * size, 0), bright * bright * 0.45f, 1);
                }
            }
        }
    }

    // ----- fire -----

    Vector3 BlastAt(InteriorChargeView charge) => charge.Passage >= 0 ? _doors[charge.Passage] : charge.Room >= 0 ? _sites[charge.Room].Floor : _doors[0];

    void Charges(InteriorPlayer player)
    {
        foreach (var g in (_share <= 0.06f ? _before.Groups : _share < WalkTo ? Array.Empty<InteriorGroupFrame>() : _after.Groups).Where(g => g.SetsAt >= 0 && g.InFight))
        {
            // Set, with a light that blinks.
            var at = _doors[g.SetsAt] + Lift(5);
            Box(at.X - 1.6f, at.Y - 1.6f, at.Z - 1.6f, at.X + 1.6f, at.Y + 1.6f, at.Z + 1.6f, new(0.75f, 0.62f, 0.20f));
            _raster.Glow(at, 6, 6, new Vector4(1, 0.75f, 0.2f, 0.9f));
        }
        if (player.AtEnd || _share is <= 0 or >= BlastsEnd)
            return;
        float share = _share / BlastsEnd;
        foreach (var charge in _view.Charges.Where(c => c.Beat == player.Beat))
        {
            var at = BlastAt(charge) + Lift(4);
            float size = 12 + 6 * MathF.Cbrt((float)charge.TntKg);
            Burst(at, share, size, charge.Beat * 7 + charge.Group, false);
            float wave = 2.2f * size * MathF.Sqrt(share);
            Ring(at with { Z = at.Z - 4 }, 0.82f * wave, wave, new Vector4(1, 0.80f, 0.45f, 0.7f * (1 - share)), 28);
        }
    }

    void Fire(int beat, float t)
    {
        var frame = _share >= 0.5f ? _after : _before;
        foreach (var shot in _view.Shots)
        {
            if (shot.Beat != beat)
                continue;
            Placed? by = _placed.GetValueOrDefault(shot.Group), at = _placed.GetValueOrDefault(shot.Target);
            // All fire at once, so those who fell in this beat have fired too.
            Vector3 byFoot = by?.Foot ?? PlacesIn(frame)[shot.Group], atFoot = at?.Foot ?? PlacesIn(frame)[shot.Target];
            Vector3 Gun(int i) => by is { Figures.Count: > 0 } ? by.Figures[i % by.Figures.Count].Muzzle : byFoot + Lift(8);
            Vector3 Aim(int i) => at is { Figures.Count: > 0 } ? at.Figures[i % at.Figures.Count].Middle : atFoot + Lift(4);
            int salt = shot.Group * 97 + shot.Target * 13 + shot.Beat;
            if (shot.BeamShare is { } left)
            {
                Beam(Gun(0), Aim(0), SmokeAlong(Gun(0), Aim(0)), (float)left, GroundShots3D.Pulse(t, salt), shot.Hits > 0);
                continue;
            }
            // From another room they shoot through the doorway.
            var way = WayBetween(byFoot, frame.Groups[shot.Group].Room, atFoot, frame.Groups[shot.Target].Room);
            int rounds = Math.Clamp(shot.Rounds, 1, 8), hits = shot.Hits <= 0 ? 0 : Math.Clamp((int)Math.Round((double)shot.Hits * rounds / shot.Rounds), 1, rounds);
            for (int i = 0; i < rounds; i++)
            {
                bool hit = i < hits;
                var to = Aim(i);
                if (!hit)
                {
                    float turn = GroundRelief.Chance(salt, i + 40) * MathF.Tau, off = 7 + 7 * GroundRelief.Chance(salt, i + 50);
                    to = new Vector3(to.X + off * MathF.Cos(turn), to.Y + off * MathF.Sin(turn), atFoot.Z + 1 + 8 * GroundRelief.Chance(salt, i + 60));
                }
                var (flight, burst) = GroundShots3D.Phase(GroundPath.Flat, i, rounds, salt, t);
                if (flight >= 0)
                {
                    var from = Gun(i);
                    var path = way.Skip(1).Take(way.Count - 2).Select(p => p + Lift(7.5f)).Prepend(from).Append(to).ToList();
                    float length = LengthOf(path);
                    Round(GroundPath.Flat, share => Along(path, share * length).At, from, flight, new Vector4(1, 0.90f, 0.50f, 1));
                }
                if (burst < 0)
                    continue;
                if (hit)
                    Burst(to, burst, 1.7f * _size, salt + i, false);
                else
                {
                    // It sparks off a wall or the floor.
                    _raster.Glow(to, 2.4f, 3, new Vector4(1, 0.8f, 0.4f, 1 - burst));
                    _raster.Cloud(to + Lift(3 * burst), 2 + 3 * burst, new Vector4(0.6f, 0.58f, 0.55f, 0.5f * (1 - burst)), 0.3f);
                }
            }
        }
    }

    float[] SmokeAlong(Vector3 from, Vector3 to)
    {
        var thick = new float[32];
        for (int i = 0; i < thick.Length; i++)
            if (RoomAt(Flat(Vector3.Lerp(from, to, (i + 0.5f) / thick.Length))) is { } site)
                thick[i] = (float)Now(f => f.Smoke, site.Room) / 100;
        return thick;
    }

    /// <summary>The group under a place in the picture, or -1: of several the one whose middle is nearest to it.</summary>
    public int GroupAt(Vector2 at)
    {
        int over = -1;
        float nearest = 1;
        foreach (var (index, group) in _placed)
        {
            if (!Camera.Project((group.Foot + group.Top) / 2, out var p, out float depth))
                continue;
            float off = Vector2.Distance(p, at) / MathF.Max(12, 17 * Camera.Focal / depth);
            if (off < nearest)
                (over, nearest) = (index, off);
        }
        return over;
    }

    /// <summary>The door or wall under a place in the picture, or -1.</summary>
    public int PassageAt(Vector2 at)
    {
        for (int i = 0; i < _doors.Count; i++)
            if (Camera.Project(_doors[i] + Lift(5), out var p, out _) && Vector2.Distance(p, at) < 12)
                return i;
        return -1;
    }

    /// <summary>1 for the upper of two rooms in one place of the ship, -1 for the lower, 0 for others.</summary>
    public int DeckOf(int room) => _layout.DeckOf(room);

    /// <summary>The edge of a room's floor that is nearest to the camera.</summary>
    public (Vector3 From, Vector3 To) NearEdge(int room)
    {
        var s = _sites[room];
        var corners = s.Corners.Select(c => new Vector3(c, s.Z)).ToArray();
        int side = Enumerable.Range(0, 4).MinBy(i => Vector3.Dot((corners[i] + corners[(i + 1) % 4]) / 2 - s.Middle, Camera.Ahead with { Z = 0 }) / Vector3.Distance(corners[(i + 1) % 4], corners[(i + 2) % 4]));
        return (corners[side], corners[(side + 1) % 4]);
    }

    /// <summary>Words at both ends of a ship.</summary>
    public IEnumerable<(Vector3 At, string Text)> Ends
    {
        get
        {
            float middle = (_bounds.Min.Y + _bounds.Max.Y) / 2;
            yield return (new Vector3(_bounds.Max.X, middle, 0), "Bow");
            yield return (new Vector3(_bounds.Min.X, middle, 0), "Stern");
        }
    }

    /// <summary>The room whose floor is under a place in the picture, or -1.</summary>
    public int RoomUnder(Vector2 at)
    {
        var way = Camera.Ahead + Camera.Right * ((at.X - Camera.Size.X / 2) / Camera.Focal) - Camera.Up * ((at.Y - Camera.Size.Y / 2) / Camera.Focal);
        if (way.Z >= -1e-4f)
            return -1;
        // An upper deck is in front of what is under it.
        foreach (var site in _sites.OrderByDescending(s => s.Z).ThenBy(s => s.X1 - s.X0))
            if (site.Contains(Flat(Camera.Eye + way * ((site.Z - Camera.Eye.Z) / way.Z))))
                return site.Room;
        return -1;
    }
}
