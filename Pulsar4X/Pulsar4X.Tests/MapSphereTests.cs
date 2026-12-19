using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Map 3D phase 3 (docs/plans/map-3d.md): the bodies' levels of detail, the texture cache's least-recently-used eviction, the
/// sphere mesh's duplicated seam, and the body and view frames.
/// </summary>
[TestFixture]
public class MapSphereTests
{
    [TestCase(0.5, BodyLod.Dot)]
    [TestCase(2.99, BodyLod.Dot)]
    [TestCase(3, BodyLod.Disc)]
    [TestCase(47.9, BodyLod.Disc)]
    [TestCase(48, BodyLod.Sphere)]
    [TestCase(399, BodyLod.Sphere)]
    [TestCase(400, BodyLod.FineSphere)]
    [TestCase(1e6, BodyLod.FineSphere)]
    public void Lod_PicksByRadiusOnScreen(double radiusPx, BodyLod expected)
    {
        Assert.That(MapLod.ForBody(radiusPx), Is.EqualTo(expected));
    }

    [Test]
    public void Lod_FineHasMoreTexture_MeshEdgesStaySmall()
    {
        Assert.That(MapLod.TextureWidth(BodyLod.FineSphere), Is.EqualTo(2048));
        Assert.That(MapLod.TextureWidth(BodyLod.Sphere), Is.EqualTo(512));
        // Below the patch, a mesh's equator edges are 10 px or less on screen (no facets to see).
        for (double r = MapLod.BodySphereMinPx; r < MapLod.PatchMinPx; r += 1)
            Assert.That(2 * Math.PI * r / MapLod.MeshSegments(r), Is.LessThanOrEqualTo(10), $"radius {r} px");
    }

    static BodySurfaceParams Body(int seed) => new(seed, SurfaceStyle.Rocky, 1e6, 0.3, -20, 0, 0, 0, 0, 0);

    [Test]
    public void Cache_EvictsTheLeastRecentlyUsed()
    {
        var created = new List<IntPtr>();
        var destroyed = new List<IntPtr>();
        int next = 1;
        const int W = 32; // 32 x 16 x 4 = 2 KB a texture
        var cache = new BodySurfaceCache(3 * W * (W / 2) * 4,
            (_, pixels, w, h) =>
            {
                Assert.That(pixels.Length, Is.EqualTo(w * h * 4));
                var t = (IntPtr)next++;
                created.Add(t);
                return t;
            },
            t => destroyed.Add(t), inline: true);

        // The first call fills (inline); the second makes the texture.
        IntPtr Get(int seed) { cache.TryTexture(new(Body(seed), W), IntPtr.Zero); return cache.TryTexture(new(Body(seed), W), IntPtr.Zero); }

        var a = Get(1);
        var b = Get(2);
        var c = Get(3);
        Assert.That(new[] { a, b, c }, Has.All.Not.EqualTo(IntPtr.Zero));
        Assert.That(cache.Count, Is.EqualTo(3));

        Get(1); // a is now the most recently used; b the least
        Get(4);
        Assert.That(cache.Count, Is.EqualTo(3));
        Assert.That(destroyed, Is.EqualTo(new[] { b }));
        Assert.That(cache.Contains(new(Body(2), W)), Is.False);
        Assert.That(cache.Contains(new(Body(1), W)), Is.True);
        Assert.That(cache.Bytes, Is.LessThanOrEqualTo(3 * W * (W / 2) * 4));
    }

    [Test]
    public void Cache_SameKeyIsOneTexture()
    {
        int made = 0;
        var cache = new BodySurfaceCache(1 << 20, (_, _, _, _) => (IntPtr)(++made), _ => { }, inline: true);
        var key = new BodySurfaceCache.Key(Body(9), 16);
        cache.TryTexture(key, IntPtr.Zero);
        var first = cache.TryTexture(key, IntPtr.Zero);
        var second = cache.TryTexture(new BodySurfaceCache.Key(Body(9), 16), IntPtr.Zero);
        Assert.That(second, Is.EqualTo(first));
        Assert.That(made, Is.EqualTo(1));
        Assert.That(cache.TryMeanColour(Body(9)), Is.Not.Null);
    }

    [Test]
    public void SphereMesh_SeamColumnIsDuplicated()
    {
        var mesh = SphereMesh.For(32);
        int cols = mesh.SegmentsLon + 1;
        Assert.That(mesh.VertexCount, Is.EqualTo(cols * (mesh.SegmentsLat + 1)));
        for (int j = 0; j <= mesh.SegmentsLat; j++)
        {
            int first = j * cols, last = j * cols + mesh.SegmentsLon;
            for (int k = 0; k < 3; k++)
                Assert.That(mesh.Unit[3 * last + k], Is.EqualTo(mesh.Unit[3 * first + k]).Within(1e-6), $"row {j}");
            Assert.That(mesh.Uv[2 * first], Is.EqualTo(0f));
            Assert.That(mesh.Uv[2 * last], Is.EqualTo(1f));
            Assert.That(mesh.Uv[2 * last + 1], Is.EqualTo(mesh.Uv[2 * first + 1]));
        }
        // No triangle reaches across the seam: within a triangle u never jumps by more than one column.
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            float u0 = mesh.Uv[2 * mesh.Indices[t]], u1 = mesh.Uv[2 * mesh.Indices[t + 1]], u2 = mesh.Uv[2 * mesh.Indices[t + 2]];
            float span = Math.Max(u0, Math.Max(u1, u2)) - Math.Min(u0, Math.Min(u1, u2));
            Assert.That(span, Is.LessThanOrEqualTo(1f / mesh.SegmentsLon + 1e-6f));
        }
    }

    [Test]
    public void SphereMesh_TrianglesFaceOutward()
    {
        var mesh = SphereMesh.For(16);
        for (int t = 0; t < mesh.Indices.Length; t += 3)
        {
            int a = mesh.Indices[t], b = mesh.Indices[t + 1], c = mesh.Indices[t + 2];
            double ax = mesh.Unit[3 * a], ay = mesh.Unit[3 * a + 1], az = mesh.Unit[3 * a + 2];
            double bx = mesh.Unit[3 * b] - ax, by = mesh.Unit[3 * b + 1] - ay, bz = mesh.Unit[3 * b + 2] - az;
            double cx = mesh.Unit[3 * c] - ax, cy = mesh.Unit[3 * c + 1] - ay, cz = mesh.Unit[3 * c + 2] - az;
            double nx = by * cz - bz * cy, ny = bz * cx - bx * cz, nz = bx * cy - by * cx;
            Assert.That(Math.Sqrt(nx * nx + ny * ny + nz * nz), Is.GreaterThan(0), "no degenerate pole triangles");
            Assert.That(nx * ax + ny * ay + nz * az, Is.GreaterThan(0));
        }
    }

    /// <summary>The big-sphere patch takes a screen point back to the same place on the body, and the same texture coordinate,
    /// as the mesh drawer puts there: a mesh vertex drawn by the mesh's frames lands under the patch's sample of that pixel.</summary>
    [TestCase(0.0, 0.0, 0.0)]
    [TestCase(1.1, 0.41, 0.96)]
    [TestCase(4.0, -0.3, 0.5)]
    public void Patch_SamplesTheMeshesPlaceAndTexture(double spin, double axialTilt, double viewTilt)
    {
        var mesh = SphereMesh.For(32);
        var axes = MapFrames.BodyAxesInView(spin, axialTilt, viewTilt);
        const double Cx = 640, Cy = 360, R = 5000;
        int checkedVerts = 0;
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            double ux = mesh.Unit[3 * v], uy = mesh.Unit[3 * v + 1], uz = mesh.Unit[3 * v + 2];
            // Where SphereDrawer puts the vertex: world, then view (same as BodyToWorld then WorldToView).
            var w = MapFrames.BodyToWorld(ux, uy, uz, spin, axialTilt);
            var (vx, vy, vz) = MapFrames.WorldToView(w.x, w.y, w.z, viewTilt);
            var (ax, ay, az) = axes.ToView(ux, uy, uz);
            Assert.That(ax, Is.EqualTo(vx).Within(1e-9));
            Assert.That(ay, Is.EqualTo(vy).Within(1e-9));
            Assert.That(az, Is.EqualTo(vz).Within(1e-9));
            if (vz < 0.05)
                continue; // far side or on the limb
            double sx = Cx + vx * R, sy = Cy - vy * R;
            var (bx, by, bz) = SpherePatch.ScreenToBody(sx, sy, Cx, Cy, R, axes);
            Assert.That(bx, Is.EqualTo(ux).Within(1e-6));
            Assert.That(by, Is.EqualTo(uy).Within(1e-6));
            Assert.That(bz, Is.EqualTo(uz).Within(1e-6));
            var (u, tv) = SpherePatch.Uv(bx, by, bz);
            Assert.That(tv, Is.EqualTo(mesh.Uv[2 * v + 1]).Within(1e-5));
            bool pole = Math.Abs(uz) > 0.9999, seam = mesh.Uv[2 * v] is 0f or 1f;
            if (!pole && !seam)
                Assert.That(u, Is.EqualTo(mesh.Uv[2 * v]).Within(1e-5));
            checkedVerts++;
        }
        Assert.That(checkedVerts, Is.GreaterThan(100));
    }

    /// <summary>The patch's detail noise comes in only where the texture is coarse on screen (a planet at a ship's zoom), is
    /// always on without a texture, and is a smooth, bounded, repeatable noise.</summary>
    [Test]
    public void Patch_DetailWhereTheTextureIsCoarse()
    {
        Assert.That(SpherePatch.DetailWeight(330, 2048), Is.EqualTo(0));   // a texel about 1 px
        Assert.That(SpherePatch.DetailWeight(1.7e7, 2048), Is.EqualTo(1)); // Earth at 4e11 px/AU: a texel 52,000 px
        Assert.That(SpherePatch.DetailWeight(500, 0), Is.EqualTo(1));
        double mid = SpherePatch.DetailWeight(1280, 2048);                   // Earth at 3e7 px/AU: a texel about 4 px
        Assert.That(mid, Is.GreaterThan(0).And.LessThan(1));

        var rng = new Random(5);
        for (int i = 0; i < 2000; i++)
        {
            double x = rng.NextDouble() * 1e6, y = rng.NextDouble() * 1e6, z = rng.NextDouble() * 1e6;
            float n = SpherePatch.DetailNoise(x, y, z);
            Assert.That(n, Is.InRange(-1f, 1f));
            Assert.That(SpherePatch.DetailNoise(x, y, z), Is.EqualTo(n));
            Assert.That(Math.Abs(SpherePatch.DetailNoise(x + 1e-4, y, z) - n), Is.LessThan(0.01), "smooth");
        }
    }

    /// <summary>The sphere's light: the night side at its ambient, full sun at 1, a soft terminator, the half-lit ground
    /// brighter than plain Lambert, and never darker toward the star.</summary>
    [Test]
    public void Shade_NightReadable_DayNotWashedOut()
    {
        Assert.That(SphereDrawer.Shade(-0.5), Is.EqualTo(SphereDrawer.Ambient));
        Assert.That(SphereDrawer.Shade(1), Is.EqualTo(1f).Within(1e-6));
        Assert.That(SphereDrawer.Ambient, Is.GreaterThan(LitDisc.Ambient));
        Assert.That(SphereDrawer.Shade(0), Is.GreaterThan(SphereDrawer.Ambient).And.LessThan(0.5f), "a soft edge at the terminator");
        float lambert = LitDisc.Ambient + (1 - LitDisc.Ambient) * 0.3f;
        Assert.That(SphereDrawer.Shade(0.3), Is.GreaterThan(lambert + 0.1f), "half-lit ground lifted");
        for (double c = -1; c < 1; c += 0.01)
            Assert.That(SphereDrawer.Shade(c + 0.01), Is.GreaterThanOrEqualTo(SphereDrawer.Shade(c)));
    }

    [Test]
    public void Frames_RoundTrip()
    {
        var (x, y, z) = (0.3, -0.5, 0.81);
        var w = MapFrames.BodyToWorld(x, y, z, 1.1, 0.4);
        var back = MapFrames.WorldToBody(w.x, w.y, w.z, 1.1, 0.4);
        Assert.That(back.x, Is.EqualTo(x).Within(1e-12));
        Assert.That(back.y, Is.EqualTo(y).Within(1e-12));
        Assert.That(back.z, Is.EqualTo(z).Within(1e-12));
        var v = MapFrames.WorldToView(x, y, z, 0.9);
        var wb = MapFrames.ViewToWorld(v.x, v.y, v.z, 0.9);
        Assert.That(wb.x, Is.EqualTo(x).Within(1e-12));
        Assert.That(wb.y, Is.EqualTo(y).Within(1e-12));
        Assert.That(wb.z, Is.EqualTo(z).Within(1e-12));
        // No camera tilt: view is world. A body's north pole with no axial tilt points at a top-down viewer.
        Assert.That(MapFrames.WorldToView(x, y, z, 0), Is.EqualTo((x, y, z)));
        Assert.That(MapFrames.BodyToWorld(0, 0, 1, 2.0, 0).z, Is.EqualTo(1).Within(1e-12));
    }
}
