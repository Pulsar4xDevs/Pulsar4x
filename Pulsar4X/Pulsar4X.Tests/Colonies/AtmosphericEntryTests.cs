using System;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Engine;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// A rock's fall through the air (docs/plans/colony-impact.md §4.2): a 5.5 km rock barely notices it, a 10 to 50 m stony rock
/// breaks up high and bursts in the air, the strength comes from the PartMat, and an airless body has no entry.
/// </summary>
[TestFixture]
public class AtmosphericEntryTests
{
    static readonly EntryAir Earth = EntryAir.Of(101325, 288.15, 9.81)!;

    static AtmosphericEntry Fall(double diameterM, double densityKgM3, double angleDeg, string material = "rock")
    {
        var data = Data();
        var e = AtmosphericEntry.Run(Earth, EntryRock.Of(data, material, diameterM, densityKgM3), 17000, angleDeg);
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"{diameterM} m {material} at {angleDeg} deg: strength {e.Rock.StrengthPa / 1e6:0.###} MPa, Q {e.Rock.AblationHeatJPerKg / 1e6:0.#} MJ/kg; top {Earth.TopM / 1000:0} km, {e.DurationS:0.0} s; ")
            + (e.BrokeUp ? FormattableString.Invariant($"breaks up at {e.BreakupAltitudeM / 1000:0.0} km ({e.BreakupSpeedMs / 1000:0.00} km/s); ") : "whole; ")
            + (e.AirBurst ? FormattableString.Invariant($"bursts at {e.EndAltitudeM / 1000:0.0} km") : "reaches the ground")
            + FormattableString.Invariant($" at {e.EndSpeedMs / 1000:0.000} km/s with {e.EndMassKg / e.EntryMassKg:P2} of its mass, {e.EndEnergyJ / e.EntryEnergyJ:P2} of its energy; swarm {e.EndDiameterM:0} m; peak heat {e.MaxHeatFluxWm2:0.#e0} W/m2"));
        return e;
    }

    static ModDataStore? _data;

    static ModDataStore Data()
    {
        if (_data != null)
            return _data;
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return _data = store;
    }

    [Test]
    public void TheAir_IsEarthLike_FromPressureTemperatureAndGravity()
    {
        Assert.That(Earth.SurfaceDensityKgM3, Is.EqualTo(1.225).Within(0.01));
        Assert.That(Earth.ScaleHeightM, Is.EqualTo(8430).Within(50));
        Assert.That(Earth.TopM, Is.InRange(110_000, 125_000));
        Assert.That(EntryAir.Of(0, 288, 9.81), Is.Null, "no air, no entry");
    }

    [Test]
    public void Strength_ComesFromThePartMat_AndFallsWithSize()
    {
        var data = Data();
        var mat = data.ParticleMaterials["rock"];
        var small = EntryRock.Of(data, "rock", 10, 2700);
        var big = EntryRock.Of(data, "rock", 5500, 2700);
        Assert.That(small.StrengthPa, Is.EqualTo(mat.TensileStrength * 1e6 * Math.Sqrt(0.1 / 10)).Within(1));
        Assert.That(big.StrengthPa, Is.LessThan(small.StrengthPa));
        Assert.That(EntryRock.Of(data, "iron", 10, 7874).StrengthPa, Is.GreaterThan(10 * small.StrengthPa), "iron is far stronger than stone");
        Assert.That(small.AblationHeatJPerKg, Is.InRange(5e6, 2e7));
    }

    [Test]
    public void Ellie_BarelyNoticesTheAir()
    {
        var e = Fall(5500, 2700, 45);
        Assert.That(e.AirBurst, Is.False);
        Assert.That(e.EndAltitudeM, Is.EqualTo(0));
        Assert.That(e.EndSpeedMs / e.EntrySpeedMs, Is.GreaterThan(0.995));
        Assert.That(e.EndMassKg / e.EntryMassKg, Is.GreaterThan(0.995));
    }

    [Test]
    public void SmallStonyRocks_BreakUpHigh_AndBurstInTheAir()
    {
        var ten = Fall(10, 2865, 45);
        var fifty = Fall(50, 2865, 45);
        var fiftyDown = Fall(50, 2865, 90);
        Fall(200, 2865, 90);
        Fall(10, 7874, 45, "iron");
        Assert.That(ten.BrokeUp && ten.AirBurst, Is.True);
        Assert.That(ten.EndAltitudeM, Is.GreaterThan(fifty.EndAltitudeM), "the smaller rock bursts higher");
        Assert.That(fifty.BrokeUp, Is.True);
        Assert.That(fifty.BreakupAltitudeM, Is.InRange(30_000, 80_000));
        Assert.That(fiftyDown.BrokeUp, Is.True);
        // Most of a 10 m rock's energy is gone before it nears the ground.
        Assert.That(ten.EndEnergyJ / ten.EntryEnergyJ, Is.LessThan(0.8));
    }

    [Test]
    public void TheSamples_RunFromTheTopToTheEnd_AndGlowWithTheHeat()
    {
        var e = Fall(50, 2865, 45);
        Assert.That(e.Samples[0].AltitudeM, Is.EqualTo(Earth.TopM).Within(1));
        Assert.That(e.Samples[^1].TimeS, Is.EqualTo(0));
        Assert.That(e.Samples[^1].PathM, Is.EqualTo(0));
        Assert.That(e.At(-1e9).AltitudeM, Is.EqualTo(e.Samples[0].AltitudeM));
        Assert.That(AtmosphericEntry.GlowOf(e.Samples[0].HeatFluxWm2), Is.LessThan(0.2), "faint at the top of the air");
        Assert.That(AtmosphericEntry.GlowOf(e.MaxHeatFluxWm2), Is.GreaterThan(0.7));
        for (int i = 1; i < e.Samples.Count; i++)
            Assert.That(e.Samples[i].TimeS, Is.GreaterThan(e.Samples[i - 1].TimeS));
    }

    /// <summary>The railgun template's slug drag coefficient (kinetics.json, "Drag Coefficient"), nose first.</summary>
    static double RailgunSlugDrag()
        => double.Parse(System.Linq.Enumerable.Single(Data().ComponentTemplates["railgun"].Properties, p => p.Name == "Drag Coefficient").PropertyFormula,
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// A 10 t tungsten rod from orbit (docs/plans/colony-impact.md §4.3; the bombardment autotest's 10.35 km/s at 23.9°): before, a
    /// sphere of its mass with a rock's drag (C_D 2); now a rod 0.3 m across flying nose first with the slug drag from the component
    /// data. The round goes the way the strike takes it: a <c>KineticHit</c> with its drag, then <c>ColonyImpact.RoundSpec</c>.
    /// </summary>
    [Test]
    public void ATungstenRod_NoseFirst_WithItsShapeDragFromTheData_KeepsMostOfItsEnergy()
    {
        var data = Data();
        double cd = RailgunSlugDrag();
        Assert.That(cd, Is.InRange(0.2, 0.6), "a nose-first slug, not a tumbling rock");
        const double mass = 10_000, speed = 10_350, angle = 23.9, tungsten = 19_300;
        double down = speed * Math.Sin(angle * Math.PI / 180), along = speed * Math.Cos(angle * Math.PI / 180);
        AtmosphericEntry FallOf(Pulsar4X.Colonies.Impact.ColonyImpactSpec spec, string what)
        {
            var rock = EntryRock.Of(data, spec.Material, spec.RockDiameterM, spec.DensityKgM3);
            if (spec.DragCoefficient > 0)
                rock = rock with { DragCoefficient = spec.DragCoefficient };
            var e = AtmosphericEntry.Run(Earth, rock, spec.SpeedMs, spec.AngleDeg);
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{what}: C_D {rock.DragCoefficient}, {spec.RockDiameterM:0.00} m front; {(e.AirBurst ? $"bursts at {e.EndAltitudeM / 1000:0.0} km" : "reaches the ground")} at {e.EndSpeedMs:0} m/s with {e.EndMassKg / e.EntryMassKg:P1} of its mass, {e.EndEnergyJ / 1e9:0.###} GJ ({e.EndEnergyJ / e.EntryEnergyJ:P1} of {e.EntryEnergyJ / 1e9:0} GJ, {e.EndEnergyJ / 4.184e9:0.###} t TNT)"));
            return e;
        }
        double sphereR = Math.Cbrt(3 * mass / (4 * Math.PI * tungsten));
        var sphere = FallOf(Pulsar4X.Colonies.Impact.ColonyImpact.RoundSpec(Pulsar4X.Weapons.GroundStrike.KineticRound(mass, down, along, "tungsten", sphereR, null), "sphere"), "before: sphere, rock drag");
        var rod = FallOf(Pulsar4X.Colonies.Impact.ColonyImpact.RoundSpec(Pulsar4X.Weapons.GroundStrike.KineticRound(mass, down, along, "tungsten", 0.15, null)
            with { DragCoefficient = cd }, "rod"), "now: rod 0.3 m nose first");

        // The stock railgun slug (15 mm tungsten, 3 calibres: 0.15 kg), arriving from low orbit at 10 km/s at 6 and 34 degrees.
        double slug = tungsten * Math.PI * 0.0075 * 0.0075 * 0.045;
        foreach (double a in new[] { 6.0, 34.0 })
        {
            double d = 10_000 * Math.Sin(a * Math.PI / 180), h = 10_000 * Math.Cos(a * Math.PI / 180);
            FallOf(Pulsar4X.Colonies.Impact.ColonyImpact.RoundSpec(Pulsar4X.Weapons.GroundStrike.KineticRound(slug, d, h, "tungsten", 0.0075, null), "slug"), $"stock slug at {a} deg, rock drag");
            FallOf(Pulsar4X.Colonies.Impact.ColonyImpact.RoundSpec(Pulsar4X.Weapons.GroundStrike.KineticRound(slug, d, h, "tungsten", 0.0075, null) with { DragCoefficient = cd }, "slug"), $"stock slug at {a} deg, nose first");
        }

        Assert.That(rod.EntryMassKg, Is.EqualTo(mass).Within(1), "the rod keeps its own mass");
        Assert.That(rod.AirBurst, Is.False);
        Assert.That(rod.EndEnergyJ, Is.GreaterThan(20 * sphere.EndEnergyJ), "a slim rod nose first loses far less to the air");
        Assert.That(rod.EndSpeedMs, Is.GreaterThan(5000));
    }

    /// <summary>
    /// Strike follow-ups 2, item 5: the fall is flown on a curved path. A slowed body (a 0.15 kg slug, a missile-sized steel body) turns
    /// towards the vertical, and the missile comes down well short of its straight entry line; a 5.5 km rock keeps its line; a fall stays cheap.
    /// </summary>
    [Test]
    public void TheFall_IsCurved_ASlowedBodyTurnsDown_AndARockKeepsItsLine()
    {
        var data = Data();
        var round = Earth with { BodyRadiusM = 6_371_000 };
        var slug = AtmosphericEntry.Run(round, EntryRock.Of(data, "tungsten", 0.015, 19_300) with { DragCoefficient = 0.3 }, 10_000, 34,
            19_300 * Math.PI * 0.0075 * 0.0075 * 0.045, null);
        var missile = AtmosphericEntry.Run(round, EntryRock.Of(data, "steel", 0.25, 2500) with { DragCoefficient = 0.5 }, 4_100, 20, 28, null);
        var ellie = AtmosphericEntry.Run(round, EntryRock.Of(data, "rock", 5500, 2700), 17_000, 45);
        foreach (var (what, e) in new[] { ("slug", slug), ("missile", missile), ("Ellie", ellie) })
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"{what}: in at {e.AngleDeg:0.#} deg, down at {e.EndAngleDeg:0.#} deg and {e.EndSpeedMs:0} m/s, {e.DownrangeM / 1000:0.#} km downrange (straight line {round.TopM / Math.Tan(e.AngleDeg * Math.PI / 180) / 1000:0.#} km), {e.DurationS:0} s"));
        foreach (var e in new[] { slug, missile })
            Assert.That(e.EndAngleDeg, Is.GreaterThan(70), "slowed to its terminal speed, it falls nearly straight down");
        // The slug slows low in the air, so its path bends late; the missile slows high up and comes down far short.
        Assert.That(missile.DownrangeM, Is.LessThan(0.85 * round.TopM / Math.Tan(missile.AngleDeg * Math.PI / 180)), "the missile comes down short of its straight entry line");
        Assert.That(ellie.EndAngleDeg, Is.EqualTo(45).Within(1.5), "a big fast rock keeps its line");
        Assert.That(ellie.DownrangeM, Is.EqualTo(round.TopM).Within(0.05 * round.TopM));
        for (int i = 1; i < slug.Samples.Count; i++)
            Assert.That(slug.Samples[i].DownrangeM, Is.LessThanOrEqualTo(slug.Samples[i - 1].DownrangeM));
        Assert.That(slug.Samples[0].DownrangeM, Is.EqualTo(slug.DownrangeM).Within(1));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 50; i++)
            AtmosphericEntry.Run(round, EntryRock.Of(data, "steel", 0.25, 2500) with { DragCoefficient = 0.5 }, 4_100, 20, 28, null);
        double ms = clock.Elapsed.TotalMilliseconds / 50;
        TestContext.Out.WriteLine(FormattableString.Invariant($"{ms:0.###} ms a fall"));
        Assert.That(ms, Is.LessThan(5), "a fall stays cheap");
    }

    /// <summary>The ground attack guidance reads the curved fall off a grid (<c>GroundAttackGuidance.AirPath</c>): close to flying it.</summary>
    [Test]
    public void TheGuidancesAirPath_ReadsTheCurvedFall_OffItsGrid()
    {
        var round = Earth with { BodyRadiusM = 6_371_000 };
        var body = EntryRock.Of(Data(), "steel", 0.25, 2500) with { DragCoefficient = 0.5 };
        var path = new Pulsar4X.Weapons.GroundAttackGuidance.AirPath(round, body, 28);
        foreach (var (v, a) in new[] { (4_130.0, 21.3), (6_610.0, 33.0), (2_020.0, 16.1) })
        {
            double flown = AtmosphericEntry.Run(round, body, v, a, 28, null).DownrangeM;
            TestContext.Out.WriteLine(FormattableString.Invariant($"{v} m/s at {a} deg: grid {path.DownrangeM(v, a) / 1000:0.00} km, flown {flown / 1000:0.00} km"));
            Assert.That(path.DownrangeM(v, a), Is.EqualTo(flown).Within(0.01 * flown));
        }
    }
}
