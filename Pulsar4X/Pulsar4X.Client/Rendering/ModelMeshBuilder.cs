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
        readonly List<float> _uvs = new();
        readonly List<uint> _colours = new();
        readonly List<ushort> _modules = new();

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

        /// <summary>
        /// A closed body through cross-sections along X: section k at <paramref name="xs"/>[k] has the corners
        /// (<paramref name="ys"/>[k][j], <paramref name="zs"/>[k][j]), the same count in each, going round. The side between sections
        /// k and k+1 from corner j to j+1 is part <paramref name="part"/>(k, j); the two ends are closed flat in part
        /// <paramref name="endPart"/>. Each section must be convex round its corners' middle.
        /// </summary>
        public void Loft(double[] xs, double[][] ys, double[][] zs, Func<int, int, byte> part, byte endPart)
        {
            int m = ys[0].Length;
            int start = _points.Count / 3;
            var cy = new double[xs.Length];
            var cz = new double[xs.Length];
            for (int k = 0; k < xs.Length; k++)
            {
                for (int j = 0; j < m; j++)
                {
                    Point(xs[k], ys[k][j], zs[k][j]);
                    cy[k] += ys[k][j] / m;
                    cz[k] += zs[k][j] / m;
                }
            }
            for (int k = 0; k + 1 < xs.Length; k++)
            {
                double mx = (xs[k] + xs[k + 1]) / 2, my = (cy[k] + cy[k + 1]) / 2, mz = (cz[k] + cz[k + 1]) / 2;
                for (int j = 0; j < m; j++)
                {
                    int j2 = (j + 1) % m;
                    int a = start + k * m + j, b = start + k * m + j2, c = start + (k + 1) * m + j, d = start + (k + 1) * m + j2;
                    byte p = part(k, j);
                    Tri(a, b, c, p, mx, my, mz);
                    Tri(c, b, d, p, mx, my, mz);
                }
            }
            // The ends: a fan from each end section's middle, facing away from the body.
            int last = xs.Length - 1;
            foreach (var (k, inward) in new[] { (0, xs[1] - xs[0]), (last, xs[last - 1] - xs[last]) })
            {
                int centre = Point(xs[k], cy[k], cz[k]);
                for (int j = 0; j < m; j++)
                    Tri(centre, start + k * m + j, start + k * m + (j + 1) % m, endPart, xs[k] + inward, cy[k], cz[k]);
            }
        }

        /// <summary>
        /// Adds <paramref name="mesh"/> turned so its +X lies along the unit <paramref name="forward"/> and its +Z as near up (+Z) as
        /// that allows, scaled by <paramref name="scale"/>, its origin moved to (<paramref name="ox"/>, <paramref name="oy"/>,
        /// <paramref name="oz"/>).
        /// </summary>
        public void AddPlaced(Mesh3D mesh, double ox, double oy, double oz, (double X, double Y, double Z) forward, double scale)
        {
            var (fx, fy, fz) = forward;
            // Side = Z x forward (port for a nose along +X); up = forward x side.
            double sx = -fy, sy = fx, sz = 0;
            double sl = Math.Sqrt(sx * sx + sy * sy);
            if (sl < 1e-9)
                (sx, sy, sl) = (0, 1, 1);
            sx /= sl;
            sy /= sl;
            double ux = fy * sz - fz * sy, uy = fz * sx - fx * sz, uz = fx * sy - fy * sx;
            AddTurned(mesh, ox, oy, oz, (fx, fy, fz), (sx, sy, sz), (ux, uy, uz), scale);
        }

        /// <summary>
        /// Adds <paramref name="mesh"/> turned so its +X lies along the unit <paramref name="forward"/> and its +Z as near
        /// <paramref name="up"/> as that allows (rolled, a refuelling shuttle's belly to the hull), scaled by <paramref name="scale"/>,
        /// its origin moved to (<paramref name="ox"/>, <paramref name="oy"/>, <paramref name="oz"/>). An up along forward is taken as +Z.
        /// </summary>
        public void AddPlaced(Mesh3D mesh, double ox, double oy, double oz, (double X, double Y, double Z) forward,
            (double X, double Y, double Z) up, double scale)
        {
            var (fx, fy, fz) = forward;
            // Side = up x forward (port for a nose along +X, up +Z); up again = forward x side.
            double sx = up.Y * fz - up.Z * fy, sy = up.Z * fx - up.X * fz, sz = up.X * fy - up.Y * fx;
            double sl = Math.Sqrt(sx * sx + sy * sy + sz * sz);
            if (sl < 1e-9)
            {
                AddPlaced(mesh, ox, oy, oz, forward, scale);
                return;
            }
            sx /= sl;
            sy /= sl;
            sz /= sl;
            double ux = fy * sz - fz * sy, uy = fz * sx - fx * sz, uz = fx * sy - fy * sx;
            AddTurned(mesh, ox, oy, oz, (fx, fy, fz), (sx, sy, sz), (ux, uy, uz), scale);
        }

        // The mesh's X, Y, Z along forward, side and up (unit, square to each other), scaled, its origin moved to (ox, oy, oz).
        void AddTurned(Mesh3D mesh, double ox, double oy, double oz, (double X, double Y, double Z) f, (double X, double Y, double Z) s,
            (double X, double Y, double Z) u, double scale)
        {
            var (fx, fy, fz) = f;
            var (sx, sy, sz) = s;
            var (ux, uy, uz) = u;
            int offset = _points.Count / 3;
            var p = mesh.Points;
            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                double x = p[i] * scale, y = p[i + 1] * scale, z = p[i + 2] * scale;
                Point(ox + x * fx + y * sx + z * ux, oy + x * fy + y * sy + z * uy, oz + x * fz + y * sz + z * uz);
            }
            foreach (int t in mesh.Triangles)
                _tris.Add(t + offset);
            var n = mesh.Normals;
            for (int i = 0; i + 2 < n.Length; i += 3)
            {
                double x = n[i], y = n[i + 1], z = n[i + 2];
                _normals.Add((float)(x * fx + y * sx + z * ux));
                _normals.Add((float)(x * fy + y * sy + z * uy));
                _normals.Add((float)(x * fz + y * sz + z * uz));
            }
            AddUvs(mesh.Uvs);
            AddColours(mesh);
            _parts.AddRange(mesh.Parts);
        }

        public void Add(Mesh3D mesh)
        {
            int offset = _points.Count / 3;
            _points.AddRange(mesh.Points);
            foreach (int t in mesh.Triangles)
                _tris.Add(t + offset);
            _normals.AddRange(mesh.Normals);
            AddUvs(mesh.Uvs);
            AddColours(mesh);
            _parts.AddRange(mesh.Parts);
        }

        // The colours of a mesh about to be added; the triangles before it with none are 0.
        void AddColours(Mesh3D mesh)
        {
            if (mesh.Colours == null)
                return;
            PadColours();
            _colours.AddRange(mesh.Colours);
            if (mesh.Modules != null)
                _modules.AddRange(mesh.Modules);
            else
                _modules.AddRange(new ushort[mesh.TriangleCount]);
        }

        void PadColours()
        {
            while (_colours.Count < _parts.Count)
            {
                _colours.Add(0);
                _modules.Add(0);
            }
        }

        /// <summary>Adds one textured piece of a triangle that faces <paramref name="normal"/>, its corners in their own order.</summary>
        public void TexturedTri(in SkinPiece piece, System.Numerics.Vector3 normal, byte part)
        {
            AddUvs(new[] { piece.A.Uv.X, piece.A.Uv.Y, piece.B.Uv.X, piece.B.Uv.Y, piece.C.Uv.X, piece.C.Uv.Y });
            foreach (var at in new[] { piece.A.At, piece.B.At, piece.C.At })
                _tris.Add(Point(at.X, at.Y, at.Z));
            _normals.Add(normal.X);
            _normals.Add(normal.Y);
            _normals.Add(normal.Z);
            _parts.Add(part);
        }

        // The texture coordinates of triangles about to be added; the ones before them with none are marked so (NaN).
        void AddUvs(float[]? uvs)
        {
            if (uvs == null)
                return;
            PadUvs();
            _uvs.AddRange(uvs);
        }

        void PadUvs()
        {
            while (_uvs.Count < 6 * _parts.Count)
                _uvs.Add(float.NaN);
        }

        public int TriangleCount => _parts.Count;

        public Mesh3D ToMesh()
        {
            if (_uvs.Count > 0)
                PadUvs();
            if (_colours.Count > 0)
                PadColours();
            return new(_points.ToArray(), _tris.ToArray(), _normals.ToArray(), _parts.ToArray())
            {
                Uvs = _uvs.Count > 0 ? _uvs.ToArray() : null,
                Colours = _colours.Count > 0 ? _colours.ToArray() : null,
                Modules = _colours.Count > 0 ? _modules.ToArray() : null,
            };
        }
    }
}
