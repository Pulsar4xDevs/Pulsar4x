using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The terminal intercept (ThrustToTargetCmd and its pure maths, <see cref="InterceptRendezvousMath"/>): the lateral
/// relative velocity is cancelled so the interceptor flies into its target, and in the Sol Flashpoint fight at Ceres the
/// launched missiles detonate on their targets instead of passing kilometres wide with half their propellant unused.
/// </summary>
[TestFixture]
[NonParallelizable]
public class InterceptAccuracyTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";

    /// <summary>Ceres, m³/s².</summary>
    const double CeresMu = 6.26e10;
    const double CeresOrbitRadius_m = 600_000;

    static Vector3 Lateral(Vector3 relPos, Vector3 relVel) => InterceptRendezvousMath.LateralVelocity(relPos, relVel);

    [Test]
    public void TerminalBurn_CancelsTheLateralVelocity_AndRaisesTheClosingSpeed()
    {
        var target = new Vector3(10_000, 0, 0);
        var targetVel = new Vector3(0, 100, 0); // crossing the line of sight
        var burn = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, Vector3.Zero, target, targetVel, 50, 2000, 500);

        Vector3 after = targetVel - burn.DeltaV;
        Assert.That(burn.LateralVelocity_ms.Length(), Is.EqualTo(100).Within(1e-9));
        Assert.That(Lateral(target, after).Length(), Is.LessThan(1e-9), "no lateral velocity left");
        Assert.That(InterceptRendezvousMath.ClosingSpeed(target, after), Is.EqualTo(500).Within(1e-9));
        Assert.That(InterceptRendezvousMath.LineOfSightRate(target, after), Is.LessThan(1e-12));
        Assert.That(burn.TimeToIntercept_s, Is.GreaterThan(0).And.LessThan(30));
    }

    [Test]
    public void TerminalBurn_ShortOfDeltaV_SpendsItAllOnTheLateralVelocity()
    {
        var burn = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, Vector3.Zero, new Vector3(10_000, 0, 0), new Vector3(-300, 100, 0), 50, 40, 500);
        Assert.That(burn.DeltaV.Length(), Is.EqualTo(40).Within(1e-9));
        Assert.That(burn.DeltaV.X, Is.EqualTo(0).Within(1e-9), "all across the line of sight");
        Assert.That(burn.DeltaV.Y, Is.EqualTo(40).Within(1e-9));
    }

    [Test]
    public void TerminalBurn_WithABurnWindow_GivesTheLateralVelocityFirstCall()
    {
        // 300 m/s wanted along the line, 30 across; 50 m/s² for one second can do 50 of it.
        var burn = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, Vector3.Zero, new Vector3(10_000, 0, 0), new Vector3(-200, 30, 0), 50, 2000, 500, 1);
        Assert.That(burn.DeltaV.Length(), Is.EqualTo(50).Within(1e-9));
        Assert.That(burn.DeltaV.Y, Is.EqualTo(30).Within(1e-9), "the whole lateral velocity");
        Assert.That(burn.DeltaV.X, Is.EqualTo(40).Within(1e-9), "the rest along the line of sight");
    }

    [Test]
    public void TerminalBurn_NearZeroClosingSpeed_StartsClosing()
    {
        // Moving together, side by side: the range never closes by itself.
        var burn = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, new Vector3(0, 200, 0), new Vector3(5_000, 0, 0), new Vector3(0, 200, 0), 20, 1000, 250);
        Assert.That(burn.ClosingSpeed_ms, Is.EqualTo(0).Within(1e-9));
        Assert.That(InterceptRendezvousMath.TimeToIntercept(burn.Range_m, burn.ClosingSpeed_ms), Is.EqualTo(double.PositiveInfinity));
        Assert.That(burn.DeltaV.X, Is.EqualTo(250).Within(1e-9));
        Assert.That(burn.DeltaV.Y, Is.EqualTo(0).Within(1e-9));
        Assert.That(double.IsFinite(burn.TimeToIntercept_s), Is.True);
    }

    [Test]
    public void TerminalBurn_AlreadyReceding_TurnsBack()
    {
        // The target pulls away at 200 m/s.
        var burn = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, Vector3.Zero, new Vector3(1_000, 0, 0), new Vector3(200, 0, 0), 100, 1000, 300);
        Assert.That(burn.ClosingSpeed_ms, Is.EqualTo(-200).Within(1e-9));
        Assert.That(burn.DeltaV.X, Is.EqualTo(500).Within(1e-9));
        Assert.That(InterceptRendezvousMath.ClosingSpeed(new Vector3(1_000, 0, 0), new Vector3(200, 0, 0) - burn.DeltaV), Is.EqualTo(300).Within(1e-9));
        Assert.That(double.IsFinite(burn.TimeToIntercept_s), Is.True);
    }

    [Test]
    public void TerminalBurn_AtVerySmallRange_IsFinite_AndAtZeroRangeIsNone()
    {
        var zero = InterceptRendezvousMath.TerminalBurn(new Vector3(5, 5, 0), Vector3.Zero, new Vector3(5, 5, 0), new Vector3(10, 0, 0), 50, 1000, 300);
        Assert.That(zero.DeltaV, Is.EqualTo(Vector3.Zero));
        Assert.That(zero.TimeToIntercept_s, Is.EqualTo(0));

        var tiny = InterceptRendezvousMath.TerminalBurn(Vector3.Zero, Vector3.Zero, new Vector3(1e-6, 0, 0), new Vector3(-1000, 3, 0), 50, 1000, 300);
        Assert.That(double.IsFinite(tiny.DeltaV.Length()) && double.IsFinite(tiny.TimeToIntercept_s), Is.True);
        Assert.That(tiny.TimeToIntercept_s, Is.LessThan(1e-6));
    }

    [Test]
    public void TimeToIntercept_UsesTheClosingSpeedAlongTheLineOfSight()
    {
        Assert.That(InterceptRendezvousMath.TimeToIntercept(1000, 100), Is.EqualTo(10).Within(1e-12));
        Assert.That(InterceptRendezvousMath.TimeToIntercept(1000, 0), Is.EqualTo(double.PositiveInfinity));
        Assert.That(InterceptRendezvousMath.TimeToIntercept(1000, -5), Is.EqualTo(double.PositiveInfinity));
        Assert.That(InterceptRendezvousMath.TimeToIntercept(0, -5), Is.EqualTo(0));
        // From rest at 2 m/s² for 100 s: 0.5 a t² = 100 at t = 10.
        Assert.That(InterceptRendezvousMath.TimeToIntercept(100, 0, 2, 100), Is.EqualTo(10).Within(1e-9));
        // 4 s at 2 m/s² from 10 m/s covers 56 m at 18 m/s, then 144 m more takes 8 s.
        Assert.That(InterceptRendezvousMath.TimeToIntercept(200, 10, 2, 4), Is.EqualTo(12).Within(1e-9));
        // A 1,500 m/s crossing speed does not shorten the time: only the closing speed counts.
        var relPos = new Vector3(3000, 0, 0);
        var relVel = new Vector3(-300, 1500, 0);
        Assert.That(InterceptRendezvousMath.TimeToIntercept(relPos.Length(), InterceptRendezvousMath.ClosingSpeed(relPos, relVel)), Is.EqualTo(10).Within(1e-9));
    }

    /// <summary>
    /// Interceptor and target both on orbits round Ceres (gravity integrated for both), the target moving across the
    /// line of sight: steered by <see cref="InterceptRendezvousMath.TerminalBurn"/> every second, the interceptor passes
    /// within the 50 m proximity radius; coasting from the same launch, it passes kilometres wide.
    /// </summary>
    [TestCase(150.0, 0.0)]
    [TestCase(-80.0, 40.0)]
    [TestCase(0.0, -120.0)]
    public void OnOrbitsRoundCeres_SteeredInterceptorClosesWithinProximity_CoastingOnePassesWide(double crossing_ms, double radial_ms)
    {
        double vCirc = Math.Sqrt(CeresMu / CeresOrbitRadius_m);
        var chaserPos = new Vector3(CeresOrbitRadius_m, 0, 0);
        var chaserVel = new Vector3(0, vCirc, 0);
        // Target 10 km ahead along the orbit, on a slightly different orbit.
        double angle = 10_000 / CeresOrbitRadius_m;
        var radial = new Vector3(Math.Cos(angle), Math.Sin(angle), 0);
        var tangent = new Vector3(-Math.Sin(angle), Math.Cos(angle), 0);
        var targetPos = radial * CeresOrbitRadius_m;
        var targetVel = tangent * vCirc + radial * radial_ms + new Vector3(0, 0, crossing_ms);
        // Launch kick straight at where the target is now, with no lead.
        var kick = Vector3.Normalise(targetPos - chaserPos) * 600;

        double steered = Fly(chaserPos, chaserVel + kick, targetPos, targetVel, true, out double dvLeft);
        double coasting = Fly(chaserPos, chaserVel + kick, targetPos, targetVel, false, out _);
        TestContext.Out.WriteLine($"crossing {crossing_ms} radial {radial_ms}: steered miss {steered:F2} m (Δv left {dvLeft:F0}), coasting miss {coasting:F0} m");

        Assert.That(steered, Is.LessThan(MissileGuidanceDB.DefaultProximityRadius_m));
        Assert.That(coasting, Is.GreaterThan(1000));
    }

    /// <summary>
    /// Integrates both bodies under Ceres gravity in 0.01 s steps for up to 120 s. The chaser (50 m/s², 1,800 m/s of Δv)
    /// re-solves its burn every second when steering. Returns the closest approach.
    /// </summary>
    static double Fly(Vector3 chaserPos, Vector3 chaserVel, Vector3 targetPos, Vector3 targetVel, bool steer, out double dvLeft)
    {
        const double dt = 0.01, accel = 50;
        dvLeft = 1800;
        Vector3 burn = Vector3.Zero;
        double closest = (targetPos - chaserPos).Length();
        for (int i = 0; i < 12_000; i++)
        {
            if (steer && i % 100 == 0)
                burn = InterceptRendezvousMath.TerminalBurn(chaserPos, chaserVel, targetPos, targetVel, accel, dvLeft, 900, 1).DeltaV;

            Vector3 thrust = Vector3.Zero;
            double b = burn.Length();
            if (b > 0 && dvLeft > 0)
            {
                double step = Math.Min(Math.Min(b, accel * dt), dvLeft);
                thrust = burn * (step / b);
                burn -= thrust;
                dvLeft -= step;
            }
            chaserVel += Gravity(chaserPos) * dt + thrust;
            targetVel += Gravity(targetPos) * dt;
            chaserPos += chaserVel * dt;
            targetPos += targetVel * dt;

            double range = (targetPos - chaserPos).Length();
            closest = Math.Min(closest, range);
            if (range > closest + 5_000)
                break; // well past
        }
        return closest;
    }

    static Vector3 Gravity(Vector3 p)
    {
        double r = p.Length();
        return p * (-CeresMu / (r * r * r));
    }

    sealed class CountingSink : IMissileImpactSink
    {
        readonly Game _game;
        readonly IMissileImpactSink _inner;
        public readonly List<MissileDetonationResult> Detonations = new();
        /// <summary>Damage replays the detonations recorded.</summary>
        public int Replays;

        public CountingSink(Game game)
        {
            _game = game;
            _inner = new DamageMissileImpactSink(game);
        }

        public void OnMissileDetonation(MissileDetonationResult result)
        {
            Detonations.Add(result);
            int before = _game.Damage.Replays.Snapshot().Count;
            _inner.OnMissileDetonation(result);
            Replays += _game.Damage.Replays.Snapshot().Count - before;
        }
    }

    /// <summary>
    /// Three minutes of the Ceres fight with a player watching Sol (Foreground, so movement and guidance run at their own
    /// rates; a system nobody watches runs them ten times slower) and point defence off (a missile shot down says
    /// nothing about its guidance). Before the fix: 64 detonations, 6 of them within the proximity radius (the rest
    /// standoff releases and bursts kilometres out), 143 damage replays, and 202 missiles went past their targets and
    /// self-destructed. After (363 damage replays): 400 detonations, 196 of them within the
    /// 50 m proximity radius (the rest are MIRV releases and standoff bursts, which detonate kilometres out by design),
    /// and none past their targets. With ships in combat moved every second (ADA-137, the targets now move along their
    /// orbits at about 204 m/s instead of holding still for 5 minutes): 400 detonations, 225 within 50 m, 362 damage
    /// replays, none past their targets.
    /// </summary>
    [Test, Timeout(600_000)]
    public void SolFlashpoint_LaunchedInterceptors_CloseOnTheirTargets_AndScoreHits()
    {
        var created = GameSetup.NewFromScenario("Data", Unn, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        foreach (var ship in created.System.GetAllEntitiesWithDataBlob<PointDefenceDB>())
            PointDefenceProcessor.SetMode(ship, PointDefenceMode.Off);
        game.Damage.Replays.Capacity = 100_000;
        var sink = new CountingSink(game);
        MissileImpactSinks.Register(game, sink);

        var launched = new HashSet<int>();
        var start = game.TimePulse.GameGlobalDateTime;
        for (int s = 1; s <= 180; s++)
        {
            game.TimePulse.TimeStep(start.AddSeconds(s));
            Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
            foreach (var db in created.System.GetAllDataBlobsOfType<MissileGuidanceDB>())
                launched.Add(db.OwningEntity!.Id);
        }

        var missed = created.System.GetAllDataBlobsOfType<ShipLogDB>().SelectMany(l => l.Entries)
            .Where(e => e.Text.Contains("missed") && e.Text.Contains("self-destructed"))
            .Select(e => e.OtherEntityId).ToHashSet();
        int close = sink.Detonations.Count(d => d.MissDistance_m <= MissileGuidanceDB.DefaultProximityRadius_m);
        TestContext.Out.WriteLine($"missiles {launched.Count}; detonations {sink.Detonations.Count}, within {MissileGuidanceDB.DefaultProximityRadius_m} m {close}; " +
                                  $"damage replays from missiles {sink.Replays}; past the target and self-destructed {missed.Count}");

        Assert.That(launched.Count, Is.GreaterThan(100), "missiles were launched");
        Assert.That(close, Is.GreaterThan(150), "missiles detonate within the proximity radius (before: none)");
        Assert.That(missed.Count, Is.LessThan(launched.Count / 20), "hardly any go past their targets");
        Assert.That(sink.Replays, Is.GreaterThan(100), "the hits reach the Hit Replay Viewer");
    }
}
