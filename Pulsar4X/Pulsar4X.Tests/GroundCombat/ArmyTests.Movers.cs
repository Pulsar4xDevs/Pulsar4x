using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Walker legs, rotors, fan pods and beating wings in the unit designer.</summary>
public partial class ArmyTests
{
    static readonly string[] _movers = { "tank-track", "spice-processor", "walker-legs", "main-rotor", "fan-pods", "ornithopter-wings", "lift-thruster", "rocket-turbopump", "turboshaft-engine" };

    /// <summary>A design whose tracks, lifts and air engines give way to others.</summary>
    static GroundUnitDesigner OpenWith(HeadlessClient screen, string design, IEnumerable<string> with, params (string Part, string Property, double Value)[] values)
    {
        var units = OpenUnitDesigner(screen, design);
        var parts = Field<List<string>>(units, "_parts");
        // Also those of the time before: the design that is open keeps its changes.
        parts.RemoveAll(_movers.Contains);
        parts.AddRange(with);
        screen.Frame(2);
        foreach (var (part, property, value) in values)
            Slide(screen, units, part, property, value);
        return units;
    }

    static GroundUnitDesigner OpenWalker(HeadlessClient screen, int pairs, double high)
        => OpenWith(screen, "troop-carrier", new[] { "walker-legs" }, ("carrier-engine", "PowerKw", 600), ("walker-legs", "StrengthPercent", pairs == 1 ? 250 : 150), ("walker-legs", "LegPairs", pairs), ("walker-legs", "LegM", high));

    static GroundUnitDesigner OpenRotorcraft(HeadlessClient screen, int rotors, double blade = 100)
        => OpenWith(screen, "attack-rotorcraft", Enumerable.Repeat("main-rotor", rotors).Append("turboshaft-engine"), ("turboshaft-engine", "ShaftKw", 3000), ("main-rotor", "BladePercent", blade), ("main-rotor", "Blades", 4));

    static GroundUnitDesigner OpenFanGunship(HeadlessClient screen, int pairs, double fan)
        => OpenWith(screen, "attack-rotorcraft", Enumerable.Repeat("fan-pods", pairs).Append("turboshaft-engine"), ("turboshaft-engine", "ShaftKw", 4500), ("fan-pods", "FanM", fan));

    static GroundUnitDesigner OpenOrnithopter(HeadlessClient screen, int pairs, double span)
        => OpenWith(screen, "attack-rotorcraft", Enumerable.Repeat("ornithopter-wings", pairs).Append("turboshaft-engine"), ("turboshaft-engine", "ShaftKw", 1600), ("ornithopter-wings", "SpanM", span));

    static void LearnToFlap(World world)
    {
        var known = world.Game.Factions[world.Colony("Red home").FactionOwnerID].Need<FactionInfoDB>().Data;
        known.Unlock("tech-flapping-flight");
        known.IncrementTechLevel("tech-flapping-flight");
    }

    /// <summary>The figures are as many and as large as is set, alike on both sides, and gone with the part models.</summary>
    [Test]
    public void LegsRotorsPodsAndWings_FollowTheirSliders([Values("walker-legs", "main-rotor", "fan-pods", "ornithopter-wings")] string mover)
    {
        BattleTests.FullField();
        var world = new World(_start);
        LearnToFlap(world);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            // A cutaway has them too, whatever is on the near side of the cut.
            Dictionary<string, (Vector3 Low, Vector3 High, int Faces)> Figures(string part)
            {
                viewer.Looks = GroundDesignViewer.Look.Outside;
                screen.Frame(2);
                Assert.That(viewer.FiguresForTest.Where(f => f.Key.StartsWith(part + ".")).SelectMany(f => f.Value).All(f => MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True, part);
                return viewer.FiguresForTest.Where(f => f.Key.StartsWith(part + ".") && f.Value.Count > 0).ToDictionary(f => f.Key, f => (Around(f.Value).Low, Around(f.Value).High, f.Value.Count));
            }
            void AreAlike(ICollection<(Vector3 Low, Vector3 High, int Faces)> figures, string what)
            {
                Assert.That(figures.Min(f => f.Low.Y), Is.EqualTo(-figures.Max(f => f.High.Y)).Within(0.03), what);
                Assert.That(figures.Select(f => f.Faces).Distinct().Count(), Is.EqualTo(1), what);
            }
            Assert.Multiple(() =>
            {
                for (int pairs = 1, faces = 0; mover == "walker-legs" && pairs <= 4; pairs++)
                {
                    OpenWalker(screen, pairs, 1.5);
                    var legs = Figures("walker-legs");
                    Assert.That(legs, Has.Count.EqualTo(2));
                    AreAlike(legs.Values, $"{pairs} pairs of legs");
                    Assert.That(legs.Values.Sum(l => l.Faces), Is.EqualTo(pairs * (faces = pairs == 1 ? legs.Values.Sum(l => l.Faces) : faces)), "each leg is whole");
                    double High(double legM)
                    {
                        OpenWalker(screen, pairs, legM);
                        return viewer.Shown!.Model.Vertices.Min(c => c.Z) - Figures("walker-legs").Values.Min(l => l.Low.Z);
                    }
                    Assert.That((High(1), High(3)), Is.EqualTo((1.0, 3.0)).Using<double>((a, b) => Math.Abs(a - b) < 0.04), "it stands on the ground");
                }
                for (int count = 1; mover == "main-rotor" && count <= 6; count++)
                {
                    OpenRotorcraft(screen, count, count > 2 ? 60 : 100);
                    Assert.That(Figures("main-rotor"), Has.Count.EqualTo(count));
                    Assert.That(viewer.FiguresForTest.ContainsKey("gear.tail-rotor"), Is.EqualTo(count == 1), $"{count} rotors");
                }
                for (int pairs = 1; mover == "fan-pods" && pairs <= 2; pairs++)
                {
                    OpenFanGunship(screen, pairs, 1.8);
                    var small = Figures("fan-pods");
                    AreAlike(small.Values, "pods");
                    OpenFanGunship(screen, pairs, 2.8);
                    var large = Figures("fan-pods");
                    Assert.That((small.Count, large.Count), Is.EqualTo((2 * pairs, 2 * pairs)));
                    Assert.That(large.Values.First().High.X - large.Values.First().Low.X, Is.EqualTo(1.15 * 2.8).Within(0.05));
                    Assert.That(small.Values.First().High.X - small.Values.First().Low.X, Is.EqualTo(1.15 * 1.8).Within(0.05));
                }
                for (int pairs = 1; mover == "ornithopter-wings" && pairs <= 3; pairs++)
                {
                    OpenOrnithopter(screen, pairs, 4);
                    var small = Figures("ornithopter-wings");
                    AreAlike(small.Values, "beating wings");
                    OpenOrnithopter(screen, pairs, 8);
                    var large = Figures("ornithopter-wings");
                    Assert.That((small.Count, large.Count), Is.EqualTo((2 * pairs, 2 * pairs)));
                    Assert.That(large.Values.Max(w => w.High.Y) - small.Values.Max(w => w.High.Y), Is.EqualTo(4).Within(0.2));
                }
                var gear = typeof(GroundDesignViewer).GetField("_gear", HeadlessClient.Any)!;
                gear.SetValue(viewer, false);
                screen.Frame(2);
                Assert.That(viewer.FiguresForTest, Is.Empty, "plain blocks without the part models");
                gear.SetValue(viewer, true);
                screen.Frame(2);
                Assert.That(viewer.FiguresForTest, Is.Not.Empty);
            });
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>With the mouse: rotors are added with the button and counted by the slider, and wings before they are researched, but not before their tech can be seen.</summary>
    [Test]
    public void TheNumberOfRotors_IsASlider_AndWingsAreAddedOnceTheirTechIsInSight()
    {
        var world = new World(_start);
        // The world knows all that ground kit needs, and here not this.
        var techs = world.Game.Factions[world.Colony("Red home").FactionOwnerID].Need<FactionInfoDB>().Data.Techs;
        techs["tech-flapping-flight"].Level = 0;
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var units = OpenUnitDesigner(screen, "attack-rotorcraft");
        try
        {
            var parts = Field<List<string>>(units, "_parts");
            screen.Click("tab-Design");
            screen.Click("row-main-rotor");
            Assert.That(screen.Items.Keys, Does.Contain("fitting-count"));
            screen.Click("tab-Parts");
            PickCategory(screen, "Lift");
            screen.Click("add-main-rotor");
            Assert.That(parts.Count(p => p == "main-rotor"), Is.EqualTo(2));
            Assert.That(screen.Items.Keys, Does.Contain("part-ornithopter-wings"), "it is there to be seen");
            screen.Click("add-ornithopter-wings");
            Assert.That(parts, Does.Contain("ornithopter-wings"));
            Assert.That(Field<GroundDesignStats>(units, "_stats").NeedsResearch, Does.Contain("Requires Flapping-wing Flight"));
            techs.Remove("tech-flapping-flight");
            GroundForcesSource.Refresh();
            screen.Frame(3);
            Assert.That(screen.Items.Keys, Does.Contain("part-main-rotor").And.Not.Contain("part-ornithopter-wings"));
        }
        finally { CloseUnitDesigner(screen); }
    }

    /// <summary>Pictures to look at of legs, rotors, fan pods and beating wings. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Explicit("Writes pictures to look at.")]
    [TestCase("walkers"), TestCase("rotors"), TestCase("fan-pods"), TestCase("beating-wings")]
    public void PicturesOfTheMovers(string of)
    {
        string folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "walkers-vtol-ornithopter-pictures");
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
            void Save(string name, string inspect, float yaw, float pitch, float far, bool cutaway = false, float down = 0)
            {
                viewer.Looks = cutaway ? GroundDesignViewer.Look.Cutaway : GroundDesignViewer.Look.Outside;
                screen.Frame(2);
                screen.Click("tab-Design");
                screen.Click("row-" + inspect);
                // The pointer off the list again, whose tip is in the way.
                screen.Click("tab-Design");
                screen.Click("tab-Inspect");
                viewer.Camera.SetView(yaw, pitch);
                viewer.Camera.Target = new Vector3(0, 0, -down);
                viewer.Camera.Distance = far;
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
                var stats = Field<GroundDesignStats>(GroundUnitDesignWindow.GetInstance().DesignerForTest, "_stats");
                TestContext.Out.WriteLine($"{name}: {stats.Problem} {string.Join("; ", stats.Stats.Where(s => s.Section is "Unit" or "Flight").Select(s => $"{s.Name} {s.Value}"))}");
            }
            foreach (var (name, pairs, high) in new[] { ("biped-walker", 1, 2.0), ("quadruped-walker", 2, 1.5), ("quadruped-walker-tall-legs", 2, 3.0), ("hexapod-walker", 3, 1.5), ("octopod-walker", 4, 1.0) })
            {
                if (of != "walkers")
                    break;
                OpenWalker(screen, pairs, high);
                Save(name, "walker-legs", 40, 12, high > 2 ? 20 : 15, down: 0.6f);
                if (pairs <= 2 && high <= 2)
                {
                    Save(name + "-side", "walker-legs", 90, 4, 13, down: 0.6f);
                    Save(name + "-front", "walker-legs", 0, 4, 11, down: 0.6f);
                    Save(name + "-cutaway", "walker-legs", 60, 15, 14, true, 0.6f);
                }
            }
            if (of == "rotors")
            {
                OpenRotorcraft(screen, 1);
                Save("single-rotor-helicopter", "main-rotor", 130, 22, 24);
                OpenRotorcraft(screen, 4, 60);
                Save("quadcopter", "main-rotor", 40, 32, 28);
                Save("quadcopter-top", "main-rotor", 90, 84, 28);
                OpenRotorcraft(screen, 6, 60);
                Save("six-rotor-aircraft", "main-rotor", 40, 40, 34);
                // Two carry a longer body, with soldiers in it.
                var tandem = OpenRotorcraft(screen, 2, 70);
                Field<List<string>>(tandem, "_parts").AddRange(new[] { "troop-bench", "troop-bench" });
                screen.Frame(2);
                Save("tandem-rotor-helicopter", "main-rotor", 50, 22, 27);
                Save("tandem-rotor-helicopter-side", "main-rotor", 90, 5, 25);
                Save("tandem-rotor-helicopter-cutaway", "main-rotor", 70, 18, 24, true);
            }
            if (of == "fan-pods")
            {
                OpenFanGunship(screen, 1, 2.8);
                Save("twin-ducted-fan-vtol", "fan-pods", 40, 25, 17);
                Save("twin-ducted-fan-vtol-front", "fan-pods", 0, 6, 15);
                Save("twin-ducted-fan-vtol-cutaway", "fan-pods", 60, 22, 16, true);
                OpenFanGunship(screen, 2, 2);
                Save("quad-ducted-fan-vtol", "fan-pods", 40, 28, 18);
            }
            if (of == "beating-wings")
            {
                OpenOrnithopter(screen, 2, 6);
                Save("four-wing-ornithopter", "ornithopter-wings", 40, 24, 29);
                Save("four-wing-ornithopter-front", "ornithopter-wings", 0, 8, 26);
                Save("four-wing-ornithopter-top", "ornithopter-wings", 90, 84, 30);
                Save("four-wing-ornithopter-cutaway", "ornithopter-wings", 60, 20, 26, true);
                OpenOrnithopter(screen, 3, 5);
                Save("six-wing-ornithopter", "ornithopter-wings", 40, 28, 26);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
