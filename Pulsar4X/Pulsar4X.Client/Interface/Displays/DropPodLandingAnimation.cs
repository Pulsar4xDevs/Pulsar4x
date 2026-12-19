using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Prefab drop pods 1219: a drop-pod salvo coming down beside a colony, drawn over the colony window's side view (Layout tab, Side).
    /// Each pod of the salvo comes in a little after the one before and a little apart. On a world with air: a fiery reentry streak
    /// from high up, then a parachute, then a touchdown puff of dust. On an airless world: a retro-rocket plume all the way down,
    /// kicking dust up near the ground, then the puff. The pods then stand on the ground, and fade after a while.
    /// Times are real seconds since the salvo started (the game may run far faster); <see cref="AutotestTime"/> freezes it.
    /// </summary>
    public sealed class DropPodLandingAnimation
    {
        /// <summary>Seconds one pod takes from the top of the view to the ground.</summary>
        public const double DescentS = 6.5;

        /// <summary>Seconds between one pod and the next of the salvo.</summary>
        public const double StaggerS = 0.55;

        /// <summary>Seconds the landed pods stand before they fade out.</summary>
        public const double StandS = 10;

        /// <summary>Most pods drawn of one salvo.</summary>
        public const int MaxDrawn = 24;

        /// <summary>A pod's width and height, metres.</summary>
        public const double PodWidthM = 3.2, PodHeightM = 4.2;

        /// <summary>Dev autotest: when set, the salvo is drawn this many seconds in, still.</summary>
        public static double? AutotestTime;

        /// <summary>The salvo being shown: what came down, how many pods, air or not.</summary>
        public string Title { get; }
        public int Pods { get; }
        public bool Atmosphere { get; }
        public bool Deployed { get; }
        readonly double _startS;

        public DropPodLandingAnimation(string title, int pods, bool atmosphere, bool deployed, double startS)
        {
            Title = title;
            Pods = Math.Clamp(pods, 1, MaxDrawn);
            Atmosphere = atmosphere;
            Deployed = deployed;
            _startS = startS;
        }

        /// <summary>Seconds into the salvo at real time <paramref name="nowS"/> (or the frozen autotest time).</summary>
        public double Elapsed(double nowS) => AutotestTime ?? nowS - _startS;

        /// <summary>Seconds the whole salvo takes, the last pod's stand and fade included.</summary>
        public double TotalS => (Pods - 1) * StaggerS + DescentS + StandS + 2;

        /// <summary>True while there is still something to draw.</summary>
        public bool Running(double nowS) => AutotestTime != null || Elapsed(nowS) < TotalS;

        /// <summary>The landing zone's width, metres: the pods side by side, a few widths apart.</summary>
        public double ZoneWidthM => Math.Max(1, Pods) * PodWidthM * 3;

        /// <summary>Where pod <paramref name="i"/> touches down, metres east of the zone's centre: spread out, a little uneven.</summary>
        public double TouchdownX(int i)
        {
            double spacing = PodWidthM * 3;
            return (i - (Pods - 1) / 2.0) * spacing + (Hash(i, 1) - 0.5) * PodWidthM;
        }

        /// <summary>Pod <paramref name="i"/>'s fraction of the way down (0 at the top of the view, 1 on the ground) <paramref name="t"/> seconds in; below 0 not yet in view.</summary>
        public double Progress(int i, double t) => (t - i * StaggerS) / (DescentS * (0.9 + 0.2 * Hash(i, 2)));

        /// <summary>
        /// Height above the ground (metres) of a pod a fraction <paramref name="p"/> of the way down from <paramref name="topM"/>: fast high up,
        /// slow on the parachute (air) or the retro burn (airless) near the ground.
        /// </summary>
        public double Height(double p, double topM)
        {
            p = Math.Clamp(p, 0, 1);
            if (Atmosphere)
            {
                // The streak covers the top three quarters in the first 40%, the parachute the rest.
                const double streak = 0.4, chuteAt = 0.25;
                return p < streak
                    ? topM * (1 - (1 - chuteAt) * (p / streak))
                    : topM * chuteAt * (1 - (p - streak) / (1 - streak));
            }
            // Retro-rockets: a falling start, braking to a soft touchdown (a cubic ease out).
            double q = 1 - Math.Pow(1 - p, 2.2);
            return topM * (1 - q);
        }

        /// <summary>Draws the salvo: the zone's centre <paramref name="zoneX"/> (metres east), the view's top <paramref name="topM"/> above the ground.</summary>
        public void Draw(ImDrawListPtr draw, ColonyLayoutCamera camera, float cx, float cy, double zoneX, double topM, double nowS)
        {
            double t = Elapsed(nowS);
            float ppm = (float)camera.PxPerM;
            float podW = Math.Max(5f, (float)(PodWidthM * ppm)), podH = Math.Max(7f, (float)(PodHeightM * ppm));
            double lastLand = (Pods - 1) * StaggerS + DescentS * 1.1;
            float fade = (float)Math.Clamp(1 - (t - lastLand - StandS) / 2.0, 0, 1);
            if (fade <= 0)
                return;

            // The pads first, then each pod.
            for (int i = 0; i < Pods; i++)
            {
                double p = Progress(i, t);
                if (p < 0)
                    continue;
                double x = zoneX + TouchdownX(i);
                var ground = camera.ToScreen(x, 0, cx, cy);
                if (p >= 1)
                {
                    double since = (p - 1) * DescentS;
                    DrawDust(draw, ground, podW, since, fade);
                    DrawLanded(draw, ground, podW, podH, fade, i);
                    continue;
                }
                double h = Height(p, topM);
                // Air: the streak comes in at a slant from the west, straightening out under the parachute.
                double slant = Atmosphere ? Math.Max(0, 1 - p / 0.4) * topM * 0.35 : 0;
                double sway = Atmosphere && p > 0.4 ? Math.Sin(t * 1.7 + i) * PodWidthM * 0.25 : 0;
                var pos = camera.ToScreen(x - slant + sway, h, cx, cy);
                if (Atmosphere)
                    DrawAtmospheric(draw, pos, ground, podW, podH, p, i, t);
                else
                    DrawRetro(draw, pos, ground, podW, podH, p, i, t);
            }
        }

        static uint U32(Vector4 c) => ImGui.GetColorU32(c);
        static uint U32(float r, float g, float b, float a) => ImGui.GetColorU32(new Vector4(r, g, b, Math.Clamp(a, 0, 1)));

        /// <summary>The pod's body: a blunt capsule, broad heat shield down, a dark hatch band; <paramref name="bottom"/> is the shield's centre.</summary>
        static void DrawPod(ImDrawListPtr draw, Vector2 bottom, float w, float h, float alpha, float scorch)
        {
            var hull = U32(0.78f - 0.35f * scorch, 0.78f - 0.38f * scorch, 0.80f - 0.42f * scorch, alpha);
            var dark = U32(0.20f, 0.20f, 0.22f, alpha);
            // Frustum: wide at the shield, narrow at the top.
            var bl = bottom + new Vector2(-w / 2, 0);
            var br = bottom + new Vector2(w / 2, 0);
            var tr = bottom + new Vector2(w * 0.28f, -h);
            var tl = bottom + new Vector2(-w * 0.28f, -h);
            draw.AddQuadFilled(bl, br, tr, tl, hull);
            draw.AddQuad(bl, br, tr, tl, dark, 1f);
            // Heat shield and a hatch band.
            draw.AddRectFilled(bl + new Vector2(-1, -Math.Max(1.5f, h * 0.12f)), br + new Vector2(1, 0), U32(0.35f, 0.24f, 0.16f, alpha), 2f);
            float band = h * 0.55f;
            draw.AddLine(bottom + new Vector2(-w * 0.40f, -band), bottom + new Vector2(w * 0.40f, -band), dark, Math.Max(1f, h * 0.06f));
        }

        /// <summary>Back up the reentry streak's path on screen: it comes in from the west, 0.35 across for 0.75 down.</summary>
        static readonly Vector2 TrailDirection = Vector2.Normalize(new Vector2(-0.35f, -0.75f));

        void DrawAtmospheric(ImDrawListPtr draw, Vector2 pos, Vector2 ground, float w, float h, double p, int i, double t)
        {
            if (p < 0.4)
            {
                // Reentry: a long fiery trail back up the way it came, a glowing sheath round the shield.
                float heat = (float)Math.Clamp(1 - p / 0.4, 0, 1);
                var dir = TrailDirection;
                float len = h * (10 + 12 * heat);
                // White-hot at the pod, through orange to a thin dull red, tapering and fading out.
                const int steps = 14;
                for (int k = 0; k < steps; k++)
                {
                    float f = k / (float)steps;
                    var a = pos + dir * (len * f);
                    var b = pos + dir * (len * (f + 1f / steps));
                    float g = f < 0.3f ? 0.95f - 1.4f * f : Math.Max(0.12f, 0.53f - 0.6f * (f - 0.3f));
                    float bl = Math.Max(0.05f, 0.75f - 2.5f * f);
                    draw.AddLine(a, b, U32(1f - 0.1f * f, g, bl, (0.95f - 0.9f * f) * (0.35f + 0.65f * heat)), Math.Max(1.5f, w * (0.75f - 0.6f * f)));
                }
                float flicker = 0.85f + 0.15f * (float)Math.Sin(t * 37 + i * 3);
                draw.AddCircleFilled(pos + new Vector2(0, -h * 0.2f), w * 0.95f * flicker, U32(1f, 0.45f, 0.1f, 0.55f * heat));
                draw.AddCircleFilled(pos + new Vector2(0, -h * 0.25f), w * 0.6f * flicker, U32(1f, 0.85f, 0.45f, 0.8f * heat));
                DrawPod(draw, pos, w, h, 1f, 0.6f);
                return;
            }
            // Parachute: the canopy opens over the pod, shrouds down to it.
            float open = (float)Math.Clamp((p - 0.4) / 0.08, 0, 1);
            float canopyW = w * (1.2f + 2.6f * open), canopyH = h * (0.6f + 0.7f * open);
            var top = pos + new Vector2(0, -h - h * 2.6f * open - h * 0.4f);
            var stripe = U32(0.95f, 0.45f, 0.15f, 0.95f);
            var white = U32(0.96f, 0.96f, 0.93f, 0.95f);
            // A dome from two half-ellipses: orange over white bands.
            draw.PathClear();
            for (int k = 0; k <= 16; k++)
            {
                double a = Math.PI + Math.PI * k / 16;
                draw.PathLineTo(top + new Vector2((float)(Math.Cos(a) * canopyW / 2), (float)(Math.Sin(a) * canopyH)));
            }
            draw.PathFillConvex(white);
            for (int k = 0; k < 16; k += 4)
            {
                double a0 = Math.PI + Math.PI * k / 16, a1 = Math.PI + Math.PI * (k + 2) / 16;
                draw.AddTriangleFilled(top,
                    top + new Vector2((float)(Math.Cos(a0) * canopyW / 2), (float)(Math.Sin(a0) * canopyH)),
                    top + new Vector2((float)(Math.Cos(a1) * canopyW / 2), (float)(Math.Sin(a1) * canopyH)), stripe);
            }
            var shroud = U32(0.85f, 0.85f, 0.8f, 0.7f);
            var hook = pos + new Vector2(0, -h);
            draw.AddLine(top + new Vector2(-canopyW / 2, 0), hook, shroud, 1f);
            draw.AddLine(top + new Vector2(canopyW / 2, 0), hook, shroud, 1f);
            draw.AddLine(top + new Vector2(-canopyW / 5, 0), hook, shroud, 1f);
            draw.AddLine(top + new Vector2(canopyW / 5, 0), hook, shroud, 1f);
            DrawPod(draw, pos, w, h, 1f, 0.6f);
            DrawNearGroundDust(draw, pos, ground, w, h, 0.5f);
        }

        void DrawRetro(ImDrawListPtr draw, Vector2 pos, Vector2 ground, float w, float h, double p, int i, double t)
        {
            // The retro burn: a bright core and a wider orange cone under the shield, longest early, flickering.
            float burn = (float)(0.55 + 0.45 * (1 - p));
            float flicker = 0.85f + 0.15f * (float)Math.Sin(t * 41 + i * 5);
            // Never into the ground: the plume splashes out sideways there as dust instead.
            float len = Math.Min(h * (1.2f + 2.6f * burn) * flicker, Math.Max(0, ground.Y - pos.Y));
            float spread = w * 0.45f;
            var a = pos + new Vector2(-spread, 0);
            var b = pos + new Vector2(spread, 0);
            draw.AddTriangleFilled(a, b, pos + new Vector2(0, len), U32(1f, 0.55f, 0.15f, 0.55f));
            draw.AddTriangleFilled(pos + new Vector2(-spread * 0.5f, 0), pos + new Vector2(spread * 0.5f, 0), pos + new Vector2(0, len * 0.6f), U32(1f, 0.92f, 0.6f, 0.9f));
            draw.AddCircleFilled(pos + new Vector2(0, 1), spread * 0.6f, U32(1f, 1f, 0.85f, 0.9f));
            DrawNearGroundDust(draw, pos, ground, w, h, 1f);
            DrawPod(draw, pos, w, h, 1f, 0.15f);
        }

        /// <summary>Dust kicked up as something nears the ground: grows as <paramref name="source"/> comes down to <paramref name="ground"/>.</summary>
        static void DrawNearGroundDust(ImDrawListPtr draw, Vector2 source, Vector2 ground, float w, float h, float strength)
        {
            float gap = ground.Y - source.Y;
            float near = Math.Clamp(1 - gap / (h * 2.5f), 0, 1) * strength;
            if (near <= 0)
                return;
            for (int k = -2; k <= 2; k++)
            {
                float r = w * (0.5f + 0.4f * near) * (1 + Math.Abs(k) * 0.15f);
                draw.AddCircleFilled(ground + new Vector2(k * w * 0.9f * (0.6f + near), -r * 0.4f), r, U32(0.62f, 0.52f, 0.42f, 0.35f * near));
            }
        }

        /// <summary>The touchdown puff: rings of dust spreading out and thinning over a few seconds.</summary>
        static void DrawDust(ImDrawListPtr draw, Vector2 ground, float w, double since, float fade)
        {
            if (since < 0 || since > 3.5)
                return;
            float s = (float)(since / 3.5);
            float alpha = (1 - s) * 0.55f * fade;
            for (int k = -3; k <= 3; k++)
            {
                float r = w * (0.6f + 1.6f * s) * (1 - Math.Abs(k) * 0.08f);
                draw.AddCircleFilled(ground + new Vector2(k * w * (0.5f + 1.6f * s), -r * (0.35f + 0.25f * s)), r, U32(0.66f, 0.56f, 0.45f, alpha));
            }
        }

        void DrawLanded(ImDrawListPtr draw, Vector2 ground, float w, float h, float fade, int i)
        {
            // Air: the spent parachute in a heap beside it.
            if (Atmosphere)
            {
                float side = Hash(i, 3) > 0.5 ? 1 : -1;
                var heap = ground + new Vector2(side * w * 1.3f, 0);
                draw.AddTriangleFilled(heap + new Vector2(-w * 0.9f, 0), heap + new Vector2(w * 0.9f, 0), heap + new Vector2(side * w * 0.2f, -h * 0.35f), U32(0.95f, 0.5f, 0.2f, 0.9f * fade));
            }
            DrawPod(draw, ground, w, h, fade, Atmosphere ? 0.6f : 0.15f);
        }

        /// <summary>A steady pseudo-random number in [0, 1) for pod <paramref name="i"/>.</summary>
        static double Hash(int i, int salt)
        {
            uint x = (uint)(i * 73856093) ^ (uint)(salt * 19349663);
            x ^= x >> 13;
            x *= 0x5bd1e995;
            x ^= x >> 15;
            return (x & 0xFFFFFF) / (double)0x1000000;
        }

        /// <summary>The title shown over the view: "Drop pods landing: 1 Prefab Spaceport, 2 pods (parachutes)".</summary>
        /// <summary>
        /// The line over a salvo: what came down, its pods, how, and what became of it: <paramref name="deployed"/> prefabs set themselves
        /// up, <paramref name="packed"/> ones wait packed for a construction office, <paramref name="people"/> colonists joined the colony,
        /// <paramref name="cargo"/> cargo packed in drop pods unpacked into the colony's stores.
        /// </summary>
        public static string Caption(string title, long units, int pods, bool atmosphere, bool deployed, bool packed = false, bool people = false,
            bool cargo = false)
        {
            var fates = new List<string>();
            if (deployed)
                fates.Add("self-deploying prefabs set themselves up");
            if (packed)
                fates.Add("other prefabs landed packed, for a construction office to assemble");
            if (people)
                fates.Add("colonists moved in");
            if (cargo)
                fates.Add("cargo unpacked into the colony's stores");
            return $"Drop pods landing: {units} {title}, {pods} {(pods == 1 ? "pod" : "pods")} "
                   + (atmosphere ? "(reentry, parachutes)" : "(retro-rockets)")
                   + (fates.Count > 0 ? "; " + string.Join("; ", fates) : "");
        }
    }
}
