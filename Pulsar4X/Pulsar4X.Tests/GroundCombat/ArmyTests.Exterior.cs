using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The outside of a unit in the designer: its paint, wings, tail, fuselage and what is on a vehicle.</summary>
public partial class ArmyTests
{
    [TestCase("wing 1", true), TestCase("fin", true), TestCase("tailplane", true), TestCase("tail boom", true), TestCase("pylon 2", true)]
    [TestCase("hull", false), TestCase("turret", false), TestCase("wing blade 1", false), TestCase("wing root 1", false), TestCase("stub wing 1", false), TestCase("", false)]
    public void OnlyTheBoxesRoundWingsTailsAndPylons_AreWrappers(string block, bool wraps) => Assert.That(GroundDesignViewer.IsWrapper(block), Is.EqualTo(wraps));

    [Test]
    public void ASweptWing_GoesBack_AndAStraightOneHardly_AndBothRiseToTheTip() => Assert.Multiple(() =>
    {
        var size = new Vector3(2, 5, 0.2f);
        Vector3 Tip(bool swept, int left)
        {
            var points = GroundModel3D.MakeWing(size, left, swept).Faces.SelectMany(f => new[] { f.A, f.B, f.C }).ToList();
            float end = points.Max(p => left * p.Y);
            var tip = points.Where(p => left * p.Y > end - 0.02f).ToList();
            return tip.Aggregate(Vector3.Add) / tip.Count;
        }
        foreach (int left in new[] { -1, 1 })
        {
            Assert.That(Tip(true, left).X, Is.LessThan(-0.45f * size.Y));
            Assert.That(Tip(false, left).X, Is.InRange(-0.12f * size.Y, 0.02f * size.Y));
            Assert.That(Tip(true, left).Z, Is.GreaterThan(0.1f));
            Assert.That(Tip(false, left).Z, Is.GreaterThan(0.1f));
        }
    });

    /// <summary>The boxes round wings, tail and pylons are gone from the drawing alone: the model that is shot at has them, and the pointer meets them. The paint is there from the start, outside only.</summary>
    [Test]
    public void TheOutside_IsDrawnOverThePlatesThatAreShotAt_WhichStayAsTheyAre([Values("attack-jet", "attack-rotorcraft", "tank")] string design)
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer { Looks = GroundDesignViewer.Look.Outside };
        GroundUnitDesigner.Picture = viewer;
        try
        {
            var units = OpenUnitDesigner(screen, design);
            var gear = typeof(GroundDesignViewer).GetField("_gear", HeadlessClient.Any)!;
            // Opening a vehicle turns it to the cutaway.
            void Look(GroundDesignViewer.Look look, bool parts = true)
            {
                viewer.Looks = look;
                gear.SetValue(viewer, parts);
                screen.Frame(2);
            }
            Look(GroundDesignViewer.Look.Outside, false);
            var model = viewer.Shown!.Model;
            var plates = model.Plates.ToList();
            ReplayModel3D Drawn() => Field<DamageReplay>(viewer, "_drawn").Model!;
            Assert.That(viewer.FiguresForTest, Is.Empty);
            Assert.That(Drawn().Plates, Is.EqualTo(plates), "without the part models it is the bare plates");

            bool Wraps(int plate) => viewer.Shown!.Blocks.Any(b => GroundDesignViewer.IsWrapper(b.Name) && plates[plate].Name.Contains(b.Name + " "));
            var hidden = Enumerable.Range(0, plates.Count).Where(i => !plates[i].Bulkhead && Wraps(i)).ToList();
            Assert.That(hidden.Count > 0, Is.EqualTo(design != "tank"));
            foreach (var look in new[] { GroundDesignViewer.Look.Outside, GroundDesignViewer.Look.Cutaway, GroundDesignViewer.Look.SeeThrough })
            {
                Look(look);
                Assert.That(viewer.Shown!.Model, Is.SameAs(model));
                Assert.That(model.Plates, Is.EqualTo(plates), "what is shot at is as it was");
                Assert.That(Drawn().Vertices, Is.SameAs(model.Vertices));
                Assert.That(hidden.All(i => Drawn().Plates[i].Bulkhead && Drawn().Plates[i] with { Bulkhead = false } == plates[i]), Is.True, $"{look}: drawn without its boxes");
                Assert.That(viewer.Painted, Is.True);
                Assert.That(viewer.FiguresForTest.ContainsKey("gear.exterior.skin"), Is.EqualTo(look == GroundDesignViewer.Look.Outside), $"{look}: painted");
            }

            // The charts of the armour can still be picked, and have the bare plates.
            Look(GroundDesignViewer.Look.Outside);
            Assert.That(viewer.FiguresForTest.Keys, Does.Contain(design == "tank" ? "gear.exterior.fittings" : "gear.exterior.fuselage"));
            var hull = Field<GroundHullEditor>(units, "_hull");
            Vector3 At(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
            Vector3 Middle(int plate) => (At(model.Vertices[plates[plate].A]) + At(model.Vertices[plates[plate].B]) + At(model.Vertices[plates[plate].C])) / 3;
            viewer.Camera.SetView(40, 40);
            screen.Frame(2);
            if (design != "tank")
                Assert.That(hidden.Any(i => viewer.Camera.Project(Middle(i), out var at, out _) && viewer.PlateAt(Drawn(), hull, at, null) == i), Is.True, "the pointer names a box that is not drawn");
            viewer.Painted = false;
            screen.Frame(2);
            Assert.That(viewer.FiguresForTest.Keys, Has.None.EqualTo("gear.exterior.skin"));
            Assert.That(viewer.Paints, Is.EqualTo(GroundDesignViewer.Paint.Thickness));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>Going from the cutaway to the outside, with the paint and the part models, the camera stays near an aircraft: it went from 17 to 168 m from the fighter jet.</summary>
    [Test]
    public void FromTheCutawayToTheOutside_TheCameraStaysNearAnAircraft([Values("fighter-jet", "attack-jet", "attack-rotorcraft", "tank")] string design)
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            OpenUnitDesigner(screen, design);
            var gear = typeof(GroundDesignViewer).GetField("_gear", HeadlessClient.Any)!;
            void Look(GroundDesignViewer.Look look)
            {
                viewer.Looks = look;
                gear.SetValue(viewer, true);
                screen.Frame(3);
            }
            Look(GroundDesignViewer.Look.Cutaway);
            float cutaway = viewer.Camera.Distance;
            Look(GroundDesignViewer.Look.Outside);
            Assert.That(viewer.Painted, Is.True);
            Assert.That(viewer.FiguresForTest.ContainsKey("gear.exterior.skin"), Is.True, "painted");
            float outside = viewer.Camera.Distance;
            TestContext.Out.WriteLine($"{design}: cutaway {cutaway:0.0} m, outside {outside:0.0} m");
            Assert.That(outside, Is.LessThan(cutaway * 1.5f), $"cutaway {cutaway:0.0} m, outside {outside:0.0} m");
            var drawn = Field<DamageReplay>(viewer, "_drawn").Model!;
            Assert.That(drawn.Modules.Any(m => m.Min.X > m.Max.X || m.Min.Y > m.Max.Y || m.Min.Z > m.Max.Z), Is.False, "no figure with a box turned inside out");
            Look(GroundDesignViewer.Look.Cutaway);
            TestContext.Out.WriteLine($"{design}: back in the cutaway {viewer.Camera.Distance:0.0} m");
            Assert.That(viewer.Camera.Distance, Is.LessThan(cutaway * 1.5f), $"back in the cutaway {viewer.Camera.Distance:0.0} m");
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>Pictures to look at of whole units from outside. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Explicit("Writes pictures to look at.")]
    [TestCase("aircraft"), TestCase("rotorcraft"), TestCase("vehicles"), TestCase("half-track-and-walker"), TestCase("harvester"), TestCase("more")]
    public void PicturesOfTheOutside(string of)
    {
        string folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "exterior-hull-wings-previews");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(_start);
        LearnToFlap(world);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            void Save(string name, GroundDesignViewer.Look look, float yaw, float pitch, float far)
            {
                viewer.Looks = look;
                screen.Frame(2);
                screen.Click("tab-Design");
                viewer.Camera.SetView(yaw, pitch);
                viewer.Camera.Target = Vector3.Zero;
                viewer.Camera.Distance = far;
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
            }
            void All(string name, float far)
            {
                Save(name + "-front", GroundDesignViewer.Look.Outside, 35, 15, far);
                Save(name + "-rear", GroundDesignViewer.Look.Outside, 145, 22, far);
                Save(name + "-side", GroundDesignViewer.Look.Outside, 90, 3, far);
                Save(name + "-below", GroundDesignViewer.Look.Outside, 50, -18, far);
                Save(name + "-top", GroundDesignViewer.Look.Outside, 90, 84, far);
                Save(name + "-cutaway", GroundDesignViewer.Look.Cutaway, 60, 15, far);
                var units = GroundUnitDesignWindow.GetInstance().DesignerForTest;
                TestContext.Out.WriteLine($"{name}: {Field<GroundDesignStats>(units, "_stats").Problem}");
            }
            if (of == "aircraft")
            {
                Slide(screen, OpenPropPlane(screen, 1), "propeller", "DiameterM", 2.6);
                All("prop-plane", 16);
                Slide(screen, OpenPropPlane(screen, 2), "propeller", "DiameterM", 2.2);
                All("twin-prop-plane", 16);
                Slide(screen, OpenUnitDesigner(screen, "fighter-jet"), "jet-exhaust", "Afterburner", 1);
                All("fighter-jet", 17);
                OpenUnitDesigner(screen, "attack-jet");
                All("attack-jet", 17);
            }
            if (of == "rotorcraft")
            {
                OpenUnitDesigner(screen, "attack-rotorcraft");
                All("attack-rotorcraft", 19);
                OpenFanGunship(screen, 1, 2.4);
                All("fan-gunship", 16);
            }
            if (of == "vehicles")
                foreach (var (design, far) in new[] { ("tank", 15), ("troop-carrier", 13), ("supply-truck", 13) })
                {
                    OpenUnitDesigner(screen, design);
                    All(design, far);
                }
            if (of == "harvester")
            {
                OpenUnitDesigner(screen, "spice-harvester");
                All("harvester", 30);
            }
            if (of == "half-track-and-walker")
            {
                OpenWalker(screen, 2, 1.5);
                All("walker", 15);
                // An axle in front of short tracks.
                OpenWith(screen, "troop-carrier", new[] { "light-track", "truck-axle" }, ("light-track", RoadWheels, 2));
                All("half-track", 13);
            }
            if (of == "more")
            {
                foreach (var (design, far) in new[] { ("light-scout-tank", 13), ("self-propelled-howitzer", 15), ("anti-air-vehicle", 14), ("lift-gunship", 15) })
                {
                    OpenUnitDesigner(screen, design);
                    All(design, far);
                }
                OpenOrnithopter(screen, 2, 6);
                All("ornithopter", 26);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
