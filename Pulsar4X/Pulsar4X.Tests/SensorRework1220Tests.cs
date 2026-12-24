using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Sensor rework 1220 (docs/plans/sensor-rework.md, "As built (2026-12-20)"): the first planet scan by passive sensor,
/// ship IR and wavelength-dependent albedo, the contact identification ladder, beams, sweeps and EMCON, the designer's
/// star hook, and the phase 6 early-out and reflection cache. One Warp Tech start for the fixture.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorRework1220Tests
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

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);

    SensorReceiverAtb Receiver(string designId) => Info.InternalComponentDesigns[designId].GetAttribute<SensorReceiverAtb>();

    List<Entity> PlayerShips => _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == _player.Id).ToList();

    // ---- 1. first planet scan ----

    [Test]
    public void Receivers_KeepTheirAperture_AndResolveToTheDiffractionLimitOrTheFloor()
    {
        var s50 = Receiver("default-design-passive-sensor-s50");
        var scanner = Receiver("default-design-passive-sensor");
        Assert.That(s50.ApertureArea_m2, Is.EqualTo(5.5).Within(1e-9));
        Assert.That(scanner.ApertureArea_m2, Is.EqualTo(5000).Within(1e-9));

        double d = Math.Sqrt(4 * 5.5 / Math.PI);
        double diffraction = 1.22 * 479e-9 / d;
        Assert.That(SensorResolution.AngularResolution_rad(s50), Is.EqualTo(Math.Max(SensorResolution.PointingFloor_rad, diffraction)).Within(1e-12));
        Assert.That(SensorResolution.AngularResolution_rad(scanner), Is.EqualTo(SensorResolution.PointingFloor_rad), "the big scanner sits on the floor");
        // At 10 µm the same aperture is diffraction-limited, far coarser.
        Assert.That(SensorResolution.AngularResolution_rad(10_000, 5.5), Is.GreaterThan(4e-6));

        // A receiver made without an aperture (an older attribute, a seeker) falls back on its sensitivity.
        var bare = new SensorReceiverAtb(500, 200, 8e-13, 8e-12, 1, 3600);
        Assert.That(bare.EffectiveApertureArea_m2, Is.EqualTo(10).Within(1e-9));
        Assert.That(SensorResolution.ResolutionElements(s50, 50, 100_000e3), Is.EqualTo(50 / (100_000e3 * SensorResolution.AngularResolution_rad(s50))).Within(1e-9));
    }

    [Test]
    public void FirstPlanetScan_AShipNearLunaResolvesIt_OneTooFarCannot_AndTheScanOpensItForAColony()
    {
        var luna = Body("Luna");
        var s50 = Receiver("default-design-passive-sensor-s50");
        var stars = SensorProfileTools.Illuminators(_sol);
        if (!luna.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var lunaAt = positionDB.AbsolutePosition;
        if (!stars[0].TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
        var sunAt = positionDB2.AbsolutePosition;
        var sunward = Vector3.Normalise(sunAt - lunaAt);

        double gate = PlanetScan.GateRange_m(s50, luna);
        if (!luna.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(gate, Is.EqualTo(massVolumeDB.RadiusInM * 2 / (100 * SensorResolution.PointingFloor_rad)).Within(1e-6 * gate),
            "the S50 sits on the 2.5e-7 rad floor at 479 nm: Luna (3,474 km) passes n = 100 out to about 0.93 AU");

        var near = PlanetScan.Read(s50, luna, lunaAt + sunward * 50_000e3, stars);
        Assert.That(near.Detected && near.PassesGate, $"n {near.Elements:0}, strength {near.Strength_W}");
        var far = PlanetScan.Read(s50, luna, lunaAt - sunward * gate * 1.5, stars);
        Assert.That(far.PassesGate, Is.False, $"from 1.5 × the gate range only {far.Elements:0} elements");

        // A faction that has never surveyed Luna may found a colony there once a reading passes the gate.
        const int stranger = 987_654;
        if (!luna.TryGetDataBlob<GeoSurveyableDB>(out var geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
        Assert.That(GeoSurveyLevels.CanFoundColony(luna, stranger), Is.False);
        if (!luna.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(PlanetScan.Record(geo, stranger, systemBodyInfoDB, far, DateTime.Now), Is.False);
        Assert.That(GeoSurveyLevels.CanFoundColony(luna, stranger), Is.False);
        if (!luna.TryGetDataBlob<SystemBodyInfoDB>(out var lunaSystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        Assert.That(PlanetScan.Record(geo, stranger, lunaSystemBodyInfoDB, near, DateTime.Now), Is.True);
        Assert.That(GeoSurveyLevels.CanFoundColony(luna, stranger), Is.True);
        Assert.That(GeoSurveyLevels.GetLevel(geo, stranger), Is.EqualTo(0), "minerals stay with geo surveys: no L1 reveal");
        Assert.That(PlanetScan.RecordFor(luna, stranger)!.Fields.HasFlag(PlanetScanFields.BodyType));
        geo.SensorScans.Remove(stranger);
    }

    [Test]
    public void FirstPlanetScan_QualityAndBandFillTheLadder()
    {
        var gate = PlanetScan.GateElements;
        Assert.That(PlanetScan.FieldsFor(new PlanetScanReading(gate - 1, 1, 1, true, 0.1)), Is.EqualTo(PlanetScanFields.None), "under the gate");
        Assert.That(PlanetScan.FieldsFor(new PlanetScanReading(gate, 1, 0.1f, false, 1)), Is.EqualTo(PlanetScanFields.None));
        Assert.That(PlanetScan.FieldsFor(new PlanetScanReading(gate, 1, 0.3f, true, 1)), Is.EqualTo(PlanetScanFields.BodyType | PlanetScanFields.Temperature));
        var good = PlanetScan.FieldsFor(new PlanetScanReading(gate, 1, 0.9f, false, 1));
        Assert.That(good.HasFlag(PlanetScanFields.Gravity) && good.HasFlag(PlanetScanFields.Albedo) && !good.HasFlag(PlanetScanFields.Atmosphere), "a wide band: no atmosphere");
        Assert.That(PlanetScan.FieldsFor(new PlanetScanReading(gate, 1, 0.9f, false, 0.2)).HasFlag(PlanetScanFields.Atmosphere), "a narrow band reads it");
    }

    [Test]
    public void SurveyUi_ASensorScannedBodyCanBeColonised_AndTheTextSaysHowCloseToCome()
    {
        var unscanned = new GeoSurveyView(false, SensorElements: 12.3, SensorQuality: 0.8);
        Assert.That(GeoSurveyUi.CanFoundColony(unscanned), Is.False);
        Assert.That(GeoSurveyUi.SensorScanText(unscanned), Does.StartWith("Needs a sensor scan: best n = 12.3 of 100"));
        var scanned = unscanned with { SensorScanned = true, SensorKnown = "body type" };
        Assert.That(GeoSurveyUi.CanFoundColony(scanned), Is.True);
        Assert.That(GeoSurveyUi.SensorScanText(scanned), Is.EqualTo("Sensor-scanned: body type"));
        Assert.That(GeoSurveyUi.BuildTree(unscanned, new SurveyTreeColony(true, false, false)).Nodes.Single(n => n.Id == SurveyTreeIds.Colonize).State, Is.EqualTo(SurveyTreeNodeState.Locked));
        Assert.That(GeoSurveyUi.BuildTree(scanned, new SurveyTreeColony(true, false, false)).Nodes.Single(n => n.Id == SurveyTreeIds.Colonize).State, Is.EqualTo(SurveyTreeNodeState.Available));
    }

    // ---- 2. ship IR and albedo by wavelength ----

    [Test]
    public void ShipIr_APlumeFollowsTheThrottle_AndTheHullGlowsAt300K()
    {
        var ship = PlayerShips.First(s => (s.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB) ? sensorProfileDB : throw new KeyNotFoundException(nameof(SensorProfileDB))).EmittedEMSpectra.Any(e => e.Kind == EmissionKind.Drive));
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        Assert.That(EngineThrottle.Of(ship), Is.EqualTo(0), "the start fleet is coasting");
        var drive = profile.EmittedEMSpectra.First(e => e.Kind == EmissionKind.Drive);
        if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var at = shipPositionDB.AbsolutePosition;
        var listener = at + new Vector3(1e7, 0, 0);
        Assert.That(SensorTools.AttenuatedForDistance(profile, at, listener).ContainsKey(drive.WaveForm), Is.False, "coasting: no plume");

        var hull = profile.EmittedEMSpectra.Single(e => e.Kind == EmissionKind.Hull);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = shipMassVolumeDB.RadiusInM;
        Assert.That(hull.Magnitude, Is.EqualTo(0.9 * 5.670373e-8 * Math.Pow(300, 4) * 4 * Math.PI * r * r).Within(1e-6 * hull.Magnitude));
        Assert.That(hull.WaveForm.WavelengthAverage_nm, Is.EqualTo(9660).Within(1));
        Assert.That(hull.WaveForm.WavelengthMin_nm, Is.EqualTo(hull.WaveForm.WavelengthAverage_nm / 2).Within(1e-6), "blackbody-wide");

        // The T10 hears that coasting hull; an optical S50 does not.
        var flux = SensorTools.AttenuatedForDistance(profile, at, at + new Vector3(20_000e3, 0, 0));
        Assert.That(SensorTools.DetectonQuality(Receiver("default-design-thermal-sensor-t10"), flux).SignalStrength_W, Is.GreaterThan(0));
        Assert.That(SensorTools.DetectonQuality(Receiver("default-design-passive-sensor-s50"), new Dictionary<EMWaveForm, double> { { hull.WaveForm, flux[hull.WaveForm] } }).SignalStrength_W, Is.EqualTo(0));

        Assert.That(SensorTools.ReactorLoad(null), Is.EqualTo(1));
        Assert.That(SensorTools.DriveLoad(null), Is.EqualTo(1));
    }

    [Test]
    public void PlanetsGlowAsBlackbodies()
    {
        var mars = Body("Mars");
        var profile = new SensorProfileDB();
        if (!mars.TryGetDataBlob<SystemBodyInfoDB>(out var marsSystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        if (!mars.TryGetDataBlob<MassVolumeDB>(out var marsMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        SensorTools.PlanetEmmisionSig(profile, marsSystemBodyInfoDB, marsMassVolumeDB);
        var w = profile.EmittedEMSpectra.Single().WaveForm;
        Assert.That(w.WavelengthMin_nm, Is.EqualTo(w.WavelengthAverage_nm * 0.5).Within(1e-6));
        Assert.That(w.WavelengthMax_nm, Is.EqualTo(w.WavelengthAverage_nm * 3).Within(1e-6));
    }

    [Test]
    public void Albedo_ByWavelength_MetalReflectsRadar_PlasticDoesNot()
    {
        var steel = new ArmorBlueprint { Albedo = 0.55f, PhotonReflectivityPeak = 0.6f };
        var plastic = new ArmorBlueprint { Albedo = 0.3f, PhotonReflectivityPeak = 0.05f };
        var steelHull = new SensorProfileDB { Reflectivity = 0.55, AlbedoCurve = SensorProfileTools.AlbedoCurveFor(steel) };
        var plasticHull = new SensorProfileDB { Reflectivity = 0.3, AlbedoCurve = SensorProfileTools.AlbedoCurveFor(plastic) };

        Assert.That(steelHull.GetAlbedoAt(550), Is.EqualTo(0.55).Within(1e-6), "visible: the armour's albedo");
        Assert.That(steelHull.GetAlbedoAt(1e8), Is.EqualTo(0.95).Within(1e-6), "radar: metal");
        Assert.That(plasticHull.GetAlbedoAt(1e8), Is.EqualTo(0.3).Within(1e-6));
        Assert.That(plasticHull.GetAlbedoAt(10_000), Is.EqualTo(0.1).Within(1e-6), "polymers are dark in the IR");
        double mid = plasticHull.GetAlbedoAt(Math.Sqrt(550 * 10_000));
        Assert.That(mid, Is.EqualTo((0.3 + 0.1) / 2).Within(1e-6), "log-wavelength interpolation");
        Assert.That(new SensorProfileDB { Reflectivity = 0.42 }.GetAlbedoAt(1e8), Is.EqualTo(0.42), "no curve: the one number");

        foreach (var ship in PlayerShips)
        {
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
            var design = shipInfoDB.Design;
            if (!ship.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            if (design.Armor.type == null)
                continue;
            Assert.That(profile.AlbedoCurve, Is.Not.Null, design.Name);
            Assert.That(profile.GetAlbedoAt(550), Is.EqualTo(design.Armor.type.Albedo).Within(1e-6), design.Name);
        }
    }

    // ---- 3. identification ladder ----

    [Test]
    public void Ladder_NeedsQualityAndResolution_AStrongSignalStandsInForOneStep()
    {
        Assert.That(ContactIdentification.LevelFor(0.1, 100, 1e6), Is.EqualTo(ContactIdLevel.Blip), "badly matched band");
        Assert.That(ContactIdentification.LevelFor(0.9, 0.5, 2), Is.EqualTo(ContactIdLevel.Blip), "a point of light");
        Assert.That(ContactIdentification.LevelFor(0.9, 2, 2), Is.EqualTo(ContactIdLevel.Size));
        Assert.That(ContactIdentification.LevelFor(0.6, 5, 2), Is.EqualTo(ContactIdLevel.Class));
        Assert.That(ContactIdentification.LevelFor(0.6, 50, 2), Is.EqualTo(ContactIdLevel.Class), "quality caps it");
        Assert.That(ContactIdentification.LevelFor(0.9, 50, 2), Is.EqualTo(ContactIdLevel.Identified));
        Assert.That(ContactIdentification.LevelFor(0.9, 5, 500), Is.EqualTo(ContactIdLevel.Identified), "bright: one more step");

        Assert.That(ContactIdentification.RelativeError(0.9, 1000), Is.LessThan(ContactIdentification.RelativeError(0.3, 2)));
        Assert.That(ContactIdentification.Label(ContactIdLevel.Blip, "Ship", 40, "Frigate", "Rocinante"), Is.EqualTo("Unknown object"));
        Assert.That(ContactIdentification.Label(ContactIdLevel.Size, "Ship", 43, "Frigate", "Rocinante"), Is.EqualTo("Object, ~43 m"));
        Assert.That(ContactIdentification.Label(ContactIdLevel.Class, "Ship", 43, "Frigate", "Rocinante"), Is.EqualTo("Ship, Frigate class"));
        Assert.That(ContactIdentification.Label(ContactIdLevel.Identified, "Ship", 43, "Frigate", "Rocinante"), Is.EqualTo("Rocinante"));
    }

    [Test]
    public void Ladder_KeepsItsBestLevel_AndRangeComesFromAnEchoOrASecondScanner()
    {
        var info = new SensorInfoDB();
        var t = new DateTime(2100, 1, 1);
        info.Observe(new SensorReturnValues { SignalQuality = new PercentValue(0.9f), ResolutionElements = 50, SignalToNoise = 3 }, 1, t);
        Assert.That(info.IdLevel, Is.EqualTo(ContactIdLevel.Identified));
        Assert.That(info.RangeKnown, Is.False, "one weak passive scanner: a bearing");
        info.Observe(new SensorReturnValues { SignalQuality = new PercentValue(0.1f), ResolutionElements = 0.1, SignalToNoise = 1.1 }, 1, t.AddHours(1));
        Assert.That(info.IdLevel, Is.EqualTo(ContactIdLevel.Identified), "a weak scan does not undo it");
        info.Observe(new SensorReturnValues { SignalQuality = new PercentValue(0.5f), SignalToNoise = 2 }, 2, t.AddHours(1.5));
        Assert.That(info.RangeKnown, Is.True, "a second scanner within the hour: triangulated");

        var echo = new SensorInfoDB();
        echo.Observe(new SensorReturnValues { SignalToNoise = 2, EchoRanged = true }, 1, t);
        Assert.That(echo.RangeKnown, Is.True);
        Assert.That(echo.RangeError, Is.LessThan(new SensorInfoDB().RangeError));

        Assert.That(SensorScan.ContactHold(3600), Is.EqualTo(TimeSpan.FromSeconds(5400)), "one missed hourly scan is held");
    }

    [Test]
    public void ContactPanel_SaysBearingOnly_AndTheEstimatesWithTheirErrors()
    {
        var view = new ContactView(ContactIdLevelView.Size, "Object, ~40 m", 0.5, 4, 2, false, 0.5, 0.3) { MassEstimateKg = 2e6, MassErrorKg = 6e5, PaintingUs = true };
        var lines = SensorContactPanel.Lines(view);
        Assert.That(lines[0], Is.EqualTo("Contact: Object, ~40 m"));
        Assert.That(lines.Any(l => l.StartsWith("Bearing only")));
        Assert.That(lines.Any(l => l == "Mass ~2,000 t ± 600 t"));
        Assert.That(lines.Last(), Does.StartWith("Painting us"));

        var sensor = new SensorV(400, 500, 600, 1e-12, 1e-11);
        Assert.That(SensorTriangleLayout.Threshold(sensor, 500), Is.EqualTo(1e-12));
        Assert.That(SensorTriangleLayout.Threshold(sensor, 600), Is.EqualTo(1e-11).Within(1e-24));
        Assert.That(double.IsPositiveInfinity(SensorTriangleLayout.Threshold(sensor, 700)));
        var layout = new SensorTriangleLayout(sensor, new[] { new SpectrumTriangle(300, 500, 900, 1e-9) });
        Assert.That(layout.X(300), Is.InRange(0, 0.5));
        Assert.That(layout.Y(1e-9), Is.GreaterThan(layout.Y(1e-12)));
    }

    [Test]
    public void TriangleView_PointingAtATriangle_FindsIt_TheSmallOneInsideABigOneToo()
    {
        var signals = new[] { new SpectrumTriangle(300, 1000, 20000, 1e-6), new SpectrumTriangle(900, 1000, 1200, 1e-11), new SpectrumTriangle(30000, 40000, 60000, 1e-9) };
        var layout = new SensorTriangleLayout(null, signals);
        Assert.That(layout.SignalAt(signals, layout.X(1000), layout.Y(1e-8)), Is.EqualTo(0), "above the small one, inside the big one");
        Assert.That(layout.SignalAt(signals, layout.X(1000), layout.Y(5e-12)), Is.EqualTo(1), "inside both: the small one");
        Assert.That(layout.SignalAt(signals, layout.X(40000), layout.Y(1e-10)), Is.EqualTo(2));
        Assert.That(layout.SignalAt(signals, layout.X(25000), 0.1), Is.EqualTo(-1), "between two");
        Assert.That(layout.SignalAt(signals, layout.X(1000), 1), Is.EqualTo(-1), "above them all");
    }

    [Test]
    public void SensorDesigner_EveryTriangleHasARowOfTheSameName_SoHoveringOneLightsTheOther()
    {
        var star = SensorDesignPreview.Presets[0];
        var (_, names) = SensorDesignPreview.TrianglesAt(star, 1e8);
        var rows = SensorDesignPreview.Rows(Body("Earth"), _player.Id, new SensorReceiverAtb(550, 300, 1e-12, 1e-11, 1, 60), star);
        Assert.That(names, Is.Not.Empty);
        Assert.That(names, Is.Unique);
        Assert.That(names, Is.SubsetOf(rows.Select(r => r.Label)));
    }

    // ---- 4. beams, sweeps and EMCON ----

    [Test]
    public void Beams_APointedTorchIsHeardInItsBeam_AndOnlyItsSidelobesOutside()
    {
        var band = new EMWaveForm(1000, 1064, 1128);
        var sweep = new EMData { WaveForm = band, Magnitude = 1 };
        var pointed = new EMData { WaveForm = band, Magnitude = 1, BeamAxis = new Vector3(1, 0, 0), BeamHalfAngle_rad = 0.01, SidelobeShare = ActiveSensorMath.SidelobeShare };
        var here = Vector3.Zero;
        Assert.That(SensorTools.BeamShare(sweep, here, new Vector3(0, 1e6, 0)), Is.EqualTo(1));
        Assert.That(SensorTools.BeamShare(pointed, here, new Vector3(1e6, 1e3, 0)), Is.EqualTo(1), "in the beam");
        Assert.That(SensorTools.BeamShare(pointed, here, new Vector3(0, 1e6, 0)), Is.EqualTo(0.02), "off axis: sidelobes");

        Assert.That(ActiveSensorMath.SweepPointings(1e-4), Is.EqualTo(4 * Math.PI / 1e-4).Within(1e-6));
        Assert.That(ActiveSensorMath.SweepDwell_s(3600, 1e-4), Is.EqualTo(3600 * 1e-4 / (4 * Math.PI)).Within(1e-9));
        Assert.That(ActiveSensorMath.PointedGain(1e-6), Is.EqualTo(ActiveSensorMath.MaxPointedGain));
        Assert.That(ActiveSensorMath.PointedGain(4 * Math.PI), Is.EqualTo(1));
        Assert.That(SensorScan.InCone(new Vector3(1, 0.001, 0), new Vector3(1, 0, 0), 0.01));
        Assert.That(SensorScan.InCone(new Vector3(0, 1, 0), new Vector3(1, 0, 0), 0.01), Is.False);
    }

    [Test]
    public void Beams_ALockPointsAtTheTarget_AndAGoneTargetFallsBackToASweep()
    {
        var ships = PlayerShips;
        var receiver = new SensorReceiverAtb(1064, 20, 1e-12, 1e-11, 1, 60, 1000, 1e-6, 1e6, 1);
        var state = (SensorReceiverAbility)Activator.CreateInstance(typeof(SensorReceiverAbility), true)!;
        state.Pointing = SensorPointing.Lock;
        state.LockTargetId = ships[1].Id;
        if (!ships[0].TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var here = positionDB.AbsolutePosition;
        var (axis, half, gain) = SensorScan.Aim(_sol, state, receiver, here);
        Assert.That(axis, Is.Not.Null);
        Assert.That(half, Is.EqualTo(ActiveSensorMath.BeamHalfAngle_rad(1e-6)).Within(1e-12));
        Assert.That(gain, Is.EqualTo(ActiveSensorMath.PointedGain(1e-6)));
        state.LockTargetId = -5;
        Assert.That(SensorScan.Aim(_sol, state, receiver, here).axis, Is.Null);
    }

    [Test]
    public void Emcon_PassiveOnlyDarkensSensorTorches_SilentDarkensFireControls_AndAFleetSetsItsShips()
    {
        var ship = PlayerShips[0];
        SensorTools.SetTorch(ship, "fire-control-x", new EMWaveForm(1000, 1064, 1128), 100, 1e-6);
        Assert.That(Emcon.AllowsSensorTorch(ship) && Emcon.AllowsFireControlTorch(ship));
        Emcon.Set(ship, EmconLevel.PassiveOnly);
        Assert.That(Emcon.AllowsSensorTorch(ship), Is.False);
        Assert.That(Emcon.AllowsFireControlTorch(ship), Is.True);
        Assert.That(SensorTools.TorchIsOn(ship, "fire-control-x"), "PassiveOnly keeps the fire control's torch");
        Emcon.Set(ship, EmconLevel.Silent);
        Assert.That(SensorTools.TorchIsOn(ship, "fire-control-x"), Is.False);
        Emcon.Set(ship, EmconLevel.Active);

        var fleet = _sol.GetAllEntitiesWithDataBlob<Pulsar4X.Fleets.FleetDB>()
            .FirstOrDefault(f => f.FactionOwnerID == _player.Id && (f.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetDB) ? fleetDB : throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB))).Children.Any(c => c.HasDataBlob<ShipInfoDB>()));
        if (fleet != null)
        {
            if (!fleet.TryGetDataBlob<Pulsar4X.Fleets.FleetDB>(out var fleetFleetDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Fleets.FleetDB));
            var members = fleetFleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>()).ToList();
            Assert.That(Emcon.Set(fleet, EmconLevel.Silent), Is.GreaterThanOrEqualTo(members.Count));
            Assert.That(members.All(m => Emcon.LevelOf(m) == EmconLevel.Silent));
            Emcon.Set(fleet, EmconLevel.Active);
        }
    }

    [Test]
    public void BeingPainted_ATorchInItsBeamIsReported_OffAxisItIsNot_AndAShipSetToGoesDark()
    {
        var ships = PlayerShips;
        var painter = ships[0];
        var painted = ships[1];
        if (!painted.TryGetDataBlob<PositionDB>(out var paintedPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var here = paintedPositionDB.AbsolutePosition;
        if (!painter.TryGetDataBlob<PositionDB>(out var painterPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var there = painterPositionDB.AbsolutePosition;
        var listener = new SensorReceiverAtb(1064, 128, 1e-12, 1e-11, 1, 3600);
        double range = Math.Max(1e6, (here - there).Length());
        // A torch whose main beam is 100 x the listener's threshold there, and whose sidelobes (2 %) are under it.
        double eirp = 100 * 1e-12 * 4 * Math.PI * range * range;
        double beam = 1e-6;
        double torch = eirp * beam / (4 * Math.PI);
        SensorTools.SetTorch(painter, "paint", new EMWaveForm(1000, 1064, 1128), torch, beam, here - there, 0.01);
        Assert.That(Emcon.IsPaintedBy(listener, here, painter, there), Is.True);
        SensorTools.SetTorch(painter, "paint", new EMWaveForm(1000, 1064, 1128), torch, beam, there - here, 0.01);
        Assert.That(Emcon.IsPaintedBy(listener, here, painter, there), Is.False, "pointed away: sidelobes only");
        SensorTools.ClearTorch(painter, "paint");

        painted.SetDataBlob(new EmconDB { GoDarkWhenPainted = true });
        Emcon.NotePainted(painted, painter, _game.TimePulse.GameGlobalDateTime);
        if (!painted.TryGetDataBlob<EmconDB>(out var db)) throw new KeyNotFoundException(nameof(EmconDB));
        Assert.That(db.LastPaintedBy, Is.EqualTo(painter.Id));
        Assert.That(db.Level, Is.EqualTo(EmconLevel.PassiveOnly));
        db.Level = EmconLevel.Active;
    }

    // ---- 5. designer star hook ----

    [Test]
    public void Designer_SensorRangesUnderThePreviewedStar_MatchTheScansDetection()
    {
        var scanner = Receiver("default-design-passive-sensor");
        var earth = Body("Earth");
        var rows = SensorDesignPreview.Rows(earth, _player.Id, scanner);
        Assert.That(rows.Select(r => r.Label), Does.Contain("1 km rock (albedo 0.1)").And.Contain("300 m² hull (albedo 0.5)")
            .And.Contain("1,000-person colony lights").And.Contain("1 MW drive plume").And.Some.StartsWith("First scan of"));

        var star = SensorDesignPreview.StarFor(earth, _player.Id)!;
        Assert.That(star.Flux_Wm2, Is.InRange(1300, 1420), "the Sun at Earth");
        var rock = SensorDesignPreview.Targets(star)[0];
        double range = SensorDesignPreview.DetectionRange_m(scanner, rock.Power_W);
        Assert.That(range / Au, Is.InRange(0.3, 0.5), "the plan's 0.39 AU");
        Assert.That(SensorDesignPreview.Detects(scanner, rock.Power_W, range * 0.99), Is.True);
        Assert.That(SensorDesignPreview.Detects(scanner, rock.Power_W, range * 1.01), Is.False);

        // An optical design sees less of a red dwarf's light at the same flux.
        var g2 = SensorDesignPreview.Targets(SensorDesignPreview.Presets[0])[0];
        var m5 = SensorDesignPreview.Targets(SensorDesignPreview.Presets[1])[0];
        Assert.That(SensorDesignPreview.DetectionRange_m(scanner, m5.Power_W), Is.LessThan(SensorDesignPreview.DetectionRange_m(scanner, g2.Power_W)));

        var active = new SensorReceiverAtb(1064, 20, 1e-12, 1e-11, 1, 60, 1e6, 1e-4, 1e6, 1);
        Assert.That(SensorDesignPreview.EchoRange_m(active, 150), Is.EqualTo(ActiveSensorMath.EchoRange_m(1e6, 1e-4, 150, 1e6, 1e-12)).Within(0.001 * SensorDesignPreview.EchoRange_m(active, 150)));
    }

    [Test]
    public void Designer_PassiveSensorTemplate_ShowsPreviewAt_AndTuneButtonsCentreTheBand()
    {
        if (!_player.TryGetDataBlob<FactionTechDB>(out var factionTechDB)) throw new KeyNotFoundException(nameof(FactionTechDB));
        var designer = new ComponentDesigner(Info.Data.ComponentTemplates["passive-sensor"], Info.Data, factionTechDB);
        Assert.That(TargetBodyPreview.IsBodyDependent(designer), Is.True);
        var rows = TargetBodyPreview.Rows(designer, Body("Earth"), _player.Id);
        Assert.That(rows.Any(r => r.Label == "1 km rock (albedo 0.1)"));

        var (min, max) = SensorDesignPreview.TuneBand(1000, 1, 300, 14_000);
        Assert.That((min + max) / 2, Is.EqualTo(1000).Within(1e-9));
        Assert.That(max - min, Is.EqualTo(1000).Within(1e-9));
        var (lo, hi) = SensorDesignPreview.TuneBand(400, 1, 300, 14_000);
        Assert.That(lo, Is.EqualTo(300));
        Assert.That(hi - lo, Is.EqualTo(400).Within(1e-9), "shifted onto the track, not shrunk");
        Assert.That(SensorDesignPreview.ThermalPeak_nm(null), Is.EqualTo(2898).Within(1e-9));
        Assert.That(SensorDesignPreview.ThermalPeak_nm(Body("Earth")), Is.InRange(9000, 11000));
    }

    // ---- 6. performance ----

    [Test]
    public void EarlyOut_GivesTheSameDetectionsAsTheFullScan_AndSkipsTheFaintTargets()
    {
        var targets = _sol.GetAllEntitiesWithDataBlob<SensorProfileDB>();
        var scanners = _sol.GetAllEntitiesWithDataBlob<SensorAbilityDB>().Where(e => e.FactionOwnerID == _player.Id).ToList();
        Assert.That(scanners, Is.Not.Empty);
        int skipped = 0, pairs = 0;
        foreach (var scanner in scanners)
        {
            var here = SensorScan.ScannerPosition(scanner)!.Value;
            if (!scanner.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
            foreach (var receiver in sensorAbilityDB.InstanceAtributes)
            {
                SensorTools.EnableEarlyOut = false;
                var full = SensorTools.GetDetectedEntites(receiver, here, targets, _game.TimePulse.GameGlobalDateTime, _player.Id);
                SensorTools.EnableEarlyOut = true;
                var fast = SensorTools.GetDetectedEntites(receiver, here, targets, _game.TimePulse.GameGlobalDateTime, _player.Id);
                for (int i = 0; i < targets.Count; i++)
                {
                    Assert.That(fast[i].SignalStrength_W, Is.EqualTo(full[i].SignalStrength_W), "no false negatives");
                    if (targets[i].FactionOwnerID == _player.Id || !targets[i].HasDataBlob<PositionDB>())
                        continue;
                    pairs++;
                    if (!targets[i].TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                    double range = (positionDB.AbsolutePosition - here).Length();
                    if (!targets[i].TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
                    if (SensorTools.CannotDetect(receiver, sensorProfileDB, range))
                    {
                        skipped++;
                        Assert.That(full[i].SignalStrength_W, Is.EqualTo(0));
                    }
                }
            }
        }
        SensorTools.EnableEarlyOut = true;
        Assert.That(skipped, Is.GreaterThan(0), $"of {pairs} pairs none was skipped");
    }

    [Test]
    public void ReflectionPass_SkipsAnEntityThatHasNotMoved_AndRedoesOneThatHas()
    {
        var stars = SensorProfileTools.Illuminators(_sol);
        var ship = PlayerShips[0];
        if (!ship.TryGetDataBlob<SensorProfileDB>(out var profile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
        if (!ship.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        var t0 = new DateTime(2200, 1, 1);
        SensorProfileTools.UpdateReflectionProfile(profile, stars, t0);
        double peak = profile.PeakReflected_W;
        Assert.That(peak, Is.EqualTo(profile.ReflectedEMSpectra.Sum(e => e.Magnitude)).Within(1e-9 * Math.Max(1, peak)));
        Assert.That(SensorProfileTools.NeedsReflectionUpdate(profile, position, stars), Is.False);

        SensorProfileTools.UpdateReflectionProfile(profile, stars, t0.AddHours(1), force: false);
        Assert.That(profile.LastDatetimeOfReflectionSet, Is.EqualTo(t0), "unchanged: skipped");

        // As if it had moved 1 % further from the star.
        profile.LastStarDistances![0] *= 0.99;
        Assert.That(SensorProfileTools.NeedsReflectionUpdate(profile, position, stars), Is.True);
        SensorProfileTools.UpdateReflectionProfile(profile, stars, t0.AddHours(2), force: false);
        Assert.That(profile.LastDatetimeOfReflectionSet, Is.EqualTo(t0.AddHours(2)), "moved: redone");

        // A changed albedo is a change too.
        var keep = profile.Reflectivity;
        profile.Reflectivity = keep * 0.5;
        Assert.That(SensorProfileTools.NeedsReflectionUpdate(profile, position, stars), Is.True);
        profile.Reflectivity = keep;
        SensorProfileTools.UpdateReflectionProfile(profile, stars, t0.AddHours(3));
    }

    [Test]
    public void Scan_MakesContactsWithTheirLadder_AndRecordsBodiesItResolves()
    {
        var colony = HomeColony;
        new SensorScan().ProcessEntity(colony, _game.TimePulse.GameGlobalDateTime);
        var contacts = _sol.GetSensorContacts(_player.Id).GetAllContacts();
        Assert.That(contacts, Is.Not.Empty);
        Assert.That(contacts.All(c => c.SensorInfo.LatestDetectionQuality.SignalStrength_W > 0 || c.SensorInfo.LastDetection < _game.TimePulse.GameGlobalDateTime));
        Assert.That(contacts.Any(c => c.SensorInfo.BestSignalToNoise >= 1));
    }
}
