using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.JumpPoints;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>A star with three planets and a jump point, and a fleet that has just come through it.</summary>
public abstract class FleetSurveyTestBase
{
    protected static readonly Game Game = InitializeGame();
    protected StarSystem _sys = null!;
    protected DateTime _epoch;
    protected Entity _star = null!;
    protected Entity _inner = null!;
    protected Entity _middle = null!;
    protected Entity _outer = null!;
    protected Entity _gate = null!;
    protected Entity _faction = null!;
    protected Entity _fleet = null!;
    protected Goal _order = null!;

    static Game InitializeGame()
    {
        var modLoader = new ModLoader();
        var modDataStore = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", modDataStore);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", modDataStore);
        var game = new Game(new NewGameSettings(), modDataStore);
        game.Settings.EnforceSingleThread = true;
        game.Settings.StrictNewtonion = true;
        return game;
    }

    [SetUp]
    public void SetUpSystem()
    {
        foreach (var sys in Game.Systems)
            sys.SetActivityStateInternal(SystemActivityState.Stasis);
        _sys = new StarSystem();
        _sys.Initialize(Game, "Zubenelgenubi", -1);
        _sys.IncrementExternalObserver(priority: true);
        _epoch = _sys.StarSysDateTime;

        _faction = FactionFactory.CreateFaction(Game, "doctrine-" + Guid.NewGuid().ToString("N"));
        GeoSurveyLevels.EnsureCrustSurveyTech(_faction.Blob<FactionInfoDB>().Data);

        _star = TestingUtilities.BasicSol(_sys);
        _star.SetDataBlob(new StarInfoDB());
        _inner = AddPlanet("Inner", 0.7);
        _middle = AddPlanet("Middle", 1.0);
        _outer = AddPlanet("Outer", 1.5);

        _gate = Entity.Create();
        _sys.AddEntity(_gate, new BaseDataBlob[]
        {
            new PositionDB(new Vector3(3 * UniversalConstants.Units.MetersPerAu, 0, 0), _star),
            new NameDB("Gate"),
            new JumpPointDB(-1),
        });
        _gate.Blob<JumpPointDB>().IsDiscovered.Add(_faction.Id);

        _fleet = FleetFactory.Create(_sys, _faction.Id, "Task Force");
        _order = new Goal(GoalType.SurveySystem) { TargetEntityID = _star.Id };
    }

    /// <summary>The first ship added is the flagship, with a System Flag Bridge.</summary>
    protected Entity Add(Entity ship)
    {
        var fleet = _fleet.Blob<FleetDB>();
        fleet.AddChild(ship);
        if (fleet.FlagShipID < 0)
        {
            fleet.FlagShipID = ship.Id;
            BridgeTestKit.AttachFlagBridge(ship, FlagReach.System);
            FlagOfficer().Doctrine = new OfficerDoctrine();
        }
        return ship;
    }

    protected CommanderDB FlagOfficer()
        => CommandGate.TryGetFlagOfficer(CommandGate.FlagHolderOf(_fleet, out _)!, out _, out var db) ? db : throw new InvalidOperationException("no Flag Officer");

    /// <summary>A ship of a faction we have no stance to, seen by our sensors, <paramref name="away_m"/> from a place.</summary>
    protected Entity Contact(Entity near, double away_m = 1e8)
    {
        var enemy = FactionFactory.CreateFaction(Game, "raiders-" + Guid.NewGuid().ToString("N"));
        var ship = Ship("Raider", enemy, 2);
        if (!ship.TryGetDataBlob<PositionDB>(out var pos) || !near.TryGetDataBlob<PositionDB>(out var there)) throw new InvalidOperationException();
        pos.SetParent(_star);
        pos.AbsolutePosition = there.AbsolutePosition + new Vector3(away_m, 0, 0);
        _sys.GetSensorContacts(_faction.Id).AddContact(new Pulsar4X.Sensors.SensorContact(_faction, ship, _sys.StarSysDateTime));
        return ship;
    }

    protected Entity Surveyor(string name, int guns = 0)
    {
        var ship = Ship(name, _faction, guns);
        ship.SetDataBlob(new GeoSurveyAbilityDB { Speed = 600, CrustSpeed = 600 });
        return ship;
    }

    protected Entity Warship(string name) => Ship(name, _faction, 2);

    protected Entity Tanker(string name)
    {
        var ship = Ship(name, _faction, 0);
        ship.Blob<ShipInfoDB>().Tanker = true;
        return ship;
    }

    /// <summary>The planner's pass over the fleet, as the agent would make it, without flying anything.</summary>
    protected PlanResult PlanOnce() => new FleetSurveySystemPlan().Plan(_fleet, _order, _epoch);

    /// <summary>Hands the shares over as the agent does, but leaves the ships where they are.</summary>
    protected void Take(PlanResult plan)
    {
        _order.Status = GoalStatus.Active;
        _fleet.SetDataBlob(new GoalsDB { ActiveGoal = _order, GivenGoal = _order });
        if (plan.Route != null)
            _order.SourceEntityId = plan.Route.SourceEntityId;
        foreach (var (ship, share) in plan.SubGoals)
        {
            share.IssuerEntityId = _fleet.Id;
            share.Status = GoalStatus.Active;
            ship.SetDataBlob(new GoalsDB { ActiveGoal = share, GivenGoal = share });
        }
    }

    protected static Goal? ShareOf(PlanResult plan, Entity ship)
        => plan.SubGoals.Where(s => s.Sub.Id == ship.Id).Select(s => s.Goal).SingleOrDefault();

    protected static Goal? Holding(Entity ship)
        => ship.TryGetDataBlob<GoalsDB>(out var goals) ? goals.ActiveGoal : null;

    protected void MarkSurveyed(Entity body)
        => GeoSurveyLevels.MarkComplete(body.Blob<GeoSurveyableDB>(), _faction.Id, GeoSurveyLevels.CrustLevel);

    protected string Describe()
        => $"t={_sys.StarSysDateTime:u} order={_order.Status} '{_order.Message}' | " + string.Join("; ", FleetChildDuty.Descendants(_fleet).Select(ship =>
            $"{ship.Blob<NameDB>().DefaultName} [{Holding(ship)?.Type}:{Holding(ship)?.Status} -> {Holding(ship)?.TargetEntityID} '{Holding(ship)?.Message}'] "
            + string.Join(",", ship.Blob<ActionQueueDB>().ActionList.Select(a => a.GetType().Name + ":" + a.Status))));

    Entity AddPlanet(string name, double smaAu)
    {
        const double mass = 5e24;
        var orbit = OrbitDB.FromAsteroidFormat(_star, _star.Blob<MassVolumeDB>().MassDry, mass, smaAu, 0, 0, 0, 0, 0, _epoch);
        var planet = Entity.Create();
        _sys.AddEntity(planet, new BaseDataBlob[]
        {
            new PositionDB(),
            MassVolumeDB.NewFromMassAndRadius_m(mass, 6_000_000),
            orbit,
            new NameDB(name),
            new GeoSurveyableDB { PointsRequired = 400 },
        });
        OrbitProcessor.ProcessEntity(planet, _epoch);
        return planet;
    }

    /// <summary>A fuelled warp ship parked on the jump point, as a transit leaves it.</summary>
    protected Entity Ship(string name, Entity owner, int guns)
    {
        var ship = Entity.Create();
        var pos = new PositionDB();
        _sys.AddEntity(ship, new BaseDataBlob[]
        {
            pos,
            MassVolumeDB.NewFromMassAndRadius_m(1e6, 20),
            new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" },
            new EnergyGenAbilityDB(_epoch)
            {
                EnergyType = new TestEnergyType(),
                EnergyStored = { ["electricity"] = 1e12 },
                EnergyStoreMax = { ["electricity"] = 1e12 },
            },
            new ActionQueueDB(),
            new ShipInfoDB(),
            new NameDB(name, owner.Id, name),
        });
        ship.FactionOwnerID = owner.Id;
        pos.SetParent(_gate);
        pos.RelativePosition = Vector3.Zero;

        var thrust = new NewtonThrustAbilityDB("test-fuel") { ThrustInNewtons = 1e9, ExhaustVelocity = 10_000, FuelBurnRate = 1e5 };
        double wet = ship.Blob<MassVolumeDB>().MassTotal;
        thrust.SetFuel(wet - wet / Math.Exp(4), wet);
        ship.SetDataBlob(thrust);
        var data = owner.Blob<FactionInfoDB>().Data;
        data.Unlock("methalox");
        var fuel = data.CargoGoods.GetAny("methalox")!;
        thrust.FuelType = fuel.UniqueID;
        var storage = new CargoStorageDB(fuel.CargoTypeID, 1e12);
        storage.AddCargoByUnit(fuel, 1_000_000);
        ship.SetDataBlob(storage);

        if (guns > 0)
            Arm(ship, guns);
        return ship;
    }

    protected static void Arm(Entity ship, int guns)
    {
        var instances = new ComponentInstancesDB();
        instances.ComponentsByAttribute[typeof(GenericWeaponAtb)] = Enumerable.Range(0, guns).Select(_ => TestGun()).ToList();
        ship.SetDataBlob(instances);
    }

    static Pulsar4X.Components.ComponentInstance TestGun()
    {
        var design = new Pulsar4X.Components.ComponentDesign { Name = "Test gun" };
        design.AttributesByType[typeof(GenericWeaponAtb)] = new GenericWeaponAtb(1, 1, 1, 1);
        return new Pulsar4X.Components.ComponentInstance(design);
    }

    class TestEnergyType : ICargoable
    {
        public int ID => 0;
        public string UniqueID => "electricity";
        public string CargoTypeID => "energy";
        public string Name => "electricity";
        public long MassPerUnit => 0;
        public double VolumePerUnit => 0;
    }
}
