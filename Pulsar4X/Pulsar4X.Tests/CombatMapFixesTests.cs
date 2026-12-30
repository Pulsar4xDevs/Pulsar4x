using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The Sol Flashpoint (Expanse) combat at Ceres on the map and over a one-hour step: beams point from the firer to the
/// target, missile trajectories are clean conic arcs, and an hour of combat neither slows down step by step nor keeps
/// spent missiles alive.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CombatMapFixesTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";
    static readonly double C = UniversalConstants.Units.SpeedOfLightInMetresPerSecond;

    static NewGameResult NewGame()
    {
        var created = GameSetup.NewFromScenario("Data", Unn, 12345);
        created.Game.Settings.EnforceSingleThread = true;
        return created;
    }

    static (Entity shooter, Entity target) EngagedPair(NewGameResult created)
    {
        foreach (var ship in created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>())
        {
            if (!ship.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            var fc = componentInstancesDB.AllComponents.Values
                .Where(c => c.HasAblity<FireControlAbilityState>())
                .Select(c => c.GetAbilityState<FireControlAbilityState>())
                .FirstOrDefault(f => f.Target != null && f.Target.IsValid);
            if (fc != null)
                return (ship, fc.Target!);
        }
        throw new InvalidOperationException("no engaged ship");
    }

    static double AngleDeg(Vector3 a, Vector3 b)
        => Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalise(a), Vector3.Normalise(b)), -1, 1)) * 180 / Math.PI;

    static BeamInfoDB Fire(NewGameResult created, Entity shooter, Entity target)
    {
        BeamWeaponProcessor.FireBeamWeapon(shooter, target, true, 1000, 1000, C, 1);
        return created.System.GetAllDataBlobsOfType<BeamInfoDB>().Single(b => b.FiredBy == shooter.Id);
    }

    [Test]
    public void Beam_FiredAtAShipTenKilometresOff_FliesAlongTheLineOfSight()
    {
        var created = NewGame();
        created.Game.TimePulse.TimeStep(created.Game.TimePulse.GameGlobalDateTime.AddSeconds(5));
        var (shooter, target) = EngagedPair(created);
        if (!target.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!shooter.TryGetDataBlob<PositionDB>(out var shooterPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var lineOfSight = positionDB.AbsolutePosition - shooterPositionDB.AbsolutePosition;

        var beam = Fire(created, shooter, target);

        // Was 4° off at 10 km (the Kepler position of an orbiting target sat 1 km off its PositionDB); up to 35° in a fight.
        Assert.That(AngleDeg(beam.VelocityVector, lineOfSight), Is.LessThan(0.01));
        Assert.That(beam.VelocityVector.Length(), Is.EqualTo(C).Within(1));
    }

    [Test]
    public void Beam_OnTheMap_RunsFromTheFirerToTheTarget_WhereTheyAreNow()
    {
        var created = NewGame();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        game.TimePulse.TimeStep(start.AddSeconds(5));
        var (shooter, target) = EngagedPair(created);
        var beam = Fire(created, shooter, target);
        var projector = new GameProjector(game);

        // Each second while it lives: the frozen endpoints drifted 15 km a second off the ships with Ceres.
        int samples = 0;
        for (int s = 6; s <= 20 && beam.OwningEntity!.IsValid; s++)
        {
            game.TimePulse.TimeStep(start.AddSeconds(s));
            if (!beam.OwningEntity.IsValid)
                break;
            var view = projector.ProjectEntity(beam.OwningEntity, shooter.FactionOwnerID).GetView<BeamView>();
            Assert.That(view, Is.Not.Null);
            var from = new Vector3(view!.StartPosition.X, view.StartPosition.Y, view.StartPosition.Z);
            var to = new Vector3(view.EndPosition.X, view.EndPosition.Y, view.EndPosition.Z);
            if (!shooter.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var shooterNow = positionDB.AbsolutePosition;
            if (!target.TryGetDataBlob<PositionDB>(out var targetPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var targetNow = targetPositionDB.AbsolutePosition;
            Assert.That((from - shooterNow).Length(), Is.LessThan(1), $"t{s} start on the firer");
            Assert.That((to - targetNow).Length(), Is.LessThan(1), $"t{s} end on the target");
            samples++;
        }
        Assert.That(samples, Is.GreaterThan(0), "the beam was on the map for at least one tick");
    }

    [Test]
    public void MissileTrajectory_OnTheMap_IsAConicArcThroughTheMissile_WithNoSpikesToTheParent()
    {
        var created = NewGame();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        var projector = new GameProjector(game);
        int checkedIcons = 0;
        // The missiles are all spent within about 15 s.
        foreach (int t in new[] { 1, 2, 4, 6, 10 })
        {
            game.TimePulse.TimeStep(start.AddSeconds(t));
            foreach (var guidance in created.System.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                var missile = guidance.OwningEntity;
                var newton = projector.ProjectEntity(missile!, missile!.FactionOwnerID).GetView<NewtonMoveView>();
                if (newton?.SoiParentId is not int parentId)
                    continue;
                if (!missile.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
                game.GlobalManager.TryGetGlobalEntityById(parentId, out var parent);
                if (!parent.TryGetDataBlob<PositionDB>(out var parentPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var icon = new NewtonMoveIcon(newton, new FixedPosition(pos.AbsolutePosition, pos.RelativePosition),
                    new FixedPosition(parentPositionDB.AbsolutePosition, Vector3.Zero),
                    UserOrbitSettings.OrbitBodyType.Ship, Settings());
                CheckConic(icon.Points, newton, pos.RelativePosition, $"t{t} missile {missile.Id}");
                checkedIcons++;
            }
        }
        Assert.That(checkedIcons, Is.GreaterThan(50));
    }

    /// <summary>
    /// Every point lies on the conic of the drawn elements (focus at the parent), none sits at the parent's centre, and
    /// the arc runs through the missile where it is now (so it is placed and turned the right way).
    /// </summary>
    static void CheckConic(Vector2[] points, NewtonMoveView newton, Vector3 rel, string what)
    {
        var ke = newton.Trajectory.ToKeplerElements();
        double e = ke.Eccentricity;
        double p = ke.SemiMajorAxis * (1 - e * e);
        double lop = OrbitalMath.GetLongditudeOfPeriapsis(ke.Inclination, ke.AoP, ke.LoAN);
        double periapsis = p / (1 + e);
        // The ellipse is built by a rotation recurrence that drifts a few percent at high eccentricity (agent-notes,
        // "NewtonMoveIcon ellipse drift"); the hyperbola is exact.
        double tolerance = e < 1 ? 0.1 : 1e-9;

        Assert.That(points.Length, Is.GreaterThan(2), what);
        double maxStep = 0;
        for (int i = 0; i < points.Length; i++)
        {
            var q = points[i];
            Assert.That(double.IsFinite(q.X) && double.IsFinite(q.Y), Is.True, $"{what}: point {i} finite");
            double r = Math.Sqrt(q.X * q.X + q.Y * q.Y);
            // The old hyperbola left unfilled slots at (0,0), the parent's centre: the V-shaped spikes to Ceres.
            Assert.That(r, Is.GreaterThan(periapsis * 0.98), $"{what}: point {i} not inside periapsis");
            double onConic = p / (1 + e * Math.Cos(Math.Atan2(q.Y, q.X) - lop));
            Assert.That(Math.Abs(r - onConic) / r, Is.LessThan(tolerance), $"{what}: point {i} on the conic (e {e:F3})");
            if (i > 0)
                maxStep = Math.Max(maxStep, (q - points[i - 1]).Length());
        }
        double nearest = points.Min(q => (q - new Vector2(rel.X, rel.Y)).Length());
        Assert.That(nearest, Is.LessThanOrEqualTo(maxStep), $"{what}: the arc runs through the missile");
    }

    [Test, Timeout(600_000)]
    public void OneHourStep_OfTheCeresFight_RunsInSeconds_AndLeavesNoSpentMissilesOrStackedScans()
    {
        var created = NewGame();
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;

        // One step of an hour, as the time control's "1 Hours" does. Before: each sensor scan of a ship with two sensors
        // queued two rescans, so scans doubled every minute and this never finished (27 s per game minute by 15 min).
        int ticks = 0;
        DateChangedEventHandler onTick = _ => ticks++;
        system.ManagerSubpulses.SystemDateChangedEvent += onTick;
        var clock = Stopwatch.StartNew();
        game.TimePulse.TimeStep(start.AddHours(1));
        clock.Stop();
        system.ManagerSubpulses.SystemDateChangedEvent -= onTick;
        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
        Assert.That(game.TimePulse.GameGlobalDateTime, Is.EqualTo(start.AddHours(1)));
        // Combat runs its passes every second, so the system clock (what the client draws) moves at least once a game minute.
        Assert.That(ticks, Is.GreaterThanOrEqualTo(60));

        var scans = system.ManagerSubpulses.InstanceProcessorsQueue
            .Where(q => q.Item.Item1 == nameof(SensorScan))
            .GroupBy(q => q.Item.Item2.Id)
            .ToDictionary(g => g.Key, g => g.Count());
        var missiles = system.GetAllDataBlobsOfType<MissileGuidanceDB>();
        var spent = missiles.Where(m => m.Phase == MissileGuidancePhase.Terminal
                && m.OwningEntity!.TryGetDataBlob<NewtonMoveDB>(out var move) && move.ManuverDeltaV.Length() == 0)
            .Where(m => m.OwningEntity!.Manager!.TryGetGlobalEntityById(m.TargetId, out var tgt) && tgt.IsValid
                && (m.LastMissilePosition_m - m.LastTargetPosition_m).Length()
                   < ((m.OwningEntity.TryGetDataBlob<PositionDB>(out var owningEntityPositionDB) ? owningEntityPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition - (tgt.TryGetDataBlob<PositionDB>(out var tgtPositionDB) ? tgtPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).AbsolutePosition).Length())
            .ToList();
        TestContext.Out.WriteLine($"1 h step {clock.Elapsed.TotalSeconds:F1} s; entities {system.GetAllEntites().Count}; missiles {missiles.Count}; " +
                                  $"beams {system.GetAllDataBlobsOfType<BeamInfoDB>().Count}; salvos {system.GetAllDataBlobsOfType<KineticSalvoDB>().Count}; " +
                                  $"queued scans {scans.Values.Sum()} for {scans.Count} entities");

        Assert.That(scans.Values.DefaultIfEmpty(0).Max(), Is.LessThanOrEqualTo(1), "one queued rescan per sensor entity");
        Assert.That(spent, Is.Empty, "no missile left coasting away from its target after its terminal burn");
        Assert.That(system.GetAllDataBlobsOfType<BeamInfoDB>().Count, Is.LessThan(20), "beams are cleaned up");
        // CI runners vary widely (about 78 to 211 s across runs of 28-30 Dec 2026, with the same end state).
        // This only catches the hour running away; the test's own 10 minute timeout covers its setup as well.
        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(300));
    }


    [Test]
    public void MissileVectors_OnTheMap_HeadingIsOneSecondOfTravel_AndThrustPointsAlongTheBurn()
    {
        var created = NewGame();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        var projector = new GameProjector(game);
        int headings = 0, thrusts = 0, coasting = 0;
        var thrustsN = new List<double>();
        foreach (int t in new[] { 5, 10, 30, 60 })
        {
            game.TimePulse.TimeStep(start.AddSeconds(t));
            foreach (var guidance in created.System.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                var missile = guidance.OwningEntity;
                var snap = projector.ProjectEntity(missile!, missile!.FactionOwnerID);
                var newton = snap.GetView<NewtonMoveView>();
                if (newton?.SoiParentId is not int parentId)
                    continue;
                Assert.That(snap.HasView<ProjectileView>(), Is.True, "a guided missile is a projectile on the map");
                if (!missile.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
                game.GlobalManager.TryGetGlobalEntityById(parentId, out var parent);
                if (!parent.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var parentPos = new FixedPosition(positionDB.AbsolutePosition, Vector3.Zero);
                var icon = new NewtonMoveIcon(newton, new FixedPosition(pos.AbsolutePosition, pos.RelativePosition),
                    parentPos, UserOrbitSettings.OrbitBodyType.Ship, Settings(), isMissile: true);

                var vel = new Vector3(newton.CurrentVectorMps.X, newton.CurrentVectorMps.Y, 0);
                var head = icon.HeadingLineEnd_m;
                if (vel.Length() > 0)
                {
                    Assert.That(head.Length(), Is.EqualTo(vel.Length() * NewtonMoveIcon.HeadingLineSeconds).Within(1e-6),
                        $"t{t} missile {missile.Id}: heading is one second of travel");
                    Assert.That(AngleDeg(head, vel), Is.LessThan(1e-3), $"t{t} missile {missile.Id}: heading along the velocity");
                    headings++;
                }
                else
                    Assert.That(head.Length(), Is.EqualTo(0));

                var dv = new Vector3(newton.ManeuverDeltaVMps.X, newton.ManeuverDeltaVMps.Y, 0);
                var thrust = icon.ThrustLineEnd_m;
                if (dv.Length() > 0 && newton.ThrustNewtons > 0)
                {
                    // The map draws the line seen from above: a burn with some Z (missiles fly in 3D since 17 Dec) shows shorter.
                    var dv3 = new Vector3(newton.ManeuverDeltaVMps.X, newton.ManeuverDeltaVMps.Y, newton.ManeuverDeltaVMps.Z);
                    Assert.That(thrust.Length(), Is.EqualTo(0.1 * newton.ThrustNewtons * dv.Length() / dv3.Length()).Within(1e-3),
                        $"t{t} missile {missile.Id}: thrust line length");
                    Assert.That(AngleDeg(thrust, dv), Is.LessThan(1e-3), $"t{t} missile {missile.Id}: thrust along the burn");
                    thrusts++;
                    thrustsN.Add(newton.ThrustNewtons);
                }
                else
                {
                    Assert.That(thrust.Length(), Is.EqualTo(0), $"t{t} missile {missile.Id}: no thrust line while coasting");
                    coasting++;
                }

                // Ships (not missiles) get no heading line.
                var shipIcon = new NewtonMoveIcon(newton, new FixedPosition(pos.AbsolutePosition, pos.RelativePosition),
                    parentPos, UserOrbitSettings.OrbitBodyType.Ship, Settings());
                Assert.That(shipIcon.HeadingLineEnd_m.Length(), Is.EqualTo(0), "no heading line unless it is a missile");
            }
        }
        TestContext.Out.WriteLine($"headings {headings}; thrusts {thrusts}; coasting {coasting}; missile thrust N " +
                                  (thrustsN.Count > 0 ? $"{thrustsN.Min():F0}..{thrustsN.Max():F0}" : "n/a"));
        Assert.That(headings, Is.GreaterThan(10));
        Assert.That(thrusts, Is.GreaterThan(0), "some missiles are burning, so the thrust vector is drawn");
    }

    static List<List<UserOrbitSettings>> Settings()
    {
        var m = new List<List<UserOrbitSettings>>();
        for (int i = 0; i < Enum.GetValues<UserOrbitSettings.OrbitBodyType>().Length; i++)
        {
            m.Add(new List<UserOrbitSettings>());
            for (int j = 0; j < Enum.GetValues<UserOrbitSettings.OrbitTrajectoryType>().Length; j++)
                m[i].Add(new UserOrbitSettings());
        }
        return m;
    }

    sealed class FixedPosition : IPosition
    {
        public FixedPosition(Vector3 absolute, Vector3 relative) { AbsolutePosition = absolute; RelativePosition = relative; }
        public Vector3 AbsolutePosition { get; }
        public Vector3 RelativePosition { get; }
    }
}
