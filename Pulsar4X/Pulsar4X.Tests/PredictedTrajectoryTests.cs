using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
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
/// The selected ship's predicted trajectory across sphere crossings: the engine's path
/// (<see cref="PredictedTrajectory"/>, projected as <see cref="PredictedTrajectoryView"/>) and the
/// client's pure arc and dash geometry (<see cref="PredictedTrajectoryGeometry"/>).
/// </summary>
[TestFixture]
[NonParallelizable]
public class PredictedTrajectoryTests
{
    const string BaseMod = "Pulsar4x";
    const string EarlyTech = "Pulsar4x.Scenario.EarlyTech";

    Game _game = null!;
    Entity _faction = null!;
    Entity _earth = null!;
    Entity _luna = null!;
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
        var starship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>()).Single(s => s.FactionOwnerID == _faction.Id);
        _earth = starship.GetSOIParentEntity()!;
        if (!_earth!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        _luna = orbitDB.Children.First(c => c.GetName(_faction.Id) == "Luna");
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _design = factionInfoDB.ShipDesigns["early-ship-design-starship"];
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _methalox = factionFactionInfoDB.Data.CargoGoods.GetAny("methalox")!;
        if (!starship.TryGetDataBlob<CargoStorageDB>(out var cargoStorageDB)) throw new KeyNotFoundException(nameof(CargoStorageDB));
        _fuelKg = cargoStorageDB.GetMassStored(_methalox!, false);
    }

    // ----- snapshot projection from SoiTransferAction -----

    [Test]
    public void PlanUp_LunaToEarth_DrawsEscapeToLunasSphere_ThenTheEarthOrbit()
    {
        var ship = FuelledShip("Up", _luna);
        PlaceCircular(ship, _luna, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_luna));
        var now = ship.StarSysDateTime;
        Plan(ship, _earth, now);

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.TargetId, Is.EqualTo(_earth.Id));
        // The coast on the parking orbit to the window, the escape, the Earth orbit.
        Assert.That(view.Legs.Count, Is.EqualTo(3), Describe(view));
        Assert.That(view.Crossings.Count, Is.EqualTo(1), Describe(view));
        Assert.That(view.Legs[0].Until, Is.EqualTo(view.Legs[1].From), "the coast ends where the escape starts");

        var escape = view.Legs[1];
        var crossing = view.Crossings[0];
        Assert.That(escape.Conic.ParentId, Is.EqualTo(_luna.Id));
        Assert.That(escape.AnchorId, Is.EqualTo(_luna.Id));
        Assert.That(escape.From, Is.GreaterThanOrEqualTo(now));
        Assert.That(crossing.Exit, Is.True);
        Assert.That(crossing.FromBodyId, Is.EqualTo(_luna.Id));
        Assert.That(crossing.ToBodyId, Is.EqualTo(_earth.Id));
        Assert.That(escape.Until, Is.EqualTo(crossing.At));

        // The client reads the conic back from the view: it ends on Luna's sphere, at the marker.
        double soi = _luna.GetSOI_m();
        var exitPos = OrbitalMath.GetPosition(escape.Conic.ToKeplerElements(), crossing.At);
        Assert.That(exitPos.Length(), Is.EqualTo(soi).Within(soi * 1e-3));
        Assert.That((exitPos - PredictedTrajectoryGeometry.ToVector3(crossing.AnchorOffsetM)).Length(), Is.LessThan(soi * 1e-3));

        // The next leg is about Earth, drawn around Luna (the leg before it) so it starts at the marker, and comes down to low orbit.
        var earthLeg = view.Legs[2];
        Assert.That(earthLeg.Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(earthLeg.AnchorId, Is.EqualTo(_luna.Id));
        Assert.That(earthLeg.From, Is.EqualTo(crossing.At));
        var moonAtExit = MoonState(_luna, crossing.At).pos;
        var startPos = OrbitalMath.GetPosition(earthLeg.Conic.ToKeplerElements(), earthLeg.From);
        Assert.That((startPos - (moonAtExit + exitPos)).Length(), Is.LessThan(soi * 1e-2));
        var earthKE = earthLeg.Conic.ToKeplerElements();
        double peri = earthKE.SemiMajorAxis * (1 - earthKE.Eccentricity);
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        Assert.That(peri, Is.GreaterThan(massVolumeDB.RadiusInM));
        Assert.That(peri, Is.LessThan(OrbitMath.LowOrbitRadius(_earth) * 1.5), Describe(view));
    }

    [Test]
    public void DropDown_EarthToLuna_FallsIntoLunasSphere_AroundWhereLunaWillBe()
    {
        var ship = FuelledShip("Down", _earth);
        PlaceCircular(ship, _earth, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        SnapToWindow(ship);
        var now = ship.StarSysDateTime;
        Plan(ship, _luna, now);

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Legs.Count, Is.EqualTo(2), Describe(view));
        Assert.That(view.Crossings.Count, Is.EqualTo(1), Describe(view));

        var transfer = view.Legs[0];
        var crossing = view.Crossings[0];
        Assert.That(transfer.Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(transfer.Conic.Eccentricity, Is.LessThan(1));
        Assert.That(crossing.Exit, Is.False);
        Assert.That(crossing.FromBodyId, Is.EqualTo(_earth.Id));
        Assert.That(crossing.ToBodyId, Is.EqualTo(_luna.Id));

        // The entry point is on Luna's sphere where Luna will be then.
        double soi = _luna.GetSOI_m();
        var entry = PredictedTrajectoryGeometry.ToVector3(crossing.AnchorOffsetM);
        var moonAtEntry = MoonState(_luna, crossing.At).pos;
        Assert.That((entry - moonAtEntry).Length(), Is.EqualTo(soi).Within(soi * 1e-3));

        // The arrival leg is a hyperbola about Luna, anchored at Earth and moved to Luna's place at the crossing,
        // and it runs in to periapsis, the capture point.
        var arrival = view.Legs[1];
        Assert.That(arrival.Conic.ParentId, Is.EqualTo(_luna.Id));
        Assert.That(arrival.AnchorId, Is.EqualTo(_earth.Id));
        Assert.That((PredictedTrajectoryGeometry.ToVector3(arrival.AnchorOffsetM) - moonAtEntry).Length(), Is.LessThan(1));
        Assert.That(arrival.Conic.Eccentricity, Is.GreaterThanOrEqualTo(1));
        var arrivalKE = arrival.Conic.ToKeplerElements();
        var startRel = OrbitalMath.GetPosition(arrivalKE, arrival.From);
        Assert.That((PredictedTrajectoryGeometry.ToVector3(arrival.AnchorOffsetM) + startRel - entry).Length(), Is.LessThan(soi * 1e-2));
        double rEnd = OrbitalMath.GetPosition(arrivalKE, arrival.Until).Length();
        double peri = arrivalKE.SemiMajorAxis * (1 - arrivalKE.Eccentricity);
        Assert.That(rEnd, Is.EqualTo(peri).Within(peri * 0.01), Describe(view));
        Assert.That(peri, Is.LessThan(soi * 0.8));
    }

    /// <summary>ADA-349: the departure and the capture are on the path, where and which way the engines fire.</summary>
    [Test]
    public void DropDown_EarthToLuna_DepartureAndCaptureBurnsSitOnThePath()
    {
        var ship = FuelledShip("Burns", _earth);
        PlaceCircular(ship, _earth, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        SnapToWindow(ship);
        var now = ship.StarSysDateTime;
        Plan(ship, _luna, now);

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        // The window is now, so the departure burn lit as the order started: it shows as the burn running now.
        Assert.That(view!.Burns.Select(b => b.Label), Is.EqualTo(new[] { "Burning", "Capture" }), Describe(view));

        var departure = view.Burns[0];
        var transferLeg = view.Legs[0];
        Assert.That(departure.LegIndex, Is.EqualTo(0));
        Assert.That(departure.At, Is.EqualTo(transferLeg.From));
        Assert.That(departure.DeltaVMps, Is.InRange(2800, 3300));
        Assert.That(departure.Until, Is.GreaterThan(departure.At), "the engines fire for a while");
        var departVel = PredictedTrajectory.StateOn(transferLeg.Conic.ToKeplerElements(), departure.At).vel;
        Assert.That(Vector3.Dot(PredictedTrajectoryGeometry.ToVector3(departure.Direction), Vector3.Normalise(departVel)), Is.GreaterThan(0.9),
            "prograde");

        var capture = view.Burns[1];
        var arrival = view.Legs[1];
        Assert.That(capture.LegIndex, Is.EqualTo(1));
        Assert.That(capture.At, Is.EqualTo(arrival.Until).Within(TimeSpan.FromSeconds(5)), "at periapsis, the parking altitude");
        Assert.That(capture.DeltaVMps, Is.InRange(500, 1200));
        var arriveVel = PredictedTrajectory.StateOn(arrival.Conic.ToKeplerElements(), capture.At).vel;
        Assert.That(Vector3.Dot(PredictedTrajectoryGeometry.ToVector3(capture.Direction), Vector3.Normalise(arriveVel)), Is.LessThan(-0.9),
            "retrograde");

        // The client's arc starts at the marker and follows the leg while the engines fire.
        var arc = PredictedTrajectoryGeometry.BurnArcPoints(transferLeg, departure, now);
        Assert.That(arc.Count, Is.GreaterThan(1));
        var marker = PredictedTrajectoryGeometry.BurnPoint(transferLeg, departure, now);
        Assert.That((arc[0] - marker).Length(), Is.LessThan(1));
        var end = PredictedTrajectoryGeometry.ToVector3(transferLeg.AnchorOffsetM)
            + OrbitalMath.GetPosition(transferLeg.Conic.ToKeplerElements(), departure.Until);
        Assert.That((arc[^1] - end).Length(), Is.LessThan(1));
    }

    /// <summary>
    /// At the departure window, a 1-ULP state difference (such as cross-platform libm rounding)
    /// or a 1 ms clock nudge must still depart now rather than skipping a full parking orbit.
    /// </summary>
    [Test]
    public void DropDown_EarthToLuna_AtWindow_DoesNotSkipAnOrbitOnTinyPerturbations()
    {
        var ship = FuelledShip("Boundary", _earth);
        PlaceCircular(ship, _earth, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        SnapToWindow(ship);
        var now = ship.StarSysDateTime;

        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!_luna.TryGetDataBlob<OrbitDB>(out var lunaOrbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var thrust)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMass)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var earthMass)) throw new KeyNotFoundException(nameof(MassVolumeDB));

        // 1 ms past the snapped window still departs now.
        var slightlyLater = now.AddMilliseconds(1);
        var laterPlan = SoiTransferMath.Evaluate(ship, _luna, _earth, shipOrbit, lunaOrbit, slightlyLater, thrust.DeltaV);
        Assert.That(laterPlan.Kind, Is.EqualTo(SoiTransferMath.Kind.Ready), laterPlan.Reason);
        Assert.That((laterPlan.DepartAt - slightlyLater).TotalSeconds, Is.LessThanOrEqualTo(1.0),
            "1 ms past the window must not jump to the next orbit");

        // 1-ULP perturbation on the snapped position still departs now with 2 legs and an active burn.
        var state = OrbitalMath.GetStateVectors3D(shipOrbit.GetElements(), now);
        var nudgedPos = new Vector3(Math.BitDecrement(state.position.X), state.position.Y, state.position.Z);
        ship.SetDataBlob(OrbitDB.FromVector(_earth, shipMass.MassDry, earthMass.MassDry, nudgedPos, state.velocity, now));

        Plan(ship, _luna, now);
        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Legs.Count, Is.EqualTo(2), Describe(view));
        Assert.That(view.Burns.Select(b => b.Label), Is.EqualTo(new[] { "Burning", "Capture" }), Describe(view));
    }

    /// <summary>
    /// "Awaiting window": the ship coasts on its parking orbit until the departure burn. The path used to start at the burn,
    /// so the arc from the ship to the burn marker was missing.
    /// </summary>
    [Test]
    public void AwaitingWindow_EarthToLuna_CoastsFromTheShipToTheDepartureBurn()
    {
        var ship = FuelledShip("Waiting", _earth);
        PlaceCircular(ship, _earth, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        var now = ship.StarSysDateTime;
        var cmd = Plan(ship, _luna, now);
        Assume.That(cmd.SubstepText, Is.EqualTo("Awaiting window"), cmd.Details);

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Burns.Select(b => b.Label), Is.EqualTo(new[] { "Departure", "Capture" }), Describe(view));
        var departure = view.Burns[0];
        Assert.That(departure.At, Is.GreaterThan(now));

        // The coast: the ship's own orbit about Earth, from now to the burn, ending at the burn marker.
        var coast = view.Legs[0];
        Assert.That(coast.Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(coast.AnchorId, Is.EqualTo(_earth.Id));
        Assert.That(coast.From, Is.EqualTo(now));
        Assert.That(coast.Until, Is.EqualTo(departure.At));
        if (!ship.TryGetDataBlob<OrbitDB>(out var shipOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var shipNow = OrbitalMath.GetPosition(shipOrbitDB.GetElements(), now);
        Assert.That((OrbitalMath.GetPosition(coast.Conic.ToKeplerElements(), now) - shipNow).Length(), Is.LessThan(1), "starts at the ship");
        var points = PredictedTrajectoryGeometry.LegWorldPoints(coast, Vector3.Zero, now);
        Assert.That(points.Count, Is.GreaterThan(1), "the coast arc is drawn");

        // The burn sits on the departure leg, which starts where the coast ends.
        Assert.That(departure.LegIndex, Is.EqualTo(1));
        var transfer = view.Legs[1];
        Assert.That(transfer.From, Is.EqualTo(departure.At));
        var marker = PredictedTrajectoryGeometry.BurnPoint(transfer, departure, now);
        Assert.That((points[^1] - marker).Length(), Is.LessThan(1000), "the coast ends at the burn marker");
        Assert.That(PredictedTrajectoryGeometry.BurnArcPoints(transfer, departure, now).Count, Is.GreaterThan(1));
    }

    /// <summary>
    /// "Nearing capture": the ship is on its hyperbola in Luna's sphere and the capture has not lit. The transfer used to hide
    /// its plan in the capture phase, so the path was drawn as an unscripted escape with no capture burn.
    /// </summary>
    [Test]
    public void NearingCapture_EarthToLuna_DrawsTheCaptureBurnOnTheApproach()
    {
        var ship = FuelledShip("Nearing", _earth);
        PlaceCircular(ship, _earth, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        SnapToWindow(ship);
        var cmd = Plan(ship, _luna, ship.StarSysDateTime);
        for (int i = 0; i < 30 * 24 * 6 && cmd.SubstepText != "Nearing capture"; i++)
        {
            _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + TimeSpan.FromMinutes(10));
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
        Assert.That(cmd.SubstepText, Is.EqualTo("Nearing capture"), cmd.Details);
        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(_luna));
        var now = ship.StarSysDateTime;

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.TargetId, Is.EqualTo(_luna.Id), Describe(view));
        var approach = view.Legs[^1];
        Assert.That(approach.Conic.ParentId, Is.EqualTo(_luna.Id));
        Assert.That(view.Burns.Select(b => b.Label), Is.EqualTo(new[] { "Capture" }), Describe(view));

        var capture = view.Burns[0];
        Assert.That(capture.LegIndex, Is.EqualTo(view.Legs.Count - 1));
        Assert.That(capture.At, Is.GreaterThanOrEqualTo(now));
        Assert.That(capture.Until, Is.GreaterThan(capture.At), "the engines fire for a while");
        Assert.That(capture.DeltaVMps, Is.GreaterThan(100));
        var vel = PredictedTrajectory.StateOn(approach.Conic.ToKeplerElements(), capture.At).vel;
        Assert.That(Vector3.Dot(PredictedTrajectoryGeometry.ToVector3(capture.Direction), Vector3.Normalise(vel)), Is.LessThan(-0.9), "retrograde");
        Assert.That(PredictedTrajectoryGeometry.BurnArcPoints(approach, capture, now).Count, Is.GreaterThan(1), "the capture arc is drawn");
    }

    [Test]
    public void BurnArrowhead_PointsAlongTheThrust()
    {
        var head = PredictedTrajectoryGeometry.Arrowhead(new Vector2(100, 100), new Vector2(0, -3), 10, 5);
        Assert.That(head, Is.Not.Null);
        Assert.That(head!.Value.tip.X, Is.EqualTo(100).Within(1e-9));
        Assert.That(head.Value.tip.Y, Is.EqualTo(90).Within(1e-9));
        Assert.That(head.Value.left.Y, Is.EqualTo(105).Within(1e-9));
        Assert.That(head.Value.right.Y, Is.EqualTo(105).Within(1e-9));
        Assert.That(Math.Abs(head.Value.left.X - head.Value.right.X), Is.EqualTo(10).Within(1e-9));
        Assert.That(PredictedTrajectoryGeometry.Arrowhead(new Vector2(0, 0), new Vector2(0, 0), 10, 5), Is.Null);
    }

    [Test]
    public void Interplanetary_EarthToMars_ChainsEscapeCruiseAndArrival()
    {
        var mars = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<OrbitDB>())
            .First(body => body.GetName(_faction.Id) == "Mars");
        var ship = FuelledShip("Cruiser", _earth);
        PlaceCircular(ship, _earth, new Vector3(0, 0, 1), new Vector3(1, 0, 0), OrbitMath.LowOrbitRadius(_earth));
        var now = ship.StarSysDateTime;
        Plan(ship, mars, now);

        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.TargetId, Is.EqualTo(mars.Id));
        // The window is a year off: the last parking orbit before it, then escape, cruise and arrival.
        Assert.That(view.Legs.Count, Is.EqualTo(4), Describe(view));
        var coast = view.Legs[0];
        Assert.That(coast.Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(coast.Conic.Eccentricity, Is.LessThan(1));
        Assert.That(coast.Until, Is.EqualTo(view.Legs[1].From));
        var coastKE = coast.Conic.ToKeplerElements();
        double parkingPeriod = 2 * Math.PI * Math.Sqrt(Math.Pow(coastKE.SemiMajorAxis, 3) / coastKE.StandardGravParameter);
        Assert.That((coast.Until - coast.From).TotalSeconds, Is.EqualTo(parkingPeriod).Within(1), "one orbit, not a year of them");
        Assert.That(view.Legs[1].Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(view.Legs[1].Conic.Eccentricity, Is.GreaterThanOrEqualTo(1));
        Assert.That(view.Crossings[0].Exit, Is.True);
        var sun = _earth.GetSOIParentEntity();
        Assert.That(view.Legs[2].Conic.ParentId, Is.EqualTo(sun!.Id));
        Assert.That(view.Legs[2].AnchorId, Is.EqualTo(_earth.Id), "the cruise leg keeps Earth's anchor so it starts at the exit marker");
        Assert.That(view.Crossings[1].Exit, Is.False);
        Assert.That(view.Crossings[1].ToBodyId, Is.EqualTo(mars.Id));
        Assert.That(view.Legs[3].Conic.ParentId, Is.EqualTo(mars.Id));
        Assert.That(view.Legs[3].Conic.Eccentricity, Is.GreaterThanOrEqualTo(1));
        for (int i = 2; i < view.Legs.Count; i++)
            Assert.That(view.Legs[i].From, Is.EqualTo(view.Crossings[i - 2].At));

        // ADA-349: the departure, the mid-course correction on the cruise (its Δv is worked out when due), the capture at Mars.
        Assert.That(view.Burns.Select(b => b.Label), Is.EqualTo(new[] { "Departure", "Mid-course correction", "Capture" }));
        Assert.That(view.Burns.Select(b => b.LegIndex), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(view.Burns[1].DeltaVMps, Is.EqualTo(0));
    }

    [Test]
    public void NoTransfer_CircularOrbit_HasNoPredictedPath()
    {
        var ship = FuelledShip("Parked", _earth);
        PlaceCircular(ship, _earth, new Vector3(0, 0, 1), new Vector3(1, 0, 0), OrbitMath.LowOrbitRadius(_earth));
        Assert.That(GameProjector.ToPredictedTrajectoryView(ship), Is.Null);
    }

    [Test]
    public void UnplannedOrFailedTransfer_InParkingOrbit_HasNoPredictedPath()
    {
        var ship = FuelledShip("Waiting", _luna);
        PlaceCircular(ship, _luna, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_luna));
        var cmd = SoiTransferAction.CreateCommand(ship, _earth, ship.StarSysDateTime);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        actionQueueDB.Enqueue(cmd);
        Assert.That(GameProjector.ToPredictedTrajectoryView(ship), Is.Null, "not planned yet");

        var stray = FuelledShip("Stray", _luna);
        PlaceCircular(stray, _luna, LunaNormal(stray), MoonState(_luna, stray.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_luna));
        var toSelf = SoiTransferAction.CreateCommand(stray, _luna, stray.StarSysDateTime);
        if (!stray.TryGetDataBlob<ActionQueueDB>(out var strayActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        strayActionQueueDB.Enqueue(toSelf);
        toSelf.Execute(stray.StarSysDateTime);
        Assert.That(GameProjector.ToPredictedTrajectoryView(stray), Is.Null, "a transfer to its own parent has no plan");
    }

    [Test]
    public void Projector_OwnerOnly()
    {
        var ship = EscapingFromLuna("Seen");
        var ownView = new GameProjector(_game).ProjectEntity(ship, _faction.Id);
        Assert.That(ownView.GetView<PredictedTrajectoryView>(), Is.Not.Null);
        var other = _game.Factions.Keys.Where(id => id != _faction.Id).ToList();
        Assume.That(other, Is.Not.Empty, "no second faction in this start");
        var otherView = new GameProjector(_game).ProjectEntity(ship, other[0]);
        Assert.That(otherView.GetView<PredictedTrajectoryView>(), Is.Null);
    }

    // ----- unscripted escape: forward arc to the sphere, crossing, parent conic -----

    [Test]
    public void UnscriptedEscape_ArcStartsAtShip_EndsOnSphere_ThenProjectsTheEarthConic()
    {
        var ship = EscapingFromLuna("Runaway");
        var now = ship.StarSysDateTime;
        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.TargetId, Is.Null);
        Assert.That(view.Crossings.Count, Is.GreaterThanOrEqualTo(1), Describe(view));
        Assert.That(view.Legs.Count, Is.EqualTo(view.Crossings.Count + 1), Describe(view));

        var leg = view.Legs[0];
        Assert.That(leg.From, Is.EqualTo(now));
        var points = PredictedTrajectoryGeometry.LegWorldPoints(leg, Vector3.Zero, now);
        Assert.That(points.Count, Is.GreaterThan(10));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var shipRel = orbitDB.GetPosition(now);
        Assert.That((points[0] - shipRel).Length(), Is.LessThan(10), "arc starts at the ship");
        double soi = _luna.GetSOI_m();
        Assert.That(points[^1].Length(), Is.EqualTo(soi).Within(soi * 1e-3), "arc ends on the sphere");
        for (int i = 1; i < points.Count; i++)
            Assert.That(points[i].Length(), Is.GreaterThanOrEqualTo(points[i - 1].Length() - 1), "outbound past periapsis");

        var crossing = view.Crossings[0];
        Assert.That(crossing.Exit, Is.True);
        Assert.That(crossing.ToBodyId, Is.EqualTo(_earth.Id));
        Assert.That((PredictedTrajectoryGeometry.ToVector3(crossing.AnchorOffsetM) - points[^1]).Length(), Is.LessThan(soi * 1e-3));

        // Parent conic: from the exit state vector plus Luna's, about Earth.
        var next = view.Legs[1];
        Assert.That(next.Conic.ParentId, Is.EqualTo(_earth.Id));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
        var exit = PredictedTrajectory.StateOn(orbitDB2.GetElements(), crossing.At);
        var moon = PatchedConic.StateRelativeToAncestor(_luna, _earth, crossing.At);
        var expected = OrbitalMath.KeplerFromPositionAndVelocity(
            OrbitMath.SGP(_earth, ship), exit.pos + moon.pos, exit.vel + moon.vel, crossing.At);
        var got = next.Conic.ToKeplerElements();
        Assert.That(got.Eccentricity, Is.EqualTo(expected.Eccentricity).Within(1e-6));
        Assert.That(got.SemiMajorAxis, Is.EqualTo(expected.SemiMajorAxis).Within(Math.Abs(expected.SemiMajorAxis) * 1e-6));
        var later = crossing.At.AddHours(6);
        Assert.That((OrbitalMath.GetPosition(got, later) - OrbitalMath.GetPosition(expected, later)).Length(), Is.LessThan(1000));
    }

    // ----- pure engine conic helpers -----

    [Test]
    public void RadiusCrossing_Hyperbola_FindsTheSphere_AndBoundEllipseNever()
    {
        double mu = 3.986e14;
        var t0 = new DateTime(2050, 1, 1);
        var hyper = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 12_000, 0), t0);
        Assert.That(hyper.Eccentricity, Is.GreaterThan(1));
        Assert.That(PredictedTrajectory.TryRadiusCrossing(hyper, 9.2e8, t0, out var at), Is.True);
        Assert.That(OrbitalMath.GetPosition(hyper, at).Length(), Is.EqualTo(9.2e8).Within(9.2e8 * 1e-4));
        Assert.That(PredictedTrajectory.PeriapsisBetween(hyper, t0, at), Is.EqualTo(t0).Within(TimeSpan.FromSeconds(5)));

        var bound = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 7_600, 0), t0);
        Assert.That(PredictedTrajectory.TryRadiusCrossing(bound, 9.2e8, t0, out _), Is.False);

        var escaping = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 10_650, 0), t0);
        Assert.That(escaping.Eccentricity, Is.LessThan(1));
        Assert.That(escaping.SemiMajorAxis * (1 + escaping.Eccentricity), Is.GreaterThan(9.2e8));
        Assert.That(PredictedTrajectory.TryRadiusCrossing(escaping, 9.2e8, t0, out var outAt), Is.True);
        Assert.That(OrbitalMath.GetPosition(escaping, outAt).Length(), Is.EqualTo(9.2e8).Within(9.2e8 * 1e-4));
    }

    // ----- legs meet at the crossing, and the arrival leg stops at periapsis -----

    [Test]
    public void LunaToEarth_EscapeEnd_CrossingMarker_AndEarthLegStart_MeetAtDrawnNow()
    {
        var ship = FuelledShip("Meet", _luna);
        PlaceCircular(ship, _luna, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_luna));
        Plan(ship, _earth, ship.StarSysDateTime);
        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        Assert.That(view!.Legs.Count, Is.EqualTo(3), "coast to the window, escape, Earth: " + Describe(view));
        AssertMeetsAtCrossings(view, ship.StarSysDateTime, "at the snapshot time");
        // The map clock runs on between pushes: the same view drawn later must still meet.
        AssertMeetsAtCrossings(view, ship.StarSysDateTime.AddHours(6), "6 h after the snapshot");
        AssertMeetsAtCrossings(view, view.Crossings[0].At.AddHours(-1), "1 h before the crossing");
    }

    [Test]
    public void UnscriptedEscapeFromLuna_EscapeEnd_CrossingMarker_AndEarthLegStart_Meet()
    {
        var ship = EscapingFromLuna("MeetRunaway");
        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        AssertMeetsAtCrossings(view!, ship.StarSysDateTime, "at the snapshot time");
        AssertMeetsAtCrossings(view!, ship.StarSysDateTime.AddHours(3), "3 h after the snapshot");
    }

    [Test]
    public void EarthToLuna_And_EarthToMars_LegsMeetAtEveryCrossing()
    {
        var down = FuelledShip("MeetDown", _earth);
        PlaceCircular(down, _earth, LunaNormal(down), MoonState(_luna, down.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_earth));
        SnapToWindow(down);
        Plan(down, _luna, down.StarSysDateTime);
        var downView = GameProjector.ToPredictedTrajectoryView(down);
        Assert.That(downView, Is.Not.Null);
        AssertMeetsAtCrossings(downView!, down.StarSysDateTime.AddHours(2), "Earth to Luna");

        var mars = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<OrbitDB>())
            .First(body => body.GetName(_faction.Id) == "Mars");
        var cruiser = FuelledShip("MeetCruiser", _earth);
        PlaceCircular(cruiser, _earth, new Vector3(0, 0, 1), new Vector3(1, 0, 0), OrbitMath.LowOrbitRadius(_earth));
        Plan(cruiser, mars, cruiser.StarSysDateTime);
        var marsView = GameProjector.ToPredictedTrajectoryView(cruiser);
        Assert.That(marsView, Is.Not.Null);
        AssertMeetsAtCrossings(marsView!, cruiser.StarSysDateTime.AddDays(1), "Earth to Mars");
    }

    [Test]
    public void LunaToEarth_EarthLeg_StopsAtPeriapsis_NotAFullClosedOrbit()
    {
        var ship = FuelledShip("Peri", _luna);
        PlaceCircular(ship, _luna, LunaNormal(ship), MoonState(_luna, ship.StarSysDateTime).pos, OrbitMath.LowOrbitRadius(_luna));
        Plan(ship, _earth, ship.StarSysDateTime);
        var view = GameProjector.ToPredictedTrajectoryView(ship);
        Assert.That(view, Is.Not.Null);
        var leg = view!.Legs[^1];
        var ke = leg.Conic.ToKeplerElements();
        Assert.That(leg.Conic.ParentId, Is.EqualTo(_earth.Id));
        Assert.That(ke.Eccentricity, Is.LessThan(1), Describe(view));

        double peri = ke.SemiMajorAxis * (1 - ke.Eccentricity);
        double rEnd = OrbitalMath.GetPosition(ke, leg.Until).Length();
        Assert.That(rEnd, Is.EqualTo(peri).Within(peri * 0.01), "the Earth leg ends at periapsis: " + Describe(view));
        Assert.That(leg.Until, Is.GreaterThan(leg.From));
        double period = 2 * Math.PI * Math.Sqrt(Math.Pow(ke.SemiMajorAxis, 3) / ke.StandardGravParameter);
        Assert.That((leg.Until - leg.From).TotalSeconds, Is.LessThan(period * 0.5), "less than half an orbit, not a closed ellipse");

        // Radius only falls along the drawn arc, and the drawn arc does not come back to its start.
        var points = PredictedTrajectoryGeometry.LegWorldPoints(leg, Vector3.Zero, leg.From);
        Assert.That(points.Count, Is.GreaterThan(10));
        var offset = PredictedTrajectoryGeometry.ToVector3(leg.AnchorOffsetM);
        for (int i = 1; i < points.Count; i++)
            Assert.That((points[i] - offset).Length(), Is.LessThanOrEqualTo((points[i - 1] - offset).Length() + 1), $"radius rises at point {i}");
        Assert.That((points[^1] - points[0]).Length(), Is.GreaterThan(peri), "arc is open");
        Assert.That((points[^1] - offset).Length(), Is.EqualTo(peri).Within(peri * 0.01), "drawn arc ends at periapsis");
    }

    [Test]
    public void PeriapsisAhead_OnlyWhileInboundOnAnEllipse()
    {
        double mu = 3.986e14;
        var t0 = new DateTime(2050, 1, 1);
        // Apoapsis start: inbound from here to periapsis, half a period later.
        var ke = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(4.0e8, 0, 0), new Vector3(0, 300, 0), t0);
        Assert.That(ke.Eccentricity, Is.LessThan(1));
        double period = 2 * Math.PI * Math.Sqrt(Math.Pow(ke.SemiMajorAxis, 3) / mu);
        double apo = ke.SemiMajorAxis * (1 + ke.Eccentricity);
        Assume.That(OrbitalMath.GetPosition(ke, t0).Length(), Is.EqualTo(apo).Within(apo * 1e-3), "starts at apoapsis");
        Assert.That(PredictedTrajectory.TryPeriapsisAhead(ke, t0, out var periAt), Is.True);
        Assert.That((periAt - t0).TotalSeconds, Is.EqualTo(period / 2).Within(period * 1e-3));
        double peri = ke.SemiMajorAxis * (1 - ke.Eccentricity);
        Assert.That(OrbitalMath.GetPosition(ke, periAt).Length(), Is.EqualTo(peri).Within(peri * 1e-3));
        // Just past periapsis the ship is outbound: no periapsis ahead to stop at.
        Assert.That(PredictedTrajectory.TryPeriapsisAhead(ke, periAt.AddMinutes(10), out _), Is.False);
        // Still climbing out to apoapsis: the next periapsis is the one after apoapsis.
        var climb = periAt.AddSeconds(period * 0.75);
        Assert.That(PredictedTrajectory.TryPeriapsisAhead(ke, climb, out var nextPeri), Is.True);
        Assert.That((nextPeri - periAt).TotalSeconds, Is.EqualTo(period).Within(period * 1e-3));

        var hyper = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 12_000, 0), t0);
        Assert.That(PredictedTrajectory.TryPeriapsisAhead(hyper, t0, out _), Is.False);
    }

    /// <summary>
    /// As the overlay draws it at <paramref name="drawnNow"/>: each leg's anchor is placed at its position then, and for
    /// every crossing the end of the leg before, the marker, and the start of the leg after must be the same world point.
    /// </summary>
    void AssertMeetsAtCrossings(PredictedTrajectoryView view, DateTime drawnNow, string when)
    {
        Vector3 AnchorAt(int id)
        {
            var body = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<OrbitDB>()).FirstOrDefault(e => e.Id == id);
            Assert.That(body, Is.Not.Null, $"anchor {id} is a body");
            if (!body!.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
            return OrbitMath.GetAbsolutePosition(orbitDB, drawnNow);
        }

        Assert.That(view.Crossings.Count, Is.GreaterThanOrEqualTo(1), Describe(view));
        // A ship waiting for its window has a coast leg first; the legs that end at the crossings follow it.
        int first = view.Legs.Count - view.Crossings.Count - 1;
        Assert.That(first, Is.InRange(0, 1), Describe(view));
        for (int i = 0; i < view.Crossings.Count; i++)
        {
            var crossing = view.Crossings[i];
            Assert.That(crossing.At, Is.GreaterThan(drawnNow), $"{when}: crossing {i} still ahead");
            var marker = PredictedTrajectoryGeometry.CrossingWorldPoint(crossing, AnchorAt(crossing.AnchorId));

            var before = view.Legs[first + i];
            var beforePts = PredictedTrajectoryGeometry.LegWorldPoints(before, AnchorAt(before.AnchorId), first + i == 0 ? drawnNow : before.From);
            Assert.That(beforePts, Is.Not.Empty, $"{when}: leg {i} drawn");
            Assert.That((beforePts[^1] - marker).Length(), Is.LessThan(1000), $"{when}: end of leg {i} is at crossing {i}");

            if (first + i + 1 < view.Legs.Count)
            {
                var after = view.Legs[first + i + 1];
                var afterPts = PredictedTrajectoryGeometry.LegWorldPoints(after, AnchorAt(after.AnchorId), after.From);
                Assert.That(afterPts, Is.Not.Empty, $"{when}: leg {i + 1} drawn");
                Assert.That((afterPts[0] - marker).Length(), Is.LessThan(1000), $"{when}: start of leg {i + 1} is at crossing {i}");
            }
        }
    }

    // ----- pure client geometry -----

    [Test]
    public void ArcPoints_Hyperbola_RunsFromStartToEnd_InSmallTurns()
    {
        double mu = 4.9e12;
        var t0 = new DateTime(2050, 1, 1);
        var ke = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(-5e7, 1e7, 0), new Vector3(1_500, 0, 0), t0);
        Assert.That(ke.Eccentricity, Is.GreaterThan(1));
        var until = t0.AddDays(3);
        var points = PredictedTrajectoryGeometry.ArcPoints(ke, t0, until);
        Assert.That(points.Count, Is.GreaterThan(PredictedTrajectoryGeometry.BaseSamples));
        Assert.That((points[0] - OrbitalMath.GetPosition(ke, t0)).Length(), Is.LessThan(1));
        Assert.That((points[^1] - OrbitalMath.GetPosition(ke, until)).Length(), Is.LessThan(1));
        for (int i = 1; i < points.Count; i++)
            Assert.That(PredictedTrajectoryGeometry.Turn(points[i - 1], points[i]),
                Is.LessThanOrEqualTo(PredictedTrajectoryGeometry.MaxTurnRadians + 1e-9), $"step {i}");
    }

    [Test]
    public void ArcPoints_FullEllipse_Closes()
    {
        double mu = 3.986e14;
        var t0 = new DateTime(2050, 1, 1);
        var ke = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 9_000, 0), t0);
        double period = 2 * Math.PI * Math.Sqrt(Math.Pow(ke.SemiMajorAxis, 3) / mu);
        var points = PredictedTrajectoryGeometry.ArcPoints(ke, t0, t0.AddSeconds(period));
        Assert.That((points[0] - points[^1]).Length(), Is.LessThan(1000));
        Assert.That(PredictedTrajectoryGeometry.ArcPoints(ke, t0, t0), Is.Empty);
    }

    [Test]
    public void LegWorldPoints_AddsAnchorAndOffset_AndStartsNoEarlierThanNow()
    {
        double mu = 3.986e14;
        var t0 = new DateTime(2050, 1, 1);
        var ke = OrbitalMath.KeplerFromPositionAndVelocity(mu, new Vector3(7e6, 0, 0), new Vector3(0, 8_000, 0), t0);
        var orbit = new OrbitView(ke.SemiMajorAxis / 1000, ke.Eccentricity, ke.Period, 1)
        {
            SemiMajorAxisM = ke.SemiMajorAxis,
            InclinationRad = ke.Inclination,
            LongitudeOfAscendingNodeRad = ke.LoAN,
            ArgumentOfPeriapsisRad = ke.AoP,
            MeanAnomalyAtEpochRad = ke.MeanAnomalyAtEpoch,
            MeanMotionRadPerSec = ke.MeanMotion,
            Epoch = ke.Epoch,
            StandardGravParameter = ke.StandardGravParameter,
        };
        var leg = new PredictedLegView(orbit, t0, t0.AddHours(1), 1, new Vec3(1e9, 0, 0));
        var anchor = new Vector3(0, 2e9, 0);
        var now = t0.AddMinutes(10);
        var points = PredictedTrajectoryGeometry.LegWorldPoints(leg, anchor, now);
        var expected = anchor + new Vector3(1e9, 0, 0) + OrbitalMath.GetPosition(ke, now);
        Assert.That((points[0] - expected).Length(), Is.LessThan(10));
        Assert.That(PredictedTrajectoryGeometry.LegWorldPoints(leg, anchor, t0.AddHours(2)), Is.Empty);

        var crossing = new SoiCrossingView(t0, 1, 2, true, 1, new Vec3(5, 6, 0));
        Assert.That(PredictedTrajectoryGeometry.CrossingWorldPoint(crossing, anchor), Is.EqualTo(anchor + new Vector3(5, 6, 0)));
    }

    [Test]
    public void Dashes_CarryThePatternAcrossSegments()
    {
        // 100 px in four 25 px pieces; 10 on, 5 off: dashes at 0-10, 15-25, 30-40, 45-55, 60-70, 75-85, 90-100.
        var segments = new List<(Vector2 a, Vector2 b)>();
        for (int i = 0; i < 4; i++)
            segments.Add((new Vector2(25 * i, 0), new Vector2(25 * (i + 1), 0)));
        var dashes = PredictedTrajectoryGeometry.Dashes(segments, 10, 5);
        double drawn = dashes.Sum(d => (d.b - d.a).Length());
        Assert.That(drawn, Is.EqualTo(70).Within(1e-9));
        // 15-25 ends exactly at the first joint, and 45-55 and 90-100 are not cut; 30-40 and 60-70 are whole, 75-85 crosses 75.
        Assert.That(dashes.Select(d => d.a.X).ToArray(), Is.EqualTo(new double[] { 0, 15, 30, 45, 50, 60, 75, 90 }));
        foreach (var (a, b) in dashes)
            Assert.That((b - a).Length(), Is.LessThanOrEqualTo(10 + 1e-9));
        Assert.That(PredictedTrajectoryGeometry.Dashes(segments, 0, 5), Is.Empty);
    }

    [Test]
    public void Dashes_ZoomedInHugeSegments_StayBoundedAndMatchTheUnclippedPattern()
    {
        // Zoomed in on a ship, projected later-leg segments run billions of pixels past the screen. Dashing the whole
        // segment allocated gigabytes (the game was killed for running out of memory); only the on-screen part is dashed.
        const double w = 1920, h = 1080, m = PredictedTrajectoryGeometry.ClipMarginPx;
        var segments = new List<(Vector2 a, Vector2 b)>
        {
            (new Vector2(300, 200), new Vector2(4.0e9, 1.5e9)),          // starts on screen, leaves it
            (new Vector2(4.0e9, 1.5e9), new Vector2(-3.0e9, 2.0e9)),     // crosses the screen
            (new Vector2(-3.0e9, 2.0e9), new Vector2(-3.0e9, -2.5e9)),   // wholly off screen
            (new Vector2(-3.0e9, -2.5e9), new Vector2(900, 700)),        // comes back on screen
            (new Vector2(-5.0e8, 540), new Vector2(5.0e8, 540)),         // horizontal through the screen
        };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clipped = PredictedTrajectoryGeometry.Dashes(segments, 10, 7, w, h);
        sw.Stop();
        Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        Assert.That(clipped, Is.Not.Empty);
        Assert.That(clipped.Count, Is.LessThan(2000));
        foreach (var (a, b) in clipped)
        {
            foreach (var p in new[] { a, b })
            {
                Assert.That(p.X, Is.InRange(-m - 1e-6, w + m + 1e-6));
                Assert.That(p.Y, Is.InRange(-m - 1e-6, h + m + 1e-6));
            }
        }

        // Same dash positions as dashing everything, for the dashes that touch the viewport itself.
        var moderate = new List<(Vector2 a, Vector2 b)>
        {
            (new Vector2(300, 200), new Vector2(6000, 2500)),
            (new Vector2(6000, 2500), new Vector2(-4000, 3000)),
            (new Vector2(-4000, 3000), new Vector2(-4000, -3500)),
            (new Vector2(-4000, -3500), new Vector2(900, 700)),
            (new Vector2(-5000, 540), new Vector2(5000, 540)),
        };
        var all = PredictedTrajectoryGeometry.Dashes(moderate, 10, 7);
        var some = PredictedTrajectoryGeometry.Dashes(moderate, 10, 7, w, h);
        static bool Inside(Vector2 p, double w, double h) => p.X >= 0 && p.X <= w && p.Y >= 0 && p.Y <= h;
        var expected = all.Where(s => Inside(s.a, w, h) || Inside(s.b, w, h)).ToList();
        var actual = some.Where(s => Inside(s.a, w, h) || Inside(s.b, w, h)).ToList();
        Assert.That(expected, Is.Not.Empty);
        Assert.That(actual.Count, Is.EqualTo(expected.Count));
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.That((actual[i].a - expected[i].a).Length(), Is.LessThan(1e-6), $"dash {i} start");
            Assert.That((actual[i].b - expected[i].b).Length(), Is.LessThan(1e-6), $"dash {i} end");
        }

        Assert.That(PredictedTrajectoryGeometry.Dashes(moderate, 10, 7, 0, h), Is.Empty);
    }

    [Test]
    public void Dashes_PhaseAHairUnderADashEnd_DoesNotStall()
    {
        // Later legs of the selected ship's predicted path (a refuel or move order draws them) are dashed. When the dash phase
        // landed a hair under a dash end, the next step was shorter than the spacing of doubles at s, and the old stall guard
        // moved s on without moving the phase, so every later step stalled too: one dash per representable double, billions of
        // them, on the UI thread, until earlyoom killed the game (8.5 and 9.4 GiB, 20 Dec 2026). Found by random search.
        var segments = new List<(Vector2 a, Vector2 b)>
        {
            (new Vector2(-770.3492858268239, 1423.6301267467857), new Vector2(438.15538033260486, -256.29363312228804)),
            (new Vector2(438.15538033260486, -256.29363312228804), new Vector2(-98.82515096209966, -150.051890865887)),
            (new Vector2(-98.82515096209966, -150.051890865887), new Vector2(-1.5879991292175646, 26.951978913115454)),
            (new Vector2(-1.5879991292175646, 26.951978913115454), new Vector2(875.1175137449238, 938.721659568808)),
            (new Vector2(875.1175137449238, 938.721659568808), new Vector2(-800.7629553737803, -150.64615330461436)),
            (new Vector2(-800.7629553737803, -150.64615330461436), new Vector2(-277.4432119749681, -640.2388753719611)),
        };
        // A stalled dash loop never returns, so run it on its own thread and fail on a time limit instead of hanging.
        List<(Vector2 a, Vector2 b)>? dashes = null;
        long allocated = 0;
        var work = System.Threading.Tasks.Task.Run(() =>
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            dashes = PredictedTrajectoryGeometry.Dashes(segments, PredictedTrajectoryGeometry.DashPx, PredictedTrajectoryGeometry.GapPx, 1920, 1080);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });
        Assert.That(work.Wait(TimeSpan.FromSeconds(10)), Is.True, "dashing stalled");
        Assert.That(dashes, Is.Not.Null);
        Assert.That(dashes!.Count, Is.InRange(1, 1000));
        Assert.That(allocated, Is.LessThan(4L * 1024 * 1024), "dashing allocated too much");
        foreach (var (a, b) in dashes)
            Assert.That((b - a).Length(), Is.LessThanOrEqualTo(PredictedTrajectoryGeometry.DashPx + 1e-6));
    }

    // ----- helpers -----

    SoiTransferAction Plan(Entity ship, Entity target, DateTime now)
    {
        var cmd = SoiTransferAction.CreateCommand(ship, target, now);
        if (!ship.TryGetDataBlob<ActionQueueDB>(out var shipActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        shipActionQueueDB.Enqueue(cmd);
        cmd.Execute(now);
        Assert.That(cmd.Status, Is.Not.EqualTo(ActionStatus.Failed), cmd.Details);
        Assert.That(cmd.TryGetPredictionPlan(out _, out _, out _, out _), Is.True, cmd.Details);
        return cmd;
    }

    Entity EscapingFromLuna(string name)
    {
        var ship = FuelledShip(name, _luna);
        var now = ship.StarSysDateTime;
        double r = OrbitMath.LowOrbitRadius(_luna);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var shipMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double myMass = shipMassVolumeDB.MassDry;
        if (!_luna.TryGetDataBlob<MassVolumeDB>(out var lunaMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double moonMass = lunaMassVolumeDB.MassDry;
        double mu = GeneralMath.StandardGravitationalParameter(myMass + moonMass);
        var pos = new Vector3(r, 0, 0);
        var vel = new Vector3(0, Math.Sqrt(2 * mu / r) * 1.3, 0);
        ship.SetDataBlob(OrbitDB.FromVector(_luna, myMass, moonMass, pos, vel, now));
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        Assert.That(orbitDB.Eccentricity, Is.GreaterThan(1));
        return ship;
    }

    Vector3 LunaNormal(Entity ship)
    {
        var moon = MoonState(_luna, ship.StarSysDateTime);
        return Vector3.Normalise(Vector3.Cross(moon.pos, moon.vel));
    }

    Entity FuelledShip(string name, Entity parent)
    {
        var ship = ShipFactory.CreateShip(_design, _faction, parent, name);
        CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, _fuelKg);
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
        var vel = Vector3.Normalise(Vector3.Cross(n, pos)) * Math.Sqrt(sgp / radius);
        ship.SetDataBlob(OrbitDB.FromVector(parent, myMass, parentMass, pos, vel, now));
    }

    /// <summary>Move the ship and Luna on to the planned departure, at the current time, so the window is now.</summary>
    void SnapToWindow(Entity ship)
    {
        var now = ship.StarSysDateTime;
        if (!ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        double budget = newtonThrustAbilityDB.DeltaV;
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        if (!_luna.TryGetDataBlob<OrbitDB>(out var lunaOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var first = SoiTransferMath.Evaluate(
            ship, _luna, _earth, orbitDB, lunaOrbitDB, now, budget);
        Assert.That(first.Kind, Is.EqualTo(SoiTransferMath.Kind.Ready), first.Reason);
        if (!ship.TryGetDataBlob<OrbitDB>(out var orbitDB2)) throw new KeyNotFoundException(nameof(OrbitDB));
        var shipAt = OrbitalMath.GetStateVectors3D(orbitDB2.GetElements(), first.DepartAt);
        if (!_luna.TryGetDataBlob<OrbitDB>(out var orbitDB3)) throw new KeyNotFoundException(nameof(OrbitDB));
        var moonAt = OrbitalMath.GetStateVectors3D(orbitDB3.GetElements(), first.DepartAt);
        if (!ship.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double shipMass = massVolumeDB.MassDry;
        if (!_luna.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB2)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double moonMass = massVolumeDB2.MassDry;
        if (!_earth.TryGetDataBlob<MassVolumeDB>(out var earthMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double earthMass = earthMassVolumeDB.MassDry;
        ship.SetDataBlob(OrbitDB.FromVector(_earth, shipMass, earthMass, shipAt.position, shipAt.velocity, now));
        _luna.SetDataBlob(OrbitDB.FromVector(_earth, moonMass, earthMass, moonAt.position, moonAt.velocity, now));
    }

    static (Vector3 pos, Vector3 vel) MoonState(Entity moon, DateTime at)
    {
        if (!moon.TryGetDataBlob<OrbitDB>(out var moonOrbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var state = OrbitalMath.GetStateVectors3D(moonOrbitDB.GetElements(), at);
        return (state.position, state.velocity);
    }

    static string Describe(PredictedTrajectoryView? view)
    {
        if (view == null)
            return "no view";
        var legs = view.Legs.Select(l =>
            $"[parent {l.Conic.ParentId} e {l.Conic.Eccentricity:F4} a {l.Conic.SemiMajorAxisM / 1000:F0} km {l.From:yyyy-MM-dd HH:mm}..{l.Until:yyyy-MM-dd HH:mm} anchor {l.AnchorId}]");
        var crossings = view.Crossings.Select(c => $"[{(c.Exit ? "exit" : "entry")} {c.FromBodyId}->{c.ToBodyId} {c.At:yyyy-MM-dd HH:mm}]");
        return "legs " + string.Join(" ", legs) + " crossings " + string.Join(" ", crossings);
    }
}
