using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Sensor rework phase 2 (docs/plans/sensor-rework.md): a receiver picks up only the part of a signal inside its band,
/// sensitivity goes as 1 / antenna area, a ship's albedo comes from its armour, and a colony emits by its population and
/// power. One Warp Tech start for the fixture; the range test prints the table the plan quotes.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorPhase2Tests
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

    Entity Sun => SensorProfileTools.Illuminators(_sol).Single();

    SensorReceiverAtb Receiver(string designId) => Info.InternalComponentDesigns[designId].GetAttribute<SensorReceiverAtb>();

    static SensorReceiverAtb Optical() => new SensorReceiverAtb(500, 200, 1e-12, 1e-11, 1, 3600); // 400-600 nm

    static SensorReturnValues See(SensorReceiverAtb receiver, EMWaveForm waveForm, double flux) =>
        SensorTools.DetectonQuality(receiver, new Dictionary<EMWaveForm, double> { { waveForm, flux } });

    /// <summary>
    /// The furthest, m, <paramref name="receiver"/> picks up a source of <paramref name="power_W"/> in
    /// <paramref name="waveForm"/>, found by bisection on the real detection test (0 if not even at 1 m).
    /// </summary>
    static double Range(SensorReceiverAtb receiver, EMWaveForm waveForm, double power_W)
    {
        bool Seen(double d) => See(receiver, waveForm, power_W * SensorTools.AttenuationFactor(d)).SignalStrength_W > 0;
        if (!Seen(1))
            return 0;
        double near = 1, far = 1e15;
        for (int i = 0; i < 200; i++)
        {
            double mid = Math.Sqrt(near * far);
            if (Seen(mid))
                near = mid;
            else
                far = mid;
        }
        return near;
    }

    /// <summary>The furthest any one of a profile's entries is seen (reflections at full phase).</summary>
    static double Range(SensorReceiverAtb receiver, IEnumerable<EMData> entries) =>
        entries.Select(e => Range(receiver, e.WaveForm, e.Magnitude)).DefaultIfEmpty(0).Max();

    [Test]
    public void InBandShare_IsTheTrianglesAreaInsideTheBand()
    {
        var symmetric = new EMWaveForm(400, 500, 600);
        Assert.That(SensorTools.InBandShare(symmetric, 300, 700), Is.EqualTo(1).Within(1e-12));
        Assert.That(SensorTools.InBandShare(symmetric, 500, 700), Is.EqualTo(0.5).Within(1e-12));
        Assert.That(SensorTools.InBandShare(symmetric, 450, 550), Is.EqualTo(0.75).Within(1e-12));
        Assert.That(SensorTools.InBandShare(symmetric, 700, 900), Is.EqualTo(0));

        var lopsided = new EMWaveForm(0, 100, 400); // a quarter of the area left of the peak
        Assert.That(SensorTools.InBandShare(lopsided, 0, 100), Is.EqualTo(0.25).Within(1e-12));
        Assert.That(SensorTools.InBandShare(lopsided, 100, 1000), Is.EqualTo(0.75).Within(1e-12));
    }

    [Test]
    public void Waveband_AnOpticalSensorDoesNotSeeInfrared_HoweverBright()
    {
        var thermal = new EMWaveForm(9_000, 10_000, 11_000);
        Assert.That(See(Optical(), thermal, 1).SignalStrength_W, Is.EqualTo(0), "a 10 µm glow, a million times over threshold");

        var visible = new EMWaveForm(450, 500, 550);
        Assert.That(See(Optical(), visible, 2e-12).SignalStrength_W, Is.EqualTo(1e-12).Within(1e-15), "all in band, at the peak");
    }

    [Test]
    public void Waveband_OnlyTheInBandShareCounts_AndTheBandEdgesAreLessSensitive()
    {
        // Half of this signal is inside 400-600 nm. The overlap, 550-600, is centred at 575: three quarters of the way
        // from the receiver's peak (500) to its edge, so the threshold is three quarters of the way from best to worst.
        var halfIn = new EMWaveForm(550, 600, 650);
        Assert.That(SensorTools.InBandShare(halfIn, 400, 600), Is.EqualTo(0.5).Within(1e-12));
        double edgeThreshold = 1e-12 + (1e-11 - 1e-12) * 0.75;
        Assert.That(See(Optical(), halfIn, 1.99 * edgeThreshold).SignalStrength_W, Is.EqualTo(0));
        Assert.That(See(Optical(), halfIn, 2.01 * edgeThreshold).SignalStrength_W, Is.GreaterThan(0));
    }

    [Test]
    public void AntennaLaw_SensitivityFallsAsOneOverArea()
    {
        // Scanner 5,000 m², band 345-595 nm; S50 5.5 m², band 379-579 nm. Efficiency is tech bandwidth / (band / middle
        // wavelength) (phase 3), so the threshold ratio is the area ratio times the ratio of the fractional bands.
        double scanner = Receiver("default-design-passive-sensor").BestSensitivity_W;
        double s50 = Receiver("default-design-passive-sensor-s50").BestSensitivity_W;
        Assert.That(s50 / scanner, Is.EqualTo(5000 / 5.5 * (200.0 / 479) / (250.0 / 470)).Within(1e-6 * s50 / scanner));
    }

    [Test]
    public void Designer_SetsTheBandFromTheMinAndMaxWavelength()
    {
        var s50 = Receiver("default-design-passive-sensor-s50").RecevingWaveformCapabilty;
        Assert.That(s50.WavelengthMin_nm, Is.EqualTo(379).Within(1e-9));
        Assert.That(s50.WavelengthAverage_nm, Is.EqualTo(479).Within(1e-9));
        Assert.That(s50.WavelengthMax_nm, Is.EqualTo(579).Within(1e-9));
    }

    [Test]
    public void ShipAlbedo_ComesFromTheArmour()
    {
        foreach (var ship in _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == _player.Id))
        {
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            double expected = design.Armor.type?.Albedo ?? SensorProfileDB.DefaultReflectivity;
            if (!ship.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            Assert.That(sensorProfileDB.Reflectivity, Is.EqualTo(expected).Within(1e-6), design.Name);
        }

        Assert.That(_game.StartingGameData.Armor["stainless-steel-armor"].Albedo, Is.EqualTo(0.55f));
        Assert.That(_game.StartingGameData.Armor["plastic-armor"].Albedo, Is.LessThan(0.5f), "a darker composite");
    }

    [Test]
    public void ColonyEmissions_FollowPopulationAndPower_MostlyInfrared()
    {
        var colony = HomeColony;
        SensorProfileTools.SetColonyEmissions(colony);
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        double people = colonyInfoDB.Population.Values.Sum();
        double expected = SensorProfileTools.ColonyHeat_W(colony); // people plus installations (phase 3)

        if (!colony.TryGetDataBlob<SensorProfileDB>(out var colonySensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var emitted = colonySensorProfileDB.EmittedEMSpectra;
        Assert.That(emitted, Has.Count.EqualTo(3));
        var ir = emitted.Single(e => e.WaveForm.WavelengthAverage_nm > 5_000 && e.WaveForm.WavelengthAverage_nm < 20_000);
        var visible = emitted.Single(e => e.WaveForm.WavelengthAverage_nm < 700);
        var radio = emitted.Single(e => e.WaveForm.WavelengthAverage_nm > 1e6);
        Assert.That(ir.Magnitude, Is.EqualTo(expected).Within(1e-9 * expected));
        Assert.That(visible.Magnitude, Is.EqualTo(0.01 * expected).Within(1e-9 * expected));
        Assert.That(radio.Magnitude, Is.EqualTo(0.0001 * expected).Within(1e-9 * expected));

        // More people, more emission.
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        int species = info.Population.Keys.First();
        info.Population[species] += 1_000_000;
        SensorProfileTools.SetColonyEmissions(colony);
        if (!colony.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(sensorProfileDB.EmittedEMSpectra.Max(e => e.Magnitude),
            Is.EqualTo(expected + 1e6 * SensorProfileTools.ColonyPowerPerPerson_W).Within(1e-9 * expected));
        info.Population[species] -= 1_000_000;
        SensorProfileTools.SetColonyEmissions(colony);
    }

    [Test]
    public void Ranges_ScannerSeesARockAtAFewTenthsOfAnAu_TheS50IsTheSmallDefault()
    {
        var scanner = Receiver("default-design-passive-sensor");
        var s50 = Receiver("default-design-passive-sensor-s50");
        var thermal = Receiver("default-design-thermal-scanner"); // 7-14 µm, the Warp Tech start's HgCdTe scanner
        var t10 = Receiver("default-design-thermal-sensor-t10"); // 7-14 µm, 10 m², the ships' small IR sensor
        if (!Sun.TryGetDataBlob<SensorProfileDB>(out var sunSensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var sunWave = sunSensorProfileDB.EmittedEMSpectra[0].WaveForm;
        double flux1Au = SensorTools.SolarLuminosity_W * SensorTools.AttenuationFactor(Au);
        double rock_W = flux1Au * Math.PI * 500 * 500 * AsteroidFactory.DoomAlbedo;

        var ships = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == _player.Id).ToList();
        var hulls = ships.Select(s =>
        {
            if (!s.TryGetDataBlob<SensorProfileDB>(out var p)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            if (!s.TryGetDataBlob<ShipInfoDB>(out var sShipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            return (name: sShipInfoDB.Design.Name, watts: flux1Au * p.ReflectionCoefficent, emitted: p.EmittedEMSpectra);
        }).ToList();
        var bigHull = hulls.OrderByDescending(h => h.watts).First();
        var smallHull = hulls.OrderBy(h => h.watts).First();
        var loudest = hulls.OrderByDescending(h => Range(scanner, h.emitted)).First();

        SensorProfileTools.SetColonyEmissions(HomeColony);
        if (!HomeColony.TryGetDataBlob<SensorProfileDB>(out var homeColonySensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        var colony = homeColonySensorProfileDB.EmittedEMSpectra;

        // A 300 K hull with the fire-control reference cross section (300 m², a sphere of 1,200 m²), emissivity 0.9: what
        // a ship's skin would radiate once ships have IR signatures (phase 2b). Waveform as a colony's waste heat.
        double heatPeak = SensorTools.StarPeakWavelengthNm(300 - 273.15);
        var heatWave = new EMWaveForm(heatPeak * 0.5, heatPeak, heatPeak * 3);
        double hull300K_W = 0.9 * 5.670374e-8 * Math.Pow(300, 4) * 4 * 300;
        double millionColony_W = 1e6 * SensorProfileTools.ColonyPowerPerPerson_W;

        string Row(string what, double watts, Func<SensorReceiverAtb, double> range) =>
            $"| {what} | {watts:E2} W | {range(scanner) / Au:F4} AU | {range(s50) / 1000:N0} km | {range(thermal) / Au:F4} AU | {range(t10) / 1000:N0} km |";
        TestContext.Out.WriteLine($"scanner {scanner.BestSensitivity_W:E3} W/m², S50 {s50.BestSensitivity_W:E3} W/m², thermal {thermal.BestSensitivity_W:E3} W/m², T10 {t10.BestSensitivity_W:E3} W/m²");
        TestContext.Out.WriteLine(Row("1 km rock, albedo 0.1, 1 AU from the Sun, full phase", rock_W, r => Range(r, sunWave, rock_W)));
        TestContext.Out.WriteLine(Row($"largest hull ({bigHull.name}) by reflection", bigHull.watts, r => Range(r, sunWave, bigHull.watts)));
        TestContext.Out.WriteLine(Row($"smallest hull ({smallHull.name}) by reflection", smallHull.watts, r => Range(r, sunWave, smallHull.watts)));
        foreach (var h in hulls.Where(h => h.emitted.Count > 0).GroupBy(h => h.name).Select(g => g.First()))
            TestContext.Out.WriteLine(Row($"{h.name} emissions (strongest band)", h.emitted.Sum(e => e.Magnitude), r => Range(r, h.emitted)));
        foreach (var e in colony)
            TestContext.Out.WriteLine(Row($"home colony {e.WaveForm.WavelengthAverage_nm:G3} nm", e.Magnitude, r => Range(r, e.WaveForm, e.Magnitude)));
        TestContext.Out.WriteLine(Row("300 K hull, 1,200 m² of skin, emissivity 0.9", hull300K_W, r => Range(r, heatWave, hull300K_W)));
        TestContext.Out.WriteLine(Row("1,000,000-person colony, people only", millionColony_W, r => Range(r, heatWave, millionColony_W)));
        TestContext.Out.WriteLine($"loudest ship by emission: {loudest.name}");

        Assert.That(Range(scanner, sunWave, rock_W), Is.InRange(0.3 * Au, 0.5 * Au), "the scanner's reach for a 1 km rock");
        Assert.That(Range(s50, sunWave, rock_W), Is.LessThan(0.05 * Au), "the S50 is the small default sensor");
        Assert.That(Range(s50, sunWave, bigHull.watts), Is.GreaterThan(10_000_000), "but sees a hull past 10,000 km");
        Assert.That(colony.Max(e => Range(scanner, e.WaveForm, e.Magnitude)), Is.GreaterThan(0.01 * Au), "a colony is loud");
        var heat = colony.OrderByDescending(e => e.Magnitude).First();
        Assert.That(Range(thermal, heat.WaveForm, heat.Magnitude), Is.GreaterThan(colony.Max(e => Range(scanner, e.WaveForm, e.Magnitude))),
            "the thermal scanner hears a colony's waste heat further than the optical scanner sees its lights");
        // Sunlight follows Planck's curve now, which has an infrared tail past the old triangle's end at 1,079 nm, so the
        // thermal scanner sees a sunlit rock, but only close: far short of the optical scanner's reach.
        double thermalSun = Range(thermal, sunWave, rock_W);
        Assert.That(thermalSun, Is.GreaterThan(0), "the thermal scanner sees the infrared tail of sunlight");
        Assert.That(thermalSun, Is.LessThan(0.1 * Range(scanner, sunWave, rock_W)), "but only much closer than the optical scanner");
        Assert.That(Range(t10, heat.WaveForm, heat.Magnitude), Is.GreaterThan(Range(s50, heat.WaveForm, heat.Magnitude)),
            "the ships' T10 hears a colony that the optical S50 cannot");
        Assert.That(Range(t10, heatWave, hull300K_W), Is.InRange(1e7, 1e9), "and a warm hull at 10,000 to 1,000,000 km");
    }
}
