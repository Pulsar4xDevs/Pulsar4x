using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Colonies.Impact;
using Pulsar4X.Damage;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests.Colonies;

/// <summary>
/// The impact cinematic's timing (docs/plans/colony-impact.md §4.1): fronts reach a place at a time that fits its distance, each
/// colony cell changes when the front of its cause gets there, the whole runs at most a minute (a colony hit 10 to 20 s), the follow
/// camera keeps the front in view, it is the same every time, and it changes no damage.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ImpactCinematicTests
{
    Game _game = null!;
    Entity _colony = null!;
    ImpactCinematic _ellie = null!;

    [OneTimeSetUp]
    public void Setup()
    {
        (_game, _colony) = ColonyImpactTests.Quickstart();
        _ellie = Ellie();
    }

    static ImpactCinematic Ellie()
    {
        var created = DoomImpactStart.Create();
        created.Game.Settings.EnforceSingleThread = true;
        var rock = created.System.GetAllDataBlobsOfType<DoomAsteroid.DoomsdayAsteroidDB>().Single().OwningEntity!;
        return DoomAsteroidStrike.Run(rock)!.Cinematic!;
    }

    /// <summary>The cinematic of a rock on the colony's centre, nothing written back to the colony.</summary>
    /// <remarks>Through Earth's air a 50 m rock bursts about 7 km up; a 200 m one reaches the ground and digs a crater.</remarks>
    ImpactCinematic Hit(double diameterM, bool capture = true)
    {
        var o = ColonyImpact.Run(_colony, new ColonyImpactSpec($"{diameterM} m test rock", diameterM, 17000, 0, 0), new ColonyImpactOptions { Apply = false, CaptureReplay = capture });
        return _game.Damage.Replays.Snapshot().Single(r => r.Sequence == o.ReplaySequence).Cinematic!;
    }

    static void Describe(ImpactCinematic c)
    {
        TestContext.Out.WriteLine(FormattableString.Invariant($"{c.Title}: {c.Scale}, {c.TotalS:0.0} s; crater {c.TransientRadiusM:0} -> {c.FinalRadiusM:0} m in {c.CraterFormS:0.0} + {c.CraterCollapseS:0.0} s; fireball {c.FireballRadiusM:0} m, pulse {c.ThermalPulseS:0.000} s; fade: blast {c.BlastFadeRadiusM / 1000:0} km, ejecta {c.EjectaFadeRadiusM / 1000:0} km; camera {c.CloseM / 1000:0.#} .. {c.FarM / 1000:0} km (start {c.StartM / 1000:0} km)"));
        foreach (var p in c.Phases)
            TestContext.Out.WriteLine(FormattableString.Invariant($"   {p.Name}: real {ImpactCinematic.ClockText(p.RealStartS)} .. {ImpactCinematic.ClockText(p.RealEndS)}, playback {p.PlayStartS:0.0} .. {p.PlayEndS:0.0} s"));
        foreach (var g in c.Sites.Where(s => s.Damaged).GroupBy(s => s.Colony))
        {
            var first = g.Min(s => s.DamagedAtS);
            var last = g.Where(s => s.Destroyed > 0).Select(s => s.DestroyedAtS).DefaultIfEmpty(double.NaN).Max();
            TestContext.Out.WriteLine(FormattableString.Invariant($"   {g.Key}: {g.Count()} cells damaged from {ImpactCinematic.ClockText(first)} (playback {c.PlayAt(first):0.0} s), {g.Sum(s => s.Destroyed)} installations destroyed, last at {(double.IsNaN(last) ? "-" : ImpactCinematic.ClockText(last))}; causes {string.Join(", ", g.Select(s => s.Cause).Distinct())}"));
        }
    }

    [Test]
    public void EjectaFlight_IsTheFlatBallisticTime_ForShortHops_AndGrowsWithDistance()
    {
        const double r = 6.371e6, g = 9.81;
        foreach (double d in new[] { 100.0, 1_000, 10_000 })
            Assert.That(ImpactCinematic.EjectaFlightS(d, r, g), Is.EqualTo(Math.Sqrt(2 * d / g)).Within(0.01 * Math.Sqrt(2 * d / g)), $"{d} m");
        double last = 0;
        foreach (double d in new[] { 1e3, 1e4, 1e5, 1e6, 5e6, 1e7, 1.8e7 })
        {
            double t = ImpactCinematic.EjectaFlightS(d, r, g);
            Assert.That(t, Is.GreaterThan(last), $"{d} m");
            last = t;
        }
        Assert.That(ImpactCinematic.EjectaFlightS(Math.PI * r, r, g), Is.EqualTo(double.PositiveInfinity), "the antipode takes escape speed");
    }

    [Test]
    public void TheBlast_ReachesAPlace_AtATimeThatFitsItsDistance()
    {
        var c = Hit(200);
        Assert.That(c.AirBurst, Is.False);
        Describe(c);
        double sound = DamageSim3D.Core.Planet.ImpactEffectConstants.SoundSpeedAir;
        foreach (double d in new[] { 500.0, 2_000, 10_000, 50_000 })
        {
            double t = c.BlastArrivalS(d);
            Assert.That(c.BlastFrontAt(t), Is.EqualTo(d).Within(1e-3 * d), $"front and arrival agree at {d} m");
            Assert.That(t, Is.LessThan(d / sound), $"a shock outruns sound ({d} m)");
            Assert.That(t, Is.GreaterThan(d / ImpactCinematic.ShockSpeedMs(c.OverpressureAt(1))), $"and is slower than at 1 m ({d} m)");
        }
        // Far out, where the overpressure is small, it moves at the speed of sound.
        double far = (c.BlastArrivalS(400_000) - c.BlastArrivalS(300_000)) * sound / 100_000;
        Assert.That(far, Is.EqualTo(1).Within(0.03));
        Assert.That(c.SeismicArrivalS(5000), Is.EqualTo(1).Within(0.01), "DamageSim3D's 5 km/s seismic waves");

        // Under an air burst the blast first has to come down: it reaches the point under the burst when its shell is the burst's height.
        var burst = Hit(50);
        Describe(burst);
        Assert.That(burst.AirBurst, Is.True);
        double h = burst.BurstAltitudeM;
        Assert.That(burst.BlastArrivalS(0), Is.LessThan(h / sound).And.GreaterThan(0.2 * h / sound), "a shock coming down from the burst");
        Assert.That(burst.BlastFrontAt(0.5 * burst.BlastArrivalS(0)), Is.EqualTo(0), "not on the ground yet");
        Assert.That(burst.SlantBlastFrontAt(burst.BlastArrivalS(0)), Is.EqualTo(h).Within(1e-3 * h));
        Assert.That(burst.CraterRadiusAt(10), Is.LessThan(0.01), "no crater");
        Assert.That(burst.EjectaFrontAt(10), Is.EqualTo(0), "no ejecta");
        Assert.That(burst.RockAt(-1e-6).Z, Is.EqualTo(h).Within(1), "the fall ends at the burst");
    }

    [Test]
    public void TheRock_IsSlowedByTheAir_AndGlowsFromTheTopOfIt()
    {
        var c = Hit(50);
        var e = c.Entry!;
        Assert.That(c.EntryAt(e.Samples[0].TimeS - 1), Is.Null, "above the air");
        Assert.That(c.EntryAt(1), Is.Null, "after the burst");
        Assert.That(c.PathAt(c.StartRealS), Is.GreaterThan(e.PathM), "it starts above the air");
        Assert.That(c.RealAtPath(c.PathAt(-0.5)), Is.EqualTo(-0.5).Within(1e-3));
        Assert.That(c.PhaseAt(c.PlayAt(c.ThermalPulseS * 3)).Name, Is.EqualTo("Impact flash"));
        Assert.That(c.Phases[2].Name, Is.EqualTo("Air burst"));
        // Its speed falls through the air, and it breaks up before the end.
        Assert.That(c.EntryAt(-0.05)!.Value.SpeedMs, Is.LessThan(0.6 * c.SpeedMs));
        Assert.That(c.EntryAt(-0.05)!.Value.Broken, Is.True);
        double top = AtmosphericEntry.GlowOf(c.EntryAt(e.Samples[0].TimeS)!.Value.HeatFluxWm2), low = AtmosphericEntry.GlowOf(c.EntryAt(-1)!.Value.HeatFluxWm2);
        Assert.That(low, Is.GreaterThan(top + 0.3), "much hotter low in the air");
    }

    [Test]
    public void EachCell_ChangesWhenTheFrontOfItsCauseArrives()
    {
        foreach (var c in new[] { Hit(50), _ellie })
        {
            Describe(c);
            var hit = c.Sites.Where(s => s.Damaged).ToList();
            Assert.That(hit, Is.Not.Empty, c.Title);
            foreach (var s in hit)
            {
                Assert.That(s.DamagedAtS, Is.LessThanOrEqualTo(s.DestroyedAtS), s.Name);
                Assert.That(s.DamagedAtS, Is.GreaterThanOrEqualTo(0), s.Name);
                Assert.That(s.StateAt(s.DamagedAtS * 0.999 - 1e-9), Is.EqualTo(CinematicSiteState.Intact), s.Name);
                if (s.Destroyed > 0)
                {
                    Assert.That(s.DestroyedAtS, Is.EqualTo(c.ArrivalS(s.Cause, s.DistanceM)).Within(1e-9 * s.DestroyedAtS + 1e-12), $"{s.Name} ({s.Cause})");
                    Assert.That(s.StateAt(s.DestroyedAtS), Is.EqualTo(CinematicSiteState.Destroyed), s.Name);
                }
                else
                    Assert.That(s.StateAt(s.DamagedAtS), Is.EqualTo(CinematicSiteState.Damaged), s.Name);
                // The playback shows it while the cinematic is still running, and back again.
                double play = c.PlayAt(s.DamagedAtS);
                Assert.That(play, Is.LessThan(c.TotalS), s.Name);
                Assert.That(c.RealAt(play), Is.EqualTo(s.DamagedAtS).Within(1e-6 * Math.Max(1, s.DamagedAtS)), s.Name);
            }
            Assert.That(c.Sites.Where(s => !s.Damaged).All(s => s.StateAt(c.EndRealS) == CinematicSiteState.Intact), c.Title);
        }
        // Ellie's near colony goes down before the farther ones are touched, in distance order.
        var byColony = _ellie.Sites.Where(s => s.Damaged).GroupBy(s => s.Colony).Select(g => (Distance: g.Min(s => s.DistanceM), First: g.Min(s => s.DamagedAtS))).OrderBy(x => x.Distance).ToList();
        for (int i = 1; i < byColony.Count; i++)
            Assert.That(byColony[i].First, Is.GreaterThanOrEqualTo(byColony[i - 1].First));
    }

    [Test]
    public void TheWholeRunsAtMostAMinute_AColonyHitTenToTwentySeconds()
    {
        Describe(_ellie);
        Assert.That(_ellie.Scale, Is.EqualTo(CinematicScale.Planet));
        Assert.That(_ellie.TotalS, Is.InRange(30, ImpactCinematic.MaxTotalS));
        Assert.That(_ellie.EndRealS, Is.GreaterThan(3600), "Ellie's veil takes hours");
        foreach (double d in new[] { 10.0, 50, 200 })
        {
            var c = Hit(d);
            Assert.That(c.Scale, Is.EqualTo(CinematicScale.Regional));
            Assert.That(c.TotalS, Is.InRange(10, 20), $"{d} m");
        }
        // The playback runs forwards through real time.
        foreach (var c in new[] { _ellie, Hit(50) })
        {
            double last = double.NegativeInfinity;
            for (double p = 0; p <= c.TotalS; p += c.TotalS / 500)
            {
                double t = c.RealAt(p);
                Assert.That(t, Is.GreaterThanOrEqualTo(last));
                last = t;
            }
            Assert.That(c.RealAt(0), Is.EqualTo(c.StartRealS).Within(1e-9));
            Assert.That(c.RealAt(c.TotalS), Is.EqualTo(c.EndRealS).Within(1e-6 * c.EndRealS));
        }
    }

    [Test]
    public void TheFollowCamera_KeepsTheFrontInView_FromThePlanetDownAndBackOut()
    {
        var c = _ellie;
        double half = Math.Tan(ImpactCinematic.FovDeg / 2 * Math.PI / 180);
        Assert.That(c.CameraAt(0).DistanceM, Is.EqualTo(c.StartM).Within(0.01 * c.StartM), "starts at planet scale");
        Assert.That(c.CameraAt(c.PlayAt(0)).DistanceM, Is.EqualTo(c.CloseM).Within(0.05 * c.CloseM), "down at the impact point");
        Assert.That(c.CameraAt(c.TotalS).DistanceM, Is.EqualTo(c.FarM).Within(1e-6 * c.FarM), "ends at planet scale");
        Assert.That(c.CameraAt(c.TotalS, CinematicCameraStyle.TopDown).PitchDeg, Is.GreaterThan(85), "the top-down camera looks straight down at the end");
        foreach (var p in c.Phases.Where(p => p.RealStartS >= 0 && p.RealEndS > p.RealStartS))
            for (double play = p.PlayStartS; play < p.PlayEndS; play += 0.1)
            {
                double r = c.CameraFrontM(c.RealAt(play));
                var cam = c.CameraAt(play);
                if (3 * r < c.FarM / 2)
                    Assert.That(r, Is.LessThan(cam.DistanceM * half), $"{p.Name} at {play:0.0} s");
            }
        // It follows the rock in: always further than the rock is from the impact point.
        for (double play = 0; play < c.PlayAt(0); play += 0.25)
            Assert.That(c.CameraAt(play).DistanceM, Is.GreaterThan(c.RockAt(c.RealAt(play)).Length));
    }

    [Test]
    public void ItIsTheSameEveryTime_AndChangesNoDamage()
    {
        var a = Hit(50);
        var b = Hit(50);
        Assert.That(b.Sites, Is.EqualTo(a.Sites));
        Assert.That(b.Phases, Is.EqualTo(a.Phases));
        foreach (var style in new[] { CinematicCameraStyle.Isometric, CinematicCameraStyle.TopDown })
            for (double p = 0; p <= a.TotalS; p += 0.5)
                Assert.That(b.CameraAt(p, style), Is.EqualTo(a.CameraAt(p, style)));
        var other0 = Ellie();
        for (double p = 0; p <= _ellie.TotalS; p += 0.5)
            Assert.That(other0.CameraAt(p), Is.EqualTo(_ellie.CameraAt(p)));
        var other = Ellie();
        Assert.That(other.Sites, Is.EqualTo(_ellie.Sites));
        Assert.That(other.Phases, Is.EqualTo(_ellie.Phases));

        // With and without the replay (and so the cinematic), DamageSim3D's fates are the same.
        var spec = new ColonyImpactSpec("50 m", 50, 17000, 0, 0);
        var with = ColonyImpact.Run(_colony, spec, new ColonyImpactOptions { Apply = false, CaptureReplay = true });
        var without = ColonyImpact.Run(_colony, spec, new ColonyImpactOptions { Apply = false, CaptureReplay = false });
        Assert.That(with.Killed, Is.EqualTo(without.Killed));
        Assert.That(with.Fates.Select(f => (f.Destroyed, f.HealthAfter, f.Cause)), Is.EqualTo(without.Fates.Select(f => (f.Destroyed, f.HealthAfter, f.Cause))));
    }

    [Test]
    public void TheCameraStyle_IsIsometricByDefault_Tilted40Degrees_FlatteningTo22CloseIn()
    {
        Assert.That(default(CinematicCameraStyle), Is.EqualTo(CinematicCameraStyle.Isometric));
        Assert.That(ImpactCinematic.IsometricPitchDeg, Is.InRange(35, 45));
        foreach (var c in new[] { _ellie, Hit(50) })
        {
            Assert.That(c.TotalS, Is.LessThanOrEqualTo(ImpactCinematic.MaxTotalS), c.Title);
            for (double play = 0; play <= c.TotalS; play += c.TotalS / 400)
            {
                var iso = c.CameraAt(play);
                Assert.That(iso, Is.EqualTo(c.CameraAt(play, CinematicCameraStyle.Isometric)), "isometric when no style is given");
                // The style changes only the tilt: where the camera looks and how far away it is are the same.
                var top = c.CameraAt(play, CinematicCameraStyle.TopDown);
                Assert.That(iso.DistanceM, Is.EqualTo(top.DistanceM));
                Assert.That(iso.Target, Is.EqualTo(top.Target));
                // From the flash on it keeps the tilt, easing a little towards top-down only once it frames the whole planet.
                bool planetScale = c.Scale == CinematicScale.Planet && iso.DistanceM > 1.2 * c.BodyRadiusM;
                // Close in it flattens towards the low tilt; the eye stays clear of the ground.
                double flat = ImpactCinematic.IsometricPitchDeg - c.FlattenAt(iso.DistanceM) * (ImpactCinematic.IsometricPitchDeg - ImpactCinematic.IsometricLowPitchDeg);
                if (c.RealAt(play) >= 0 && !planetScale)
                    Assert.That(iso.PitchDeg, Is.InRange(flat - 1e-9, ImpactCinematic.IsometricPitchDeg + 1e-9), $"{c.Title}: {c.PhaseAt(play).Name} at {play:0.0} s");
                else if (c.RealAt(play) >= 0)
                    Assert.That(iso.PitchDeg, Is.InRange(35, ImpactCinematic.IsometricPlanetPitchDeg), $"{c.Title}: planet scale at {play:0.0} s");
                else
                    Assert.That(iso.PitchDeg, Is.InRange(ImpactCinematic.IsometricLowPitchDeg - 1e-9, 70), $"{c.Title}: the approach at {play:0.0} s");
                Assert.That(c.EyeClearanceM(iso.Target, iso.DistanceM, iso.YawDeg, iso.PitchDeg, c.RealAt(play)), Is.GreaterThan(0), $"{c.Title}: above the ground at {play:0.0} s");
            }
            // Coming in, it eases down to the low, oblique tilt at its closest, and far out keeps the old look.
            Assert.That(c.CameraAt(c.PlayAt(0) - 1e-6).PitchDeg, Is.EqualTo(ImpactCinematic.IsometricLowPitchDeg).Within(1.5), c.Title);
            Assert.That(c.FlattenAt(ImpactCinematic.FlattenSpan * c.CloseM), Is.EqualTo(0));
        }
        Assert.That(_ellie.CameraAt(_ellie.TotalS).PitchDeg, Is.EqualTo(ImpactCinematic.IsometricPlanetPitchDeg).Within(0.5), "the whole planet, the impact site well in view");
        // The fronts phase is all below planet scale: as the camera pulls back it rises from the low tilt to the isometric tilt.
        var fronts = _ellie.Phases.First(p => p.Name.StartsWith("Blast"));
        Assert.That(_ellie.CameraAt(fronts.PlayEndS - 0.05).PitchDeg, Is.EqualTo(ImpactCinematic.IsometricPitchDeg).Within(1));
        for (double play = fronts.PlayStartS + 0.1; play < fronts.PlayEndS; play += 0.1)
            Assert.That(_ellie.CameraAt(play).PitchDeg, Is.GreaterThanOrEqualTo(_ellie.CameraAt(play - 0.1).PitchDeg - 0.5), $"fronts at {play:0.0} s: no lower as it pulls back");
        // The top-down camera keeps the first version's swing up to look straight down at planet scale.
        Assert.That(_ellie.CameraAt(_ellie.TotalS, CinematicCameraStyle.TopDown).PitchDeg, Is.GreaterThan(85));
    }

    [Test]
    public void TheCrater_HasABowlAndARim_AndTheFireballFadesBeforeTheCraterPhase()
    {
        foreach (var c in new[] { _ellie, Hit(200) })
        {
            Assert.That(c.FinalDepthM, Is.GreaterThan(0).And.LessThanOrEqualTo(c.TransientDepthM), c.Title);
            Assert.That(c.FinalRimM, Is.GreaterThan(0).And.LessThanOrEqualTo(c.TransientRimM), c.Title);
            double end = c.CraterFormS + c.CraterCollapseS;
            Assert.That(c.CraterDepthAt(end), Is.EqualTo(c.FinalDepthM).Within(1e-6 * c.FinalDepthM));
            Assert.That(c.GroundHeightAt(end, 0), Is.EqualTo(-c.FinalDepthM).Within(1e-6 * c.FinalDepthM), "the bowl's floor");
            double r = c.CraterRadiusAt(end);
            Assert.That(c.GroundHeightAt(end, r * (1 - 1e-9)), Is.EqualTo(c.GroundHeightAt(end, r * (1 + 1e-9))).Within(1e-3 * c.FinalRimM), "the rim joins up");
            Assert.That(c.GroundHeightAt(end, r), Is.EqualTo(c.FinalRimM).Within(1e-6 * c.FinalRimM), "the rim's lip");
            Assert.That(c.GroundHeightAt(end, 10 * r), Is.LessThan(0.01 * c.FinalRimM), "flat far off");
            Assert.That(c.GroundHeightAt(-1, 0), Is.EqualTo(0), "no crater before the impact");
            // The fireball is drawn dimmed to a few percent by the end of the flash, and never wider than half the view while it shines.
            var flash = c.Phases.First(p => p.Name == "Impact flash");
            Assert.That(c.FireballGlowAt(flash.RealEndS), Is.LessThan(0.05), c.Title);
            double half = Math.Tan(ImpactCinematic.FovDeg / 2 * Math.PI / 180);
            for (double play = flash.PlayStartS; play < flash.PlayEndS; play += 0.05)
            {
                double t = c.RealAt(play);
                Assert.That(c.FireballRadiusAt(t) * c.FireballGlowAt(t), Is.LessThan(0.75 * c.CameraAt(play).DistanceM * half), $"{c.Title} at {play:0.00} s");
            }
        }
    }

    /// <summary>
    /// The replay's cross-section is DamageSim3D's (body scene 3) of the colony model's own crater: the same transient and final
    /// crater as the cinematic, on the colony's regolith; an air burst digs none.
    /// </summary>
    [Test]
    public void TheCrossSection_IsDamageSim3DsCut_ThroughTheSameCrater()
    {
        var c = Hit(200);
        var s = c.Section;
        Assert.That(s, Is.Not.Null);
        Assert.That(s!.TransientDiameterM, Is.EqualTo(2 * c.TransientRadiusM).Within(1e-9 * s.TransientDiameterM));
        Assert.That(s.FinalDiameterM, Is.EqualTo(2 * c.FinalRadiusM).Within(1e-9 * s.FinalDiameterM));
        Assert.That(s.RegolithM, Is.EqualTo(Pulsar4X.Damage.ColonySceneBuilder.RegolithAt(_colony)));
        Assert.That(s.WaterDepthM, Is.EqualTo(0), "a colony stands on land");
        Assert.That(s.Invalid, Is.Empty);
        foreach (var k in new[] { CraterSectionCell.Fallback, CraterSectionCell.Ejecta, CraterSectionCell.Fractured, CraterSectionCell.Bedrock, CraterSectionCell.Fireball, CraterSectionCell.Blast })
            Assert.That(s.Cells.Contains(k), Is.True, k.ToString());
        TestContext.Out.WriteLine(FormattableString.Invariant(
            $"200 m rock: {s.Columns}x{s.Rows}, x {s.XMinM:0}..{s.XMaxM:0} m, z {s.ZMinM:0}..{s.ZMaxM:0} m; crater {s.FinalDiameterM:0} m x {s.FinalDepthM:0} m, rim {s.RimHeightM:0} m, fallback {s.FallbackThicknessM:0} m, melt {s.MeltVolumeM3:G3} m3"));

        Assert.That(Hit(50).Section, Is.Null, "a 50 m rock bursts in the air: no crater");
    }

    [Test]
    public void AKineticRoundFromOrbit_GetsAShortCinematic_OfTheStrikesOwnDamage()
    {
        var (game, colony) = ColonyImpactTests.Quickstart();
        game.Damage.Replays.CaptureAll = true;
        var hall = ColonySite3DBuilder.Build(colony).Cells.First(c => c.Kind == "admin");
        var round = Pulsar4X.Weapons.GroundStrike.KineticRound(10_000, 10_000, 2_000, "tungsten", 0.5, "test rod");
        var o = Pulsar4X.Weapons.GroundStrike.Land(colony, new Pulsar4X.Damage.Abstractions.DamageEvent[] { round }, hall.SlotIds[0], 0.5, null, "test rod", colony.StarSysDateTime);
        var record = game.Damage.Replays.Snapshot().Single(r => r.Sequence == o.Replays[0]);
        var c = record.Cinematic!;
        Describe(c);
        Assert.That(c.Scale, Is.EqualTo(CinematicScale.Local));
        Assert.That(c.TotalS, Is.InRange(8, 12), "a weapon's hit plays shorter than a rock's");
        Assert.That(c.Entry, Is.Not.Null, "it comes down through Earth's air");
        Assert.That(c.Entry!.Rock.Material, Is.EqualTo("tungsten"));
        Assert.That(c.Entry.BrokeUp, Is.False, "a tungsten rod holds together");
        // It shows the strike's own result: every installation the engine destroyed is destroyed by the end, and nothing else.
        Assert.That(c.Sites.Sum(x => x.DestroyedBy(c.EndRealS)), Is.EqualTo(record.Slots.Count(x => x.Destroyed)));
        var struck = c.Sites.Single(x => x.Cause == "crater");
        Assert.That(struck.Name, Is.EqualTo(hall.Name));
        Assert.That(struck.DamagedAtS, Is.LessThan(1));
    }

    /// <summary>
    /// Strike follow-ups 3, item 3: a slow ground attack missile showed a 6 to 7 m crater, because its cinematic sized the crater from a
    /// body of the missile's size carrying the whole hit's energy (its warhead, about 10 MJ, so a 28 kg "rock" at about 850 m/s). The
    /// crater is now the body's as the air left it, and below DamageSim3D's floors (1 km/s crater scaling, 5 km/s fireball, 1 t TNT
    /// blast) Pulsar's simple model: a crater three body radii across, no fireball, the blast as far as it kills.
    /// </summary>
    [Test]
    public void ASlowImpact_DigsThePulsarSimpleCrater_AndAMissilesWarheadDoesNotSizeIt()
    {
        // The 25 kg rock at 85 m/s: DamageSim3D's closed form gives about 2 m outside its range; Pulsar's simple crater is under 1 m.
        double d = Math.Cbrt(6 * 25 / (Math.PI * ColonyImpactSpec.RockDensityKgM3));
        var slow = new ColonyImpactSpec("25 kg rock", d, 85, 0, 0, 80);
        var crater = ColonyImpact.CraterOf(ColonyImpact.ContextOf(slow, 6_378_000, 9.81), slow);
        Assert.That(crater, Is.EqualTo(ColonyImpact.SimpleCrater(d)));
        Assert.That(2 * crater.RadiusM, Is.EqualTo(3 * d).Within(1e-9).And.LessThan(1));
        // At or above the floor it is DamageSim3D's.
        var fast = slow with { SpeedMs = 2000 };
        var ctx = ColonyImpact.ContextOf(fast, 6_378_000, 9.81);
        Assert.That(ColonyImpact.CraterOf(ctx, fast).RadiusM, Is.EqualTo(ctx.CraterRadiusM));

        // A 28 kg, 0.2 m missile into Earth's air at 3.9 km/s and 15 degrees; it comes down at under 0.2 km/s and its 10 MJ warhead goes off on contact.
        if (!_colony.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Colonies.ColonyInfoDB));
        var body = colonyInfoDB.PlanetEntity;
        var fall = Pulsar4X.Weapons.MissileEntry.Run(EntryAir.Of(body)!, Array.Empty<(Pulsar4X.Components.ComponentDesign, int)>(), _game.StartingGameData, 0.2, 28, 0, 0, 0, 3900, 15,
            new Pulsar4X.Weapons.MissileCasing(null, Pulsar4X.Weapons.MissileEntry.DefaultWallToDiameter, 10, 2));
        Assert.That(fall.Survives, Is.True);
        Assert.That(fall.Fall.EndSpeedMs, Is.LessThan(ColonyImpact.CraterScalingMinSpeedMs));
        var hall = ColonySite3DBuilder.Build(_colony).Cells.First(c => c.Kind == "admin");
        var main = new Pulsar4X.Weapons.GroundImpact(Pulsar4X.Weapons.GroundStrike.Blast(1e7, 0, true, 0, "test"), hall.SlotIds[0], 0)
        {
            Approach = new Pulsar4X.Weapons.GroundApproach(ColonyImpact.ReplayFromBearingDeg, 15) { CameThroughTheAir = true, MissileFall = fall, MissileSpeedMs = 3900 },
        };
        var c = ColonyImpact.StrikeCinematic(_colony, main, Array.Empty<Pulsar4X.Damage.DamageReplaySlot>(), "test missile")!;
        double landedD = 0.2 * Math.Cbrt(fall.Fall.EndMassKg / fall.Fall.EntryMassKg);
        TestContext.Out.WriteLine($"lands at {fall.Fall.EndSpeedMs:0} m/s, {fall.Fall.EndMassKg:0.0} kg: crater {2 * c.CraterRadiusM:0.00} m, fireball {c.FireballRadiusM:0.00} m, blast to {c.BlastFadeRadiusM:0.0} m");
        Assert.That(c.CraterRadiusM, Is.EqualTo(ColonyImpact.SimpleCrater(landedD).RadiusM).Within(1e-9), "the body's crater, not the warhead's energy");
        Assert.That(c.Section, Is.Null, "below DamageSim3D's crater-scaling floor there is no cross-section");
        Assert.That(2 * c.CraterRadiusM, Is.LessThan(1));
        Assert.That(c.FireballRadiusM, Is.EqualTo(0.1).Within(1e-9), "no fireball below 5 km/s");
        Assert.That(c.BurnRadiusM, Is.EqualTo(0));
        Assert.That(c.BlastFadeRadiusM, Is.EqualTo(Pulsar4X.Weapons.GroundStrike.LethalRadiusMPerCubeRootKg * Math.Cbrt(1e7 / Pulsar4X.Weapons.GroundStrike.TntJPerKg)).Within(0.01),
            "under 1 t TNT the blast reaches as far as Pulsar's simple blast kills");
    }

    [Test]
    public void TheClock_ReadsSecondsToHours()
    {
        Assert.That(ImpactCinematic.ClockText(-750), Is.EqualTo("T-12 min 30 s"));
        Assert.That(ImpactCinematic.ClockText(0.035), Is.EqualTo("T+0.035 s"));
        Assert.That(ImpactCinematic.ClockText(12.44), Is.EqualTo("T+12.4 s"));
        Assert.That(ImpactCinematic.ClockText(7980), Is.EqualTo("T+2 h 13 min"));
    }
}
