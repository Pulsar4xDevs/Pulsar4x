using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// ADA-137: a ship in combat (<see cref="CombatOrbits.ShipsInCombat"/>) has its PositionDB moved along its OrbitDB every
/// second (<see cref="OrbitUpdateCombatDB"/>) instead of every 5 minutes, without its orbit being replaced.
/// Uses the Sol Flashpoint fight at Ceres.
/// </summary>
[TestFixture]
[NonParallelizable]
public class CombatOrbitTickTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";

    static NewGameResult NewFight()
    {
        var created = GameSetup.NewFromScenario("Data", Unn, 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        return created;
    }

    /// <summary>The fight before the first shot, with every fire control ceased (as the Cease Fire order does).</summary>
    static NewGameResult NewPeace()
    {
        var created = NewFight();
        foreach (var firing in created.System.GetAllDataBlobsOfType<GenericFiringWeaponsDB>())
            firing.OwningEntity!.RemoveDataBlob<GenericFiringWeaponsDB>();
        // The Cease Fire order also clears IsEngaging on the fire control.
        foreach (var ship in created.System.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            if (ship.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var components))
                foreach (var c in components.AllComponents.Values)
                    if (c.HasAblity<FireControlAbilityState>())
                        c.GetAbilityState<FireControlAbilityState>().IsEngaging = false;
        return created;
    }

    static void Step(Game game, DateTime to)
    {
        game.TimePulse.TimeStep(to);
        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
    }

    static List<Entity> ShipsOnOrbits(StarSystem system)
        => system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.HasDataBlob<OrbitDB>()).ToList();

    static Vector3 OrbitPosition(OrbitDB orbit, DateTime at)
        => (Vector3)(Vector2)OrbitMath.GetPosition(orbit, OrbitMath.GetTrueAnomaly(orbit, at));

    static Vector2 OrbitVelocity(OrbitDB orbit, DateTime at)
        => (Vector2)orbit.InstantaneousOrbitalVelocityVector_m(at);

    static DateTime LastOrbitPass(StarSystem system)
        => system.ManagerSubpulses.HotLoopProcessorsNextRun[typeof(OrbitDB)]!.Value - TimeSpan.FromMinutes(5);

    [Test, Timeout(600_000)]
    public void ShipsInCombat_MoveAlongTheirOrbitEverySecond()
    {
        var created = NewFight();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        Step(game, start.AddSeconds(1));

        var ships = ShipsOnOrbits(created.System).Where(s => s.HasDataBlob<OrbitUpdateCombatDB>()).ToList();
        Assert.That(ships.Count, Is.GreaterThan(5), "ships in the fight carry the combat marker");
        var orbits = ships.ToDictionary(s => s, s => s.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB)));
        var last = ships.ToDictionary(s => s, s => (s.TryGetDataBlob<PositionDB>(out var positionDB) ? positionDB : throw new KeyNotFoundException(nameof(PositionDB))).RelativePosition);

        int samples = 0;
        double largestStep = 0;
        for (int s = 2; s <= 400; s++)
        {
            var now = start.AddSeconds(s);
            Step(game, now);
            foreach (var ship in ships)
            {
                if (!ship.IsValid || !ship.TryGetDataBlob<OrbitDB>(out var orbit) || orbit != orbits[ship]
                    || !ship.HasDataBlob<OrbitUpdateCombatDB>())
                    continue; // destroyed, under thrust, or out of the fight: not this test
                if (!ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var rel = shipPositionDB.RelativePosition;
                Assert.That((rel - OrbitPosition(orbit, now)).Length(), Is.LessThan(1e-3), $"{ship.DebuggerDisplay} at {s} s: on its orbit now");
                double step = (rel - last[ship]).Length();
                double speed = OrbitVelocity(orbit, now).Length();
                Assert.That(step, Is.LessThanOrEqualTo(speed * 1.05 + 1), $"{ship.DebuggerDisplay} at {s} s: one second along its orbit");
                largestStep = Math.Max(largestStep, step);
                last[ship] = rel;
                samples++;
            }
        }
        TestContext.Out.WriteLine($"{ships.Count} ships in combat on orbits; {samples} one-second samples; largest step {largestStep:F1} m");
        Assert.That(samples, Is.GreaterThan(1000));
        Assert.That(largestStep, Is.LessThan(1000), "no 5-minute jump (about 60 km at Ceres)");
    }

    [Test, Timeout(600_000)]
    public void ShipsOutOfCombat_KeepTheFiveMinuteOrbitPass()
    {
        var created = NewPeace();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        var ships = ShipsOnOrbits(created.System);
        Assert.That(ships.Count, Is.GreaterThan(5));
        var orbits = ships.ToDictionary(s => s, s => s.TryGetDataBlob<OrbitDB>(out var sOrbitDB) ? sOrbitDB : throw new KeyNotFoundException(nameof(OrbitDB)));
        var last = ships.ToDictionary(s => s, s => (s.TryGetDataBlob<PositionDB>(out var sPositionDB) ? sPositionDB : throw new KeyNotFoundException(nameof(PositionDB))).RelativePosition);
        var moves = ships.ToDictionary(s => s, s => new List<(int at, double distance)>());

        for (int s = 1; s <= 610; s++)
        {
            Step(game, start.AddSeconds(s));
            foreach (var ship in ships)
            {
                Assert.That(ship.HasDataBlob<OrbitUpdateCombatDB>(), Is.False, $"{ship.DebuggerDisplay}: not in combat");
                if (!ship.TryGetDataBlob<OrbitDB>(out var orbit) || orbit != orbits[ship])
                    continue;
                if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                var rel = positionDB.RelativePosition;
                double d = (rel - last[ship]).Length();
                if (d > 0)
                    moves[ship].Add((s, d));
                last[ship] = rel;
            }
        }

        int checkedShips = 0;
        foreach (var (ship, list) in moves)
        {
            if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (orbits[ship] != shipOrbitDB)
                continue;
            checkedShips++;
            Assert.That(list.Count, Is.LessThanOrEqualTo(3), $"{ship.DebuggerDisplay}: moved at {string.Join(", ", list.Select(m => m.at))} s");
        }
        var jump = moves.Values.SelectMany(l => l).Max(m => m.distance);
        TestContext.Out.WriteLine($"{checkedShips} ships out of combat; largest 5-minute jump {jump / 1000:F1} km");
        Assert.That(checkedShips, Is.GreaterThan(5));
        Assert.That(jump, Is.GreaterThan(10_000), "the 5-minute pass still moves them in one jump");
    }

    [Test, Timeout(600_000)]
    public void EnteringAndLeavingCombat_KeepsTheOrbit()
    {
        var created = NewPeace();
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        Step(game, start.AddSeconds(100));

        var ship = ShipsOnOrbits(system).First();
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        var parent = orbit.Parent;
        var elements = (orbit.SemiMajorAxis, orbit.Eccentricity, orbit.Inclination, orbit.LongitudeOfAscendingNode,
            orbit.ArgumentOfPeriapsis, orbit.MeanAnomalyAtEpoch, orbit.Epoch);
        if (!ship.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));

        void AssertSameOrbit(string label)
        {
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            Assert.That(orbitDB, Is.SameAs(orbit), $"{label}: the orbit is not replaced");
            Assert.That(ship.HasDataBlob<OrbitUpdateOftenDB>(), Is.False, label);
            Assert.That(orbit.Parent, Is.SameAs(parent), $"{label}: parent");
            Assert.That(position.Parent, Is.SameAs(parent), $"{label}: position parent");
            Assert.That((orbit.SemiMajorAxis, orbit.Eccentricity, orbit.Inclination, orbit.LongitudeOfAscendingNode,
                orbit.ArgumentOfPeriapsis, orbit.MeanAnomalyAtEpoch, orbit.Epoch), Is.EqualTo(elements), $"{label}: elements");
        }

        void AssertOnOrbit(DateTime at, string label)
        {
            Assert.That((position.RelativePosition - OrbitPosition(orbit, at)).Length(), Is.LessThan(1e-3), $"{label}: position");
            Assert.That((position.Velocity - OrbitVelocity(orbit, at)).Length(), Is.LessThan(1e-6), $"{label}: velocity");
        }

        // Open fire (no weapons, so nothing is launched): in combat from the next second.
        ship.SetDataBlob(new GenericFiringWeaponsDB(Array.Empty<ComponentInstance>()));
        Assert.That(ship.HasDataBlob<OrbitUpdateCombatDB>(), Is.True, "opening fire marks the ship");
        var prev = position.RelativePosition;
        for (int s = 101; s <= 160; s++)
        {
            var now = start.AddSeconds(s);
            Step(game, now);
            AssertSameOrbit($"in combat, {s} s");
            AssertOnOrbit(now, $"in combat, {s} s");
            if (s > 101)
                Assert.That((position.RelativePosition - prev).Length(), Is.LessThanOrEqualTo(OrbitVelocity(orbit, now).Length() * 1.05 + 1));
            prev = position.RelativePosition;
        }

        // Cease fire: the marker goes on the next pass, the position stays where the last 1 s pass put it,
        // and the 5-minute pass picks it up on the same orbit.
        ship.RemoveDataBlob<GenericFiringWeaponsDB>();
        var held = position.RelativePosition;
        var heldVelocity = position.Velocity;
        Step(game, start.AddSeconds(161));
        Assert.That(ship.HasDataBlob<OrbitUpdateCombatDB>(), Is.False, "out of combat, the marker is dropped");
        AssertSameOrbit("left combat");
        Assert.That(position.RelativePosition, Is.EqualTo(held), "no jump on leaving combat");
        Assert.That(position.Velocity, Is.EqualTo(heldVelocity), "no velocity change on leaving combat");

        Step(game, start.AddSeconds(301));
        var pass = LastOrbitPass(system);
        Assert.That(pass, Is.GreaterThan(start.AddSeconds(161)), "a 5-minute pass ran");
        AssertSameOrbit("after the next 5-minute pass");
        AssertOnOrbit(pass, "after the next 5-minute pass");
    }

    [Test, Timeout(600_000)]
    public void ShipInCombat_StillReadsAsAnOrbit()
    {
        var created = NewFight();
        var game = created.Game;
        var start = game.TimePulse.GameGlobalDateTime;
        Step(game, start.AddSeconds(30));

        var ship = ShipsOnOrbits(created.System).First(s => s.HasDataBlob<OrbitUpdateCombatDB>());
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!ship.TryGetDataBlob<PositionDB>(out var position)) throw new KeyNotFoundException(nameof(PositionDB));
        var now = created.System.StarSysDateTime;

        Assert.That(orbit.GetType(), Is.EqualTo(typeof(OrbitDB)), "a plain OrbitDB, found by exact-type lookups");
        Assert.That(ship.HasDataBlob<OrbitUpdateOftenDB>(), Is.False);
        Assert.That(created.System.GetAllDataBlobsOfType<OrbitDB>(), Does.Contain(orbit), "the 5-minute pass still has it");
        Assert.That(position.MoveType, Is.EqualTo(PositionDB.MoveTypes.Orbit));
        if (!orbit.Parent!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Children, Does.Contain(ship), "listed under its parent body's orbit");
        var future = MoveMath.GetAbsoluteFuturePosition(ship, now);
        Assert.That((future - (Vector2)position.AbsolutePosition).Length(), Is.LessThan(1e-3), "MoveMath future position");
        var velocity = MoveMath.GetRelativeFutureVelocity(ship, now);
        Assert.That(((Vector2)velocity - position.Velocity).Length(), Is.LessThan(1e-6), "MoveMath future velocity");
    }

    /// <summary>
    /// The marker saves and loads, and the first pass after a load decides again. (A game saved while a fire control
    /// is open does not save at all: GenericFiringWeaponsDB has no JSON constructor. See agent-notes.)
    /// </summary>
    [Test, Timeout(600_000)]
    public void CombatMarker_SavesAndLoads_AndIsDecidedAgainAfterTheLoad()
    {
        var created = NewPeace();
        var ship = ShipsOnOrbits(created.System).First();
        ship.SetDataBlob(new OrbitUpdateCombatDB());

        var loaded = Game.Load(Game.Save(created.Game));
        loaded.Settings.EnforceSingleThread = true;
        var system = loaded.Systems.Single(s => s.ID == created.System.ID);
        Assert.That(system.TryGetEntityById(ship.Id, out var loadedShip), Is.True);
        Assert.That(loadedShip.HasDataBlob<OrbitUpdateCombatDB>(), Is.True, "the marker is saved");
        Assert.That(loadedShip.HasDataBlob<OrbitDB>(), Is.True);

        Step(loaded, loaded.TimePulse.GameGlobalDateTime.AddSeconds(2));
        Assert.That(loadedShip.HasDataBlob<OrbitUpdateCombatDB>(), Is.False, "not in combat, so the first pass drops it");
    }

    /// <summary>
    /// Tick 1 of the Ceres fight: the engaged shooter (OPAS Medina), its targets (UNS Xerxes, UNS Agatha King) and every
    /// other engaged ship are on their orbits at t = 1 s, on the same 1 s cadence as the missiles they launched, so a
    /// missile is never drawn ahead of its launcher because the launcher missed an orbit step.
    /// </summary>
    [Test, Timeout(600_000)]
    public void FirstSecond_EngagedShooterAndTargets_StepAlongTheirOrbitsWithTheirMissiles()
    {
        var created = NewFight();
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        Step(game, start.AddSeconds(1));
        var now = system.StarSysDateTime;
        Assert.That(now, Is.EqualTo(start.AddSeconds(1)));

        var medina = ShipsOnOrbits(system).Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        var engaged = CombatOrbits.ShipsInCombat(system);
        Assert.That(engaged, Does.Contain(medina), "OPAS Medina is engaged");
        if (!medina.TryGetDataBlob<GenericFiringWeaponsDB>(out var genericFiringWeaponsDB)) throw new KeyNotFoundException(nameof(GenericFiringWeaponsDB));
        var medinaTargets = genericFiringWeaponsDB.FireControlStates
            .Select(fc => fc?.Target).Where(t => t != null && t.HasDataBlob<OrbitDB>()).Distinct().ToList();
        Assert.That(medinaTargets.Any(t => t!.DebuggerDisplay.Contains("UNS Xerxes")), Is.True, "Medina targets UNS Xerxes");

        foreach (var ship in engaged.Where(s => s.HasDataBlob<OrbitDB>()))
        {
            if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var rel = positionDB.RelativePosition;
            Assert.That(ship.HasDataBlob<OrbitUpdateCombatDB>(), Is.True, $"{ship.DebuggerDisplay}: marked at 1 s");
            Assert.That((rel - OrbitPosition(orbit, now)).Length(), Is.LessThan(1e-3), $"{ship.DebuggerDisplay}: on its orbit at 1 s");
            Assert.That((rel - OrbitPosition(orbit, start)).Length(), Is.GreaterThan(1), $"{ship.DebuggerDisplay}: moved from its t = 0 spot");
        }
        foreach (var target in medinaTargets)
            Assert.That(engaged, Does.Contain(target!), $"{target!.DebuggerDisplay}: Medina's target is engaged");

        // Missiles launched by Medina: each is within about one second of flight of Medina's t = 1 s position
        // (launch kick plus boost over one second), not a missed ship step plus flight.
        if (!medina.TryGetDataBlob<PositionDB>(out var medinaPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var medinaPos = medinaPositionDB.AbsolutePosition;
        var missiles = system.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.LaunchedById == medina.Id).ToList();
        Assert.That(missiles.Count, Is.GreaterThan(0), "Medina launched missiles");
        foreach (var g in missiles)
        {
            if (!g.OwningEntity!.TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
            double d = (positionDB2.AbsolutePosition - medinaPos).Length();
            TestContext.Out.WriteLine($"missile {g.OwningEntity.Id} is {d:F1} m from Medina at 1 s");
            Assert.That(d, Is.LessThan(150), "missile stays within one second of flight of its launcher at 1 s");
        }
        TestContext.Out.WriteLine($"{engaged.Count} engaged ships on the 1 s pass at 1 s; {missiles.Count} missiles from Medina");
    }

    /// <summary>
    /// A ship that launched missiles and then ceased fire stays on the 1 s combat pass while its missiles fly,
    /// and so does a ship whose fire control is engaging a target.
    /// </summary>
    [Test, Timeout(600_000)]
    public void LauncherThatCeasedFire_StaysOnTheCombatPassWhileItsMissilesFly()
    {
        var created = NewFight();
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        Step(game, start.AddSeconds(2));
        var medina = ShipsOnOrbits(system).Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        Assert.That(system.GetAllDataBlobsOfType<MissileGuidanceDB>().Any(g => g.LaunchedById == medina.Id), Is.True);

        // Cease fire on every fire control, as the Cease Fire order does, and make sure nobody else targets Medina.
        if (medina.HasDataBlob<GenericFiringWeaponsDB>())
            medina.RemoveDataBlob<GenericFiringWeaponsDB>();
        if (!medina.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Datablobs.ComponentInstancesDB));
        foreach (var c in componentInstancesDB.AllComponents.Values)
            if (c.HasAblity<FireControlAbilityState>())
                c.GetAbilityState<FireControlAbilityState>().IsEngaging = false;
        foreach (var firing in system.GetAllDataBlobsOfType<GenericFiringWeaponsDB>())
            foreach (var fc in firing.FireControlStates)
                if (fc?.Target == medina)
                    fc.SetTarget(null!);
        foreach (var ship in ShipsOnOrbits(system))
        {
            if (!ship.TryGetDataBlob<Pulsar4X.Datablobs.ComponentInstancesDB>(out var shipComponentInstancesDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Datablobs.ComponentInstancesDB));
            foreach (var c in shipComponentInstancesDB.AllComponents.Values)
                if (c.HasAblity<FireControlAbilityState>() && c.GetAbilityState<FireControlAbilityState>().Target == medina
                    && ship != medina)
                    c.GetAbilityState<FireControlAbilityState>().SetTarget(null!);
        }
        foreach (var g in system.GetAllDataBlobsOfType<MissileGuidanceDB>().Where(g => g.TargetId == medina.Id))
            Assert.Fail("a missile targets Medina; pick another launcher");

        if (!medina.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        for (int s = 3; s <= 6; s++)
        {
            var now = start.AddSeconds(s);
            Step(game, now);
            if (!system.GetAllDataBlobsOfType<MissileGuidanceDB>().Any(g => g.LaunchedById == medina.Id))
            {
                TestContext.Out.WriteLine($"Medina's missiles are gone at {s} s");
                break;
            }
            Assert.That(medina.HasDataBlob<OrbitUpdateCombatDB>(), Is.True, $"{s} s: launcher with missiles in flight keeps the marker");
            if (!medina.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            Assert.That((positionDB.RelativePosition - OrbitPosition(orbit, system.StarSysDateTime)).Length(),
                Is.LessThan(1e-3), $"{s} s: launcher on its orbit now");
        }
    }
}
