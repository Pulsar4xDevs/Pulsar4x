using System;
using System.Diagnostics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>Shuttle stepping and cloud flicker at the tick rate: the map's drawn time runs on smoothly between the
/// simulation's clock pushes, holds while paused, and never goes back.</summary>
[TestFixture]
public class MapDisplayClockTests
{
    static readonly DateTime T0 = new(2059, 10, 31, 8, 34, 31, DateTimeKind.Utc);

    static TimeState Clock(double secondsFromT0, bool running = true, double tickS = 1, double freqS = 1)
        => new(T0 + TimeSpan.FromSeconds(secondsFromT0), running, false, TimeSpan.FromSeconds(tickS), TimeSpan.FromSeconds(freqS));

    static double S(DateTime t) => (t - T0).TotalSeconds;

    [Test]
    public void DrawnTime_RunsOnBetweenTicks_AtTheSimulationRate()
    {
        var c = new MapDisplayClock();
        Assert.That(S(c.Now(Clock(0), 100)), Is.EqualTo(0));
        // 46 FPS frames between two 1 s ticks: each frame moves the drawn time on by its share, never a whole tick.
        double prev = 0;
        for (int f = 1; f <= 45; f++)
        {
            double t = S(c.Now(Clock(0), 100 + f / 46.0));
            Assert.That(t - prev, Is.EqualTo(1 / 46.0).Within(1e-6), $"frame {f}");
            prev = t;
        }
        // Half speed in real time: 1 game second per 2 real seconds.
        var half = new MapDisplayClock();
        half.Now(Clock(0, freqS: 2), 0);
        Assert.That(S(half.Now(Clock(0, freqS: 2), 1)), Is.EqualTo(0.5).Within(1e-6));
        // Faster: 1 minute per real second.
        var fast = new MapDisplayClock();
        fast.Now(Clock(0, tickS: 60), 0);
        Assert.That(S(fast.Now(Clock(0, tickS: 60), 0.25)), Is.EqualTo(15).Within(1e-6));
    }

    [Test]
    public void DrawnTime_NeverRunsMoreThanOneTickAhead_AndNeverGoesBack()
    {
        var c = new MapDisplayClock();
        c.Now(Clock(0), 0);
        Assert.That(S(c.Now(Clock(0), 5)), Is.EqualTo(1), "a late tick: held one tick ahead");
        // The late tick arrives at 1 s: continuous.
        Assert.That(S(c.Now(Clock(1), 5.0)), Is.EqualTo(1));
        Assert.That(S(c.Now(Clock(1), 5.5)), Is.EqualTo(1.5).Within(1e-6));
        // An early tick: the drawn time moves on to it, not back.
        double before = S(c.Now(Clock(1), 5.7));
        double after = S(c.Now(Clock(2), 5.7));
        Assert.That(after, Is.GreaterThanOrEqualTo(before));
        Assert.That(after, Is.EqualTo(2));
        // A late tick while the drawn time is ahead of it: carries on from where it was.
        var late = new MapDisplayClock();
        late.Now(Clock(0), 0);
        late.Now(Clock(0), 1.0);
        late.Now(Clock(0), 1.3); // held at 1
        Assert.That(S(late.Now(Clock(1), 1.3)), Is.EqualTo(1));
    }

    [Test]
    public void DrawnTime_HoldsWhilePaused_AndCarriesOnWhenStarted()
    {
        var c = new MapDisplayClock();
        c.Now(Clock(0), 0);
        double paused = S(c.Now(Clock(0), 0.4));
        Assert.That(paused, Is.EqualTo(0.4).Within(1e-6));
        Assert.That(S(c.Now(Clock(0, running: false), 0.4)), Is.EqualTo(0.4).Within(1e-6), "pausing does not snap back");
        Assert.That(S(c.Now(Clock(0, running: false), 10)), Is.EqualTo(0.4).Within(1e-6), "held while paused");
        Assert.That(S(c.Now(Clock(0), 10)), Is.EqualTo(0.4).Within(1e-6), "started again: from where it held");
        Assert.That(S(c.Now(Clock(0), 10.3)), Is.EqualTo(0.7).Within(1e-6));
        Assert.That(S(c.Now(Clock(0), 20)), Is.EqualTo(1), "still at most one tick ahead");
        // A step while paused shows the stepped time.
        c.Now(Clock(0, running: false), 21);
        Assert.That(S(c.Now(Clock(1, running: false), 22)), Is.EqualTo(1));
        // Loading a save (time jumps back) while paused shows the loaded time.
        Assert.That(S(c.Now(Clock(-500, running: false), 23)), Is.EqualTo(-500));
    }

    [Test]
    public void ShuttleProgress_AdvancesEveryFrame_BetweenTicks()
    {
        // A measured transfer: 10 kg/s of 36 000 kg, snapshot progress 0.25 at the tick.
        var c = new MapDisplayClock();
        var tick = Clock(0);
        var since = c.Now(tick, 0);
        double? prev = CargoShuttle.ProgressNow(0.25, 0, 10, 36000);
        for (int f = 1; f <= 20; f++)
        {
            double elapsed = (c.Now(tick, f / 46.0) - since).TotalSeconds;
            var p = CargoShuttle.ProgressNow(0.25, elapsed, 10, 36000);
            Assert.That(p, Is.GreaterThan(prev), $"frame {f}");
            prev = p;
        }
        // A top-up with no measured progress goes round by the clock.
        double l0 = CargoShuttle.Looping(S(c.Now(tick, 20 / 46.0)), CargoShuttle.RoundTripS, 3);
        double l1 = CargoShuttle.Looping(S(c.Now(tick, 21 / 46.0)), CargoShuttle.RoundTripS, 3);
        Assert.That(l1, Is.GreaterThan(l0));
    }

    [Test]
    public void SliderRaisedPastOneHour_DoesNotJumpRetroactively()
    {
        var c = new MapDisplayClock();
        // Run 0.5 s at 1 min/s -> drawn is at +30 s.
        c.Now(Clock(0, tickS: 60), 0);
        Assert.That(S(c.Now(Clock(0, tickS: 60), 0.5)), Is.EqualTo(30).Within(1e-6));

        // Dragging the time-step slider up to 2 hours at wallS = 0.5 must NOT retroactively multiply
        // the past 0.5 s by 7200 s/s (which used to jump +3600 s in one frame).
        Assert.That(S(c.Now(Clock(0, tickS: 7200), 0.5)), Is.EqualTo(30).Within(1e-6));
        // Over the next 0.1 s wall time, it advances at the new 7200 s/s rate: +720 s -> 750 s.
        Assert.That(S(c.Now(Clock(0, tickS: 7200), 0.6)), Is.EqualTo(750).Within(1e-6));
    }

    [Test]
    public void SliderLoweredFromOverOneHour_ClampsWithinNewTickWindow_AndNeverSnapsBackOnNextTick()
    {
        var c = new MapDisplayClock();
        // Run at 2 hours/s until drawn is 1.5 hours ahead of T0.
        c.Now(Clock(0, tickS: 7200), 0);
        Assert.That(S(c.Now(Clock(0, tickS: 7200), 0.75)), Is.EqualTo(5400).Within(1e-6));

        // Lower slider back down to 1 hour: drawn clamps to T0 + 3600 s (the new 1-tick ceiling)
        // instead of staying stuck at T0 + 5400 s and snapping backwards when the next 1 h tick arrives.
        Assert.That(S(c.Now(Clock(0, tickS: 3600), 0.75)), Is.EqualTo(3600).Within(1e-6));
        // Next 1 h tick arrives at T0 + 3600 s: continuous, no jump backwards.
        Assert.That(S(c.Now(Clock(3600, tickS: 3600), 1.0)), Is.EqualTo(3600).Within(1e-6));

        // Lowering while paused also clamps the held offset.
        Assert.That(S(c.Now(Clock(3600, tickS: 3600), 1.5)), Is.EqualTo(5400).Within(1e-6));
        Assert.That(S(c.Now(Clock(3600, running: false, tickS: 3600), 1.5)), Is.EqualTo(5400).Within(1e-6));
        Assert.That(S(c.Now(Clock(3600, running: false, tickS: 60), 1.5)), Is.EqualTo(3660).Within(1e-6));
    }

    [Test]
    public void Reset_ClearsCarriedOffset_WhenReloadingSameTimestampPaused()
    {
        var c = new MapDisplayClock();
        c.Now(Clock(0, tickS: 3600), 0);
        Assert.That(S(c.Now(Clock(0, tickS: 3600), 0.5)), Is.EqualTo(1800).Within(1e-6));
        // Pause while drawn is 30 min ahead of pushed T0.
        Assert.That(S(c.Now(Clock(0, running: false, tickS: 3600), 0.5)), Is.EqualTo(1800).Within(1e-6));

        // Simulate saving at T0 and loading that same save (paused, same GameDateTime T0).
        c.Reset();
        Assert.That(S(c.Now(Clock(0, running: false, tickS: 3600), 2.0)), Is.EqualTo(0).Within(1e-6),
            "reloading a save at the same timestamp must not carry over the old interpolation offset");
    }

    // Playtest 1222: zoomed in on a pinned ship at minute or hour steps it flickered off and on. The camera's point and the
    // ship were each read at their own wall time, microseconds apart, which at an hour a second is kilometres of orbit.

    /// <summary>A ship moving 30 km/s (Earth's pace round the Sun) drawn at <paramref name="clock"/>'s time; each read spends
    /// half a millisecond, like the frame's work between the camera's read and the ship's.</summary>
    sealed class MovingShip(MapDisplayClock clock, TimeState time) : IPosition
    {
        public Vector3 AbsolutePosition
        {
            get
            {
                double t = S(clock.Now(time));
                long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2000;
                while (Stopwatch.GetTimestamp() < until) { }
                return new Vector3(30_000 * t, 0, 0);
            }
        }

        public Vector3 RelativePosition => AbsolutePosition;
    }

    [Test]
    public void AFrame_ReadsOneTime_SoAPinnedShipStaysAtTheCameraPoint_AtHourSteps()
    {
        var clock = new MapDisplayClock();
        var time = Clock(0, tickS: 3600);
        clock.Now(time);
        var ship = new MovingShip(clock, time);
        var camera = new Camera(() => new Vector2(1280, 720));
        camera.PinToPositionForTest(7, ship);
        camera.SetZoomLevel((float)Camera.MaxZoomLevel);
        double before = -1;
        for (int frame = 0; frame < 5; frame++)
        {
            clock.BeginFrame();
            var shipAt = camera.ViewCoordinateV2_m(ship.AbsolutePosition);
            var cameraAt = camera.ViewCoordinateV2_m(camera.CameraWorldPosition);
            Assert.That(shipAt.X, Is.EqualTo(cameraAt.X).Within(0.5), $"frame {frame}: the ship is where the camera is pinned");
            Assert.That(shipAt.Y, Is.EqualTo(cameraAt.Y).Within(0.5), $"frame {frame}");
            double drawn = S(clock.Now(time));
            Assert.That(drawn, Is.GreaterThan(before), "the clock still runs from frame to frame");
            before = drawn;
        }
    }

    [Test]
    public void AFrame_ReadsOneTime_AndTheNextFrameMovesOn()
    {
        var clock = new MapDisplayClock();
        var time = Clock(0, tickS: 60);
        clock.Now(time);
        clock.BeginFrame();
        var first = clock.Now(time);
        long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 100;
        while (Stopwatch.GetTimestamp() < until) { }
        Assert.That(clock.Now(time), Is.EqualTo(first), "within a frame every read is the same time");
        clock.BeginFrame();
        Assert.That(clock.Now(time), Is.GreaterThan(first), "10 ms later, at a minute a second, the next frame is 0.6 s on");
    }
}
