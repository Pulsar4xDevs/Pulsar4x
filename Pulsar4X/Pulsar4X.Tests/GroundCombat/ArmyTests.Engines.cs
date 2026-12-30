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

/// <summary>Engines, propellers and jet exhausts in the unit designer.</summary>
public partial class ArmyTests
{
    /// <summary>The attack aircraft with a piston engine and propellers in the place of its jet.</summary>
    static GroundUnitDesigner OpenPropPlane(HeadlessClient screen, int propellers)
    {
        var units = OpenUnitDesigner(screen, "attack-jet");
        var parts = Field<List<string>>(units, "_parts");
        // Also those of the time before: the design that is open keeps its changes.
        parts.RemoveAll(p => p is "jet-engine" or "jet-exhaust" or "combustion-engine" or "fuel-tank" or "propeller");
        parts.AddRange(new[] { "combustion-engine", "fuel-tank" });
        parts.AddRange(Enumerable.Repeat("propeller", propellers));
        Slide(screen, units, "combustion-engine", "PowerKw", 1300);
        Slide(screen, units, "fuel-tank", "LengthM", 1.64);
        return units;
    }

    /// <summary>As many tips far out round the hub as there are blades, and as far out as the diameter says.</summary>
    [Test]
    public void APropeller_IsDrawnWithItsBladesAndDiameter()
    {
        foreach (float diameter in new[] { 1f, 3f, 5f })
            for (int blades = 2; blades <= 6; blades++)
            {
                var model = GroundModel3D.MakePropeller(new(0.6f, diameter, diameter), blades, 0);
                var points = model.Faces.SelectMany(f => new[] { f.A, f.B, f.C }).ToList();
                Assert.That(points.Max(p => new Vector2(p.Y, p.Z).Length()), Is.EqualTo(diameter / 2).Within(0.05));
                Assert.That(model.Faces.All(f => MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True);
                var tips = points.Where(p => new Vector2(p.Y, p.Z).Length() > 0.49f * diameter).Select(p => MathF.Atan2(p.Y, p.Z) * 180 / MathF.PI).OrderBy(a => a).ToList();
                Assert.That(tips.Where((a, i) => (a - tips[(i + tips.Count - 1) % tips.Count] + 360) % 360 > 20).Count(), Is.EqualTo(blades), $"{blades} blades, {diameter} m");
            }
    }

    /// <summary>On the nose, in front of the wings, or both, clear of the hull and of one another, and what is set on it is seen at once.</summary>
    [Test]
    public void Propellers_AreWhereTheyShouldBe_AndFollowTheirSliders()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            for (int count = 1; count <= 4; count++)
            {
                var units = OpenPropPlane(screen, count);
                viewer.Looks = GroundDesignViewer.Look.Cutaway;
                Slide(screen, units, "propeller", "DiameterM", 1.6);
                // The plane before this one had 6.
                Slide(screen, units, "propeller", "Blades", 3);
                Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Is.Empty, count.ToString());
                var places = Enumerable.Range(1, count).Select(i => Around(viewer.FiguresForTest[$"gear.propeller.{i}"])).ToList();
                Assert.That(viewer.FiguresForTest.Keys.Count(k => k.StartsWith("gear.propeller.")), Is.EqualTo(count));
                Assert.That(places.Count(p => MathF.Abs(p.Low.Y + p.High.Y) < 0.01f), Is.EqualTo(count % 2), "one on the nose");
                Assert.That(places.Sum(p => p.Low.Y + p.High.Y), Is.EqualTo(0).Within(0.01), "as many on both sides");
                // The body is the first block of the hull; the wings are others.
                float side = (float)world.Game.GroundCombat.Draft(Field<GroundDesignSpec>(units, "_shown")).PartsIn(world.Game.StartingGameData).First(p => p.Hull != null).Hull!.Blocks[0].Levels.Max(l => l.HalfWidthM);
                foreach (var (one, i) in places.Select((p, i) => (p, i)))
                {
                    if (MathF.Abs(one.Low.Y + one.High.Y) > 0.01f)
                        Assert.That(MathF.Min(MathF.Abs(one.Low.Y), MathF.Abs(one.High.Y)), Is.GreaterThan(side), "clear of the hull");
                    foreach (var other in places.Skip(i + 1).Where(o => MathF.Abs(o.Low.Y + o.High.Y) > 0.01f && MathF.Abs(one.Low.Y + one.High.Y) > 0.01f))
                        Assert.That(one.Low.Y >= other.High.Y || other.Low.Y >= one.High.Y, Is.True, "clear of each other");
                }
                (Vector3 Size, int Faces) Drawn()
                {
                    var faces = viewer.FiguresForTest["gear.propeller.1"];
                    var (low, high) = Around(faces);
                    return (high - low, faces.Count);
                }
                var small = Drawn();
                Slide(screen, units, "propeller", "DiameterM", 2);
                var large = Drawn();
                Assert.That(large.Size.Z, Is.GreaterThan(small.Size.Z + 0.3f));
                Slide(screen, units, "propeller", "Blades", 6);
                Assert.That(Drawn().Faces, Is.GreaterThan(large.Faces));
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>Pictures to look at of engines, propellers and exhausts at different settings. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Test, Explicit("Writes pictures to look at.")]
    public void PicturesOfTheEngines()
    {
        string folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "on-unit-engines-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            void Save(string name, GroundDesignViewer.Look look, string inspect, float yaw, float pitch, float far)
            {
                viewer.Looks = look;
                screen.Frame(2);
                screen.Click("tab-Design");
                screen.Click("row-" + inspect);
                // The pointer off the list again, whose tip is in the way.
                screen.Click("tab-Design");
                viewer.Camera.SetView(yaw, pitch);
                viewer.Camera.Target = Vector3.Zero;
                viewer.Camera.Distance = far;
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
                TestContext.Out.WriteLine($"{name}: {Field<GroundDesignStats>(GroundUnitDesignWindow.GetInstance().DesignerForTest, "_stats").Problem}");
            }
            const GroundDesignViewer.Look outside = GroundDesignViewer.Look.Outside, cut = GroundDesignViewer.Look.Cutaway;
            foreach (var (name, power, length) in new[] { ("small", 100, 0.2), ("large", 1200, 2.4) })
            {
                var tank = OpenUnitDesigner(screen, "tank");
                Slide(screen, tank, "tank-engine", "PowerKw", power);
                Slide(screen, tank, "large-fuel-tank", "LengthM", length);
                Save("tank-engine-" + name, outside, "tank-engine", 120, 20, 18);
                Save($"tank-engine-{name}-cutaway", cut, "tank-engine", 120, 20, 18);
            }
            foreach (var (name, design) in new[] { ("fighter-jet", "fighter-jet"), ("attack-jet", "attack-jet") })
                foreach (var (called, on) in new[] { ("dry", 0), ("afterburner", 1) })
                {
                    var jet = OpenUnitDesigner(screen, design);
                    Slide(screen, jet, "jet-exhaust", "Afterburner", on);
                    Save($"{name}-{called}", outside, "jet-exhaust", 140, 20, 24);
                    Save($"{name}-{called}-cutaway", cut, "jet-exhaust", 120, 15, 24);
                }
            foreach (var (name, count, diameter, blades) in new[] { ("small-propeller", 1, 1.6, 3), ("large-propeller", 1, 4, 3), ("2-blades", 1, 3, 2), ("5-blades", 1, 3, 5), ("twin", 2, 2.4, 3), ("four-engined", 4, 1.6, 4) })
            {
                var plane = OpenPropPlane(screen, count);
                Slide(screen, plane, "propeller", "DiameterM", diameter);
                Slide(screen, plane, "propeller", "Blades", blades);
                Save("prop-plane-" + name, outside, "propeller", 35, 18, 18);
                if (count <= 2 && blades == 3)
                    Save($"prop-plane-{name}-cutaway", cut, "propeller", 60, 18, 18);
            }
            TestContext.Out.WriteLine(folder);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
