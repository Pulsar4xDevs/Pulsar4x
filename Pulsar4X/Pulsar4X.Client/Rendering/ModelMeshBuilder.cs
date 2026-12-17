using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Builds a <see cref="Mesh3D"/> for the map's 3D models (<see cref="MissileModel"/>, <see cref="EnginePlume"/>): corners,
    /// triangles wound outward from an axis, their normals and parts.
    /// </summary>
    public sealed class ModelMeshBuilder
    {
        readonly List<float> _points = new();
        readonly List<int> _tris = new();
        readonly List<float> _normals = new();
        readonly List<byte> _parts = new();

        public int Point(double x, double y, double z)
        {
            _points.Add((float)x);
            _points.Add((float)y);
            _points.Add((float)z);
            return _points.Count / 3 - 1;
        }

        // A triangle wound so its normal points away from (ox, oy, oz) (outward from the axis); dropped when degenerate.
        public void Tri(int a, int b, int c, byte part, double ox, double oy, double oz)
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
                for (int j = 0; j < EnginePlume.Segments; j++)
                {
                    double a = 2 * Math.PI * j / EnginePlume.Segments;
                    Point(xs[k], rs[k] * Math.Cos(a), rs[k] * Math.Sin(a));
                }
            for (int k = 0; k + 1 < xs.Length; k++)
            {
                byte p = k < firstSections ? firstPart : part;
                double mx = (xs[k] + xs[k + 1]) / 2;
                for (int j = 0; j < EnginePlume.Segments; j++)
                {
                    int j2 = (j + 1) % EnginePlume.Segments;
                    int a = start + k * EnginePlume.Segments + j, b = start + k * EnginePlume.Segments + j2;
                    int c = start + (k + 1) * EnginePlume.Segments + j, d = start + (k + 1) * EnginePlume.Segments + j2;
                    // Outward from the axis at this station's middle.
                    Tri(a, b, c, p, mx, 0, 0);
                    Tri(c, b, d, p, mx, 0, 0);
                }
            }
        }


        /// <summary>
        /// A surface of revolution about the axis from (<paramref name="ox"/>, <paramref name="oy"/>, <paramref name="oz"/>) along the
        /// unit direction (<paramref name="dx"/>, <paramref name="dy"/>, <paramref name="dz"/>), through stations (s along the
        /// axis, r). The ring's first side lies along d × Z (port for an axis astern), so along -X it is <see cref="Revolve"/>'s.
        /// </summary>
        public void RevolveAlong(double ox, double oy, double oz, double dx, double dy, double dz, double[] ss, double[] rs, byte part,
            int firstSections = 0, byte firstPart = 0)
        {
            // u = d x Z (or +Y for an axis along Z), v = u x d.
            double ux = dy, uy = -dx, uz = 0;
            double ul = Math.Sqrt(ux * ux + uy * uy);
            if (ul < 1e-9)
                (ux, uy, ul) = (0, 1, 1);
            ux /= ul;
            uy /= ul;
            double vx = uy * dz - uz * dy, vy = uz * dx - ux * dz, vz = ux * dy - uy * dx;
            int start = _points.Count / 3;
            for (int k = 0; k < ss.Length; k++)
                for (int j = 0; j < EnginePlume.Segments; j++)
                {
                    double a = 2 * Math.PI * j / EnginePlume.Segments;
                    double c = rs[k] * Math.Cos(a), s = rs[k] * Math.Sin(a);
                    Point(ox + dx * ss[k] + c * ux + s * vx, oy + dy * ss[k] + c * uy + s * vy, oz + dz * ss[k] + c * uz + s * vz);
                }
            for (int k = 0; k + 1 < ss.Length; k++)
            {
                byte p = k < firstSections ? firstPart : part;
                double ms = (ss[k] + ss[k + 1]) / 2;
                double mx = ox + dx * ms, my = oy + dy * ms, mz = oz + dz * ms;
                for (int j = 0; j < EnginePlume.Segments; j++)
                {
                    int j2 = (j + 1) % EnginePlume.Segments;
                    int a = start + k * EnginePlume.Segments + j, b = start + k * EnginePlume.Segments + j2;
                    int c = start + (k + 1) * EnginePlume.Segments + j, d = start + (k + 1) * EnginePlume.Segments + j2;
                    Tri(a, b, c, p, mx, my, mz);
                    Tri(c, b, d, p, mx, my, mz);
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
            for (int j = 0; j < EnginePlume.Segments; j++)
            {
                double a = 2 * Math.PI * j / EnginePlume.Segments;
                Point(x, r * Math.Cos(a), r * Math.Sin(a));
            }
            for (int j = 0; j < EnginePlume.Segments; j++)
                Tri(centre, first + j, first + (j + 1) % EnginePlume.Segments, part, x + 1, 0, 0);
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
