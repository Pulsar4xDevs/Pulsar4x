using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Regression tests for orbit/trajectory trail icons staying locked to moving positions between server ticks
/// (when MapDisplayClock advances SnapshotPosition without triggering OnPhysicsUpdate) and for predicted
/// trajectory legs aligning with the displayed ship position at the interpolated clock time.
/// </summary>
[TestFixture]
public class OrbitIconSyncTests
{
    sealed class MutablePosition : IPosition
    {
        public Vector3 AbsolutePosition { get; set; }
        public Vector3 RelativePosition { get; set; }
    }

    static List<List<UserOrbitSettings>> DefaultOrbitSettings()
    {
        var mtx = new List<List<UserOrbitSettings>>();
        foreach (UserOrbitSettings.OrbitBodyType _ in Enum.GetValues(typeof(UserOrbitSettings.OrbitBodyType)))
        {
            var row = new List<UserOrbitSettings>();
            foreach (UserOrbitSettings.OrbitTrajectoryType __ in Enum.GetValues(typeof(UserOrbitSettings.OrbitTrajectoryType)))
                row.Add(new UserOrbitSettings());
            mtx.Add(row);
        }
        return mtx;
    }

    static OrbitView CircularEarthOrbit(DateTime epoch, double radiusM = 7_000_000)
    {
        double mu = 3.986004418e14;
        double n = Math.Sqrt(mu / (radiusM * radiusM * radiusM));
        double period = 2 * Math.PI / n;
        return new OrbitView(
            SemiMajorAxisKm: radiusM / 1000.0,
            Eccentricity: 0,
            OrbitalPeriodSeconds: period,
            ParentId: 1)
        {
            SemiMajorAxisM = radiusM,
            InclinationRad = 0,
            LongitudeOfAscendingNodeRad = 0,
            ArgumentOfPeriapsisRad = 0,
            MeanAnomalyAtEpochRad = 0,
            Epoch = epoch,
            StandardGravParameter = mu,
            MeanMotionRadPerSec = n,
            SoiRadiusM = 1,
            ParentSoiRadiusM = 9.24e8,
        };
    }

    [Test]
    public void OrbitEllipseIcon_OnFrameUpdate_TracksMovingPositionBetweenPhysicsTicks()
    {
        var t0 = new DateTime(2050, 10, 30, 8, 39, 4, DateTimeKind.Utc);
        var orbit = CircularEarthOrbit(t0);
        var ke = orbit.ToKeplerElements();

        var parentPos = new MutablePosition { AbsolutePosition = new Vector3(1.5e11, 0, 0), RelativePosition = Vector3.Zero };
        var r0 = OrbitalMath.GetPosition(ke, t0);
        var shipPos = new MutablePosition { RelativePosition = r0, AbsolutePosition = parentPos.AbsolutePosition + r0 };

        var icon = new OrbitEllipseIcon(orbit, shipPos, parentPos, UserOrbitSettings.OrbitBodyType.Ship, DefaultOrbitSettings());
        var camera = new Camera(() => new Vector2(1280, 720));
        var matrix = camera.GetZoomMatrix();

        icon.OnFrameUpdate(matrix, camera);
        int idx0 = icon.SyncedBodyIndex;
        Assert.That(icon.SyncedBodyAbsolutePos_m.X, Is.EqualTo(shipPos.AbsolutePosition.X).Within(1e-3));
        Assert.That(icon.SyncedBodyAbsolutePos_m.Y, Is.EqualTo(shipPos.AbsolutePosition.Y).Within(1e-3));

        // Advance ship and parent by 30 minutes via MapDisplayClock WITHOUT calling OnPhysicsUpdate().
        var t1 = t0.AddMinutes(30);
        parentPos.AbsolutePosition = new Vector3(1.5e11 + 5.4e7, 1.0e7, 0);
        var r1 = OrbitalMath.GetPosition(ke, t1);
        shipPos.RelativePosition = r1;
        shipPos.AbsolutePosition = parentPos.AbsolutePosition + r1;

        icon.OnFrameUpdate(matrix, camera);

        Assert.That(icon.SyncedBodyAbsolutePos_m.X, Is.EqualTo(shipPos.AbsolutePosition.X).Within(1e-3),
            "trail start must follow ship position on frame update, not stay frozen at the last server tick");
        Assert.That(icon.SyncedBodyAbsolutePos_m.Y, Is.EqualTo(shipPos.AbsolutePosition.Y).Within(1e-3));
        Assert.That(icon.SyncedBodyIndex, Is.Not.EqualTo(idx0),
            "nearest orbit point index must advance with the ship so no zigzag kink forms");
    }

    [Test]
    public void NewtonMoveIcon_OnFrameUpdate_UpdatesTrueAnomalyIndexBetweenPhysicsTicks()
    {
        var t0 = new DateTime(2050, 10, 30, 8, 39, 4, DateTimeKind.Utc);
        var orbit = CircularEarthOrbit(t0);
        var ke = orbit.ToKeplerElements();
        var s0 = OrbitalMath.GetStateVectors(ke, t0);

        var parentPos = new MutablePosition { AbsolutePosition = new Vector3(1.5e11, 0, 0), RelativePosition = Vector3.Zero };
        var shipPos = new MutablePosition { RelativePosition = s0.position, AbsolutePosition = parentPos.AbsolutePosition + s0.position };

        var view = new NewtonMoveView(
            SoiParentId: 1,
            SoiRadiusM: 9.24e8,
            CurrentVectorMps: new Vec3(s0.velocity.X, s0.velocity.Y, 0),
            ManeuverDeltaVMps: new Vec3(0, 0, 0),
            ThrustNewtons: 0,
            Trajectory: orbit);

        var icon = new NewtonMoveIcon(view, shipPos, parentPos, UserOrbitSettings.OrbitBodyType.Ship, DefaultOrbitSettings());
        var camera = new Camera(() => new Vector2(1280, 720));
        var matrix = camera.GetZoomMatrix();

        icon.OnFrameUpdate(matrix, camera);
        int idx0 = icon.SyncedTaIndex;

        // Move ship 30 minutes along the trajectory without calling OnPhysicsUpdate().
        var t1 = t0.AddMinutes(30);
        var r1 = OrbitalMath.GetPosition(ke, t1);
        parentPos.AbsolutePosition = new Vector3(1.5e11 + 5.4e7, 0, 0);
        shipPos.RelativePosition = r1;
        shipPos.AbsolutePosition = parentPos.AbsolutePosition + r1;

        icon.OnFrameUpdate(matrix, camera);
        Assert.That(icon.SyncedTaIndex, Is.Not.EqualTo(idx0),
            "NewtonMoveIcon must refresh _taIndex on frame update so the trail stays locked to the ship");
    }

    [Test]
    public void PredictedTrajectoryGeometry_AtMapDisplayClockTime_StartsAtDisplayedShipPosition()
    {
        var t0 = new DateTime(2050, 10, 30, 8, 39, 4, DateTimeKind.Utc);
        var orbit = CircularEarthOrbit(t0, radiusM: 1.5e8);
        var ke = orbit.ToKeplerElements();

        // Simulate MapDisplayClock running 45 minutes ahead of GameDateTime (e.g. during a 1 h tick).
        var clock = new MapDisplayClock();
        var state = new TimeState(t0, IsRunning: true, IsStopping: false, TimeSpan.FromHours(1), TimeSpan.FromSeconds(1));
        clock.Now(state, 0);
        var drawnNow = clock.Now(state, 0.75);
        Assert.That((drawnNow - t0).TotalMinutes, Is.EqualTo(45).Within(1e-6));

        var leg = new PredictedLegView(orbit, t0, t0.AddHours(6), AnchorId: 1, AnchorOffsetM: new Vec3(0, 0, 0));
        var earthAtDrawn = new Vector3(1.5e11 + 8.1e7, 0, 0);
        var shipAtDrawn = earthAtDrawn + OrbitalMath.GetPosition(ke, drawnNow);

        var pts = PredictedTrajectoryGeometry.LegWorldPoints(leg, earthAtDrawn, drawnNow);
        Assert.That(pts.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That((pts[0] - shipAtDrawn).Length(), Is.LessThan(1.0),
            "first point of predicted leg at MapDisplayClock time must match the ship's displayed position");
    }
}
