using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Low-thrust fixes from the Testing-scenario playtest, on the scenario's own Ion Test Ship:
/// the electric drive is a registered must-run load (listed in the power tab, demand follows the
/// throttle while burning, zero otherwise), and a burning spiral projects and draws as Newtonian thrust.
/// </summary>
[TestFixture]
public class LowThrustLoadAndMapTests
{
    const string BaseMod = "Pulsar4x";
    const string TestingScenario = "Pulsar4x.Scenario.Testing";

    Game _game = null!;
    Entity _faction = null!;
    Entity _ship = null!;
    Entity _earth = null!;

    [SetUp]
    public void Start()
    {
        ModsState.RefreshModsList("Data");
        var paths = new List<string> { ModsState.AvailableMods.Single(m => m.Mod.ModName == BaseMod).Path };
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), TestingScenario);
        var catalog = GameLifecycle.BuildCatalog(store);
        var systems = catalog.Systems.Where(s => s.StartingBodies.Count > 0).ToList();
        var request = new NewGameRequest(
            ModManifestPaths: paths, FactionName: "United Earth Corp", FactionAbbreviation: "UEC",
            SpeciesId: catalog.Species.First().Id, ColonyId: catalog.Colonies.First().Id,
            SystemId: systems.First().Id, BodyId: systems.First().StartingBodies.First().Id,
            EnabledSystems: systems.Select(s => s.Id).ToList(), MaxSystems: 10, MasterSeed: 12345678,
            StartingFunds: 100_000_000, EleStart: true, SMPassword: "", PlayerPassword: "");
        var result = GameLifecycle.CreateGameCore(store, request);
        Assert.That(result, Is.Not.Null);
        _game = result!.Value.game;
        _game.Settings.EnforceSingleThread = true;
        _faction = result.Value.faction;
        _ship = _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            .Single(s => s.FactionOwnerID == _faction.Id && (s.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).GetName(_faction.Id) == "Ion Test Ship");
        _earth = _ship.GetSOIParentEntity()!;
        if (!_earth.TryGetDataBlob<NameDB>(out var earthNameDB)) throw new KeyNotFoundException(nameof(NameDB));
        Assert.That(earthNameDB.DefaultName, Is.EqualTo("Earth"));
    }

    DateTime Now => _earth.StarSysDateTime;
    EnergyGenAbilityDB Power => _ship.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB) ? energyGenAbilityDB : throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
    double DrivePowerDraw => (_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB) ? newtonThrustAbilityDB : throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB))).PowerDraw_kW;
    double LifeSupport => ShipCrew.LifeSupport(_ship);

    void Step(TimeSpan span)
    {
        DateTime limit = Now + span;
        while (Now < limit)
        {
            DateTime to = Now + TimeSpan.FromDays(1) < limit ? Now + TimeSpan.FromDays(1) : limit;
            _game.TimePulse.TimeStep(to);
            Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
        }
    }

    void RunUntil(Func<bool> done, TimeSpan max)
    {
        DateTime limit = Now + max;
        while (!done() && Now < limit)
            Step(TimeSpan.FromHours(6));
    }

    /// <summary>A short descend: the ship put on a circle 15% above low Earth orbit, ordered to Earth.</summary>
    LowThrustTransferAction OrderShortDescend()
    {
        double low = OrbitMath.LowOrbitRadius(_earth);
        LowThrustSpiralProcessor.SetCircularOrbit(_ship, _earth, low * 1.15, 0, 1, Now);
        // MoveTo treats a ship this close as already at Earth, so issue the spiral order directly.
        Assert.That(LowThrustPlanner.IsLowThrustShip(_ship), Is.True);
        var action = LowThrustTransferAction.CreateCommand(_ship, _earth, Now);
        if (!_ship.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        actionQueueDB.Enqueue(action!);
        RunUntil(() => _ship.TryGetDataBlob<LowThrustSpiralDB>(out var l) && l.Status == LowThrustSpiralStatus.Burning, TimeSpan.FromDays(2));
        if (!_ship.TryGetDataBlob<LowThrustSpiralDB>(out var lowThrustSpiralDB)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        Assert.That(lowThrustSpiralDB.Status, Is.EqualTo(LowThrustSpiralStatus.Burning), action.DetailText);
        return action!;
    }

    ShipPowerLoadGroup Engines()
    {
        var view = new GameProjector(_game).ProjectEntity(_ship, _faction.Id).GetView<ShipPowerView>();
        Assert.That(view, Is.Not.Null);
        var group = view!.LoadGroups.SingleOrDefault(g => g.Kind == "Engines and warp");
        Assert.That(group, Is.Not.Null, string.Join(", ", view.LoadGroups.Select(g => g.Kind)));
        return group!;
    }

    ShipPowerLoadRow IonRow(ShipPowerLoadGroup group)
    {
        if (!_ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        var ion = shipInfoDB.Design.Components.Single(c => c.design.TemplateID == "ion-engine").design;
        var row = group.Loads.SingleOrDefault(r => r.DesignId == ion.UniqueID);
        Assert.That(row, Is.Not.Null, "the ion drive is listed among the loads");
        return row!;
    }

    [Test, Timeout(600_000)]
    public void IonDrive_IsARegisteredLoad_DemandFollowsTheThrottle_AndIsZeroWhenNotBurning()
    {
        Assert.That(DrivePowerDraw, Is.GreaterThan(4000));
        double lifeSupport = LifeSupport;

        // Parked: listed, drawing nothing; the plant's must-run demand is life support alone.
        var idle = Engines();
        Assert.That(IonRow(idle).Note, Does.Contain("Draws only while"));
        Assert.That(idle.Demand_kW, Is.EqualTo(0).Within(1e-6));
        Assert.That(Power.Demand, Is.EqualTo(lifeSupport).Within(1e-6));

        var action = OrderShortDescend();
        if (!_ship.TryGetDataBlob<LowThrustSpiralDB>(out var leg)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        double expected = Math.Min(DrivePowerDraw, Power.TotalOutputMax - lifeSupport);
        Assert.That(expected, Is.GreaterThan(0));

        // Burning: the drive's load is booked into the plant's demand, so output follows it.
        Assert.That(leg.DriveDemand_kW, Is.EqualTo(expected).Within(expected * 1e-6));
        Assert.That(Power.Demand, Is.EqualTo(lifeSupport + expected).Within(expected * 1e-6));
        Assert.That(leg.LastThrottle, Is.EqualTo(expected / DrivePowerDraw).Within(1e-6));
        var burning = Engines();
        Assert.That(burning.Demand_kW, Is.EqualTo(expected).Within(expected * 1e-6));
        Assert.That(burning.State, Is.EqualTo("Powered"));
        Assert.That(IonRow(burning).Note, Does.StartWith("Burning at"));

        // Steady, not a sawtooth: the store holds, the plant runs at the booked demand.
        string id = Power.EnergyType!.UniqueID;
        var stored = new List<double>();
        for (int i = 0; i < 8; i++)
        {
            Step(TimeSpan.FromHours(3));
            Assert.That(leg.Status, Is.EqualTo(LowThrustSpiralStatus.Burning));
            stored.Add(Power.EnergyStored[id]);
            // EnergyGenAbilityDB.Output is the store's rate (0 = flat); Load is the plant's share of its maximum.
            Assert.That(Power.Output, Is.EqualTo(0).Within(1e-6), "the batteries neither feed the drive nor refill after it");
            Assert.That(Power.Load * Power.TotalOutputMax, Is.GreaterThanOrEqualTo(Power.Demand - 1e-3), "the plant runs the registered demand");
        }
        Assert.That(stored.Max() - stored.Min(), Is.LessThan(1e-3), "battery level is flat while burning: " + string.Join(", ", stored));
        Assert.That(leg.EnergyDrawn_kJ, Is.EqualTo(leg.EnergyWanted_kJ * expected / DrivePowerDraw).Within(leg.EnergyWanted_kJ * 1e-6));

        // The plant loses output mid-burn: demand and throttle follow at the next tick, never above supply.
        double cut = Power.TotalOutputMax;
        if (!_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var shipNewtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        shipNewtonThrustAbilityDB.PowerDraw_kW = DrivePowerDraw * 4;
        Step(TimeSpan.FromHours(2));
        double spare = cut - lifeSupport;
        Assert.That(leg.DriveDemand_kW, Is.EqualTo(Math.Min(DrivePowerDraw, spare)).Within(1e-6));
        Assert.That(leg.LastThrottle, Is.EqualTo(Math.Min(1, spare / DrivePowerDraw)).Within(1e-6));
        Assert.That(Power.Demand, Is.LessThanOrEqualTo(Power.TotalOutputMax + 1e-6), "never booked past the plant");
        if (!_ship.TryGetDataBlob<NewtonThrustAbilityDB>(out var newtonThrustAbilityDB)) throw new KeyNotFoundException(nameof(NewtonThrustAbilityDB));
        newtonThrustAbilityDB.PowerDraw_kW = DrivePowerDraw / 4;
        Step(TimeSpan.FromHours(2));

        // Arrived: the load comes off the plant.
        RunUntil(() => action.IsFinished, TimeSpan.FromDays(120));
        Assert.That(action.IsFinished, Is.True, action.DetailText);
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        Assert.That(_ship.HasDataBlob<LowThrustSpiralDB>(), Is.False);
        Assert.That(Power.Demand, Is.EqualTo(lifeSupport).Within(1e-6));
        var after = Engines();
        Assert.That(after.Demand_kW, Is.EqualTo(0).Within(1e-6));
        Assert.That(IonRow(after).Note, Does.Contain("Draws only while"));
    }

    [Test, Timeout(600_000)]
    public void IonDrive_CancelledMidBurn_TakesItsLoadOffThePlant()
    {
        double lifeSupport = LifeSupport;
        OrderShortDescend();
        Assert.That(Power.Demand, Is.GreaterThan(lifeSupport + 1));
        // Any removal path (a cancelled order, a replaced leg) goes through the blob's removal hook.
        _ship.RemoveDataBlob<LowThrustSpiralDB>();
        Assert.That(Power.Demand, Is.EqualTo(lifeSupport).Within(1e-6));
    }

    [Test, Timeout(600_000)]
    public void IonDrive_SaveMidBurn_KeepsTheBookedLoad_AndReleasesItOnArrival()
    {
        double lifeSupport = LifeSupport;
        OrderShortDescend();
        Step(TimeSpan.FromHours(5));
        if (!_ship.TryGetDataBlob<LowThrustSpiralDB>(out var leg)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        double booked = leg.DriveDemand_kW;
        Assert.That(booked, Is.GreaterThan(0));

        int shipId = _ship.Id;
        var nextId = _game.NextEntityID;
        var counter = _game.EntityIDCounter;
        Game loaded;
        try
        {
            string json = Game.Save(_game);
            _game.NextEntityID = 0;
            _game.EntityIDCounter = 0;
            loaded = Game.Load(json);
            loaded.Settings.EnforceSingleThread = true;
        }
        finally
        {
            if (_game.EntityIDCounter < counter) _game.EntityIDCounter = counter;
            if (_game.NextEntityID < nextId) _game.NextEntityID = nextId;
        }
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(shipId, out var copy), Is.True);
        if (!copy.TryGetDataBlob<LowThrustSpiralDB>(out var copyLowThrustSpiralDB)) throw new KeyNotFoundException(nameof(LowThrustSpiralDB));
        Assert.That(copyLowThrustSpiralDB.DriveDemand_kW, Is.EqualTo(booked));
        if (!copy.TryGetDataBlob<EnergyGenAbilityDB>(out var copyEnergyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(copyEnergyGenAbilityDB.Demand, Is.EqualTo(Power.Demand).Within(1e-9));

        _game = loaded;
        _ship = copy;
        _earth = copy.GetSOIParentEntity()!;
        if (!copy.TryGetDataBlob<ActionQueueDB>(out var copyActionQueueDB)) throw new KeyNotFoundException(nameof(ActionQueueDB));
        var action = copyActionQueueDB.ActionList.OfType<LowThrustTransferAction>().Single();
        RunUntil(() => action.IsFinished, TimeSpan.FromDays(120));
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        if (!copy.TryGetDataBlob<EnergyGenAbilityDB>(out var energyGenAbilityDB)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
        Assert.That(energyGenAbilityDB.Demand, Is.EqualTo(lifeSupport).Within(1e-6));
    }

    [Test, Timeout(600_000)]
    public void BurningSpiral_ProjectsAsNewtonianThrust_AndTheMapClassesItSo()
    {
        // Waiting for a window (or parked): a plain orbit.
        var parked = new GameProjector(_game).ProjectEntity(_ship, _faction.Id);
        Assert.That(parked.HasView<NewtonMoveView>(), Is.False);
        Assert.That(parked.HasView<OrbitView>(), Is.True);

        var action = OrderShortDescend();
        var snapshot = new GameProjector(_game).ProjectEntity(_ship, _faction.Id);
        var newton = snapshot.GetView<NewtonMoveView>();
        Assert.That(newton, Is.Not.Null, "a burning spiral projects a NewtonMoveView (the map's thrust flag)");
        Assert.That(newton!.SoiParentId, Is.EqualTo(_earth.Id));
        var burn = new Vector3(newton.ManeuverDeltaVMps.X, newton.ManeuverDeltaVMps.Y, newton.ManeuverDeltaVMps.Z);
        var vel = new Vector3(newton.CurrentVectorMps.X, newton.CurrentVectorMps.Y, newton.CurrentVectorMps.Z);
        Assert.That(burn.Length(), Is.GreaterThan(0));
        Assert.That(Vector3.Dot(burn, vel), Is.LessThan(0), "descending thrusts retrograde");
        Assert.That(newton.ThrustNewtons, Is.GreaterThan(0));
        Assert.That(newton.Trajectory.Eccentricity, Is.LessThan(1e-6));

        // The map's own classification: the trajectory icon for this view is Newtonian thrust.
        if (!_ship.TryGetDataBlob<PositionDB>(out var pos)) throw new KeyNotFoundException(nameof(PositionDB));
        if (!_earth.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var icon = new NewtonMoveIcon(newton, new FixedPosition(pos.AbsolutePosition, pos.RelativePosition),
            new FixedPosition(positionDB.AbsolutePosition, Vector3.Zero),
            UserOrbitSettings.OrbitBodyType.Ship, Settings());
        Assert.That(icon.TrajectoryType, Is.EqualTo(UserOrbitSettings.OrbitTrajectoryType.NewtonionThrust));

        // Done: a plain orbit again.
        RunUntil(() => action.IsFinished, TimeSpan.FromDays(120));
        Assert.That(action.Status, Is.Not.EqualTo(ActionStatus.Failed), action.DetailText);
        Assert.That(new GameProjector(_game).ProjectEntity(_ship, _faction.Id).HasView<NewtonMoveView>(), Is.False);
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
