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
/// The terminal intercept (ThrustToTargetCmd and its pure maths, <see cref="InterceptRendezvousMath"/>, now in OrbitalMath): the lateral
/// relative velocity is cancelled so the interceptor flies into its target, and in the Sol Flashpoint fight at Ceres the
/// launched missiles detonate on their targets instead of passing kilometres wide with half their propellant unused.
/// </summary>
[TestFixture]
[NonParallelizable]
public class InterceptAccuracyTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";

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
    /// replays, none past their targets. With wrecks (docs/plans/wrecks-salvage-spec.md: a ship that loses its one bridge or all its
    /// power is wrecked, and fire controls drop it) the fight is shorter: by 20 s three UN ships have lost their bridges, and the
    /// rest stop launching: 67 missiles, 30 detonations, 24 within 50 m, 35 damage replays, 6 past their targets (their targets
    /// wrecked under them). Before wrecks a crewless hulk kept firing: 265 missiles, 183 detonations, 175 within 50 m.
    /// Since the strict list order layout (e584cd857) Xerxes loses its last power at 8 s and the fight is shorter again: 64 missiles,
    /// 33 detonations, 25 within 50 m, 25 damage replays. The replays are counted against the close detonations, not a fixed number,
    /// so the check follows the fight's length.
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
        // Every hit, not only those the player's faction can see.
        game.Damage.Replays.CaptureAll = true;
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

        Assert.That(launched.Count, Is.GreaterThan(50), "missiles were launched");
        Assert.That(close, Is.GreaterThanOrEqualTo(sink.Detonations.Count * 3 / 4), "missiles detonate within the proximity radius (before: few)");
        Assert.That(missed.Count, Is.LessThanOrEqualTo(launched.Count / 10), "hardly any go past their targets");
        Assert.That(close, Is.GreaterThan(20), "missiles reach their targets");
        Assert.That(sink.Replays, Is.GreaterThanOrEqualTo(close * 3 / 4), "the hits reach the Hit Replay Viewer");
    }
}
