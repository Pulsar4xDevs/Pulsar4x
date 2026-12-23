using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Jumps whose transit waits for the end of the step (Game.Transfers), driven through the action queue processor inside a
/// system's processing scope, the way a step runs them: the ship's queue runs again as soon as the transit applies (and
/// wakes its agent), a later movement line waits for the jump, a jump cancelled meanwhile does not happen, a transit
/// that cannot happen fails its order, and the fleet order finishes only when the fleet entity has followed.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpTransitQueueTests
{
    sealed record Scene(Game Game, StarSystem Sol, int Faction, Entity Ship, JumpPointDB Gate, Entity FarSide, DateTime Due);

    static Scene Build()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        int faction = created.Faction.Id;
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
        // These tests are about the transit queue, not the drive: every faction ship gets a jump drive that costs nothing.
        foreach (var each in sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.FactionOwnerID == faction))
            each.SetDataBlob(new JumpDriveAbilityDB(double.MaxValue, "electricity", 0));
        var gate = sol.GetAllDataBlobsOfType<JumpPointDB>().OrderBy(j => j.TargetStarId).First(j => j.TargetStarId >= 0);
        if (gate.IsStub)
        {
            game.Galaxy!.RequestBuild(gate.TargetStarId!.Value);
            game.Galaxy.RunPendingBuilds();
        }
        Assert.That(game.GlobalManager.TryGetGlobalEntityById(gate.DestinationId, out var farSide), Is.True);
        return new Scene(game, sol, faction, ship, gate, farSide, game.TimePulse.GameGlobalDateTime + TimeSpan.FromHours(1));
    }

    /// <summary>Handed in (bound to its entity) but due later, so only the processor pass below runs it.</summary>
    static T HandIn<T>(Scene s, T action) where T : EntityAction
    {
        action.ActionOnDate = s.Due;
        Assert.That(s.Game.OrderHandler.HandleOrder(action), Is.True);
        return action;
    }

    /// <summary>One action queue pass for <paramref name="entity"/> inside Sol's processing scope, as a step runs it.</summary>
    static void ProcessInStep(Scene s, Entity entity)
    {
        using (s.Sol.EnterProcessing())
            s.Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor)).ProcessEntity(entity, s.Due);
    }

    static EntityAction[] Queue(Entity e) => (e.TryGetDataBlob<ActionQueueDB>(out var actionQueueDB) ? actionQueueDB : throw new KeyNotFoundException(nameof(ActionQueueDB))).ActionList.ToArray();

    /// <summary>
    /// The first second of the next step for the system <paramref name="entity"/> is in: tagged entities removed, then
    /// whatever is due at its current time runs. The action queue's own hotloop pass is minutes away, so only an
    /// interrupt at "now" (the wake) runs the entity's queue here. Then the end of that step's transfers.
    /// </summary>
    static void NextStepsFirstSecond(Scene s, Entity entity)
    {
        // Sol too, as every active system runs in a step: it drops the copy of the ship it held tagged for removal.
        foreach (var manager in new[] { (EntityManager)s.Sol, entity.Manager }.Distinct())
        {
            var pulses = manager!.ManagerSubpulses;
            pulses.ProcessSystem(pulses.StarSysDateTime + TimeSpan.FromSeconds(1));
        }
        s.Game.Transfers.ApplyPending();
    }

    [Test]
    public void AfterTheTransitApplies_TheShipsQueueRunsAtOnce_AndALaterMovementLineWaitedForTheJump()
    {
        var s = Build();
        var there = HandIn(s, ShipJumpAction.Create(s.Ship, s.Gate));
        // Straight back through the far gate: a movement line behind the jump, due at once. Only the jump in front of it
        // (blocking, even before it is due) holds it back.
        if (!s.FarSide.TryGetDataBlob<JumpPointDB>(out var jumpPointDB)) throw new KeyNotFoundException(nameof(JumpPointDB));
        var back = ShipJumpAction.Create(s.Ship, jumpPointDB);
        Assert.That(s.Game.OrderHandler.HandleOrder(back), Is.True);
        Assert.That(back.PollFinished(), Is.False, "held behind the jump when handed in");

        ProcessInStep(s, s.Ship);

        Assert.That(s.Game.Transfers.Count, Is.EqualTo(1), "only the first jump ran; the second waits behind it");
        Assert.That(s.Ship.Manager, Is.SameAs(s.Sol));
        Assert.That(there.Status, Is.Not.EqualTo(ActionStatus.Succeeded), "not done while the ship is at the near gate");
        Assert.That(back.PollFinished(), Is.False, "the line behind the jump did not run at the near gate");

        s.Game.Transfers.ApplyPending();
        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager), "arrived");
        NextStepsFirstSecond(s, s.Ship);

        // The wake ran the queue in the far system at the arrival instant: the first jump settled and the second ran
        // (its transit applied at the end of that step). Without the wake the ship would still be waiting at the far gate.
        Assert.That(there.PollFinished(), Is.True);
        Assert.That(back.PollFinished(), Is.True);
        Assert.That(s.Ship.Manager, Is.SameAs(s.Sol), "the follow-on line ran straight after the arrival");
        if (!s.Ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(positionDB.Parent, Is.SameAs(s.Gate.OwningEntity));
        Assert.That(Queue(s.Ship), Does.Not.Contain(there), "the first line left the queue (the second's own wake settles it next)");
        Assert.That(s.Game.Transfers.Count, Is.Zero);
    }

    [Test]
    public void AfterTheTransitApplies_TheShipsAgentIsWokenAtOnce()
    {
        var s = Build();
        if (!s.Ship.TryGetDataBlob<GoalsDB>(out var goals))
        {
            goals = new GoalsDB();
            s.Ship.SetDataBlob(goals);
        }
        // A goal with no planner: the first agent run marks it failed ("no planner"), which shows the agent ran.
        var goal = new Goal(GoalType.StayAlive);
        goals.ActiveGoal = goal;
        var jump = ShipJumpAction.Create(s.Ship, s.Gate);
        jump.ParentGoalId = goal.Id;
        HandIn(s, jump);

        ProcessInStep(s, s.Ship);
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Planning), "the agent is not woken while the transit waits");

        s.Game.Transfers.ApplyPending();
        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Planning), "nothing runs inside the end-of-step apply");
        NextStepsFirstSecond(s, s.Ship);

        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Succeeded));
        Assert.That(goal.Status, Is.EqualTo(GoalStatus.Failed), "the agent ran in the far system straight after the arrival");
        Assert.That(goal.Message, Does.Contain("no planner"));
    }

    [Test]
    public void AJumpCancelledWhileItsTransitWaits_DoesNotHappen()
    {
        var s = Build();
        var jump = HandIn(s, ShipJumpAction.Create(s.Ship, s.Gate));
        ProcessInStep(s, s.Ship);
        Assert.That(s.Game.Transfers.Count, Is.EqualTo(1));

        AgentProcessor.CancelAction(s.Ship, jump, s.Due);   // an immediate cancel: Stop, then the line is removed
        s.Game.Transfers.ApplyPending();

        Assert.That(s.Ship.Manager, Is.SameAs(s.Sol), "the cancelled jump did not happen");
        if (!s.Ship.TryGetDataBlob<PositionDB>(out var shipPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        Assert.That(shipPositionDB.Parent, Is.Not.SameAs(s.FarSide));
        Assert.That(Queue(s.Ship), Does.Not.Contain(jump));
        Assert.That(s.Game.Transfers.Count, Is.Zero);
    }

    [Test]
    public void AShipRemovedWhileItsTransitWaits_FailsTheJump()
    {
        var s = Build();
        var jump = HandIn(s, ShipJumpAction.Create(s.Ship, s.Gate));
        ProcessInStep(s, s.Ship);
        using (s.Sol.EnterProcessing())
            s.Sol.TagEntityForRemoval(s.Ship);   // destroyed later in the same step

        s.Game.Transfers.ApplyPending();

        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed), "the order hears about it instead of waiting for ever");
        Assert.That(jump.FailureMessage, Does.Contain("removed"));
        Assert.That(jump.IsRunning, Is.False);
        Assert.That(s.FarSide.Manager!.IsValidEntity(s.Ship), Is.False);
    }

    [Test]
    public void ATransferThatThrows_FailsTheJump_AndStillFaultsTheStep()
    {
        var s = Build();
        var jump = HandIn(s, ShipJumpAction.Create(s.Ship, s.Gate));
        ProcessInStep(s, s.Ship);
        s.Ship.RemoveDataBlob<PositionDB>();   // EntityManager.Transfer cannot copy the ship then

        Assert.That(() => s.Game.Transfers.ApplyPending(), Throws.Exception);

        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed), "not Running for ever");
        Assert.That(jump.FailureMessage, Does.Contain("could not move"));
        Assert.That(jump.IsRunning, Is.False);
        Assert.That(s.Game.Transfers.Count, Is.Zero);
        Assert.That(s.Game.Transfers.InStep, Is.False);
    }

    [Test]
    public void AnArrivalThatThrows_FailsTheJump_AndStillFaultsTheStep()
    {
        var s = Build();
        var jump = HandIn(s, ShipJumpAction.Create(s.Ship, s.Gate));
        ProcessInStep(s, s.Ship);
        s.FarSide.RemoveDataBlob<PositionDB>();   // the arrival reads the far gate's position

        Assert.That(() => s.Game.Transfers.ApplyPending(), Throws.Exception);

        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager), "the transfer itself happened");
        Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed), "not Running for ever (Status is saved; Rehydrate keeps Failed)");
        Assert.That(jump.FailureMessage, Does.Contain("arriving there failed"));
        Assert.That(jump.IsRunning, Is.False);
        Assert.That(s.Game.Transfers.Count, Is.Zero);
        Assert.That(s.Game.Transfers.InStep, Is.False);
    }

    [Test]
    public void AJumpWithNoFarSide_Fails_InsteadOfReportingSuccess()
    {
        var s = Build();
        var nowhere = s.Sol.GetAllDataBlobsOfType<JumpPointDB>().First(j => j != s.Gate);
        var saved = (nowhere.DestinationId, nowhere.TargetStarId);
        nowhere.TargetStarId = null;   // not an unbuilt star: a plain dead link
        nowhere.DestinationId = -12345;
        try
        {
            var jump = HandIn(s, ShipJumpAction.Create(s.Ship, nowhere));
            ProcessInStep(s, s.Ship);

            Assert.That(jump.Status, Is.EqualTo(ActionStatus.Failed));
            Assert.That(jump.FailureMessage, Does.Contain("far side"));
            Assert.That(s.Ship.Manager, Is.SameAs(s.Sol));
            Assert.That(s.Game.Transfers.Count, Is.Zero);
        }
        finally
        {
            (nowhere.DestinationId, nowhere.TargetStarId) = saved;
        }
    }

    [Test]
    public void TheFleetJumpOrder_FinishesOnlyWhenTheFleetEntityHasFollowedItsShips()
    {
        var s = Build();
        var fleet = s.Game.GlobalManager.GetAllEntitiesWithDataBlob<FleetDB>()
            .Concat(s.Sol.GetAllEntitiesWithDataBlob<FleetDB>())
            .Where(f => f.FactionOwnerID == s.Faction && f.HasDataBlob<ActionQueueDB>())
            .FirstOrDefault(f => (f.TryGetDataBlob<FleetDB>(out var fleetDB) ? fleetDB : throw new KeyNotFoundException(nameof(FleetDB))).Children.Any(c => c.HasDataBlob<ShipInfoDB>()));
        Assume.That(fleet, Is.Not.Null, "a player fleet with ships");
        if (!fleet!.TryGetDataBlob<FleetDB>(out var fleetDB2)) throw new KeyNotFoundException(nameof(FleetDB));
        var ships = fleetDB2.Children.Where(c => c.HasDataBlob<ShipInfoDB>()).ToList();
        // Already at the gate, so the order queues only the jumps (no warp).
        foreach (var ship in ships)
        {
            if (ship.Manager != s.Sol) Assert.Ignore("the fleet's ships are not all in Sol");
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.SetParent(s.Gate.OwningEntity);
        }
        var order = new JumpOrder
        {
            RequestingFactionGuid = s.Faction,
            EntityCommandingGuid = fleet.Id,
            CreatedDate = s.Sol.StarSysDateTime,
        };
        typeof(JumpOrder).GetProperty(nameof(JumpOrder.JumpGate))!.SetValue(order, s.Gate);
        HandIn(s, order);

        ProcessInStep(s, fleet);                 // the order runs: each ship's jump is queued
        Assert.That(ships.All(sh => sh.Manager == s.Sol), Is.True);
        s.Game.Transfers.ApplyPending();         // the ships arrive
        Assert.That(ships.All(sh => sh.Manager == s.FarSide.Manager), Is.True);
        var fleetManager = fleet.Manager;
        Assert.That(fleetManager, Is.Not.SameAs(s.FarSide.Manager), "the fleet entity has not followed yet");

        ProcessInStep(s, fleet);                 // all ships done: the fleet's own transfer is queued
        Assert.That(order.PollFinished(), Is.False, "not finished while the fleet entity is still on the near side");
        Assert.That(order.Status, Is.Not.EqualTo(ActionStatus.Succeeded));
        Assert.That(fleet.Manager, Is.SameAs(fleetManager));
        Assert.That(s.Game.Transfers.Count, Is.EqualTo(1), "one fleet transfer, not one per pass");

        s.Game.Transfers.ApplyPending();

        Assert.That(fleet.Manager, Is.SameAs(s.FarSide.Manager));
        Assert.That(order.PollFinished(), Is.True);
        NextStepsFirstSecond(s, fleet);
        Assert.That(Queue(fleet), Does.Not.Contain(order), "the wake settled the finished order at the arrival instant");
    }
}
