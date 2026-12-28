using System;
using System.Numerics;

namespace Pulsar4X.Client;

/// <summary>What the 3D pictures of a battle in the open (<see cref="GroundScene3D"/>) and of a fight inside (<see cref="InteriorScene3D"/>) are both made of: figures, marks on the ground, rounds, beams and bursts.</summary>
internal abstract class GroundPainter3D
{
    /// <summary>A figure as it stands: its model's axes in metres on the ground, with its size in them.</summary>
    internal readonly record struct Figure(GroundModel3D Model, Vector3 Foot, Vector3 Ahead, Vector3 Left, Vector3 Up, float GunTurn)
    {
        readonly float _cos = MathF.Cos(GunTurn), _sin = MathF.Sin(GunTurn);

        public Vector3 Point(Vector3 p, bool turns = false) => Foot + Way(turns ? Turned(p - Model.Pivot) + Model.Pivot : p);
        public Vector3 Way(Vector3 v) => Ahead * v.X + Left * v.Y + Up * v.Z;
        public Vector3 Turned(Vector3 v) => new(v.X * _cos - v.Y * _sin, v.X * _sin + v.Y * _cos, v.Z);
        public Vector3 Muzzle => Point(Model.Muzzle, true);
        public Vector3 Middle => Point(new Vector3(0, 0, Model.HeightM * 0.6f));
    }

    protected readonly GroundRaster3D _raster;
    protected readonly GroundRelief _relief;
    /// <summary>How many times their true size vehicles are, and what fire does; soldiers are twice that.</summary>
    protected float _size;

    public GroundCamera3D Camera { get; }
    public GroundRelief Relief => _relief;
    public GroundRaster3D Picture => _raster;

    protected GroundPainter3D(GroundRelief relief, GroundRaster3D raster)
    {
        (_relief, _raster) = (relief, raster);
        Camera = new GroundCamera3D(relief);
    }

    protected static Vector3 Rgb(Vector4 c) => new(c.X, c.Y, c.Z);
    protected static Vector2 Way(double deg) => new((float)Math.Cos(deg * Math.PI / 180), (float)Math.Sin(deg * Math.PI / 180));
    protected static double Deg(Vector2 way) => Math.Atan2(way.Y, way.X) * 180 / Math.PI;

    /// <summary>A place on what one stands on there.</summary>
    protected virtual Vector3 On(float x, float y, float above) => _relief.On(x, y, above);

    protected void Model(in Figure figure, Vector3 side, float alpha)
    {
        foreach (var face in figure.Model.Faces)
        {
            Vector3 a = figure.Point(face.A, face.Turns), b = figure.Point(face.B, face.Turns), c = figure.Point(face.C, face.Turns);
            // Half of them look away, and need no colour.
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), Camera.Eye - a) <= 0)
                continue;
            var normal = Vector3.Normalize(figure.Way(face.Turns ? figure.Turned(face.Normal) : face.Normal));
            var colour = GroundModel3D.Colour(face.Paint, side);
            _raster.Solid(a, b, c, face.Paint == GroundPaint.Lens ? colour : colour * (GroundRelief.Light(normal) * 1.15f), alpha);
        }
    }

    // ----- marks on the ground -----

    protected void Disc(Vector3 at, float radius, Vector4 colour, int sides) => Ring(at, 0, radius, colour, sides);

    protected void Ring(Vector3 at, float inner, float outer, Vector4 colour, int sides)
    {
        Vector3 Rim(int i, float radius)
        {
            float angle = i * MathF.Tau / sides;
            return On(at.X + radius * MathF.Cos(angle), at.Y + radius * MathF.Sin(angle), 1);
        }
        Vector3 inside = Rim(0, inner), outside = Rim(0, outer);
        for (int i = 0; i < sides; i++)
        {
            Vector3 nextInside = inner > 0 ? Rim(i + 1, inner) : inside, nextOutside = Rim(i + 1, outer);
            _raster.Flat(inside, outside, nextOutside, colour);
            if (inner > 0)
                _raster.Flat(inside, nextOutside, nextInside, colour);
            (inside, outside) = (nextInside, nextOutside);
        }
    }

    /// <summary>A flag on a pole, that faces the camera.</summary>
    protected void Flag(Vector3 at, Vector3 colour)
    {
        float high = 9 * _size, wide = 0.15f * _size;
        void Both(Vector3 a, Vector3 b, Vector3 c, Vector3 paint)
        {
            _raster.Solid(a, b, c, paint);
            _raster.Solid(a, c, b, paint);
        }
        Vector3 right = Vector3.Normalize(Camera.Right with { Z = 0 }), top = at + new Vector3(0, 0, high);
        Both(at - right * wide, at + right * wide, top + right * wide, new(0.8f, 0.8f, 0.8f));
        Both(at - right * wide, top + right * wide, top - right * wide, new(0.8f, 0.8f, 0.8f));
        Both(top, top - new Vector3(0, 0, 0.36f * high), top - new Vector3(0, 0, 0.18f * high) + right * 0.5f * high, colour);
    }

    // ----- fire -----

    /// <summary>What is left of the beam at each place on its way shows in how bright it is.</summary>
    /// <param name="thick">How thick the smoke is in each stretch of it.</param>
    protected void Beam(Vector3 from, Vector3 to, float[] thick, float share, float pulse, bool hits)
    {
        if (pulse <= 0)
            return;
        int stretches = thick.Length;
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
    protected void Round(GroundPath path, Vector3 from, Vector3 to, float flight, Vector4 colour) => Round(path, share => GroundShots3D.At(path, from, to, share), from, flight, colour);

    /// <param name="at">Where it is when it has gone a share of its way.</param>
    /// <param name="from">Where the flash is.</param>
    protected void Round(GroundPath path, Func<float, Vector3> at, Vector3 from, float flight, Vector4 colour)
    {
        bool missile = path is GroundPath.Dive or GroundPath.RoofFromOrbit or GroundPath.BunkerFromOrbit;
        float tail = path switch { GroundPath.Flat => 0.16f, GroundPath.Lobbed => 0.13f, GroundPath.Dive => 0.6f, _ => 0.4f };
        int parts = path == GroundPath.Flat ? 2 : 14;
        for (int i = 0; i < parts; i++)
        {
            float a = MathF.Max(0, flight - tail * (i + 1) / parts), b = MathF.Max(0, flight - tail * i / parts), left = 1 - (float)i / parts;
            if (b <= a)
                continue;
            _raster.Line(at(a), at(b), colour with { W = 0.85f * (left - 1f / parts) }, colour with { W = 0.85f * left }, missile ? 3.2f : 2.4f);
        }
        _raster.Glow(at(flight), 1.2f * _size, missile ? 8 : path == GroundPath.Lobbed ? 6 : 5, colour);
        if (flight < 0.3f && path is GroundPath.Flat or GroundPath.Lobbed or GroundPath.Dive)
        {
            float flash = Math.Clamp(1 - flight / 0.3f, 0, 1);
            _raster.Glow(from, 3 * _size, 11, new Vector4(1, 0.75f, 0.35f, flash));
            _raster.Cloud(from, (1 + 5 * flight) * _size, new Vector4(0.7f, 0.68f, 0.64f, 0.4f * flash), 0.6f);
        }
    }

    /// <summary>A burst: a flash, sparks and dust; one that goes deep throws up a pillar of earth instead.</summary>
    protected void Burst(Vector3 at, float share, float size, int salt, bool deep)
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
}
