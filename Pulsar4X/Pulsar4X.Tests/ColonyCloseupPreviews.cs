using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.GroundCombat;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>
/// The map's 3D close-up (<see cref="ColonyGroundPatch"/>, drawn by <see cref="ColonyPatchRenderer"/>) of the colonies of
/// <see cref="ColonyLayoutPreviews"/>, whole ("close") and over the middle of the town ("near"), for looking at. Written to
/// <c>COLONY_CLOSEUP_DIR</c> (default the temp folder). Explicit: it checks nothing.
/// </summary>
[TestFixture, Explicit]
public class ColonyCloseupPreviews
{
    const int Width = 1600, Height = 1000;

    [Test]
    public void WriteCloseups()
    {
        string folder = Environment.GetEnvironmentVariable("COLONY_CLOSEUP_DIR") ?? Path.Combine(Path.GetTempPath(), "colony-closeup");
        Directory.CreateDirectory(folder);
        // Only some, comma separated, for a quick look.
        string? only = Environment.GetEnvironmentVariable("CLOSEUP_ONLY");
        foreach (var scene in ColonyLayoutPreviews.Scenes().Where(s => string.IsNullOrEmpty(only) || only.Split(',').Contains(s.Name)))
            Write(folder, scene);
    }

    /// <summary>The ground of a scene as the projector sends it, from its saved terrain (<see cref="BattleTerrain.AtColony"/>).</summary>
    internal static ColonyGroundView GroundOf(ColonyLayoutPreviews.Scene scene)
    {
        var saved = scene.Layout.Terrain;
        var game = scene.Colony.Manager!.Game!;
        var made = new BattleTerrainMaker(BodySurfaces.SurfaceFor(scene.Colony.GetDataBlob<ColonyInfoDB>().PlanetEntity), saved.Frame.SiteLatitudeDeg!.Value, saved.Frame.SiteLongitudeDeg!.Value,
            game.StartingGameData.GroundCombatRules[CoreIds.GroundCombatRules].Clash!, sizeM: (saved.LengthM, saved.WidthM)).Make();
        int cells = saved.Columns * saved.Rows;
        return new ColonyGroundView(new GroundMapView(saved.Columns, saved.Rows, saved.CellM, saved.HeightsM.ToArray(), made.Cover, saved.Ground.ToArray(), new float[cells], new int[cells], new int[cells])
        {
            Ways = saved.Ways.ToArray(), WaterDepthM = made.WaterDepthM,
        }, saved.Frame.OriginInTerrainM.X, saved.Frame.OriginInTerrainM.Y, "preview-" + scene.Name);
    }

    internal static ColonyLayoutView ViewOf(ColonyLayoutPreviews.Scene scene)
        => ColonyLayoutViews.Of(ColonyLayoutBuilder.Build(scene.Colony.GetDataBlob<ComponentInstancesDB>(), scene.Colony.Manager!.Game!.StartingGameData), scene.Colony.Manager!.Game!.StartingGameData) with
        {
            Saved = ColonyLayoutViews.Of(scene.Layout),
        };

    static void Write(string folder, ColonyLayoutPreviews.Scene scene)
    {
        var view = ViewOf(scene);
        var ground = GroundOf(scene);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
        double first = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
        double again = watch.Elapsed.TotalMilliseconds;
        (byte, byte, byte) planet = (120, 110, 90);
        int size = ColonyGroundBake.SizeFor(patch.GroundHalfM);
        watch.Restart();
        ColonyGroundBake.Pixels(ground, patch.GroundHalfM, size, planet);
        double bake = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        ColonyGroundBake.Pixels(ground, patch.GroundHalfM, size, planet);
        TestContext.Out.WriteLine($"{scene.Name}: patch {first:0} ms, again {again:0} ms, {patch.Mesh.TriangleCount} triangles ({patch.GroundTriangles} of ground, {patch.WayTriangles} of ways), "
            + $"ground half {patch.GroundHalfM:0} m, bake {size} px in {bake:0} ms, again {watch.Elapsed.TotalMilliseconds:0} ms");

        // Whole: what is built. Near: over the built plot with the most others round it.
        var built = scene.Layout.Plots.Where(p => p.Status == PlotStatus.Built && p.Footprint != null).ToList();
        var corners = built.SelectMany(p => p.Footprint!.Value.Corners()).ToList();
        double minX = corners.Min(p => p.X), maxX = corners.Max(p => p.X), minY = corners.Min(p => p.Y), maxY = corners.Max(p => p.Y);
        var middle = built.MaxBy(p => built.Count(o => (o.Envelope.Centre - p.Envelope.Centre).Length < 350))!.Envelope.Centre;
        double elevation = 32 * Math.PI / 180, span = Math.Max(maxX - minX, (maxY - minY) * Math.Sin(elevation) * Width / Height);
        Draw("whole", new Vec2(0, 0), Width / (2.3 * patch.GroundHalfM), 60);
        Draw("close", new Vec2((minX + maxX) / 2, (minY + maxY) / 2), Width / (1.1 * Math.Max(span, 300)), 32);
        Draw("near", middle, Width / 700.0, 28);

        // East to the right and north up the screen, seen from so many degrees over the ground, lit from the south west.
        void Draw(string name, Vec2 at, double ppm, double degrees) => ShipTexturePreviews.Sheet(folder, $"{scene.Name}-{name}.png", Width, Height, r =>
        {
            double c = Math.Cos(degrees * Math.PI / 180), s = Math.Sin(degrees * Math.PI / 180);
            var frame = new ColonySurfaceFrame(new Orbital.Vector3(0, c, s), new Orbital.Vector3(1, 0, 0), new Orbital.Vector3(0, s, -c), 6.371e6);
            // On the ground there, not at the site's height.
            double up = new GroundMapHeights(ground).Over(at);
            var seen = ColonyPatchRenderer.OnSphere(frame, at.X, at.Y, up);
            // Each sheet has an SDL renderer of its own, often at the last one's address: textures of its own too.
            var renderer = new ColonyPatchRenderer { GroundTextures = new ColonyGroundTextures() };
            renderer.GroundTextures.Wait(patch, planet);
            ColonyTextureAtlas.Shared.Wait();
            var look = System.Diagnostics.Stopwatch.StartNew();
            renderer.Build(patch, frame, Width / 2.0 - seen.X * ppm, Height * 0.55 + seen.Y * ppm, ppm, (-0.55, 0.25, 0.8), planet, 1, viewW: Width, viewH: Height);
            TestContext.Out.WriteLine($"{scene.Name}-{name}: worked out in {look.Elapsed.TotalMilliseconds:0.0} ms");
            renderer.Draw(r);
            ShipTexturePreviews.Label(r, 14, 14, $"{scene.Name}-{name}, {ppm:0.00} px/m", 2);
        });
    }

    /// <summary>The terrain's height over the site's.</summary>
    sealed class GroundMapHeights(ColonyGroundView ground)
    {
        double At(double x, double y)
        {
            var map = ground.Map;
            int c = Math.Clamp((int)(x / map.CellM), 0, map.Columns - 1), r = Math.Clamp((int)(y / map.CellM), 0, map.Rows - 1);
            return map.HeightM[r * map.Columns + c];
        }

        public double Over(Vec2 p) => At(ground.SiteXM + p.X, ground.SiteYM + p.Y) - At(ground.SiteXM, ground.SiteYM);
    }
}
