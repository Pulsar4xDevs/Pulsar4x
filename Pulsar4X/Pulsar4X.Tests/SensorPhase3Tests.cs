using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Factories;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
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

    FactionInfoDB Info => _player.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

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
    public void ColonyHeat_AddsWhatInstallationsDraw_LifeSupport_TheRecipesFuel_TheGridLoss_AndThePlantsLoss()
    {
        var colony = Info.Colonies.First(c => c.IsValid);
        ColonyPowerProcessor.Recalc(colony);
        double before = SensorProfileTools.ColonyHeat_W(colony);
        IndustryTools.ConstructStuff(colony); // one daily pass: the lines burn their recipes' fuel, if any
        ColonyPowerProcessor.Recalc(colony);
        if (!colony.TryGetDataBlob<ColonyPowerDB>(out var grid)) throw new KeyNotFoundException(nameof(ColonyPowerDB));
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        double people = colonyInfoDB.Population.Values.Sum();
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
        bool IsLifeSupport(ColonyPowerConsumer c) => c.DesignId == ColonyPowerProcessor.LifeSupportLineId;
        double Draw_W(ColonyPowerConsumer c) => c.Draw_kW * grid.TierSatisfaction.GetValueOrDefault(c.Tier, 1) * 1000;

        double people_W = people * SensorProfileTools.ColonyPowerPerPerson_W;
        double lifeSupport_W = grid.Consumers.Where(IsLifeSupport).Sum(Draw_W);
        double draw_W = grid.Consumers.Sum(Draw_W);
        double fuel_W = industry.ProductionLines.Values.Sum(l => l.FuelUsedLastDay) * 1000 / 24;
        double gridLoss_W = draw_W * (1 / grid.GridEfficiency - 1);
        double heat = SensorProfileTools.ColonyHeat_W(colony);
        double plantLoss = heat - people_W - draw_W - fuel_W - gridLoss_W;
        TestContext.Out.WriteLine($"people {people:N0}: {people_W:E3} W; grid draw {draw_W:E3} W, of which life support {lifeSupport_W:E3} W; " +
                                  $"recipes' fuel {fuel_W:E3} W; grid loss {gridLoss_W:E3} W; plant loss {plantLoss:E3} W; " +
                                  $"total {heat:E3} W (before the first daily pass {before:E3} W)");
        foreach (var (id, line) in industry.ProductionLines.Where(l => l.Value.FuelUsedLastDay > 0))
            TestContext.Out.WriteLine($"  {line.Name}: {line.FuelUsedLastDay:N0} kWh fuel, {line.EnergyUsedLastDay:N0} kWh electricity " +
                                      $"({string.Join(", ", line.Jobs.Where(j => j.FuelPerPoint > 0).Select(j => j.Name))})");
        Assert.That(lifeSupport_W, Is.GreaterThan(0), "life support is counted again");
        Assert.That(draw_W, Is.GreaterThan(lifeSupport_W), "Earth's installations draw power");
        Assert.That(fuel_W, Is.GreaterThanOrEqualTo(0), "Earth runs no fuel-burning recipe at the start; BuildEnergyTests runs one");
        Assert.That(gridLoss_W, Is.GreaterThan(0), "the grid loses some of what it carries");
        Assert.That(plantLoss, Is.GreaterThan(0), "Earth's fuel plants lose heat");

        SensorProfileTools.SetColonyEmissions(colony);
        if (!colony.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var emitted = sensorProfileDB.EmittedEMSpectra;
        Assert.That(emitted.Max(e => e.Magnitude), Is.EqualTo(heat).Within(1e-9 * heat), "the IR waste heat");
        Assert.That(emitted.Single(e => e.WaveForm.WavelengthAverage_nm < 700).Magnitude,
            Is.EqualTo(SensorProfileTools.ColonyVisibleShare * heat).Within(1e-9 * heat), "city lights stay 1 %");
    }

    ComponentDesigner Designer(string templateId)
    {
        Info.Data.Unlock(templateId); // the missile seeker is locked at the Warp Tech start
        if (!_player.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        return new ComponentDesigner(Info.Data.ComponentTemplates[templateId], Info.Data, factionTechDB, "phase3-" + templateId);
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
        // The Warp Tech start has silicon (Electromagnetic Sensors) and the infrared detectors up to HgCdTe.
        var data = Info.Data;
        foreach (var id in new[] { "tech-detector-ingaas", "tech-detector-insb", "tech-detector-hgcdte" })
            Assert.That(data.Techs[id].Level, Is.EqualTo(1), id);
        Assert.That(Track(Designer("passive-sensor")), Is.EqualTo((300.0, 14_000.0)));
        Assert.That(Track(Designer("missile-electronics-suite")), Is.EqualTo((300.0, 14_000.0)));

        Assert.That(data.IsResearchable("tech-detector-uv"), Is.True);
        Assert.That(data.IsResearchable("tech-detector-bolometer"), Is.True, "HgCdTe opens Bolometers");
        Assert.That(data.IsResearchable("tech-detector-radio"), Is.True, "radio branches off Electromagnetic Sensors");

        data.IncrementTechLevel("tech-detector-uv");
        Assert.That(Track(Designer("passive-sensor")), Is.EqualTo((10.0, 14_000.0)));
        data.IncrementTechLevel("tech-detector-radio");
        Assert.That(Track(Designer("missile-electronics-suite")), Is.EqualTo((10.0, 1e12)));
    }

    static double Coverage(ComponentDesigner designer, double min_nm, double max_nm)
    {
        designer.ComponentDesignProperties["Min Detection Wavelength"].SetValueFromInput(min_nm);
        designer.ComponentDesignProperties["Max Detection Wavelength"].SetValueFromInput(max_nm);
        return designer.ComponentDesignProperties["Detector Coverage"].Value;
    }

    [Test]
    public void RadioWithoutBolometers_LeavesAGap_WhereABandCollectsNothing()
    {
        Info.Data.IncrementTechLevel("tech-detector-radio");
        var designer = Designer("passive-sensor");
        Assert.That(Coverage(designer, 7_000, 14_000), Is.EqualTo(1), "HgCdTe covers the long-wave infrared");
        Assert.That(Coverage(designer, 2e6, 4e6), Is.EqualTo(1), "radio covers millimetre waves");
        double fullEfficiency = designer.ComponentDesignProperties["Efficiency"].Value;

        Assert.That(Coverage(designer, 1e5, 2e5), Is.EqualTo(0), "100-200 µm: no detector");
        Assert.That(designer.ComponentDesignProperties["Efficiency"].Value, Is.LessThan(1e-5 * fullEfficiency), "blind in the gap");
        Assert.That(Coverage(designer, 6e5, 1.2e6), Is.EqualTo(0.2 / 0.6).Within(1e-9), "the radio part only");
        Assert.That(Coverage(designer, 10_000, 20_000), Is.EqualTo(0.4).Within(1e-9), "the HgCdTe part only");

        Info.Data.IncrementTechLevel("tech-detector-bolometer");
        Assert.That(Coverage(Designer("passive-sensor"), 1e5, 2e5), Is.EqualTo(1), "Bolometers close the gap");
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
