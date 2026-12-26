using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests.Aerobraking;

/// <summary>Aerobraking in play: the Early Tech start's Starship in other armour, arriving at Earth and Mars.</summary>
[TestFixture]
public class AerobrakeCampaignTests
{
    Game _game = null!;
    Entity _faction = null!, _earth = null!, _mars = null!;
    FactionInfoDB _info = null!;
    ShipDesign _starship = null!;
    ICargoable _methalox = null!;

    [SetUp]
    public void Start()
    {
        (_game, _faction, _, _) = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
        _game.Settings.EnforceSingleThread = true;
        _info = Blob<FactionInfoDB>(_faction);
        _starship = _info.ShipDesigns["early-ship-design-starship"];
        _methalox = _info.Data.CargoGoods.GetAny("methalox")!;
        _earth = Body("Earth");
        _mars = Body("Mars");
    }

    static T Blob<T>(Entity e) where T : BaseDataBlob => e.TryGetDataBlob<T>(out var db) ? db : throw new KeyNotFoundException(typeof(T).Name);

    Entity Body(string name) => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()).First(b => b.GetName(_faction.Id) == name);

    /// <summary>A fuelled Starship in <paramref name="armour"/>, on a path about <paramref name="body"/> from <paramref name="radius"/>.</summary>
    Entity Ship(Entity body, string armour, float mm, double radius, double up, double along, double deltaV = 6000)
    {
        var design = new ShipDesign(_info, "Braker " + armour + mm, _starship.Components.ToList(), (_game.StartingGameData.Armor[armour], mm));
        var ship = ShipFactory.CreateShip(design, _faction, body, "Braker");
        var thrust = Blob<NewtonThrustAbilityDB>(ship);
        double dry = Blob<MassVolumeDB>(ship).MassTotal;
        CargoTransferProcessor.AddRemoveCargoMass(ship, _methalox, dry * (Math.Exp(deltaV / thrust.ExhaustVelocity) - 1));
        ship.SetDataBlob(OrbitDB.FromVector(body, Blob<MassVolumeDB>(ship).MassTotal, Blob<MassVolumeDB>(body).MassTotal,
            new Vector3(radius, 0, 0), new Vector3(up, along, 0), ship.StarSysDateTime));
        return ship;
    }

    /// <summary>Just inside the body's sphere with <paramref name="excess"/> m/s, aimed at its low orbit, as a transfer leaves it.</summary>
    Entity Inbound(Entity body, string armour, float mm, double excess, double deltaV = 6000)
    {
        double mu = GeneralMath.StandardGravitationalParameter(Blob<MassVolumeDB>(body).MassTotal);
        double r = body.GetSOI_m() * 0.95, peri = OrbitMath.LowOrbitRadius(body), energy = excess * excess / 2;
        double along = peri * Math.Sqrt(2 * (energy + mu / peri)) / r;
        return Ship(body, armour, mm, r, -Math.Sqrt(2 * (energy + mu / r) - along * along), along, deltaV);
    }

    Goal Order(Entity ship, Entity target)
    {
        var goal = new Goal(GoalType.MoveTo) { TargetEntityID = target.Id };
        AgentProcessor.AssignGoal(ship, goal);
        return goal;
    }

    static AerobrakeCampaignAction? Braking(Entity ship) => Blob<ActionQueueDB>(ship).ActionList.OfType<AerobrakeCampaignAction>().FirstOrDefault();

    void Step(TimeSpan by)
    {
        _game.TimePulse.TimeStep(_game.TimePulse.GameGlobalDateTime + by);
        Assert.That(_game.TimePulse.LastFault, Is.Null, _game.TimePulse.LastFault?.Report);
    }

    /// <summary>Runs until <paramref name="done"/>, at most <paramref name="days"/>.</summary>
    void Run(Func<bool> done, double days, TimeSpan step)
    {
        for (var end = _game.TimePulse.GameGlobalDateTime.AddDays(days); !done() && _game.TimePulse.GameGlobalDateTime < end;)
            Step(step);
    }

    static string Log(Entity ship) => ship.TryGetDataBlob<ShipLogDB>(out var log) ? string.Join("\n", log.Entries.Select(e => e.Text)) : "";

    static double Peak(AerobrakeDB pass) => pass.Points.Max(p => p.HeatFluxWm2);

    ArrivalCase CaseOf(Entity ship, Entity body)
    {
        var state = OrbitMath.GetStateVectors(Blob<OrbitDB>(ship), ship.StarSysDateTime);
        return ArrivalCase.Of(ship, body, state.pos, state.Velocity)!;
    }

    [Test]
    public void AStrongHull_BrakesInTheAir_AndEndsInTheParkingOrbit()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        foreach (var o in ArrivalPlanner.Evaluate(CaseOf(ship, _mars), ArrivalWeights.Neutral))
            TestContext.Out.WriteLine($"{o.Strategy}: {o.Feasible} {o.Reason} Δv {o.DeltaVMs:0} m/s, {o.TimeS / 86400:0.0} d, {o.Passes} passes, burn {o.BurnMs:0}, heat {o.HeatShare:P0}, score {o.Score:0}");
        double engines = ArrivalPlanner.Evaluate(CaseOf(ship, _mars), ArrivalWeights.Neutral)[0].DeltaVMs, before = Blob<NewtonThrustAbilityDB>(ship).DeltaV;
        var goal = Order(ship, _mars);
        var action = Braking(ship);
        Assert.That(action, Is.Not.Null, Log(ship));
        Assert.That(action!.Name, Is.EqualTo("Aerobraking"));

        double hottest = 0;
        int passes = 0;
        AerobrakeDB? last = null;
        Run(() =>
        {
            if (ship.TryGetDataBlob<AerobrakeDB>(out var pass) && pass != last)
            {
                last = pass;
                passes++;
                hottest = Math.Max(hottest, Peak(pass) / pass.HeatLimitWm2);
            }
            return goal.Status != GoalStatus.Active;
        }, 60, TimeSpan.FromMinutes(1));
        TestContext.Out.WriteLine(Log(ship));
        double used = before - Blob<NewtonThrustAbilityDB>(ship).DeltaV;
        TestContext.Out.WriteLine($"{passes} seen passes, hottest {hottest:P0}, {used:0} of {engines:0} m/s");
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), goal.Message);
        Assert.That(passes, Is.GreaterThan(0));
        Assert.That(hottest, Is.InRange(0.2, ArrivalWeights.Neutral.HeatShare + 1e-3));
        var orbit = Blob<OrbitDB>(ship);
        Assert.That(orbit.Eccentricity, Is.LessThan(0.05));
        Assert.That(orbit.Periapsis, Is.GreaterThan(CaseOf(ship, _mars).Air.TopRadiusM));
        Assert.That(used, Is.LessThan(engines));
    }

    [Test]
    public void TheStockPlasticHull_KeepsToItsEngines()
    {
        var ship = Inbound(_mars, "plastic-armor", 1, 2500);
        Assert.That(ArrivalPlanner.Choose(CaseOf(ship, _mars), ArrivalWeights.Neutral).Strategy, Is.EqualTo(ArrivalStrategy.EnginesOnly));
        Order(ship, _mars);
        Assert.That(Braking(ship), Is.Null);
    }

    [Test]
    public void ManyPasses_LowerTheOrbitBitByBit()
    {
        // Bound already, far out: a pass at a time brings it down.
        var ship = Ship(_mars, "armour-steel-armor", 5, 6e7, 0, 200);
        var apoapses = new List<double> { Blob<OrbitDB>(ship).Apoapsis };
        var c = CaseOf(ship, _mars);
        var plan = ArrivalPlanner.Evaluate(c, ArrivalWeights.Of(4, 0.5, 1)).Single(o => o.Strategy == ArrivalStrategy.MultiPass);
        Assert.That(plan.Feasible, Is.True, plan.Reason);
        TestContext.Out.WriteLine($"{plan.Passes} passes, {plan.TimeS / 86400:0.0} d, {plan.DeltaVMs:0} m/s");
        var action = AerobrakeCampaignAction.CreateCommand(ship, _mars, plan);
        Assert.That(_game.OrderHandler.HandleOrder(action), Is.True);
        int flown = 0;
        Run(() =>
        {
            if (action.PassesFlown > flown && !ship.HasDataBlob<AerobrakeDB>() && ship.TryGetDataBlob<OrbitDB>(out var orbit))
            {
                flown = action.PassesFlown;
                apoapses.Add(orbit.Apoapsis);
            }
            return action.IsFinished;
        }, plan.TimeS / 86400 + 5, TimeSpan.FromMinutes(10));
        Assert.That(action.Status, Is.EqualTo(ActionStatus.Succeeded), action.DetailText + " " + action.PhaseText);
        Assert.That(action.PassesFlown, Is.EqualTo(plan.Passes).Within(1).And.GreaterThan(1));
        Assert.That(apoapses.Zip(apoapses.Skip(1)).All(p => p.Second < p.First), Is.True, string.Join(", ", apoapses));
        Assert.That(Blob<OrbitDB>(ship).Eccentricity, Is.LessThan(0.05));
        Assert.That(Blob<ActionQueueDB>(ship).ActionList, Is.Empty);
    }

    [Test]
    public void ABurnInTheAir_IsPaidFromTheTank()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var plan = ArrivalPlanner.Evaluate(CaseOf(ship, _mars), ArrivalWeights.Neutral).Single(o => o.Strategy == ArrivalStrategy.OberthPass);
        Assert.That(plan.Feasible, Is.True, plan.Reason);
        var action = AerobrakeCampaignAction.CreateCommand(ship, _mars, plan);
        _game.OrderHandler.HandleOrder(action);
        Run(() => ship.HasDataBlob<AerobrakeDB>(), 10, TimeSpan.FromMinutes(1));
        double before = Blob<CargoStorageDB>(ship).GetMassStored(_methalox, false);
        Assert.That(Blob<AerobrakeDB>(ship).BurnMs, Is.EqualTo(plan.BurnMs));
        Run(() => !ship.HasDataBlob<AerobrakeDB>(), 1, TimeSpan.FromSeconds(10));
        Assert.That(Blob<CargoStorageDB>(ship).GetMassStored(_methalox, false), Is.LessThan(before));
        Assert.That(Log(ship), Does.Contain("Burn in the air"));
        Assert.That(Blob<OrbitDB>(ship).Eccentricity, Is.LessThan(1));
    }

    [Test]
    public void AnEarlyExit_FinishesOnTheEngines()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var plan = ArrivalPlanner.Evaluate(CaseOf(ship, _mars), ArrivalWeights.Neutral).Single(o => o.Strategy == ArrivalStrategy.EarlyExit);
        Assert.That(plan.Feasible, Is.True, plan.Reason);
        var action = AerobrakeCampaignAction.CreateCommand(ship, _mars, plan);
        _game.OrderHandler.HandleOrder(action);
        Run(() => action.IsFinished, 10, TimeSpan.FromMinutes(5));
        Assert.That(action.Status, Is.EqualTo(ActionStatus.Succeeded), action.DetailText + " " + action.PhaseText + "\n" + Log(ship));
        Assert.That(action.PassesFlown, Is.EqualTo(1));
        Assert.That(Log(ship), Does.Contain("Capture burn"));
        Assert.That(Blob<OrbitDB>(ship).Eccentricity, Is.LessThan(0.05));
    }

    [Test]
    public void Cancelled_InTheAir_ThePassIsFlownOut_WithoutTheBurn_AndNothingFollows()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var plan = ArrivalPlanner.Evaluate(CaseOf(ship, _mars), ArrivalWeights.Neutral).Single(o => o.Strategy == ArrivalStrategy.OberthPass);
        var action = AerobrakeCampaignAction.CreateCommand(ship, _mars, plan);
        _game.OrderHandler.HandleOrder(action);
        Run(() => ship.HasDataBlob<AerobrakeDB>(), 10, TimeSpan.FromSeconds(20));
        double fuel = Blob<CargoStorageDB>(ship).GetMassStored(_methalox, false);
        double energy = Energy(ship);

        GoalCancel.CancelLine(ship, action, ship.StarSysDateTime);
        Assert.That(Blob<ActionQueueDB>(ship).ActionList, Is.Empty);
        Run(() => !ship.HasDataBlob<AerobrakeDB>(), 1, TimeSpan.FromSeconds(20));
        Step(TimeSpan.FromHours(3));
        Assert.That(ship.HasDataBlob<AerobrakeDB>(), Is.False);
        Assert.That(ship.HasDataBlob<OrbitDB>(), Is.True);
        Assert.That(Energy(ship), Is.LessThan(energy - 1000), "the air still took its share");
        Assert.That(Blob<CargoStorageDB>(ship).GetMassStored(_methalox, false), Is.EqualTo(fuel).Within(1e-3), "no burn");
    }

    double Energy(Entity ship)
    {
        var state = OrbitMath.GetStateVectors(Blob<OrbitDB>(ship), ship.StarSysDateTime);
        return state.Velocity.Length() * state.Velocity.Length() / 2 - OrbitMath.SGP(_mars, ship) / state.pos.Length();
    }

    [Test]
    public void Cancelled_OnTheWayIn_ItKeepsItsOrbit()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var goal = Order(ship, _mars);
        Run(() => Braking(ship)?.PhaseText == "Inbound" && ship.HasDataBlob<OrbitDB>(), 1, TimeSpan.FromMinutes(1));
        GoalCancel.CancelLine(ship, Braking(ship)!, ship.StarSysDateTime);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Failed));
        Run(() => ship.HasDataBlob<AerobrakeDB>(), 3, TimeSpan.FromMinutes(10));
        Assert.That(ship.HasDataBlob<AerobrakeDB>(), Is.False);
    }

    [Test]
    public void ThePlayer_SeesItInTheOrders_SeesTheShipGlow_AndCanCancelIt()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var goal = Order(ship, _mars);
        var projector = new GameProjector(_game);
        EntitySnapshot View() => projector.ProjectEntity(ship, _faction.Id);
        var row = View().GetView<OrdersView>()!.Orders.Single();
        Assert.That(row.Name, Is.EqualTo("Aerobraking"));
        Assert.That(View().GetView<ShipView>()!.ReentryHeat, Is.Zero);

        Run(() => ship.HasDataBlob<AerobrakeDB>(), 10, TimeSpan.FromSeconds(20));
        var heats = new List<double>();
        bool turned = true;
        Run(() =>
        {
            var view = View();
            double heat = view.GetView<ShipView>()!.ReentryHeat;
            heats.Add(heat);
            if (heat > 0)
            {
                var v = OrbitMath.GetStateVectors(Blob<OrbitDB>(ship), ship.StarSysDateTime).Velocity;
                turned &= Pulsar4X.Client.Rendering.MapHeading.CommandedOf(view, ship.StarSysDateTime) is { } heading
                    && Math.Abs(Math.IEEERemainder(heading - Math.Atan2(v.Y, v.X), 2 * Math.PI)) < 0.05;
            }
            return !ship.HasDataBlob<AerobrakeDB>();
        }, 1, TimeSpan.FromSeconds(10));
        Assert.That(heats.Max(), Is.EqualTo(0.8).Within(0.051), "as hot as the captain dares");
        Assert.That(heats[^1], Is.Zero, "out of the air");
        Assert.That(turned, Is.True, "nose first through the air");

        var cancelled = new CommandTranslator(_game).Translate(_faction, ship, new CancelOrderCommand(ship.Id, row.OrderId));
        Assert.That(cancelled.Accepted, Is.True, cancelled.RejectionReason);
        Assert.That(Braking(ship), Is.Null);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Failed));
    }

    [Test]
    public void APass_SurvivesASave()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var goal = Order(ship, _mars);
        Run(() => ship.HasDataBlob<AerobrakeDB>(), 10, TimeSpan.FromSeconds(20));
        Step(TimeSpan.FromSeconds(20));
        var before = Blob<AerobrakeDB>(ship);
        var action = Braking(ship)!;
        Assert.That(before.HeatShareAt(ship.StarSysDateTime), Is.GreaterThan(0));

        var (loaded, _) = GameSetup.LoadSaveJson(Game.Save(_game));
        loaded.Settings.EnforceSingleThread = true;
        Assert.That(loaded.GlobalManager.TryGetGlobalEntityById(ship.Id, out var again), Is.True);
        var pass = Blob<AerobrakeDB>(again);
        Assert.That(pass.Points.Select(p => (p.At, p.HeatFluxWm2)), Is.EqualTo(before.Points.Select(p => (p.At, p.HeatFluxWm2))));
        Assert.That((pass.Next, pass.BurnMs, pass.EndsAtLowest, pass.HeatLimitWm2), Is.EqualTo((before.Next, before.BurnMs, before.EndsAtLowest, before.HeatLimitWm2)));
        var order = Braking(again)!;
        Assert.That((order.PhaseText, order.PassesFlown, order.Strategy, order.PlannedPasses), Is.EqualTo((action.PhaseText, action.PassesFlown, action.Strategy, action.PlannedPasses)));

        // Both games go on to the same end.
        _game = loaded;
        for (int day = 0; day < 60 && Braking(again) is { IsFinished: false }; day++)
            Step(TimeSpan.FromDays(1));
        Assert.That(again.HasDataBlob<AerobrakeDB>(), Is.False);
        Assert.That(Blob<OrbitDB>(again).Eccentricity, Is.LessThan(0.05), Log(again));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Active), "the old game stood still");
    }

    [Test]
    public void ACautiousCaptain_Burns_WhereAGreedyOneBrakes()
    {
        ArrivalStrategy Pick(float greed, float caution)
        {
            var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
            var captain = CommanderFactory.Create((StarSystem)ship.Manager!, _faction.Id, CommanderFactory.CreateShipCaptain(_game));
            captain.SetDataBlob(new AgentDB { Greed = greed, Caution = caution });
            Blob<ShipInfoDB>(ship).CommanderID = captain.Id;
            return MovePlanner.TryAerobrakeHere(ship, _mars, new Pulsar4X.Api.MoveOrderOptions(), ship.StarSysDateTime, out var brake)
                ? brake.Strategy : ArrivalStrategy.EnginesOnly;
        }
        Assert.That(Pick(4, 1), Is.Not.EqualTo(ArrivalStrategy.EnginesOnly));
        Assert.That(Pick(1, 4), Is.EqualTo(ArrivalStrategy.EnginesOnly));
    }

    [Test]
    public void ATransfer_HandsOverToAerobraking_AsItComesIntoTheSphere()
    {
        var ship = Inbound(_mars, "ceramic-armor", 20, 2500);
        var transfer = SoiTransferAction.CreateCommand(ship, _mars, ship.StarSysDateTime);
        var type = typeof(SoiTransferAction);
        const System.Reflection.BindingFlags inside = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        type.GetField("_planned", inside)!.SetValue(transfer, true);
        type.GetField("_phase", inside)!.SetValue(transfer, SoiTransferAction.Phase.Capture);
        transfer.Status = ActionStatus.Running;
        _game.OrderHandler.HandleOrder(transfer);
        Assert.That(transfer.Status, Is.EqualTo(ActionStatus.Succeeded), transfer.DetailText);
        var brake = Braking(ship);
        Assert.That(brake, Is.Not.Null);
        Run(() => brake!.IsFinished, 60, TimeSpan.FromMinutes(30));
        Assert.That(brake!.Status, Is.EqualTo(ActionStatus.Succeeded), brake.DetailText + "\n" + Log(ship));
        Assert.That(Blob<OrbitDB>(ship).Eccentricity, Is.LessThan(0.05));
    }

    [Test]
    public void AWarp_IsAimedIntoTheAir_AndTheShipBrakesFromTheBubble()
    {
        // Round Earth at 5.5 km/s, more than Mars's escape speed at its low orbit.
        var ship = Warpship("ceramic-armor", 20);
        var fast = OrbitMath.GetStateVectors(Blob<OrbitDB>(ship), ship.StarSysDateTime).Velocity;
        var c = ArrivalCase.Of(ship, _mars, Vector3.Normalise(new Vector3(-fast.Y, fast.X, 0)) * OrbitMath.LowOrbitRadius(_mars), fast, freeAim: true)!;
        foreach (var o in ArrivalPlanner.Evaluate(c, ArrivalWeights.Neutral))
            TestContext.Out.WriteLine($"{o.Strategy}: {o.Feasible} {o.Reason} Δv {o.DeltaVMs:0} m/s, {o.TimeS / 86400:0.0} d, {o.Passes} passes, heat {o.HeatShare:P0}, score {o.Score:0}");
        var goal = Order(ship, _mars);
        var queue = Blob<ActionQueueDB>(ship).ActionList;
        Assert.That(queue.OfType<WarpMoveAction>().Count(), Is.EqualTo(1), goal.Message);
        Assert.That(queue.OfType<AerobrakeCampaignAction>().Count(), Is.EqualTo(1), "queued behind the bubble instead of a circularise");
        Assert.That(queue.OfType<CirculariseAction>(), Is.Empty);
        double before = Blob<NewtonThrustAbilityDB>(ship).DeltaV;

        Run(() => ship.GetSOIParentEntity() == _mars && !ship.HasDataBlob<WarpMovingDB>(), 20, TimeSpan.FromSeconds(10));
        Assert.That(ship.GetSOIParentEntity(), Is.EqualTo(_mars), Log(ship));
        Assert.That(Braking(ship), Is.Not.Null, "still the plan when it is out: " + goal.Message);
        bool pass = false;
        Run(() => { pass |= ship.HasDataBlob<AerobrakeDB>(); return goal.Status != GoalStatus.Active; }, 60, TimeSpan.FromSeconds(30));
        TestContext.Out.WriteLine(Log(ship));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Completed), goal.Message);
        Assert.That(pass, Is.True);
        Assert.That(Blob<OrbitDB>(ship).Eccentricity, Is.LessThan(0.05));
        TestContext.Out.WriteLine($"used {before - Blob<NewtonThrustAbilityDB>(ship).DeltaV:0} m/s");
    }

    [Test]
    public void AWarpThatIsNotStrict_IsLeftAlone()
    {
        _game.Settings.StrictNewtonion = false;
        var actions = MovePlanner.BuildWarpAndCircularise(Warpship("ceramic-armor", 20), _mars, _game.TimePulse.GameGlobalDateTime);
        Assert.That(actions.OfType<AerobrakeCampaignAction>(), Is.Empty);
        Assert.That(actions.OfType<CirculariseAction>().Count(), Is.EqualTo(1));
    }

    Entity Warpship(string armour, float mm)
    {
        double r = 13_200_000;
        var ship = Ship(_earth, armour, mm, r, 0, Math.Sqrt(GeneralMath.StandardGravitationalParameter(Blob<MassVolumeDB>(_earth).MassTotal) / r), 8000);
        ship.SetDataBlob(new WarpAbilityDB { MaxSpeed = 1e7, EnergyType = "electricity" });
        var power = ship.TryGetDataBlob<EnergyGenAbilityDB>(out var has) ? has : new EnergyGenAbilityDB(ship.StarSysDateTime);
        power.EnergyStored["electricity"] = 1e9;
        power.EnergyStoreMax["electricity"] = 1e9;
        ship.SetDataBlob(power);
        return ship;
    }
}
