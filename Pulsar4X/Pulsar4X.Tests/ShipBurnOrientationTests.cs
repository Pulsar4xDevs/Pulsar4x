using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Burn orientation 1220: the map points a ship's nose along its burn's Δv (engines and plume aft) for Newtonian burns and simple
/// orbit-to-orbit burns (SOI transfer, circularise, match orbit), and holds it fixed while the ship coasts; the drawn nose turns there smoothly
/// (ShipAttitude) and the RCS jets puff on the right sides for the turn (RcsPuffs).
/// </summary>
[TestFixture]
public class ShipBurnOrientationTests
{
    static readonly DateTime Now = new(2100, 1, 1);

    static EntitySnapshot Snapshot(params IComponentView[] views) => new() { Id = 1, Views = views };

    static OrbitView NoOrbit => new(0, 0, 0, null);

    [Test]
    public void NewtonBurn_Retrograde_NoseAlongTheBurnNotTheVelocity()
    {
        var move = new NewtonMoveView(1, 1e9, new Vec3(0, 7000, 0), new Vec3(0, -300, 0), 1e5, NoOrbit) { Burning = true, BurnStartsAt = Now };
        Assert.That(MapHeading.Of(Snapshot(move), Now)!.Value, Is.EqualTo(-Math.PI / 2).Within(1e-12), "retrograde burn: nose aft of the velocity");

        var radial = move with { ManeuverDeltaVMps = new Vec3(500, 0, 0) };
        Assert.That(MapHeading.Of(Snapshot(radial), Now)!.Value, Is.EqualTo(0).Within(1e-12), "radial-out burn");

        var coasting = move with { ManeuverDeltaVMps = new Vec3(0, 0, 0), Burning = false };
        Assert.That(MapHeading.Of(Snapshot(coasting), Now)!.Value, Is.EqualTo(Math.PI / 2).Within(1e-12), "coasting: along the velocity");
    }

    [Test]
    public void NewtonBurn_TurnsToTheBurnOnlyWithinTheLead()
    {
        var later = new NewtonMoveView(1, 1e9, new Vec3(0, 7000, 0), new Vec3(0, -300, 0), 1e5, NoOrbit)
        {
            BurnStartsAt = Now + TimeSpan.FromSeconds(MapHeading.BurnLeadSeconds + 5),
        };
        Assert.That(MapHeading.Of(Snapshot(later), Now)!.Value, Is.EqualTo(Math.PI / 2).Within(1e-12), "burn far off: still along the velocity");
        var soon = later with { BurnStartsAt = Now + TimeSpan.FromSeconds(MapHeading.BurnLeadSeconds - 1) };
        Assert.That(MapHeading.Of(Snapshot(soon), Now)!.Value, Is.EqualTo(-Math.PI / 2).Within(1e-12), "burn within the lead: turned to it");
        var unknown = later with { BurnStartsAt = default };
        Assert.That(MapHeading.Of(Snapshot(unknown), Now)!.Value, Is.EqualTo(-Math.PI / 2).Within(1e-12), "no start time (a missile's): burning");
    }

    [Test]
    public void SimpleBurn_ViewHeading_FollowsTheBurnAndFallsBackWhenDone()
    {
        var simple = new NewtonSimpleMoveView(1, 1e9, NoOrbit) { BurnDeltaVMps = new Vec3(-100, 0, 0), BurnStartsAt = Now };
        Assert.That(MapHeading.Of(Snapshot(simple), Now)!.Value, Is.EqualTo(Math.PI).Within(1e-12));
        var done = simple with { BurnDeltaVMps = default };
        Assert.That(MapHeading.Of(Snapshot(done), Now), Is.Null, "no burn and no trajectory to read a velocity from");
    }

    [Test]
    public void SimpleBurn_Capture_ThrustsRetrograde_AndTurnsWithTheShip()
    {
        var kit = OrdnanceTestKit.Quickstart();
        if (!kit.Planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double sgp = GeneralMath.StandardGravitationalParameter(massVolumeDB.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var at = kit.Game.TimePulse.GameGlobalDateTime;
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v * 1.2, 0), at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v, 0), at);
        var db = new NewtonSimpleMoveDB(kit.Planet, start, target, at);

        var dv = GameProjector.NewtonSimpleBurnNow(db, at);
        Assert.That(Math.Atan2(dv.Y, dv.X), Is.EqualTo(-Math.PI / 2).Within(1e-6), "capture burn: retrograde, against the +Y velocity");
        Assert.That(dv.Length(), Is.EqualTo(0.2 * v).Within(1e-6 * v));

        // A while on, the ship has swung round the planet on its (start) trajectory; the burn stays retrograde to it.
        var later = at + TimeSpan.FromSeconds(2000);
        var pos = OrbitalMath.GetStateVectors(start, later).position;
        var vel = OrbitalMath.GetStateVectors(start, later).velocity;
        Assume.That(Math.Atan2(pos.Y, pos.X), Is.GreaterThan(0.05), "the ship has moved round");
        var turned = GameProjector.NewtonSimpleBurnNow(db, later);
        double radial = (turned.X * pos.X + turned.Y * pos.Y) / Math.Sqrt(pos.X * pos.X + pos.Y * pos.Y);
        double along = (-turned.X * pos.Y + turned.Y * pos.X) / Math.Sqrt(pos.X * pos.X + pos.Y * pos.Y);
        Assert.That(radial, Is.EqualTo(0).Within(1e-6 * v), "no radial part, as at the node");
        Assert.That(along, Is.EqualTo(-0.2 * v).Within(1e-6 * v), "still against the along-track direction");
        Assert.That(vel.X * turned.X + vel.Y * turned.Y, Is.LessThan(0), "against the velocity");

        db.IsComplete = true;
        Assert.That(GameProjector.NewtonSimpleBurnNow(db, later).Length(), Is.EqualTo(0), "finished: no burn heading");
    }

    /// <summary>
    /// ADA-348. An arrival at Luna runs clockwise. OrbitalMath's state velocity was mirrored on a clockwise orbit, so the
    /// capture's burn pointed off to the side of retrograde, and the blend between the two orbits mid-burn ran the ship the
    /// other way. Fixed in OrbitalMath (e59db4b); the flat state is checked here too, as the planners still read it.
    /// </summary>
    [Test]
    public void SimpleBurn_Capture_OnAClockwiseOrbit_ThrustsAgainstTheVelocity_AndKeepsItsSense()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Clockwise Capture");
        if (!kit.Planet.TryGetDataBlob<MassVolumeDB>(out var planetMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double sgp = GeneralMath.StandardGravitationalParameter(planetMassVolumeDB.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var at = ship.StarSysDateTime;
        // At (0.6, 0.8) r, moving clockwise and a little inward.
        var pos = new Vector3(0.6 * r, 0.8 * r, 0);
        var vel = new Vector3(0.8 * v * 1.2 - 0.6 * 300, -0.6 * v * 1.2 - 0.8 * 300, 0);
        var circular = new Vector3(0.8 * v, -0.6 * v, 0);
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, vel, at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, circular, at);
        var db = new NewtonSimpleMoveDB(kit.Planet, start, target, at);

        var dv = GameProjector.NewtonSimpleBurnNow(db, at);
        var want = circular - vel;
        Assert.That(dv.X, Is.EqualTo(want.X).Within(1e-6 * v), "the real Δv, not its mirror");
        Assert.That(dv.Y, Is.EqualTo(want.Y).Within(1e-6 * v));
        Assert.That(dv.X * vel.X + dv.Y * vel.Y, Is.LessThan(0), "against the velocity");

        ship.SetDataBlob(db);
        NewtonSimpleProcessor.ProcessEntity(ship, at + TimeSpan.FromSeconds(5));
        Assume.That(db.IsComplete || db.IsFailed, Is.False, "precondition: still burning");
        var mid = OrbitalMath.GetStateVectors3D(db.CurrentTrajectory, at + TimeSpan.FromSeconds(5));
        Assert.That(mid.position.X * mid.velocity.Y - mid.position.Y * mid.velocity.X, Is.LessThan(0), "mid-burn the ship still goes clockwise");

        var flat = OrbitalMath.GetStateVectors(start, at).velocity;
        Assert.That(flat.X, Is.EqualTo(vel.X).Within(1e-6 * v), "flat state velocity on a clockwise orbit: not mirrored");
        Assert.That(flat.Y, Is.EqualTo(vel.Y).Within(1e-6 * v));
    }

    /// <summary>
    /// A plane change: the fuel charge is the 3D Δv. The flat state velocity dropped the out-of-plane part, so a tilt of the
    /// orbit was charged only for its in-plane shrink.
    /// </summary>
    [Test]
    public void SimpleBurn_PlaneChange_IsChargedForTheOutOfPlaneDeltaV()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Plane Change");
        if (!kit.Planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double sgp = GeneralMath.StandardGravitationalParameter(massVolumeDB.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var at = ship.StarSysDateTime;
        var pos = new Vector3(r, 0, 0);
        double tilt = 0.05;
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, new Vector3(0, v, 0), at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, new Vector3(0, v * Math.Cos(tilt), v * Math.Sin(tilt)), at);
        var db = new NewtonSimpleMoveDB(kit.Planet, start, target, at);
        ship.SetDataBlob(db);

        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double mass = shipMassVolumeDB.MassTotal;
        NewtonSimpleProcessor.ProcessEntity(ship, at + TimeSpan.FromSeconds(1));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;
        double dv = 2 * v * Math.Sin(tilt / 2);
        Assert.That(db.FuelTotal, Is.EqualTo(OrbitMath.TsiolkovskyFuelUse(mass, ve, dv)).Within(1e-3 * db.FuelTotal),
            "fuel for the whole 3D Δv of the tilt");
    }

    [Test]
    public void SimpleBurn_IsProjected_AndTheMapNosePointsRetrograde()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Capture Test");
        if (!kit.Planet.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double sgp = GeneralMath.StandardGravitationalParameter(massVolumeDB.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var at = ship.StarSysDateTime;
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v * 1.2, 0), at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v, 0), at);
        ship.SetDataBlob(new NewtonSimpleMoveDB(kit.Planet, start, target, at));

        var snapshot = new GameProjector(kit.Game).ProjectEntity(ship, kit.Faction.Id);
        var view = snapshot.GetView<NewtonSimpleMoveView>();
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.BurnStartsAt, Is.EqualTo(at));
        Assert.That(Math.Atan2(view.BurnDeltaVMps.Y, view.BurnDeltaVMps.X), Is.EqualTo(-Math.PI / 2).Within(1e-6));
        Assert.That(MapHeading.Of(snapshot, at)!.Value, Is.EqualTo(-Math.PI / 2).Within(1e-6), "the nose points along the retro burn");
    }

    [Test]
    public void AngleDiff_IsTheShortWayRound()
    {
        Assert.That(ShipAttitude.AngleDiff(0, 1), Is.EqualTo(1).Within(1e-12));
        Assert.That(ShipAttitude.AngleDiff(3.0, -3.0), Is.EqualTo(2 * Math.PI - 6).Within(1e-12), "across +π: anticlockwise");
        Assert.That(ShipAttitude.AngleDiff(-3.0, 3.0), Is.EqualTo(6 - 2 * Math.PI).Within(1e-12), "across -π: clockwise");
        Assert.That(ShipAttitude.AngleDiff(0, 7 * Math.PI), Is.EqualTo(Math.PI).Within(1e-9), "half a turn reads +π");
        Assert.That(ShipAttitude.Wrap(5 * Math.PI / 2), Is.EqualTo(Math.PI / 2).Within(1e-12));
    }

    [Test]
    public void Attitude_SnapsFirst_ThenTurnsAtTheLimitedRate_AndStopsOnTheTarget()
    {
        var a = new ShipAttitude();
        Assert.That(a.Update(1.0, 10), Is.EqualTo(1.0).Within(1e-12), "first sight: snap");
        double t = 10;
        double last = 1.0;
        double peak = 0;
        for (int i = 0; i < 60; i++)
        {
            t += 1.0 / 60;
            double h = a.Update(1.0 + Math.PI * 0.9, t)!.Value;
            peak = Math.Max(peak, Math.Abs(ShipAttitude.AngleDiff(last, h)) * 60);
            last = h;
        }
        Assert.That(ShipAttitude.AngleDiff(1.0, last), Is.GreaterThan(0).And.LessThan(Math.PI * 0.9), "a second in: on the way, not there");
        Assert.That(peak, Is.LessThanOrEqualTo(ShipAttitude.MaxRateRadS + 1e-9), "never faster than the limit");
        Assert.That(a.Puff, Is.GreaterThan(0), "the jets fired to start the turn");
        for (int i = 0; i < 4 * 60; i++)
        {
            t += 1.0 / 60;
            last = a.Update(1.0 + Math.PI * 0.9, t)!.Value;
        }
        Assert.That(ShipAttitude.AngleDiff(last, 1.0 + Math.PI * 0.9), Is.EqualTo(0).Within(1e-9), "five seconds: there, stopped");
        Assert.That(a.RateRadS, Is.EqualTo(0));
    }

    /// <summary>ADA-348. A target that keeps turning (the velocity round an orbit, a burn held along the track) used to leave the
    /// nose a steady angle behind; it now ends on it, turning with it.</summary>
    [Test]
    public void Attitude_FollowsATurningTarget_OnIt_NotBehind()
    {
        const double turn = 0.6;
        var a = new ShipAttitude();
        a.Update(0, 0);
        double t = 0, h = 0;
        for (int i = 0; i < 6 * 60; i++)
        {
            t += 1.0 / 60;
            h = a.Update(turn * t, t)!.Value;
        }
        Assert.That(ShipAttitude.AngleDiff(h, turn * t), Is.EqualTo(0).Within(1e-6), "on the target");
        Assert.That(a.RateRadS, Is.EqualTo(turn).Within(1e-6), "turning with it");

        // A jump (a burn lights) is turned to from rest, not matched as a rate.
        h = a.Update(turn * t + 2.0, t + 1.0 / 60)!.Value;
        Assert.That(a.RateRadS, Is.LessThanOrEqualTo(turn + ShipAttitude.MaxAccelRadS2 / 60 + 1e-9));
    }

    [Test]
    public void CommandedHeading_IsTheBurnOrTheWarp_AndNoneWhileCoasting()
    {
        var burning = new NewtonMoveView(1, 1e9, new Vec3(0, 7000, 0), new Vec3(0, -300, 0), 1e5, NoOrbit) { Burning = true, BurnStartsAt = Now };
        Assert.That(MapHeading.CommandedOf(Snapshot(burning), Now)!.Value, Is.EqualTo(-Math.PI / 2).Within(1e-12));
        Assert.That(MapHeading.CommandedOf(Snapshot(burning with { BurnStartsAt = Now + TimeSpan.FromSeconds(MapHeading.BurnLeadSeconds + 5) }), Now), Is.Null, "the burn is far off");
        Assert.That(MapHeading.CommandedOf(Snapshot(burning with { ManeuverDeltaVMps = default, Burning = false }), Now), Is.Null, "coasting on after it");
        var warp = new WarpMovingView(1e6) { EntryPointAbsolute = new Vec3(1e9, 1e9, 0), ExitPointAbsolute = new Vec3(0, 1e9, 0) };
        Assert.That(MapHeading.CommandedOf(Snapshot(warp), Now)!.Value, Is.EqualTo(Math.PI).Within(1e-12), "along the warp");
        Assert.That(MapHeading.CommandedOf(Snapshot(), Now), Is.Null);
    }

    /// <summary>Ship visuals 1224: a ship in orbit swings round its planet with its nose fixed among the stars and its jets off.</summary>
    [Test]
    public void InOrbit_TheNoseStaysFixed_AndTheJetsQuiet()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Coaster");
        var snapshot = new GameProjector(kit.Game).ProjectEntity(ship, kit.Faction.Id);
        var at = ship.StarSysDateTime;
        double first = MapHeading.Of(snapshot, at)!.Value;
        var a = new ShipAttitude();
        a.Update(first, 0);
        double swung = 0;
        for (int i = 1; i <= 600; i++)
        {
            var now = at + TimeSpan.FromSeconds(10 * i);
            swung = Math.Max(swung, Math.Abs(ShipAttitude.AngleDiff(first, MapHeading.Of(snapshot, now)!.Value)));
            Assert.That(a.Update(MapHeading.CommandedOf(snapshot, now), i / 60.0), Is.EqualTo(first).Within(1e-12));
            Assert.That((a.Puff, a.RateRadS), Is.EqualTo((0.0, 0.0)));
        }
        Assert.That(swung, Is.GreaterThan(0.5), "prograde did turn meanwhile");
    }

    [Test]
    public void Attitude_WhenTheBurnEnds_FinishesItsTurn_ThenHolds()
    {
        var a = new ShipAttitude();
        a.Update(0, 0);
        double t = 0;
        for (int i = 0; i < 10; i++)
            a.Update(2.0, t += 1.0 / 60);
        for (int i = 0; i < 4 * 60; i++)
            a.Update(null, t += 1.0 / 60);
        Assert.That(a.Heading!.Value, Is.EqualTo(2.0).Within(1e-9), "a burn shorter than the turn: still ends along it");
        Assert.That(a.RateRadS, Is.EqualTo(0));
        Assert.That(a.Puff, Is.LessThan(0.01));
        Assert.That(a.Update(null, t + 100), Is.EqualTo(2.0).Within(1e-9), "off the map for a while: the same heading");
    }

    [Test]
    public void Attitude_ReleasedWhileFollowingATurningBurn_StopsWithoutSwingingBack()
    {
        var a = new ShipAttitude();
        a.Update(0, 0);
        double t = 0;
        for (int i = 0; i < 4 * 60; i++)
        {
            t += 1.0 / 60;
            a.Update(0.6 * t, t);
        }
        double last = a.Heading!.Value;
        for (int i = 0; i < 2 * 60; i++)
        {
            double h = a.Update(null, t += 1.0 / 60)!.Value;
            Assert.That(ShipAttitude.AngleDiff(last, h), Is.GreaterThan(-0.002), "never back the other way");
            last = h;
        }
        Assert.That(a.RateRadS, Is.EqualTo(0));
    }

    [Test]
    public void Attitude_TurnsAcrossPi_TheShortWay()
    {
        var a = new ShipAttitude();
        a.Update(3.0, 0);
        double t = 0;
        double h = 3.0;
        for (int i = 0; i < 6; i++)
        {
            t += 1.0 / 60;
            h = a.Update(-3.0, t)!.Value;
        }
        Assert.That(a.RateRadS, Is.GreaterThan(0), "3 → -3 is anticlockwise through π");
        Assert.That(a.TorqueSign, Is.EqualTo(1));
        for (int i = 0; i < 3 * 60; i++)
        {
            t += 1.0 / 60;
            h = a.Update(-3.0, t)!.Value;
        }
        Assert.That(h, Is.EqualTo(-3.0).Within(1e-9));
    }

    [Test]
    public void Attitude_SnapsAfterAGap_AndHoldsWithoutATarget()
    {
        var a = new ShipAttitude();
        a.Update(0, 0);
        Assert.That(a.Update(null, 0.1), Is.EqualTo(0), "no target: hold");
        Assert.That(a.Update(2.5, 0.1 + ShipAttitude.StaleSeconds + 0.5), Is.EqualTo(2.5).Within(1e-12), "not drawn for a while: snap");
        Assert.That(a.Puff, Is.EqualTo(0));
    }

    [Test]
    public void Attitude_DeceleratesWithTheOppositeJets()
    {
        var a = new ShipAttitude();
        a.Update(0, 0);
        double t = 0;
        bool sawBrake = false;
        for (int i = 0; i < 4 * 60; i++)
        {
            t += 1.0 / 60;
            a.Update(-2.0, t);
            if (a.RateRadS < -0.1 && a.TorqueSign == 1)
                sawBrake = true;
        }
        Assert.That(sawBrake, Is.True, "turning clockwise, the jets push anticlockwise to stop it");
    }

    // A plain 100 m x 20 m box hull, nose +X.
    static readonly double[] Box = { 50, 10, -50, 10, -50, -10, 50, -10 };

    [Test]
    public void RcsPuffs_Anticlockwise_NoseStarboardBlowsStarboard_TailPortBlowsPort()
    {
        var puffs = RcsPuffs.For(Box, 1);
        Assert.That(puffs, Has.Length.EqualTo(2));
        var nose = puffs[0];
        var tail = puffs[1];
        Assert.That(nose.X, Is.EqualTo(50 - 100 * RcsPuffs.InsetFraction).Within(1e-9));
        Assert.That(nose.Y, Is.EqualTo(-10).Within(1e-9), "on the starboard side of the nose");
        Assert.That((nose.DirX, nose.DirY), Is.EqualTo((0.0, -1.0)), "blowing starboard pushes the nose to port: anticlockwise");
        Assert.That(tail.X, Is.EqualTo(-50 + 100 * RcsPuffs.InsetFraction).Within(1e-9));
        Assert.That(tail.Y, Is.EqualTo(10).Within(1e-9), "on the port side of the tail");
        Assert.That((tail.DirX, tail.DirY), Is.EqualTo((0.0, 1.0)), "blowing port pushes the tail to starboard");

        // Each jet's reaction (against its exhaust) about the centre has the sign of the turn: z = x*Fy - y*Fx.
        foreach (var p in puffs)
            Assert.That(p.X * -p.DirY - p.Y * -p.DirX, Is.GreaterThan(0));
    }

    [Test]
    public void RcsPuffs_Clockwise_IsTheMirror_AndZeroGivesNone()
    {
        var puffs = RcsPuffs.For(Box, -1);
        Assert.That(puffs[0].Y, Is.EqualTo(10).Within(1e-9));
        Assert.That((puffs[0].DirX, puffs[0].DirY), Is.EqualTo((0.0, 1.0)));
        Assert.That(puffs[1].Y, Is.EqualTo(-10).Within(1e-9));
        Assert.That((puffs[1].DirX, puffs[1].DirY), Is.EqualTo((0.0, -1.0)));
        foreach (var p in puffs)
            Assert.That(p.X * -p.DirY - p.Y * -p.DirX, Is.LessThan(0));
        Assert.That(RcsPuffs.For(Box, 0), Is.Empty);
    }

    [Test]
    public void RcsPuffs_SitOnATaperedHull()
    {
        // A dart: wide at the tail, a point at the nose.
        double[] dart = { 50, 0, -50, 10, -50, -10 };
        var puffs = RcsPuffs.For(dart, 1);
        Assert.That(puffs[0].Y, Is.EqualTo(-(50 - 38) / 100.0 * 10).Within(1e-9), "on the narrowing hull near the nose");
        Assert.That(puffs[1].Y, Is.EqualTo((50 + 38) / 100.0 * 10).Within(1e-9));
    }
}
