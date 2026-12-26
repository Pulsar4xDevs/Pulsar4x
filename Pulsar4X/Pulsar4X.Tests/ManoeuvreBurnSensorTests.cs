using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;
using Pulsar4X.Tests.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// A ship lights up the sensors while its engines burn: its drive emission (<see cref="SensorTools.DriveLoad"/>, through
/// <see cref="EngineThrottle.Of"/>) is on at full thrust while a Newtonian burn (NewtonMoveDB) or a player manoeuvre's burn
/// (NewtonSimpleMoveDB) runs, so an optical sensor sees it further off, and it drops back to the hull and reactor glow once the
/// burn is done, before its window, or when it fails.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ManoeuvreBurnSensorTests
{
    // The drive plume is near-IR (428-1428 nm, peak 828 nm): the optical S50 (379-579 nm) catches its short edge; the thermal
    // T10 (7-14 µm) does not hear it at all, only the hull's 300 K glow.
    const string Optical = "default-design-passive-sensor-s50";

    /// <summary>Everything a sensor <paramref name="distance_m"/> off receives from <paramref name="ship"/>, summed over the waveforms.</summary>
    static double TotalFlux(Entity ship, double distance_m)
    {
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var at = positionDB.AbsolutePosition;
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        return SensorTools.AttenuatedForDistance(sensorProfileDB, at, at + new Vector3(distance_m, 0, 0)).Values.Sum();
    }

    /// <summary>The furthest the receiver still detects <paramref name="ship"/> (signal above zero), by bisection on a log scale.</summary>
    static double DetectionRange(Entity ship, SensorReceiverAtb receiver)
    {
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var at = shipPositionDB.AbsolutePosition;
        bool Seen(double d) => SensorTools.DetectonQuality(receiver,
            SensorTools.AttenuatedForDistance(profile, at, at + new Vector3(d, 0, 0))).SignalStrength_W > 0;
        double lo = 1e3, hi = 1e15;
        if (!Seen(lo))
            return 0;
        for (int i = 0; i < 80; i++)
        {
            double mid = Math.Sqrt(lo * hi);
            if (Seen(mid))
                lo = mid;
            else
                hi = mid;
        }
        return lo;
    }

    static (OrdnanceTestKit kit, Entity ship, SensorReceiverAtb receiver) Setup(string name)
    {
        var kit = OrdnanceTestKit.Quickstart();
        var ship = kit.Ship(kit.Faction, name);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assume.That(newtonThrustAbilityDB.ThrustInNewtons, Is.GreaterThan(0));
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var shipSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assume.That(shipSensorProfileDB.EmittedEMSpectra.Any(e => e.Kind == EmissionKind.Drive), "the design's engines show a plume");
        var receiver = kit.Info.InternalComponentDesigns[Optical].GetAttribute<SensorReceiverAtb>();
        return (kit, ship, receiver);
    }

    static void Fuel(OrdnanceTestKit kit, Entity ship, double kg)
    {
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!kit.Faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var fuel = factionInfoDB.Data.CargoGoods.GetAny(thrust.FuelType);
        Pulsar4X.Storage.CargoTransferProcessor.AddRemoveCargoMass(ship, fuel!, kg);
    }

    [Test]
    public void ManoeuvreBurn_LightsTheSensors_OnlyWhileItRuns()
    {
        var (kit, ship, receiver) = Setup("Manoeuvre Sensor Test");
        var now = ship.StarSysDateTime;
        const double near = 1e7;
        double coastFlux = TotalFlux(ship, near);
        double coastRange = DetectionRange(ship, receiver);
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0), "parked in orbit");

        var parent = ship.GetSOIParentEntity()!;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double r = orbitDB.SemiMajorAxis;
        Assert.That(ChangeOrbitalAltitudeAction.TryPlanBurns(ship, r * 1.05, now, out var burns, out string reason), Is.True, reason);
        var (start, end, _) = burns[0];

        // Waiting for its window: still dark.
        var later = new NewtonSimpleMoveDB(parent, start, end, now + TimeSpan.FromHours(1));
        ship.SetDataBlob(later);
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0), "waiting for its window");
        Assert.That(TotalFlux(ship, near), Is.EqualTo(coastFlux).Within(1e-9 * coastFlux));
        Assert.That(DetectionRange(ship, receiver), Is.EqualTo(coastRange).Within(1e-3 * coastRange));

        // Its time has come: full thrust, louder, heard further off.
        Fuel(kit, ship, 5000);
        var burn = new NewtonSimpleMoveDB(parent, start, end, now);
        ship.SetDataBlob(burn);
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(1), "a manoeuvre burns at full thrust");
        double burnFlux = TotalFlux(ship, near);
        double burnRange = DetectionRange(ship, receiver);
        TestContext.Out.WriteLine($"coasting {coastFlux:G4} W/m², range {coastRange:G4} m; burning {burnFlux:G4} W/m², range {burnRange:G4} m");
        Assert.That(burnFlux, Is.GreaterThan(coastFlux * 2));
        Assert.That(burnRange, Is.GreaterThan(coastRange * 1.5));

        NewtonSimpleProcessor.ProcessEntity(ship, now + TimeSpan.FromSeconds(1));
        Assert.That(burn.IsComplete || burn.IsFailed, Is.False, $"fuel {burn.FuelTotal} kg, burned {burn.FuelBurned} kg");
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(1), "still burning a second on");

        burn.IsFailed = true;
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0), "failed: out");
        burn.IsFailed = false;
        burn.IsComplete = true;
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0), "complete: out");
        burn.IsComplete = false;

        // Run past the end: back on its orbit, back to the coasting glow.
        NewtonSimpleProcessor.ProcessEntity(ship, now + TimeSpan.FromDays(1));
        Assert.That(ship.HasDataBlob<NewtonSimpleMoveDB>(), Is.False, "the finished burn leaves the ship on its orbit");
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0));
        Assert.That(TotalFlux(ship, near), Is.EqualTo(coastFlux).Within(0.01 * coastFlux), "the hull and reactor glow only");
        Assert.That(DetectionRange(ship, receiver), Is.EqualTo(coastRange).Within(1e-3 * coastRange));
    }

    [Test]
    public void ManoeuvreBurn_ThatFails_GoesDark()
    {
        var (kit, ship, receiver) = Setup("Dry Manoeuvre Sensor Test");
        var now = ship.StarSysDateTime;
        const double near = 1e7;
        double coastFlux = TotalFlux(ship, near);
        double coastRange = DetectionRange(ship, receiver);
        var parent = ship.GetSOIParentEntity()!;
        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        double r = shipOrbitDB.SemiMajorAxis;
        Assert.That(ChangeOrbitalAltitudeAction.TryPlanBurns(ship, r * 1.05, now, out var burns, out string reason), Is.True, reason);
        var (start, end, _) = burns[0];

        // The kit's ship flies dry: the processor fails the burn and puts the ship back on an orbit.
        var burn = new NewtonSimpleMoveDB(parent, start, end, now);
        ship.SetDataBlob(burn);
        NewtonSimpleProcessor.ProcessEntity(ship, now + TimeSpan.FromSeconds(1));
        Assert.That(burn.IsFailed, Is.True);
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0));
        Assert.That(TotalFlux(ship, near), Is.EqualTo(coastFlux).Within(0.01 * coastFlux), "the hull and reactor glow only");
        Assert.That(DetectionRange(ship, receiver), Is.EqualTo(coastRange).Within(1e-3 * coastRange));
    }

    [Test]
    public void NewtonianBurn_LightsTheSensors_UntilItCompletes()
    {
        var (kit, ship, receiver) = Setup("Newtonian Sensor Test");
        var now = ship.StarSysDateTime;
        const double near = 1e7;
        double coastFlux = TotalFlux(ship, near);
        double coastRange = DetectionRange(ship, receiver);

        Fuel(kit, ship, 5000);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var orbitVelocity = orbitDB.InstantaneousOrbitalVelocityVector_m(now);
        var move = new NewtonMoveDB(kit.Planet, orbitVelocity);
        ship.SetDataBlob(move);
        move.ActionOnDateTime = now + TimeSpan.FromHours(1);
        move.ManuverDeltaV = Vector3.Normalise(orbitVelocity) * 10;
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0), "waiting for its window");
        Assert.That(DetectionRange(ship, receiver), Is.EqualTo(coastRange).Within(1e-3 * coastRange));

        move.ActionOnDateTime = now;
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(1));
        Assert.That(TotalFlux(ship, near), Is.GreaterThan(coastFlux * 2));
        Assert.That(DetectionRange(ship, receiver), Is.GreaterThan(coastRange * 1.5));

        // Burn it out: the processor hands the ship back to an orbit and the plume goes.
        NewtonionMovementProcessor.ProcessEntity(ship, now + TimeSpan.FromHours(2));
        Assert.That(ship.HasDataBlob<NewtonMoveDB>(), Is.False, $"Δv left {move.ManuverDeltaV.Length()} m/s");
        Assert.That(SensorTools.DriveLoad(ship), Is.EqualTo(0));
        Assert.That(TotalFlux(ship, near), Is.EqualTo(coastFlux).Within(0.01 * coastFlux), "the hull and reactor glow only");
        Assert.That(DetectionRange(ship, receiver), Is.EqualTo(coastRange).Within(1e-3 * coastRange));
    }
}
