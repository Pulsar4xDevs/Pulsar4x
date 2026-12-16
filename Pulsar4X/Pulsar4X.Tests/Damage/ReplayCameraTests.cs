using System;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The Hit Replay viewer's camera across the hits of a combined replay (<see cref="XRayCameraDirector"/>,
/// <see cref="PlanCameraDirector"/>), its pace per hit (<see cref="ReplayPlayback.StepSecondsFor"/>) and where the plan's hit arrows
/// meet the drawn hull. Pure maths: no ImGui or SDL.
/// </summary>
[TestFixture]
public class ReplayCameraTests
{
    const float Tol = 1e-4f;
    static readonly XRayModelFrame Model = new(Vector3.Zero, 100);

    /// <summary>A hit round (x, y, 0), its shot going +Y.</summary>
    static XRayHitFocus Hit(int n, float x, float y) => new(n, new Vector3(x - 1, y - 1, -1), new Vector3(x + 1, y + 1, 1), new Vector3(0, 1, 0));

    static XRayCamera PlayerCamera() => new() { Target = new Vector3(5, 0, 0), Yaw = 1.0f, Pitch = 0.3f, Distance = 80 };

    static void AssertPose(XRayCamera c, XRayPose p)
    {
        Assert.That(c.Target.X, Is.EqualTo(p.Target.X).Within(Tol));
        Assert.That(c.Target.Y, Is.EqualTo(p.Target.Y).Within(Tol));
        Assert.That(c.Target.Z, Is.EqualTo(p.Target.Z).Within(Tol));
        Assert.That(ReplayCameraMath.WrapPi(c.Yaw - p.Yaw), Is.EqualTo(0).Within(Tol));
        Assert.That(c.Pitch, Is.EqualTo(p.Pitch).Within(Tol));
        Assert.That(c.Distance, Is.EqualTo(p.Distance).Within(Tol * p.Distance));
    }

    [Test]
    public void Free_KeepsThePlayersCamera_AcrossHits()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        var player = XRayPose.Of(camera);
        for (int n = 1; n <= 3; n++)
            for (int frame = 0; frame < 30; frame++)
            {
                director.Update(camera, ReplayCameraMode.Free, 0.75, 1 / 30.0, Hit(n, 10 * n, -5 * n), Model);
                AssertPose(camera, player);
            }
        Assert.That(director.Moving, Is.False);
    }

    [Test]
    public void Free_OnAnotherModel_KeepsTheAngles_AndScalesDistanceAndOffsetWithItsSize()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.Free, 0, 0, Hit(1, 0, 0), Model);
        director.Update(camera, ReplayCameraMode.Free, 0, 0, Hit(2, 0, 0), new XRayModelFrame(new Vector3(1, 1, 1), 200));
        AssertPose(camera, new XRayPose(new Vector3(11, 1, 1), 1.0f, 0.3f, 160));
    }

    [Test]
    public void FollowTarget_CentresOnEachHit_KeepingAnglesZoom_AndThePlayersOffsetFromIt()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 0, Hit(1, 10, 0), Model);
        AssertPose(camera, new XRayPose(new Vector3(10, 0, 0), 1.0f, 0.3f, 80));

        // The player pans 3 m and orbits while hit 1 plays: hit 2 keeps both.
        camera.Target += new Vector3(0, 3, 0);
        camera.Yaw = 2.0f;
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 1 / 30.0, Hit(1, 10, 0), Model);
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 1 / 30.0, Hit(2, -20, 4), Model);
        AssertPose(camera, new XRayPose(new Vector3(-20, 7, 0), 2.0f, 0.3f, 80));
    }

    [Test]
    public void AutoFrame_FramesEachHit_FromAQuarterView_OnTheSideItsShotCameFrom()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 0, Hit(1, 10, 0), Model);
        Assert.That(camera.Target.X, Is.EqualTo(10).Within(Tol));
        // The shot goes +Y: every quarter view is as square to it; the two on -Y (where it came from) win, and of those -45 degrees
        // is nearer the old yaw of 1 rad.
        Assert.That(ReplayCameraMath.WrapPi(camera.Yaw), Is.EqualTo(-MathF.PI / 4).Within(Tol));
        Assert.That(camera.Pitch, Is.EqualTo(XRayCameraDirector.FramePitchDeg * MathF.PI / 180).Within(Tol));
        Assert.That(camera.Distance, Is.LessThan(80), "closer than the whole-ship view");
        float first = camera.Distance;

        camera.Distance = 300; // the player zooms out; the next hit is framed again
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 1 / 30.0, Hit(1, 10, 0), Model);
        Assert.That(camera.Distance, Is.EqualTo(300));
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 1 / 30.0, Hit(2, -30, 2), Model);
        Assert.That(camera.Target.X, Is.EqualTo(-30).Within(Tol));
        Assert.That(camera.Distance, Is.EqualTo(first).Within(Tol * first));

        // A round from fore and port, going aft and to starboard: the quarter view square to its line, on the port side (135 degrees).
        var oblique = new XRayHitFocus(3, new Vector3(-1), new Vector3(1), new Vector3(-0.6f, -0.75f, -0.3f));
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 1 / 30.0, oblique, Model);
        Assert.That(ReplayCameraMath.WrapPi(camera.Yaw), Is.EqualTo(3 * MathF.PI / 4).Within(Tol));
    }

    [Test]
    public void AMoveBetweenHits_IsEased_OverTheTransition_AndAPlayersMoveStopsIt()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 0, Hit(1, 0, 0), Model);
        director.Update(camera, ReplayCameraMode.FollowTarget, 0.75, 1 / 30.0, Hit(2, 30, 0), Model);
        Assert.That(director.Moving, Is.True);
        Assert.That(camera.Target.X, Is.EqualTo(0).Within(Tol), "the move starts where the camera is");
        var xs = new System.Collections.Generic.List<float>();
        for (int i = 0; i < 30; i++)
        {
            director.Update(camera, ReplayCameraMode.FollowTarget, 0.75, 0.05, Hit(2, 30, 0), Model);
            xs.Add(camera.Target.X);
        }
        Assert.That(xs, Is.Ordered, "never back");
        Assert.That(xs[6] - xs[5], Is.GreaterThan(xs[1] - xs[0]), "eased in: slow, then faster");
        Assert.That(xs[14], Is.EqualTo(30).Within(Tol), "there after 0.75 s");
        Assert.That(director.Moving, Is.False);

        director.Update(camera, ReplayCameraMode.FollowTarget, 0.75, 0.05, Hit(3, 60, 0), Model);
        director.Update(camera, ReplayCameraMode.FollowTarget, 0.75, 0.2, Hit(3, 60, 0), Model);
        float x = camera.Target.X;
        director.UserMoved();
        director.Update(camera, ReplayCameraMode.FollowTarget, 0.75, 0.2, Hit(3, 60, 0), Model);
        Assert.That(camera.Target.X, Is.EqualTo(x), "the player's move wins");
    }

    [Test]
    public void Adopt_TakesTheCameraAsItIs_ForTheHitShown()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 0, Hit(1, 10, 0), Model);
        camera.Target = Vector3.Zero;
        camera.Distance = 135; // "Reset": the whole ship
        director.Adopt();
        director.Update(camera, ReplayCameraMode.AutoFrame, 0, 0, Hit(1, 10, 0), Model);
        Assert.That(camera.Target, Is.EqualTo(Vector3.Zero));
        Assert.That(camera.Distance, Is.EqualTo(135));
    }

    [Test]
    public void AZeroTransition_Cuts()
    {
        var director = new XRayCameraDirector();
        var camera = PlayerCamera();
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 0, Hit(1, 0, 0), Model);
        director.Update(camera, ReplayCameraMode.FollowTarget, 0, 1 / 30.0, Hit(2, 40, 0), Model);
        Assert.That(camera.Target.X, Is.EqualTo(40).Within(Tol));
        Assert.That(director.Moving, Is.False);
    }

    [Test]
    public void ThePlan_FollowsOrFramesEachHit_AndInFreeLeavesTheViewAlone()
    {
        var canvas = new ReplayCanvas(1000, 500, 40, 10);
        var hit1 = new PlanHitFocus(1, new Rect2d(4, -1, 2, 2));
        var hit2 = new PlanHitFocus(2, new Rect2d(-11, 1, 2, 2));
        var player = new ReplayView(3, 6, 0);

        var free = new PlanCameraDirector();
        Assert.That(free.Update(player, canvas, ReplayCameraMode.Free, 0.75, 0.1, hit1), Is.Null);
        Assert.That(free.Update(player, canvas, ReplayCameraMode.Free, 0.75, 0.1, hit2), Is.Null);

        var follow = new PlanCameraDirector();
        var v = follow.Update(player, canvas, ReplayCameraMode.FollowTarget, 0, 0, hit1)!.Value;
        Assert.That((v.Zoom, v.FocusX, v.FocusY), Is.EqualTo((3.0, 5.0, 0.0)));
        var panned = v with { FocusY = 1 };
        Assert.That(follow.Update(panned, canvas, ReplayCameraMode.FollowTarget, 0, 0.1, hit1), Is.Null);
        v = follow.Update(panned, canvas, ReplayCameraMode.FollowTarget, 0, 0.1, hit2)!.Value;
        Assert.That((v.Zoom, v.FocusX, v.FocusY), Is.EqualTo((3.0, -10.0, 3.0)), "the zoom and the pan of 1 m kept");

        var frame = new PlanCameraDirector();
        v = frame.Update(player, canvas, ReplayCameraMode.AutoFrame, 0, 0, hit2)!.Value;
        Assert.That(v, Is.EqualTo(ReplayView.Frame(canvas, hit2.Area!.Value)));
        var half = frame.Update(v, canvas, ReplayCameraMode.AutoFrame, 1, 0, hit1)!.Value;
        Assert.That(half, Is.EqualTo(v), "a move starts where the view is");
        half = frame.Update(half, canvas, ReplayCameraMode.AutoFrame, 1, 0.5, hit1)!.Value;
        Assert.That(half.FocusX, Is.EqualTo(-2.5).Within(1e-9), "half way in time, half way across from -10 to 5 (eased, symmetric)");
    }

    [Test]
    public void EachHitPlaysInTheChosenSeconds_SoTheVideoIsAsLongAsPlayAll()
    {
        // The overnight test's fight: 6 joined hits, 75 engine frames, used to take 0.6 s a frame (46 s and the hold).
        double step = ReplayPlayback.StepSecondsFor(75, 6, 4);
        Assert.That(ReplayPlayback.FramesDuration(75, step), Is.EqualTo(24).Within(1e-9), "6 hits x 4 s");
        Assert.That(ReplayPlayback.FramesAt(75, 24, step).Step, Is.EqualTo(75));
        Assert.That(ReplayPlayback.StepSecondsFor(75, 6, 0), Is.EqualTo(ReplayPlayback.StepSeconds), "0: the old 0.6 s a frame");
        // A colony impact with one frame no longer makes a 1 s video.
        Assert.That(ReplayPlayback.FramesDuration(1, ReplayPlayback.StepSecondsFor(1, 1, 4)), Is.EqualTo(4).Within(1e-9));
    }

    [Test]
    public void APlanArrow_EndsOnTheArmourOutline_NotTheShipsBox()
    {
        // A 40 x 10 m box holding a diamond hull: nose and tail at x = ±20, beam ±5 at x = 0.
        var outline = new[] { new Vec2d(20, 0), new Vec2d(0, 5), new Vec2d(-20, 0), new Vec2d(0, -5) };
        var fromPort = new DamageReplayImpact("Kinetic", new Vec3d(10, 5, 0), new Vec3d(0, -1, 0), 1e6, null);
        var (box, _) = DamageReplayWindow.HullPoint(fromPort, 40, 10, Array.Empty<Vec2d>());
        Assert.That((box.X, box.Y), Is.EqualTo((10.0, 5.0)), "no outline: the box");
        var (tip, dir) = DamageReplayWindow.HullPoint(fromPort, 40, 10, outline);
        Assert.That(tip.X, Is.EqualTo(10).Within(1e-9));
        Assert.That(tip.Y, Is.EqualTo(2.5).Within(1e-9), "the diamond's edge at x = 10");
        Assert.That((dir.X, dir.Y), Is.EqualTo((0.0, -1.0)));

        var nose = new DamageReplayImpact("Kinetic", new Vec3d(30, 0, 0), new Vec3d(-1, 0, 0), 1e6, null);
        Assert.That(DamageReplayWindow.HullPoint(nose, 40, 10, outline).Point.X, Is.EqualTo(20).Within(1e-9));
        var miss = new DamageReplayImpact("Kinetic", new Vec3d(0, 20, 0), new Vec3d(1, 0, 0), 1e6, null);
        Assert.That(DamageReplayWindow.HullPoint(miss, 40, 10, outline).Point.X, Is.EqualTo(-20).Within(1e-9),
            "a line that misses the ship is aimed at the centre, and meets the tail");
    }
}
