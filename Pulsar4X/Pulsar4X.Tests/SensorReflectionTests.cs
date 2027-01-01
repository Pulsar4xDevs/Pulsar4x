using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Passive sensors see starlight reflected off rocks and ships (docs/plans/sensor-rework.md, phase 1): every magnitude in
/// watts, reflection = star flux × albedo × cross section, the phase and inverse square applied at the sensor, and the doom
/// asteroid found by the home colony's Passive Scanner. One Warp Tech start for the fixture.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorReflectionTests
{
    const double Au = UniversalConstants.Units.MetersPerAu;

    Game _game = null!;
    Entity _player = null!;
    StarSystem _sol = null!;

    [OneTimeSetUp]
    public void CreateGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.Faction;
        _sol = created.System;
    }

    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    Entity HomeColony => (_player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Colonies.First(c => c.IsValid);

    Entity HomeBody => (HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;

    Entity Sun => SensorProfileTools.Illuminators(_sol).Single();

    static Vector3 At(Entity entity) => (entity.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition;

    Entity ReflectingRock(double years)
    {
        var rock = AsteroidFactory.CreateDoomAsteroid(_sol, HomeBody, years);
        new SensorReflectionProcessor().ProcessEntity(rock, 3600);
        return rock;
    }

    /// <summary>The faintest flux, W/m², the home colony's starting Passive Scanner picks up.</summary>
    double HomeScannerBest_W => (HomeColony.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB) ? sensorAbilityDB : throw new KeyNotFoundException(nameof(SensorAbilityDB))).InstanceAtributes.Min(a => a.BestSensitivity_W);

    /// <summary>Range, m, at which a source of <paramref name="power_W"/> drops to <paramref name="threshold_W"/> W/m².</summary>
    static double Range(double power_W, double threshold_W) => Math.Sqrt(power_W / (4 * Math.PI * threshold_W));

    [Test]
    public void SensorUnits_TheSunEmitsWatts_AndGivesTheSolarConstantAt1Au()
    {
        if (!Sun.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var sun = sensorProfileDB.EmittedEMSpectra.Single();
        Assert.That(sun.Magnitude, Is.EqualTo(SensorTools.SolarLuminosity_W).Within(0.02 * SensorTools.SolarLuminosity_W));
        Assert.That(SensorTools.AttenuationCalc(sun.Magnitude, Au), Is.EqualTo(1361).Within(30), "W/m² at 1 AU");
    }

    [Test]
    public void SensorUnits_SolarPanelsStillGiveKilowatts()
    {
        // 100 m² at 10-20 % efficiency over the half of the Sun's light in its band, 1 AU from the Sun: 6.8-13.6 kW, not a thousand times that.
        var panel = new ComponentDesign();
        panel.AttributesByType[typeof(EnergySolarGenerationAtb)] = new EnergySolarGenerationAtb(550, 300, 20, 10, 100);
        double kW = SolarAt1AU.AtDistance(Sun, Au, new List<(ComponentDesign, int)> { (panel, 1) });
        Assert.That(kW, Is.InRange(0.1 * 68, 0.2 * 68));
    }

    [Test]
    public void SensorReflection_IsStarFluxTimesCrossSectionTimesAlbedo()
    {
        var rock = ReflectingRock(0.5);
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var rockSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var reflected = rockSensorProfileDB.ReflectedEMSpectra.Single();

        double distance = (At(rock) - At(Sun)).Length();
        double flux = SensorTools.SolarLuminosity_W / (4 * Math.PI * distance * distance);
        double expected = flux * Math.PI * AsteroidFactory.DefaultDoomRadiusM * AsteroidFactory.DefaultDoomRadiusM * AsteroidFactory.DoomAlbedo;
        Assert.That(reflected.Magnitude, Is.EqualTo(expected).Within(1e-3 * expected));
        if (!Sun.TryGetDataBlob<SensorProfileDB>(out var sunSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(reflected.WaveForm, Is.EqualTo(sunSensorProfileDB.EmittedEMSpectra[0].WaveForm), "the star's colour");
    }

    [Test]
    public void SensorReflection_OfOneEntity_LeavesEveryOtherEntitysAlone()
    {
        var rock = ReflectingRock(0.5);
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var before = sensorProfileDB.ReflectedEMSpectra.Single().Magnitude;
        var ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.HasDataBlob<SensorProfileDB>());

        new SensorReflectionProcessor().ProcessEntity(ship, 3600);
        new SensorReflectionProcessor().ProcessEntity(Sun, 3600);

        if (!ship.TryGetDataBlob<SensorProfileDB>(out var shipSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(shipSensorProfileDB.ReflectedEMSpectra, Is.Not.Empty, "a ship's hull reflects too");
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB2)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB2.ReflectedEMSpectra.Single().Magnitude, Is.EqualTo(before));
        if (!Sun.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB3)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB3.EmittedEMSpectra, Is.Not.Empty);
    }

    [Test]
    public void SensorReflectionPhase_IsFullBehindTheStar_HalfSideOn_NoneInFront()
    {
        var star = new Vector3(0, 0, 0);
        var body = new Vector3(Au, 0, 0);
        Assert.That(SensorTools.ReflectionPhase(star, body, new Vector3(0.5 * Au, 0, 0)), Is.EqualTo(1).Within(1e-12));
        Assert.That(SensorTools.ReflectionPhase(star, body, new Vector3(Au, Au, 0)), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(SensorTools.ReflectionPhase(star, body, new Vector3(2 * Au, 0, 0)), Is.EqualTo(0).Within(1e-12));
    }

    [Test]
    public void SensorReflectedLight_FallsWithTheSquareOfTheDistance_AndWithThePhase()
    {
        var rock = ReflectingRock(0.5);
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        double power = profile.ReflectedEMSpectra.Single().Magnitude;
        var towardSun = Vector3.Normalise(At(Sun) - At(rock));
        double d = 0.01 * Au;

        double near = SensorTools.AttenuatedForDistance(profile, At(rock), At(rock) + towardSun * d).Values.Sum();
        double far = SensorTools.AttenuatedForDistance(profile, At(rock), At(rock) + towardSun * (2 * d)).Values.Sum();
        double behind = SensorTools.AttenuatedForDistance(profile, At(rock), At(rock) - towardSun * d).Values.Sum();

        Assert.That(near, Is.EqualTo(power / (4 * Math.PI * d * d)).Within(1e-6 * near), "fully lit");
        Assert.That(far, Is.EqualTo(near / 4).Within(1e-6 * near));
        Assert.That(behind, Is.LessThan(1e-6 * near), "the night side is dark");
    }

    [Test]
    public void SensorRange_HomeScannerSeesAOneKmRockAtAFewTenthsOfAnAu_ShipsMuchCloser()
    {
        var rock = ReflectingRock(0.5);
        double rockDistanceToSun = (At(rock) - At(Sun)).Length();
        // The rock's full-phase reflection moved to 1 AU from the Sun.
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        double rockAt1Au = sensorProfileDB.ReflectedEMSpectra.Single().Magnitude
                           * Math.Pow(rockDistanceToSun / Au, 2);
        // Only the part of the starlight inside the scanner's band counts (phase 2).
        if (!HomeColony.TryGetDataBlob<SensorAbilityDB>(out var homeColonySensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
        var band = homeColonySensorAbilityDB.InstanceAtributes.OrderBy(a => a.BestSensitivity_W).First().RecevingWaveformCapabilty;
        if (!Sun.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB2)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        double inBand = SensorTools.InBandShare(sensorProfileDB2.EmittedEMSpectra[0].WaveForm, band.WavelengthMin_nm, band.WavelengthMax_nm);
        rockAt1Au *= inBand;
        double scannerRange = Range(rockAt1Au, HomeScannerBest_W);

        var ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == _player.Id && s.HasDataBlob<SensorAbilityDB>());
        new SensorReflectionProcessor().ProcessEntity(ship, 3600);
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB3)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        double shipReflection = sensorProfileDB3.ReflectedEMSpectra.Sum(r => r.Magnitude) * inBand;
        if (!ship.TryGetDataBlob<SensorAbilityDB>(out var shipSensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
        double shipSensorBest = shipSensorAbilityDB.InstanceAtributes.Min(a => a.BestSensitivity_W);

        TestContext.Out.WriteLine($"home scanner {HomeScannerBest_W:E3} W/m², ship sensor {shipSensorBest:E3} W/m²");
        TestContext.Out.WriteLine($"1 km rock at 1 AU reflects {rockAt1Au:E3} W: home scanner {scannerRange / Au:F3} AU, ship sensor {Range(rockAt1Au, shipSensorBest) / 1000:F0} km");
        TestContext.Out.WriteLine($"ship hull reflects {shipReflection:E3} W: home scanner {Range(shipReflection, HomeScannerBest_W) / Au:F4} AU, ship sensor {Range(shipReflection, shipSensorBest) / 1000:F0} km");

        Assert.That(scannerRange, Is.InRange(0.3 * Au, 0.5 * Au));
        Assert.That(Range(shipReflection, HomeScannerBest_W), Is.LessThan(0.1 * Au), "a ship by its hull alone only fairly close");
    }

    [Test]
    public void DoomAsteroid_ThreeDaysOut_IsAHomeColonySensorContact_AndThatIsTheDetection()
    {
        var rock = ReflectingRock(0.01);
        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.False);
        Assert.That(DoomAsteroidComms.CanSee(rock, _player), Is.False, "no sensor has scanned it yet");

        new SensorScan().TriggerProcess(HomeColony, Now);

        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.True);
        Assert.That(DoomAsteroidComms.CanSee(rock, _player), Is.True);
    }

    [Test]
    public void DoomAsteroid_WithoutItsReflection_IsNotSeen()
    {
        // The emitted spectrum is empty: only the sunlight it reflects shows it.
        var rock = AsteroidFactory.CreateDoomAsteroid(_sol, HomeBody, 0.01);
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB.EmittedEMSpectra, Is.Empty);

        new SensorScan().TriggerProcess(HomeColony, Now);

        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.False);
    }
}
