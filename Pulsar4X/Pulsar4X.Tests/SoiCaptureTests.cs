using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// Slice 4 of movement-newtonian-soi-capture. One level in and one level out.
/// A fresh Early Tech game per test, so a thirty-day pulse does not move the
/// phasing fixture's clock. The ship is placed in the moon's plane and both
/// the ship and Luna are snapped to the departure, so the wait is minutes.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SoiCaptureTests
{
    const string BaseMod = "Pulsar4x";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;
    Entity _luna = null!;
    Entity _starship = null!;
    ShipDesign _design = null!;
    ICargoable _methalox = null!;
    double _fuelKg;

    [SetUp]
    public void StartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == BaseMod).Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), EarlyTech);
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
        _starship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == _faction.Id);
        _earth = _starship.GetSOIParentEntity()!;
        if (!_earth!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        _luna = orbitDB.Children.First(c => c.GetName(_faction.Id) == "Luna");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _methalox = factionFactionInfoDB.Data.CargoGoods.GetAny("methalox")!;
        if (!_starship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        _fuelKg = cargoStorageDB.GetMassStored(_methalox!, false);
        Assert.That(_fuelKg, Is.GreaterThan(0));
        Assert.That(_earth, Is.Not.Null);
        Assert.That(_luna, Is.Not.Null);
    }

    [Test]
    public void EarthToLuna_PlansATransferAndNoWarp()
    {
        var ship = ShipInLunasPlane("Planner");
        SnapToWindow(ship, _luna, _earth);
        var now = ship.StarSysDateTime;

        var transfer = MovePlanner.Evaluate(ship, _luna, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(transfer.Feasible, Is.True, transfer.Reason);
        Assert.That(transfer.SoiTransfer, Is.True, transfer.Reason);
        Assert.That(transfer.Interplanetary, Is.False, transfer.Reason);
        Assert.That(MovePlanner.Evaluate(ship, _luna, now).Single(o => o.Mode == MoveMode.Warp).Feasible, Is.False);

        Assert.That(MovePlanner.TryBuildMoveActions(ship, _luna, out var actions, out string why, now), Is.True, why);
        Assert.That(actions.OfType<WarpMoveAction>(), Is.Empty);
        Assert.That(actions.OfType<SoiTransferAction>().Count(), Is.EqualTo(1));
    }

    [Test]
    public void EarthToLuna_CapturesWithinThirtyDays()
    {
        var ship = ShipInLunasPlane("Outbound");
        SnapToWindow(ship, _luna, _earth);
        double planned = PlannedDeltaV(ship, _luna);
        double fuelBefore = Fuel(ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double wet = massVolumeDB.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;

        var goal = OrderMove(ship, _luna);
        Pulse(30);

        AssertCaptured(ship, _luna, goal, fuelBefore, wet, ve, planned);
        Assert.That(LogText(ship), Does.Contain("Arrived at Luna"));
        Assert.That(LogText(ship), Does.Contain("Departure burn"));
        Assert.That(LogText(ship), Does.Contain("Capture burn"));
    }

    /// <summary>
    /// ADA-346. The closed-form aim used to put the arrival hyperbola's periapsis off the
    /// parking altitude (in play, 1,706 km at Luna, under the 1,737 km surface). The planner
    /// now coasts the transfer into the sphere and moves the aim until the periapsis is
    /// parking (1.1 radii, about 1,911 km), and the capture circularises there.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void EarthToLuna_ArrivalPeriapsisIsTheParkingAltitude(bool inLunasPlane)
    {
        var ship = inLunasPlane ? ShipInLunasPlane("Aimed") : FuelledShip("AimedLeo", _earth);
        double parking = OrbitMath.LowOrbitRadius(_luna);
        var goal = OrderMove(ship, _luna);
        double entryPeri = double.NaN;
        for (int i = 0; i < 30 * 24 * 6 && goal.Status != GoalStatus.Completed; i++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(10));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
            if (double.IsNaN(entryPeri) && ship.GetSOIParentEntity() == _luna)
            {
                if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
                entryPeri = shipOrbitDB.Periapsis;
            }
        }

        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), Describe(ship, goal));
        Assert.That(entryPeri, Is.EqualTo(parking).Within(parking * 0.01),
            $"arrival periapsis {entryPeri / 1000:F0} km, parking {parking / 1000:F0} km. {Describe(ship, goal)}");
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Periapsis, Is.EqualTo(parking).Within(parking * 0.01), Describe(ship, goal));
        Assert.That(orbit.Eccentricity, Is.LessThan(0.01), Describe(ship, goal));
    }

    /// <summary>
    /// ADA-346. A time step that carries the ship under parking on a periapsis that would
    /// hit the ground lifts it to a circular parking orbit. That used to be free; it now
    /// burns the capture from the tank, and the position moves with the new orbit at once.
    /// </summary>
    [Test]
    public void CaptureBelowParking_ChargesTheBurn_AndMovesThePosition()
    {
        var ship = FuelledShip("Undershoot", _luna);
        var now = ship.StarSysDateTime;
        double mu = OrbitMath.SGP(_luna, ship);
        double parking = OrbitMath.LowOrbitRadius(_luna);
        double rp = 1_706e3;
        double r = 1_850e3;
        double vInf = 800;
        double vp = Math.Sqrt(vInf * vInf + 2 * mu / rp);
        double speed = Math.Sqrt(vInf * vInf + 2 * mu / r);
        double tangential = rp * vp / r;
        double radial = -Math.Sqrt(speed * speed - tangential * tangential);
        var pos = new Vector3(r, 0, 0);
        var vel = new Vector3(radial, tangential, 0);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double myMass = shipMassVolumeDB.MassDry;
        if (!_luna.TryGetDataBlob<MassVolumeDB>(out var lunaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double lunaMass = lunaMassVolumeDB.MassDry;
        ship.SetDataBlob(OrbitDB.FromVector(_luna, myMass, lunaMass, pos, vel, now));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Periapsis, Is.EqualTo(rp).Within(1000));

        var transfer = SoiTransferAction.CreateCommand(ship, _luna, now);
        SetField(transfer, "_planned", true);
        SetField(transfer, "_phase", Enum.Parse(typeof(SoiTransferAction).GetNestedType("Phase", BindingFlags.NonPublic)!, "Capture"));
        double fuelBefore = Fuel(ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double wet = massVolumeDB.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = shipNewtonThrustAbilityDB.ExhaustVelocity;

        transfer.Execute(now);

        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbit.Eccentricity, Is.LessThan(0.01));
        Assert.That(orbit.SemiMajorAxis, Is.EqualTo(parking).Within(1000));
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.RelativePosition.Length(), Is.EqualTo(parking).Within(1000));
        double circular = Math.Sqrt(mu / parking);
        double dv = (vel - new Vector3(0, circular, 0)).Length();
        double expected = OrbitMath.TsiolkovskyFuelUse(wet, ve, dv);
        Assert.That(fuelBefore - Fuel(ship), Is.EqualTo(expected).Within(expected * 0.01),
            $"capture {dv:F0} m/s. {LogText(ship)}");
        Assert.That(LogText(ship), Does.Contain("Capture burn"));
    }

    /// <summary>
    /// ADA-346. The cargo range check read <see cref="PositionDB"/>, which follows an orbit only
    /// every few minutes, so just after a capture it still saw the arrival point at the sphere edge.
    /// </summary>
    [Test]
    public void LegOf_ReadsTheOrbit_NotAStalePosition()
    {
        var a = ShipInLowLunaOrbit("LegA");
        var b = ShipInLowLunaOrbit("LegB");
        if (!a.TryGetDataBlob<PositionDB>(out var aPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        aPositionDB.RelativePosition = new Vector3(60_000e3, 0, 0);

        var leg = SurfaceLaunch.LegOf(a, b);
        Assert.That(leg.Dv_mps, Is.LessThan(1), $"{leg.Dv_mps:F0} m/s between two ships on one low orbit");
    }

    static void SetField(object target, string name, object value)
        => target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    /// <summary>No fuel at our colonies, so a ship does not fill up on arrival and the fuel it burnt can be read off its tank.</summary>
    static void EmptyOurDepots(Entity ship)
    {
        FuelSituation.TryGetFuelMass(ship, out var fuel, out _, out _);
        foreach (var colony in ship.Manager!.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
        {
            var store = colony.Blob<CargoStorageDB>();
            if (colony.FactionOwnerID == ship.FactionOwnerID)
                store.RemoveCargoByUnit(fuel, store.GetUnitsStored(fuel, false));
        }
    }

    [Test]
    public void LunaToEarth_CapturesWithinThirtyDays()
    {
        var ship = ShipInLowLunaOrbit("Return");
        EmptyOurDepots(ship);
        // The engines' own capture is what is measured: no air to brake in.
        _earth.RemoveDataBlob<AtmosphereDB>();
        double planned = PlannedDeltaV(ship, _earth);
        double fuelBefore = Fuel(ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double wet = massVolumeDB.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;

        var goal = OrderMove(ship, _earth);
        Pulse(30);

        AssertCaptured(ship, _earth, goal, fuelBefore, wet, ve, planned);
        Assert.That(LogText(ship), Does.Contain("Arrived at Earth"));
        Assert.That(LogText(ship), Does.Contain("Departure burn"));
        Assert.That(LogText(ship), Does.Contain("Capture burn"));
    }

    /// <summary>
    /// A capture that undershoots parking can leave a circular orbit a few km
    /// under the surface. Preview and the move-to-parent order must still work.
    /// </summary>
    [Test]
    public void LunaToEarth_FromSlightlySubsurfaceOrbit_CapturesWithinThirtyDays()
    {
        var ship = ShipInLowLunaOrbit("ReturnFromUndershoot");
        EmptyOurDepots(ship);
        // The engines' own capture is what is measured: no air to brake in.
        _earth.RemoveDataBlob<AtmosphereDB>();
        double surface = _luna.Blob<MassVolumeDB>().RadiusInM;
        var moon = MoonState(_luna, ship.StarSysDateTime);
        Vector3 normal = Vector3.Normalise(Vector3.Cross(moon.pos, moon.vel));
        PlaceCircular(ship, _luna, normal, moon.pos, surface - 3500);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Periapsis, Is.LessThan(surface));

        var preview = MovePlanner.Preview(ship, _earth, ship.StarSysDateTime);
        Assert.That(preview.Feasible, Is.True, preview.Reason);

        double planned = PlannedDeltaV(ship, _earth);
        double fuelBefore = Fuel(ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double wet = massVolumeDB2.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;

        var goal = OrderMove(ship, _earth);
        Pulse(30);

        AssertCaptured(ship, _earth, goal, fuelBefore, wet, ve, planned);
        Assert.That(LogText(ship), Does.Contain("Arrived at Earth"));
        Assert.That(LogText(ship), Does.Contain("Departure burn"));
        Assert.That(LogText(ship), Does.Contain("Capture burn"));
    }

    [Test]
    public void ShortTank_RefusesBeforeBurning()
    {
        var ship = ShipInLunasPlane("Short");
        SnapToWindow(ship, _luna, _earth);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double dry = massVolumeDB.MassDry;
        double want = dry * (Math.Exp(2000.0 / ve) - 1.0);
        double before = Fuel(ship);
        double moved = CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, want - before);
        Assert.That(moved, Is.EqualTo(want - before).Within(1));
        double fuel = Fuel(ship);
        Assert.That(fuel, Is.EqualTo(want).Within(1));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB2.DeltaV, Is.InRange(1800, 2200));

        var now = ship.StarSysDateTime;
        var transfer = MovePlanner.Evaluate(ship, _luna, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(transfer.Feasible, Is.False, transfer.Reason);
        Assert.That(transfer.Reason, Does.Contain("Δv"));
        Assert.That(MovePlanner.TryBuildMoveActions(ship, _luna, out var actions, out string why, now), Is.False, why);
        Assert.That(why, Does.Contain("Δv"));
        Assert.That(actions, Is.Empty);
        Assert.That(Fuel(ship), Is.EqualTo(fuel).Within(0.001));
    }

    [Test]
    public void ShortTank_PreviewListsOrbitsInsideTheTank()
    {
        var ship = ShipInLunasPlane("Preview");
        var full = MovePlanner.Preview(ship, _luna, ship.StarSysDateTime);
        Assert.That(full.Feasible, Is.True, DescribePreview(full));
        Assert.That(full.RefusedForDeltaV, Is.False);
        Assert.That(full.Alternatives, Is.Empty);
        Assert.That(full.DeltaV, Is.GreaterThan(3000), DescribePreview(full));

        // Departure from low Earth orbit is about 3.03 km/s, so 3 km/s cannot
        // finish any lunar arrival. The offer list is the band under the low
        // circular trip and over that departure burn.
        DrainTo(ship, 3000);
        var poor = MovePlanner.Preview(ship, _luna, ship.StarSysDateTime);
        Assert.That(poor.Feasible, Is.False, DescribePreview(poor));
        Assert.That(poor.Reason, Does.Contain("Δv"));
        Assert.That(poor.RefusedForDeltaV, Is.True);
        Assert.That(poor.Alternatives, Is.Empty, DescribePreview(poor));

        DrainTo(ship, 3500);
        var mid = MovePlanner.Preview(ship, _luna, ship.StarSysDateTime);
        Assert.That(mid.Feasible, Is.False,
            $"low circular {full.DeltaV:F0} m/s. {DescribePreview(mid)}");
        Assert.That(mid.Reason, Does.Contain("Δv"));
        Assert.That(mid.RefusedForDeltaV, Is.True);
        Assert.That(mid.Alternatives, Is.Not.Empty,
            $"low circular {full.DeltaV:F0} m/s. {DescribePreview(mid)}");
        Assert.That(mid.Alternatives.Count, Is.LessThanOrEqualTo(3));
        double previous = 0;
        foreach (var alt in mid.Alternatives)
        {
            Assert.That(alt.DeltaV, Is.LessThanOrEqualTo(mid.Have + 1), DescribePreview(mid));
            Assert.That(alt.DeltaV, Is.GreaterThanOrEqualTo(previous));
            Assert.That(alt.Periapsis, Is.GreaterThan(0));
            previous = alt.DeltaV;
        }

        var offer = mid.Alternatives[0];
        Assert.That(MovePlanner.TryBuildMoveActions(
            ship, _luna, out var actions, out string why, ship.StarSysDateTime,
            null, offer.Periapsis, offer.Apoapsis), Is.True, why + " " + DescribePreview(mid));
        var action = actions.OfType<SoiTransferAction>().Single();
        Assert.That(action.ArrivalPeriapsis, Is.EqualTo(offer.Periapsis).Within(1));
        Assert.That(action.ArrivalApoapsis, Is.EqualTo(offer.Apoapsis).Within(1));

        var mars = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<OrbitDB>())
            .First(body => body.GetName(_faction.Id) == "Mars");
        var far = MovePlanner.Preview(ship, mars, ship.StarSysDateTime);
        Assert.That(far.Feasible, Is.False, DescribePreview(far));
        Assert.That(far.Reason, Does.Contain("Δv"), DescribePreview(far));
        Assert.That(far.RefusedForDeltaV, Is.True, DescribePreview(far));
        Assert.That(far.Alternatives, Is.Empty, DescribePreview(far));
    }

    [Test]
    public void CoastingTransfer_ResumesAfterSave()
    {
        var ship = ShipInLunasPlane("Coaster");
        SnapToWindow(ship, _luna, _earth);
        double planned = PlannedDeltaV(ship, _luna);
        double fuelBefore = Fuel(ship);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double wet = massVolumeDB.MassTotal;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;
        OrderMove(ship, _luna);
        Pulse(0.5);

        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(_earth), Describe(ship, null));
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var coasting = actionQueueDB.ActionList.OfType<SoiTransferAction>().Single();
        Assert.That(coasting.Status, Is.EqualTo(ActionStatus.Running), coasting.DetailText);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Eccentricity, Is.GreaterThan(0.1), Describe(ship, null));

        int cargoIds = _game.EntityIDCounter;
        int nextId = _game.NextEntityID;
        int shipId = ship.Id;
        var managerId = ship.Manager!.ManagerID;
        try
        {
            nextId = _game.NextEntityID;
            cargoIds = _game.EntityIDCounter;
            string json = Game.Save(_game);
            _game.NextEntityID = 0;
            _game.EntityIDCounter = 0;
            var loaded = Game.Load(json);
            loaded.Settings.EnforceSingleThread = true;
            var loadedSys = loaded.Systems.Single(system => system.ManagerID == managerId);
            Assert.That(loadedSys.TryGetEntityById(shipId, out var loadedShip), Is.True);
            if (!loadedShip.TryGetDataBlob<ActionQueueDB>(out var loadedShipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
            var resumed = loadedShipActionQueueDB.ActionList.OfType<SoiTransferAction>().Single();
            Assert.That(resumed.Status, Is.EqualTo(ActionStatus.Running), resumed.DetailText);

            loaded.TimePulse.TimeStep(loaded.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(30));
            Assert.That(loaded.TimePulse.LastFault, Is.Null, loaded.TimePulse.LastFault?.Report);
            Assert.That(loadedShip.GetSOIParentEntity()!.Id, Is.EqualTo(_luna.Id), Describe(loadedShip, null));
            if (!loadedShip.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
            if (!loadedShip.TryGetDataBlob<ShipLogDB>(out var shipLogDB)) throw new KeyNotFoundException(nameof(ShipLogDB));
            var done = shipLogDB.Entries.Any(entry => entry.Text.Contains("Arrived at Luna"))
                || (loadedShip.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB2) ? actionQueueDB2 : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.OfType<SoiTransferAction>()
                    .Any(action => action.Details.StartsWith("Elliptical orbit"));
            if (!done)
                Assert.That(orbit.Eccentricity, Is.LessThan(0.05), Describe(loadedShip, null));
            if (!loadedShip.TryGetDataBlob<CargoStorageDB>(out var loadedShipCargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
            double used = fuelBefore - loadedShipCargoStorageDB.GetMassStored(_methalox, false);
            double expected = OrbitMath.TsiolkovskyFuelUse(wet, ve, planned);
            Assert.That(used, Is.EqualTo(expected).Within(Math.Max(1, expected * 0.05)), Describe(loadedShip, null));
        }
        finally
        {
            if (_game.EntityIDCounter < cargoIds)
                _game.EntityIDCounter = cargoIds;
            if (_game.NextEntityID < nextId)
                _game.NextEntityID = nextId;
        }
    }

    [Test]
    public void EarthToMars_PlansAPatchedConicTransfer()
    {
        var mars = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<OrbitDB>())
            .First(body => body.GetName(_faction.Id) == "Mars");
        var now = _starship.StarSysDateTime;
        var options = MovePlanner.Evaluate(_starship, mars, now);
        var transfer = options.Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(transfer.Feasible, Is.True, transfer.Reason);
        Assert.That(transfer.SoiTransfer, Is.True, transfer.Reason);
        Assert.That(transfer.Interplanetary, Is.True);
        Assert.That(transfer.Reason, Does.Contain("Transfer to Mars, depart "));
        Assert.That(transfer.Reason, Does.Contain("arrive "));
        int departAt = transfer.Reason.IndexOf("depart ", StringComparison.Ordinal);
        var departStamp = transfer.Reason.Substring(departAt + "depart ".Length, 19);
        var departWhen = DateTime.ParseExact(departStamp, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(transfer.DepartSeconds, Is.EqualTo(Math.Max(0, (departWhen - now).TotalSeconds)).Within(1.5));
        var preview = MovePlanner.Preview(_starship, mars, now);
        Assert.That(preview.Feasible, Is.True, preview.Reason);
        Assert.That(preview.DepartInSeconds, Is.EqualTo(transfer.DepartSeconds).Within(1.5));
        Assert.That(preview.EtaSeconds, Is.GreaterThan(preview.DepartInSeconds));
        Assert.That(options.Single(o => o.Mode == MoveMode.Warp).Feasible, Is.False);
        Assert.That(options.Single(o => o.Mode == MoveMode.Warp).Reason, Does.Contain("no warp drive"));

        Assert.That(MovePlanner.TryBuildMoveActions(_starship, mars, out var actions, out string why, now), Is.True, why);
        Assert.That(actions.OfType<SoiTransferAction>().Count(), Is.EqualTo(1));
        Assert.That(actions.OfType<WarpMoveAction>(), Is.Empty);

        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = mars.Id };
        AgentProcessor.AssignGoal(_starship, goal);
        Assert.That(goal.Status, Is.Not.EqualTo(GoalStatus.Failed), goal.Message);
        if (!_starship.TryGetDataBlob<ActionQueueDB>(out var starshipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        Assert.That(starshipActionQueueDB.ActionList.OfType<SoiTransferAction>().Count(), Is.EqualTo(1));
    }

    /// <summary>
    /// The return from low Luna orbit must aim at Earth's low orbit, not overshoot it.
    /// A first aim that dives into Earth used to be raised by a fixed factor and kept,
    /// so the ship arrived thousands of kilometres high and the departure burn was short.
    /// Several starting phases, since the sphere exit point moves with the burn.
    /// </summary>
    [TestCase(0.0, 0.0)]
    [TestCase(90.0, 0.0)]
    [TestCase(200.0, 0.0)]
    [TestCase(300.0, 0.0)]
    [TestCase(0.0, 30_000e3)]
    public void LunaToEarth_PlanAimsAtEarthLowOrbit(double phaseDeg, double arrival)
    {
        var ship = FuelledShip("Aim" + phaseDeg, _luna);
        var now = ship.StarSysDateTime;
        var moon = MoonState(_luna, now);
        Vector3 normal = Vector3.Normalise(Vector3.Cross(moon.pos, moon.vel));
        double a = phaseDeg * Math.PI / 180.0;
        Vector3 x = Vector3.Normalise(moon.pos - normal * Vector3.Dot(moon.pos, normal));
        Vector3 y = Vector3.Cross(normal, x);
        PlaceCircular(ship, _luna, normal, x * Math.Cos(a) + y * Math.Sin(a), OrbitMath.LowOrbitRadius(_luna));

        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double budget = newtonThrustAbilityDB.DeltaV;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!_luna.TryGetDataBlob<OrbitDB>(out var lunaOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var plan = SoiTransferMath.Evaluate(
            ship, _earth, _luna, orbitDB, lunaOrbitDB, now, budget, arrival);
        Assert.That(plan.Kind, Is.EqualTo(SoiTransferMath.Kind.Ready), plan.Reason);

        double target = arrival > 0 ? arrival : OrbitMath.LowOrbitRadius(_earth);
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double surface = earthMassVolumeDB.RadiusInM;
        double peri = PredictedParentPeriapsis(plan, ship, _luna, _earth);
        var startV = OrbitalMath.GetStateVectors(plan.Start, plan.DepartAt).velocity;
        var endV = OrbitalMath.GetStateVectors(plan.End, plan.DepartAt).velocity;
        double departDv = ((Vector3)endV - (Vector3)startV).Length();
        string why = $"phase {phaseDeg} depart dv {departDv:F2} m/s total {plan.DeltaV:F1} m/s "
            + $"Earth periapsis {peri / 1000:F0} km, target {target / 1000:F0} km";
        TestContext.Out.WriteLine(why);
        Assert.That(peri, Is.GreaterThan(surface), why);
        Assert.That(peri, Is.GreaterThanOrEqualTo(target * 0.999).And.LessThanOrEqualTo(target * 1.05), why);
    }

    /// <summary>
    /// Earth periapsis of a planned up transfer: coast the moon-frame escape out to
    /// the sphere edge, add the moon's state there, and read the Earth conic.
    /// </summary>
    static double PredictedParentPeriapsis(SoiTransferMath.Plan plan, Entity ship, Entity moon, Entity parent)
    {
        double soi = moon.GetSOI_m();
        var esc = plan.End;
        double hi = 30;
        while (OrbitalMath.GetPosition(esc, plan.DepartAt.AddSeconds(hi)).Length() < soi)
            hi *= 2;
        double lo = 0;
        for (int i = 0; i < 50; i++)
        {
            double mid = (lo + hi) / 2;
            if (OrbitalMath.GetPosition(esc, plan.DepartAt.AddSeconds(mid)).Length() < soi)
                lo = mid;
            else
                hi = mid;
        }
        var at = plan.DepartAt.AddSeconds(hi);
        var rel = State3(esc, at);
        if (!moon.TryGetDataBlob<OrbitDB>(out var moonOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var moonKE = moonOrbitDB.GetElements();
        var m = State3(moonKE, at);
        var parentKE = OrbitalMath.KeplerFromPositionAndVelocity(
            OrbitMath.SGP(parent, ship), rel.pos + m.pos, rel.vel + m.vel, at);
        return parentKE.SemiMajorAxis * (1.0 - parentKE.Eccentricity);
    }

    /// <summary>State with the out-of-plane velocity kept, as the planner's sphere exit uses.</summary>
    static (Vector3 pos, Vector3 vel) State3(KeplerElements ke, DateTime t)
    {
        Vector3 pos = OrbitalMath.GetPosition(ke, t);
        double ta = OrbitalMath.TrueAnomalyFromTime(
            ke.StandardGravParameter, ke.SemiMajorAxis, ke.Eccentricity, ke.MeanAnomalyAtEpoch, (t - ke.Epoch).TotalSeconds);
        Vector3 vel = OrbitalMath.ParentLocalVeclocityVector(
            ke.StandardGravParameter, pos, ke.SemiMajorAxis, ke.Eccentricity, ta, ke.AoP, ke.Inclination, ke.LoAN);
        return (pos, vel);
    }

    Entity ShipInLunasPlane(string name)
    {
        var ship = FuelledShip(name, _earth);
        var moon = MoonState(_luna, ship.StarSysDateTime);
        Vector3 normal = Vector3.Normalise(Vector3.Cross(moon.pos, moon.vel));
        PlaceCircular(ship, _earth, normal, moon.pos, OrbitMath.LowOrbitRadius(_earth));
        return ship;
    }

    Entity ShipInLowLunaOrbit(string name)
    {
        var ship = FuelledShip(name, _luna);
        var moon = MoonState(_luna, ship.StarSysDateTime);
        Vector3 normal = Vector3.Normalise(Vector3.Cross(moon.pos, moon.vel));
        PlaceCircular(ship, _luna, normal, moon.pos, OrbitMath.LowOrbitRadius(_luna));
        return ship;
    }

    Entity FuelledShip(string name, Entity parent)
    {
        var ship = ShipFactory.CreateShip(_design, _faction, parent, name);
        double added = CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, _fuelKg);
        Assert.That(added, Is.EqualTo(_fuelKg).Within(1), name);
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB.DeltaV, Is.GreaterThan(10_000), name);
        return ship;
    }

    static void PlaceCircular(Entity ship, Entity parent, Vector3 normal, Vector3 radialHint, double radius)
    {
        var now = ship.StarSysDateTime;
        Vector3 n = Vector3.Normalise(normal);
        Vector3 radial = radialHint - n * Vector3.Dot(radialHint, n);
        if (radial.Length() < 1)
            radial = Vector3.Cross(n, new Vector3(0, 0, 1));
        radial = Vector3.Normalise(radial);
        var pos = radial * radius;
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double myMass = massVolumeDB.MassDry;
        if (!parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double parentMass = parentMassVolumeDB.MassDry;
        double sgp = GeneralMath.StandardGravitationalParameter(myMass + parentMass);
        double speed = Math.Sqrt(sgp / radius);
        var vel = Vector3.Normalise(Vector3.Cross(n, pos)) * speed;
        ship.SetDataBlob(OrbitDB.FromVector(parent, myMass, parentMass, pos, vel, now));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Eccentricity, Is.LessThan(0.01));
    }

    /// <summary>
    /// Advance the ship and the moon to the planned departure and install that
    /// state at the current time. Relative phase is unchanged, so the next
    /// window is now rather than a synodic month away.
    /// </summary>
    void SnapToWindow(Entity ship, Entity moon, Entity earth)
    {
        var now = ship.StarSysDateTime;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double budget = newtonThrustAbilityDB.DeltaV;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!moon.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
        var first = SoiTransferMath.Evaluate(
            ship, moon, earth, orbitDB, orbitDB2, now, budget);
        Assert.That(first.Kind, Is.EqualTo(SoiTransferMath.Kind.Ready), first.Reason);

        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB3)) throw new KeyNotFoundException(nameof(OrbitDB));
        var shipAt = OrbitalMath.GetStateVectors(orbitDB3.GetElements(), first.DepartAt);
        if (!moon.TryGetDataBlob<OrbitDB>(out var orbitDB4)) throw new KeyNotFoundException(nameof(OrbitDB));
        var moonAt = OrbitalMath.GetStateVectors(orbitDB4.GetElements(), first.DepartAt);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double shipMass = massVolumeDB.MassDry;
        if (!moon.TryGetDataBlob<MassVolumeDB>(out var moonMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double moonMass = moonMassVolumeDB.MassDry;
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double earthMass = massVolumeDB2.MassDry;
        ship.SetDataBlob(OrbitDB.FromVector(
            earth, shipMass, earthMass, shipAt.position, (Vector3)shipAt.velocity, now));
        moon.SetDataBlob(OrbitDB.FromVector(
            earth, moonMass, earthMass, moonAt.position, (Vector3)moonAt.velocity, now));

        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB5)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!moon.TryGetDataBlob<OrbitDB>(out var orbitDB6)) throw new KeyNotFoundException(nameof(OrbitDB));
        var again = SoiTransferMath.Evaluate(
            ship, moon, earth, orbitDB5, orbitDB6, now, budget);
        Assert.That(again.Kind, Is.EqualTo(SoiTransferMath.Kind.Ready), again.Reason);
        double waitMin = (again.DepartAt - now).TotalMinutes;
        Assert.That(waitMin, Is.GreaterThanOrEqualTo(0).And.LessThan(180),
            $"departure wait {waitMin:F1} min. {again.Reason}");
    }

    static double PlannedDeltaV(Entity ship, Entity target)
    {
        var now = ship.StarSysDateTime;
        var option = MovePlanner.Evaluate(ship, target, now).Single(o => o.Mode == MoveMode.NewtonianTransfer);
        Assert.That(option.Feasible, Is.True, option.Reason);
        Assert.That(option.SoiTransfer, Is.True, option.Reason);
        Assert.That(option.DeltaV, Is.GreaterThan(1000), option.Reason);
        return option.DeltaV;
    }

    Goal OrderMove(Entity ship, Entity target)
    {
        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = target.Id };
        AgentProcessor.AssignGoal(ship, goal);
        Assert.That(goal.Status, Is.Not.EqualTo(GoalStatus.Failed), goal.Message + " " + Describe(ship, goal));
        return goal;
    }

    void Pulse(double days)
    {
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromDays(days));
        Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
    }

    void AssertCaptured(Entity ship, Entity target, Goal goal, double fuelBefore, double wet, double ve, double plannedDv)
    {
        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(target), Describe(ship, goal));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        bool ellipse = LogText(ship).Contains("Elliptical orbit")
            || (ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB) ? shipActionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.Any(action => action.Details.StartsWith("Elliptical orbit"));
        if (!ellipse)
            Assert.That(orbit.Eccentricity, Is.LessThan(0.05), Describe(ship, goal));
        if (!target.TryGetDataBlob<MassVolumeDB>(out var targetMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double surface = targetMassVolumeDB.RadiusInM;
        Assert.That(orbit.Periapsis, Is.GreaterThan(surface), Describe(ship, goal));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), Describe(ship, goal));
        double used = fuelBefore - Fuel(ship);
        double expected = OrbitMath.TsiolkovskyFuelUse(wet, ve, plannedDv);
        Assert.That(used, Is.EqualTo(expected).Within(Math.Max(1, expected * 0.05)),
            $"used {used:F0} kg, tsiolkovsky {expected:F0} kg for {plannedDv:F0} m/s. {Describe(ship, goal)}");
    }

    double Fuel(Entity ship) => (ship.TryGetDataBlob<CargoStorageDB>(out var shipCargoStorageDB) ? shipCargoStorageDB : throw new KeyNotFoundException(nameof(CargoStorageDB))).GetMassStored(_methalox, false);

    void DrainTo(Entity ship, double dv)
    {
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double ve = newtonThrustAbilityDB.ExhaustVelocity;
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double dry = massVolumeDB.MassDry;
        double want = dry * (Math.Exp(dv / ve) - 1.0);
        double before = Fuel(ship);
        double moved = CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, want - before);
        Assert.That(moved, Is.EqualTo(want - before).Within(1));
        Assert.That(Fuel(ship), Is.EqualTo(want).Within(1));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB2)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        Assert.That(newtonThrustAbilityDB2.DeltaV, Is.EqualTo(dv).Within(dv * 0.1));
    }

    static string DescribePreview(TripPreview preview)
    {
        string alts = preview.Alternatives.Count == 0
            ? "none"
            : string.Join("; ", preview.Alternatives.Select(alt =>
                $"{alt.Label} {alt.DeltaV:F0} m/s peri {alt.Periapsis:F0} apo {alt.Apoapsis:F0}"));
        return $"feasible {preview.Feasible} dvRefuse {preview.RefusedForDeltaV} "
            + $"need {preview.DeltaV:F0} have {preview.Have:F0} '{preview.Reason}' alts [{alts}]";
    }

    static string LogText(Entity ship)
    {
        if (!ship.TryGetDataBlob<ShipLogDB>(out var book))
            return "";
        return string.Join(" | ", book.Entries.Select(entry => entry.Text));
    }

    string Describe(Entity ship, Goal? goal)
    {
        string parent = ship.GetSOIParentEntity()?.GetName(_faction.Id) ?? "none";
        string orbit = ship.TryGetDataBlob<OrbitDB>(out var body)
            ? $"e={body.Eccentricity:F4} a={body.SemiMajorAxis / 1000:F0} km"
            : "no orbit";
        string actions = ship.TryGetDataBlob<ActionQueueDB>(out var queue)
            ? string.Join("; ", queue.ActionList.Select(action => $"{action.Name} {action.Status} {action.DetailText}"))
            : "no queue";
        return $"parent={parent} {orbit} goal={goal?.Status} '{goal?.Message}' actions=[{actions}] log=[{LogText(ship)}]";
    }

    static (Vector3 pos, Vector3 vel) MoonState(Entity moon, DateTime at)
    {
        if (!moon.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var state = OrbitalMath.GetStateVectors(orbitDB.GetElements(), at);
        return (state.position, (Vector3)state.velocity);
    }
}
