using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Beam optics (docs/plans/damage-beam-optics-notes.md): the diffraction spot over range, wavelength-dependent armour
/// reflectivity, and what they do to a hit in the simple engine.
/// </summary>
[TestFixture]
public class BeamOpticsTests
{
    const double Aperture = 0.5, Wavelength = 1000, Quality = 1.5;

    static double Spot(double rangeM, double apertureM = Aperture, double wavelengthNm = Wavelength, double m2 = Quality)
        => BeamOptics.SpotRadiusM(apertureM, wavelengthNm, m2, rangeM);

    [Test]
    public void Spot_GrowsWithRange_AndIsTheFarFieldThetaRAtLongRange()
    {
        double[] ranges = { 0, 1e2, 1e4, 1e6, 1e8 };
        var spots = ranges.Select(r => Spot(r)).ToArray();
        for (int i = 1; i < spots.Length; i++)
            Assert.That(spots[i], Is.GreaterThan(spots[i - 1]), $"range {ranges[i]}");

        double theta = 1.22 * Quality * Wavelength * 1e-9 / Aperture;
        Assert.That(BeamOptics.DivergenceHalfAngleRad(Aperture, Wavelength, Quality), Is.EqualTo(theta).Within(1e-18));
        Assert.That(Spot(1e8), Is.EqualTo(theta * 1e8).Within(1e-9 * theta * 1e8));
    }

    [Test]
    public void Spot_GrowsWithWavelength_ShrinksWithAperture_AndScalesWithM2()
    {
        const double range = 1e6;
        Assert.That(Spot(range, wavelengthNm: 10000), Is.GreaterThan(Spot(range, wavelengthNm: 1000)));
        Assert.That(Spot(range, wavelengthNm: 1000), Is.GreaterThan(Spot(range, wavelengthNm: 10)));
        Assert.That(Spot(range, apertureM: 2), Is.LessThan(Spot(range, apertureM: 0.5)));
        Assert.That(Spot(range, apertureM: 2) * 4, Is.EqualTo(Spot(range, apertureM: 0.5)).Within(1e-6).Percent, "far field: r ∝ 1 / D");
        Assert.That(Spot(range, m2: 3), Is.EqualTo(2 * Spot(range, m2: 1.5)).Within(1e-9).Percent, "r ∝ M²");
    }

    [Test]
    public void PointBlank_IsTheWaist_FiniteAndPositive()
    {
        double waist = 1.22 * Quality * Wavelength * 1e-9 * BeamOptics.FastestFocalRatio;
        Assert.That(BeamOptics.WaistRadiusM(Wavelength, Quality), Is.EqualTo(waist).Within(1e-18));
        foreach (double r in new[] { 0, -5, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.That(Spot(r), Is.EqualTo(waist), $"range {r}");
        Assert.That(waist, Is.GreaterThan(0));
    }

    [Test]
    public void InvalidInputs_UseSafeDefaults()
    {
        const double range = 1e5;
        foreach (double bad in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            Assert.That(Spot(range, apertureM: bad), Is.EqualTo(Spot(range, apertureM: BeamOptics.DefaultApertureM)), $"aperture {bad}");
            Assert.That(Spot(range, wavelengthNm: bad), Is.EqualTo(Spot(range, wavelengthNm: BeamOptics.DefaultWavelengthNm)), $"wavelength {bad}");
        }
        Assert.That(Spot(range, m2: 0.5), Is.EqualTo(Spot(range, m2: 1)), "M² below 1 is a perfect beam");
        Assert.That(Spot(range, m2: -3), Is.EqualTo(Spot(range, m2: 1)));
        Assert.That(Spot(range, m2: double.NaN), Is.EqualTo(Spot(range, m2: BeamOptics.DefaultBeamQualityM2)));
        Assert.That(Spot(range, m2: double.PositiveInfinity), Is.EqualTo(Spot(range, m2: BeamOptics.DefaultBeamQualityM2)));
        Assert.That(BeamOptics.SpotRadiusM(double.NaN, double.NaN, double.NaN, double.NaN), Is.GreaterThan(0).And.LessThan(double.PositiveInfinity));
    }

    [Test]
    public void Fluence_FallsAsTheSpotGrowsWithRange()
    {
        const double energy = 1e7;
        double near = BeamOptics.FluenceJm2(energy, Spot(1e3));
        double mid = BeamOptics.FluenceJm2(energy, Spot(1e5));
        double far = BeamOptics.FluenceJm2(energy, Spot(1e7));
        Assert.That(near, Is.GreaterThan(mid));
        Assert.That(mid, Is.GreaterThan(far));
        Assert.That(BeamOptics.FluenceJm2(energy, 1), Is.EqualTo(energy / Math.PI).Within(1e-9));
        Assert.That(BeamOptics.FluenceJm2(energy, 0), Is.EqualTo(0));
        Assert.That(BeamOptics.FluenceJm2(-1, 1), Is.EqualTo(0));
    }

    static MaterialProfile Mirror(double onsetNm = 200, double fullNm = 1000)
        => new("mirror", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6, 0.5, onsetNm, fullNm);

    [Test]
    public void Reflectivity_IRIsReflectedMoreThanVisibleThanUV_AndXRaysGoIn()
    {
        var m = Mirror();
        Assert.That(m.ReflectivityAt(10600), Is.EqualTo(0.6), "CO₂ infrared: the full value");
        Assert.That(m.ReflectivityAt(1000), Is.EqualTo(0.6), "the edge's top");
        Assert.That(m.ReflectivityAt(600), Is.EqualTo(0.3).Within(1e-12), "half way up the edge");
        Assert.That(m.ReflectivityAt(250), Is.LessThan(m.ReflectivityAt(600)).And.GreaterThan(0));
        Assert.That(m.ReflectivityAt(200), Is.EqualTo(0));
        Assert.That(m.ReflectivityAt(1), Is.EqualTo(0), "X-ray");
    }

    [Test]
    public void Reflectivity_WithoutAnEdge_IsTheScalarAtEveryWavelength()
    {
        var plain = new MaterialProfile("plain", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6);
        Assert.That(plain.HasReflectivityEdge, Is.False);
        foreach (double nm in new[] { 0.1, 1, 250, 700, 10600, 0, -1, double.NaN })
            Assert.That(plain.ReflectivityAt(nm), Is.EqualTo(0.6), $"{nm} nm");
        Assert.That((plain with { Reflectivity = 1.7 }).ReflectivityAt(700), Is.EqualTo(1));
        Assert.That((plain with { Reflectivity = -2 }).ReflectivityAt(700), Is.EqualTo(0));
        Assert.That(Mirror().ReflectivityAt(double.NaN), Is.EqualTo(0.6), "no usable wavelength: the scalar");
        Assert.That(Mirror(onsetNm: 1000).ReflectivityAt(999), Is.EqualTo(0), "a sharp edge does not divide by zero");
    }

    [Test]
    public void BasemodArmor_CarriesItsReflectivityEdge_IntoTheScene()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        var table = new Pulsar4X.Ships.Shapes.MaterialTable(store);
        var steel = DamageMaterials.ForArmor(store.Armor["stainless-steel-armor"], table);
        Assert.That(steel.HasReflectivityEdge, Is.True);
        Assert.That(steel.ReflectivityAt(10000), Is.EqualTo(0.6), "the handbook value is the full reflectivity");
        Assert.That(steel.ReflectivityAt(700), Is.LessThan(0.6).And.GreaterThan(0));
        Assert.That(steel.ReflectivityAt(10), Is.EqualTo(0));
        foreach (var armor in store.Armor.Values)
            Assert.That(DamageMaterials.ForArmor(armor, table).ReflectivityAt(100), Is.LessThan(DamageMaterials.ForArmor(armor, table).ReflectivityAt(10000)), armor.UniqueID);
    }

    // A 10 m plan: a 1 cm steel plate on the port side, then a 1000 kg part the beam reaches through it.
    static ShipScene Scene(MaterialProfile plate)
    {
        var parts = new MaterialProfile("parts", 2000, 700, 50, 1200, 200e6, 300e6, 100, 0.3);
        var blocks = new List<SceneBlock>
        {
            new("part", BlockShape.Rectangle, new Rect2d(-1, -1, 2, 2), "parts", BondKind.Bolted, BlockContents.Machinery, 1000),
            new("plate.port", BlockShape.Rectangle, new Rect2d(-5, 2 - 0.01, 10, 0.01), plate.Key, BondKind.Welded, BlockContents.Armor, 100, 0.01),
        };
        var outline = new[] { new Vec2d(5, 2), new Vec2d(-5, 2), new Vec2d(-5, -2), new Vec2d(5, -2) };
        return new ShipScene("beam-test", 1, "beam-test", new[] { plate, parts }, new[] { new SceneSlice("plan", 10, 4, 2, outline, blocks) }, 0.25);
    }

    static readonly ImpactGeometry FromPort = new("plan", new Vec3d(0, 100, 0), new Vec3d(0, -1, 0));

    static float PartHealth(ShipScene scene, BeamHit hit)
    {
        var engine = new SimpleDamageEngineFactory().Create(new DamageEngineContext(new Dictionary<string, string>(), 1));
        using var prepared = engine.PrepareScene(scene, null);
        var result = engine.Resolve(prepared, new DamageBatch("ship", 7, new DamageEvent[] { hit }, new DateTime(2050, 1, 1)), DamageBudget.Unlimited);
        return result.Components.FirstOrDefault(c => c.SlotId == "part")?.NewHealth ?? 1f;
    }

    [Test]
    public void SimpleEngine_TheRangeDependentSpot_DecidesWhetherTheBeamBurnsThrough()
    {
        var scene = Scene(Mirror() with { Reflectivity = 0 });
        double near = Spot(1e3), mid = Spot(3e4), far = Spot(1e5);
        Assume.That(near, Is.LessThan(0.01), "inside the engine's 1 cm floor");
        Assume.That(mid, Is.GreaterThan(0.05));
        float nearHealth = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, Wavelength, near));
        float midHealth = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, Wavelength, mid));
        float farHealth = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, Wavelength, far));
        Assert.That(nearHealth, Is.LessThan(midHealth), "a tight spot puts more energy through the plate");
        Assert.That(midHealth, Is.LessThan(1f), "still burns through at 30 km");
        Assert.That(farHealth, Is.EqualTo(1f), "at 100 km the spot is too wide to burn through 1 cm of steel");
        Assert.That(PartHealth(scene, new BeamHit(FromPort, 1e7, 1, Wavelength, double.NaN)), Is.EqualTo(nearHealth), "a NaN spot is the floor");
    }

    [Test]
    public void SimpleEngine_ShortWavelengthsCoupleIntoReflectiveArmor_LongOnesBounce()
    {
        var scene = Scene(Mirror());
        float infrared = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, 10600, 0.01));
        float visible = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, 600, 0.01));
        float xray = PartHealth(scene, new BeamHit(FromPort, 1e7, 1, 1, 0.01));
        Assert.That(xray, Is.LessThan(visible));
        Assert.That(visible, Is.LessThan(infrared));

        // Without an edge the plate reflects its scalar at every wavelength, as before.
        var plain = Scene(Mirror(0, 0));
        Assert.That(PartHealth(plain, new BeamHit(FromPort, 1e7, 1, 1, 0.01)), Is.EqualTo(PartHealth(plain, new BeamHit(FromPort, 1e7, 1, 10600, 0.01))));
        Assert.That(PartHealth(plain, new BeamHit(FromPort, 1e7, 1, 1, 0.01)), Is.EqualTo(infrared));
    }
}

/// <summary>A laser hit fired through <see cref="BeamWeaponProcessor"/> carries the spot for the firer-target range into <c>game.Damage</c>.</summary>
[TestFixture]
[NonParallelizable]
public class BeamOpticsGameTests
{
    const string RecorderId = "beam-optics-recorder";

    Game _game = null!;
    Entity _faction = null!;
    Entity _planet = null!;
    ShipDesign _design = null!;
    readonly List<DamageEvent> _seen = new();

    /// <summary>The simple engine, remembering every event it is asked to resolve.</summary>
    sealed class Recorder : IDamageEngineFactory, IDamageEngine
    {
        readonly IDamageEngine _inner = new SimpleDamageEngineFactory().Create(new DamageEngineContext(new Dictionary<string, string>(), 1));
        readonly List<DamageEvent> _seen;
        public Recorder(List<DamageEvent> seen) => _seen = seen;
        public DamageEngineInfo Info => SimpleDamageEngine.StaticInfo with { Id = RecorderId };
        public IDamageEngine Create(DamageEngineContext context) => this;
        public IDamageScene PrepareScene(ShipScene scene, ShipDamageState? prior) => _inner.PrepareScene(scene, prior);
        public ShipDamageState? CaptureState(IDamageScene scene) => null;
        public DamageResult Resolve(IDamageScene scene, DamageBatch batch, DamageBudget budget)
        {
            _seen.AddRange(batch.Events);
            return _inner.Resolve(scene, batch, budget) with { EngineId = RecorderId };
        }
    }

    [OneTimeSetUp]
    public void QuickstartGame()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.WarpTechStart");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        (_game, _faction) = (created!.Value.game, created.Value.faction);
        _game.Settings.EnforceSingleThread = true;
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = info.ShipDesigns.Values.Where(d => d.Components.Count >= 2).OrderByDescending(d => d.Components.Sum(c => c.count)).First();
        _planet = (_game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => c.FactionOwnerID == _faction.Id).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;
        _game.Damage.Registry.Register(new Recorder(_seen));
        _game.Settings.DamageEngineId = RecorderId;
        _game.Settings.UseSimpleForOutOfViewNpcCombat = false;
        _game.Damage.ResetEngines();
    }

    /// <summary>Fires one pulse from a ship <paramref name="rangeM"/> from a target and lands it; returns the hit game.Damage saw.</summary>
    BeamHit FireAndLand(double rangeM, double apertureM, double wavelengthNm, double m2, bool loseTheFirer = false)
    {
        _seen.Clear();
        var target = ShipFactory.CreateShip(_design, _faction, _planet, "Beam Target");
        var firer = ShipFactory.CreateShip(_design, _faction, _planet, "Beam Firer");
        var now = target.StarSysDateTime;
        var targetPos = WeaponUtils.PredictTargetPositionAndTime(0.0, now, target).pos;
        if (!firer.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        positionDB.AbsolutePosition = targetPos + new Vector3(rangeM, 0, 0);

        BeamWeaponProcessor.FireBeamWeapon(firer, target, true, 1e6, wavelengthNm, UniversalConstants.Units.SpeedOfLightInMetresPerSecond, 1, apertureM, m2);
        var beam = target.Manager!.GetAllDataBlobsOfType<BeamInfoDB>().Single(b => b.FiredBy == firer.Id);
        Assert.That(beam.WavelengthNm, Is.EqualTo(wavelengthNm));
        Assert.That(beam.ApertureM, Is.EqualTo(apertureM));
        Assert.That(beam.BeamQualityM2, Is.EqualTo(m2));
        if (loseTheFirer)
            beam.FiredBy = -1;
        beam.BeamState = BeamInfoDB.BeamStates.AtTarget;
        BeamWeaponProcessor.UpdateBeam(beam, 1);
        return _seen.OfType<BeamHit>().Single();
    }

    [Test]
    public void OnHit_SetsTheSpotFromTheFirerTargetRange()
    {
        foreach (double range in new[] { 1e4, 1e6 })
        {
            var hit = FireAndLand(range, 0.5, 1064, 1.5);
            Assert.That(hit.WavelengthNm, Is.EqualTo(1064));
            Assert.That(hit.BeamRadiusM, Is.EqualTo(BeamOptics.SpotRadiusM(0.5, 1064, 1.5, range)).Within(1e-6).Percent, $"range {range}");
        }
        Assert.That(FireAndLand(1e6, 2, 1064, 1.5).BeamRadiusM, Is.LessThan(FireAndLand(1e6, 0.5, 1064, 1.5).BeamRadiusM), "a wider aperture");
    }

    [Test]
    public void OnHit_WithNoFirer_UsesTheWaist()
    {
        var hit = FireAndLand(1e6, 0.5, 1064, 1.5, loseTheFirer: true);
        Assert.That(hit.BeamRadiusM, Is.EqualTo(BeamOptics.WaistRadiusM(1064, 1.5)));
    }

    [Test]
    public void LaserTemplate_PassesApertureAndBeamQualityToTheAttribute()
    {
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var laser = factionInfoDB.InternalComponentDesigns["default-design-laser-weapon"];
        Assert.That(laser.TryGetAttribute<GenericBeamWeaponAtb>(out var atb), Is.True);
        Assert.That(atb.ApertureM, Is.EqualTo(0.5));
        Assert.That(atb.BeamQualityM2, Is.EqualTo(1.5));
        Assert.That(atb.WaveLength, Is.EqualTo(1064));
    }
}
