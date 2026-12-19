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

        /// <summary>True for a self-lit plume triangle.</summary>
        public static bool IsPlume(byte part) => part is PlumeCore or PlumeOuter;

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
                Add(b, n.X, n.Y, n.Z, n.AftX, n.AftY, n.AftZ, LipShare * n.RadiusM, ShipLengthM(n.RadiusM, throttle));
            return b.ToMesh();
        }

        /// <summary>Only the plumes of <see cref="WithPlumes"/> (for a view that draws the ship itself), or null when idle.</summary>
        public static Mesh3D? PlumesOnly(IReadOnlyList<EngineNozzle>? nozzles, double throttle)
        {
            if (!(throttle > 0) || nozzles is not { Count: > 0 })
                return null;
            var b = new ModelMeshBuilder();
            foreach (var n in nozzles)
                Add(b, n.X, n.Y, n.Z, n.AftX, n.AftY, n.AftZ, LipShare * n.RadiusM, ShipLengthM(n.RadiusM, throttle));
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
