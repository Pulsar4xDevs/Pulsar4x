using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// Active sensors (docs/plans/sensor-rework.md, "The torch and the radar equation" and "Active sensors: processing gain"):
/// a passive receiver plus a torch at its band, the echo by the radar equation with the coherent processing gain, and the
/// torch an emission on the owner's profile that everyone else hears one-way.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ActiveSensorTests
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

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));
    Entity HomeColony => Info.Colonies.First(c => c.IsValid);
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    /// <summary>An S50-class receiver, 465-475 nm, 8.1e-13 W/m², with a 1 MW torch into 1e-4 sr and a gain of 1e6: the plan's example.</summary>
    static SensorReceiverAtb PlanExample() => new(470, 10, 8.1e-13, 8.1e-12, 1, 3600, 1e6, 1e-4, 1e6);

    [Test]
    public void RadarEquation_GivesThePlansRanges()
    {
        // P = 1 MW, Ω = 1e-4 sr, σρ = 150 m², T = 8.1e-13 W/m²: 620 km with no gain, 19,600 km at 1e6, 110,000 km at 1e9.
        Assert.That(ActiveSensorMath.EchoRange_m(1e6, 1e-4, 150, 1, 8.1e-13) / 1000, Is.EqualTo(620).Within(10));
        Assert.That(ActiveSensorMath.EchoRange_m(1e6, 1e-4, 150, 1e6, 8.1e-13) / 1000, Is.EqualTo(19_600).Within(200));
        Assert.That(ActiveSensorMath.EchoRange_m(1e6, 1e-4, 150, 1e9, 8.1e-13) / 1000, Is.EqualTo(110_000).Within(1500));
        // The target's S50 hears the same torch at about 0.74 AU.
        Assert.That(ActiveSensorMath.HeardRange_m(1e6, 1e-4, 8.1e-13) / Au, Is.EqualTo(0.74).Within(0.01));
        // The inverse.
        double p = ActiveSensorMath.TorchPowerForRange_W(19_600_000, 1e-4, 150, 1e6, 8.1e-13);
        Assert.That(ActiveSensorMath.EchoRange_m(p, 1e-4, 150, 1e6, 8.1e-13), Is.EqualTo(19_600_000).Within(1));
        // A beam is never narrower than the pointing floor; a long wavelength on a small dish is wide.
        Assert.That(ActiveSensorMath.BeamSolidAngle_sr(500, 10), Is.EqualTo(ActiveSensorMath.PointingFloor_sr));
        Assert.That(ActiveSensorMath.BeamSolidAngle_sr(1e8, 1), Is.GreaterThan(0.01), "10 cm radio on a 1 m² dish");
    }

    [Test]
    public void Echo_ShowsADarkTarget_OnlyWithTheTorchOn_AndOnlyToItsOwner()
    {
        var active = PlanExample();
        var dark = new Dictionary<EMWaveForm, double>(); // emits and reflects nothing
        Assert.That(SensorTools.DetectonQuality(active, dark).SignalStrength_W, Is.Zero);

        var near = new Dictionary<EMWaveForm, double>();
        SensorTools.AddEcho(near, active, 150, 15_000_000);
        var seen = SensorTools.DetectonQuality(active, near);
        Assert.That(seen.SignalStrength_W, Is.GreaterThan(0), "inside the 19,600 km echo range");
        Assert.That(seen.SignalQuality.Percent, Is.EqualTo(1).Within(1e-6), "the echo is the receiver's own band");

        var far = new Dictionary<EMWaveForm, double>();
        SensorTools.AddEcho(far, active, 150, 25_000_000);
        Assert.That(SensorTools.DetectonQuality(active, far).SignalStrength_W, Is.Zero, "beyond the echo range");

        // A passive receiver on the same band gets no gain: the 15,000 km echo is a millionth of what it needs.
        var passive = new SensorReceiverAtb(470, 10, 8.1e-13, 8.1e-12, 1, 3600);
        double echoNoGain = ActiveSensorMath.EchoFlux_Wm2(1e6, 1e-4, 150, 15_000_000);
        Assert.That(echoNoGain, Is.LessThan(passive.BestSensitivity_W * 1e-5));
    }

    [Test]
    public void Torch_IsAnEmissionOnTheOwnersProfile_HeardOneWayFarBeyondTheEchoRange()
    {
        var owner = Entity.Create();
        owner.FactionOwnerID = _player.Id;
        _sol.AddEntity(owner, new List<BaseDataBlob> { new SensorProfileDB() });
        var active = PlanExample();
        var listener = new SensorReceiverAtb(470, 10, 8.1e-13, 8.1e-12, 1, 3600);

        SensorTools.SetTorch(owner, "torch", active.RecevingWaveformCapabilty, active.TorchPower_W, active.BeamSolidAngle_sr);
        if (!owner.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(profile.TorchEmissions["torch"].Magnitude, Is.EqualTo(1e6 * 4 * Math.PI / 1e-4).Within(1));

        SensorReturnValues Heard(double range_m)
            => SensorTools.DetectonQuality(listener, SensorTools.AttenuatedForDistance(profile, Vector3.Zero, new Vector3(range_m, 0, 0)));
        Assert.That(Heard(0.7 * Au).SignalStrength_W, Is.GreaterThan(0), "heard at 0.7 AU");
        Assert.That(Heard(0.8 * Au).SignalStrength_W, Is.Zero, "not at 0.8 AU (0.74 AU)");

        SensorTools.ClearTorch(owner, "torch");
        Assert.That(Heard(0.1 * Au).SignalStrength_W, Is.Zero, "a torch that is off is not heard");
        owner.Destroy();
    }

    [Test]
    public void ActiveSensorDesign_LightsADarkRock_ItsOwnScanFindsIt_AndItsTorchIsOnItsProfile()
    {
        // The doom rock with no reflection pass is dark (DoomAsteroid_WithoutItsReflection_IsNotSeen).
        if (!HomeColony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        var rock = AsteroidFactory.CreateDoomAsteroid(_sol, body, 0.01);
        if (!rock.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        double range = (positionDB.AbsolutePosition - bodyPositionDB.AbsolutePosition).Length();
        if (!rock.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        double sigmaRho = sensorProfileDB.ReflectionCoefficent;

        Info.Data.Unlock("active-sensor");
        ComponentDesign Design(double torch_kW)
        {
            if (!_player.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
            var designer = new ComponentDesigner(Info.Data.ComponentTemplates["active-sensor"], Info.Data, factionTechDB);
            designer.ComponentDesignProperties["Antenna Size"].SetValueFromInput(1000);
            designer.ComponentDesignProperties["Torch Power"].SetValueFromInput(torch_kW, clampToTrack: false);
            designer.Name = "Test Active " + torch_kW;
            return designer.CreateDesign(_player);
        }

        var probe = Design(1).GetAttribute<SensorReceiverAtb>();
        Assert.That(probe.IsActive, Is.True);
        Assert.That(probe.ProcessingGain, Is.EqualTo(1e6).Within(1), "Coherent Processing at level 0");
        // The torch that reaches the rock with a margin.
        double torch_W = ActiveSensorMath.TorchPowerForRange_W(range * 1.2, probe.BeamSolidAngle_sr, sigmaRho, probe.ProcessingGain, probe.BestSensitivity_W);
        var design = Design(torch_W / 1000);
        var atb = design.GetAttribute<SensorReceiverAtb>();
        Assert.That(ActiveSensorMath.EchoRange_m(atb.TorchPower_W, atb.BeamSolidAngle_sr, 150, atb.ProcessingGain, atb.BestSensitivity_W) / 1000,
            Is.EqualTo(design.DisplayProperties["Echo Range"]).Within(1e-6 * design.DisplayProperties["Echo Range"]), "the designer's Echo Range read-out");
        TestContext.Out.WriteLine($"rock at {range / 1000:F0} km, σρ {sigmaRho:E3} m²; torch {torch_W:E3} W, beam {atb.BeamSolidAngle_sr:E2} sr, heard by an S50 at {ActiveSensorMath.HeardRange_m(atb.TorchPower_W, atb.BeamSolidAngle_sr, ActiveSensorMath.ReferenceListenerThreshold_Wm2) / Au:F2} AU");

        new SensorScan().TriggerProcess(HomeColony, Now);
        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.False, "the passive scanners do not see the dark rock");

        HomeColony.AddComponent(design);
        new SensorScan().TriggerProcess(HomeColony, Now);
        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.True, "the echo does");
        if (!HomeColony.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
        var instance = componentInstancesDB.GetComponentsBySpecificDesign(design.UniqueID).Single();
        if (!HomeColony.TryGetDataBlob<SensorProfileDB>(out var homeColonySensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(homeColonySensorProfileDB.TorchEmissions.ContainsKey(instance.UniqueID), Is.True, "the torch is heard while on");

        // Switched off (emission control): the torch goes dark at the next scan.
        instance.IsEnabled = false;
        new SensorScan().TriggerProcess(HomeColony, Now);
        if (!HomeColony.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB2)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB2.TorchEmissions.ContainsKey(instance.UniqueID), Is.False);
        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.True, "the contact is held through the fade hold");
        new SensorScan().TriggerProcess(HomeColony, Now + SensorScan.ContactHold(atb.ScanTime) + TimeSpan.FromSeconds(1));
        Assert.That(_sol.HasSensorContact(_player.Id, rock.Id), Is.False, "and the rock is lost once the hold runs out");
    }
}
