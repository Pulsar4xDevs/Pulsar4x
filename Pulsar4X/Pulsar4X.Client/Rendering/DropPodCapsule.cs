using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Prefab drop pods exit 1219: the drop pods a ship drops onto a colony below (<see cref="DropPodExitView"/>), drawn on the system
    /// map leaving the ship's cargo hatch and falling to the planet, one way. Visual only.
    /// <para>
    /// The pod is a blunt capsule, not a shuttle: a white cone with an orange band, a broad dark heat shield in front (it falls shield
    /// first) and a small chute canister behind. Toward a world with air a reentry glow grows round the shield and trails behind it;
    /// toward an airless world a pale retro plume fires ahead of it, toward the ground. It shrinks away into the air or onto the
    /// surface at the end of its fall.
    /// </para>
    /// <para>
    /// The fall (<see cref="Pose"/>): pushed straight out of the hatch for the first <see cref="EjectShare"/> of it, then down to the
    /// planet, slowly at first and ever faster. Pods are drawn at least <see cref="MinPx"/> long on screen, so a stream of them reads
    /// at any zoom where the planet is a few dozen pixels from the ship.
    /// </para>
    /// </summary>
    public static class DropPodCapsule
    {
        /// <summary>Part of the pod's white shell.</summary>
        public const byte Shell = 245;
        /// <summary>Part of the pod's orange band (the drop pod colour of the cargo window).</summary>
        public const byte Band = 244;
        /// <summary>Part of the pod's dark heat shield.</summary>
        public const byte Shield = 243;
        /// <summary>Part of the chute canister on the pod's back.</summary>
        public const byte Canister = 242;
        /// <summary>Part of the outer reentry glow (self-lit, see-through, orange).</summary>
        public const byte ReentryOuter = 241;
        /// <summary>Part of the hot core of the reentry glow at the shield (self-lit, see-through, yellow-white).</summary>
        public const byte ReentryCore = 240;
        /// <summary>Part of the retro-rocket plume over an airless world (self-lit, see-through, pale blue).</summary>
        public const byte Retro = 239;

        /// <summary>True for a lit pod triangle.</summary>
        public static bool IsPod(byte part) => part is Shell or Band or Shield or Canister;

        /// <summary>True for a self-lit pod glow (reentry or retro).</summary>
        public static bool IsGlow(byte part) => part is ReentryOuter or ReentryCore or Retro;

        /// <summary>A lit pod part's colour before lighting, 0..1.</summary>
        public static (float R, float G, float B) Colour(byte part) => part switch
        {
            Band => (0.96f, 0.52f, 0.12f),
            Shield => (0.32f, 0.22f, 0.15f),
            Canister => (0.45f, 0.46f, 0.48f),
            _ => (0.90f, 0.90f, 0.86f),
        };

        /// <summary>A glow part's colour and opacity.</summary>
        public static (float R, float G, float B, float A) GlowColour(byte part) => part switch
        {
            ReentryCore => (1f, 0.92f, 0.65f, 0.85f),
            Retro => (0.72f, 0.86f, 1f, 0.85f),
            _ => (1f, 0.45f, 0.12f, 0.38f),
        };

        /// <summary>A drop pod's real length (heat shield across), metres.</summary>
        public const double LengthM = 2.6;

        /// <summary>The least a pod is drawn on screen, pixels.</summary>
        public const double MinPx = 24;

        /// <summary>
        /// Pods are drawn only when the planet's surface is at least this far from the ship on screen (pixels): closer than that the
        /// stream would be a smudge on the ship's icon.
        /// </summary>
        public const double MinFallPx = 60;

        /// <summary>Share of the fall spent being pushed out of the hatch.</summary>
        public const double EjectShare = 0.07;

        /// <summary>How far out of the hatch the push takes a pod, in pod lengths.</summary>
        public const double EjectLengths = 3;

        /// <summary>How far apart pods come down, at most, as a share of the fall's height either side of the straight line.</summary>
        public const double SpreadShare = 0.18;

        /// <summary>Pod <paramref name="pod"/>'s side of the line down (-1..1), the same each time: the pods of a drop fan out.</summary>
        public static double Spread(int pod)
        {
            double golden = pod * 0.6180339887;
            return 2 * (golden - Math.Floor(golden)) - 1;
        }

        /// <summary>Share of the fall at the end over which the pod shrinks away into the air or onto the ground.</summary>
        public const double FadeShare = 0.08;

        /// <summary>The size a pod is drawn at, metres: its real length, or <see cref="MinPx"/> on screen at <paramref name="ppm"/>.</summary>
        public static double DrawnLengthM(double ppm) => Math.Max(LengthM, ppm > 0 ? MinPx / ppm : LengthM);

        /// <summary>
        /// Where pod <paramref name="pod"/> (0-based) of a stream is <paramref name="sinceStartS"/> game seconds after its start: the share
        /// of its fall done (0..1), or null before it leaves the ship and once it is down. Never coming back: the share only grows.
        /// </summary>
        public static double? Fall(int pod, double sinceStartS, double gapS, double flightS)
        {
            if (pod < 0 || !(flightS > 0))
                return null;
            double f = (sinceStartS - pod * gapS) / flightS;
            return f >= 0 && f < 1 ? f : null;
        }

        /// <summary>
        /// A pod's place (metres from the ship's centre), heading (unit, the way it falls: shield first), size share (1, shrinking to 0
        /// at the end) and glow (0..1, the reentry or retro burn) at <paramref name="fall"/> (0..1) of its fall: from the hatch
        /// <paramref name="hatch"/>, pushed out along <paramref name="outward"/> (unit) <see cref="EjectLengths"/> of
        /// <paramref name="lengthM"/>, then to the planet <paramref name="planet"/> (its centre from the ship's), stopping at its
        /// surface (<paramref name="radiusM"/>) under the ship. Always farther along: never back toward the ship.
        /// </summary>
        public static ((double X, double Y, double Z) At, (double X, double Y, double Z) Heading, double Size, double Glow) Pose(double fall,
            (double X, double Y, double Z) hatch, (double X, double Y, double Z) outward, (double X, double Y, double Z) planet, double radiusM,
            double lengthM, double spread = 0)
        {
            fall = Math.Clamp(fall, 0, 1);
            var pushed = Add(hatch, Scale(outward, EjectLengths * lengthM));
            // Down to the surface below the pushed-out point (the planet's side facing the ship).
            var fromPlanet = Sub(pushed, planet);
            double distance = Length(fromPlanet);
            var up = distance > 1e-9 ? Scale(fromPlanet, 1 / distance) : (0, 0, 1);
            var down = Scale(up, -1);
            var ground = Add(planet, Scale(up, Math.Min(radiusM, distance)));
            if (fall < EjectShare)
            {
                double t = fall / EjectShare;
                // Out of the hatch broadside, turning to fall shield first as it clears the hull.
                return (Lerp(hatch, pushed, Ease(t)), Unit(Lerp(outward, down, Smooth(t)), down), 1, 0);
            }
            double u = (fall - EjectShare) / (1 - EjectShare);
            // Slow off the ship, ever faster toward the planet (a fall, not a cruise); each pod drifts to its own side of the line
            // (spread, -1..1) as it goes, so they come down apart, not in single file.
            double along = Math.Pow(u, 1.6);
            var side = Unit((-down.Y, down.X, 0), (0, 1, 0));
            double drift = spread * Math.Max(4 * lengthM, SpreadShare * (distance - radiusM)) * Smooth(u * 1.5);
            var at = Add(Lerp(pushed, ground, along), Scale(side, drift));
            double size = fall > 1 - FadeShare ? Math.Clamp((1 - fall) / FadeShare, 0, 1) : 1;
            double glow = Smooth((u - 0.55) / 0.35);
            return (at, down, size, glow);
        }

        /// <summary>
        /// Adds the pods of <paramref name="stream"/> in the air at <paramref name="sinceStartS"/> game seconds from its start to
        /// <paramref name="b"/> (frame of <paramref name="hatch"/> and <paramref name="planet"/>, metres from the ship's centre), each
        /// <paramref name="lengthM"/> long. Returns how many were added.
        /// </summary>
        public static int AddStream(ModelMeshBuilder b, DropPodStreamView stream, double sinceStartS, (double X, double Y, double Z) hatch,
            (double X, double Y, double Z) outward, (double X, double Y, double Z) planet, double lengthM)
        {
            int added = 0;
            for (int i = 0; i < stream.Drawn; i++)
            {
                if (Fall(i, sinceStartS, stream.GapS, stream.FlightS) is not { } fall)
                    continue;
                // Pods leave a little apart along the hatch, so a quick stream is not one blob.
                var from = Add(hatch, (0, 0, ((i % 3) - 1) * 0.4 * lengthM));
                var (at, heading, size, glow) = Pose(fall, from, outward, planet, stream.PlanetRadiusM, lengthM, Spread(i));
                if (size <= 0.02)
                    continue;
                double scale = lengthM * size;
                b.AddPlaced(Model, at.X, at.Y, at.Z, heading, scale);
                if (glow > 0.02)
                    b.AddPlaced(stream.Atmosphere ? ReentryGlow(glow) : RetroPlume(glow), at.X, at.Y, at.Z, heading, scale);
                added++;
            }
            return added;
        }

        /// <summary>
        /// Where pods leave a ship and which way they are pushed (ship frame, +X nose, +Y port): the cargo hatch
        /// (<see cref="ShipMapModel.DockingPoints"/>, not a fuel tank's) on the side facing <paramref name="towardY"/> nearest the ship's
        /// middle, else a shuttlebay door on that side, else the ship's middle.
        /// </summary>
        public static ((double X, double Y, double Z) Hatch, (double X, double Y, double Z) Outward) Hatch(ShipMapModel? model, double towardY)
        {
            int side = towardY < 0 ? -1 : 1;
            if (model != null)
            {
                DockingPoint? best = null;
                foreach (var p in model.DockingPoints)
                    if (!p.Fuel && p.Side == side && (best == null || Math.Abs(p.X) < Math.Abs(best.X)))
                        best = p;
                if (best != null)
                    return ((best.X, best.Y, best.Z), (0, side, 0));
                foreach (var bay in model.ShuttleBays)
                    return ((bay.X, bay.Y + side * bay.DoorY, bay.Z), (0, side, 0));
            }
            return ((0, 0, 0), (0, side, 0));
        }

        /// <summary>
        /// One pod, 1 m long, shield forward along +X, middle at the origin: a broad shallow heat shield (dark) in front, a cone tapering
        /// back from it (white, an orange band by the shield) to a small chute canister.
        /// </summary>
        public static readonly Mesh3D Model = BuildModel();

        static Mesh3D BuildModel()
        {
            var b = new ModelMeshBuilder();
            // The heat shield: a shallow dome, front at +0.42.
            b.Revolve(new[] { 0.42, 0.40, 0.35, 0.28, 0.24 }, new[] { 0.0, 0.22, 0.38, 0.47, 0.49 }, Shield);
            // The band, then the cone back to the canister's shoulder.
            b.Revolve(new[] { 0.24, 0.12 }, new[] { 0.49, 0.44 }, Band);
            b.Revolve(new[] { 0.12, -0.34 }, new[] { 0.44, 0.20 }, Shell);
            b.Revolve(new[] { -0.34, -0.36, -0.52 }, new[] { 0.20, 0.13, 0.12 }, Canister);
            b.Cap(-0.52, 0.12, Canister);
            return b.ToMesh();
        }

        /// <summary>
        /// The reentry glow at <paramref name="glow"/> (0..1), pod frame like <see cref="Model"/>: a hot shell over the shield, and an
        /// orange wake trailing behind, longer as it heats up.
        /// </summary>
        public static Mesh3D ReentryGlow(double glow)
        {
            var b = new ModelMeshBuilder();
            double g = Math.Clamp(glow, 0, 1);
            // The shock layer: a hot rounded cap over the shield.
            b.Revolve(new[] { 0.36, 0.46, 0.50 + 0.04 * g, 0.52 + 0.05 * g }, new[] { 0.56 + 0.06 * g, 0.50 + 0.04 * g, 0.32, 0.0 }, ReentryCore);
            // The wake, from the shield's rim back past the canister, longer as it heats up.
            double tail = 0.6 + 1.6 * g;
            b.Revolve(new[] { 0.34, -0.1, -0.1 - 0.5 * tail, -0.1 - tail }, new[] { 0.60 + 0.08 * g, 0.52, 0.32, 0.0 }, ReentryOuter);
            return b.ToMesh();
        }

        /// <summary>The retro plume at <paramref name="glow"/> (0..1), pod frame: fired forward from the shield toward the ground.</summary>
        public static Mesh3D RetroPlume(double glow)
        {
            var b = new ModelMeshBuilder();
            double g = Math.Clamp(glow, 0, 1);
            double length = 0.3 + 1.0 * g;
            foreach (double y in new[] { 0.24, -0.24 })
                b.RevolveAlong(0.36, y, 0, 1, 0, 0, new[] { 0, 0.2 * length, length }, new[] { 0.08, 0.15, 0.0 }, Retro);
            return b.ToMesh();
        }

        static (double X, double Y, double Z) Add((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        static (double X, double Y, double Z) Sub((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        static (double X, double Y, double Z) Scale((double X, double Y, double Z) a, double k) => (a.X * k, a.Y * k, a.Z * k);
        static double Length((double X, double Y, double Z) a) => Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);

        static (double X, double Y, double Z) Lerp((double X, double Y, double Z) a, (double X, double Y, double Z) b, double t)
            => (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        static (double X, double Y, double Z) Unit((double X, double Y, double Z) v, (double X, double Y, double Z) fallback)
        {
            double l = Length(v);
            return l > 1e-9 ? Scale(v, 1 / l) : fallback;
        }

        static double Smooth(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }

        // Pushed out: quick at first, easing off.
        static double Ease(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return 1 - (1 - t) * (1 - t);
        }
    }
}
