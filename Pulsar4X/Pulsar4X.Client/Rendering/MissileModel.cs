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
        /// <summary>Part of the plume's bright inner triangles.</summary>
        public const byte PlumeCore = 254;
        /// <summary>Part of the plume's outer, dimmer triangles.</summary>
        public const byte PlumeOuter = 253;
        /// <summary>Sides round the body.</summary>
        public const int Segments = 14;
        /// <summary>Stations along the body.</summary>
        public const int Stations = 18;
        /// <summary>Thrust (N) whose plume is <see cref="PlumeDiameters"/> body diameters long.</summary>
        public const double ReferenceThrustN = 5000;
        /// <summary>Plume length at the reference thrust, in body diameters.</summary>
        public const double PlumeDiameters = 3;

        static readonly ConditionalWeakTable<double[], Mesh3D> Bodies = new();

        /// <summary>True for a self-lit plume triangle.</summary>
        public static bool IsPlume(byte part) => part is PlumeCore or PlumeOuter;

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
            var b = new Builder();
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
            var b = new Builder();
            b.Add(body);
            // A bell of hot gas: widening just behind the nozzle, then tapering to a point. The first stretch is the bright core.
            var xs = new[] { minX, minX - 0.12 * plumeLengthM, minX - 0.35 * plumeLengthM, minX - 0.7 * plumeLengthM, minX - plumeLengthM };
            var rs = new[] { nozzle, nozzle * 1.35, nozzle * 1.2, nozzle * 0.6, 0 };
            b.Revolve(xs, rs, PlumeOuter, firstSections: 2, firstPart: PlumeCore);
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

        sealed class Builder
        {
            readonly List<float> _points = new();
            readonly List<int> _tris = new();
            readonly List<float> _normals = new();
            readonly List<byte> _parts = new();

            int Point(double x, double y, double z)
            {
                _points.Add((float)x);
                _points.Add((float)y);
                _points.Add((float)z);
                return _points.Count / 3 - 1;
            }

            // A triangle wound so its normal points away from (ox, oy, oz) (outward from the axis); dropped when degenerate.
            void Tri(int a, int b, int c, byte part, double ox, double oy, double oz)
            {
                double ax = _points[3 * a], ay = _points[3 * a + 1], az = _points[3 * a + 2];
                double ux = _points[3 * b] - ax, uy = _points[3 * b + 1] - ay, uz = _points[3 * b + 2] - az;
                double vx = _points[3 * c] - ax, vy = _points[3 * c + 1] - ay, vz = _points[3 * c + 2] - az;
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                double l = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (l < 1e-12)
                    return;
                double cx = (ax + _points[3 * b] + _points[3 * c]) / 3 - ox;
                double cy = (ay + _points[3 * b + 1] + _points[3 * c + 1]) / 3 - oy;
                double cz = (az + _points[3 * b + 2] + _points[3 * c + 2]) / 3 - oz;
                if (nx * cx + ny * cy + nz * cz < 0)
                {
                    (b, c) = (c, b);
                    (nx, ny, nz) = (-nx, -ny, -nz);
                }
                _tris.Add(a);
                _tris.Add(b);
                _tris.Add(c);
                _normals.Add((float)(nx / l));
                _normals.Add((float)(ny / l));
                _normals.Add((float)(nz / l));
                _parts.Add(part);
            }

            /// <summary>A surface of revolution about X through stations (x, r).</summary>
            public void Revolve(double[] xs, double[] rs, byte part, int firstSections = 0, byte firstPart = 0)
            {
                int start = _points.Count / 3;
                for (int k = 0; k < xs.Length; k++)
                    for (int j = 0; j < Segments; j++)
                    {
                        double a = 2 * Math.PI * j / Segments;
                        Point(xs[k], rs[k] * Math.Cos(a), rs[k] * Math.Sin(a));
                    }
                for (int k = 0; k + 1 < xs.Length; k++)
                {
                    byte p = k < firstSections ? firstPart : part;
                    double mx = (xs[k] + xs[k + 1]) / 2;
                    for (int j = 0; j < Segments; j++)
                    {
                        int j2 = (j + 1) % Segments;
                        int a = start + k * Segments + j, b = start + k * Segments + j2;
                        int c = start + (k + 1) * Segments + j, d = start + (k + 1) * Segments + j2;
                        // Outward from the axis at this station's middle.
                        Tri(a, b, c, p, mx, 0, 0);
                        Tri(c, b, d, p, mx, 0, 0);
                    }
                }
            }

            /// <summary>A flat disc closing the body at x, facing -X.</summary>
            public void Cap(double x, double r, byte part)
            {
                if (!(r > 0))
                    return;
                int centre = Point(x, 0, 0);
                int first = _points.Count / 3;
                for (int j = 0; j < Segments; j++)
                {
                    double a = 2 * Math.PI * j / Segments;
                    Point(x, r * Math.Cos(a), r * Math.Sin(a));
                }
                for (int j = 0; j < Segments; j++)
                    Tri(centre, first + j, first + (j + 1) % Segments, part, x + 1, 0, 0);
            }

            public void Add(Mesh3D mesh)
            {
                int offset = _points.Count / 3;
                _points.AddRange(mesh.Points);
                foreach (int t in mesh.Triangles)
                    _tris.Add(t + offset);
                _normals.AddRange(mesh.Normals);
                _parts.AddRange(mesh.Parts);
            }

            public Mesh3D ToMesh() => new(_points.ToArray(), _tris.ToArray(), _normals.ToArray(), _parts.ToArray());
        }
    }
}
