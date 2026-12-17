using System;
using System.Collections.Generic;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A comet's coma and tails on the system map (comets job): a glowing coma round the nucleus, a straight blue ion tail pointing
    /// straight away from the star, and a wider, paler dust tail that bends back along the orbit, away from the way the comet
    /// moves. How much shows goes by the comet's distance from its star (<see cref="Activity"/>): all of it inside
    /// <see cref="FullActivityAu"/>, fading out to nothing at <see cref="NoActivityAu"/>. Lengths are true to scale once that is
    /// big enough on screen, and never under a few tens of pixels while the comet is active, so the tails read at system zoom.
    /// Drawn additively by <see cref="SysBodyIcon"/>: the tails under the nucleus; the coma under it once the nucleus is drawn
    /// big (the 3D nucleus), and over it while it is a small dot, so the head glows. Visual only: nothing here touches the comet's orbit.
    /// </summary>
    public sealed class CometTail
    {
        /// <summary>Inside this distance from the star (AU) the comet is fully active: longest tails, brightest coma.</summary>
        public const double FullActivityAu = 1.5;
        /// <summary>From this distance from the star (AU) the comet shows no coma or tails.</summary>
        public const double NoActivityAu = 5.0;
        /// <summary>The ion tail's length when fully active, AU.</summary>
        public const double IonTailMaxAu = 0.3;
        /// <summary>The dust tail's length when fully active, AU.</summary>
        public const double DustTailMaxAu = 0.15;
        /// <summary>The coma's radius when fully active, metres (about 100,000 km).</summary>
        public const double ComaMaxM = 1e8;
        /// <summary>The shortest the tails and the smallest the coma are drawn on screen when fully active, pixels.</summary>
        public const double MinIonTailPx = 70, MinDustTailPx = 45, MinComaPx = 14;
        /// <summary>The largest the coma is drawn, pixels, unless the nucleus is drawn big (then a few times the nucleus).</summary>
        public const double MaxComaPx = 60;
        /// <summary>How far the dust tail's end lags behind the anti-star line, as a share of its length.</summary>
        public const double DustBend = 0.5;
        /// <summary>A nucleus drawn under this radius (pixels) gets the coma over it (<see cref="DrawComaOver"/>).</summary>
        public const double ComaOverMaxPx = 12;

        const int ComaSegments = 24;
        const int TailSections = 16;
        // The share of a tail's length over which it fades in from the nucleus.
        const double TailRise = 0.15;

        static readonly (byte r, byte g, byte b) ComaColour = (200, 255, 230);
        static readonly (byte r, byte g, byte b) IonColour = (110, 165, 255);
        static readonly (byte r, byte g, byte b) DustColour = (255, 236, 200);

        static readonly int[] ComaIndices = BuildComaIndices();
        static readonly int[] TailIndices = BuildTailIndices();

        readonly SDL.Vertex[] _coma = new SDL.Vertex[1 + 2 * ComaSegments];
        readonly SDL.Vertex[] _ion = new SDL.Vertex[3 * (TailSections + 1)];
        readonly SDL.Vertex[] _dust = new SDL.Vertex[3 * (TailSections + 1)];
        // The coma was built this frame but left for DrawComaOver.
        bool _comaOver;

        /// <summary>
        /// How active the comet is at <paramref name="starDistanceAu"/> from its star, 0 to 1: 1 inside <see cref="FullActivityAu"/>,
        /// easing down to 0 at <see cref="NoActivityAu"/> and beyond. Both the tails' length and the glow's brightness go by it.
        /// </summary>
        public static double Activity(double starDistanceAu)
        {
            if (!double.IsFinite(starDistanceAu))
                return 0;
            double t = Math.Clamp((NoActivityAu - starDistanceAu) / (NoActivityAu - FullActivityAu), 0, 1);
            return t * t * (3 - 2 * t);
        }

        /// <summary>The ion tail's true length at <paramref name="starDistanceAu"/> from the star, metres.</summary>
        public static double IonTailLengthM(double starDistanceAu) => Distance.AuToMt(IonTailMaxAu) * Activity(starDistanceAu);

        /// <summary>The dust tail's true length at <paramref name="starDistanceAu"/> from the star, metres.</summary>
        public static double DustTailLengthM(double starDistanceAu) => Distance.AuToMt(DustTailMaxAu) * Activity(starDistanceAu);

        /// <summary>The coma's true radius at <paramref name="starDistanceAu"/> from the star, metres.</summary>
        public static double ComaRadiusM(double starDistanceAu) => ComaMaxM * Activity(starDistanceAu);

        /// <summary>The ion tail's unit direction in the map plane: straight away from the star at (<paramref name="starX"/>,
        /// <paramref name="starY"/>); (0, 0) when the comet is on the star.</summary>
        public static (double x, double y) IonDirection(double cometX, double cometY, double starX, double starY)
        {
            double dx = cometX - starX, dy = cometY - starY;
            double len = Math.Sqrt(dx * dx + dy * dy);
            return len > 0 ? (dx / len, dy / len) : (0, 0);
        }

        /// <summary>
        /// The way the dust tail bends, a unit vector in the map plane at right angles to <paramref name="away"/> (the ion tail's
        /// direction): back against the comet's motion. A prograde orbit runs anticlockwise seen from +Z, so its motion is
        /// <paramref name="away"/> turned a quarter anticlockwise and the dust lags the other way; a retrograde orbit (inclination over
        /// 90°, as Halley's) the reverse.
        /// </summary>
        public static (double x, double y) DustTrail((double x, double y) away, bool retrograde)
            => retrograde ? (-away.y, away.x) : (away.y, -away.x);

        /// <summary>
        /// Draws the coma and both tails of a comet whose nucleus is at <paramref name="worldM"/> and drawn
        /// <paramref name="nucleusPx"/> across on screen at (<paramref name="cx"/>, <paramref name="cy"/>), lit by the star at
        /// <paramref name="starM"/>. Nothing when it is too far from the star, or all of it is off screen. The coma of a small
        /// nucleus (under <see cref="ComaOverMaxPx"/>) is left for <see cref="DrawComaOver"/>, after the nucleus.
        /// </summary>
        public void Draw(IntPtr renderer, Camera camera, Vector3 worldM, Vector3 starM, bool retrograde, double cx, double cy, double nucleusPx)
        {
            _comaOver = false;
            double au = Distance.MToAU(Math.Sqrt((worldM.X - starM.X) * (worldM.X - starM.X) + (worldM.Y - starM.Y) * (worldM.Y - starM.Y)));
            double activity = Activity(au);
            if (!(activity > 0))
                return;
            var away = IonDirection(worldM.X, worldM.Y, starM.X, starM.Y);
            if (away == (0, 0))
                return;
            var trail = DustTrail(away, retrograde);
            double viewW = camera.ViewPortSize.X, viewH = camera.ViewPortSize.Y;
            double cap = 3 * Math.Sqrt(viewW * viewW + viewH * viewH);

            // Screen pixels per metre, from a 1 AU step along the tail (the map is a plane, so a tilt only shortens it).
            var far = camera.ViewCoordinateV2_m(new Vector3(worldM.X + away.x * Distance.AuToMt(1), worldM.Y + away.y * Distance.AuToMt(1), worldM.Z));
            var trailFar = camera.ViewCoordinateV2_m(new Vector3(worldM.X + trail.x * Distance.AuToMt(1), worldM.Y + trail.y * Distance.AuToMt(1), worldM.Z));
            // Unit-AU screen vectors along the tail and across it (toward the lag).
            double ax = far.X - cx, ay = far.Y - cy, tx = trailFar.X - cx, ty = trailFar.Y - cy;
            double auPx = Math.Sqrt(ax * ax + ay * ay);
            if (!(auPx > 0) || !double.IsFinite(auPx))
                return;
            double pxPerM = auPx / Distance.AuToMt(1);

            double comaPx = Math.Min(Math.Max(ComaRadiusM(au) * pxPerM, MinComaPx * activity), Math.Max(MaxComaPx, 3 * nucleusPx));
            double ionPx = Math.Min(Math.Max(IonTailLengthM(au) * pxPerM, MinIonTailPx * activity), cap);
            double dustPx = Math.Min(Math.Max(DustTailLengthM(au) * pxPerM, MinDustTailPx * activity), cap);

            // Off screen: the box round the nucleus and both tails' ends, with the widest tail's width to spare.
            double margin = Math.Max(comaPx * 1.5, 0.25 * dustPx);
            double ionX = cx + ax / auPx * ionPx, ionY = cy + ay / auPx * ionPx;
            double dustX = cx + (ax + DustBend * tx) / auPx * dustPx, dustY = cy + (ay + DustBend * ty) / auPx * dustPx;
            if (Math.Max(cx, Math.Max(ionX, dustX)) + margin < 0 || Math.Min(cx, Math.Min(ionX, dustX)) - margin > viewW
                || Math.Max(cy, Math.Max(ionY, dustY)) + margin < 0 || Math.Min(cy, Math.Min(ionY, dustY)) - margin > viewH)
                return;

            float glow = (float)activity;
            // The dust tail: from about the coma's width to a broad fan, paling as it goes.
            Strip(_dust, cx, cy, ax / auPx * dustPx, ay / auPx * dustPx, tx / auPx * dustPx, ty / auPx * dustPx,
                0.6 * comaPx, Math.Max(1.4 * comaPx, 0.22 * dustPx), DustColour, 0.8f * glow, 1.6);
            // The ion tail: straight and narrow.
            Strip(_ion, cx, cy, ax / auPx * ionPx, ay / auPx * ionPx, 0, 0,
                0.35 * comaPx, Math.Max(0.7 * comaPx, 0.05 * ionPx), IonColour, 0.7f * glow, 1.1);
            Coma(cx, cy, comaPx, 0.9f * glow);

            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Add);
            SDL.RenderGeometry(renderer, IntPtr.Zero, _dust, _dust.Length, TailIndices, TailIndices.Length);
            SDL.RenderGeometry(renderer, IntPtr.Zero, _ion, _ion.Length, TailIndices, TailIndices.Length);
            _comaOver = nucleusPx < ComaOverMaxPx;
            if (!_comaOver)
                SDL.RenderGeometry(renderer, IntPtr.Zero, _coma, _coma.Length, ComaIndices, ComaIndices.Length);
            SDL.SetRenderDrawBlendMode(renderer, old);
        }

        /// <summary>The coma <see cref="Draw"/> left for after a small nucleus, so the head glows over the dot; nothing otherwise.</summary>
        public void DrawComaOver(IntPtr renderer)
        {
            if (!_comaOver)
                return;
            _comaOver = false;
            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Add);
            SDL.RenderGeometry(renderer, IntPtr.Zero, _coma, _coma.Length, ComaIndices, ComaIndices.Length);
            SDL.SetRenderDrawBlendMode(renderer, old);
        }

        // A tail along the screen curve c + s (ax, ay) + DustBend s² (tx, ty), s from 0 to 1, w0 to w1 wide each side, its middle
        // alpha rising from 0 over the first TailRise, then falling from peak by (1 - s)^fade, and its edges clear.
        static void Strip(SDL.Vertex[] v, double cx, double cy, double ax, double ay, double tx, double ty, double w0, double w1,
            (byte r, byte g, byte b) colour, float peak, double fade)
        {
            float r = colour.r / 255f, g = colour.g / 255f, b = colour.b / 255f;
            for (int i = 0; i <= TailSections; i++)
            {
                double s = (double)i / TailSections;
                double px = cx + s * ax + DustBend * s * s * tx, py = cy + s * ay + DustBend * s * s * ty;
                // The curve's direction here, and the normal across it.
                double dx = ax + 2 * DustBend * s * tx, dy = ay + 2 * DustBend * s * ty;
                double dl = Math.Sqrt(dx * dx + dy * dy);
                double nx = dl > 0 ? -dy / dl : 0, ny = dl > 0 ? dx / dl : 0;
                double w = w0 + (w1 - w0) * s;
                // Faded in over the first stretch, so the tail has no hard edge where it starts at the nucleus.
                double rise = Math.Min(1, s / TailRise);
                float a = peak * (float)(Math.Pow(1 - s, fade) * rise * rise * (3 - 2 * rise));
                v[3 * i] = Vertex(px + nx * w, py + ny * w, r, g, b, 0);
                v[3 * i + 1] = Vertex(px, py, r, g, b, a);
                v[3 * i + 2] = Vertex(px - nx * w, py - ny * w, r, g, b, 0);
            }
        }

        // The coma: bright in the middle, a third as bright 40 % of the way out, clear at the edge.
        void Coma(double cx, double cy, double radius, float peak)
        {
            float r = ComaColour.r / 255f, g = ComaColour.g / 255f, b = ComaColour.b / 255f;
            _coma[0] = Vertex(cx, cy, r, g, b, peak);
            for (int i = 0; i < ComaSegments; i++)
            {
                double angle = 2 * Math.PI * i / ComaSegments;
                double ox = Math.Cos(angle), oy = Math.Sin(angle);
                _coma[1 + i] = Vertex(cx + ox * radius * 0.4, cy + oy * radius * 0.4, r, g, b, peak * 0.35f);
                _coma[1 + ComaSegments + i] = Vertex(cx + ox * radius, cy + oy * radius, r, g, b, 0);
            }
        }

        static SDL.Vertex Vertex(double x, double y, float r, float g, float b, float a) => new()
        {
            Position = new SDL.FPoint { X = (float)x, Y = (float)y },
            Color = new SDL.FColor { R = r, G = g, B = b, A = a },
        };

        static int[] BuildComaIndices()
        {
            var indices = new List<int>();
            for (int i = 0; i < ComaSegments; i++)
            {
                int j = (i + 1) % ComaSegments;
                indices.AddRange(new[] { 0, 1 + i, 1 + j });
                indices.AddRange(new[] { 1 + i, 1 + ComaSegments + i, 1 + j });
                indices.AddRange(new[] { 1 + j, 1 + ComaSegments + i, 1 + ComaSegments + j });
            }
            return indices.ToArray();
        }

        static int[] BuildTailIndices()
        {
            var indices = new List<int>();
            for (int i = 0; i < TailSections; i++)
            {
                int l0 = 3 * i, c0 = l0 + 1, r0 = l0 + 2, l1 = l0 + 3, c1 = l0 + 4, r1 = l0 + 5;
                indices.AddRange(new[] { l0, c0, l1, c0, c1, l1, c0, r0, c1, r0, r1, c1 });
            }
            return indices.ToArray();
        }
    }
}
