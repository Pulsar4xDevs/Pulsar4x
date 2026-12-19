using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A missile as a 3D model for the map at close zoom (map-zoom item 4): its plan outline turned about its long axis (a
    /// round body, nose at +X, the same frame as the outline), a flat cap at the tail, and, while the engine burns, an exhaust
    /// plume behind it whose length goes with the thrust. Drawn by <see cref="ShipModelRenderer"/>; plume triangles are self-lit
    /// (<see cref="PlumeCore"/>, <see cref="PlumeOuter"/>). Visual only.
    /// </summary>
    public static class MissileModel
    {
        /// <summary>Part of the plume's bright inner triangles (<see cref="EnginePlume.PlumeCore"/>).</summary>
        public const byte PlumeCore = EnginePlume.PlumeCore;
        /// <summary>Part of the plume's outer, dimmer triangles (<see cref="EnginePlume.PlumeOuter"/>).</summary>
        public const byte PlumeOuter = EnginePlume.PlumeOuter;
        /// <summary>Sides round the body.</summary>
        public const int Segments = EnginePlume.Segments;
        /// <summary>Stations along the body.</summary>
        public const int Stations = 18;
        /// <summary>Thrust (N) whose plume is <see cref="PlumeDiameters"/> body diameters long.</summary>
        public const double ReferenceThrustN = 5000;
        /// <summary>Plume length at the reference thrust, in body diameters.</summary>
        public const double PlumeDiameters = 6;

        static readonly ConditionalWeakTable<double[], Mesh3D> Bodies = new();

        /// <summary>True for a self-lit plume triangle.</summary>
        public static bool IsPlume(byte part) => EnginePlume.IsPlume(part);

        /// <summary>The plume's length in metres for a body <paramref name="diameterM"/> across under <paramref name="thrustN"/>:
        /// <see cref="PlumeDiameters"/> diameters at <see cref="ReferenceThrustN"/>, by the square root of the thrust, within 0.4×
        /// to 4× that.</summary>
        public static double PlumeLengthM(double diameterM, double thrustN)
            => PlumeDiameters * diameterM * Math.Clamp(Math.Sqrt(Math.Max(0, thrustN) / ReferenceThrustN), 0.4, 4);

        /// <summary>The radius of a closed plan outline (flat x, y) at <paramref name="x"/>: the largest |y| where it crosses x.</summary>
        public static double RadiusAt(double[] outline, double x)
        {
            double r = 0;
            int n = outline.Length / 2;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double x1 = outline[2 * i], y1 = outline[2 * i + 1], x2 = outline[2 * j], y2 = outline[2 * j + 1];
                if (x1 == x2 || x < Math.Min(x1, x2) || x > Math.Max(x1, x2))
                    continue;
                double y = y1 + (y2 - y1) * (x - x1) / (x2 - x1);
                r = Math.Max(r, Math.Abs(y));
            }
            return r;
        }

        /// <summary>The body turned from <paramref name="outline"/>, one per outline array.</summary>
        public static Mesh3D Body(double[] outline) => Bodies.GetValue(outline, Build);

        static Mesh3D Build(double[] outline)
        {
            var (minX, maxX) = XRange(outline);
            var b = new ModelMeshBuilder();
            double len = maxX - minX;
            var xs = new double[Stations + 1];
            var rs = new double[Stations + 1];
            for (int k = 0; k <= Stations; k++)
            {
                // Closer stations toward the nose, where the profile curves.
                double t = (double)k / Stations;
                xs[k] = minX + len * (1 - (1 - t) * (1 - t) * 0.5 - 0.5 * (1 - t));
                rs[k] = k == Stations ? 0 : RadiusAt(outline, Math.Clamp(xs[k], minX + 1e-6 * len, maxX - 1e-6 * len));
            }
            xs[0] = minX;
            b.Revolve(xs, rs, ModelPart.Hull);
            b.Cap(minX, rs[0], ModelPart.Hull);
            return b.ToMesh();
        }

        /// <summary>The body with a plume <paramref name="plumeLengthM"/> long behind its tail.</summary>
        public static Mesh3D WithPlume(double[] outline, double plumeLengthM)
        {
            var body = Body(outline);
            if (!(plumeLengthM > 0))
                return body;
            var (minX, maxX) = XRange(outline);
            double nozzle = 0.7 * RadiusAt(outline, minX + 1e-3 * (maxX - minX));
            var b = new ModelMeshBuilder();
            b.Add(body);
            // The shared engine plume (the ships' too), leaving the tail's centre straight astern.
            EnginePlume.Add(b, minX, 0, 0, -1, 0, 0, nozzle, plumeLengthM);
            return b.ToMesh();
        }

        static (double min, double max) XRange(double[] outline)
        {
            double minX = double.MaxValue, maxX = double.MinValue;
            for (int i = 0; i + 1 < outline.Length; i += 2)
            {
                minX = Math.Min(minX, outline[i]);
                maxX = Math.Max(maxX, outline[i]);
            }
            return (minX, maxX);
        }

        static class ModelPart
        {
            public const byte Hull = ShipMapModel.Hull;
        }
    }
}
