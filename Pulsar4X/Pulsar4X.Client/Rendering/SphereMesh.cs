using System;
using System.Collections.Concurrent;
using Pulsar4X.Api.Surfaces;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// A latitude-longitude sphere for a body on the map: unit positions in the body's frame (+Z north, longitude 0 on +X, as
    /// <see cref="BodySurface"/>), equirectangular UVs matching <see cref="BodySurfaceTexture"/>, and outward-wound triangles.
    /// The column at longitude ±180° is duplicated (u = 0 and u = 1) so the texture does not wrap backwards across the seam.
    /// </summary>
    public sealed class SphereMesh
    {
        public int SegmentsLon { get; }
        public int SegmentsLat { get; }
        /// <summary>x, y, z per vertex, unit length.</summary>
        public float[] Unit { get; }
        /// <summary>u, v per vertex: u 0 at longitude -180°, v 0 at the north pole.</summary>
        public float[] Uv { get; }
        public int[] Indices { get; }
        public int VertexCount => Unit.Length / 3;

        static readonly ConcurrentDictionary<int, SphereMesh> s_byLon = new();

        /// <summary>The shared mesh with <paramref name="segmentsLon"/> segments round (half as many pole to pole).</summary>
        public static SphereMesh For(int segmentsLon) => s_byLon.GetOrAdd(segmentsLon, s => new SphereMesh(s, s / 2));

        public SphereMesh(int segmentsLon, int segmentsLat)
        {
            SegmentsLon = segmentsLon;
            SegmentsLat = segmentsLat;
            int cols = segmentsLon + 1, rows = segmentsLat + 1;
            Unit = new float[cols * rows * 3];
            Uv = new float[cols * rows * 2];
            for (int j = 0; j < rows; j++)
            {
                double lat = 90 - 180.0 * j / segmentsLat;
                for (int i = 0; i < cols; i++)
                {
                    double lon = -180 + 360.0 * i / segmentsLon;
                    var (x, y, z) = BodySurface.ToUnit(lat, lon);
                    int v = j * cols + i;
                    Unit[3 * v] = (float)x;
                    Unit[3 * v + 1] = (float)y;
                    Unit[3 * v + 2] = (float)z;
                    Uv[2 * v] = (float)i / segmentsLon;
                    Uv[2 * v + 1] = (float)j / segmentsLat;
                }
            }
            // Two triangles per quad; at a pole row one of the two is degenerate and is left out.
            var indices = new System.Collections.Generic.List<int>(segmentsLon * segmentsLat * 6);
            for (int j = 0; j < segmentsLat; j++)
            {
                for (int i = 0; i < segmentsLon; i++)
                {
                    int a = j * cols + i, b = a + 1, c = a + cols, d = c + 1;
                    if (j > 0)
                        AddOutward(indices, a, c, b);
                    if (j < segmentsLat - 1)
                        AddOutward(indices, b, c, d);
                }
            }
            Indices = indices.ToArray();
        }

        // Adds the triangle wound so its normal points away from the centre.
        void AddOutward(System.Collections.Generic.List<int> indices, int a, int b, int c)
        {
            var (ax, ay, az) = (Unit[3 * a], Unit[3 * a + 1], Unit[3 * a + 2]);
            var (bx, by, bz) = (Unit[3 * b] - ax, Unit[3 * b + 1] - ay, Unit[3 * b + 2] - az);
            var (cx, cy, cz) = (Unit[3 * c] - ax, Unit[3 * c + 1] - ay, Unit[3 * c + 2] - az);
            double nx = by * cz - bz * cy, ny = bz * cx - bx * cz, nz = bx * cy - by * cx;
            bool outward = nx * ax + ny * ay + nz * az >= 0;
            indices.Add(a);
            indices.Add(outward ? b : c);
            indices.Add(outward ? c : b);
        }

        /// <summary>A radius per vertex for a lumpy small body: 1 plus the surface height over the body radius, kept between 0.6
        /// and 1.4 so the lumps stay plausible.</summary>
        public float[] LumpyRadii(BodySurface surface)
        {
            var radii = new float[VertexCount];
            double r = Math.Max(1, surface.Params.RadiusM);
            for (int v = 0; v < radii.Length; v++)
            {
                var s = surface.SampleAt(Unit[3 * v], Unit[3 * v + 1], Unit[3 * v + 2]);
                radii[v] = (float)Math.Clamp(1 + s.HeightM / r, 0.6, 1.4);
            }
            return radii;
        }
    }
}
