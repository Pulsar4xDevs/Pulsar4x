using System;
using System.Collections.Generic;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>What a face of a model is made of. Only the first two take the colour of the side.</summary>
internal enum GroundPaint : byte { Side, SideDark, Dark, Metal, Canvas, Skin, Glass, Lens, Burnt, Glow, Flame, Lamp, Keel, Brass, Rubber }

/// <summary>
/// A simple figure of a soldier, vehicle or gun, made of boxes: X is ahead, Y left and Z up, in metres, with its feet at 0. What is
/// <see cref="Face.Turns"/> goes round <see cref="Pivot"/> with the gun.
/// </summary>
internal sealed partial class GroundModel3D
{
    public readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, GroundPaint Paint, bool Turns);

    readonly List<Face> _faces = new();
    public List<Face> Faces => _faces;
    public Vector3 Pivot { get; private init; }
    /// <summary>Where the gun's muzzle is, or a point over the middle for what has none.</summary>
    public Vector3 Muzzle { get; private init; }
    public float HeightM { get; private init; }
    /// <summary>Its boxes have an underside, which nobody sees of what stands on the ground of a battle.</summary>
    bool SeenFromBelow { get; init; }

    public static readonly GroundModel3D Tank = MakeTank(GroundPaint.Side, GroundPaint.SideDark, 0), Wreck = MakeTank(GroundPaint.Burnt, GroundPaint.Burnt, 0.7f),
        Carrier = MakeCarrier(), Truck = MakeTruck(), AntiTankGun = MakeAntiTankGun(), Howitzer = MakeHowitzer(), Rifleman = MakeSoldier(null), PowerArmour = MakeTrooper(), Observer = MakeSoldier(GroundPaint.Glass),
        MissileTeam = MakeMissileTeam(), LaserTeam = MakeLaserTeam(), AntiAirGun = MakeAntiAir(false), AntiAirMissiles = MakeAntiAir(true), Jet = MakeJet(), Fighter = MakeFighter(false), ScoutJet = MakeFighter(true), Rotorcraft = MakeRotorcraft(), Gunship = MakeGunship(),
        // Its body is not of a piece, and GroundScene3D draws it.
        Sandworm = new() { HeightM = 14 }, PatrolBoat = MakePatrolBoat(), Gunboat = MakeGunboat(), Hovercraft = MakeHovercraft();

    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, GroundPaint paint, bool turns)
    {
        var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        _faces.Add(new Face(a, b, c, normal, paint, turns));
        _faces.Add(new Face(a, c, d, normal, paint, turns));
    }

    /// <summary>A box whose top can be shorter at the front and the back, and narrower: a hull with sloped sides.</summary>
    GroundModel3D Box(Vector3 min, Vector3 max, GroundPaint paint, bool turns = false, float front = 0, float back = 0, float sides = 0, GroundPaint? top = null)
    {
        Vector3 At(bool ahead, bool left, bool up) => new(ahead ? max.X - (up ? front : 0) : min.X + (up ? back : 0), left ? max.Y - (up ? sides : 0) : min.Y + (up ? sides : 0), up ? max.Z : min.Z);
        Quad(At(false, false, true), At(true, false, true), At(true, true, true), At(false, true, true), top ?? paint, turns);
        Quad(At(true, false, false), At(true, true, false), At(true, true, true), At(true, false, true), paint, turns);
        Quad(At(false, true, false), At(false, false, false), At(false, false, true), At(false, true, true), paint, turns);
        Quad(At(false, false, false), At(true, false, false), At(true, false, true), At(false, false, true), paint, turns);
        Quad(At(true, true, false), At(false, true, false), At(false, true, true), At(true, true, true), paint, turns);
        if (SeenFromBelow)
            Quad(At(false, true, false), At(true, true, false), At(true, false, false), At(false, false, false), paint, turns);
        return this;
    }

    /// <summary>A pole from one point to another.</summary>
    GroundModel3D Pole(Vector3 from, Vector3 to, float half, GroundPaint paint, bool turns = false)
    {
        var way = Vector3.Normalize(to - from);
        var across = Vector3.Normalize(Vector3.Cross(MathF.Abs(way.Z) > 0.9f ? Vector3.UnitX : Vector3.UnitZ, way)) * half;
        var up = Vector3.Cross(way, across);
        Vector3[] corners = { across + up, up - across, -across - up, across - up };
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = corners[i], b = corners[(i + 1) % 4];
            Quad(from + a, from + b, to + b, to + a, paint, turns);
        }
        Quad(to + corners[0], to + corners[1], to + corners[2], to + corners[3], paint, turns);
        return this;
    }

    /// <summary>A wheel across the way ahead.</summary>
    GroundModel3D Wheel(Vector3 middle, float radius, float wide)
    {
        const int sides = 8;
        Vector3 Rim(int i, float y) => middle + new Vector3(radius * MathF.Cos(i * MathF.Tau / sides), y, radius * MathF.Sin(i * MathF.Tau / sides));
        for (int i = 0; i < sides; i++)
        {
            Quad(Rim(i, wide), Rim(i + 1, wide), Rim(i + 1, -wide), Rim(i, -wide), GroundPaint.Dark, false);
            _faces.Add(new Face(middle + new Vector3(0, -wide, 0), Rim(i, -wide), Rim(i + 1, -wide), -Vector3.UnitY, GroundPaint.Dark, false));
            _faces.Add(new Face(middle + new Vector3(0, wide, 0), Rim(i + 1, wide), Rim(i, wide), Vector3.UnitY, GroundPaint.Dark, false));
        }
        return this;
    }

    /// <param name="droop">How far the gun of a wreck hangs down, metres.</param>
    static GroundModel3D MakeTank(GroundPaint body, GroundPaint dark, float droop) => new GroundModel3D { Pivot = new(-0.2f, 0, 0), Muzzle = new(5.6f, 0, 2.15f), HeightM = 3 }
        .Box(new(-3.4f, -1.8f, 0.05f), new(3.4f, -1.05f, 1.15f), body == GroundPaint.Burnt ? body : GroundPaint.Dark, front: 0.6f, back: 0.5f)
        .Box(new(-3.4f, 1.05f, 0.05f), new(3.4f, 1.8f, 1.15f), body == GroundPaint.Burnt ? body : GroundPaint.Dark, front: 0.6f, back: 0.5f)
        .Box(new(-3.3f, -1.75f, 1), new(3.5f, 1.75f, 1.6f), body, front: 1.5f, back: 0.3f, sides: 0.1f)
        .Box(new(-3.1f, -0.9f, 1.6f), new(-1.7f, 0.9f, 1.75f), dark)
        .Box(new(-1.8f, -1.35f, 1.6f), new(1.5f, 1.35f, 2.5f), dark, true, 0.8f, 0.4f, 0.35f, body)
        .Box(new(-0.9f, 0.1f, 2.5f), new(-0.1f, 0.8f, 2.8f), dark, true)
        .Pole(new(1.2f, 0, 2.1f), new(5.6f, 0, 2.15f - droop), 0.13f, body == GroundPaint.Burnt ? body : GroundPaint.Metal, true);

    /// <summary>A high box on tracks with a sloped nose, a small turret with a thin gun, and a ramp at the back.</summary>
    static GroundModel3D MakeCarrier() => new GroundModel3D { Pivot = new(0.5f, 0.3f, 0), Muzzle = new(3.1f, 0.3f, 2.55f), HeightM = 2.8f }
        .Box(new(-2.8f, -1.45f, 0.05f), new(2.8f, -0.95f, 1), GroundPaint.Dark, front: 0.6f, back: 0.4f)
        .Box(new(-2.8f, 0.95f, 0.05f), new(2.8f, 1.45f, 1), GroundPaint.Dark, front: 0.6f, back: 0.4f)
        .Box(new(-2.75f, -1.4f, 0.85f), new(3, 1.4f, 2.15f), GroundPaint.Side, front: 1.6f, back: 0.1f, sides: 0.15f)
        .Box(new(-2.85f, -0.9f, 0.5f), new(-2.7f, 0.9f, 2), GroundPaint.SideDark)
        .Box(new(-2.3f, -0.85f, 2.15f), new(-0.8f, 0.85f, 2.22f), GroundPaint.SideDark)
        .Box(new(-0.2f, -0.35f, 2.15f), new(1.2f, 0.95f, 2.75f), GroundPaint.SideDark, true, 0.4f, 0.25f, 0.2f, GroundPaint.Side)
        .Pole(new(1, 0.3f, 2.5f), new(3.1f, 0.3f, 2.55f), 0.06f, GroundPaint.Metal, true);

    static GroundModel3D MakeTruck() => new GroundModel3D { Muzzle = new(0, 0, 3), HeightM = 3 }
        .Box(new(-3.4f, -1.1f, 0.8f), new(3.2f, 1.1f, 1.05f), GroundPaint.Dark)
        .Box(new(1.3f, -1.15f, 1.05f), new(2.5f, 1.15f, 2.5f), GroundPaint.Side, front: 0.3f)
        .Box(new(1.9f, -1, 1.65f), new(2.62f, 1, 2.3f), GroundPaint.Glass, front: 0.2f)
        .Box(new(2.4f, -1, 0.9f), new(3.4f, 1, 1.65f), GroundPaint.Side, front: 0.15f)
        .Box(new(-3.5f, -1.2f, 1.05f), new(1.05f, 1.2f, 1.6f), GroundPaint.SideDark)
        .Box(new(-3.45f, -1.15f, 1.6f), new(1, 1.15f, 2.9f), GroundPaint.Canvas, sides: 0.4f)
        .Wheel(new(2.4f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(2.4f, -1.05f, 0.5f), 0.5f, 0.18f)
        .Wheel(new(-1.6f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(-1.6f, -1.05f, 0.5f), 0.5f, 0.18f)
        .Wheel(new(-2.8f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(-2.8f, -1.05f, 0.5f), 0.5f, 0.18f);

    /// <summary>A truck with twin guns that point up, or with a box of missiles, on a mount that turns.</summary>
    static GroundModel3D MakeAntiAir(bool missiles)
    {
        var truck = new GroundModel3D { Pivot = new(-1.4f, 0, 0), Muzzle = missiles ? new(0.6f, 0, 3.7f) : new(1.6f, 0, 3.9f), HeightM = 3.6f }
            .Box(new(-3.4f, -1.1f, 0.8f), new(3.2f, 1.1f, 1.2f), GroundPaint.Dark)
            .Box(new(1.3f, -1.15f, 1.2f), new(3.3f, 1.15f, 2.5f), GroundPaint.Side, front: 0.8f)
            .Box(new(-3.4f, -1.15f, 1.2f), new(1.1f, 1.15f, 1.5f), GroundPaint.SideDark)
            .Box(new(-2.1f, -0.7f, 1.5f), new(-0.7f, 0.7f, 2.3f), GroundPaint.SideDark, true, 0.2f, 0.2f, 0.1f, GroundPaint.Side)
            .Wheel(new(2.4f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(2.4f, -1.05f, 0.5f), 0.5f, 0.18f)
            .Wheel(new(-1.4f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(-1.4f, -1.05f, 0.5f), 0.5f, 0.18f)
            .Wheel(new(-2.7f, 1.05f, 0.5f), 0.5f, 0.18f).Wheel(new(-2.7f, -1.05f, 0.5f), 0.5f, 0.18f);
        foreach (float y in new[] { -0.55f, 0.55f })
            if (missiles)
                truck.Pole(new(-2.4f, y, 1.9f), new(0.6f, y, 3.7f), 0.4f, GroundPaint.Side, true);
            else
                truck.Pole(new(-1.4f, y, 2.1f), new(1.6f, y, 3.9f), 0.09f, GroundPaint.Metal, true);
        return truck;
    }

    // Aircraft have their middle at 0, and what turns are rotors.

    static GroundModel3D MakeJet() => new GroundModel3D { Muzzle = new(5.5f, 0, -0.4f), HeightM = 2.5f }
        .Box(new(-5, -0.7f, -0.7f), new(3.2f, 0.7f, 0.6f), GroundPaint.Side, back: 0.8f, sides: 0.2f)
        .Box(new(3.2f, -0.45f, -0.6f), new(6, 0.45f, 0.3f), GroundPaint.SideDark, front: 1.6f, sides: 0.15f)
        .Box(new(1.2f, -0.4f, 0.5f), new(3.2f, 0.4f, 1.1f), GroundPaint.Glass, front: 0.9f, back: 0.5f, sides: 0.1f)
        .Box(new(-1.6f, 0.6f, -0.15f), new(1.2f, 6, 0.1f), GroundPaint.Side, front: 0.6f).Box(new(-1.6f, -6, -0.15f), new(1.2f, -0.6f, 0.1f), GroundPaint.Side, front: 0.6f)
        .Box(new(-5.4f, 0.4f, 0), new(-3.8f, 2.4f, 0.18f), GroundPaint.SideDark, front: 0.5f).Box(new(-5.4f, -2.4f, 0), new(-3.8f, -0.4f, 0.18f), GroundPaint.SideDark, front: 0.5f)
        .Box(new(-5.5f, -0.1f, 0.4f), new(-3.4f, 0.1f, 2.4f), GroundPaint.SideDark, front: 1.3f)
        .Box(new(-0.9f, 2.4f, -0.7f), new(0.9f, 2.8f, -0.2f), GroundPaint.Metal).Box(new(-0.9f, -2.8f, -0.7f), new(0.9f, -2.4f, -0.2f), GroundPaint.Metal);

    /// <summary>A thin wing to both sides that is swept back.</summary>
    /// <param name="root">Its rear and front edge at the fuselage, and <paramref name="tip"/> at the ends.</param>
    GroundModel3D Wing((float Rear, float Front) root, (float Rear, float Front) tip, float from, float to, float z, GroundPaint paint)
    {
        foreach (int side in new[] { 1, -1 })
        {
            Vector3 a = new(root.Rear, side * from, z), b = new(root.Front, side * from, z), c = new(tip.Front, side * to, z), d = new(tip.Rear, side * to, z), under = new(0, 0, -0.12f);
            Quad(side > 0 ? a : d, side > 0 ? b : c, side > 0 ? c : b, side > 0 ? d : a, paint, false);
            Quad((side > 0 ? d : a) + under, (side > 0 ? c : b) + under, (side > 0 ? b : c) + under, (side > 0 ? a : d) + under, paint, false);
        }
        return this;
    }

    /// <summary>A slim jet with swept wings: with missiles under them, or with cameras in its belly.</summary>
    static GroundModel3D MakeFighter(bool scout)
    {
        var jet = new GroundModel3D { Muzzle = new(6.4f, 0, 0), HeightM = 2.8f }
            .Box(new(-5.6f, -0.65f, -0.55f), new(3, 0.65f, 0.6f), GroundPaint.Side, back: 0.3f, sides: 0.2f)
            .Box(new(3, -0.45f, -0.45f), new(7, 0.45f, 0.4f), GroundPaint.SideDark, front: 2.2f, sides: 0.15f)
            .Box(new(0.9f, -0.38f, 0.5f), new(3.4f, 0.38f, 1.1f), GroundPaint.Glass, front: 1.1f, back: 0.7f, sides: 0.12f)
            .Box(new(-5.9f, -0.5f, -0.4f), new(-5.6f, 0.5f, 0.45f), GroundPaint.Dark)
            .Wing((-3.2f, 1.8f), (-3.6f, -2.2f), 0.6f, 4.6f, -0.05f, GroundPaint.Side)
            .Wing((-5.8f, -4.2f), (-6.6f, -5.6f), 0.5f, 2.3f, 0.05f, GroundPaint.SideDark)
            .Box(new(-5.9f, -0.08f, 0.5f), new(-3.2f, 0.08f, 2.7f), GroundPaint.SideDark, front: 1.7f);
        if (scout)
            return jet.Box(new(-1.4f, -0.42f, -1.1f), new(1.6f, 0.42f, -0.5f), GroundPaint.Glass, front: -0.3f, back: -0.3f);
        foreach (int side in new[] { -1, 1 })
            jet.Pole(new(-2.2f, side * 2.6f, -0.45f), new(0.9f, side * 2.6f, -0.45f), 0.14f, GroundPaint.Metal).Pole(new(-3.2f, side * 4.6f, -0.1f), new(-0.4f, side * 4.6f, -0.1f), 0.12f, GroundPaint.Metal);
        return jet;
    }

    static GroundModel3D MakeRotorcraft() => new GroundModel3D { Muzzle = new(3.4f, 0, -1), HeightM = 3 }
        .Box(new(-2, -0.75f, -1), new(2.2f, 0.75f, 0.9f), GroundPaint.Side, front: 0.5f, back: 0.6f, sides: 0.15f)
        .Box(new(1.7f, -0.6f, -0.9f), new(3.3f, 0.6f, 0.5f), GroundPaint.Glass, front: 1.1f, sides: 0.15f)
        .Pole(new(-1.8f, 0, 0.4f), new(-6.2f, 0, 0.6f), 0.28f, GroundPaint.SideDark)
        .Box(new(-6.6f, -0.08f, 0.4f), new(-5.6f, 0.08f, 2), GroundPaint.Side, front: 0.4f)
        .Box(new(-0.6f, -2.2f, -0.3f), new(0.5f, 2.2f, -0.1f), GroundPaint.SideDark)
        .Box(new(-0.8f, 1.5f, -0.8f), new(0.9f, 2.1f, -0.3f), GroundPaint.Metal).Box(new(-0.8f, -2.1f, -0.8f), new(0.9f, -1.5f, -0.3f), GroundPaint.Metal)
        .Pole(new(0, 0, 0.8f), new(0, 0, 1.6f), 0.14f, GroundPaint.Metal)
        .Box(new(-5.6f, -0.18f, 1.55f), new(5.6f, 0.18f, 1.65f), GroundPaint.Dark, true).Box(new(-0.18f, -5.6f, 1.55f), new(0.18f, 5.6f, 1.65f), GroundPaint.Dark, true);

    static GroundModel3D MakeGunship()
    {
        var ship = new GroundModel3D { Muzzle = new(4.3f, 0, -0.8f), HeightM = 2.6f }
            .Box(new(-3.6f, -1.2f, -0.9f), new(2.6f, 1.2f, 1), GroundPaint.Side, front: 0.4f, back: 0.7f, sides: 0.3f)
            .Box(new(2.3f, -0.85f, -0.7f), new(4.2f, 0.85f, 0.7f), GroundPaint.Glass, front: 1.2f, sides: 0.2f);
        foreach (float x in new[] { -2.6f, 1.6f })
            foreach (float y in new[] { -2, 2 })
                ship.Box(new(x - 0.3f, MathF.Min(0, y), -0.1f), new(x + 0.3f, MathF.Max(0, y), 0.15f), GroundPaint.SideDark)
                    .Box(new(x - 0.7f, y - 0.6f, -0.9f), new(x + 0.7f, y + 0.6f, 0.7f), GroundPaint.SideDark, front: 0.2f, back: 0.2f, sides: 0.15f, top: GroundPaint.Metal);
        return ship;
    }

    static GroundModel3D MakeAntiTankGun() => new GroundModel3D { Muzzle = new(4.2f, 0, 1.15f), HeightM = 1.8f }
        .Box(new(0.3f, -1.3f, 0.35f), new(0.55f, 1.3f, 1.75f), GroundPaint.Side, true, back: -0.35f, front: 0.35f)
        .Pole(new(-0.6f, 0, 1.05f), new(4.2f, 0, 1.15f), 0.13f, GroundPaint.Metal, true)
        .Box(new(-0.9f, -0.25f, 0.8f), new(0.3f, 0.25f, 1.25f), GroundPaint.SideDark, true)
        .Pole(new(0, 0.3f, 0.6f), new(-3.4f, 1.7f, 0.12f), 0.11f, GroundPaint.SideDark).Pole(new(0, -0.3f, 0.6f), new(-3.4f, -1.7f, 0.12f), 0.11f, GroundPaint.SideDark)
        .Wheel(new(0, 1.05f, 0.48f), 0.48f, 0.12f).Wheel(new(0, -1.05f, 0.48f), 0.48f, 0.12f)
        .Soldier(new(-1.4f, 1.2f, 0), 0.75f).Soldier(new(-1.7f, -1.1f, 0), 0.75f);

    static GroundModel3D MakeHowitzer() => new GroundModel3D { Muzzle = new(3.2f, 0, 3.9f), HeightM = 4 }
        .Box(new(0.25f, -1.1f, 0.6f), new(0.45f, 1.1f, 1.8f), GroundPaint.Side, true, back: -0.2f, front: 0.2f)
        .Pole(new(-0.9f, 0, 0.9f), new(3.2f, 0, 3.9f), 0.2f, GroundPaint.Metal, true)
        .Pole(new(-0.7f, 0, 1.45f), new(1.2f, 0, 2.85f), 0.16f, GroundPaint.SideDark, true)
        .Box(new(-0.8f, -0.45f, 0.6f), new(0.5f, 0.45f, 1.35f), GroundPaint.SideDark, true)
        .Pole(new(0, 0.4f, 0.6f), new(-4.2f, 2, 0.15f), 0.15f, GroundPaint.Side).Pole(new(0, -0.4f, 0.6f), new(-4.2f, -2, 0.15f), 0.15f, GroundPaint.Side)
        .Wheel(new(0, 1.3f, 0.65f), 0.65f, 0.17f).Wheel(new(0, -1.3f, 0.65f), 0.65f, 0.17f)
        .Soldier(new(-1.8f, 2.1f, 0), 1).Soldier(new(-2.2f, -1.9f, 0), 1);

    static GroundModel3D MakeSoldier(GroundPaint? glasses)
    {
        var soldier = new GroundModel3D { Muzzle = new(0.9f, 0, 1.35f), HeightM = 1.85f }.Soldier(Vector3.Zero, 1);
        return glasses is { } paint
            ? soldier.Box(new(0.2f, -0.2f, 1.5f), new(0.5f, 0.2f, 1.7f), paint).Box(new(-0.45f, -0.25f, 0.9f), new(-0.2f, 0.25f, 1.55f), GroundPaint.Dark).Pole(new(-0.3f, 0.2f, 1.5f), new(-0.4f, 0.2f, 3.2f), 0.03f, GroundPaint.Metal)
            : soldier.Pole(new(-0.1f, -0.15f, 1.2f), new(0.9f, 0, 1.35f), 0.05f, GroundPaint.Dark);
    }

    /// <summary>A soldier in power armour: larger, with plates, a pack and a gun over the shoulder.</summary>
    static GroundModel3D MakeTrooper() => new GroundModel3D { Muzzle = new(0.9f, -0.35f, 1.85f), HeightM = 2.1f }.Soldier(Vector3.Zero, 1.12f)
        .Box(new(-0.3f, -0.5f, 1.3f), new(0.28f, 0.5f, 1.66f), GroundPaint.Metal).Box(new(-0.55f, -0.27f, 0.95f), new(-0.24f, 0.27f, 1.75f), GroundPaint.Dark)
        .Pole(new(-0.3f, -0.35f, 1.8f), new(0.9f, -0.35f, 1.85f), 0.06f, GroundPaint.Dark);

    static GroundModel3D MakeMissileTeam() => new GroundModel3D { Muzzle = new(0.9f, 0, 1.75f), HeightM = 2 }
        .Soldier(new(-0.2f, -0.35f, 0), 0.8f).Soldier(new(-0.9f, 0.5f, 0), 0.8f)
        .Pole(new(0, 0, 0.9f), new(0.6f, 0.5f, 0), 0.05f, GroundPaint.Dark).Pole(new(0, 0, 0.9f), new(0.6f, -0.5f, 0), 0.05f, GroundPaint.Dark).Pole(new(0, 0, 0.9f), new(-0.6f, 0, 0), 0.05f, GroundPaint.Dark)
        .Pole(new(-0.8f, 0, 1), new(0.9f, 0, 1.75f), 0.18f, GroundPaint.Side, true)
        .Box(new(-0.2f, 0.15f, 1.2f), new(0.3f, 0.45f, 1.6f), GroundPaint.Glass, true);

    static GroundModel3D MakeLaserTeam() => new GroundModel3D { Muzzle = new(0.85f, 0, 1.3f), HeightM = 2 }
        .Soldier(new(-1, -0.5f, 0), 0.8f).Soldier(new(-1.1f, 0.6f, 0), 0.8f)
        .Pole(new(0, 0, 0.9f), new(0.6f, 0.5f, 0), 0.05f, GroundPaint.Dark).Pole(new(0, 0, 0.9f), new(0.6f, -0.5f, 0), 0.05f, GroundPaint.Dark).Pole(new(0, 0, 0.9f), new(-0.6f, 0, 0), 0.05f, GroundPaint.Dark)
        .Box(new(-0.6f, -0.28f, 0.95f), new(0.7f, 0.28f, 1.6f), GroundPaint.Side, true)
        .Box(new(0.7f, -0.2f, 1.08f), new(0.85f, 0.2f, 1.5f), GroundPaint.Lens, true)
        .Box(new(-1.8f, -0.25f, 0), new(-1.35f, 0.25f, 0.6f), GroundPaint.Metal);

    GroundModel3D Soldier(Vector3 at, float size) => Box(at + size * new Vector3(-0.18f, -0.28f, 0), at + size * new Vector3(0.18f, -0.04f, 0.85f), GroundPaint.SideDark)
        .Box(at + size * new Vector3(-0.18f, 0.04f, 0), at + size * new Vector3(0.18f, 0.28f, 0.85f), GroundPaint.SideDark)
        .Box(at + size * new Vector3(-0.22f, -0.34f, 0.8f), at + size * new Vector3(0.22f, 0.34f, 1.48f), GroundPaint.Side)
        .Box(at + size * new Vector3(-0.14f, -0.14f, 1.48f), at + size * new Vector3(0.16f, 0.14f, 1.65f), GroundPaint.Skin)
        .Box(at + size * new Vector3(-0.21f, -0.2f, 1.63f), at + size * new Vector3(0.22f, 0.2f, 1.87f), GroundPaint.Side, front: 0.08f, back: 0.08f, sides: 0.07f);

    public static Vector3 Colour(GroundPaint paint, Vector3 side) => paint switch
    {
        GroundPaint.Side => side,
        GroundPaint.SideDark => side * 0.62f,
        GroundPaint.Dark => new(0.13f, 0.13f, 0.14f),
        GroundPaint.Metal => new(0.36f, 0.37f, 0.39f),
        GroundPaint.Canvas => Vector3.Lerp(new(0.62f, 0.57f, 0.42f), side, 0.2f),
        GroundPaint.Skin => new(0.72f, 0.56f, 0.44f),
        GroundPaint.Glass => new(0.20f, 0.32f, 0.38f),
        GroundPaint.Lens => new(1f, 0.16f, 0.16f),
        GroundPaint.Glow => new(1f, 0.42f, 0.08f),
        GroundPaint.Flame => new(1f, 0.80f, 0.42f),
        GroundPaint.Lamp => new(0.94f, 0.92f, 0.80f),
        GroundPaint.Keel => new(0.36f, 0.14f, 0.12f),
        GroundPaint.Brass => new(0.66f, 0.50f, 0.24f),
        GroundPaint.Rubber => new(0.19f, 0.19f, 0.20f),
        _ => new(0.11f, 0.095f, 0.09f),
    };

    /// <summary>Where the figures of a group stand, ahead and to the left of its middle, in figures' lengths: vehicles in a wedge, others in two loose lines.</summary>
    public static Vector2 Place(GroundUnitKind kind, int figure, int figures)
    {
        if (kind is GroundUnitKind.Supply or GroundUnitKind.TroopTruck)
            return new Vector2((figures - 1) / 2f - figure, 0);
        if (kind is not (GroundUnitKind.Infantry or GroundUnitKind.PowerArmour))
            return new Vector2(-0.6f * ((figure + 1) / 2) + 0.15f * (figures - 1), (figure % 2 == 0 ? -1 : 1) * ((figure + 1) / 2) * 0.85f);
        int abreast = (figures + 1) / 2, line = figure / abreast, inLine = line == 0 ? abreast : figures - abreast;
        return new Vector2(0.5f - line + 0.5f * GroundRelief.Chance(figure, 5) - 0.25f, figure % abreast - (inLine - 1) / 2f + 0.5f * GroundRelief.Chance(figure, 6) - 0.25f);
    }
}
