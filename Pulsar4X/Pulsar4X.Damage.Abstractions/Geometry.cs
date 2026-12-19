using System;

namespace Pulsar4X.Damage.Abstractions;

/// <summary>A 2D vector or point, metres unless named otherwise.</summary>
public readonly record struct Vec2d(double X, double Y)
{
    public static readonly Vec2d Zero = new(0, 0);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public static Vec2d operator +(Vec2d a, Vec2d b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2d operator -(Vec2d a, Vec2d b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2d operator *(Vec2d a, double s) => new(a.X * s, a.Y * s);
}

/// <summary>
/// A 3D vector or point, metres unless named otherwise. In the ship frame +X is the nose (fore), +Y is port, -Y is
/// starboard and +Z is up out of the top-down plan; on the 2D map Z is 0.
/// </summary>
public readonly record struct Vec3d(double X, double Y, double Z)
{
    public static readonly Vec3d Zero = new(0, 0, 0);

    /// <summary>The ship's nose direction.</summary>
    public static readonly Vec3d Fore = new(1, 0, 0);

    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    /// <summary>This vector scaled to length 1, or <see cref="Zero"/> when it has no length.</summary>
    public Vec3d Normalized()
    {
        double len = Length;
        return len > 0 ? new Vec3d(X / len, Y / len, Z / len) : Zero;
    }

    public double Dot(Vec3d other) => X * other.X + Y * other.Y + Z * other.Z;

    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3d operator -(Vec3d a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3d operator *(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
}

/// <summary>An axis-aligned rectangle: <see cref="X"/>, <see cref="Y"/> is the minimum corner.</summary>
public readonly record struct Rect2d(double X, double Y, double Width, double Height)
{
    public double MaxX => X + Width;
    public double MaxY => Y + Height;
    public Vec2d Center => new(X + Width / 2, Y + Height / 2);
    public double Area => Width * Height;

    public bool Contains(Vec2d p) => p.X >= X && p.X <= MaxX && p.Y >= Y && p.Y <= MaxY;

    /// <summary>A rectangle of the given size centred on <paramref name="center"/>.</summary>
    public static Rect2d FromCenter(Vec2d center, double width, double height)
        => new(center.X - width / 2, center.Y - height / 2, width, height);
}

/// <summary>
/// Where a hit arrives, in the ship frame. <see cref="EntryM"/> is a point on the incoming line: it may lie outside the
/// hull, and an engine casts from there along <see cref="Direction"/> and takes the first surface it meets as the real
/// entry. <see cref="Direction"/> is the direction of travel (towards the ship), unit length.
/// </summary>
/// <param name="SliceId">The slice the hit lands in, or null for the engine's default (first) slice.</param>
public sealed record ImpactGeometry(string? SliceId, Vec3d EntryM, Vec3d Direction);
