using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>What is adjusted on the unit is seen in its picture at once.</summary>
public partial class ArmyTests
{
    const string RoadWheels = "Wheels";

    /// <summary>Every setting of every component that a design adjusts, from one end to the other.</summary>
    /// <param name="Room">The part takes another room in the vehicle too, so that the layout changes.</param>
    static readonly (string Design, string Part, string Property, double Low, double High, bool Room)[] _sliders =
    {
        ("tank", "tank-track", RoadWheels, 2, 12, true), ("tank", "tank-track", "WidthPercent", 65, 200, true), ("tank", "tank-track", "WheelPercent", 70, 125, true),
        ("tank", "tank-track", "LengthPercent", 100, 180, true), ("tank", "tank-track", "HeightPercent", 100, 150, true), ("tank", "tank-track", "Rollers", 0, 6, false),
        ("troop-carrier", "tank-track", RoadWheels, 2, 12, true), ("troop-carrier", "tank-track", "WidthPercent", 65, 200, true), ("troop-carrier", "tank-track", "WheelPercent", 70, 125, true),
        ("supply-truck", "truck-axle", "WheelPercent", 80, 150, true), ("supply-truck", "truck-axle", "TyrePercent", 70, 200, false),
        ("anti-tank-gun", "gun-wheel", "WheelPercent", 70, 160, true), ("anti-tank-gun", "gun-wheel", "TyrePercent", 70, 200, true),
        ("attack-jet", "aircraft-wing", "SpanPercent", 60, 150, true), ("attack-jet", "aircraft-wing", "ChordPercent", 70, 140, true), ("fighter-jet", "swept-wing", "SpanPercent", 60, 150, true),
        ("attack-rotorcraft", "main-rotor", "BladePercent", 60, 150, true), ("attack-rotorcraft", "main-rotor", "Blades", 2, 6, false), ("lift-gunship", "lift-thruster", "ThrustPercent", 50, 200, true),
        ("troop-carrier", "troop-bench", "Seats", 2, 10, true), ("tank", "crewman", "Posture", 0, 2, true), ("fighter-jet", "crewman", "Posture", 0, 2, true), ("supply-truck", "ammunition-crate", "FillPercent", 25, 200, true), ("recovery-truck", "supply-rack", "FillPercent", 25, 200, true),
        ("tank", "shell-rack-75mm-he", "FillPercent", 50, 200, true), ("troop-carrier", "shell-box-30mm-ap", "FillPercent", 50, 200, true), ("attack-jet", "bomb-pair", "FillPercent", 50, 200, true),
        ("attack-rotorcraft", "rocket-load-70mm", "FillPercent", 50, 200, true), ("light-scout-tank", "scout-optics", "AperturePercent", 50, 200, true), ("light-scout-tank", "scout-optics", "Thermal", 0, 1, false), ("anti-air-vehicle", "air-search-radar", "AperturePercent", 50, 200, true),
        ("recon-jet", "recon-camera-suite", "AperturePercent", 50, 200, true), ("tank", "smoke-dischargers", "Salvos", 1, 4, false), ("recovery-truck", "recovery-rig", "SizePercent", 50, 200, true),
        ("spice-harvester", "spice-harvester-rig", "WidthPercent", 50, 150, true), ("spice-harvester", "spice-harvester-rig", "DrumPercent", 70, 150, true), ("spice-harvester", "spice-processor", "CapacityPercent", 25, 250, true),
        ("rifle-soldier", "rifle-magazines", "FillPercent", 50, 200, false),
        ("tank", "tank-engine", "PowerKw", 100, 1200, true), ("tank", "large-fuel-tank", "LengthM", 0.2, 2.4, true), ("tank", "large-fuel-tank", "WidthM", 0.2, 1.8, true), ("tank", "large-fuel-tank", "HeightM", 0.2, 1.2, true), ("fuel-truck", "tanker-tank", "LengthM", 0.5, 2.4, true), ("troop-carrier", "carrier-engine", "PowerKw", 60, 800, true), ("supply-truck", "truck-engine", "PowerKw", 40, 500, true),
        ("fighter-jet", "jet-engine", "ThrustKn", 20, 120, true), ("fighter-jet", "jet-engine", "BypassPercent", 0, 100, true), ("attack-rotorcraft", "turboshaft-engine", "ShaftKw", 600, 5000, true),
        ("lift-gunship", "rocket-turbopump", "ThrustKn", 60, 400, true), ("fighter-jet", "jet-exhaust", "WidthPercent", 70, 140, false), ("fighter-jet", "jet-exhaust", "Afterburner", 0, 1, false),
    };

    /// <summary>As the sliders of the designer do it.</summary>
    static void Slide(HeadlessClient screen, GroundUnitDesigner units, string part, string property, double value)
    {
        var forces = GroundForcesSource.Get(screen.Client);
        var component = forces.Components.Single(c => c.Id == part);
        var setting = forces.Fittings.Single(f => f.Id == component.Fitting).Properties.Single(p => p.Id == property);
        units.SetFitting(part, setting with { Default = component.TemplateValues.GetValueOrDefault(property, setting.Default) }, value);
        screen.Frame(2);
    }

    static (Vector3 Low, Vector3 High) Around(IEnumerable<XRayRenderer.ModuleTri> faces)
        => faces.SelectMany(f => new[] { f.A, f.B, f.C }).Aggregate((new Vector3(float.MaxValue), new Vector3(float.MinValue)), (b, p) => (Vector3.Min(b.Item1, p), Vector3.Max(b.Item2, p)));

    [Test]
    public void EverySliderOfAPart_ChangesItsModelAndTheLayout_WithoutPickingItAgain()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            Assert.Multiple(() =>
            {
                foreach (var (design, part, property, low, high, room) in _sliders)
                {
                    string what = $"{design}, {part}, {property}";
                    var units = OpenUnitDesigner(screen, design);
                    (Vector3 Size, int Faces, string Layout, GroundDesignPreview Shown) At(double value)
                    {
                        // In a cutaway what is on the near side of the hull goes with it.
                        viewer.Looks = GroundDesignViewer.Look.Outside;
                        Slide(screen, units, part, property, value);
                        var shown = viewer.Shown!;
                        Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Does.Not.Contain("in the same place"), $"{what} {value}");
                        if (shown.Target.IsPerson)
                        {
                            var carried = shown.Gear.Where(g => g.SlotId != "gear.weapon").Aggregate(Vector3.Zero, (s, g) => s + new Vector3((float)(g.Max.X - g.Min.X), (float)(g.Max.Y - g.Min.Y), (float)(g.Max.Z - g.Min.Z)));
                            return (carried, 0, "", shown);
                        }
                        string slot = part is "smoke-dischargers" or "jet-exhaust" ? $"gear.{part}.1" : part + ".1";
                        Assert.That(viewer.FiguresForTest.Keys, Does.Contain(slot), what);
                        var faces = viewer.FiguresForTest[slot];
                        var (from, to) = Around(faces);
                        // All of it is a figure whose faces look somewhere.
                        Assert.That(faces.All(f => MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True, $"{what} {value}");
                        return (to - from, faces.Count, string.Join(";", shown.Model.Modules.Select(m => $"{m.SlotId} {m.Min} {m.Max}")), shown);
                    }
                    var (little, much) = (At(low), At(high));
                    TestContext.Out.WriteLine($"{what}: {little.Size} with {little.Faces} faces to {much.Size} with {much.Faces}");
                    Assert.That(little.Faces != much.Faces || Vector3.Distance(little.Size, much.Size) > 0.03f, Is.True, what + ": its model");
                    if (property is not ("Blades" or "Rollers" or "Thermal" or "Posture"))
                        Assert.That(much.Size.Length(), Is.GreaterThan(little.Size.Length()), what);
                    if (room)
                        Assert.That(much.Layout, Is.Not.EqualTo(little.Layout), what + ": the layout");
                }
                // What is worn is the armour that the damage engine has, whose colour and section are its thickness.
                var soldier = OpenUnitDesigner(screen, "rifle-soldier");
                Field<List<string>>(soldier, "_parts").Add("rifle-plates");
                double Steel(double percent)
                {
                    Slide(screen, soldier, "rifle-plates", "ThicknessPercent", percent);
                    return viewer.Shown!.Plates.Max(p => p.SteelMm);
                }
                Assert.That(Steel(150), Is.GreaterThan(1.5 * Steel(60)));
            });
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>As many tips far out round the mast as there are blades, at even distances.</summary>
    [Test]
    public void ARotor_IsDrawnWithTheBladesThatItHas()
    {
        for (int blades = 2; blades <= 6; blades++)
        {
            var model = GroundModel3D.MakeRotor(new(1, 0.9f, 0.8f), 5, blades, 0.9f);
            var tips = model.Faces.SelectMany(f => new[] { f.A, f.B, f.C }).Where(p => new Vector2(p.X, p.Y).Length() > 4.9f).Select(p => MathF.Atan2(p.Y, p.X) * 180 / MathF.PI).OrderBy(a => a).ToList();
            var starts = tips.Where((a, i) => (a - tips[(i + tips.Count - 1) % tips.Count] + 360) % 360 > 10).ToList();
            Assert.That(starts, Has.Count.EqualTo(blades));
            for (int i = 0; i < blades; i++)
                Assert.That((starts[(i + 1) % blades] - starts[i] + 360) % 360, Is.EqualTo(360f / blades).Within(0.5));
        }
    }

    /// <summary>In its room at any setting: on the ground, as wide and as long as it should be, and no road wheel in another or in the sprocket.</summary>
    [Test]
    public void ATrack_FillsItsRoom_AtAnyLengthWidthAndWheelSize()
    {
        foreach (int wheels in new[] { 2, 3, 4, 6, 8, 12 })
            foreach (float size in new[] { 0.8f, 1, 1.25f })
                foreach (float wide in new[] { 0.35f, 0.7f })
                    foreach (var (high, stretch, rollers, rear) in new[] { (1.27f, 1f, 3, false), (1.9f, 1f, 6, true), (1.9f, 1.8f, 0, false) })
                    {
                        float wheel = 0.6f * size;
                        var room = new Vector3(5 * (2 + wheels * size) / 8 * stretch, wide, high * wheel);
                        var (low, top) = Around(GroundModel3D.MakeTrack(room, wheels, wheel, 1, stretch, rollers, rear).Faces.Select(f => new XRayRenderer.ModuleTri(f.A, f.B, f.C, f.Normal, default)));
                        string what = $"{wheels} wheels of {wheel} m, {wide} m wide, {room.Z} m high";
                        Assert.That((top - low).X, Is.EqualTo(room.X).Within(0.03), what);
                        Assert.That(low.Z, Is.EqualTo(-room.Z / 2).Within(0.01), what);
                        Assert.That(top.Z, Is.EqualTo(room.Z / 2).Within(0.03), what);
                        Assert.That(top.Y, Is.EqualTo(wide / 2).Within(0.01), what);
                        Assert.That(low.Y, Is.EqualTo(-wide / 2 - 0.052).Within(0.01), what + ": joined to the hull on its inside");
                    }
    }

    /// <summary>The head of a harvester stands on the ground, with its arms to the hull behind it, or in front of it when the head is behind the hull.</summary>
    [Test]
    public void AHarvesterHead_FillsItsRoom_AndReachesTheHull_InFrontAndBehind()
    {
        foreach (var size in new[] { new Vector3(2.6f, 5.2f, 2.2f), new Vector3(1.8f, 2.6f, 1.5f), new Vector3(3.9f, 7.8f, 3.3f) })
            foreach (int ahead in new[] { 1, -1 })
            {
                var (low, top) = Around(GroundModel3D.MakeHarvesterHead(size, 0.3f, ahead).Faces.Select(f => new XRayRenderer.ModuleTri(f.A, f.B, f.C, f.Normal, default)));
                string what = $"{size}, {ahead}";
                var (dig, arms) = ahead > 0 ? (top.X, -low.X) : (-low.X, top.X);
                Assert.That(dig, Is.EqualTo(size.X / 2).Within(0.1), what);
                Assert.That(arms, Is.InRange(size.X / 2 + 0.3f, size.X / 2 + 0.7f), what);
                Assert.That(low.Z, Is.EqualTo(-size.Z / 2).Within(0.1), what);
                Assert.That(top.Z, Is.EqualTo(size.Z / 2).Within(0.2), what);
                Assert.That((top - low).Y, Is.EqualTo(size.Y).Within(0.3), what);
            }
    }

    /// <summary>Pictures to look at of every part that is adjusted on the unit, small and large. Run by name.</summary>
    /// <param name="only">What the names of the pictures start with.</param>
    [TestCase("track,light,half,tank"), TestCase("axle,gun,rotor,wing"), TestCase("bench,supplies,ammunition"), TestCase("optics,smoke,recovery,thruster,worn"), Explicit("Writes pictures to look at.")]
    public void PicturesOfTheFittings(string only)
    {
        bool Asked(string name) => only.Split(',').Any(name.StartsWith);
        string folder = Path.Combine(Path.GetTempPath(), "tweakable-3d-parts-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            GroundUnitDesigner Open(string design, GroundDesignViewer.Look look)
            {
                var units = OpenUnitDesigner(screen, design);
                viewer.Looks = look;
                screen.Frame(2);
                return units;
            }
            void Save(string name)
            {
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
            }
            // All of it in the picture.
            void All()
            {
                typeof(GroundDesignViewer).GetField("_framed", HeadlessClient.Any)!.SetValue(viewer, null);
                screen.Frame();
                viewer.Camera.Distance *= 1.15f;
            }
            // From one side at both settings, and as near for both.
            void Pair(string name, string design, string part, string property, GroundDesignViewer.Look look, float yaw, float pitch, float near, params (string Name, double Value)[] at)
            {
                if (!Asked(name))
                    return;
                var units = Open(design, look);
                float far = 0;
                foreach (var (_, value) in at)
                {
                    Slide(screen, units, part, property, value);
                    All();
                    far = MathF.Max(far, viewer.Camera.Distance);
                }
                foreach (var (called, value) in at)
                {
                    Slide(screen, units, part, property, value);
                    All();
                    viewer.Camera.Distance = near > 0 ? near : far;
                    viewer.Camera.SetView(yaw, pitch);
                    if (near > 0 && viewer.FiguresForTest.GetValueOrDefault(part == "smoke-dischargers" ? "gear.smoke-dischargers.1" : part + ".1") is { } figure)
                    {
                        var (from, to) = Around(figure);
                        viewer.Camera.Target = (from + to) / 2;
                    }
                    Save($"{name}-{called}");
                }
            }
            const GroundDesignViewer.Look outside = GroundDesignViewer.Look.Outside, cut = GroundDesignViewer.Look.Cutaway;
            Pair("track", "tank", "tank-track", RoadWheels, outside, 60, 12, 0, ("2-wheels", 2), ("4-wheels", 4), ("6-wheels", 6), ("8-wheels", 8), ("12-wheels", 12));
            Pair("track-close", "tank", "tank-track", RoadWheels, outside, 65, 10, 6, ("2-wheels", 2), ("6-wheels", 6));
            Pair("track-width", "tank", "tank-track", "WidthPercent", outside, 25, 15, 0, ("narrow-70", 70), ("wide-200", 200));
            Pair("track-road-wheels", "tank", "tank-track", "WheelPercent", outside, 80, 8, 0, ("small-80", 80), ("large-125", 125));
            Pair("light-track", "troop-carrier", "tank-track", RoadWheels, outside, 60, 12, 0, ("2-wheels", 2), ("6-wheels", 6));
            Pair("axle-wheel", "supply-truck", "truck-axle", "WheelPercent", outside, 60, 12, 0, ("small-80", 80), ("large-150", 150));
            Pair("axle-tyre", "supply-truck", "truck-axle", "TyrePercent", outside, 20, 12, 0, ("narrow-70", 70), ("wide-200", 200));
            Pair("gun-wheel", "anti-tank-gun", "gun-wheel", "WheelPercent", outside, 60, 12, 0, ("small-70", 70), ("large-160", 160));
            Pair("rotor-blades", "attack-rotorcraft", "main-rotor", "Blades", outside, 60, 35, 0, ("2", 2), ("3", 3), ("4", 4), ("6", 6));
            Pair("rotor-diameter", "attack-rotorcraft", "main-rotor", "BladePercent", outside, 60, 35, 0, ("small-60", 60), ("large-150", 150));
            Pair("wing-span", "attack-jet", "aircraft-wing", "SpanPercent", outside, 40, 35, 0, ("short-60", 60), ("long-150", 150));
            Pair("wing-depth", "attack-jet", "aircraft-wing", "ChordPercent", cut, 40, 35, 0, ("shallow-70", 70), ("deep-140", 140));
            Pair("bench", "troop-carrier", "troop-bench", "Seats", cut, 90, 25, 0, ("2-seats", 2), ("10-seats", 10));
            Pair("bench-close", "troop-carrier", "troop-bench", "Seats", cut, 60, 30, 4, ("5-seats", 5));
            Pair("supplies", "supply-truck", "ammunition-crate", "FillPercent", cut, 60, 25, 0, ("small-25", 25), ("large-200", 200));
            Pair("ammunition-shells", "tank", "shell-rack-75mm-he", "FillPercent", cut, 60, 25, 4.5f, ("small-50", 50), ("large-200", 200));
            Pair("ammunition-belts", "troop-carrier", "shell-box-30mm-ap", "FillPercent", cut, 60, 25, 4, ("small-50", 50), ("large-200", 200));
            Pair("ammunition-bombs", "attack-jet", "bomb-pair", "FillPercent", cut, 60, 5, 6, ("small-50", 50), ("large-200", 200));
            Pair("optics", "light-scout-tank", "scout-optics", "AperturePercent", cut, 40, 20, 4.5f, ("small-50", 50), ("large-200", 200));
            Pair("optics-radar", "anti-air-vehicle", "air-search-radar", "AperturePercent", outside, 40, 20, 0, ("small-50", 50), ("large-200", 200));
            Pair("optics-camera", "recon-jet", "recon-camera-suite", "AperturePercent", cut, 60, 5, 5, ("small-50", 50), ("large-200", 200));
            Pair("smoke-dischargers", "tank", "smoke-dischargers", "Salvos", outside, 60, 20, 4, ("1-salvo", 1), ("4-salvos", 4));
            Pair("recovery-rig", "recovery-truck", "recovery-rig", "SizePercent", cut, 60, 15, 0, ("small-50", 50), ("large-200", 200));
            Pair("thruster", "lift-gunship", "lift-thruster", "ThrustPercent", cut, 60, 5, 0, ("small-50", 50), ("large-200", 200));

            if (Asked("worn"))
            {
                var soldier = Open("rifle-soldier", cut);
                Field<List<string>>(soldier, "_parts").Add("rifle-plates");
                foreach (var (called, value) in new[] { ("thin-60", 60.0), ("thick-150", 150.0) })
                {
                    Slide(screen, soldier, "rifle-plates", "ThicknessPercent", value);
                    viewer.Camera.SetView(60, 15);
                    Save("worn-armour-" + called);
                }
            }
            if (!Asked("half"))
                return;

            // A half-track: an axle in front of short tracks.
            var half = Open("troop-carrier", outside);
            Slide(screen, half, "tank-track", RoadWheels, 2);
            Field<List<string>>(half, "_parts").Add("truck-axle");
            screen.Frame(3);
            All();
            viewer.Camera.SetView(60, 12);
            Save("half-track");
            foreach (var (look, name) in new[] { (cut, "cutaway"), (outside, "outside"), (GroundDesignViewer.Look.SeeThrough, "see-through") })
            {
                Open("tank", look);
                All();
                viewer.Camera.SetView(60, 20);
                Save("tank-" + name);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
