using System;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// An extra brightness on a body's surface per point, on top of the star's light: the shadow a planet's rings cast on it
    /// (map-zoom item 6). Points are unit view-frame directions from the body's centre. <c>default</c> does nothing.
    /// </summary>
    public readonly struct SurfaceShade : IEquatable<SurfaceShade>
    {
        /// <summary>True when there is a ring shadow to apply.</summary>
        public readonly bool Active;
        // The ring plane's normal (the body's pole) and the direction to the star, view frame, unit.
        readonly double _nx, _ny, _nz, _sx, _sy, _sz;
        readonly RingProfile? _rings;

        public SurfaceShade((double x, double y, double z) poleView, (double x, double y, double z) starView, RingProfile rings)
        {
            (_nx, _ny, _nz) = poleView;
            (_sx, _sy, _sz) = starView;
            _rings = rings;
            Active = (starView.x != 0 || starView.y != 0 || starView.z != 0) && rings.Opacity.Length > 0;
        }

        /// <summary>The share of starlight that reaches the surface point <paramref name="x"/>, <paramref name="y"/>,
        /// <paramref name="z"/> (a unit view direction) through the rings: 1 where the line to the star misses them.</summary>
        public float At(double x, double y, double z)
        {
            if (!Active)
                return 1;
            return RingShadow.Transmission(x, y, z, _nx, _ny, _nz, _sx, _sy, _sz, _rings!);
        }

        public bool Equals(SurfaceShade o) => Active == o.Active && _nx == o._nx && _ny == o._ny && _nz == o._nz
            && _sx == o._sx && _sy == o._sy && _sz == o._sz && ReferenceEquals(_rings, o._rings);
        public override bool Equals(object? obj) => obj is SurfaceShade o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Active, _nx, _ny, _sx, _sy, _rings);
    }

    /// <summary>A ring system's opacity by radius, for shadows: <see cref="Opacity"/> sampled evenly from
    /// <see cref="Inner"/> to <see cref="Outer"/> (both in the body's radii).</summary>
    public sealed class RingProfile
    {
        public double Inner { get; }
        public double Outer { get; }
        public float[] Opacity { get; }

        public RingProfile(double inner, double outer, float[] opacity)
        {
            Inner = inner;
            Outer = outer;
            Opacity = opacity;
        }

        /// <summary>The opacity at <paramref name="r"/> body radii (0 outside the rings), linearly between samples.</summary>
        public float At(double r)
        {
            if (!(r > Inner && r < Outer) || Opacity.Length == 0)
                return 0;
            double f = (r - Inner) / (Outer - Inner) * (Opacity.Length - 1);
            int i = Math.Clamp((int)f, 0, Opacity.Length - 1);
            int j = Math.Min(i + 1, Opacity.Length - 1);
            double t = f - i;
            return (float)(Opacity[i] + (Opacity[j] - Opacity[i]) * t);
        }
    }

    /// <summary>Ray tests between a planet and its rings (map-zoom item 6): the rings' shadow on the planet and the planet's on
    /// the rings. All in one frame (any), lengths in the planet's radii.</summary>
    public static class RingShadow
    {
        /// <summary>How much light still gets through a fully opaque stretch of ring (forward scattering, the rings' own glow).</summary>
        public const float Leak = 0.12f;

        /// <summary>The share of starlight reaching the planet's surface point p (unit) through the rings (normal n, star
        /// direction s, both unit).</summary>
        public static float Transmission(double px, double py, double pz, double nx, double ny, double nz, double sx, double sy, double sz, RingProfile rings)
        {
            double ns = nx * sx + ny * sy + nz * sz;
            if (Math.Abs(ns) < 1e-6)
                return 1;
            double t = -(nx * px + ny * py + nz * pz) / ns;
            if (t <= 0)
                return 1;
            double hx = px + t * sx, hy = py + t * sy, hz = pz + t * sz;
            float o = rings.At(Math.Sqrt(hx * hx + hy * hy + hz * hz));
            return 1 - (1 - Leak) * o;
        }

        /// <summary>True when the point p (relative to the planet's centre, in planet radii) is in the planet's shadow, the star
        /// in direction s (unit).</summary>
        public static bool InPlanetShadow(double px, double py, double pz, double sx, double sy, double sz)
        {
            double along = px * sx + py * sy + pz * sz;
            if (along >= 0)
                return false;
            double qx = px - along * sx, qy = py - along * sy, qz = pz - along * sz;
            return qx * qx + qy * qy + qz * qz < 1;
        }

        /// <summary>How deep in the planet's shadow p is, 0 (lit) to 1 (umbra), with a soft edge <paramref name="soft"/> radii wide.</summary>
        public static float PlanetShadow(double px, double py, double pz, double sx, double sy, double sz, double soft = 0.02)
        {
            double along = px * sx + py * sy + pz * sz;
            if (along >= 0)
                return 0;
            double qx = px - along * sx, qy = py - along * sy, qz = pz - along * sz;
            double d = Math.Sqrt(qx * qx + qy * qy + qz * qz);
            return (float)Math.Clamp((1 + soft - d) / (2 * soft), 0, 1);
        }
    }

    /// <summary>
    /// The air seen edge-on at a body's limb at close zoom (map-zoom item 8, the dark limb from low orbit): a haze in the air's
    /// colour over the ground where the view grazes it, and a glow above the limb, both on the day side. <c>default</c> is none.
    /// </summary>
    public readonly record struct LimbHaze(bool Active, (byte r, byte g, byte b) Colour, double ScaleHeightRadii, float MaxAlpha)
    {
        /// <summary>The haze's opacity over ground whose surface normal makes a cosine of <paramref name="toViewer"/> with the
        /// line to the viewer, lit by a cosine of <paramref name="toStar"/>.</summary>
        public float Over(double toViewer, double toStar)
        {
            if (!Active)
                return 0;
            double w = 3 * Math.Sqrt(2 * ScaleHeightRadii);
            double grazing = Math.Exp(-Math.Max(0, toViewer) / w);
            return (float)(MaxAlpha * grazing * Day(toStar));
        }

        /// <summary>How much of the haze's glow the star lights at a cosine of <paramref name="toStar"/>: none past twilight.</summary>
        public static double Day(double toStar) => Math.Clamp((toStar + 0.2) / 0.5, 0, 1);

        /// <summary>The glow's height above the limb, in body radii.</summary>
        public double GlowRadii => 6 * ScaleHeightRadii;
    }
}
