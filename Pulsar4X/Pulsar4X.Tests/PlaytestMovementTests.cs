using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Jon's pre-alpha playtest, 2026-11-28 (movement). Real Sol from the EarlyTech quickstart.
/// (1) MoveTo Deimos from Mars orbit was refused ("no launch window into the target sphere");
///     Phobos worked. (2) A short tank refuels at the home colony first. (3) A planned wait for a
///     departure writes "Waiting for manoeuvre window at ..." to the ship log once.
/// </summary>
[TestFixture]
[NonParallelizable]
public class PlaytestMovementTests
{
    Game _game = null!;
    Entity _faction = null!;
    StarSystem _sol = null!;
    Entity _ship = null!;
    CommandTranslator _translator = null!;

    [SetUp]
    public void SetUp()
    {
        ModsState.RefreshModsList("Data");
        var paths = new[] { ModsState.AvailableMods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var catalog = GameLifecycle.BuildCatalog(store);
        var request = GameLifecycle.BuildQuickstartRequest(paths, catalog, 12345678);
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null, "CreateGameCore returned null");
        _game = result!.Value.game;
        _faction = result.Value.faction;
        _game.Settings.EnforceSingleThread = true;
        _sol = _game.Systems.Single(s => s.ID == "system-sol");
        _ship = _sol.GetAllEntitiesWithDataBlob<ShipInfoDB>()
            .Single(s => (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(_faction.Id) == "Starship I");
        _translator = new CommandTranslator(_game);
        // Early Tech tutorial 1219: her captain starts ashore; these tests give a captain's orders, so seat them.
        if (!_faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB));
        var officer = factionInfoDB.Commanders.First(c
            => (c.TryGetDataBlob<Pulsar4X.People.CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(Pulsar4X.People.CommanderDB))).Type == Pulsar4X.DataStructures.CommanderTypes.Navy);
        Assert.That(_translator.Translate(_faction, _ship, new Pulsar4X.Api.AssignCaptainCommand(_ship.Id, officer.Id)).Accepted, Is.True);
    }

    Entity Body(string name) => NameLookup.GetFirstEntityWithName(_sol, name);
    DateTime Now => _game.TimePulse.GameGlobalDateTime;

    /// <summary>Circular, equatorial orbit around <paramref name="parent"/> at this altitude.</summary>
    void Park(Entity parent, double altitude_m)
    {
        if (!parent.TryGetDataBlob<MassVolumeDB>(out var mass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!_ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        _ship.SetDataBlob(OrbitDB.FromAsteroidFormat_r(parent, mass.MassDry,
            massVolumeDB.MassDry, mass.RadiusInM + altitude_m, 0, 0, 0, 0, 0, Now));
        OrbitProcessor.ProcessEntity(_ship, Now);
    }

    Goal Given => (_ship.TryGetDataBlob<GoalsDB>(out var goalsDB) ? goalsDB : throw new KeyNotFoundException(nameof(GoalsDB))).GivenGoal!;

    string Describe()
    {
        var g = _ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.GivenGoal : null;
        var q = _ship.TryGetDataBlob<ActionQueueDB>(out var queue) ? queue.ActionList.ToList() : new List<EntityAction>();
        return $"{Now:yyyy-MM-dd HH:mm} goal {g?.Type} {g?.Status} '{g?.Message}', parent "
               + $"{_ship.GetSOIParentEntity()?.GetDefaultName()}, queue: "
               + string.Join(" | ", q.Select(a => $"{a.Name}[{a.Status}] {a.Details}"))
               + ", log: " + string.Join(" / ", Log().TakeLast(6));
    }

    List<string> Log() => _ship.TryGetDataBlob<ShipLogDB>(out var log)
        ? log.Entries.Select(e => e.Text).ToList()
        : new List<string>();

    /// <summary>Step in <paramref name="step"/> slices until <paramref name="done"/> or the limit.</summary>
    void RunUntil(Func<bool> done, TimeSpan limit, TimeSpan step)
    {
        var end = Now + limit;
        while (!done() && Now < end)
        {
            _game.TimePulse.TimeStep(Now + step);
            _game.TimePulse.WaitUntilStopped();
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    // -----------------------------------------------------------------------------------
    // (1) Mars moons
    // -----------------------------------------------------------------------------------

    [Test]
    public void MarsMoons_SpheresTooSmallForAnOrbit_AreNotPatchedConicFrames()
    {
        var phobos = Body("Phobos");
        var deimos = Body("Deimos");
        if (!deimos.TryGetDataBlob<MassVolumeDB>(out var deimosMass)) throw new KeyNotFoundException(nameof(MassVolumeDB));

        // Deimos's sphere is outside the body but smaller than its own low orbit (6.2 km radius,
        // 6.8 km low orbit, ~8.3 km sphere). That is what sent MoveTo into a capture with no window.
        Assert.That(deimos.GetSOI_m(), Is.GreaterThan(deimosMass.RadiusInM), "precondition: sphere outside the body");
        Assert.That(deimos.GetSOI_m(), Is.LessThan(OrbitMath.MinSoiLowOrbits * OrbitMath.LowOrbitRadius(deimos)));

        Assert.That(phobos.HasExteriorSoi(), Is.False, "Phobos: sphere inside the body");
        Assert.That(deimos.HasExteriorSoi(), Is.False, "Deimos: sphere cannot hold a parking orbit");
        Assert.That(Body("Luna").HasExteriorSoi(), Is.True);
        Assert.That(Body("Mars").HasExteriorSoi(), Is.True);
        Assert.That(LowThrustPlanner.IsCaptureBody(deimos), Is.False);
    }

    [Test]
    public void DeimosCapture_ArrivalOrbitOutsideItsSphere_RefusesWithTheRealReason()
    {
        var mars = Body("Mars");
        var deimos = Body("Deimos");
        Park(mars, 300e3);

        if (!_ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!deimos.TryGetDataBlob<OrbitDB>(out var deimosOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var plan = SoiTransferMath.Evaluate(_ship, deimos, mars, orbitDB,
            deimosOrbitDB, Now, double.PositiveInfinity);

        Assert.That(plan.Kind, Is.EqualTo(SoiTransferMath.Kind.Refused));
        Assert.That(plan.Reason, Is.EqualTo("arrival orbit does not fit inside Deimos's sphere of influence"));
    }

    /// <summary>
    /// The playtest: after surveying Mars, MoveTo Deimos was refused and MoveTo Phobos flew.
    /// Outward (low Mars orbit) and inward (30,000 km, outside Deimos) transfers to both moons.
    /// </summary>
    [TestCase(300e3, "Phobos")]
    [TestCase(300e3, "Deimos")]
    [TestCase(30_000e3, "Phobos")]
    [TestCase(30_000e3, "Deimos")]
    [Timeout(120000)]
    public void MoveToMarsMoon_FromMarsOrbit_IsAcceptedAndMatchesTheMoon(double altitude_m, string moonName)
    {
        var mars = Body("Mars");
        var moon = Body(moonName);
        Park(mars, altitude_m);

        var preview = MovePlanner.Preview(_ship, moon, Now);
        Assert.That(preview.Feasible, Is.True, preview.Reason);
        Assert.That(preview.Mode, Is.EqualTo("Newtonian"), preview.Reason);
        StringAssert.StartsWith("Hohmann to " + moonName, preview.Reason);

        var result = _translator.Translate(_faction, _ship, new MoveToBodyCommand(_ship.Id, moon.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<MatchOrbitAction>().Count(), Is.EqualTo(1), Describe());

        var goal = Given;
        RunUntil(() => goal.Status is GoalStatus.Completed or GoalStatus.Failed, TimeSpan.FromDays(10), TimeSpan.FromHours(12));

        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), Describe());
        Assert.That(goal.Message, Is.EqualTo($"Matching {moonName}'s orbit"), Describe());
        Assert.That(_ship.GetSOIParentEntity(), Is.EqualTo(mars), "rendezvous stays in Mars's frame. " + Describe());
        double separation = ((Vector3)MoveMath.GetAbsoluteFuturePosition(_ship, Now)
                             - (Vector3)MoveMath.GetAbsoluteFuturePosition(moon, Now)).Length();
        double alongTrack = Math.Max(OrbitMath.LowOrbitRadius(moon) * 3, (moon.TryGetDataBlob<OrbitDB>(out var moonOrbitDB) ? moonOrbitDB : throw new KeyNotFoundException(nameof(OrbitDB))).SemiMajorAxis * 0.01);
        Assert.That(separation, Is.LessThanOrEqualTo(alongTrack * 1.5), Describe());
    }

    // -----------------------------------------------------------------------------------
    // (3) window log
    // -----------------------------------------------------------------------------------

    const string WaitPrefix = "Waiting for manoeuvre window at ";

    [Test, Timeout(120000)]
    public void WaitingForADeparture_LogsTheWindowOnce()
    {
        var mars = Body("Mars");
        var deimos = Body("Deimos");
        Park(mars, 30_000e3);
        var start = Now;
        var preview = MovePlanner.Preview(_ship, deimos, start);
        Assert.That(preview.Feasible, Is.True, preview.Reason);
        Assert.That(preview.DepartInSeconds, Is.GreaterThan(86400), "precondition: a wait of days. " + preview.Reason);

        var result = _translator.Translate(_faction, _ship, new MoveToBodyCommand(_ship.Id, deimos.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        RunUntil(() => Log().Any(l => l.StartsWith(WaitPrefix)), TimeSpan.FromDays(1), TimeSpan.FromHours(1));

        var waits = Log().Where(l => l.StartsWith(WaitPrefix)).ToList();
        Assert.That(waits.Count, Is.EqualTo(1), Describe());
        var at = DateTime.ParseExact(waits[0].Substring(WaitPrefix.Length), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.That(Math.Abs((at - start).TotalSeconds - preview.DepartInSeconds), Is.LessThan(3600),
            $"logged {at:u}, preview departs +{preview.DepartInSeconds:0}s. " + Describe());

        // The ship waits through the window and flies; the line is not repeated on later ticks.
        var goal = Given;
        RunUntil(() => goal.Status is GoalStatus.Completed or GoalStatus.Failed, TimeSpan.FromDays(10), TimeSpan.FromHours(6));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), Describe());
        Assert.That(Log().Count(l => l.StartsWith(WaitPrefix)), Is.EqualTo(1), Describe());
    }

    [Test]
    public void ShortWait_IsNotLogged()
    {
        var now = Now;
        ShipLogBook.NoteWaitingForWindow(_ship, now, now + TimeSpan.FromMinutes(30));
        Assert.That(Log().Any(l => l.StartsWith(WaitPrefix)), Is.False);
        ShipLogBook.NoteWaitingForWindow(_ship, now, new DateTime(2050, 1, 3, 22, 58, 23));
        Assert.That(Log().Last(), Is.EqualTo("Waiting for manoeuvre window at 2050-01-03 22:58:23"));
    }

    // -----------------------------------------------------------------------------------
    // (2) refuel first
    // -----------------------------------------------------------------------------------

    Entity EarthHq => _sol.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
        .First(c => c.FactionOwnerID == _faction.Id
                    && (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity == Body("Earth"));

    ICargoable Fuel()
    {
        Assert.That(FuelSituation.TryGetFuelMass(_ship, out var fuel, out _, out _), Is.True);
        return fuel;
    }

    /// <summary>Drain the tank until the ship has about this much Δv left.</summary>
    void DrainTo(double deltaV)
    {
        var fuel = Fuel();
        if (!_ship.TryGetDataBlob<CargoStorageDB>(out var store)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        if (!_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        long units = store.GetUnitsStored(fuel, false);
        long step = Math.Max(1, units / 400);
        while (thrust.DeltaV > deltaV && store.GetUnitsStored(fuel, false) > step)
        {
            store.RemoveCargoByUnit(fuel, step);
            CargoTransferProcessor.UpdateMassFuelAndDeltaV(_ship);
        }
    }

    double TankFraction()
    {
        FuelSituation.TryGetFuelMass(_ship, out _, out double stored, out double capacity);
        return stored / capacity;
    }

    [Test]
    public void FullTank_NoRefuelStop()
    {
        var luna = Body("Luna");
        Assert.That(TankFraction(), Is.GreaterThanOrEqualTo(MoveRefuelStop.FullEnough), "precondition: quickstart tank is full");
        Assert.That(MoveRefuelStop.TryDecide(_ship, luna, Now, null, out _), Is.False);

        var result = _translator.Translate(_faction, _ship, new MoveToBodyCommand(_ship.Id, luna.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(shipActionQueueDB.ActionList.OfType<CargoTransferOrder>(), Is.Empty, Describe());
        Assert.That(Log().Any(l => l.StartsWith("Refuelling")), Is.False, Describe());
    }

    [Test, Timeout(180000)]
    public void ShortTank_TripUnaffordable_RefuelsAtHomeColonyThenFlies()
    {
        var luna = Body("Luna");
        var hq = EarthHq;
        var tripDv = MovePlanner.Preview(_ship, luna, Now).DeltaV;
        Assert.That(tripDv, Is.GreaterThan(1000), "precondition: Luna trip priced");
        DrainTo(tripDv * 0.5);
        var before = MovePlanner.Preview(_ship, luna, Now);
        Assert.That(before.Feasible, Is.False, "precondition: unaffordable. " + before.Reason);
        if (!hq.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        Assert.That(cargoStorageDB.GetUnitsStored(Fuel(), false),
            Is.GreaterThanOrEqualTo((_ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetFreeUnitSpace(Fuel())),
            "precondition: Earth HQ can fill the tank");

        Assert.That(MoveRefuelStop.TryDecide(_ship, luna, Now, null, out var stop), Is.True);
        Assert.That(stop.At.Entity, Is.EqualTo(hq));
        StringAssert.Contains("the trip to Luna needs", stop.Why);

        var result = _translator.Translate(_faction, _ship, new MoveToBodyCommand(_ship.Id, luna.Id));
        Assert.That(result.Accepted, Is.True, result.RejectionReason);
        var goal = Given;
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), Describe());
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB.ActionList.OfType<CargoTransferOrder>().Count(), Is.EqualTo(1), Describe());
        Assert.That(Log().Count(l => l.StartsWith($"Refuelling at {hq.GetName(_faction.Id)}: the trip to Luna needs")), Is.EqualTo(1), Describe());

        // Fill, then the goal re-plans the real trip from the full tank.
        RunUntil(() => (_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2) ? actionQueueDB2 : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.OfType<SoiTransferAction>().Any()
                       || goal.Status is GoalStatus.Completed or GoalStatus.Failed,
            TimeSpan.FromDays(5), TimeSpan.FromHours(1));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), Describe());
        Assert.That(TankFraction(), Is.GreaterThanOrEqualTo(MoveRefuelStop.FullEnough), Describe());
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB3)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB3.ActionList.OfType<SoiTransferAction>().Count(), Is.EqualTo(1), Describe());
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB4)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(actionQueueDB4.ActionList.OfType<CargoTransferOrder>(), Is.Empty, Describe());
    }

    [Test]
    public void ShortTank_TripLeavesNoMargin_RefuelsFirst()
    {
        var luna = Body("Luna");
        var tripDv = MovePlanner.Preview(_ship, luna, Now).DeltaV;
        DrainTo(tripDv * 1.03);
        var preview = MovePlanner.Preview(_ship, luna, Now);
        Assert.That(preview.Feasible, Is.True, "precondition: affordable. " + preview.Reason);

        Assert.That(MoveRefuelStop.TryDecide(_ship, luna, Now, null, out var stop), Is.True);
        Assert.That(stop.At.Entity, Is.EqualTo(EarthHq));
        StringAssert.Contains("spare", stop.Why);
    }

    [Test]
    public void ShortTank_NoSourceWithEnoughFuel_KeepsTheOldRefusal()
    {
        var luna = Body("Luna");
        var tripDv = MovePlanner.Preview(_ship, luna, Now).DeltaV;
        DrainTo(tripDv * 0.5);
        if (!EarthHq.TryGetDataBlob<CargoStorageDB>(out var hqStore)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        hqStore.RemoveCargoByUnit(Fuel(), hqStore.GetUnitsStored(Fuel(), false));

        Assert.That(MoveRefuelStop.TryDecide(_ship, luna, Now, null, out _), Is.False);
        var result = _translator.Translate(_faction, _ship, new MoveToBodyCommand(_ship.Id, luna.Id));
        Assert.That(result.Accepted, Is.False, Describe());
        StringAssert.Contains("Δv", result.RejectionReason);
    }

    /// <summary>
    /// Not alongside the source: the stop is a normal move to the colony first. A ship in a
    /// 30,000 km Earth orbit is out of reach of Earth HQ's shuttles, so the plan descends.
    /// </summary>
    [Test]
    public void ShortTank_NotAtTheSource_MovesToTheColonyFirst()
    {
        var earth = Body("Earth");
        var target = Body("Mars");
        Park(earth, 30_000e3);
        var hq = EarthHq;
        // The colony's shuttles only serve low orbits here. At full range they would fuel the ship where it is.
        hq.Blob<CargoStorageDB>().SetTransferBays(new List<(double, double)> { (1000, SurfaceLaunch.LaunchDv_mps(earth) + 1000) });
        var reach = MovePlanner.Preview(_ship, earth, Now); // a colony target resolves to its planet
        var trip = MovePlanner.Preview(_ship, target, Now);
        TestContext.WriteLine($"reach {reach.Feasible} {reach.DeltaV:0} '{reach.Reason}'; trip {trip.Feasible} {trip.DeltaV:0} '{trip.Reason}'");
        Assert.That(reach.Feasible && reach.DeltaV > 0, "precondition: the colony is a burn away. " + reach.Reason);
        Assert.That(trip.DeltaV, Is.GreaterThan(reach.DeltaV * 1.1), "precondition: the trip costs more than the colony");

        DrainTo((reach.DeltaV + trip.DeltaV) / 2);
        Assert.That(MoveRefuelStop.TryDecide(_ship, target, Now, null, out var stop), Is.True, Describe());
        Assert.That(stop.At.Entity, Is.EqualTo(hq));
        Assert.That(stop.Alongside, Is.False);

        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = target.Id };
        var plan = new MoveToPlan().PlanActions(_ship, goal, Now);
        Assert.That(plan.Status, Is.Not.EqualTo(GoalStatus.Failed), plan.Message);
        Assert.That(plan.Actions, Is.Not.Empty, plan.Message);
        Assert.That(plan.Actions.OfType<CargoTransferOrder>(), Is.Empty, "no transfer before alongside: " + plan.Message);
        StringAssert.StartsWith($"Refuelling at {hq.GetName(_faction.Id)} first: the trip to Mars needs", plan.Message);
        Assert.That(Log().Last(), Is.EqualTo(plan.Message + "."));

        // The captain says so in Officer Comms, once.
        new MoveToPlan().PlanActions(_ship, goal, Now);
        Assert.That(_game.CaptainReports.Post(_game), Is.True);
        var report = Pulsar4X.Comms.FactionComms.Of(_faction).Messages.Single(m => m.Title == "A stop for fuel");
        StringAssert.Contains($"putting in at {hq.GetName(_faction.Id)}", report.Body);
    }
}
