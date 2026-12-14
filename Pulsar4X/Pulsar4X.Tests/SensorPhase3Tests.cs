using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Blueprints;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// Sensor rework phase 3 (docs/plans/sensor-rework.md): detection quality from the signal's peak (Jon's triangle model),
/// a colony's installations add their own heat, the band is a fraction of its middle wavelength, the detector techs set
/// the wavelengths a sensor can be designed for, and the missile seeker uses the same min/max band.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorPhase3Tests
{
    Game _game = null!;
    Entity _player = null!;

    [OneTimeSetUp]
    public void CreateGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        _player = created.Faction;
    }

    FactionInfoDB Info => _player.GetDataBlob<FactionInfoDB>();

    static SensorReceiverAtb Optical() => new SensorReceiverAtb(500, 200, 1e-12, 1e-11, 1, 3600); // 400-600 nm, ideal 500

    static SensorReturnValues See(SensorReceiverAtb receiver, EMWaveForm waveForm, double flux) =>
        SensorTools.DetectonQuality(receiver, new Dictionary<EMWaveForm, double> { { waveForm, flux } });

    [Test]
    public void Quality_ComesFromTheSignalsPeak_AgainstTheReceiversIdealWavelength()
    {
        // Peak on the ideal wavelength: a perfect match.
        Assert.That(See(Optical(), new EMWaveForm(450, 500, 550), 1e-9).SignalQuality.Percent, Is.EqualTo(1).Within(1e-6));

        // Peak in band, 50 nm off: the receiver's ideal is on the signal's short side, 150 nm wide, so a third off.
        var offPeak = See(Optical(), new EMWaveForm(400, 550, 700), 1e-9);
        Assert.That(offPeak.SignalStrength_W, Is.GreaterThan(0));
        Assert.That(offPeak.SignalQuality.Percent, Is.EqualTo(1 - 50.0 / 150).Within(1.0 / 255));

        // Peak outside the band (650 nm): 150 / 350 off, doubled.
        var outside = new EMWaveForm(300, 650, 1300);
        Assert.That(SensorTools.SignalDistortion(outside, 400, 500, 600), Is.EqualTo(2 * 150.0 / 350).Within(1e-12));
        var seen = See(Optical(), outside, 1e-9);
        Assert.That(seen.SignalStrength_W, Is.GreaterThan(0), "still detected: strength is the in-band part over the V");
        Assert.That(seen.SignalQuality.Percent, Is.EqualTo(1 - 2 * 150.0 / 350).Within(1.0 / 255), "PercentValue keeps 1/255 steps");

        // The same offset with the peak inside a wider band is not doubled.
        Assert.That(SensorTools.SignalDistortion(outside, 300, 500, 700), Is.EqualTo(150.0 / 350).Within(1e-12));
    }

    [Test]
    public void ColonyHeat_AddsWhatInstallationsDraw_AndThePlantsLoss()
    {
        var colony = Info.Colonies.First(c => c.IsValid);
        ColonyPowerProcessor.Recalc(colony);
        var grid = colony.GetDataBlob<ColonyPowerDB>();
        double people = colony.GetDataBlob<ColonyInfoDB>().Population.Values.Sum();

        double draw_W = grid.Consumers.Sum(c => c.Draw_kW * grid.TierSatisfaction.GetValueOrDefault(c.Tier, 1)) * 1000;
        double heat = SensorProfileTools.ColonyHeat_W(colony);
        double plantLoss = heat - people * SensorProfileTools.ColonyPowerPerPerson_W - draw_W;
        TestContext.Out.WriteLine($"people {people:N0}: {people * SensorProfileTools.ColonyPowerPerPerson_W:E3} W; installations draw {draw_W:E3} W; " +
                                  $"plant loss {plantLoss:E3} W; total {heat:E3} W (phase 2 counted {people * SensorProfileTools.ColonyPowerPerPerson_W + grid.Generation_kW * 1000:E3} W)");
        Assert.That(draw_W, Is.GreaterThan(0), "Earth's installations draw power");
        Assert.That(plantLoss, Is.GreaterThan(0), "Earth's fuel plants lose heat");

        SensorProfileTools.SetColonyEmissions(colony);
        var emitted = colony.GetDataBlob<SensorProfileDB>().EmittedEMSpectra;
        Assert.That(emitted.Max(e => e.Magnitude), Is.EqualTo(heat).Within(1e-9 * heat), "the IR waste heat");
        Assert.That(emitted.Single(e => e.WaveForm.WavelengthAverage_nm < 700).Magnitude,
            Is.EqualTo(SensorProfileTools.ColonyVisibleShare * heat).Within(1e-9 * heat), "city lights stay 1 %");
    }

    ComponentDesigner Designer(string templateId)
    {
        Info.Data.Unlock(templateId); // the missile seeker is locked at the Warp Tech start
        return new ComponentDesigner(Info.Data.ComponentTemplates[templateId], Info.Data, _player.GetDataBlob<FactionTechDB>(), "phase3-" + templateId);
    }

    static (double min, double max) Track(ComponentDesigner designer)
    {
        var low = designer.ComponentDesignProperties["Min Detection Wavelength"];
        var high = designer.ComponentDesignProperties["Max Detection Wavelength"];
        low.SetMin(); low.SetMax(); high.SetMin(); high.SetMax();
        Assert.That(high.MinValue, Is.EqualTo(low.MinValue));
        Assert.That(high.MaxValue, Is.EqualTo(low.MaxValue));
        return (low.MinValue, low.MaxValue);
    }

    [Test]
    public void DetectorTechs_SetTheWavelengthsASensorCanBeDesignedFor()
    {
        // Silicon comes with Electromagnetic Sensors.
        Assert.That(Track(Designer("passive-sensor")), Is.EqualTo((300.0, 1100.0)));
        Assert.That(Track(Designer("missile-electronics-suite")), Is.EqualTo((300.0, 1100.0)));

        var data = Info.Data;
        Assert.That(data.IsResearchable("tech-detector-ingaas"), Is.True);
        Assert.That(data.IsResearchable("tech-detector-uv"), Is.True);
        Assert.That(data.Techs.ContainsKey("tech-detector-insb"), Is.False, "a chain: InSb needs InGaAs");

        data.IncrementTechLevel("tech-detector-ingaas");
        Assert.That(Track(Designer("passive-sensor")).max, Is.EqualTo(1700));
        foreach (var id in new[] { "tech-detector-insb", "tech-detector-hgcdte" })
            data.IncrementTechLevel(id);
        Assert.That(Track(Designer("passive-sensor")).max, Is.EqualTo(14_000));
        data.IncrementTechLevel("tech-detector-uv");
        Assert.That(Track(Designer("passive-sensor")), Is.EqualTo((10.0, 14_000.0)));
        foreach (var id in new[] { "tech-detector-bolometer", "tech-detector-radio" })
            data.IncrementTechLevel(id);
        Assert.That(Track(Designer("missile-electronics-suite")), Is.EqualTo((10.0, 1e12)));
    }

    [Test]
    public void Bandwidth_IsAFractionOfTheMiddleWavelength()
    {
        double fraction = Info.Data.Techs["tech-antenna-bandwidth"].TechDataFormula();
        Assert.That(fraction, Is.EqualTo(1), "Δλ/λ = 1 at the start");

        var designer = Designer("passive-sensor");
        designer.ComponentDesignProperties["Min Detection Wavelength"].SetValueFromInput(400);
        designer.ComponentDesignProperties["Max Detection Wavelength"].SetValueFromInput(600);
        var low = designer.ComponentDesignProperties["Min Detection Wavelength"];
        low.SetMaxRange();
        Assert.That(low.MaxRangeValue, Is.EqualTo(fraction * 500).Within(1e-9), "the widest band at a 500 nm middle");
        Assert.That(designer.ComponentDesignProperties["Efficiency"].Value, Is.EqualTo(fraction / (200.0 / 500)).Within(1e-9));
    }

    [Test]
    public void MissileSeeker_TakesItsBandFromTheMinAndMaxWavelength()
    {
        // The Warp Tech start's stock seeker values (designs/componentDesigns.json).
        Info.Data.Unlock("missile-electronics-suite");
        var blueprint = new ComponentDesignBlueprint
        {
            UniqueID = "phase3-seeker",
            Name = "Phase 3 seeker",
            TemplateId = "missile-electronics-suite",
            Properties = new[] { ("Antenna Size", 10.0), ("Min Detection Wavelength", 469.0), ("Max Detection Wavelength", 471.0), ("Guidance Type", 2.0) }
                .Select(p => new ComponentDesignBlueprint.Property { Key = p.Item1, Value = new Newtonsoft.Json.Linq.JValue(p.Item2) }).ToList(),
        };
        var seeker = ComponentDesignFromJson.Create(_player, Info.Data, blueprint).GetAttribute<SensorReceiverAtb>();
        Assert.That(seeker.RecevingWaveformCapabilty.WavelengthMin_nm, Is.EqualTo(469).Within(1e-9));
        Assert.That(seeker.RecevingWaveformCapabilty.WavelengthAverage_nm, Is.EqualTo(470).Within(1e-9));
        Assert.That(seeker.RecevingWaveformCapabilty.WavelengthMax_nm, Is.EqualTo(471).Within(1e-9));
    }
}
