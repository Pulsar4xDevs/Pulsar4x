using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using SDL3;

namespace Pulsar4X.Tests;

/// <summary>
/// Picture sheets of the ship textures, liveries and damage marks, drawn by <see cref="ShipModelRenderer"/> with no window on screen
/// (SDL's offscreen video driver, or its software renderer when that has no graphics). Explicit: it checks nothing, it is for looking at.
/// <c>SHIP_PREVIEW_OUT</c> is the folder the PNGs go to (default: a folder under the temp path).
/// </summary>
[TestFixture, Explicit, Category("Slow"), NonParallelizable]
public class ShipTexturePreviews
{
    const double Tilt = 40 * Math.PI / 180;

    [Test, Explicit]
    public void WriteSheets()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        var designs = new List<(string Name, ShipMapModel Model, ShipDesign Design)>();
        foreach (string scenario in new[] { "Pulsar4x.Scenario.WarpTechStart", "Pulsar4x.Scenario.ExpanseFlashpoint" })
        {
            var created = GameSetup.NewFromScenario("Data", scenario, 12345);
            var data = created.Game.StartingGameData;
            foreach (var design in created.Faction.Blob<FactionInfoDB>().ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                design.GetOrCreateLayout(data);
                if (ShipMapModels.Of(design, data) is { } model && ShipHullFrame.Of(model.Fine) is { } hull && designs.All(d => d.Name != design.Name))
                {
                    designs.Add((design.Name, model, design));
                    TestContext.Out.WriteLine($"{design.Name}: {hull.Length:0.0} m long, {hull.Girth:0.0} m round, {model.Fine.TriangleCount} triangles, {ShipSkin.For(model.Fine).Bare.Pieces.Length} pieces");
                }
            }
        }
        string[] wanted = (Environment.GetEnvironmentVariable("SHIP_PREVIEW_DESIGNS") ?? "Freighter,Donnager-class Battleship,Sanctum Adroit Gunship,Tachi-class Corvette").Split(',');
        var shown = wanted.Select(w => designs.FirstOrDefault(d => d.Name == w)).Where(d => d.Model != null).ToList();
        if (shown.Count < 3)
            shown = designs.Take(4).ToList();
        var (_, hero, heroDesign) = shown[0];
        var outline = heroDesign.Layout!.ArmorOutlineM;

        ShipTextureAtlas.Shared.Pixels(0);
        SavePixels(Path.Combine(folder, "atlas.png"), ShipTextureAtlas.Shared.Pixels(0), ShipTextureAtlas.Size, ShipTextureAtlas.Height);

        Sheet(folder, "ship-classes.png", 1500, 520 * shown.Count, r =>
        {
            for (int i = 0; i < shown.Count; i++)
                Ship(r, shown[i].Model, shown[i].Name, 0, 520 * i, 1500, 520, 3);
        });
        Sheet(folder, "liveries.png", 1500, 1380, r =>
        {
            for (int i = 0; i < 6; i++)
                Ship(r, hero, $"faction {i + 1}: {ShipLivery.Of(i + 1).Pattern} {ShipLivery.Of(i + 1).Code}", 750 * (i % 2), 460 * (i / 2), 750, 460, i + 1);
        });
        // As the Ship Designer's 3D Preview draws a ship, in liveries a player chose.
        var chosen = new[]
        {
            new ShipLiverySpec("#2B2F38", "#F2B01E", "#ECEEF0", LiveryPattern.Chevrons, 4, "WXYZ"),
            new ShipLiverySpec("#7A1F1F", "#F4F1E6", "#22242A", LiveryPattern.Spine, 0, "NCC-"),
        };
        for (int i = 0; i < chosen.Length; i++)
        {
            var (_, model, design) = shown[2 * i];
            var livery = ShipLivery.Of(3, chosen[i]);
            Sheet(folder, $"designer-preview-{i + 1}.png", 900, 520, r => Pulsar4X.Client.ShipLiveryPreview.Draw(r, new ShipModelRenderer(), model, livery,
                ShipMapModels.HullColourOf(design.Armor.type), 0.32, Tilt, 1, default, 900, 520, true));
        }
        var light = Hurt(outline, 1, 0.9);
        var heavy = Hurt(outline, 3, 0.45);
        Sheet(folder, "damage.png", 1500, 1560, r =>
        {
            Ship(r, hero, "intact", 0, 0, 1500, 520, 3);
            Ship(r, hero, "light damage", 0, 520, 1500, 520, 3, light);
            Ship(r, hero, "heavy damage", 0, 1040, 1500, 520, 3, heavy);
        });
        Sheet(folder, "before-after.png", 1500, 1040, r =>
        {
            Ship(r, hero, "untextured (before)", 0, 0, 1500, 520, null);
            Ship(r, hero, "textured, livery", 0, 520, 1500, 520, 3);
        });
        Sheet(folder, "close-up.png", 1500, 1600, r =>
        {
            Clip(r, 0, 0, 1500, 800, () => Ship(r, hero, "amidships", 0, 0, 1500, 800, 3, light, lengthPx: 4200, focus: 0.55));
            for (int i = 0; i < 2; i++)
                Clip(r, 750 * i, 800, 750, 800, () => Ship(r, shown[i].Model, shown[i].Name + ", stern", 750 * i, 800, 750, 800, 3, lengthPx: 4200, focus: 0.03));
        });
        // Each kind of outside part as a drum 5 m long, side by side with a bit of hull between: few designs show them all.
        var kinds = new[] { ExternalPartKind.Engine, ExternalPartKind.Other, ExternalPartKind.Radiator, ExternalPartKind.Solar, ExternalPartKind.Weapon, ExternalPartKind.Antenna };
        var drums = new ModelMeshBuilder();
        for (int i = 0; i < kinds.Length; i++)
        {
            drums.Revolve(new[] { 6.0 * i - 17.5, 6.0 * i - 12.5 }, new[] { 2.5, 2.5 }, (byte)kinds[i]);
            drums.Revolve(new[] { 6.0 * i - 12.5, 6.0 * i - 11.5 }, new[] { 2.5, 2.5 }, ShipMapModel.Hull);
        }
        var parts = drums.ToMesh();
        Sheet(folder, "parts.png", 1800, 800, r => Ship(r, new ShipMapModel(parts, parts, 160, 160, 160), string.Join(", ", kinds), 0, 0, 1800, 800, 3));
        Sheet(folder, "zoom.png", 1500, 700, r =>
        {
            int x = 20;
            foreach (int px in new[] { 70, 120, 200, 320, 600 })
            {
                Ship(r, hero, $"{px} px", x, 40, px + 30, 600, 3, light, lengthPx: px);
                x += px + 40;
            }
        });
        Sheet(folder, "preview-sheet.png", 2000, 1750, r =>
        {
            Label(r, 20, 12, "CLAUDE STYLE: CRISP HARD SCI-FI", 2);
            for (int i = 0; i < Math.Min(4, shown.Count); i++)
                Ship(r, shown[i].Model, shown[i].Name, 1000 * (i % 2), 50 + 400 * (i / 2), 1000, 400, 3);
            for (int i = 0; i < 3; i++)
                Ship(r, hero, $"livery: faction {i + 4} ({ShipLivery.Of(i + 4).Pattern})", 666 * i, 870, 666, 380, i + 4);
            Ship(r, hero, "intact", 0, 1270, 666, 440, 3);
            Ship(r, hero, "light damage", 666, 1270, 666, 440, 3, light);
            Ship(r, hero, "heavy damage", 1332, 1270, 666, 440, 3, heavy);
        });
    }

    /// <summary>The two looks of a Spaceport: its shuttles and boosters, and a colony of every kind of facility with its runway or its tower.</summary>
    [Test, Explicit]
    public void WriteSpaceportSheet()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        SavePixels(Path.Combine(folder, "atlas.png"), ShipTextureAtlas.Shared.Pixels(0), ShipTextureAtlas.Size, ShipTextureAtlas.Height);
        double l = Math.Sqrt(0.35 * 0.35 + 0.9 * 0.9);
        var styles = Enum.GetValues<SpaceportStyle>();
        Sheet(folder, "spaceport-shuttles.png", 1600, 1200, r =>
        {
            for (int i = 0; i < styles.Length; i++)
            {
                // From over it and from under it, then its booster.
                Model(SpaceportShuttle.ModelFor(styles[i]), 400, 300 + 600 * i, 560, (0.92, 0.38, 0), (0, 0, 1));
                Model(SpaceportShuttle.ModelFor(styles[i]), 400, 500 + 600 * i, 560, (0.92, 0.38, 0), (0, 0, -1));
                Model(SpaceportShuttle.BoosterFor(styles[i]), 1100, 330 + 600 * i, 560, (0.92, 0.38, 0), (0, 0, 1));
                Label(r, 14, 14 + 600 * i, styles[i].ToString(), 2);
            }

            void Model(Mesh3D model, double cx, double cy, double ppm, (double, double, double) nose, (double, double, double) top)
            {
                var turned = SpaceportFerryFlight.Copy(model);
                SpaceportFerryFlight.Orient(model, turned, nose, top, 1);
                var renderer = new ShipModelRenderer();
                renderer.Build(turned, 0, ppm, cx, cy, Tilt, 0.35 / l, -0.9 / l, (200, 200, 200), (90, 175, 255), 1);
                renderer.Draw(r);
            }
        });

        var kinds = new (string Zone, string Op, string Kind, double Height)[]
        {
            ("landing-pad", "disc", "spaceport", 0.5), ("tank", "disc", "fuel", 9), ("dome", "disc", "habitat", 7), ("hall", "rect", "factory", 10),
            ("solar-array", "rect", "power", 2), ("radiator", "rect", "power", 5), ("gantry", "rect", "shipyard", 16), ("yard", "rect", "mine", 0.4),
        };
        var lots = new List<ColonyLotView>();
        var cuts = new List<ColonySideLotView>();
        for (int i = 0; i < kinds.Length; i++)
        {
            double x = -70 + 40 * (i % 4), y = -22 + 40 * (i / 4);
            var cells = new List<ColonyCellView> { new(x, y, 1) };
            lots.Add(new ColonyLotView($"l{i}", kinds[i].Zone, kinds[i].Kind, kinds[i].Kind, 1, 1, 26, 26, kinds[i].Height, 1e5, x - 13, y - 13, 26, 26, cells,
                new List<ColonyZoneView> { new(kinds[i].Zone, kinds[i].Op, -11, -11, 11, 11, 0, kinds[i].Kind == "fuel" ? "fuel" : null, "", 1) }));
            cuts.Add(new ColonySideLotView(i, x - 13, x + 13, kinds[i].Height, cells,
                new List<ColonyPieceView> { new(0, -11, 0, 11, kinds[i].Height) }, new List<ColonyPieceView>()));
        }
        var view = new ColonyLayoutView(166, 80, lots, new ColonySideView(166, 16, 0, 2, 20, cuts));
        foreach (var style in styles)
            Sheet(folder, $"spaceport-colony-{style}.png", 1700, 1300, r =>
            {
                var patch = ColonyGroundPatchBuilder.Build(view, style);
                const double radius = 6.371e6;
                // East to the right and north up the screen, seen from 50 degrees over the ground.
                double c = Math.Cos(50 * Math.PI / 180), s = Math.Sin(50 * Math.PI / 180);
                var frame = new ColonySurfaceFrame(new Orbital.Vector3(0, c, s), new Orbital.Vector3(1, 0, 0), new Orbital.Vector3(0, s, -c), radius);
                const double ppm = 8, cx = 850, cy = 780;
                var renderer = new ColonyPatchRenderer();
                var up = frame.OffsetM(0, 0, 0);
                renderer.Build(patch, frame, cx - up.X * ppm, cy + up.Y * ppm, ppm, (-0.5, 0.35, 0.79), (120, 100, 80), 1);
                ColonyTextureAtlas.Shared.Wait();
                renderer.Draw(r);
                Label(r, 14, 14, style.ToString(), 2);
            });
    }

    /// <summary>The quickstart colony's ground patch, whole and close up on some of its lots.</summary>
    [Test, Explicit]
    public void WriteColonySheet()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var colony = created.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == created.Faction.Id).MaxBy(c => c.Blob<Datablobs.ComponentInstancesDB>().AllComponents.Count)!;
        var view = ColonyLayoutViews.Of(ColonyLayoutBuilder.Build(colony.Blob<Datablobs.ComponentInstancesDB>(), created.Game.StartingGameData));
        var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway);
        TestContext.Out.WriteLine($"{view.LengthM:0} x {view.WidthM:0} m, {patch.Mesh.TriangleCount} triangles, {patch.Skin.Pieces.Length} pieces, simplified {patch.Simplified}");
        foreach (var lot in view.Lots)
            TestContext.Out.WriteLine($"{lot.Name} ({lot.Kind}) x{lot.Cells.Count}, {lot.CellLengthM:0} x {lot.CellWidthM:0} x {lot.HeightM:0} m: "
                + string.Join(", ", lot.Zones.Select(z => $"{z.Id} {z.Op} {z.MaxX - z.MinX:0.0}x{z.MaxY - z.MinY:0.0} {z.Contents}")));
        SavePixels(Path.Combine(folder, "colony-atlas.png"), ColonyTextureAtlas.Paint(), ColonyTextureAtlas.Width, ColonyTextureAtlas.Height);

        Sheet(folder, "colony-whole.png", 1800, 1200, r => Seen(r, 0, 0, 1800, 1200, 0, 0, 1700 / patch.SpanM, "whole"));
        for (int page = 0; page * 6 < view.Lots.Count; page++)
            Sheet(folder, $"colony-lots-{page + 1}.png", 1800, 1200, r =>
            {
                for (int i = 0; i < 6 && page * 6 + i < view.Lots.Count; i++)
                {
                    var lot = view.Lots[page * 6 + i];
                    var cell = lot.Cells[0];
                    double ppm = Math.Clamp(560 / Math.Max(lot.CellLengthM, lot.CellWidthM), 2, 24);
                    Seen(r, 600 * (i % 3), 600 * (i / 3), 600, 600, cell.CentreX, cell.CentreY, ppm, lot.Name);
                }
            });

        // East to the right and north up the screen, seen from 50 degrees over the ground, (x, y) in the middle.
        void Seen(IntPtr r, int left, int top, int w, int h, double x, double y, double ppm, string name) => Clip(r, left, top, w, h, () =>
        {
            double c = Math.Cos(50 * Math.PI / 180), s = Math.Sin(50 * Math.PI / 180);
            var frame = new ColonySurfaceFrame(new Orbital.Vector3(0, c, s), new Orbital.Vector3(1, 0, 0), new Orbital.Vector3(0, s, -c), 6.371e6);
            var at = ColonyPatchRenderer.OnSphere(frame, x, y, 0);
            var renderer = new ColonyPatchRenderer();
            renderer.Build(patch, frame, left + w / 2.0 - at.X * ppm, top + h / 2.0 + at.Y * ppm, ppm, (-0.5, 0.35, 0.79), (120, 110, 90), 1);
            ColonyTextureAtlas.Shared.Wait();
            renderer.Draw(r);
            Label(r, left + 10, top + 10, $"{name}, {ppm:0.0} px/m", 1.5f);
        });
    }

    /// <summary>
    /// The quickstart colony on the ground of its site (the battle map's there), the whole square of it and close up; and the same colony on a
    /// site by a river with roads ("-wet"), to see it fitted round them. It checks nothing.
    /// </summary>
    [Test, Explicit]
    public void WriteColonyGroundSheet()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var colony = created.Game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == created.Faction.Id).MaxBy(c => c.Blob<Datablobs.ComponentInstancesDB>().AllComponents.Count)!;
        var projected = new Engine.Api.GameProjector(created.Game).ProjectEntity(colony, created.Faction.Id);
        var view = projected.GetView<ColonyLayoutView>()!;
        Write("colony-ground", projected.GetView<ColonyGroundView>()!);
        Write("colony-ground-wet", ColonyGroundPatchTests.WetSite(Math.Max(view.LengthM, view.WidthM) / 2, 30));

        void Write(string prefix, ColonyGroundView ground)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var patch = ColonyGroundPatchBuilder.Build(view, SpaceportStyle.Runway, ground);
            long buildMs = watch.ElapsedMilliseconds;
            int cells = view.Lots.Sum(l => l.Cells.Count);
            int moved = view.Lots.Zip(patch.Layout!.Lots).Sum(p => p.First.Cells.Zip(p.Second.Cells).Count(c => c.First != c.Second));
            TestContext.Out.WriteLine($"{prefix} {ground.Key}: built in {buildMs} ms, {patch.Mesh.TriangleCount} triangles, {patch.GroundTriangles} of ground, "
                + $"{patch.WayTriangles} of ways, top {patch.TopM:0.0} m; {moved} of {cells} cells moved, runway at ({patch.Strip?.EastM:0}, {patch.Strip?.NorthM:0}), ways: "
                + string.Join(", ", patch.Ways.GroupBy(w => w.Kind).Select(g => $"{g.Count()} {g.Key}")));
            (byte, byte, byte) planet = (120, 110, 90);
            ColonyGroundTextures.Shared.Wait(patch, planet);
            var (bakeMs, size) = ColonyGroundTextures.Shared.Stats(patch, planet);
            TestContext.Out.WriteLine($"{prefix}: ground baked {size} x {size} ({4L * size * size / (1 << 20)} MB) in {bakeMs:0} ms, {2 * patch.GroundHalfM / size:0.00} m a texel");
            foreach (var (name, ppm) in new[] { ("whole", 1100 / (2 * patch.GroundHalfM)), ("colony", 1500 / patch.ReachM), ("close", 1500 / patch.SpanM), ("near", 3.0) })
                Sheet(folder, $"{prefix}-{name}.png", 1800, 1200, r =>
                {
                    // East to the right and north up the screen, seen from 50 degrees over the ground, lit from the north west.
                    double c = Math.Cos(50 * Math.PI / 180), s = Math.Sin(50 * Math.PI / 180);
                    var frame = new ColonySurfaceFrame(new Orbital.Vector3(0, c, s), new Orbital.Vector3(1, 0, 0), new Orbital.Vector3(0, s, -c), 6.371e6);
                    var at = ColonyPatchRenderer.OnSphere(frame, 0, 0, 0);
                    var renderer = new ColonyPatchRenderer();
                    ColonyTextureAtlas.Shared.Wait();
                    void Frame()
                    {
                        renderer.Build(patch, frame, 900 - at.X * ppm, 600 + at.Y * ppm, ppm, (-0.5, 0.35, 0.79), planet, 1);
                        renderer.Draw(r);
                    }
                    // Frames as the map makes them, its textures made by the first: the patch worked out and drawn, then read back so the
                    // drawing is done; then the picture, drawn once.
                    Frame();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < 10; i++)
                        Frame();
                    SDL.DestroySurface(SDL.RenderReadPixels(r, new SDL.Rect { X = 0, Y = 0, W = 1, H = 1 }));
                    TestContext.Out.WriteLine($"{prefix}-{name}: {watch.Elapsed.TotalMilliseconds / 10:0.0} ms a frame, {renderer.GroundVertices.Length / 3} ground pieces in one textured call, "
                        + $"{renderer.Vertices.Length / 3} pieces on the atlas, {renderer.TriangleCount} triangles kept of {patch.Mesh.TriangleCount}");
                    SDL.SetRenderDrawColor(r, 9, 11, 16, 255);
                    SDL.RenderClear(r);
                    Frame();
                    Label(r, 14, 14, $"{prefix}-{name}, {ppm:0.00} px/m", 2);
                });
        }
    }

    /// <summary>ADA-410: stock designs with their armour taken off, plain, in liveries, close up and beside themselves armoured.</summary>
    [Test, Explicit]
    public void WriteUnarmouredSheets()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        TestContext.Out.WriteLine(folder);
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        var ships = new List<(string Name, ShipMapModel Bare, ShipMapModel Armoured, ShipDesign Design)>();
        foreach (string name in new[] { "Tanker", "Freighter", "Cargo Courier", "Sanctum Adroit Gunship" })
        {
            var armoured = info.ShipDesigns.Values.Single(d => d.Name == name);
            var bare = new ShipDesign(info, name, armoured.Components, (armoured.Armor.type, 0));
            armoured.GetOrCreateLayout(data);
            bare.GetOrCreateLayout(data);
            ships.Add((name, ShipMapModels.Of(bare, data)!, ShipMapModels.Of(armoured, data)!, bare));
            var fine = ships[^1].Bare.Fine;
            TestContext.Out.WriteLine($"{name}: {ships[^1].Bare.Coarse.TriangleCount} / {fine.TriangleCount} triangles, {ShipSkin.For(fine).Bare.Pieces.Length} pieces; armoured {ships[^1].Armoured.Fine.TriangleCount}; "
                + string.Join(", ", fine.Parts.GroupBy(p => p).Select(g => $"{(ExternalPartKind)g.Key} {g.Count()}")));
        }
        ShipTextureAtlas.Shared.Pixels(0);
        SavePixels(Path.Combine(folder, "atlas.png"), ShipTextureAtlas.Shared.Pixels(0), ShipTextureAtlas.Size, ShipTextureAtlas.Height);
        Sheet(folder, "unarmoured-preview.png", 1800, 1500, r =>
        {
            for (int i = 0; i < ships.Count; i++)
                Ship(r, ships[i].Bare, ships[i].Name + ", no armour", 900 * (i % 2), 500 * (i / 2), 900, 500, 3 + i);
            for (int i = 0; i < 3; i++)
                Ship(r, ships[0].Bare, $"livery: faction {i + 7} ({ShipLivery.Of(i + 7).Pattern})", 600 * i, 1000, 600, 500, i + 7);
        });
        Sheet(folder, "unarmoured-vs-armoured.png", 1800, 500 * ships.Count, r =>
        {
            for (int i = 0; i < ships.Count; i++)
            {
                Ship(r, ships[i].Armoured, ships[i].Name + ", armoured", 0, 500 * i, 900, 500, 3);
                Ship(r, ships[i].Bare, ships[i].Name + ", no armour", 900, 500 * i, 900, 500, 3);
            }
        });
        Sheet(folder, "unarmoured-close-up.png", 1600, 1600, r =>
        {
            for (int i = 0; i < 4; i++)
            {
                int x = 800 * (i % 2), y = 800 * (i / 2);
                Clip(r, x, y, 800, 800, () => Ship(r, ships[i / 2].Bare, ships[i / 2].Name, x, y, 800, 800, 3, lengthPx: 3000, focus: i % 2 == 0 ? 0.25 : 0.7));
            }
        });
        Sheet(folder, "unarmoured-zoom.png", 1500, 700, r =>
        {
            int x = 20;
            foreach (int px in new[] { 70, 120, 200, 320, 600 })
            {
                Ship(r, ships[0].Bare, $"{px} px", x, 40, px + 30, 600, 3, lengthPx: px);
                x += px + 40;
            }
        });
        // The designer's 3D layout view (the one with the hull slider), as it paints it.
        var replay = DesignModel3D.ReplayOf(DesignModel3D.From(ShipSceneBuilder.BuildForDesign(ships[0].Design, data)!));
        var size = new System.Numerics.Vector2(1200, 640);
        var camera = new Pulsar4X.Client.XRayCamera();
        camera.Frame(replay.Model!);
        camera.SetView(60, 25);
        camera.Update(System.Numerics.Vector2.Zero, size);
        var xray = new Pulsar4X.Client.XRayRenderer();
        xray.Build(camera, replay, 0, new Pulsar4X.Client.XRayOptions { HullColour = Pulsar4X.Client.XRayHullColour.Plain, HullAlpha = 0.18f, ModuleAlpha = 0.85f, ShowCallouts = false });
        using (var raster = new Pulsar4X.Client.XRayRaster())
        {
            raster.Paint(xray, System.Numerics.Vector2.Zero, size, Pulsar4X.Client.XRayRenderer.Rgba(0.04f, 0.05f, 0.07f, 1));
            var pixels = Enumerable.Range(0, 1200 * 640).SelectMany(i => BitConverter.GetBytes(raster.PixelAt(i % 1200, i / 1200) | 0xFF000000)).ToArray();
            SavePixels(Path.Combine(folder, "unarmoured-designer-xray.png"), pixels, 1200, 640);
        }
        Sheet(folder, "unarmoured-designer-preview.png", 900, 520, r => Pulsar4X.Client.ShipLiveryPreview.Draw(r, new ShipModelRenderer(), ships[0].Bare,
            ShipLivery.Of(3, new ShipLiverySpec("#2B2F38", "#F2B01E", "#ECEEF0", LiveryPattern.Chevrons, 4, "WXYZ")), ShipMapModels.HullColourOf(ships[0].Design), 0.32, Tilt, 1, default, 900, 520, true));
    }

    /// <summary>Stations (docs/plans/stations.md): the first core, one with a drydock, and a bigger yard, as the designer's 3D Preview draws them.</summary>
    [Test, Explicit]
    public void WriteStationSheet()
    {
        string folder = Environment.GetEnvironmentVariable("SHIP_PREVIEW_OUT") ?? Path.Combine(Path.GetTempPath(), "ship-textures");
        Directory.CreateDirectory(folder);
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        var info = created.Faction.Blob<FactionInfoDB>();
        ComponentDesign Part(string templateId, params (string Key, double Value)[] properties)
        {
            info.Data.Unlock(templateId);
            return ComponentDesignFromJson.Create(created.Faction, info.Data, new Blueprints.ComponentDesignBlueprint
            {
                UniqueID = "station-sheet-" + templateId, Name = templateId, TemplateId = templateId,
                Properties = properties.Select(p => new Blueprints.ComponentDesignBlueprint.Property { Key = p.Key, Value = new Newtonsoft.Json.Linq.JValue(p.Value) }).ToList(),
            });
        }
        var quarters = Part("crew-quarters", ("Berths", 100));
        var module = Part("zero-g-module", ("Size", 1000));
        var dock = Part("orbital-drydock", ("Slip Size", 340_000), ("Crew Size", 250));
        var core = new List<(ComponentDesign, int)>
        {
            (Part("ship-command", ("Flag Deck", 0)), 1), (quarters, 2), (Part("steam-turbine-reactor", ("Mass", 72_000)), 1),
            (Part("battery-bank", ("Mass", 2000)), 1), (Part("general-cargo-hold", ("Storage Volume", 5000)), 1),
            (Part("cargo-Shuttlebay", ("Shuttle Count", 4), ("Shuttle Class", 2)), 1), (module, 1),
        };
        var stations = new (string Name, List<(ComponentDesign, int)> Parts)[]
        {
            ("first core", core),
            ("core with a drydock", core.Append((quarters, 3)).Append((dock, 1)).ToList()),
            ("yard", core.Append((quarters, 10)).Append((module, 4)).Append((dock, 3)).ToList()),
        };
        ShipTextureAtlas.Shared.Pixels(0);
        SavePixels(Path.Combine(folder, "atlas.png"), ShipTextureAtlas.Shared.Pixels(0), ShipTextureAtlas.Size, ShipTextureAtlas.Height);
        var armour = data.Armor["stainless-steel-armor"];
        Sheet(folder, "stations.png", 1800, 1500, r =>
        {
            for (int i = 0; i < stations.Length; i++)
            {
                var design = new ShipDesign(info, stations[i].Name, stations[i].Parts, (armour, 1), station: true);
                design.GetOrCreateLayout(data);
                var model = ShipMapModels.Of(design, data)!;
                Ship(r, model, stations[i].Name, 900 * (i % 2), 750 * (i / 2), 900, 750, 3 + i);
                TestContext.Out.WriteLine($"{model.Coarse.TriangleCount} / {model.Fine.TriangleCount} triangles");
            }
            var shown = new ShipDesign(info, "preview", stations[1].Parts, (armour, 1), station: true);
            shown.GetOrCreateLayout(data);
            Clip(r, 900, 750, 900, 520, () => Pulsar4X.Client.ShipLiveryPreview.Draw(r, new ShipModelRenderer(), ShipMapModels.Of(shown, data)!, ShipLivery.Of(3),
                ShipMapModels.HullColourOf(shown), 0.32, Tilt, 1, new System.Numerics.Vector2(900, 750), 900, 520, true));
        });
    }

    // A few damaged plates along the outline, worse with more of them.
    static ShipDamage Hurt(Polygon2 outline, int level, double health)
    {
        var plates = ShipArmorBreaches.Plates(outline, Array.Empty<BayDoorSpan>()).ToList();
        var hit = new Dictionary<string, float>();
        for (int i = 0; i < plates.Count; i++)
            if (i * 7 % 10 < level)
                hit[plates[i].Id] = level > 1 && i % 2 == 0 ? 0 : 0.5f;
        return new ShipDamage(71, ShipArmorBreaches.Of(outline, Array.Empty<BayDoorSpan>(), hit), health);
    }

    internal static void Ship(IntPtr r, ShipMapModel model, string name, int x, int y, int w, int h, int? faction, ShipDamage? damage = null, double lengthPx = 0, double focus = 0.5)
    {
        // A ship with no armour has no hull: the size of all its parts together, as if round.
        (double MinX, double Length, double Girth) hull;
        if (ShipHullFrame.Of(model.Fine) is { } frame)
            hull = (frame.MinX, frame.Length, frame.Girth);
        else
        {
            var points = model.Fine.Points;
            var (xs, ys) = (points.Where((_, i) => i % 3 == 0).ToList(), points.Where((_, i) => i % 3 == 1).ToList());
            hull = (xs.Min(), xs.Max() - xs.Min(), Math.PI * (ys.Max() - ys.Min()));
        }
        const double heading = 0.32;
        double ppm = (lengthPx > 0 ? lengthPx : 0.84 * w) / hull.Length;
        if (lengthPx < w)
            ppm = Math.Min(ppm, w / hull.Length);
        if (lengthPx <= 0)
            ppm = Math.Min(ppm, 0.8 * h / (hull.Length * Math.Sin(heading) * Math.Cos(Tilt) + hull.Girth / Math.PI));
        var mesh = ppm * hull.Length >= MapLod.ShipFineMinPx ? model.Fine : model.Coarse;
        mesh = RefuelHose.WithNodes(mesh, model.DockingPoints);
        double mid = (hull.MinX + focus * hull.Length) * ppm;
        double cx = x + w / 2.0 - mid * Math.Cos(heading), cy = y + h / 2.0 + mid * Math.Sin(heading) * Math.Cos(Tilt);
        var renderer = new ShipModelRenderer();
        // The light from ahead and to starboard, as a star there.
        double l = Math.Sqrt(0.35 * 0.35 + 0.9 * 0.9);
        void Build() => renderer.Build(mesh, heading, ppm, cx, cy, Tilt, 0.35 / l, -0.9 / l, (model.HullR, model.HullG, model.HullB), (90, 175, 255), 1,
            skin: faction == null ? null : ShipSkin.For(mesh), livery: faction is { } f ? ShipLivery.Of(f) : null, damage: damage);
        Build();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
            Build();
        double ms = watch.Elapsed.TotalMilliseconds / 10;
        if (faction == null)
            renderer.Draw(r, new ShipTextureAtlas((_, _, _) => IntPtr.Zero));
        else
            renderer.Draw(r);
        TestContext.Out.WriteLine($"{name}: {renderer.TriangleCount} triangles drawn at {ppm:0.0} px/m, atlas level {ShipTextureAtlas.LevelFor(ppm)}, {ms:0.00} ms a build");
        // The breach notches as ShipIcon.DrawBreaches lays them over the model.
        if (damage?.Breaches != null)
            foreach (var segment in damage.Breaches)
                if (ArmorBreachMesh.Build(segment, hull.Girth / Math.PI) is { } notch)
                {
                    var verts = new SDL.Vertex[notch.VertexCount];
                    for (int i = 0; i < verts.Length; i++)
                    {
                        var (cr, cg, cb) = ArmorBreachShading.Colour(notch.Breached, notch.Rim[i]);
                        double px = notch.Positions[2 * i], py = notch.Positions[2 * i + 1];
                        verts[i] = new SDL.Vertex
                        {
                            Position = new SDL.FPoint
                            {
                                X = (float)(cx + (px * Math.Cos(heading) - py * Math.Sin(heading)) * ppm),
                                Y = (float)(cy - (px * Math.Sin(heading) + py * Math.Cos(heading)) * ppm * Math.Cos(Tilt)),
                            },
                            Color = new SDL.FColor { R = cr / 255f, G = cg / 255f, B = cb / 255f, A = (float)notch.Opacity },
                        };
                    }
                    SDL.RenderGeometry(r, IntPtr.Zero, verts, verts.Length, notch.Indices, notch.Indices.Length);
                }
        Label(r, x + 14, y + 10, name, 1.5f);
    }

    internal static void Clip(IntPtr r, int x, int y, int w, int h, Action draw)
    {
        SDL.SetRenderClipRect(r, new SDL.Rect { X = x, Y = y, W = w, H = h });
        draw();
        SDL.SetRenderClipRect(r, IntPtr.Zero);
    }

    internal static void Label(IntPtr r, float x, float y, string text, float scale)
    {
        SDL.SetRenderScale(r, scale, scale);
        SDL.SetRenderDrawColor(r, 200, 206, 214, 255);
        SDL.RenderDebugText(r, x / scale, y / scale, text);
        SDL.SetRenderScale(r, 1, 1);
    }

    internal static void Sheet(string folder, string name, int width, int height, Action<IntPtr> draw)
    {
        IntPtr window = IntPtr.Zero, renderer = IntPtr.Zero, surface = IntPtr.Zero;
        SDL.SetHint("SDL_VIDEO_DRIVER", "offscreen,dummy");
        Assume.That(SDL.Init(SDL.InitFlags.Video), Is.True, SDL.GetError());
        // SDL's offscreen driver lets go of the graphics library when it closes, and that library's own clean-up then crashes the process
        // when a thread ends (seen with nothing drawn at all): held here, it stays loaded.
        if (OperatingSystem.IsLinux())
            NativeLibrary.TryLoad("libEGL.so.1", out _);
        try
        {
            window = SDL.CreateWindow(name, width, height, SDL.WindowFlags.Hidden);
            renderer = SDL.CreateRenderer(window, "opengl");
            if (renderer == IntPtr.Zero)
                renderer = SDL.CreateRenderer(window, "opengles2");
            if (renderer == IntPtr.Zero)
                renderer = SDL.CreateRenderer(window, "software");
            Assert.That(renderer, Is.Not.EqualTo(IntPtr.Zero), SDL.GetError());
            TestContext.Out.WriteLine($"{name}: {SDL.GetCurrentVideoDriver()} / {SDL.GetRendererName(renderer)}");
            var target = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Target, width, height);
            SDL.SetRenderTarget(renderer, target);
            SDL.SetRenderDrawColor(renderer, 9, 11, 16, 255);
            SDL.RenderClear(renderer);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            draw(renderer);
            surface = SDL.RenderReadPixels(renderer, null);
            Assert.That(surface, Is.Not.EqualTo(IntPtr.Zero), SDL.GetError());
            Assert.That(SDL.SavePNG(surface, Path.Combine(folder, name)), Is.True, SDL.GetError());
        }
        finally
        {
            ShipTextureAtlas.Shared.Release();
            ColonyTextureAtlas.Shared.Release();
            if (surface != IntPtr.Zero)
                SDL.DestroySurface(surface);
            if (renderer != IntPtr.Zero)
                SDL.DestroyRenderer(renderer);
            if (window != IntPtr.Zero)
                SDL.DestroyWindow(window);
            SDL.Quit();
        }
    }

    internal static void SavePixels(string path, byte[] rgba, int width, int height)
    {
        var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
        try
        {
            var surface = SDL.CreateSurfaceFrom(width, height, SDL.PixelFormat.ABGR8888, handle.AddrOfPinnedObject(), width * 4);
            Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
            SDL.DestroySurface(surface);
        }
        finally
        {
            handle.Free();
        }
    }
}
