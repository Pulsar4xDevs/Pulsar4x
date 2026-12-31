using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 62: the ship build seen with its job's progress (<see cref="ShipAssembly"/>) and the launch of a new hull on strap-on boosters
/// (<see cref="HullLaunchFlight"/>).
/// </summary>
[TestFixture]
public class ShipAssemblyTests
{
    static ShipMapModel _model = null!;

    [OneTimeSetUp]
    public void RealDesign()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var data = created.Game.StartingGameData;
        foreach (var design in created.Faction.Blob<FactionInfoDB>().ShipDesigns.Values.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            design.GetOrCreateLayout(data);
            if (ShipMapModels.Of(design, data) is { } model && model.Fine.Parts.Any(p => p == ShipMapModel.Hull)
                && model.Fine.Parts.Any(p => p != ShipMapModel.Hull && p != ShipMapModel.DoorClosed && p != ShipMapModel.DoorOpen))
            {
                _model = model;
                return;
            }
        }
        Assert.Fail("no stock design with both hull and parts");
    }

    [Test]
    public void Stages_GoComponents_Structure_Armour_ThenClampsOpenAndLightsOn()
    {
        Assert.That(ShipAssembly.At(0).Stage, Is.EqualTo(AssemblyStage.Components));
        Assert.That(ShipAssembly.At(0.3).Stage, Is.EqualTo(AssemblyStage.Components));
        Assert.That(ShipAssembly.At(0.6).Stage, Is.EqualTo(AssemblyStage.Structure));
        Assert.That(ShipAssembly.At(0.9).Stage, Is.EqualTo(AssemblyStage.Armour));
        Assert.That(ShipAssembly.At(0.98).Stage, Is.EqualTo(AssemblyStage.Reveal));
        Assert.That(ShipAssembly.At(1).Stage, Is.EqualTo(AssemblyStage.Done));

        var mid = ShipAssembly.At(0.55);
        Assert.That((mid.Components, mid.Structure, mid.Armour), Is.EqualTo((1.0, 0.0, 0.0)));
        var armouring = ShipAssembly.At(0.9);
        Assert.That(armouring.Structure, Is.EqualTo(1));
        Assert.That(armouring.Armour, Is.InRange(0.5, 0.65));
        Assert.That((armouring.Clamps, armouring.Lights), Is.EqualTo((1.0, 0.0)), "held and dark until the reveal");
        var done = ShipAssembly.At(1);
        Assert.That((done.Components, done.Structure, done.Armour, done.Clamps, done.Lights), Is.EqualTo((1.0, 1.0, 1.0, 0.0, 1.0)));

        double last = -1;
        for (double p = 0; p <= 1; p += 0.01)
        {
            var s = ShipAssembly.At(p);
            double sum = s.Components + s.Structure + s.Armour + s.Lights;
            Assert.That(sum, Is.GreaterThanOrEqualTo(last - 1e-12), $"never goes back at {p}");
            last = sum;
        }
    }

    [Test]
    public void Flights_AreSmoothArcs_SpeedingUpAndStoppingOnTheirPlace_WithNoBounce()
    {
        var from = (10.0, 40.0, 60.0);
        var to = (2.0, 0.0, 0.0);
        var lift = (0.0, 8.0, 15.0);
        Assert.That(ShipAssembly.Arc(from, to, lift, 0), Is.EqualTo(from));
        Assert.That(ShipAssembly.Arc(from, to, lift, 1), Is.EqualTo(to));

        double Left(double t)
        {
            var p = ShipAssembly.Arc(from, to, lift, t);
            return Math.Sqrt(Math.Pow(p.X - to.Item1, 2) + Math.Pow(p.Y - to.Item2, 2) + Math.Pow(p.Z - to.Item3, 2));
        }
        double lastLeft = double.MaxValue, lastStep = 0;
        const double dt = 0.01;
        for (int i = 1; i <= 100; i++)
        {
            double t = i * dt;
            double left = Left(t);
            Assert.That(left, Is.LessThanOrEqualTo(lastLeft + 1e-9), $"closes in all the way, never past its place, at {t}");
            var a = ShipAssembly.Arc(from, to, lift, t - dt);
            var b = ShipAssembly.Arc(from, to, lift, t);
            double step = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2) + Math.Pow(b.Z - a.Z, 2));
            Assert.That(step, Is.GreaterThanOrEqualTo(lastStep * 0.95), $"speeds up to the snap, at {t}");
            lastStep = step;
            lastLeft = left;
        }
        Assert.That(ShipAssembly.Ease(1.5), Is.EqualTo(1), "no overshoot past the end");

        Assert.That(ShipAssembly.FlightTime(0, 5, 0), Is.EqualTo(0));
        Assert.That(ShipAssembly.FlightTime(4, 5, 0.5), Is.EqualTo(0), "the last waits its turn");
        Assert.That(Enumerable.Range(0, 5).Select(i => ShipAssembly.FlightTime(i, 5, 1)), Is.All.EqualTo(1));
    }

    [Test]
    public void Pose_BuildsTheRealDesign_PartsFirst_ThenStructure_ThenArmour()
    {
        var mesh = _model.Fine;
        int parts = Enumerable.Range(0, mesh.TriangleCount).Count(t => mesh.Parts[t] is not (ShipMapModel.Hull or ShipMapModel.DoorClosed or ShipMapModel.DoorOpen));
        int hull = mesh.Parts.Count(p => p is ShipMapModel.Hull or ShipMapModel.DoorClosed);

        Assert.That(ShipAssembly.Pose(mesh, 0).TriangleCount, Is.EqualTo(0), "nothing yet");
        var components = ShipAssembly.Pose(mesh, ShipAssembly.ComponentsEnd);
        Assert.That(components.TriangleCount, Is.EqualTo(parts), "every component, no hull");
        Assert.That(components.Parts, Has.None.EqualTo(ShipMapModel.Hull));
        Assert.That(SamePoints(components, Original(mesh, t => mesh.Parts[t] is not (ShipMapModel.Hull or ShipMapModel.DoorClosed or ShipMapModel.DoorOpen))),
            "each component sits where the design has it");

        var structure = ShipAssembly.Pose(mesh, ShipAssembly.StructureEnd);
        Assert.That(structure.TriangleCount, Is.EqualTo(parts + hull), "the structure all up");
        var built = ShipAssembly.Pose(mesh, 1);
        Assert.That(built.TriangleCount, Is.EqualTo(parts + 2 * hull), "armour over the structure");

        var half = ShipAssembly.Pose(mesh, 0.25);
        Assert.That(half.TriangleCount, Is.InRange(1, parts), "some components flying in");
    }

    [Test]
    public void Clamps_HoldTheHull_UntilTheReveal_ThenRetractToTheirPosts()
    {
        var held = ShipAssembly.Clamps(-10, 10, 3, ShipAssembly.At(0.9));
        var open = ShipAssembly.Clamps(-10, 10, 3, ShipAssembly.At(1));
        Assert.That(held, Has.Count.EqualTo(6));
        Assert.That(held.Select(a => Math.Abs(a.Tip.Y)), Is.All.EqualTo(3.0).Within(1e-9), "on the hull");
        Assert.That(open.Select(a => (a.Tip.X, a.Tip.Y)), Is.EqualTo(open.Select(a => (a.Post.X, a.Post.Y))), "back at the posts");
    }

    [Test]
    public void HullLaunch_ClimbsOnARingOfBoosters_ThatSeparate_BurnOut_AndFallAway()
    {
        const double length = 120, radius = 8;
        int count = HullLaunchFlight.BoosterCount(length);
        Assert.That(count, Is.GreaterThan(1), "more boosters than the ferry's one");
        Assert.That(HullLaunchFlight.BoosterCount(50), Is.EqualTo(4));
        Assert.That(HullLaunchFlight.BoosterCount(250), Is.EqualTo(8));

        var pad = HullLaunchFlight.Pose(0, length, radius);
        Assert.That(pad.Stage, Is.EqualTo(HullLaunchStage.Ignition));
        Assert.That(pad.Boosters.Select(b => b.Thrust), Is.All.EqualTo(0), "not lit yet");

        var climb = HullLaunchFlight.Pose(0.25, length, radius);
        Assert.That(climb.Stage, Is.EqualTo(HullLaunchStage.Climb));
        Assert.That(climb.Boosters, Has.Count.EqualTo(count));
        Assert.That(climb.Boosters.Select(b => b.Attached), Is.All.True);
        Assert.That(climb.Boosters.Select(b => b.Thrust), Is.All.EqualTo(1));
        Assert.That(climb.Boosters.Select(b => b.PlumeM), Is.All.GreaterThan(0));
        Assert.That(climb.Heading, Is.EqualTo((0.0, 0.0, 1.0)), "straight up");
        double ring = climb.Boosters.Select(b => Math.Sqrt(b.At.X * b.At.X + b.At.Y * b.At.Y)).Distinct().Single();
        Assert.That(ring, Is.GreaterThan(radius), "beside the hull, not in it");

        var gone = HullLaunchFlight.Pose(1, length, radius);
        Assert.That(gone.Stage, Is.EqualTo(HullLaunchStage.Separated));
        Assert.That(gone.Boosters.Select(b => (b.Attached, b.Thrust, b.PlumeM, b.Alpha)), Is.All.EqualTo((false, 0.0, 0.0, 0.0)));
        Assert.That(gone.Heading.Z, Is.LessThan(0.9), "pitched over downrange");
        Assert.That(gone.Heading.X, Is.GreaterThan(0));

        double lastHull = 0, lastOut = 0, lastGap = 0;
        for (double p = HullLaunchFlight.SeparationShare; p <= 1; p += 0.02)
        {
            var pose = HullLaunchFlight.Pose(p, length, radius);
            Assert.That(pose.At.Z, Is.GreaterThanOrEqualTo(lastHull), $"the hull keeps climbing at {p}");
            var b = pose.Boosters[0];
            double outward = Math.Sqrt(b.At.X * b.At.X + b.At.Y * b.At.Y);
            Assert.That(outward, Is.GreaterThanOrEqualTo(lastOut), $"the boosters move away at {p}");
            double gap = pose.At.Z - b.At.Z;
            Assert.That(gap, Is.GreaterThanOrEqualTo(lastGap - 1e-9), $"and fall behind at {p}");
            (lastHull, lastOut, lastGap) = (pose.At.Z, outward, gap);
        }
    }

    [Test]
    public void Replay_RunsTheBuildOnceQuickly_ThenStops()
    {
        ShipBuildReplay.Start(7, "freighter", 100);
        Assert.That(ShipBuildReplay.Progress(100), Is.EqualTo(0));
        Assert.That(ShipBuildReplay.Progress(100 + ShipBuildReplay.Seconds / 2), Is.EqualTo(0.5).Within(1e-9));
        Assert.That(ShipBuildReplay.Playing!.ColonyId, Is.EqualTo(7));
        Assert.That(ShipBuildReplay.Progress(100 + ShipBuildReplay.Seconds + 0.1), Is.Null);
        Assert.That(ShipBuildReplay.Playing, Is.Null);
    }

    static Mesh3D Original(Mesh3D m, Func<int, bool> keep)
    {
        var tris = Enumerable.Range(0, m.TriangleCount).Where(keep).ToList();
        return new Mesh3D(tris.SelectMany(t => Enumerable.Range(0, 3).SelectMany(c => m.Points.Skip(m.Triangles[3 * t + c] * 3).Take(3))).ToArray(),
            Array.Empty<int>(), Array.Empty<float>(), Array.Empty<byte>());
    }

    static bool SamePoints(Mesh3D posed, Mesh3D original)
    {
        var a = posed.Points.OrderBy(v => v).ToArray();
        var b = original.Points.OrderBy(v => v).ToArray();
        return a.Length == b.Length && a.Zip(b).All(z => Math.Abs(z.First - z.Second) < 1e-4);
    }
}
