using System;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Tests.Weapons;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// Overlap audit M4: stored ship heading in <see cref="ShipInfoDB"/>, shared facing helper for damage, map and missiles,
/// cached <see cref="BodyOrientation.PoleAzimuth"/>, and tilted ground velocity in the siteless colony fallback.
/// </summary>
[TestFixture]
public class ShipHeadingAuditM4Tests
{
    static void FuelShip(OrdnanceTestKit kit, Entity ship, double kg = 10_000)
    {
        var thrust = ship.GetDataBlob<NewtonThrustAbilityDB>();
        var fuel = kit.Info.Data.CargoGoods.GetAny(thrust.FuelType)!;
        CargoTransferProcessor.AddRemoveCargoMass(ship, fuel, kg);
    }
    [Test]
    public void StoredHeading_HoldsWhileCoasting_SurvivesSaveLoad_AndCopiesOnClone()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Heading Holder");
        FuelShip(kit, ship);
        var at = ship.StarSysDateTime;

        // Before any burn: no stored heading yet, falls back to prograde.
        var shipInfo = ship.GetDataBlob<ShipInfoDB>();
        Assert.That(shipInfo.HeadingRadians, Is.Null);
        Assert.That(ShipFacing.GetFacing(ship, at).Source, Is.EqualTo(ShipFacing.FacingSource.Prograde));

        // Run a simple orbit-to-orbit burn (retrograde at +X, velocity +Y -> burn along -Y, heading -pi/2).
        var planetMv = kit.Planet.GetDataBlob<MassVolumeDB>();
        double sgp = GeneralMath.StandardGravitationalParameter(planetMv.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v * 1.001, 0), at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v, 0), at);
        var db = new NewtonSimpleMoveDB(kit.Planet, start, target, at);
        ship.SetDataBlob(db);

        NewtonSimpleProcessor.ProcessEntity(ship, at + TimeSpan.FromSeconds(5));
        Assert.That(shipInfo.HeadingRadians, Is.Not.Null, $"burn stores heading on ShipInfoDB (complete={db.IsComplete}, failed={db.IsFailed}, burned={db.FuelBurned}, total={db.FuelTotal})");
        double burnHeading = shipInfo.HeadingRadians!.Value;
        Assert.That(Math.Abs(ShipAttitude.AngleDiff(burnHeading, -Math.PI / 2)), Is.LessThan(0.05), "retrograde burn points ~-pi/2");

        // Clone copies the stored heading.
        var cloned = (ShipInfoDB)shipInfo.Clone();
        Assert.That(cloned.HeadingRadians, Is.EqualTo(burnHeading));

        // Put the ship back on a coasting orbit and advance time so prograde swings well away from the burn heading.
        var coastOrbit = OrbitDB.FromKeplerElements(kit.Planet, ship.GetDataBlob<MassVolumeDB>().MassTotal, target, at + TimeSpan.FromSeconds(5));
        ship.SetDataBlob(coastOrbit);
        if (ship.HasDataBlob<NewtonSimpleMoveDB>()) ship.RemoveDataBlob<NewtonSimpleMoveDB>();

        var later = at + TimeSpan.FromMinutes(30);
        var progradeVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(coastOrbit, later);
        double progradeHeading = Math.Atan2(progradeVel.Y, progradeVel.X);
        Assume.That(Math.Abs(ShipAttitude.AngleDiff(burnHeading, progradeHeading)), Is.GreaterThan(0.3), "prograde moved away");

        var coastFacing = ShipFacing.GetFacing(ship, later);
        Assert.That(coastFacing.Source, Is.EqualTo(ShipFacing.FacingSource.Stored));
        Assert.That(ShipAttitude.AngleDiff(coastFacing.HeadingRadians, burnHeading), Is.EqualTo(0).Within(1e-9),
            "coasting keeps the stored burn heading instead of snapping to prograde");

        // Save and reload: stored heading survives.
        string saved = Game.Save(kit.Game);
        var loaded = Game.Load(saved);
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(ship.Id, out var reloadedShip), Is.True);
        var reloadedInfo = reloadedShip.GetDataBlob<ShipInfoDB>();
        Assert.That(reloadedInfo.HeadingRadians, Is.EqualTo(burnHeading).Within(1e-12));
        var reloadedFacing = ShipFacing.GetFacing(reloadedShip, later);
        Assert.That(reloadedFacing.Source, Is.EqualTo(ShipFacing.FacingSource.Stored));
        Assert.That(ShipAttitude.AngleDiff(reloadedFacing.HeadingRadians, burnHeading), Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void DamageFacing_MatchesMapHeading_AcrossBurnSimpleBurnWarpAndCoast()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, "Shared Heading");
        FuelShip(kit, ship);
        var at = ship.StarSysDateTime;
        var projector = new GameProjector(kit.Game);

        // 1. Simple manoeuvre burn.
        var planetMv = kit.Planet.GetDataBlob<MassVolumeDB>();
        double sgp = GeneralMath.StandardGravitationalParameter(planetMv.MassTotal);
        double r = 2e7, v = Math.Sqrt(sgp / r);
        var start = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v * 1.001, 0), at);
        var target = OrbitMath.KeplerFromPositionAndVelocity(sgp, new Vector3(r, 0, 0), new Vector3(0, v, 0), at);
        ship.SetDataBlob(new NewtonSimpleMoveDB(kit.Planet, start, target, at));

        var simpleSnap = projector.ProjectEntity(ship, kit.Faction.Id);
        var simpleDamage = ShipFacing.GetFacing(ship, at);
        double? simpleMap = MapHeading.Of(simpleSnap, at);
        Assert.That(simpleMap, Is.Not.Null);
        Assert.That(simpleDamage.Source, Is.EqualTo(ShipFacing.FacingSource.Burn));
        Assert.That(ShipAttitude.AngleDiff(simpleDamage.HeadingRadians, simpleMap!.Value), Is.EqualTo(0).Within(1e-6),
            "simple burn: damage and map agree");

        // Tick the simple burn once so the heading is stored, then put the ship on a coasting orbit.
        NewtonSimpleProcessor.ProcessEntity(ship, at + TimeSpan.FromSeconds(5));
        ship.SetDataBlob(OrbitDB.FromKeplerElements(kit.Planet, ship.GetDataBlob<MassVolumeDB>().MassTotal, target, at + TimeSpan.FromSeconds(5)));
        if (ship.HasDataBlob<NewtonSimpleMoveDB>()) ship.RemoveDataBlob<NewtonSimpleMoveDB>();

        var coastTime = at + TimeSpan.FromMinutes(20);
        var coastSnap = projector.ProjectEntity(ship, kit.Faction.Id);
        var coastDamage = ShipFacing.GetFacing(ship, coastTime);
        double? coastMap = MapHeading.Of(coastSnap, coastTime);
        Assert.That(coastMap, Is.Not.Null);
        Assert.That(coastDamage.Source, Is.EqualTo(ShipFacing.FacingSource.Stored));
        Assert.That(ShipAttitude.AngleDiff(coastDamage.HeadingRadians, coastMap!.Value), Is.EqualTo(0).Within(1e-6),
            "coasting: damage and map agree on stored heading");

        // 2. Active warp: Exit - Entry in the -X / -Y quadrant (where Vector3.AngleBetween used to give the wrong angle).
        var warp = new WarpMovingDB
        {
            EntryPointAbsolute = new Vector3(2e10, 3e10, 0),
            ExitPointAbsolute = new Vector3(1e10, 1e10, 0),
            Heading_Radians = (float)Math.Atan2(-2e10, -1e10),
        };
        ship.SetDataBlob(warp);
        var warpSnap = projector.ProjectEntity(ship, kit.Faction.Id);
        var warpDamage = ShipFacing.GetFacing(ship, coastTime);
        double? warpMap = MapHeading.Of(warpSnap, coastTime);
        Assert.That(warpMap, Is.Not.Null);
        Assert.That(warpDamage.Source, Is.EqualTo(ShipFacing.FacingSource.Warp));
        Assert.That(ShipAttitude.AngleDiff(warpDamage.HeadingRadians, warpMap!.Value), Is.EqualTo(0).Within(1e-6),
            "warp: damage and map agree");
        ship.RemoveDataBlob<WarpMovingDB>();

        // 3. Newtonian burn.
        var nm = new NewtonMoveDB(kit.Planet, new Vector3(0, v, 0))
        {
            ActionOnDateTime = coastTime,
            ManuverDeltaV = new Vector3(-400, 300, 0),
        };
        ship.SetDataBlob(nm);
        var newtonSnap = projector.ProjectEntity(ship, kit.Faction.Id);
        var newtonDamage = ShipFacing.GetFacing(ship, coastTime);
        double? newtonMap = MapHeading.Of(newtonSnap, coastTime);
        Assert.That(newtonMap, Is.Not.Null);
        Assert.That(newtonDamage.Source, Is.EqualTo(ShipFacing.FacingSource.Burn));
        Assert.That(ShipAttitude.AngleDiff(newtonDamage.HeadingRadians, newtonMap!.Value), Is.EqualTo(0).Within(1e-6),
            "Newtonian burn: damage and map agree");
    }

    [Test]
    public void MissileFacing_IsReadThroughShipFacingGetFacing()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var dir = Vector3.Normalise(new Vector3(-3, 4, 2));
        var missile = Entity.Create();
        kit.Planet.Manager!.AddEntity(missile);
        missile.SetDataBlob(new MissileGuidanceDB { Facing = dir });

        var viaHelper = ShipFacing.GetFacing(missile, DateTime.UtcNow);
        var viaMissile = MissileDamage.FacingOf(missile);
        Assert.That(viaHelper.Forward.X, Is.EqualTo(viaMissile.Forward.X).Within(1e-12));
        Assert.That(viaHelper.Forward.Y, Is.EqualTo(viaMissile.Forward.Y).Within(1e-12));
        Assert.That(viaHelper.HeadingRadians, Is.EqualTo(Math.Atan2(4, -3)).Within(1e-12));
    }

    [Test]
    public void PoleAzimuthCache_MatchesDirectOrbitSolve_AndUpdatesWhenOrbitChanges()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var planet = kit.Planet;
        var orbit = planet.GetDataBlob<OrbitDB>();

        var directPos = orbit.GetPosition(BodySpin.NorthernWinterSolstice);
        double expected = Math.Atan2(directPos.Y, directPos.X);

        double first = BodyOrientation.PoleAzimuth(planet);
        double second = BodyOrientation.PoleAzimuth(planet);
        Assert.That(first, Is.EqualTo(expected).Within(1e-12), "first call matches direct solve");
        Assert.That(second, Is.EqualTo(first), "cached call returns identical value");
        Assert.That(orbit._cachedPoleAzimuth, Is.EqualTo(expected).Within(1e-12));

        // InertialSpin overload reusing Turn matches the standard InertialSpin.
        var at = planet.StarSysDateTime;
        var turn = BodyOrientation.TurnAt(planet, at);
        var spinDirect = BodyOrientation.InertialSpin(planet, at);
        var spinReused = BodyOrientation.InertialSpin(planet, at, turn);
        Assert.That((spinReused - spinDirect).Length(), Is.LessThan(1e-15));

        // Replacing the orbit with a shifted argument of periapsis updates PoleAzimuth.
        var ke = orbit.GetElements();
        ke.AoP += Math.PI / 2;
        var shifted = OrbitDB.FromKeplerElements(orbit.Parent!, orbit._myMass, ke, orbit.Epoch);
        planet.SetDataBlob(shifted);

        var shiftedPos = shifted.GetPosition(BodySpin.NorthernWinterSolstice);
        double shiftedExpected = Math.Atan2(shiftedPos.Y, shiftedPos.X);
        Assert.That(BodyOrientation.PoleAzimuth(planet), Is.EqualTo(shiftedExpected).Within(1e-12),
            "new orbit computes and caches the updated pole azimuth");
        Assert.That(Math.Abs(ShipAttitude.AngleDiff(first, shiftedExpected)), Is.GreaterThan(0.5),
            "precondition: shifted orbit actually changed the azimuth");
    }

    [Test]
    public void SitelessColonyFallback_UsesTiltedGroundVelocity()
    {
        var kit = OrdnanceTestKit.Quickstart();
        var planet = kit.Planet;
        var bodyInfo = planet.GetDataBlob<SystemBodyInfoDB>();
        bodyInfo.AxialTilt = 35f;
        bodyInfo.LengthOfDay = TimeSpan.FromHours(24);
        var radius = planet.GetDataBlob<MassVolumeDB>().RadiusInM;

        // Create a colony with NO landing site (SiteLatitudeDeg/SiteLongitudeDeg == null), simulating an older save.
        double az = BodyOrientation.PoleAzimuth(planet);
        var relPos = new Vector3(-Math.Sin(az) * radius, Math.Cos(az) * radius, 0);
        var colony = Entity.Create();
        kit.Planet.Manager!.AddEntity(colony);
        colony.SetDataBlob(new ColonyInfoDB(new Dictionary<int, long>(), planet));
        colony.SetDataBlob(new PositionDB(relPos, planet));

        var (returnedPos, velocity) = MoveMath.GetRelativeState(colony);
        var expected = ColonySites.GroundVelocity(planet, relPos);

        Assert.That((returnedPos - relPos).Length(), Is.LessThan(1e-6));
        Assert.That((velocity - expected).Length(), Is.LessThan(1e-9), "fallback matches ColonySites.GroundVelocity");
        Assert.That(Math.Abs(velocity.Z), Is.GreaterThan(10.0),
            "tilted planet gives a non-zero Z ground velocity instead of spinning flat about system Z");
    }
}
