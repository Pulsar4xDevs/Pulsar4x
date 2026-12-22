using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// The exhaust plume of an engine for the map's 3D models (plumes job, generalised from the map-zoom job's missile plume):
    /// a bell of hot gas from the nozzle's lip, widening just behind it and tapering to a point, along the exhaust direction. The
    /// first stretch is the bright core (<see cref="PlumeCore"/>), the rest the dimmer outer gas (<see cref="PlumeOuter"/>); both are
    /// drawn self-lit and see-through by <see cref="ShipModelRenderer"/>. A missile's plume (<see cref="MissileModel.WithPlume"/>)
    /// leaves its tail straight astern, its length by its thrust; a ship's leaves each engine's nozzle
    /// (<see cref="ShipMapModel.Nozzles"/>), its length and brightness by the share of full thrust the engines fire at now
    /// (<see cref="NewtonMoveView.ThrottleFraction"/>), and there is none while they are idle. Visual only.
    /// </summary>
    public static class EnginePlume
    {
        /// <summary>Part of the plume's bright inner triangles.</summary>
        public const byte PlumeCore = 254;
        /// <summary>Part of the plume's outer, dimmer triangles.</summary>
        public const byte PlumeOuter = 253;
        /// <summary>Sides round a plume (and a missile's body).</summary>
        public const int Segments = 14;

        /// <summary>A ship's plume length at full thrust, in nozzle-lip diameters.</summary>
        public const double ShipPlumeDiameters = 8;
        /// <summary>The shortest a ship's plume gets while its engines fire at all, as a share of its full-thrust length.</summary>
        public const double MinLengthShare = 0.2;
        /// <summary>A ship's plume brightness (its alpha's scale) at the least thrust; full thrust is 1.</summary>
        public const double MinGlow = 0.35;
        /// <summary>The plume's gas starts this share of the nozzle lip's radius across (the lip is the bell's outer rim).</summary>
        public const double LipShare = 0.8;

        /// <summary>True for a self-lit plume triangle (a missile's two parts, or a ship's vacuum plume layer bands).</summary>
        public static bool IsPlume(byte part) => part is PlumeCore or PlumeOuter || IsVacuumBand(part);

        // ---- The ship's vacuum plume (plume upgrade 1222) ----
        // In space there is no ambient pressure to shock the exhaust, so no Mach diamonds: an under-expanded plume leaves the nozzle
        // white-hot and fans out smoothly into a wide, soft veil that fades both outward and downstream. It is drawn as three nested
        // see-through layers (white-hot core, luminous plume, faint outer veil), each in three bands along the exhaust (near, middle,
        // far), every layer and band its own part so the renderer fades them separately.

        /// <summary>The layers of a ship's vacuum plume, inside out.</summary>
        public const int CoreLayer = 0, PlumeLayer = 1, VeilLayer = 2;
        /// <summary>Layers, and bands along the exhaust per layer.</summary>
        public const int Layers = 3, Bands = 3;
        /// <summary>The first vacuum band part; the parts run <see cref="VacuumBandFirst"/> .. +8 (layer * 3 + band).</summary>
        public const byte VacuumBandFirst = 224;

        /// <summary>The part of <paramref name="layer"/>'s <paramref name="band"/> (0 at the nozzle, 2 farthest).</summary>
        public static byte VacuumBand(int layer, int band) => (byte)(VacuumBandFirst + Bands * layer + band);

        /// <summary>True for a ship vacuum plume part.</summary>
        public static bool IsVacuumBand(byte part) => part >= VacuumBandFirst && part < VacuumBandFirst + Layers * Bands;

        /// <summary>A vacuum band part's layer and band.</summary>
        public static (int Layer, int Band) LayerBandOf(byte part) => ((part - VacuumBandFirst) / Bands, (part - VacuumBandFirst) % Bands);

        /// <summary>
        /// Each layer's stations along the exhaust (share of the plume's length) and radii (share of the gas's radius at the nozzle):
        /// the core short and closing to a point, the plume and the veil widening all the way (no waist, no shock rings). Four
        /// stations make three bands.
        /// </summary>
        static readonly double[][] LayerStations =
        {
            new[] { 0, 0.05, 0.13, 0.24 },
            new[] { 0, 0.1, 0.32, 0.62 },
            new[] { 0, 0.18, 0.5, 1.0 },
        };

        static readonly double[][] LayerRadii =
        {
            new[] { 0.9, 0.8, 0.5, 0 },
            new[] { 0.95, 1.4, 1.75, 1.9 },
            new[] { 1.0, 1.9, 2.6, VeilSpread },
        };

        /// <summary>The veil's widest radius, at the plume's far end, as a share of the gas's radius at the nozzle.</summary>
        public const double VeilSpread = 3.0;

        /// <summary>Each layer band's opacity at full glow (before the flicker): fading outward (layer) and downstream (band).</summary>
        static readonly float[][] BandAlpha =
        {
            new[] { 0.95f, 0.8f, 0.55f },
            new[] { 0.55f, 0.38f, 0.2f },
            new[] { 0.22f, 0.12f, 0.045f },
        };

        /// <summary>A vacuum layer band's opacity at full glow, before <see cref="Shimmer"/>.</summary>
        public static float BandOpacity(int layer, int band) => BandAlpha[layer][band];

        /// <summary>
        /// Adds a ship's vacuum plume to <paramref name="b"/>: <see cref="Layers"/> nested layers, each <see cref="Bands"/> bands
        /// along the exhaust (<see cref="VacuumBand"/>), leaving (<paramref name="ox"/>, <paramref name="oy"/>, <paramref name="oz"/>)
        /// along the unit exhaust direction (<paramref name="dx"/>, <paramref name="dy"/>, <paramref name="dz"/>), its gas
        /// <paramref name="nozzleRadiusM"/> across at the nozzle, the veil <paramref name="lengthM"/> long. Nothing for a length of 0.
        /// </summary>
        public static void AddVacuum(ModelMeshBuilder b, double ox, double oy, double oz, double dx, double dy, double dz, double nozzleRadiusM, double lengthM)
        {
            if (!(lengthM > 0) || !(nozzleRadiusM > 0))
                return;
            double l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!(l > 0))
                return;
            (dx, dy, dz) = (dx / l, dy / l, dz / l);
            // Outer layer first, so a renderer that keeps draw order for equal depths lays the core over it.
            for (int layer = Layers - 1; layer >= 0; layer--)
            {
                var s = LayerStations[layer];
                var r = LayerRadii[layer];
                for (int band = 0; band < Bands; band++)
                    b.RevolveAlong(ox, oy, oz, dx, dy, dz, new[] { s[band] * lengthM, s[band + 1] * lengthM },
                        new[] { r[band] * nozzleRadiusM, r[band + 1] * nozzleRadiusM }, VacuumBand(layer, band));
            }
        }

        /// <summary>How far the flicker moves a band's brightness either way (a share).</summary>
        public const double ShimmerAmplitude = 0.12;

        /// <summary>
        /// The plume's smooth flicker at <paramref name="timeSeconds"/> for <paramref name="layer"/>'s <paramref name="band"/>: a
        /// factor within 1 ± <see cref="ShimmerAmplitude"/>, from two slow sines (under 3 Hz, so it shimmers and never strobes)
        /// whose phase runs downstream band to band. The same time and band always give the same factor.
        /// </summary>
        public static double Shimmer(double timeSeconds, int layer, int band)
        {
            double phase = 1.1 * band + 0.7 * layer;
            double wave = 0.6 * Math.Sin(2 * Math.PI * 1.7 * timeSeconds - phase) + 0.4 * Math.Sin(2 * Math.PI * 2.9 * timeSeconds - 1.3 * phase + 0.5);
            return 1 + ShimmerAmplitude * wave;
        }

        /// <summary>What an engine burns, for the plume's tint.</summary>
        public enum Propellant { Default, Hydrolox, Methalox, Kerolox, Solid, Electric }

        /// <summary>
        /// The propellant named by a fuel's id or name (<paramref name="fuel"/>; the engine's fuel cargo id): methalox, hydrolox
        /// (hydrogen), kerolox (kerosene, RP-1), solid, or electric (xenon, argon, krypton, ion); <see cref="Propellant.Default"/>
        /// for anything else or none.
        /// </summary>
        public static Propellant PropellantOf(string? fuel)
        {
            if (string.IsNullOrWhiteSpace(fuel))
                return Propellant.Default;
            string f = fuel.ToLowerInvariant();
            if (f.Contains("methalox") || f.Contains("methane"))
                return Propellant.Methalox;
            if (f.Contains("hydrolox") || f.Contains("hydrogen"))
                return Propellant.Hydrolox;
            if (f.Contains("kerolox") || f.Contains("kerosene") || f.Contains("rp-1") || f.Contains("rp1"))
                return Propellant.Kerolox;
            if (f.Contains("solid"))
                return Propellant.Solid;
            if (f.Contains("xenon") || f.Contains("argon") || f.Contains("krypton") || f.Contains("ion") || f.Contains("electric"))
                return Propellant.Electric;
            return Propellant.Default;
        }

        /// <summary>
        /// The luminous plume's colour (0..1) for <paramref name="propellant"/>: blue-violet for methalox, white-blue for hydrolox,
        /// warm amber-white for kerolox and solid, cyan-blue for electric, a hot pale blue-white by default.
        /// </summary>
        public static (float R, float G, float B) Tint(Propellant propellant) => propellant switch
        {
            Propellant.Methalox => (0.62f, 0.6f, 1f),
            Propellant.Hydrolox => (0.78f, 0.86f, 1f),
            Propellant.Kerolox => (1f, 0.72f, 0.4f),
            Propellant.Solid => (1f, 0.78f, 0.5f),
            Propellant.Electric => (0.4f, 0.85f, 1f),
            _ => (0.82f, 0.86f, 1f),
        };

        /// <summary>The white-hot core's colour: near white, leaning a little toward the tint.</summary>
        public static (float R, float G, float B) CoreColour((float R, float G, float B) tint)
            => (0.85f + 0.15f * tint.R, 0.85f + 0.15f * tint.G, 0.85f + 0.15f * tint.B);

        /// <summary>
        /// The colour and opacity (0..1) of a vacuum plume part <paramref name="part"/> at <paramref name="glow"/> (<see cref="Glow"/>)
        /// and time <paramref name="timeSeconds"/> for <paramref name="propellant"/>: the core white-hot, the plume and veil the tint,
        /// the opacity <see cref="BandOpacity"/> times the glow and the <see cref="Shimmer"/>, never above 1.
        /// </summary>
        public static (float R, float G, float B, float A) VacuumColour(byte part, double glow, double timeSeconds, Propellant propellant)
        {
            var (layer, band) = LayerBandOf(part);
            var tint = Tint(propellant);
            var (r, g, b) = layer == CoreLayer ? CoreColour(tint) : tint;
            double a = BandOpacity(layer, band) * Math.Clamp(glow, 0, 1) * Shimmer(timeSeconds, layer, band);
            return (r, g, b, (float)Math.Clamp(a, 0, 1));
        }

        /// <summary>
        /// A ship's plume length (m) from a nozzle lip <paramref name="lipRadiusM"/> across at <paramref name="throttle"/> (share of full
        /// thrust): <see cref="ShipPlumeDiameters"/> lip diameters at full thrust, by the square root of the throttle, never under
        /// <see cref="MinLengthShare"/> of that while firing; 0 when the engines are idle (throttle 0 or less).
        /// </summary>
        public static double ShipLengthM(double lipRadiusM, double throttle)
        {
            if (!(throttle > 0) || !(lipRadiusM > 0))
                return 0;
            return ShipPlumeDiameters * 2 * lipRadiusM * Math.Max(MinLengthShare, Math.Sqrt(Math.Min(1, throttle)));
        }

        /// <summary>A ship's plume brightness at <paramref name="throttle"/>: 0 when idle, <see cref="MinGlow"/> up to 1 at full thrust.</summary>
        public static double Glow(double throttle)
            => !(throttle > 0) ? 0 : MinGlow + (1 - MinGlow) * Math.Min(1, throttle);

        /// <summary>
        /// Adds a plume <paramref name="lengthM"/> long to <paramref name="b"/>, leaving (<paramref name="ox"/>, <paramref name="oy"/>,
        /// <paramref name="oz"/>) along the unit exhaust direction (<paramref name="dx"/>, <paramref name="dy"/>, <paramref name="dz"/>),
        /// its gas <paramref name="nozzleRadiusM"/> across at the nozzle. Nothing for a length of 0.
        /// </summary>
        public static void Add(ModelMeshBuilder b, double ox, double oy, double oz, double dx, double dy, double dz, double nozzleRadiusM, double lengthM)
        {
            if (!(lengthM > 0) || !(nozzleRadiusM > 0))
                return;
            double l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!(l > 0))
                return;
            if (Math.Abs(l - 1) > 1e-12)
                (dx, dy, dz) = (dx / l, dy / l, dz / l);
            var ss = new[] { 0, 0.12 * lengthM, 0.35 * lengthM, 0.7 * lengthM, lengthM };
            var rs = new[] { nozzleRadiusM, nozzleRadiusM * 1.8, nozzleRadiusM * 1.6, nozzleRadiusM * 0.8, 0 };
            b.RevolveAlong(ox, oy, oz, dx, dy, dz, ss, rs, PlumeOuter, firstSections: 2, firstPart: PlumeCore);
        }

        /// <summary>
        /// <paramref name="model"/> with a plume from each of <paramref name="nozzles"/> for engines firing at
        /// <paramref name="throttle"/> (<see cref="ShipLengthM"/>); the model itself when they are idle or it has no nozzles.
        /// </summary>
        public static Mesh3D WithPlumes(Mesh3D model, IReadOnlyList<EngineNozzle>? nozzles, double throttle)
        {
            if (!(throttle > 0) || nozzles is not { Count: > 0 })
                return model;
            var b = new ModelMeshBuilder();
            b.Add(model);
            foreach (var n in nozzles)
                AddVacuum(b, n.X, n.Y, n.Z, n.AftX, n.AftY, n.AftZ, LipShare * n.RadiusM, ShipLengthM(n.RadiusM, throttle));
            return b.ToMesh();
        }

        /// <summary>Only the plumes of <see cref="WithPlumes"/> (for a view that draws the ship itself), or null when idle.</summary>
        public static Mesh3D? PlumesOnly(IReadOnlyList<EngineNozzle>? nozzles, double throttle)
        {
            if (!(throttle > 0) || nozzles is not { Count: > 0 })
                return null;
            var b = new ModelMeshBuilder();
            foreach (var n in nozzles)
                AddVacuum(b, n.X, n.Y, n.Z, n.AftX, n.AftY, n.AftZ, LipShare * n.RadiusM, ShipLengthM(n.RadiusM, throttle));
            return b.ToMesh();
        }

        /// <summary>
        /// The engines' nozzles in the plan, for the flat hull drawing before the 3D model comes in: one per engine part that shows
        /// outside the hull (<see cref="ExternalPartKind.Engine"/> zones of a slot taken together), at the middle of its aft edge
        /// along its <see cref="ExternalPartShape.AftX"/>, <see cref="ExternalPartShape.AftY"/>, half as wide as the part is across.
        /// Z is 0 (the plan).
        /// </summary>
        public static List<EngineNozzle> FlatNozzles(IReadOnlyList<ExternalPartShape>? parts)
        {
            var nozzles = new List<EngineNozzle>();
            if (parts == null)
                return nozzles;
            var groups = new Dictionary<string, List<ExternalPartShape>>(StringComparer.Ordinal);
            int unnamed = 0;
            foreach (var p in parts)
            {
                if (p.Kind != ExternalPartKind.Engine || p.PolygonM.Length < 6)
                    continue;
                string key = string.IsNullOrEmpty(p.SlotId) ? "#" + unnamed++ : p.SlotId;
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<ExternalPartShape>();
                list.Add(p);
            }
            foreach (var list in groups.Values)
            {
                double ax = list[0].AftX, ay = list[0].AftY;
                double al = Math.Sqrt(ax * ax + ay * ay);
                (ax, ay) = al > 0 ? (ax / al, ay / al) : (-1, 0);
                // Along the exhaust (s) and across it (t).
                double maxS = double.MinValue, minT = double.MaxValue, maxT = double.MinValue;
                foreach (var p in list)
                    for (int i = 0; i + 1 < p.PolygonM.Length; i += 2)
                    {
                        double x = p.PolygonM[i], y = p.PolygonM[i + 1];
                        double s = x * ax + y * ay, t = -x * ay + y * ax;
                        maxS = Math.Max(maxS, s);
                        minT = Math.Min(minT, t);
                        maxT = Math.Max(maxT, t);
                    }
                double tm = (minT + maxT) / 2;
                // Back from (s, t) to the plan: x = s ax - t ay, y = s ay + t ax.
                nozzles.Add(new EngineNozzle(maxS * ax - tm * ay, maxS * ay + tm * ax, 0, ax, ay, 0, (maxT - minT) / 2));
            }
            return nozzles;
        }

        /// <summary>
        /// A flat flame for the plan drawing (closed outline, flat x,y metres, ship frame) from <paramref name="n"/> at
        /// <paramref name="throttle"/>: a spike as long as the 3D plume, its base <see cref="LipShare"/> of the lip across. Null when idle.
        /// </summary>
        public static double[]? FlatFlame(EngineNozzle n, double throttle)
        {
            double len = ShipLengthM(n.RadiusM, throttle);
            if (!(len > 0))
                return null;
            double w = LipShare * n.RadiusM;
            double ax = n.AftX, ay = n.AftY;
            double al = Math.Sqrt(ax * ax + ay * ay);
            (ax, ay) = al > 0 ? (ax / al, ay / al) : (-1, 0);
            return new[]
            {
                n.X - ay * w, n.Y + ax * w,
                n.X + ax * len, n.Y + ay * len,
                n.X + ay * w, n.Y - ax * w,
                n.X - ay * w, n.Y + ax * w,
            };
        }
    }
}
