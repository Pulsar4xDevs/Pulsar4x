using System;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The people in the pictures of the unit designer: the crew at their posts, and the soldiers on the benches.</summary>
public partial class ArmyTests
{
    static (Vector3 Low, Vector3 High) Around(GroundModel3D model, Func<GroundModel3D.Face, bool>? of = null)
        => Around(model.Faces.Where(f => of?.Invoke(f) != false).Select(f => new XRayRenderer.ModuleTri(f.A, f.B, f.C, f.Normal, default)));

    /// <summary>How many people are in it: the two hands and the face of each are in this paint, and nothing else is.</summary>
    static int Sitters(GroundModel3D model) => model.Faces.Count(f => f.Paint == GroundPaint.Skin) / (3 * 12);

    static readonly (CrewPosture Posture, Vector3 Room)[] _stations = { (CrewPosture.Reclining, new(1.7f, 0.5f, 0.95f)), (CrewPosture.Sitting, new(0.85f, 0.5f, 1.2f)), (CrewPosture.Standing, new(0.55f, 0.5f, 1.85f)) };

    [Test]
    public void ACrewman_FillsTheRoomOfThePosture_LooksAhead_AndGrowsWithTheSpecies() => Assert.Multiple(() =>
    {
        foreach (var (posture, room) in _stations)
        {
            var model = GroundModel3D.MakeCrew(room, posture, 1.8f);
            var (low, high) = Around(model);
            TestContext.Out.WriteLine($"{posture}: {low} to {high} in {room}");
            Assert.That(Sitters(model), Is.EqualTo(1));
            Assert.That(model.Faces.All(f => MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True);
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.That(low[axis], Is.GreaterThan(-room[axis] / 2 - 0.02f), $"{posture}, axis {axis}: inside");
                Assert.That(high[axis], Is.LessThan(room[axis] / 2 + 0.02f), $"{posture}, axis {axis}: inside");
                Assert.That(high[axis] - low[axis], Is.GreaterThan(0.88f * room[axis]), $"{posture}, axis {axis}: and no smaller");
            }
            Assert.That(low.Z, Is.EqualTo(-room.Z / 2).Within(0.02), "on the floor");
            // The hands are in front of the head.
            var skin = model.Faces.Where(f => f.Paint == GroundPaint.Skin).Select(f => (f.A + f.B + f.C) / 3).ToList();
            float top = skin.Max(p => p.Z);
            Assert.That(skin.Where(p => p.Z < top - 0.3f).Average(p => p.X), Is.GreaterThan(skin.Where(p => p.Z >= top - 0.3f).Average(p => p.X) + 0.15f), $"{posture} looks ahead");
            var (tallLow, tallHigh) = Around(GroundModel3D.MakeCrew(room, posture, 2.25f));
            Assert.That(tallLow.Z, Is.EqualTo(low.Z).Within(0.001));
            Assert.That(tallHigh.Z - tallLow.Z, Is.EqualTo(1.25f * (high.Z - low.Z)).Within(0.02), $"{posture}, a taller species");
        }
    });

    [Test]
    public void ABench_HasASoldierOnEverySeat_AgainstItsBack_WhoLooksInwards() => Assert.Multiple(() =>
    {
        for (int seats = 2; seats <= 10; seats++)
            foreach (int left in new[] { 1, -1 })
            {
                string what = $"{seats} seats, {(left > 0 ? "left" : "right")}";
                var room = new Vector3(0.48f * seats, 0.8f, 1.3f);
                var model = GroundModel3D.MakeBench(room, seats, left, 1.8f);
                Assert.That(Sitters(model), Is.EqualTo(seats), what);
                var (low, high) = Around(model);
                for (int axis = 0; axis < 3; axis++)
                    Assert.That(low[axis] > -room[axis] / 2 - 0.01f && high[axis] < room[axis] / 2 + 0.01f, Is.True, $"{what}, axis {axis}: {low} to {high}");
                // Faces are over the seats, evenly, and the boots stand on the floor away from the wall.
                var faces = model.Faces.Where(f => f.Paint == GroundPaint.Skin && f.A.Z > 0.2f).GroupBy(f => (int)MathF.Floor((f.A.X + room.X / 2) / 0.48f)).ToList();
                Assert.That(faces, Has.Count.EqualTo(seats), what);
                var boots = model.Faces.Where(f => f.Paint == GroundPaint.Dark && f.A.Z < -0.55f).ToList();
                Assert.That(boots.Min(f => f.A.Z), Is.EqualTo(-0.65f).Within(0.02), what + ": feet down");
                Assert.That(boots.Average(f => left * f.A.Y), Is.LessThan(faces.SelectMany(g => g).Average(f => left * f.A.Y) - 0.2f), what + ": legs inwards");
            }
    });

    /// <summary>In the designer: with the part models the people, live with the settings, and without them the plain blocks.</summary>
    [Test]
    public void TheCrewAndTheSoldiersOnTheBenches_AreInThePicture_OnlyWithThePartModels()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            var units = OpenUnitDesigner(screen, "tank");
            viewer.Looks = GroundDesignViewer.Look.Cutaway;
            (Vector3 Size, Vector3 Room) At(CrewPosture posture)
            {
                Slide(screen, units, "crewman", "Posture", (double)posture);
                Assert.That(viewer.FiguresForTest.Keys, Is.SupersetOf(new[] { "crewman.1", "crewman.2", "crewman.3", "crewman.4" }));
                var (low, high) = Around(viewer.FiguresForTest["crewman.2"]);
                var room = viewer.Shown!.Model.Modules.Single(m => m.SlotId == "crewman.2");
                return (high - low, new((float)(room.Max.X - room.Min.X), (float)(room.Max.Y - room.Min.Y), (float)(room.Max.Z - room.Min.Z)));
            }
            var (reclining, sitting, standing) = (At(CrewPosture.Reclining), At(CrewPosture.Sitting), At(CrewPosture.Standing));
            Assert.That(new[] { reclining.Size.Z, sitting.Size.Z, standing.Size.Z }, Is.Ordered.Ascending);
            Assert.That(new[] { reclining.Room.Z, sitting.Room.Z, standing.Room.Z }, Is.Ordered.Ascending);
            Assert.That(new[] { standing.Size.X, sitting.Size.X, reclining.Size.X }, Is.Ordered.Ascending);
            Assert.That(new[] { standing.Room.X, sitting.Room.X, reclining.Room.X }, Is.Ordered.Ascending);

            units = OpenUnitDesigner(screen, "troop-carrier");
            Slide(screen, units, "troop-bench", "Seats", 3);
            int few = viewer.FiguresForTest["troop-bench.1"].Count;
            Slide(screen, units, "troop-bench", "Seats", 9);
            Assert.That(viewer.FiguresForTest["troop-bench.1"].Count, Is.GreaterThan(2.5 * few));

            var gear = typeof(GroundDesignViewer).GetField("_gear", HeadlessClient.Any)!;
            gear.SetValue(viewer, false);
            screen.Frame(2);
            Assert.That(viewer.FiguresForTest, Is.Empty);
            gear.SetValue(viewer, true);
            screen.Frame(2);
            Assert.That(viewer.FiguresForTest.Keys, Is.SupersetOf(new[] { "crewman.1", "troop-bench.1", "troop-bench.2" }));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>Pictures to look at of the crew and the benches. Run by name.</summary>
    [TestCase("tank"), TestCase("fighter,carrier"), Explicit("Writes pictures to look at.")]
    public void PicturesOfTheCrew(string only)
    {
        string folder = Path.Combine(Path.GetTempPath(), "crew-bench-poses-pictures");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            void Shot(string name, string design, string part, string property, double value, float yaw, float pitch, float near = 0, GroundDesignViewer.Look look = GroundDesignViewer.Look.Cutaway)
            {
                if (!only.Split(',').Any(name.StartsWith))
                    return;
                var units = OpenUnitDesigner(screen, design);
                units.InspectPart(part);
                screen.Click("tab-Inspect");
                viewer.Looks = look;
                Slide(screen, units, part, property, value);
                typeof(GroundDesignViewer).GetField("_framed", HeadlessClient.Any)!.SetValue(viewer, null);
                screen.Frame();
                viewer.Camera.SetView(yaw, pitch);
                viewer.Camera.Distance *= 1.15f;
                if (near > 0)
                {
                    var (low, high) = Around(viewer.FiguresForTest[part + (part == "crewman" && design == "tank" ? ".2" : ".1")]);
                    (viewer.Camera.Target, viewer.Camera.Distance) = ((low + high) / 2, near);
                }
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
            }
            foreach (var posture in Enum.GetValues<CrewPosture>())
            {
                string called = posture.ToString().ToLowerInvariant();
                Shot("tank-crew-" + called, "tank", "crewman", "Posture", (double)posture, 80, 12);
                Shot($"tank-crew-{called}-close", "tank", "crewman", "Posture", (double)posture, 60, 15, 6);
            }
            Shot("tank-crew-sitting-see-through", "tank", "crewman", "Posture", 1, 60, 15, look: GroundDesignViewer.Look.SeeThrough);
            Shot("tank-crew-sitting-outside", "tank", "crewman", "Posture", 1, 60, 15, look: GroundDesignViewer.Look.Outside);
            Shot("fighter-pilot-reclining", "fighter-jet", "crewman", "Posture", 0, 80, 12);
            Shot("fighter-pilot-reclining-close", "fighter-jet", "crewman", "Posture", 0, 70, 12, 5);
            Shot("fighter-pilot-sitting-close", "fighter-jet", "crewman", "Posture", 1, 70, 12, 5);
            Shot("carrier-bench-small", "troop-carrier", "troop-bench", "Seats", 2, 70, 22);
            Shot("carrier-bench-large", "troop-carrier", "troop-bench", "Seats", 10, 70, 22);
            Shot("carrier-bench-close", "troop-carrier", "troop-bench", "Seats", 5, 60, 25, 5);
            Shot("carrier-bench-end", "troop-carrier", "troop-bench", "Seats", 5, 160, 25, 5);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
