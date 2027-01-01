using System;
using Pulsar4X.Api;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Pure geometry for the true-scale ship and missile outlines the system map draws when zoomed right in:
    /// when an outline appears, how it fades in over the generic icon, how a missile's body is sized and shaped,
    /// and how a body-frame outline (+X nose, +Y port, metres) becomes screen points for a heading.
    /// No SDL, so it is unit-testable.
    /// </summary>
    public static class TrueScaleOutline
    {
        /// <summary>A ship's hull outline starts to show once its length on screen reaches this many pixels.</summary>
        public const double ShipMinLengthPx = 16;

        /// <summary>A missile's outline starts to show once its body length on screen reaches this many pixels.</summary>
        public const double MissileMinLengthPx = 8;

        /// <summary>Outline opacity right at the threshold; it ramps to 1 by twice the threshold length.</summary>
        public const double StartBlend = 0.2;

        /// <summary>Body length over diameter. Matches the engine's missile body (MissileBody.LengthToDiameter).</summary>
        public const double MissileLengthToDiameter = 4;

        /// <summary>Density used to size a missile from its mass when the snapshot carries no body size, kg/m^3.</summary>
        public const double FallbackDensityKgM3 = 1500;

        /// <summary>Screen pixels per metre for a camera zoom level (the camera's zoom is pixels per AU).</summary>
        public static double PixelsPerMetre(double zoomPixelsPerAu) => zoomPixelsPerAu * Distance.MToAU(1.0);

        /// <summary>True when an object <paramref name="lengthM"/> long is at least <paramref name="minLengthPx"/> long on screen.</summary>
        public static bool ShouldDraw(double lengthM, double pixelsPerMetre, double minLengthPx)
            => lengthM > 0 && double.IsFinite(pixelsPerMetre) && lengthM * pixelsPerMetre >= minLengthPx;

        /// <summary>
        /// How strongly the outline shows, 0..1: 0 below the threshold, <see cref="StartBlend"/> at it, 1 from twice the
        /// threshold. The generic icon fades with 1 minus this, so the two cross-fade instead of popping.
        /// </summary>
        public static double Blend(double lengthM, double pixelsPerMetre, double minLengthPx)
        {
            if (!ShouldDraw(lengthM, pixelsPerMetre, minLengthPx))
                return 0;
            double t = (lengthM * pixelsPerMetre - minLengthPx) / minLengthPx;
            return Math.Clamp(StartBlend + (1 - StartBlend) * t, 0, 1);
        }

        /// <summary>Scales a colour channel's alpha by <paramref name="factor"/> (0..1).</summary>
        public static byte ScaleAlpha(byte alpha, double factor) => (byte)Math.Clamp(Math.Round(alpha * factor), 0, 255);

        /// <summary>
        /// A missile's body length and diameter in metres: the engine's own body size when the snapshot has it, else
        /// worked out from its mass at <see cref="FallbackDensityKgM3"/> with the same slenderness; (0, 0) with neither.
        /// </summary>
        public static (double lengthM, double diameterM) MissileDimensions(double bodyLengthM, double bodyRadiusM, double massKg)
        {
            if (bodyLengthM > 0 && bodyRadiusM > 0 && double.IsFinite(bodyLengthM) && double.IsFinite(bodyRadiusM))
                return (bodyLengthM, 2 * bodyRadiusM);
            if (massKg > 0 && double.IsFinite(massKg))
            {
                double volume = massKg / FallbackDensityKgM3;
                double r = Math.Cbrt(volume / (2 * Math.PI * MissileLengthToDiameter));
                return (2 * r * MissileLengthToDiameter, 2 * r);
            }
            return (0, 0);
        }

        /// <summary>
        /// A missile's plan outline as flat x,y metres pairs, closed (the last point repeats the first), centred on the
        /// body: a cylinder with the rounded ogive nose every missile drawing shares (<see cref="MissileNoseProfile"/>), nose at
        /// +X. For a missile whose design outline the snapshot does not carry.
        /// </summary>
        public static double[] MissileOutline(double lengthM, double diameterM)
        {
            var open = MissileNoseProfile.BodyOutline(lengthM, diameterM);
            if (open.Length < 2)
                return open;
            var closed = new double[open.Length + 2];
            Array.Copy(open, closed, open.Length);
            closed[open.Length] = open[0];
            closed[open.Length + 1] = open[1];
            return closed;
        }

        // Generic outlines by body size, so a missile without a design outline does not get a fresh array (and hull mesh) each
        // time its icon is rebuilt. Missile sizes are few; the cache is cleared if it ever grows past MaxSharedOutlines.
        static readonly System.Collections.Generic.Dictionary<(double, double), double[]> SharedOutlines = new();
        const int MaxSharedOutlines = 256;

        /// <summary><see cref="MissileOutline"/>, one array per body size, shared by every caller asking for that size.</summary>
        public static double[] SharedMissileOutline(double lengthM, double diameterM)
        {
            lock (SharedOutlines)
            {
                if (SharedOutlines.TryGetValue((lengthM, diameterM), out var outline))
                    return outline;
                if (SharedOutlines.Count >= MaxSharedOutlines)
                    SharedOutlines.Clear();
                outline = MissileOutline(lengthM, diameterM);
                SharedOutlines[(lengthM, diameterM)] = outline;
                return outline;
            }
        }

        /// <summary>An exhaust flame behind the body, as a closed outline (flat x,y metres), for a missile under thrust.</summary>
        public static double[] MissileFlame(double lengthM, double diameterM)
        {
            double tail = -lengthM / 2, w = diameterM * 0.3, len = lengthM * 0.5;
            return new[]
            {
                tail, w,
                tail - len, 0,
                tail, -w,
                tail, w,
            };
        }

        /// <summary>Scales the alpha of each shape in <paramref name="shapes"/> by <paramref name="factor"/> (in place).</summary>
        public static void FadeShapes(Shape[]? shapes, double factor)
        {
            if (shapes == null || factor >= 1)
                return;
            for (int i = 0; i < shapes.Length; i++)
            {
                var c = shapes[i].Color;
                c.A = ScaleAlpha(c.A, factor);
                shapes[i] = new Shape { Points = shapes[i].Points, Color = c };
            }
        }

        /// <summary>Length (X extent) and width (Y extent) of a flat x,y outline, metres.</summary>
        public static (double lengthM, double widthM) Extent(double[] flatOutline)
        {
            if (flatOutline.Length < 2)
                return (0, 0);
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i + 1 < flatOutline.Length; i += 2)
            {
                minX = Math.Min(minX, flatOutline[i]);
                maxX = Math.Max(maxX, flatOutline[i]);
                minY = Math.Min(minY, flatOutline[i + 1]);
                maxY = Math.Max(maxY, flatOutline[i + 1]);
            }
            return (maxX - minX, maxY - minY);
        }

        /// <summary>
        /// Body-frame outline (flat x,y metres, +X nose, +Y port) to screen points. <paramref name="headingRad"/> is the
        /// nose direction in the world frame (counter-clockwise from +X, Y up), and the screen's Y runs down, so the
        /// rotated Y is negated, and shortened by <paramref name="yScale"/> (the camera tilt's <c>Camera.TiltScaleY</c>), then all is turned by <paramref name="roll"/> (<c>Camera.Roll</c>). The result is closed (the first point is appended when the outline is not already closed).
        /// </summary>
        public static Vector2[] ToScreen(double[] flatOutline, double headingRad, double pixelsPerMetre, double centerX, double centerY, double yScale = 1, double roll = 0)
        {
            int n = flatOutline.Length / 2;
            if (n == 0)
                return Array.Empty<Vector2>();
            bool closed = n > 1 && flatOutline[0] == flatOutline[2 * n - 2] && flatOutline[1] == flatOutline[2 * n - 1];
            var points = new Vector2[closed ? n : n + 1];
            double c = Math.Cos(headingRad), s = Math.Sin(headingRad), cr = Math.Cos(roll), sr = Math.Sin(roll);
            for (int i = 0; i < n; i++)
            {
                double x = flatOutline[2 * i], y = flatOutline[2 * i + 1];
                double vx = x * c - y * s, vy = (x * s + y * c) * yScale;
                points[i] = new Vector2
                {
                    X = centerX + (vx * cr - vy * sr) * pixelsPerMetre,
                    Y = centerY - (vx * sr + vy * cr) * pixelsPerMetre,
                };
            }
            if (!closed)
                points[n] = points[0];
            return points;
        }

        /// <summary>
        /// Like <see cref="ToScreen"/> but for an open run of points (a stretch of trim): the points are only transformed, never closed.
        /// </summary>
        public static Vector2[] ToScreenPolyline(double[] flatPoints, double headingRad, double pixelsPerMetre, double centerX, double centerY, double yScale = 1, double roll = 0)
        {
            int n = flatPoints.Length / 2;
            var points = new Vector2[n];
            double c = Math.Cos(headingRad), s = Math.Sin(headingRad), cr = Math.Cos(roll), sr = Math.Sin(roll);
            for (int i = 0; i < n; i++)
            {
                double x = flatPoints[2 * i], y = flatPoints[2 * i + 1];
                double vx = x * c - y * s, vy = (x * s + y * c) * yScale;
                points[i] = new Vector2
                {
                    X = centerX + (vx * cr - vy * sr) * pixelsPerMetre,
                    Y = centerY - (vx * sr + vy * cr) * pixelsPerMetre,
                };
            }
            return points;
        }

        /// <summary>The nose direction for a velocity (or thrust) vector, or <paramref name="fallback"/> when it is (nearly) zero.</summary>
        public static double HeadingFrom(double vx, double vy, double fallback)
            => vx * vx + vy * vy > 1e-12 ? Math.Atan2(vy, vx) : fallback;

        /// <summary>Outline tint by how the viewer relates to the owner.</summary>
        public static (byte r, byte g, byte b) Tint(OwnerRelation relation) => relation switch
        {
            OwnerRelation.Owned => ((byte)90, (byte)175, (byte)255),
            OwnerRelation.Friendly => ((byte)90, (byte)220, (byte)130),
            OwnerRelation.Hostile => ((byte)245, (byte)90, (byte)80),
            OwnerRelation.Neutral => ((byte)225, (byte)205, (byte)100),
            _ => ((byte)175, (byte)175, (byte)175),
        };
    }

    /// <summary>
    /// Which way an entity's nose points on the map: along its thrust (the burn's Δv; the engines and plume aft) while burning or
    /// about to burn, else along its velocity (<see cref="Of"/>: missiles, and a ship first seen). A ship turns to the burn
    /// <see cref="BurnLeadSeconds"/> game seconds before its engines light (ShipAttitude slews the drawn nose there); coasting, it
    /// keeps the heading it has (<see cref="CommandedOf"/>).
    /// </summary>
    internal static class MapHeading
    {
        /// <summary>How long before a burn (game seconds) the nose already points along it.</summary>
        internal const double BurnLeadSeconds = 10;

        /// <summary>The nose heading in radians (world frame, from +X), or null when the entity has no usable direction.</summary>
        internal static double? Of(EntitySnapshot e, DateTime now)
        {
            if (CommandedOf(e, now) is { } commanded)
                return commanded;
            if (e.GetView<ShipView>()?.HeadingRad is { } stored && double.IsFinite(stored))
                return stored;
            if (e.GetView<NewtonMoveView>() is { } nm)
            {
                var v = nm.CurrentVectorMps;
                if (v.X * v.X + v.Y * v.Y > 0)
                    return Math.Atan2(v.Y, v.X);
            }
            var (_, vel) = MissileInterceptOverlay.RelativeStateOf(e, now);
            if (vel.X * vel.X + vel.Y * vel.Y > 0)
                return Math.Atan2(vel.Y, vel.X);
            return null;
        }

        /// <summary>The heading the entity's drive needs now: along a burn that is lit or about to be, along its warp, or along its way through the air. Null while it
        /// coasts (in orbit, or between burns): nothing turns it, so its nose stays where it points.</summary>
        internal static double? CommandedOf(EntitySnapshot e, DateTime now)
        {
            if (e.GetView<NewtonMoveView>() is { ThrustNewtons: > 0 } nm && BurnHeading(nm.ManeuverDeltaVMps, nm.BurnStartsAt, now) is { } burn)
                return burn;
            if (e.GetView<NewtonSimpleMoveView>() is { } simple && BurnHeading(simple.BurnDeltaVMps, simple.BurnStartsAt, now) is { } simpleBurn)
                return simpleBurn;
            if (e.GetView<WarpMovingView>() is { } warp)
            {
                double x = warp.ExitPointAbsolute.X - warp.EntryPointAbsolute.X, y = warp.ExitPointAbsolute.Y - warp.EntryPointAbsolute.Y;
                if (x * x + y * y > 0)
                    return Math.Atan2(y, x);
            }
            // Through the air it flies nose first.
            if (e.GetView<ShipView>() is { ReentryHeat: > 0 })
            {
                var (_, vel) = MissileInterceptOverlay.RelativeStateOf(e, now);
                if (vel.X * vel.X + vel.Y * vel.Y > 0)
                    return Math.Atan2(vel.Y, vel.X);
            }
            return null;
        }

        /// <summary>The heading along a burn's Δv (the thrust; the nose leads, the exhaust trails) when the burn is set and lights
        /// within <see cref="BurnLeadSeconds"/> (or has lit); null when there is no burn or it is further off.</summary>
        internal static double? BurnHeading(Vec3 deltaV, DateTime startsAt, DateTime now)
        {
            if (!(deltaV.X * deltaV.X + deltaV.Y * deltaV.Y > 0))
                return null;
            if ((startsAt - now).TotalSeconds > BurnLeadSeconds)
                return null;
            return Math.Atan2(deltaV.Y, deltaV.X);
        }
    }
}
