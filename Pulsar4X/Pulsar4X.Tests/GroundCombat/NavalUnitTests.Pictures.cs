using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.GroundCombat;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using SDL3;

namespace Pulsar4X.Tests.GroundCombat;

public partial class NavalUnitTests
{
    /// <summary>What is seen of a unit from outside: no face without a surface or a way that it looks, and nothing far off, which would send the camera away.</summary>
    static void AreSound(IEnumerable<(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal)> faces, string what)
    {
        var all = faces.ToList();
        Assert.That(all, Is.Not.Empty, what);
        Assert.That(all.All(f => MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True, $"{what}: every face looks some way");
        Assert.That(all.SelectMany(f => new[] { f.A, f.B, f.C }).All(p => float.IsFinite(p.X + p.Y + p.Z) && p.Length() < 30), Is.True, $"{what}: near the unit");
    }

    static void InTheDesigner(int width, int height, Action<HeadlessClient, GroundDesignViewer> look)
    {
        BattleTests.FullField();
        var world = new ArmyTests.World(ArmyTests.NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, width, height);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            GroundForcesSource.Refresh();
            look(screen, viewer);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }

    static void Open(HeadlessClient screen, string design)
    {
        DesignPanel.GetInstance().OpenDesigner(DesignTabs.GroundUnit, design);
        screen.Frame(4);
    }

    [Test]
    public void TheDesigner_ShowsAHullASkirtAndWhatDrivesThem_FromEverySide() => InTheDesigner(1360, 860, (screen, viewer) =>
    {
        foreach (var (design, figures) in new[]
        {
            (PatrolBoat, new[] { "gear.exterior.vessel", "marine-waterjet." }), (Gunboat, new[] { "gear.exterior.vessel", "marine-propeller." }),
            (LandingShip, new[] { "gear.exterior.vessel", "marine-propeller.", "vehicle-deck.", "troop-bench." }),
            (Hovercraft, new[] { "hover-skirt.", "gear.thrust-fans.1", "gear.thrust-fans.-1" }), (Amphibious, new[] { "gear.swim-drive.1", "gear.swim-drive.-1", "gear.swim-drive.vane", "truck-axle." }),
        })
        {
            Open(screen, design);
            foreach (var look in Enum.GetValues<GroundDesignViewer.Look>())
            {
                viewer.Looks = look;
                screen.Frame(2);
                foreach (var (slot, figure) in viewer.FiguresForTest.Where(f => f.Value.Count > 0))
                    AreSound(figure.Select(f => (f.A, f.B, f.C, f.Normal)), $"{design}, {look}, {slot}");
                foreach (string slot in figures.Where(f => look == GroundDesignViewer.Look.Outside || !f.StartsWith("gear.")))
                    Assert.That(viewer.FiguresForTest.Any(f => f.Key.StartsWith(slot) && f.Value.Count > 0), Is.True, $"{design}, {look}: {slot}");
            }
            // The camera is as near as it is for any vehicle; the landing ship is more than twice as long as the others.
            Assert.That(viewer.Camera.Distance, Is.InRange(5, design == LandingShip ? 60 : 40), design);
        }
    });

    [Test]
    public void TheStats_SayHowDeepItLies_AndHowFastItIsOnWaterAndOnLand() => InTheDesigner(1360, 860, (screen, _) => Assert.Multiple(() =>
    {
        Dictionary<string, string> Of(string id)
        {
            var design = Field.Data.GroundDesigns[id];
            return screen.Client.PreviewGroundDesign(new GroundDesignSpec("Test", design.Species, design.Components.ToList(), 1) { CustomHull = design.CustomHull!.Asked, Fittings = new Dictionary<string, IReadOnlyDictionary<string, double>>() })
                .Stats.Where(s => s.Section == "Unit").ToDictionary(s => s.Name, s => s.Value);
        }
        foreach (string id in new[] { PatrolBoat, Gunboat, LandingShip })
        {
            var stats = Of(id);
            TestContext.Out.WriteLine(string.Join("\n", stats.Select(s => $"{id}: {s.Key}: {s.Value}")));
            Assert.That(stats["Draft"], Does.StartWith(FormattableString.Invariant($"{Piece(id).DraftM:0.0} m")), id);
            Assert.That(stats["Speed on water"], Does.Contain("km/h"), id);
            Assert.That(stats["Goes on"], Does.StartWith("water only"), id);
            Assert.That(stats, Does.Not.ContainKey("Speed on land"), id);
        }
        foreach (string id in new[] { Hovercraft, Amphibious })
        {
            var stats = Of(id);
            TestContext.Out.WriteLine(string.Join("\n", stats.Select(s => $"{id}: {s.Key}: {s.Value}")));
            Assert.That(stats["Speed on water"], Does.Contain("km/h"), id);
            Assert.That(stats["Speed on land"], Does.Contain("km/h"), id);
            Assert.That(stats["Draft"], id == Hovercraft ? Does.StartWith("none") : Does.Contain("when it swims"), id);
        }
        Assert.That(Of("tank"), Does.Not.ContainKey("Speed on water"));
    }));

    [Test]
    public void TheHullOfAVessel_IsPointedInFront_WiderAtTheDeck_AndFlatAtTheStern()
    {
        var hull = GroundModel3D.Exterior().VesselHull(-4, 2, 5, 0, 1.5f, -0.6f, -0.4f, 1.2f, 0.2f);
        AreSound(hull.Faces.Select(f => (f.A, f.B, f.C, f.Normal)), "hull");
        var corners = hull.Faces.SelectMany(f => new[] { f.A, f.B, f.C }).ToList();
        float Half(Func<Vector3, bool> where) => corners.Where(where).Max(p => p.Y);
        Assert.That(corners.Min(p => p.X), Is.EqualTo(-4).Within(1e-4));
        Assert.That(Half(p => p.X > 4.99f), Is.LessThan(0.1f), "a point");
        Assert.That(Half(p => p.X < -3.99f), Is.GreaterThan(1.5f), "a flat stern");
        Assert.That(Half(p => p.X < 0 && p.Z > 1.1f), Is.GreaterThan(Half(p => p.X < 0 && p.Z < 0) + 0.1f), "sides that lean out");
        Assert.That(corners.Max(p => p.Y) + corners.Min(p => p.Y), Is.Zero.Within(1e-4), "alike on both sides");
        foreach (var size in new[] { new Vector3(3, 2, 0.4f), new Vector3(12, 6, 1.5f) })
            AreSound(GroundModel3D.MakeSkirt(size).Faces.Select(f => (f.A, f.B, f.C, f.Normal)), "skirt");
        foreach (var figure in new[] { GroundModel3D.PatrolBoat, GroundModel3D.Gunboat, GroundModel3D.Hovercraft })
            AreSound(figure.Faces.Select(f => (f.A, f.B, f.C, f.Normal)), "a figure of a battle");
    }

    [Test]
    public void DeepWater_IsDarkerOnTheMap_ThanShallow()
    {
        var map = Wet.MaxBy(m => m.WaterDepthM.Max())!;
        var paint = new GroundMapPaint(ViewOf(map));
        float Light(int cell) => map.MiddleOf(cell) is var at ? Vector3.Dot(paint.At((float)at.X, (float)at.Y, 9), Vector3.One) : 0;
        bool Inside(int c) => c % map.Columns is var column && column > 0 && column < map.Columns - 1 && c >= map.Columns && c < map.Ground.Length - map.Columns && new[] { -1, 1, -map.Columns, map.Columns }.All(o => map.DepthAt(c + o) > 0);
        var water = Enumerable.Range(0, map.Ground.Length).Where(c => map.WayAt(c) == GroundWay.None && map.DepthAt(c) > 0 && Inside(c)).ToList();
        var byDepth = water.OrderBy(map.DepthAt).ToList();
        Assert.That(byDepth.TakeLast(byDepth.Count / 4).Average(Light), Is.LessThan(0.85 * byDepth.Take(byDepth.Count / 4).Average(Light)));
    }

    static GroundMapView ViewOf(BattleTerrain map)
        => new(map.Columns, map.Rows, map.CellM, map.HeightM, map.Cover, map.Ground, map.Trench, map.Wrecks, map.Craters) { Ways = map.Ways, WaterDepthM = map.WaterDepthM };

    // ----- pictures -----

    /// <summary>Pictures to look at of the vessels, the hovercraft and the swimming carrier, and of a battle by the water. Run by name, with a folder for them in NAVAL_UNIT_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void Pictures()
    {
        string folder = Environment.GetEnvironmentVariable("NAVAL_UNIT_PICTURES") ?? Path.Combine(Path.GetTempPath(), "naval-unit-pictures");
        Directory.CreateDirectory(folder);
        InTheDesigner(1920, 1080, (screen, viewer) =>
        {
            foreach (var (design, name) in new[] { (PatrolBoat, "patrol-boat"), (Gunboat, "gunboat"), (LandingShip, "landing-ship"), (Hovercraft, "hovercraft"), (Amphibious, "amphibious-ifv") })
            {
                // One of its own for each, which looks at it from where all of it is in the picture.
                GroundUnitDesigner.Picture = viewer = new GroundDesignViewer();
                Open(screen, design);
                foreach (var (look, what) in new[] { (GroundDesignViewer.Look.Outside, "outside"), (GroundDesignViewer.Look.Cutaway, "cutaway") })
                {
                    (viewer.Looks, viewer.Across) = (look, false);
                    screen.Frame(3);
                    screen.Save(Path.Combine(folder, $"{name}-{what}.png"));
                }
            }
        });
        BattleMap(folder);
    }

    /// <summary>The battle window at a battle by the water: its flat map with the groups on it, and the same field in 3D.</summary>
    static void BattleMap(string folder)
    {
        var world = new ArmyTests.World(ArmyTests.NewWorld(retired: false));
        var home = world.Colony("Red home");
        var map = Maps(Earth, SurfaceKind.Lowland, 300).Where(m => m.Ways.Contains(GroundWay.Bridge)).MaxBy(m => m.NavigableCells(Piece(Gunboat).DraftM).Count(c => c))!;
        var battle = Field.Fight(Battle(map, Field, 1), most: 1);
        var entity = Entity.Create(Game.NeutralFactionId);
        home.Manager.AddEntity(entity, new List<BaseDataBlob>
        {
            new NameDB("Battle by the water"), new GroundBattleDB { Battle = battle, Factions = new[] { home.FactionOwnerID, world.Colony("Blue home").FactionOwnerID } },
            new PositionDB(Orbital.Vector3.Zero, home.Blob<ColonyInfoDB>().PlanetEntity),
        });
        using var screen = new HeadlessClient(world.Game, home.FactionOwnerID, 1920, 1080);
        GroundForcesSource.Refresh();
        var clash = screen.Client.GetGroundClash(entity.Id, 0);
        Assert.That(clash.Reason, Is.Empty);
        var player = new GroundClashPlayer(clash);
        player.Seek(8);
        var window = GroundBattleWindow.GetInstance();
        window.Open(entity.Id, 0);
        ((GroundClashPlayer)typeof(GroundBattleWindow).GetField("_player", HeadlessClient.Any)!.GetValue(window)!).Seek(8);
        screen.Frame(4);
        screen.Save(Path.Combine(folder, "naval-battle-map.png"));

        const int width = 1600, height = 1000;
        var scene = new GroundScene3D(player);
        scene.Camera.Resize(new Vector2(width, height));
        scene.Paint(width, height, 0.4f, 0, 0, -1);
        Save(scene.Picture.Pixels, width, height, SDL.PixelFormat.ABGR8888, Path.Combine(folder, "naval-battle-3d.png"));
        // From near by, where there are vessels, before there is smoke over them.
        player.Seek(1);
        var boats = clash.Groups.Where(g => g.Afloat == GroundAfloat.Vessel).Select(g => clash.Frames[1][clash.Groups.ToList().IndexOf(g)]).First(f => f.OnMap && !f.Withdrawn);
        scene.Camera.Look(new Vector2((float)boats.XM, (float)boats.YM), -50, 24, 260);
        scene.Paint(width, height, 0.4f, 0, 0, -1);
        Save(scene.Picture.Pixels, width, height, SDL.PixelFormat.ABGR8888, Path.Combine(folder, "naval-battle-3d-close.png"));
    }

    static void Save(uint[] pixels, int width, int height, SDL.PixelFormat format, string path)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        var surface = SDL.CreateSurfaceFrom(width, height, format, handle.AddrOfPinnedObject(), width * 4);
        Assert.That(SDL.SavePNG(surface, path), Is.True, SDL.GetError());
        SDL.DestroySurface(surface);
        handle.Free();
    }
}
