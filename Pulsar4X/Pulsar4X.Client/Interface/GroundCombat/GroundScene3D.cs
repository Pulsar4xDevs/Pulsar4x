using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// A clash's playback in 3D: the ground, the groups as figures on it, and what flies, bursts and smokes, at the moment that a
/// <see cref="GroundClashPlayer"/> shows. It only reads that, and needs no window.
/// </summary>
internal sealed class GroundScene3D
{
    /// <summary>A figure as it stands: its model's axes in metres on the ground, with its size in them.</summary>
    internal readonly record struct Figure(GroundModel3D Model, Vector3 Foot, Vector3 Ahead, Vector3 Left, Vector3 Up, float GunTurn)
    {
        public Vector3 Point(Vector3 p, bool turns = false) => Foot + Way(turns ? Turned(p - Model.Pivot) + Model.Pivot : p);
        public Vector3 Way(Vector3 v) => Ahead * v.X + Left * v.Y + Up * v.Z;
        public Vector3 Turned(Vector3 v) => new(v.X * MathF.Cos(GunTurn) - v.Y * MathF.Sin(GunTurn), v.X * MathF.Sin(GunTurn) + v.Y * MathF.Cos(GunTurn), v.Z);
        public Vector3 Muzzle => Point(Model.Muzzle, true);
        public Vector3 Middle => Point(new Vector3(0, 0, Model.HeightM * 0.6f));
    }

    /// <summary>A group in the picture.</summary>
    /// <param name="Foot">The middle of it on the ground, and <paramref name="Top"/> over its figures' heads.</param>
    /// <param name="RadiusM">How far its figures stand from the middle.</param>
    internal sealed record Placed(ShownGroup Shown, Vector3 Foot, Vector3 Top, float RadiusM)
    {
        internal List<Figure> Figures { get; } = new();
    }

    readonly record struct WreckAt(int Group, int Beat, int Figure);

    readonly GroundClashPlayer _player, _whole;
    readonly GroundClashView _clash;
    readonly GroundRelief _relief;
    readonly GroundRaster3D _raster = new();
    readonly HashSet<int> _lasers = new(), _missiles = new();
    readonly List<WreckAt> _wrecks = new();
    readonly (Vector3[] Corners, int Columns, int Rows) _mesh;
    readonly List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Colour)> _things;
    readonly Dictionary<int, Vector2[]> _apart = new();
    (int? SeenBy, float Size) _apartFor;
    readonly Dictionary<int, Placed> _placed = new();
    readonly List<(Vector3 At, string Text)> _notes = new();
    object? _painted;
    float _size;

    public GroundCamera3D Camera { get; }
    public GroundRelief Relief => _relief;
    public GroundRaster3D Picture => _raster;
    /// <summary>The groups in the last picture, by their place in the clash.</summary>
    public IReadOnlyDictionary<int, Placed> Groups => _placed;
    /// <summary>Words for things in the last picture.</summary>
    public IReadOnlyList<(Vector3 At, string Text)> Notes => _notes;

    public GroundScene3D(GroundClashPlayer player)
    {
        _player = player;
        _clash = player.Clash;
        _whole = new GroundClashPlayer(_clash);
        _relief = new GroundRelief(_clash.Map);
        Camera = new GroundCamera3D(_relief);
        foreach (var fire in _clash.Fire)
            if (fire.BeamShare != null)
                _lasers.Add(fire.From);
            else if (fire.FromAbove)
                _missiles.Add(fire.From);
        foreach (var fire in _clash.Sorties.SelectMany(s => s.Fire))
            if (fire.Missiles)
                _missiles.Add(fire.From);

        // The map has the wrecks of this clash too, which are to be seen only once they are made.
        var old = (int[])_clash.Map.Wrecks.Clone();
        for (int beat = 0; beat < _clash.Beats; beat++)
            for (int i = 0; i < _clash.Groups.Count; i++)
            {
                GroundGroupFrame a = _clash.Frames[beat][i], b = _clash.Frames[beat + 1][i];
                if (_clash.Groups[i].Kind == GroundUnitKind.Infantry || !a.OnMap)
                    continue;
                for (int figure = b.Fit; figure < a.Fit; figure++)
                {
                    _wrecks.Add(new WreckAt(i, beat, figure));
                    int cell = CellAt(b.XM, b.YM) is var after && old[after] > 0 ? after : CellAt(a.XM, a.YM);
                    old[cell] = Math.Max(0, old[cell] - 1);
                }
            }
        var (colours, width, height) = _relief.Picture();
        _raster.Ground(colours, width, height, new Vector2(_relief.LengthM, _relief.WidthM));
        _mesh = _relief.Mesh();
        _things = _relief.Things(old);
    }

    int CellAt(double x, double y) => Math.Clamp((int)(y / _clash.Map.CellM), 0, _clash.Map.Rows - 1) * _clash.Map.Columns + Math.Clamp((int)(x / _clash.Map.CellM), 0, _clash.Map.Columns - 1);

    /// <summary>How many times their true size the figures are, or nobody would see them from afar.</summary>
    public static float Larger(float cameraDistanceM) => Math.Clamp(cameraDistanceM / 400, 1.8f, 11);

    static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
    static Vector2 Way(double deg) => new((float)Math.Cos(deg * Math.PI / 180), (float)Math.Sin(deg * Math.PI / 180));
    static double Deg(Vector2 way) => Math.Atan2(way.Y, way.X) * 180 / Math.PI;

    /// <summary>Paints the moment under the playhead.</summary>
    /// <param name="shotsAt">How far into the beat its shots are, 0 to 1. It is the playhead's place in the beat while that moves; while it rests on a whole beat they are shown over and over.</param>
    /// <param name="seconds">A clock for what always moves, such as smoke over a wreck.</param>
    /// <param name="picked">The group picked, or -1.</param>
    public void Paint(int width, int height, float shotsAt, double seconds, int? yourSide, int picked)
    {
        if (Camera.Size != new Vector2(width, height))
            Camera.Resize(new Vector2(width, height));
        var view = (width, height, Camera.Eye, Camera.Target);
        _raster.Begin(Camera, width, height, !view.Equals(_painted), () =>
        {
            _raster.Terrain(_mesh.Corners, _mesh.Columns, _mesh.Rows);
            foreach (var (a, b, c, colour) in _things)
                _raster.Solid(a, b, c, colour);
        });
        _painted = view;
        _size = Larger(Camera.Distance);
        _notes.Clear();
        Aircraft.Clear();

        float t = (float)(_player.At - Math.Floor(_player.At));
        var smoke = GroundShots3D.Smoke(_clash, _player.AtEnd ? _clash.Beats : _player.Beat, _player.AtEnd ? 0 : t);
        Place(t, (float)(seconds % 1000));
        Field(yourSide);
        Scorches(shotsAt);
        foreach (var group in _placed.Values)
            Group(group, yourSide, group.Shown.Index == picked);
        Wrecks(t, (float)(seconds % 1000));
        Clouds(smoke, (float)(seconds % 1000));
        Crashes(t, (float)(seconds % 1000));
        if (!_player.AtEnd)
        {
            Sorties(t, (float)(seconds % 1000), yourSide);
            Fire(shotsAt, smoke);
            Shelling(shotsAt, yourSide);
            Strikes(shotsAt, yourSide);
        }
        _raster.Paint();
    }

    // ----- the groups -----

    /// <summary>
    /// How far each group is moved from where it is, so that the figures of two do not stand in one another: worked out on whole beats, so that between
    /// two it changes evenly.
    /// </summary>
    Vector2[] Apart(int frame)
    {
        if (_apartFor != (_player.SeenBy, _size))
        {
            _apart.Clear();
            _apartFor = (_player.SeenBy, _size);
        }
        if (_apart.TryGetValue(frame, out var apart))
            return apart;
        _whole.SeenBy = _player.SeenBy;
        _whole.Seek(frame);
        var shown = _whole.Shown();
        var places = shown.Select(g => new Vector2((float)g.XM, (float)g.YM)).ToArray();
        GroundClashPlayer.Spread(places, new Vector2(13, 13) * _size);
        apart = new Vector2[_clash.Groups.Count];
        for (int i = 0; i < places.Length; i++)
            apart[shown[i].Index] = Vector2.Clamp(places[i], Vector2.Zero, new Vector2(_relief.LengthM, _relief.WidthM)) - new Vector2((float)shown[i].XM, (float)shown[i].YM);
        return _apart[frame] = apart;
    }

    /// <summary>Which way a group's figures look in a beat, before it is blended with the beat before.</summary>
    double Heading(int group, int beat, double facing)
    {
        if (beat < 0 || beat >= _clash.Beats || _clash.Frames[beat + 1][group].Motion != GroundMotion.Routing)
            return facing;
        GroundGroupFrame a = _clash.Frames[beat][group], b = _clash.Frames[beat + 1][group];
        return Math.Abs(b.XM - a.XM) + Math.Abs(b.YM - a.YM) > 1 ? Deg(new Vector2((float)(b.XM - a.XM), (float)(b.YM - a.YM))) : facing;
    }

    /// <summary>Which way a group fires in a beat, or null when it does not fire at anything it aims at.</summary>
    double? Aim(int group, int beat)
    {
        foreach (var fire in _clash.Fire)
            if (fire.Beat == beat && fire.From == group && !_player.Unseen(group, beat) && _clash.Frames[beat][fire.To] is var to && _clash.Frames[beat][group] is var from)
                return Deg(new Vector2((float)(to.XM - from.XM), (float)(to.YM - from.YM)));
        foreach (var fire in _clash.Shelling)
            if (fire.Beat == beat && fire.From == group && !_player.Unseen(group, beat) && fire.Landed.Count > 0 && _clash.Frames[beat][group] is var from)
                return Deg(new Vector2((float)(fire.Landed[0].XM - from.XM), (float)(fire.Landed[0].YM - from.YM)));
        foreach (var sortie in _clash.Sorties)
            if (sortie.Fire.Any(f => f.Beat == beat && f.From == group) && !_player.Unseen(group, beat) && _clash.Frames[beat][group] is var from
                && GroundAir3D.Lead(_relief, sortie, _clash.Air[sortie.Air].Lift, Objective, beat + 0.3) is var at)
                return Deg(new Vector2(at.X - (float)from.XM, at.Y - (float)from.YM));
        return null;
    }

    GroundModel3D ModelOf(int group)
    {
        var view = _clash.Groups[group];
        return view.Kind switch
        {
            GroundUnitKind.Armour => GroundModel3D.Tank,
            GroundUnitKind.Carrier => GroundModel3D.Carrier,
            GroundUnitKind.Supply or GroundUnitKind.TroopTruck => GroundModel3D.Truck,
            GroundUnitKind.AntiTank => GroundModel3D.AntiTankGun,
            GroundUnitKind.Artillery => GroundModel3D.Howitzer,
            GroundUnitKind.AntiAir => _missiles.Contains(group) ? GroundModel3D.AntiAirMissiles : GroundModel3D.AntiAirGun,
            _ => _lasers.Contains(group) ? GroundModel3D.LaserTeam : _missiles.Contains(group) ? GroundModel3D.MissileTeam : view.Observer ? GroundModel3D.Observer : GroundModel3D.Rifleman,
        };
    }

    /// <summary>How many figures stand for a group with so many members fit.</summary>
    internal static int Figures(GroundUnitKind kind, int fit, int members)
    {
        int most = Math.Min(members, kind == GroundUnitKind.Infantry ? 8 : 4);
        return members <= 0 ? 0 : Math.Min(most, (int)Math.Ceiling((double)fit * most / members));
    }

    /// <summary>The place of a figure in its group, turned with it.</summary>
    Vector2 Off(int group, int figure, int figures, Vector2 ahead)
    {
        var kind = _clash.Groups[group].Kind;
        var place = GroundModel3D.Place(kind, figure, Math.Max(1, figures)) * (kind == GroundUnitKind.Infantry ? 5.2f : 8.5f) * _size;
        return ahead * place.X + new Vector2(-ahead.Y, ahead.X) * place.Y;
    }

    void Place(float t, float seconds)
    {
        _placed.Clear();
        int frame = (int)_player.At, next = Math.Min(frame + 1, _clash.Beats);
        float blend = Math.Clamp(t / 0.15f, 0, 1);
        Vector2[] before = Apart(frame), after = Apart(next);
        foreach (var g in _player.Shown())
        {
            var view = _clash.Groups[g.Index];
            var model = ModelOf(g.Index);
            Vector2 at = new Vector2((float)g.XM, (float)g.YM) + Vector2.Lerp(before[g.Index], after[g.Index], t);
            bool now = !g.LastSeen;
            double heading = now ? GroundClashPlayer.Turn(Heading(g.Index, frame - 1, g.Frame.FacingDeg), Heading(g.Index, frame, g.FacingDeg), blend) : g.FacingDeg;
            double aim = now ? GroundClashPlayer.Turn(Aim(g.Index, frame - 1) ?? heading, Aim(g.Index, frame) ?? heading, blend) : heading;
            // Only a vehicle's gun turns by itself.
            bool turret = view.Kind is GroundUnitKind.Armour or GroundUnitKind.Carrier or GroundUnitKind.AntiAir;
            float gun = turret ? (float)((aim - heading) * Math.PI / 180) : 0;
            if (!turret && view.Kind is not (GroundUnitKind.Supply or GroundUnitKind.TroopTruck))
                heading = aim;
            var ahead = Way(heading);
            // Who falls in the beat falls half way through it.
            var state = now && t >= 0.55f ? _clash.Frames[next][g.Index] : g.Frame;
            int figures = Figures(view.Kind, state.Fit, view.Members), whole = Figures(view.Kind, view.Members, view.Members);
            var motion = _player.Motion(g.Index);
            bool moves = now && !_player.AtEnd && motion != GroundMotion.None && (_clash.Frames[next][g.Index].XM, _clash.Frames[next][g.Index].YM) != (g.Frame.XM, g.Frame.YM);
            bool soldiers = view.Kind == GroundUnitKind.Infantry, flat = soldiers && model.HeightM < 1.9f && !moves && state.Suppression >= _clash.PinnedAt;
            float size = _size * (soldiers ? 2 : 1), radius = 0;
            var foot = _relief.On(at.X, at.Y);
            var placed = new List<Figure>();
            for (int i = 0; i < figures; i++)
            {
                var off = Off(g.Index, i, whole, ahead);
                radius = MathF.Max(radius, off.Length());
                var stands = _relief.On(at.X + off.X, at.Y + off.Y);
                if (moves && soldiers && _player.Playing)
                    stands.Z += MathF.Abs(MathF.Sin(seconds * 8 + i * 2)) * 0.14f * size;
                var up = soldiers ? Vector3.UnitZ : Vector3.Normalize(_relief.Normal(stands.X, stands.Y, 3 * size) + 1.2f * Vector3.UnitZ);
                var left = Vector3.Normalize(Vector3.Cross(up, new Vector3(ahead, 0)));
                var forward = Vector3.Cross(left, up);
                // Pinned, they lie with their heads towards the enemy.
                placed.Add(flat ? new Figure(model, stands + 0.3f * size * up, -up * size, left * size, forward * size, 0) : new Figure(model, stands, forward * size, left * size, up * size, gun));
            }
            var group = new Placed(g, foot, foot + new Vector3(0, 0, (model.HeightM + 1.2f) * size), radius + (soldiers ? 1.6f : 4.5f) * _size);
            group.Figures.AddRange(placed);
            _placed[g.Index] = group;
        }
    }

    void Group(Placed group, int? yourSide, bool picked)
    {
        var g = group.Shown;
        var view = _clash.Groups[g.Index];
        var bright = GroundSymbols.Side(view.Side, yourSide);
        // Deeper than on the map, where it is a line's colour.
        var side = Rgb(bright) * Rgb(bright) * 0.95f;
        float alpha = g.Alpha * (g.Frame.Withdrawn ? 0.55f : 1);
        foreach (var figure in group.Figures)
        {
            Disc(figure.Foot, figure.Model.HeightM > 1.9f && view.Kind != GroundUnitKind.Infantry ? 4 * _size : 1.5f * _size, new Vector4(0, 0, 0, 0.38f * alpha), 8);
            Model(figure, side, alpha);
        }
        // A ring on the ground tells whose it is from afar.
        Ring(group.Foot, group.RadiusM, group.RadiusM + MathF.Max(1, 0.75f * _size), new Vector4(Rgb(bright), 0.55f * alpha), 28);
        if (picked)
            Ring(group.Foot, group.RadiusM + 1.6f * _size, group.RadiusM + 2.8f * _size, new Vector4(1, 1, 1, 0.95f), 32);
        if (g.Frame.DugIn > 0.05)
            Bank(group, alpha);

        var trail = _player.Trail(g);
        for (int i = 1; i < trail.Count; i++)
        {
            var motion = trail[i].Motion;
            var colour = new Vector4(Rgb(GroundSymbols.MotionColour(motion, bright)), g.Alpha * (0.14f + 0.36f * i / trail.Count));
            Strip(new Vector2((float)trail[i - 1].XM, (float)trail[i - 1].YM), i + 1 < trail.Count ? new Vector2((float)trail[i].XM, (float)trail[i].YM) : new Vector2(group.Foot.X, group.Foot.Y), 0.8f * _size, colour, GroundSymbols.GoesBack(motion));
        }
        var going = _player.Motion(g.Index);
        var next = _clash.Frames[Math.Min((int)_player.At + 1, _clash.Beats)][g.Index];
        var way = new Vector2((float)(next.XM - g.Frame.XM), (float)(next.YM - g.Frame.YM));
        if (going == GroundMotion.None || g.LastSeen || way.Length() < 1)
            return;
        way = Vector2.Normalize(way);
        var across = new Vector2(-way.Y, way.X);
        var paint = new Vector4(Rgb(GroundSymbols.MotionColour(going, bright)), 0.85f * alpha);
        for (int head = 0; head < (going == GroundMotion.Pursuing ? 2 : 1); head++)
        {
            var tip = new Vector2(group.Foot.X, group.Foot.Y) + way * (group.RadiusM + (6 + 4 * head) * _size);
            Vector3 On(Vector2 p) => _relief.On(p.X, p.Y, 1.5f);
            Vector2 back = tip - way * 4.5f * _size, notch = tip - way * 2.5f * _size;
            _raster.Flat(On(tip), On(back + across * 3 * _size), On(notch), paint);
            _raster.Flat(On(tip), On(notch), On(back - across * 3 * _size), paint);
        }
    }

    void Model(in Figure figure, Vector3 side, float alpha)
    {
        foreach (var face in figure.Model.Faces)
        {
            var normal = Vector3.Normalize(figure.Way(face.Turns ? figure.Turned(face.Normal) : face.Normal));
            var colour = GroundModel3D.Colour(face.Paint, side);
            _raster.Solid(figure.Point(face.A, face.Turns), figure.Point(face.B, face.Turns), figure.Point(face.C, face.Turns), face.Paint == GroundPaint.Lens ? colour : colour * (GroundRelief.Light(normal) * 1.15f), alpha);
        }
    }

    /// <summary>The bank of earth before a group that has dug in: higher the deeper it is, across the arc in which it helps.</summary>
    void Bank(Placed group, float alpha)
    {
        const int parts = 10;
        float deep = (float)Math.Min(1, group.Shown.Frame.DugIn / 3), radius = group.RadiusM + 1.5f * _size, high = (0.5f + 1.7f * deep) * _size, thick = (1.1f + 1.2f * deep) * _size;
        float half = (float)(_clash.DugInArcDeg / 2 * Math.PI / 180), middle = (float)(group.Shown.FacingDeg * Math.PI / 180);
        Vector3 At(int i, float off, float up)
        {
            float angle = middle - half + 2 * half * i / parts;
            return _relief.On(group.Foot.X + (radius + off) * MathF.Cos(angle), group.Foot.Y + (radius + off) * MathF.Sin(angle), up);
        }
        void Slope(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            var colour = new Vector3(0.52f, 0.41f, 0.27f) * GroundRelief.Light(Vector3.Normalize(Vector3.Cross(b - a, c - a)));
            _raster.Solid(a, b, c, colour, alpha);
            _raster.Solid(a, c, d, colour, alpha);
        }
        for (int i = 0; i < parts; i++)
        {
            float a = high * (0.85f + 0.3f * GroundRelief.Chance(i, group.Shown.Index)), b = high * (0.85f + 0.3f * GroundRelief.Chance(i + 1, group.Shown.Index));
            Slope(At(i, thick, -2), At(i + 1, thick, -2), At(i + 1, 0, b), At(i, 0, a));
            Slope(At(i, 0, a), At(i + 1, 0, b), At(i + 1, -thick, -2), At(i, -thick, -2));
        }
    }

    // ----- marks on the ground -----

    void Disc(Vector3 at, float radius, Vector4 colour, int sides) => Ring(at, 0, radius, colour, sides);

    void Ring(Vector3 at, float inner, float outer, Vector4 colour, int sides)
    {
        Vector3 On(int i, float radius)
        {
            float angle = i * MathF.Tau / sides;
            return _relief.On(at.X + radius * MathF.Cos(angle), at.Y + radius * MathF.Sin(angle), 1);
        }
        for (int i = 0; i < sides; i++)
        {
            _raster.Flat(On(i, inner), On(i, outer), On(i + 1, outer), colour);
            if (inner > 0)
                _raster.Flat(On(i, inner), On(i + 1, outer), On(i + 1, inner), colour);
        }
    }

    /// <summary>A band along the ground, whole or broken.</summary>
    void Strip(Vector2 from, Vector2 to, float half, Vector4 colour, bool broken)
    {
        float length = Vector2.Distance(from, to);
        if (length < 1)
            return;
        int parts = (int)Math.Clamp(length / 30, 1, 40);
        var side = new Vector2(from.Y - to.Y, to.X - from.X) / length * half;
        for (int i = 0; i < parts; i++)
        {
            Vector2 a = Vector2.Lerp(from, to, (float)i / parts), b = Vector2.Lerp(from, to, (i + (broken ? 0.55f : 1)) / parts);
            Vector3 On(Vector2 p) => _relief.On(p.X, p.Y, 1.5f);
            _raster.Flat(On(a - side), On(b - side), On(b + side), colour);
            _raster.Flat(On(a - side), On(b + side), On(a + side), colour);
        }
    }

    /// <summary>The objective, and the edges the armies came over.</summary>
    void Field(int? yourSide)
    {
        foreach (var band in GroundClashPlayer.HomeBands(_clash))
        {
            var colour = GroundSymbols.Side(band.Side, yourSide);
            Vector2 a = new((float)band.From.XM, (float)band.From.YM), b = new((float)band.To.XM, (float)band.To.YM), inwards = band.Edge switch { 0 => new(1, 0), 1 => new(-1, 0), 2 => new(0, 1), _ => new(0, -1) };
            for (int i = 0; i < 5; i++)
                Strip(a + inwards * (15 + 30 * i), b + inwards * (15 + 30 * i), 15, new Vector4(Rgb(colour), 0.6f - 0.11f * i), false);
            var middle = (a + b) / 2 + inwards * 30;
            _notes.Add((_relief.On(middle.X, middle.Y, 40), band.Text));
        }
        var at = _relief.On((float)_clash.ObjectiveXM, (float)_clash.ObjectiveYM);
        float radius = (float)_clash.ObjectiveRadiusM;
        Ring(at, radius - 0.6f * _size, radius + 0.6f * _size, new Vector4(0.98f, 0.73f, 0.29f, 0.8f), 48);
        float high = 9 * _size, wide = 0.15f * _size;
        void Both(Vector3 a, Vector3 b, Vector3 c, Vector3 colour)
        {
            _raster.Solid(a, b, c, colour);
            _raster.Solid(a, c, b, colour);
        }
        // The pole and the flag face the camera.
        Vector3 right = Vector3.Normalize(Camera.Right with { Z = 0 }), top = at + new Vector3(0, 0, high);
        Both(at - right * wide, at + right * wide, top + right * wide, new(0.8f, 0.8f, 0.8f));
        Both(at - right * wide, top + right * wide, top - right * wide, new(0.8f, 0.8f, 0.8f));
        Both(top, top - new Vector3(0, 0, 0.36f * high), top - new Vector3(0, 0, 0.18f * high) + right * 0.5f * high, new(0.98f, 0.73f, 0.29f));
    }

    /// <summary>The marks of the shells and strikes that have come down in the last beats.</summary>
    void Scorches(float t)
    {
        void Scorch(double x, double y, double radiusM, int beat, float since)
        {
            float age = _player.Beat - beat + since;
            if (age is >= 0 and < 14)
                Disc(_relief.On((float)x, (float)y), (float)Math.Max(radiusM * 0.6, 1.2 * _size), new Vector4(0.05f, 0.04f, 0.03f, 0.55f * (1 - age / 14)), 7);
        }
        // Those of this beat have a mark once most of them are down.
        foreach (var fire in _clash.Shelling)
            foreach (var (x, y) in fire.Landed)
                Scorch(x, y, fire.LethalRadiusM, fire.Beat, t - 0.6f);
        foreach (var strike in _clash.Strikes)
            Scorch(strike.XM, strike.YM, strike.LethalRadiusM, strike.Beat, t - 0.6f);
        foreach (var sortie in _clash.Sorties)
            foreach (var attack in sortie.Attacks)
                foreach (var (x, y) in attack.Landed)
                    Scorch(x, y, attack.LethalRadiusM, sortie.EndBeat, t - 0.7f);
    }

    // ----- fire and smoke -----

    void Wrecks(float t, float seconds)
    {
        foreach (var wreck in _wrecks)
        {
            float age = _player.Beat - wreck.Beat + (_player.AtEnd ? 1 : t) - 0.55f;
            // What becomes of an enemy out of sight nobody knows.
            if (age < 0 || _player.Unseen(wreck.Group, wreck.Beat))
                continue;
            GroundGroupFrame a = _clash.Frames[wreck.Beat][wreck.Group], b = _clash.Frames[wreck.Beat + 1][wreck.Group];
            var view = _clash.Groups[wreck.Group];
            var ahead = Way(GroundClashPlayer.Turn(a.FacingDeg, b.FacingDeg, 0.55));
            var apart = Vector2.Lerp(Apart(wreck.Beat)[wreck.Group], Apart(wreck.Beat + 1)[wreck.Group], 0.55f);
            var at = Vector2.Lerp(new Vector2((float)a.XM, (float)a.YM), new Vector2((float)b.XM, (float)b.YM), 0.55f) + apart + Off(wreck.Group, wreck.Figure % 4, Figures(view.Kind, view.Members, view.Members), ahead);
            var foot = _relief.On(at.X, at.Y);
            var up = Vector3.Normalize(_relief.Normal(at.X, at.Y, 3 * _size) + 1.2f * Vector3.UnitZ);
            var left = Vector3.Normalize(Vector3.Cross(up, new Vector3(ahead, 0)));
            var model = view.Kind == GroundUnitKind.Armour ? GroundModel3D.Wreck : ModelOf(wreck.Group);
            var figure = new Figure(model, foot, Vector3.Cross(left, up) * _size, left * _size, up * _size, 0.6f - 1.2f * GroundRelief.Chance(wreck.Group, wreck.Beat));
            Burns(figure, age, seconds, wreck.Group, wreck.Beat, wreck.Figure);
        }
    }

    /// <summary>A wreck: a burst when it is made, then it burns for a while, and smokes for longer.</summary>
    /// <param name="age">In beats.</param>
    void Burns(in Figure figure, float age, float seconds, int group, int beat, int number)
    {
        var foot = figure.Foot;
        Disc(foot, 4.5f * _size, new Vector4(0.02f, 0.02f, 0.02f, 0.6f), 8);
        foreach (var face in figure.Model.Faces)
            _raster.Solid(figure.Point(face.A, face.Turns), figure.Point(face.B, face.Turns), figure.Point(face.C, face.Turns), GroundModel3D.Colour(GroundPaint.Burnt, default) * (0.8f + GroundRelief.Light(Vector3.Normalize(figure.Way(face.Normal)))));

        if (age < 0.3f)
            Burst(foot + new Vector3(0, 0, 2 * _size), age / 0.3f, 6 * _size, group * 31 + beat, false);
        float burns = Math.Clamp(1 - age / 5, 0, 1), smokes = Math.Clamp(1.2f - age / 12, 0, 1);
        if (burns > 0)
            _raster.Glow(foot + new Vector3(0, 0, 2.2f * _size), 5 * _size, 4, new Vector4(1, 0.42f, 0.10f, burns * (0.75f + 0.25f * MathF.Sin(seconds * 11 + group))));
        for (int i = 0; i < 9 && smokes > 0; i++)
        {
            float rise = (seconds * 0.13f + i / 9f + GroundRelief.Chance(group, number)) % 1;
            var puff = foot + new Vector3(9 * rise * rise, 4 * rise * rise, 2.5f + 22 * rise) * _size;
            _raster.Cloud(puff, (1.6f + 4.2f * rise) * _size, new Vector4(0.13f, 0.12f, 0.12f, 0.6f * smokes * MathF.Min(1, rise * 8) * (1 - rise)), GroundRelief.Chance(i, group));
        }
    }

    // ----- aircraft -----

    static GroundModel3D ModelOf(GroundClashAirView air) => air.Lift switch
    {
        GroundLift.Rotors => GroundModel3D.Rotorcraft,
        GroundLift.Thrusters => GroundModel3D.Gunship,
        _ => air.Role switch { GroundAirRole.Fighter => GroundModel3D.Fighter, GroundAirRole.Recon => GroundModel3D.ScoutJet, _ => GroundModel3D.Jet },
    };

    Vector2 Objective => new((float)_clash.ObjectiveXM, (float)_clash.ObjectiveYM);

    /// <summary>The aircraft in the last picture: each sortie by its place in the clash, with those of it that are in the air.</summary>
    internal List<(int Sortie, Figure Figure)> Aircraft { get; } = new();

    /// <summary>
    /// The sorties that are over the field. Unlike the shots on the ground they go with the playhead even while it rests, as the aircraft and what they fire
    /// have to stay together.
    /// </summary>
    /// <param name="t">The playhead's place in the beat.</param>
    void Sorties(float t, float seconds, int? yourSide)
    {
        for (int s = 0; s < _clash.Sorties.Count; s++)
        {
            var sortie = _clash.Sorties[s];
            if (_player.Beat < sortie.Beat || _player.Beat > sortie.EndBeat)
                continue;
            var air = _clash.Air[sortie.Air];
            var bright = GroundSymbols.Side(air.Side, yourSide);
            var model = ModelOf(air);
            Vector3? lead = null;
            if (sortie.Loiters)
                Trail(sortie, air, bright);
            for (int i = 0; i < sortie.Aircraft; i++)
            {
                if (GroundAir3D.At(_relief, sortie, air.Lift, Objective, _player.At, i, _size) is not { } craft)
                    continue;
                var figure = new Figure(model, craft.At, craft.Ahead * _size, Vector3.Cross(craft.Up, craft.Ahead) * _size, craft.Up * _size, air.Lift == GroundLift.Rotors ? seconds * 23 % MathF.Tau : 0);
                Aircraft.Add((s, figure));
                // Its shadow, fainter the higher it flies, and for the first a line down to it, that shows how high that is.
                float over = craft.At.Z - _relief.HeightAt(craft.At.X, craft.At.Y);
                if (craft.At.X >= 0 && craft.At.X <= _relief.LengthM && craft.At.Y >= 0 && craft.At.Y <= _relief.WidthM)
                {
                    Disc(craft.At, 5 * _size, new Vector4(0, 0, 0, Math.Clamp(0.5f - over / 2500, 0.18f, 0.45f)), 10);
                    if (lead == null && craft.Fall < 0)
                        _raster.Line(craft.At, craft.At with { Z = craft.At.Z - over }, bright with { W = 0.45f }, bright with { W = 0.1f }, 1.2f);
                }
                lead ??= craft.At;
                Model(figure, Rgb(bright) * Rgb(bright) * 0.95f, 1);
                Vector3 tail = figure.Point(new Vector3(-5.2f, 0, 0));
                if (craft.Fall >= 0)
                {
                    // It burns on its way down.
                    _raster.Glow(craft.At, 5 * _size, 7, new Vector4(1, 0.5f, 0.15f, 0.9f));
                    for (int puff = 1; puff < 9; puff++)
                        if (GroundAir3D.At(_relief, sortie, air.Lift, Objective, _player.At - 0.012 * puff, i, _size) is { } was)
                            _raster.Cloud(was.At, (1.4f + 0.35f * puff) * _size, new Vector4(0.12f, 0.11f, 0.11f, 0.7f * (1 - puff / 9f)), GroundRelief.Chance(puff, i));
                }
                else if (air.Lift == GroundLift.Wings)
                    _raster.Line(tail - craft.Ahead * 26 * _size, tail, new Vector4(1, 1, 1, 0), new Vector4(1, 1, 1, 0.45f), 2.2f);
                else if (air.Lift == GroundLift.Thrusters)
                    foreach (var (x, y) in new[] { (-2.6f, -2f), (-2.6f, 2f), (1.6f, -2f), (1.6f, 2f) })
                        _raster.Line(figure.Point(new Vector3(x, y, -0.9f)), figure.Point(new Vector3(x - 0.6f, y, -4.4f)), new Vector4(0.6f, 0.85f, 1, 0.9f), new Vector4(0.5f, 0.7f, 1, 0), 3);
            }
            if (lead is { } first)
            {
                string fights = sortie.Fights.Any(f => f.Beat == _player.Beat) ? $", fights {_clash.Air[sortie.Fights.First(f => f.Beat == _player.Beat).Other].Name}" : "";
                _notes.Add((first + new Vector3(0, 0, 6 * _size), $"{air.Name}, {GroundSymbols.RoleName(air.Role)}{(sortie.Path.Count > 0 ? ", " + GroundSymbols.BandName(sortie.Path[0].Band) : "")}{fights}"));
            }
            AntiAir(sortie, air.Lift, t);
            Dogfight(sortie, air.Lift, t);
            Finds(sortie, air, lead, bright);
            int lost = sortie.Lost.Count(l => l.Beat == _player.Beat);
            if (lost > 0 && t > GroundAir3D.Falls)
                _notes.Add((GroundAir3D.Down(_relief, sortie, sortie.Lost.TakeWhile(l => l.Beat < _player.Beat).Count(), _size) + new Vector3(0, 0, 12 * _size), lost == 1 ? "shot down" : $"{lost} shot down"));
            if (_player.Beat != sortie.EndBeat)
                continue;
            if (sortie.End == GroundSortieEnd.DrivenOff && t > GroundAir3D.Release && lead is { } turned)
                _notes.Add((turned + new Vector3(0, 0, 14 * _size), "driven off"));
            if (sortie.End == GroundSortieEnd.Attacked)
                AirAttack(sortie, air.Lift, t, yourSide);
        }
    }

    /// <summary>What the ground fires at a sortie in this beat.</summary>
    void AntiAir(GroundSortieView sortie, GroundLift lift, float t)
    {
        foreach (var fire in sortie.Fire)
        {
            if (fire.Beat != _player.Beat)
                continue;
            // Of an enemy who fires unseen only the bursts show.
            Placed? guns = _player.Unseen(fire.From, fire.Beat) ? null : _placed.GetValueOrDefault(fire.From);
            AtAircraft(sortie, lift, t, fire.Rounds, fire.Hits, fire.Missiles, fire.From * 53 + fire.Beat,
                (i, _) => guns == null ? null : guns.Figures.Count > 0 ? guns.Figures[i % guns.Figures.Count].Muzzle : guns.Foot + new Vector3(0, 0, 3 * _size));
        }
    }

    /// <summary>What a sortie fires at other aircraft in this beat.</summary>
    void Dogfight(GroundSortieView sortie, GroundLift lift, float t)
    {
        foreach (var fight in sortie.Fights)
        {
            if (fight.Beat != _player.Beat || _clash.Sorties.FirstOrDefault(s => s.Air == fight.Other && s.Beat <= fight.Beat && s.EndBeat >= fight.Beat) is not { } other)
                continue;
            var own = GroundAir3D.Targets(sortie, fight.Beat);
            AtAircraft(other, _clash.Air[fight.Other].Lift, t, fight.Rounds, fight.Hits, fight.Missiles, sortie.Air * 67 + fight.Beat,
                (i, at) => GroundAir3D.At(_relief, sortie, lift, Objective, fight.Beat + at, own[i % own.Count], _size)?.At);
        }
    }

    /// <summary>Fire at a sortie: streams of tracers, and missiles that follow it.</summary>
    /// <param name="gun">Where a round leaves from, by its number and when in the beat that is, or null when that is not to be seen.</param>
    void AtAircraft(GroundSortieView sortie, GroundLift lift, float t, int fired, int hit, bool missiles, int salt, Func<int, float, Vector3?> gun)
    {
        var targets = GroundAir3D.Targets(sortie, _player.Beat);
        Vector3? Mark(int i, float at) => GroundAir3D.At(_relief, sortie, lift, Objective, _player.Beat + at, targets[i % targets.Count], _size)?.At;
        int rounds = missiles ? Math.Clamp(fired, 1, 4) : 7;
        for (int i = 0; i < rounds; i++)
        {
            float leaves = missiles ? 0.10f + 0.05f * i : 0.14f + 0.045f * i, flies = missiles ? 0.22f : 0.05f, share = (t - leaves) / flies;
            bool hits = i < hit;
            if (share is >= 0 and < 1 && gun(i, leaves) is { } from && Mark(i, leaves + flies) is { } to)
            {
                if (!hits)
                    to += new Vector3(GroundRelief.Chance(salt, i) - 0.5f, GroundRelief.Chance(salt, i + 9) - 0.5f, GroundRelief.Chance(salt, i + 18) - 0.2f) * 26 * _size;
                Vector3 On(float at) => Vector3.Lerp(from, to, at) + new Vector3(0, 0, missiles ? 260 * at * (1 - at) : 0);
                int parts = missiles ? 12 : 3;
                float tail = missiles ? 0.7f : 0.3f;
                for (int part = 0; part < parts; part++)
                {
                    float a = MathF.Max(0, share - tail * (part + 1) / parts), b = MathF.Max(0, share - tail * part / parts), left = 1 - (float)part / parts;
                    var colour = missiles ? new Vector4(0.95f, 0.95f, 0.92f, 0.8f) : new Vector4(1, 0.85f, 0.35f, 0.95f);
                    if (b > a)
                        _raster.Line(On(a), On(b), colour with { W = colour.W * (left - 1f / parts) }, colour with { W = colour.W * left }, missiles ? 3.4f : 2.2f);
                }
                _raster.Glow(On(share), 1.2f * _size, missiles ? 8 : 4, new Vector4(1, 0.8f, 0.45f, 1));
                if (share < 0.3f)
                    _raster.Glow(from, 3 * _size, 9, new Vector4(1, 0.75f, 0.35f, 1 - share / 0.3f));
            }
            float burst = (t - leaves - flies) / 0.12f;
            if (burst is >= 0 and < 1 && (hits || missiles) && Mark(i, leaves + flies) is { } there)
            {
                _raster.Glow(there, (hits ? 6 : 3) * _size, 8, new Vector4(1, 0.65f, 0.25f, 1 - burst));
                _raster.Cloud(there, (2 + 4 * burst) * _size, new Vector4(0.25f, 0.24f, 0.24f, 0.7f * (1 - burst)), GroundRelief.Chance(salt, i));
            }
        }
    }

    /// <summary>The way that one that circles has just flown.</summary>
    void Trail(GroundSortieView sortie, GroundClashAirView air, Vector4 colour)
    {
        const int parts = 32;
        double from = Math.Max(sortie.Beat, _player.At - 1.5);
        Vector3 At(int i) => GroundAir3D.Lead(_relief, sortie, air.Lift, Objective, from + (_player.At - from) * i / parts);
        for (int i = 0; i < parts; i++)
            _raster.Line(At(i), At(i + 1), colour with { W = 0.45f * i / parts }, colour with { W = 0.45f * (i + 1) / parts }, 1.6f);
    }

    /// <summary>Lines from one's own scouts to the enemies that they have just found.</summary>
    void Finds(GroundSortieView sortie, GroundClashAirView air, Vector3? from, Vector4 colour)
    {
        if (from is not { } scout || _player.SeenBy is { } side && side != air.Side)
            return;
        int number = 0;
        foreach (var find in sortie.Found)
            if (find.Beat == _player.Beat && _placed.TryGetValue(find.Group, out var found))
            {
                _raster.Line(scout, found.Top, colour with { W = 0.15f }, colour with { W = 0.8f }, 1.6f);
                Ring(found.Foot, found.RadiusM + 3 * _size, found.RadiusM + 4 * _size, new Vector4(1, 0.92f, 0.45f, 0.9f), 32);
                number++;
            }
        if (number > 0)
            _notes.Add((scout - new Vector3(0, 0, 10 * _size), $"finds {number} {(number == 1 ? "enemy group" : "enemy groups")}"));
    }

    /// <summary>What a sortie lets go of at the end of its run in, and what that does.</summary>
    void AirAttack(GroundSortieView sortie, GroundLift lift, float t, int? yourSide)
    {
        var there = _relief.On((float)sortie.XM, (float)sortie.YM);
        Directs(sortie.Observer, sortie.AirObserver, there, yourSide);
        // Those who are left let go of it.
        int left = Math.Max(1, sortie.Aircraft - sortie.Lost.Count), salt = sortie.Air * 41 + sortie.EndBeat;
        var target = _placed.GetValueOrDefault(sortie.Target);
        Vector3 On(int i) => target is { Figures.Count: > 0 } ? target.Figures[i % target.Figures.Count].Middle : there;
        foreach (var attack in sortie.Attacks)
        {
            bool aimed = attack.Weapon is GroundAirWeapon.Cannon or GroundAirWeapon.Missiles;
            int rounds = attack.Weapon == GroundAirWeapon.Cannon ? 14 : attack.Weapon == GroundAirWeapon.Missiles ? Math.Clamp(attack.Rounds, 1, 8) : Math.Min(attack.Landed.Count, 40);
            float flies = attack.Weapon switch { GroundAirWeapon.Cannon => 0.05f, GroundAirWeapon.Rockets => 0.08f, GroundAirWeapon.Missiles => 0.18f, _ => 0.16f };
            for (int i = 0; i < rounds; i++)
            {
                float leaves = GroundAir3D.Release - 0.10f + 0.12f * i / rounds, share = (t - leaves) / flies, burst = (t - leaves - flies) / 0.24f;
                Vector3 to = aimed ? On(i) : _relief.On((float)attack.Landed[i].XM, (float)attack.Landed[i].YM);
                bool hits = !aimed || i < attack.Hits;
                if (!hits)
                {
                    float turn = GroundRelief.Chance(salt, i) * MathF.Tau, off = (5 + 8 * GroundRelief.Chance(salt, i + 20)) * _size;
                    to = _relief.On(to.X + off * MathF.Cos(turn), to.Y + off * MathF.Sin(turn));
                }
                if (share is >= 0 and < 1 && GroundAir3D.At(_relief, sortie, lift, Objective, sortie.EndBeat + leaves, i % left, _size) is { } from)
                {
                    // Bombs fall, and the rest flies straight.
                    Vector3 At(float s) => attack.Weapon == GroundAirWeapon.Bombs ? Vector3.Lerp(from.At, to, s) with { Z = from.At.Z + (to.Z - from.At.Z) * s * s } : Vector3.Lerp(from.At, to, s);
                    float tail = MathF.Max(0, share - (attack.Weapon == GroundAirWeapon.Missiles ? 0.6f : 0.22f));
                    var colour = attack.Weapon == GroundAirWeapon.Bombs ? new Vector4(0.2f, 0.2f, 0.2f, 0.9f) : new Vector4(1, 0.9f, 0.55f, 1);
                    _raster.Line(At(tail), At(share), colour with { W = 0 }, colour, attack.Weapon == GroundAirWeapon.Cannon ? 2 : 3.2f);
                    if (attack.Weapon != GroundAirWeapon.Bombs)
                        _raster.Glow(At(share), 1.1f * _size, 6, colour);
                }
                if (burst is >= 0 and < 1)
                    if (attack.Weapon == GroundAirWeapon.Cannon && !hits)
                        _raster.Cloud(to + new Vector3(0, 0, _size * burst), (0.8f + 1.6f * burst) * _size, new Vector4(0.55f, 0.47f, 0.36f, 0.6f * (1 - burst)), 0.3f);
                    else
                        Burst(to, burst, attack.Weapon == GroundAirWeapon.Cannon ? 3 * _size : MathF.Max((float)attack.LethalRadiusM, 5 * _size), salt + i, false);
            }
        }
    }

    /// <summary>The aircraft that lie on the ground.</summary>
    void Crashes(float t, float seconds)
    {
        foreach (var sortie in _clash.Sorties)
            for (int i = 0; i < sortie.Lost.Count; i++)
            {
                float age = _player.Beat - sortie.Lost[i].Beat + (_player.AtEnd ? 1 : t) - GroundAir3D.Falls - GroundAir3D.FallsFor - 0.04f * i;
                if (age < 0)
                    continue;
                var foot = GroundAir3D.Down(_relief, sortie, i, _size);
                float turn = GroundRelief.Chance(sortie.Air, i) * MathF.Tau;
                Vector3 up = _relief.Normal(foot.X, foot.Y, 3 * _size), left = Vector3.Normalize(Vector3.Cross(up, new Vector3(MathF.Cos(turn), MathF.Sin(turn), 0)));
                Burns(new Figure(ModelOf(_clash.Air[sortie.Air]), foot, Vector3.Cross(left, up) * _size, left * _size, up * _size, 0.4f), age, seconds, sortie.Air + 60, sortie.Lost[i].Beat, i);
            }
    }

    void Clouds(float[] smoke, float seconds)
    {
        float cellM = (float)_clash.Map.CellM;
        for (int cell = 0; cell < smoke.Length; cell++)
        {
            float thick = smoke[cell];
            if (thick < 0.02f)
                continue;
            for (int i = 0; i < (thick > 0.35f ? 3 : 2); i++)
            {
                float swing = seconds * 0.25f + GroundRelief.Chance(cell, i) * 20;
                var at = new Vector2(cell % _clash.Map.Columns + 0.15f + 0.7f * GroundRelief.Chance(cell, 100 + i), cell / _clash.Map.Columns + 0.15f + 0.7f * GroundRelief.Chance(cell, 110 + i)) * cellM + 5 * new Vector2(MathF.Sin(swing), MathF.Cos(swing));
                float radius = cellM * (0.75f + 0.35f * GroundRelief.Chance(cell, 120 + i));
                _raster.Cloud(_relief.On(at.X, at.Y, radius * 0.35f + i * 0.45f * cellM * (0.4f + thick)), radius, new Vector4(0.80f, 0.81f, 0.83f, 0.10f + 0.52f * MathF.Min(1, thick)), GroundRelief.Chance(cell, 130 + i));
            }
        }
    }

    /// <summary>How thick the smoke is along a line, stretch by stretch.</summary>
    float[] Along(float[] smoke, Vector3 from, Vector3 to, int stretches)
    {
        var thick = new float[stretches];
        for (int i = 0; i < stretches; i++)
        {
            var at = Vector3.Lerp(from, to, (i + 0.5f) / stretches);
            thick[i] = smoke[CellAt(at.X, at.Y)];
        }
        return thick;
    }

    void Fire(float t, float[] smoke)
    {
        foreach (var fire in _clash.Fire)
        {
            if (fire.Beat != _player.Beat || !_placed.TryGetValue(fire.To, out var target))
                continue;
            // Of an enemy who fires unseen only the hits show.
            Placed? shooter = _player.Unseen(fire.From, fire.Beat) ? null : _placed.GetValueOrDefault(fire.From);
            Vector3 Aim(int i) => target.Figures.Count > 0 ? target.Figures[i % target.Figures.Count].Middle : target.Foot + new Vector3(0, 0, _size);
            Vector3 Gun(int i) => shooter!.Figures.Count > 0 ? shooter.Figures[i % shooter.Figures.Count].Muzzle : shooter.Foot + new Vector3(0, 0, 2 * _size);
            int salt = fire.From * 97 + fire.To * 13 + fire.Beat;
            if (fire.BeamShare is { } share)
            {
                if (shooter != null)
                    Beam(Gun(0), Aim(0), smoke, (float)share, GroundShots3D.Pulse(t, salt), fire.Hits > 0);
                continue;
            }
            var path = fire.FromAbove ? GroundPath.Dive : GroundPath.Flat;
            int rounds = Math.Clamp(fire.Rounds, 1, fire.FromAbove ? 4 : 5), hits = Math.Min(rounds, fire.Hits);
            for (int i = 0; i < rounds; i++)
            {
                var to = Aim(i);
                bool hit = i < hits;
                if (!hit)
                {
                    // A miss goes into the ground close by.
                    float turn = GroundRelief.Chance(salt, i + 40) * MathF.Tau, off = (6 + 7 * GroundRelief.Chance(salt, i + 50)) * _size;
                    to = _relief.On(to.X + off * MathF.Cos(turn), to.Y + off * MathF.Sin(turn), 1);
                }
                var (flight, burst) = GroundShots3D.Phase(path, i, rounds, salt, t);
                if (shooter != null && flight >= 0)
                    Round(path, Gun(i), to, flight, new Vector4(1, 0.90f, 0.50f, 1));
                if (burst >= 0 && (hit || shooter != null))
                    if (hit)
                        Burst(to, burst, (fire.FromAbove ? 6 : 4) * _size, salt + i, false);
                    else
                        _raster.Cloud(to + new Vector3(0, 0, 1.5f * _size * burst), (1 + 2 * burst) * _size, new Vector4(0.55f, 0.47f, 0.36f, 0.6f * (1 - burst)), 0.3f);
            }
        }
    }

    /// <summary>What is left of the beam at each place on its way shows in how bright it is.</summary>
    void Beam(Vector3 from, Vector3 to, float[] smoke, float share, float pulse, bool hits)
    {
        if (pulse <= 0)
            return;
        const int stretches = 32;
        var thick = Along(smoke, from, to, stretches);
        var left = GroundShots3D.BeamLeft(thick, share);
        for (int i = 0; i < stretches; i++)
        {
            Vector3 a = Vector3.Lerp(from, to, (float)i / stretches), b = Vector3.Lerp(from, to, (i + 1f) / stretches);
            float bright = pulse * left[i], after = pulse * left[i + 1];
            _raster.Line(a, b, new Vector4(1, 0.10f, 0.12f, 0.45f * bright), new Vector4(1, 0.10f, 0.12f, 0.45f * after), 7);
            _raster.Line(a, b, new Vector4(1, 0.45f, 0.42f, bright), new Vector4(1, 0.45f, 0.42f, after), 2.4f);
            // The light that the smoke takes out of the beam lights the smoke.
            if (thick[i] > 0.02f)
                _raster.Glow(a, 30, 5, new Vector4(1, 0.12f, 0.10f, MathF.Min(0.6f, 6 * (bright - after))));
        }
        _raster.Glow(from, 1.6f * _size, 8, new Vector4(1, 0.30f, 0.25f, 0.9f * pulse));
        _raster.Glow(to, 2.6f * _size, hits ? 13 : 6, new Vector4(1, 0.45f, 0.25f, pulse * share * (hits ? 1 : 0.4f)));
    }

    /// <summary>A round on its way, with its trail, and the flash where it was fired.</summary>
    void Round(GroundPath path, Vector3 from, Vector3 to, float flight, Vector4 colour)
    {
        bool missile = path is GroundPath.Dive or GroundPath.RoofFromOrbit or GroundPath.BunkerFromOrbit;
        float tail = path switch { GroundPath.Flat => 0.16f, GroundPath.Lobbed => 0.13f, GroundPath.Dive => 0.6f, _ => 0.4f };
        int parts = path == GroundPath.Flat ? 2 : 14;
        for (int i = 0; i < parts; i++)
        {
            float a = MathF.Max(0, flight - tail * (i + 1) / parts), b = MathF.Max(0, flight - tail * i / parts), left = 1 - (float)i / parts;
            if (b <= a)
                continue;
            Vector3 pa = GroundShots3D.At(path, from, to, a), pb = GroundShots3D.At(path, from, to, b);
            _raster.Line(pa, pb, colour with { W = 0.85f * (left - 1f / parts) }, colour with { W = 0.85f * left }, missile ? 3.2f : 2.4f);
        }
        var head = GroundShots3D.At(path, from, to, flight);
        _raster.Glow(head, 1.2f * _size, missile ? 8 : path == GroundPath.Lobbed ? 6 : 5, colour);
        if (flight < 0.3f && path is GroundPath.Flat or GroundPath.Lobbed or GroundPath.Dive)
        {
            float flash = Math.Clamp(1 - flight / 0.3f, 0, 1);
            _raster.Glow(from, 3 * _size, 11, new Vector4(1, 0.75f, 0.35f, flash));
            _raster.Cloud(from, (1 + 5 * flight) * _size, new Vector4(0.7f, 0.68f, 0.64f, 0.4f * flash), 0.6f);
        }
    }

    /// <summary>A burst: a flash, sparks and dust; one that goes deep throws up a pillar of earth instead.</summary>
    void Burst(Vector3 at, float share, float size, int salt, bool deep)
    {
        float left = 1 - share;
        if (share < 0.5f)
            _raster.Glow(at, size * (0.9f + 1.4f * share), 9, new Vector4(1, 0.62f, 0.24f, 1 - 2 * share));
        for (int i = 0; i < 9; i++)
        {
            float turn = GroundRelief.Chance(salt, i) * MathF.Tau, out_ = (0.7f + 0.9f * GroundRelief.Chance(salt, i + 10)) * size;
            Vector3 Spark(float s) => at + new Vector3(MathF.Cos(turn) * out_ * s, MathF.Sin(turn) * out_ * s, out_ * (2.2f * s - 2.4f * s * s));
            float to = MathF.Min(1, share * 1.6f), from = MathF.Max(0, to - 0.22f);
            if (share < 0.6f)
                _raster.Line(Spark(from), Spark(to), new Vector4(1, 0.5f, 0.15f, 0), new Vector4(1, 0.85f, 0.45f, 1 - share / 0.6f), 1.8f);
        }
        int puffs = deep ? 9 : 4;
        for (int i = 0; i < puffs; i++)
        {
            float turn = GroundRelief.Chance(salt, i + 20) * MathF.Tau, high = deep ? 3.6f * size * MathF.Sqrt(share) * (i + 0.5f) / puffs : size * (0.3f + 0.8f * share);
            float off = size * (deep ? 0.18f : 0.5f * share + 0.1f);
            _raster.Cloud(at + new Vector3(off * MathF.Cos(turn), off * MathF.Sin(turn), high), size * (deep ? 0.55f + 0.4f * share : 0.45f + 0.7f * share), new Vector4(0.42f, 0.35f, 0.27f, 0.72f * left), GroundRelief.Chance(salt, i + 30));
        }
    }

    /// <summary>A broken line from a forward observer on the ground, or a scout in the air, to where the fire falls that it directs, if one's own side knows of it.</summary>
    void Directs(int observer, int airObserver, Vector3 to, int? yourSide)
    {
        Vector3 from;
        int side;
        if (observer >= 0 && !_player.IsEnemy(observer) && _placed.TryGetValue(observer, out var by))
            (from, side) = (by.Top, _clash.Groups[observer].Side);
        else if (airObserver >= 0 && (_player.SeenBy ?? _clash.Air[airObserver].Side) == _clash.Air[airObserver].Side && Aircraft.Any(a => _clash.Sorties[a.Sortie].Air == airObserver))
            (from, side) = (Aircraft.First(a => _clash.Sorties[a.Sortie].Air == airObserver).Figure.Foot, _clash.Air[airObserver].Side);
        else
            return;
        var colour = GroundSymbols.Side(side, yourSide) with { W = 0.75f };
        int parts = (int)Math.Clamp(Vector3.Distance(from, to) / (6 * _size), 4, 60);
        for (int i = 0; i < parts; i++)
            _raster.Line(Vector3.Lerp(from, to, (float)i / parts), Vector3.Lerp(from, to, (i + 0.5f) / parts), colour, colour, 1.6f);
    }

    void Shelling(float t, int? yourSide)
    {
        foreach (var fire in _clash.Shelling)
        {
            if (fire.Beat != _player.Beat || fire.Landed.Count == 0)
                continue;
            // Of an enemy who fires unseen only the bursts show.
            Placed? guns = _player.Unseen(fire.From, fire.Beat) ? null : _placed.GetValueOrDefault(fire.From);
            var colour = Vector4.Lerp(GroundSymbols.Side(_clash.Groups[fire.From].Side, yourSide), new Vector4(1, 0.92f, 0.55f, 1), 0.5f);
            int salt = fire.From * 71 + fire.Beat;
            Vector2 sum = Vector2.Zero;
            for (int i = 0; i < fire.Landed.Count; i++)
            {
                var to = _relief.On((float)fire.Landed[i].XM, (float)fire.Landed[i].YM);
                sum += new Vector2(to.X, to.Y);
                var (flight, burst) = GroundShots3D.Phase(GroundPath.Lobbed, i, fire.Landed.Count, salt, t);
                if (guns != null)
                {
                    var from = guns.Figures.Count > 0 ? guns.Figures[i % guns.Figures.Count].Muzzle : guns.Foot;
                    // The whole arc, faint, for one of the shells.
                    if (i == 0)
                        for (int part = 0; part < 28; part++)
                            _raster.Line(GroundShots3D.At(GroundPath.Lobbed, from, to, part / 28f), GroundShots3D.At(GroundPath.Lobbed, from, to, (part + 1) / 28f), colour with { W = 0.28f }, colour with { W = 0.28f }, 1.5f);
                    if (flight >= 0)
                        Round(GroundPath.Lobbed, from, to, flight, colour);
                }
                if (burst >= 0)
                    Burst(to, burst, MathF.Max((float)fire.LethalRadiusM, 4.5f * _size), salt + i, false);
            }
            var middle = sum / fire.Landed.Count;
            Directs(fire.Observer, fire.AirObserver, _relief.On(middle.X, middle.Y), yourSide);
        }
    }

    void Strikes(float t, int? yourSide)
    {
        int number = 0;
        foreach (var strike in _clash.Strikes)
        {
            if (strike.Beat != _player.Beat)
                continue;
            var path = GroundShots3D.PathOf(strike.Profile);
            var to = _relief.On((float)strike.XM, (float)strike.YM);
            var (flight, burst) = GroundShots3D.Phase(path, number++ % 4, 4, strike.Beat, t);
            Directs(strike.Observer, strike.AirObserver, to, yourSide);
            var colour = path switch { GroundPath.RoofFromOrbit => new Vector4(1, 0.55f, 0.95f, 1), GroundPath.BunkerFromOrbit => new Vector4(0.45f, 0.95f, 1, 1), _ => new Vector4(1, 0.80f, 0.45f, 1) };
            if (flight >= 0)
                Round(path, to, to, flight, colour);
            float size = MathF.Max((float)strike.LethalRadiusM, 7 * _size);
            if (burst >= 0)
            {
                Burst(to, burst, size, strike.Beat * 7 + number, path == GroundPath.BunkerFromOrbit);
                float wave = MathF.Max(size, (float)strike.SuppressionRadiusM) * MathF.Sqrt(burst);
                Ring(to, 0.86f * wave, wave, new Vector4(1, 0.80f, 0.45f, 0.6f * (1 - burst)), 32);
            }
            if (path != GroundPath.Slant)
                _notes.Add((to + new Vector3(0, 0, 12 * _size), path == GroundPath.RoofFromOrbit ? "top attack" : "bunker buster"));
        }
    }

    // ----- picking -----

    /// <summary>The group under a place in the picture, or -1: of several the one whose middle is nearest to it.</summary>
    public int GroupAt(Vector2 at)
    {
        int over = -1;
        float nearest = 1;
        foreach (var (index, group) in _placed)
        {
            var middle = (group.Foot + group.Top) / 2;
            if (!Camera.Project(middle, out var p, out float depth))
                continue;
            float reach = MathF.Max(16, 0.75f * group.RadiusM * Camera.Focal / depth), off = Vector2.Distance(p, at) / reach;
            if (off < nearest)
                (over, nearest) = (index, off);
        }
        return over;
    }

    /// <summary>Where the fighting of a beat is, or the objective when nothing is fired in it.</summary>
    public Vector2 Action(int beat)
    {
        var hit = _clash.Fire.Where(f => f.Beat == beat && _placed.ContainsKey(f.To)).OrderByDescending(f => f.Hits).Select(f => _placed[f.To].Foot).ToList();
        // An air attack before anything else, and then where an aircraft comes down.
        if (_clash.Sorties.FirstOrDefault(s => s.EndBeat == beat && s.End == GroundSortieEnd.Attacked) is { } sortie)
            return new Vector2((float)sortie.XM, (float)sortie.YM);
        if (_clash.Sorties.SelectMany(s => s.Lost).FirstOrDefault(l => l.Beat == beat) is { } lost)
            return Vector2.Clamp(new Vector2((float)lost.XM, (float)lost.YM), Vector2.Zero, new Vector2(_relief.LengthM, _relief.WidthM));
        return hit.Count > 0 ? new Vector2(hit[0].X, hit[0].Y) : new Vector2((float)_clash.ObjectiveXM, (float)_clash.ObjectiveYM);
    }
}
