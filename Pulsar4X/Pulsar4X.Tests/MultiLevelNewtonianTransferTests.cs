using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.DoomAsteroid;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Newtonian Move To through more than one sphere on a side, in the Early Tech Sol: Luna to Ellie and Luna to
/// Mars climb out of Luna's sphere and then Earth's; Mars to Luna descends into Earth's sphere and then Luna's.
/// These were refused with "target body has a usable SOI; warp" and no Δv. Also: a ship with no orders on the
/// thin hyperbola round Ellie (e ≈ 7e5) moves through her 128 km sphere instead of stopping at its edge.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MultiLevelNewtonianTransferTests
{
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;
    Entity _luna = null!;
    Entity _mars = null!;
    Entity _ellie = null!;
    ShipDesign _design = null!;
    ICargoable _methalox = null!;
    double _fuelKg;

    [SetUp]
    public void StartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), EarlyTech);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: paths,
            FactionName: "United Earth Corp",
            FactionAbbreviation: "UEC",
            SpeciesId: catalog.Species.First().Id,
            ColonyId: catalog.Colonies.First().Id,
            SystemId: systems.First().Id,
            BodyId: systems.First().StartingBodies.First().Id,
            EnabledSystems: systems.Select(s => s.Id).ToList(),
            MaxSystems: 10,
            MasterSeed: 12345678,
            StartingFunds: 100_000_000,
            EleStart: true,
            SMPassword: "",
            PlayerPassword: "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _faction = result.Value.faction;
        var starship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == _faction.Id);
        _earth = starship.GetSOIParentEntity()!;
        if (!_earth!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        _luna = orbitDB.Children.First(c => c.GetDefaultName() == "Luna");
        var sun = _earth.GetSOIParentEntity();
        if (!sun!.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
        _mars = orbitDB2.Children.First(c => c.GetDefaultName() == "Mars");
        _ellie = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<DoomsdayAsteroidDB>()).Single();
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _methalox = factionFactionInfoDB.Data.CargoGoods.GetAny("methalox")!;
        if (!starship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        _fuelKg = cargoStorageDB.GetMassStored(_methalox!, false);
        Assert.That(_fuelKg, Is.GreaterThan(0));
    }

    [Test]
    public void LunaToEllie_PlansATransferWithADeltaV_NotAWarp()
    {
        var ship = ShipInLowOrbit(_luna, "Luna-Ellie");
        var now = ship.StarSysDateTime;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double have = newtonThrustAbilityDB.DeltaV;

        var option = Newtonian(ship, _ellie, now);
        Assert.That(option.Feasible, Is.True, option.Reason);
        Assert.That(option.Reason, Does.Contain("Transfer to Ellie").And.Contain("out through Earth's sphere"));
        Assert.That(option.Reason, Does.Not.Contain("warp"));
        Assert.That(option.Interplanetary, Is.True);
        Assert.That(option.DeltaV, Is.InRange(1000, have), option.Reason);

        var preview = MovePlanner.Preview(ship, _ellie, now);
        Assert.That(preview.Feasible, Is.True, preview.Reason);
        Assert.That(preview.DeltaV, Is.EqualTo(option.DeltaV));
        Assert.That(preview.Route.Select(l => l.Kind), Is.EqualTo(new[] { "escape", "cruise", "capture" }));
        Assert.That(preview.Route.Sum(l => l.DeltaV), Is.EqualTo(option.DeltaV).Within(1), "the legs add up to the trip");

        TestContext.Out.WriteLine($"{now:yyyy-MM-dd}: {option.DeltaV:N0} m/s, {option.Reason}; legs "
            + string.Join(", ", preview.Route.Select(l => $"{l.Kind} {l.DeltaV:N0}")));
    }

    /// <summary>A year of start dates, at odd hours so Luna's phase and the parking orbit vary: each plans.</summary>
    [Test]
    public void LunaToEllie_PlansThroughTheYear()
    {
        var ship = ShipInLowOrbit(_luna, "Luna-Ellie-year");
        var from = ship.StarSysDateTime;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double have = shipNewtonThrustAbilityDB.DeltaV;
        for (int i = 0; i < 12; i++)
        {
            var now = from.AddHours(i * 731.3);
            var option = Newtonian(ship, _ellie, now);
            TestContext.Out.WriteLine($"{now:yyyy-MM-dd HH:mm}: {option.Feasible} {option.DeltaV:N0} m/s {option.Reason}");
            Assert.That(option.Reason, Does.Not.Contain("converge").And.Not.Contain("warp"), $"{now:yyyy-MM-dd HH:mm}");
            if (option.Feasible)
                Assert.That(option.DeltaV, Is.InRange(1000, have), $"{now:yyyy-MM-dd HH:mm}: {option.Reason}");
            else
                Assert.That(option.Reason, Does.StartWith("needs "), $"{now:yyyy-MM-dd HH:mm}: refused only for the tank");
        }
    }

    [Test]
    public void LunaToMars_PlansATransferThroughEarthsSphere()
    {
        var ship = ShipInLowOrbit(_luna, "Luna-Mars");
        var now = ship.StarSysDateTime;
        var option = Newtonian(ship, _mars, now);
        Assert.That(option.Feasible, Is.True, option.Reason);
        Assert.That(option.Reason, Does.Contain("Transfer to Mars").And.Contain("out through Earth's sphere"));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(option.DeltaV, Is.InRange(1000, newtonThrustAbilityDB.DeltaV), option.Reason);
        TestContext.Out.WriteLine($"Luna to Mars: {option.DeltaV:N0} m/s, {option.Reason}");
    }

    [Test]
    public void MarsToLuna_PlansATransferIntoEarthsSphereThenLunas()
    {
        var ship = ShipInLowOrbit(_mars, "Mars-Luna");
        var now = ship.StarSysDateTime;
        var option = Newtonian(ship, _luna, now);
        Assert.That(option.Feasible, Is.True, option.Reason);
        Assert.That(option.Reason, Does.Contain("Transfer to Luna").And.Contain("in through Earth's sphere"));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(option.DeltaV, Is.InRange(1000, newtonThrustAbilityDB.DeltaV), option.Reason);
        TestContext.Out.WriteLine($"Mars to Luna: {option.DeltaV:N0} m/s, {option.Reason}");
    }

    /// <summary>
    /// A ship with no orders crossing Ellie's sphere at 3.3 km/s, 1 km off her centre: e ≈ 7e5. It used to sit
    /// at the sphere's edge for good; now it passes her and leaves on the far side into the Sun's sphere.
    /// </summary>
    [Test]
    public void AShipWithNoOrders_CrossesEllieSphere()
    {
        var ship = ShipFactory.CreateShip(_design, _faction, _ellie, "Drifter");
        var now = ship.StarSysDateTime;
        double soi = _ellie.GetSOI_m();
        var pos = new Vector3(-0.99 * soi, 1000, 0);
        var vel = new Vector3(3300, 0, 0);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double myMass = massVolumeDB.MassDry;
        if (!_ellie.TryGetDataBlob<MassVolumeDB>(out var ellieMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double ellieMass = ellieMassVolumeDB.MassDry;
        ship.SetDataBlob(OrbitDB.FromVector(_ellie, myMass, ellieMass, pos, vel, now));
        if (!ship.TryGetDataBlob<OrbitDB>(out var start)) throw new KeyNotFoundException(nameof(OrbitDB));
        TestContext.Out.WriteLine($"mu {start.GravitationalParameter_m3S2:G4}, e {start.Eccentricity:G4}, a {start.SemiMajorAxis:G4}");
        Assert.That(start.Eccentricity, Is.GreaterThan(1e5), "a hyperbola too thin for the old Kepler solve");

        int shipId = ship.Id;
        string managerId = ship.Manager!.ManagerID;
        double lastX = double.NegativeInfinity;
        bool sawMiddle = false;
        for (int step = 1; step <= 12; step++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromSeconds(10));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
            Assert.That(_game.Systems.Single(s => s.ManagerID == managerId).TryGetEntityById(shipId, out ship), Is.True);
            if (ship.GetSOIParentEntity() != _ellie)
                break;
            if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            var rel = shipOrbitDB.GetPosition(_game.TimePulse.GameGlobalDateTime);
            Assert.That(rel.X, Is.GreaterThan(lastX + 30_000), $"step {step}: moves about 33 km in 10 s along the line");
            Assert.That(Math.Abs(rel.Y - 1000), Is.LessThan(50), $"step {step}: a straight line 1 km off her centre");
            if (Math.Abs(rel.X) < 20_000)
                sawMiddle = true;
            lastX = rel.X;
        }

        Assert.That(sawMiddle, Is.True, "passed her closest point");
        Assert.That(ship.GetSOIParentEntity(), Is.Not.EqualTo(_ellie), "left Ellie's sphere");
        var at = _game.TimePulse.GameGlobalDateTime;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var fromEllie = OrbitMath.GetAbsolutePosition(orbitDB, at)
            - OrbitMath.GetAbsolutePosition(_ellie.TryGetDataBlob<OrbitDB>(out var ellieOrbitDB) ? ellieOrbitDB : throw new KeyNotFoundException(nameof(OrbitDB)), at);
        Assert.That(fromEllie.X, Is.GreaterThan(0.99 * soi), "out the far side of Ellie");
    }

    [Test]
    [Category("Slow")]
    [Timeout(1_800_000)]
    public void LunaToEllie_MoveToFliesAndCaptures()
    {
        var ship = ShipInLowOrbit(_luna, "Luna-Ellie-flight");
        FlyAndCapture(ship, _ellie, "Luna");
    }

    [Test]
    [Category("Slow")]
    [Timeout(1_800_000)]
    public void MarsToLuna_MoveToFliesAndCaptures()
    {
        var ship = ShipInLowOrbit(_mars, "Mars-Luna-flight");
        FlyAndCapture(ship, _luna, "Mars");
    }

    void FlyAndCapture(Entity ship, Entity target, string start)
    {
        int shipId = ship.Id;
        int targetId = target.Id;
        string managerId = ship.Manager!.ManagerID;
        var plan = Newtonian(ship, target, ship.StarSysDateTime);
        Assert.That(plan.Feasible, Is.True, plan.Reason);
        TestContext.Out.WriteLine($"plan: {plan.DeltaV:N0} m/s, {plan.Reason}");
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double before = newtonThrustAbilityDB.DeltaV;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double fuelBefore = shipCargoStorageDB.GetMassStored(_methalox, false);
        DateTime arrive = ship.StarSysDateTime.AddSeconds(plan.EtaSeconds);

        // Only the flight matters here: without the colonies and the NPC minds a day runs in half the time.
        _game.Settings.FactionAiEnabled = false;
        foreach (var system in _game.Systems)
            foreach (var colony in system.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().ToList())
                system.TagEntityForRemoval(colony);

        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = targetId };
        AgentProcessor.AssignGoal(ship, goal);
        Assert.That(goal.Status, Is.Not.EqualTo(GoalStatus.Failed), goal.Message);

        SoiTransferAction? last = null;
        var parents = new System.Collections.Generic.List<string>();
        string lastStep = "";
        int maxDays = (int)(plan.EtaSeconds / 86400) + 60;
        for (int day = 0; day < maxDays; day++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(1));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
            Assert.That(_game.Systems.Single(s => s.ManagerID == managerId).TryGetEntityById(shipId, out ship), Is.True);
            var action = ship.TryGetDataBlob<ActionQueueDB>(out var queue)
                ? queue.ActionList.OfType<SoiTransferAction>().SingleOrDefault()
                : null;
            if (action != null)
                last = action;
            string parent = ship.GetSOIParentEntity()?.GetDefaultName() ?? "none";
            if (parents.Count == 0 || parents[^1] != parent)
                parents.Add(parent);
            string step = parent + " " + (action?.PhaseText ?? "done");
            if (step != lastStep)
                TestContext.Out.WriteLine($"{_game.TimePulse.GameGlobalDateTime:yyyy-MM-dd}: {step}");
            lastStep = step;
            if (action == null && ship.GetSOIParentEntity()?.Id == targetId)
                break;
            Assert.That(action, Is.Not.Null, $"day {day}: the transfer left the queue away from {target.GetDefaultName()}. {Describe(ship, last)}");
            Assert.That(action!.Status, Is.Not.EqualTo(ActionStatus.Failed), $"day {day}: {Describe(ship, action)}");
        }

        TestContext.Out.WriteLine("spheres: " + string.Join(" > ", parents));
        TestContext.Out.WriteLine(Describe(ship, last));
        Assert.That(parents.First(), Is.EqualTo(start));
        Assert.That(parents, Does.Contain(_earth.GetSOIParentEntity()!.GetDefaultName()), "crossed the Sun's sphere");
        Assert.That(parents, Does.Contain("Earth"), "passed through Earth's sphere");
        Assert.That(ship.GetSOIParentEntity()?.Id, Is.EqualTo(targetId), Describe(ship, last));
        Assert.That(ship.TryGetDataBlob<OrbitDB>(out var orbit), Is.True, Describe(ship, last));
        Assert.That(orbit!.Eccentricity, Is.LessThan(1), "bound. " + Describe(ship, last));
        if (!target.TryGetDataBlob<MassVolumeDB>(out var targetMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(orbit.Periapsis, Is.GreaterThan(targetMassVolumeDB.RadiusInM), "above the surface. " + Describe(ship, last));
        Assert.That(orbit.Apoapsis, Is.LessThan(target.GetSOI_m()), "inside the sphere. " + Describe(ship, last));
        Assert.That(_game.TimePulse.GameGlobalDateTime, Is.LessThan(arrive.AddDays(30)), Describe(ship, last));

        // Every burn came out of the tank: Δv spent is what the plan quoted plus the corrections.
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double spent = before - newtonThrustAbilityDB2.DeltaV;
        if (!ship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        double fuelUsed = fuelBefore - cargoStorageDB.GetMassStored(_methalox, false);
        TestContext.Out.WriteLine($"spent {spent:N0} m/s ({fuelUsed:N0} kg), planned {plan.DeltaV:N0} m/s, corrections {last?.CorrectionDeltaV ?? 0:N0} m/s");
        Assert.That(fuelUsed, Is.GreaterThan(0));
        Assert.That(spent, Is.GreaterThan(plan.DeltaV * 0.9), "no free Δv");
        Assert.That(spent, Is.LessThan(plan.DeltaV + PatchedConicPlanner.CorrectionAllowance * 2), "about the plan");
    }

    MoveOption Newtonian(Entity ship, Entity target, DateTime now)
        => MovePlanner.Evaluate(ship, target, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);

    Entity ShipInLowOrbit(Entity body, string name)
    {
        var ship = ShipFactory.CreateShip(_design, _faction, body, name);
        double added = CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, _fuelKg);
        Assert.That(added, Is.EqualTo(_fuelKg).Within(1), name);

        // Circular, prograde, in the body's own orbital plane.
        var now = ship.StarSysDateTime;
        if (!body.TryGetDataBlob<OrbitDB>(out var bodyOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        var bodyPos = bodyOrbit.GetPosition(now);
        var bodyVel = OrbitMath.InstantaneousOrbitalVelocityVector_m(bodyOrbit, now);
        Vector3 n = Vector3.Normalise(Vector3.Cross(bodyPos, bodyVel));
        Vector3 radial = Vector3.Normalise(bodyPos);
        double radius = OrbitMath.LowOrbitRadius(body);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double myMass = shipMassVolumeDB.MassDry;
        if (!body.TryGetDataBlob<MassVolumeDB>(out var bodyMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double bodyMass = bodyMassVolumeDB.MassDry;
        double sgp = GeneralMath.StandardGravitationalParameter(myMass + bodyMass);
        var pos = radial * radius;
        var vel = Vector3.Normalise(Vector3.Cross(n, pos)) * Math.Sqrt(sgp / radius);
        ship.SetDataBlob(OrbitDB.FromVector(body, myMass, bodyMass, pos, vel, now));
        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(body));
        return ship;
    }

    string Describe(Entity ship, SoiTransferAction? action)
    {
        string parent = ship.GetSOIParentEntity()?.GetDefaultName() ?? "none";
        string orbit = ship.TryGetDataBlob<OrbitDB>(out var o) ? $"e {o.Eccentricity:G4} peri {o.Periapsis:G6} apo {o.Apoapsis:G6}" : "no orbit";
        string phase = action == null ? "no action" : action.PhaseText + " " + action.Status + " " + action.Details;
        string log = ship.TryGetDataBlob<ShipLogDB>(out var book) ? string.Join(" | ", book.Entries.Select(e => e.Text)) : "";
        return $"{_game.TimePulse.GameGlobalDateTime:yyyy-MM-dd HH:mm} {parent} {orbit} {phase} log [{log}]";
    }
}
