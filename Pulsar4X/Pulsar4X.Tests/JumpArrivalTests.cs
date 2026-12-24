using System;
using System.Linq;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// Arrival placement and the pause-on-jump event: a ship that jumps through a gate arrives sitting on the far gate
/// (parented to it, zero offset), even though jump points have no mass, and publishes JumpExited for its faction in the
/// destination system, which pauses the game by default like WarpExited.
/// </summary>
[TestFixture]
[NonParallelizable]
public class JumpArrivalTests
{
    sealed record Scene(Game Game, StarSystem Sol, int Faction, Entity Ship, JumpPointDB Gate, Entity FarSide, DateTime Due);

    static Scene Build()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 503);
        var game = created.Game;
        var sol = game.Systems.Single(s => s.ManagerID == "system-sol");
        int faction = created.Faction.Id;
        var ship = sol.GetAllEntitiesWithDataBlob<ShipInfoDB>().First(s => s.FactionOwnerID == faction);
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

    static ShipJumpAction Jump(Scene s)
    {
        var jump = ShipJumpAction.Create(s.Ship, s.Gate);
        jump.ActionOnDate = s.Due;
        Assert.That(s.Game.OrderHandler.HandleOrder(jump), Is.True);
        using (s.Sol.EnterProcessing())
            s.Game.ProcessorManager.GetInstanceProcessor(nameof(ActionQueueProcessor)).ProcessEntity(s.Ship, s.Due);
        s.Game.Transfers.ApplyPending();
        return jump;
    }

    static PositionDB Pos(Entity e) => e.TryGetDataBlob<PositionDB>(out var p) ? p : throw new KeyNotFoundException(nameof(PositionDB));

    static FactionEventLog Log(Scene s)
    {
        Assert.That(s.Game.Factions[s.Faction].TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        return (FactionEventLog)info!.EventLog;
    }

    [Test]
    public void AJumpedShip_ArrivesSittingOnTheFarGate()
    {
        var s = Build();
        // Both gates sit away from their stars.
        Assert.That(Pos(s.Gate.OwningEntity!).RelativePosition.Length(), Is.GreaterThan(1e9), "near gate off the star");
        Assert.That(Pos(s.FarSide).RelativePosition.Length(), Is.GreaterThan(1e9), "far gate off its star");
        Assert.That(s.FarSide.HasDataBlob<MassVolumeDB>(), Is.False, "jump points are massless: the case that broke arrival");

        // Put the ship on the near gate, as its warp to the gate leaves it.
        var shipPos = Pos(s.Ship);
        shipPos.SetParent(s.Gate.OwningEntity);
        shipPos.RelativePosition = Vector3.Zero;

        Jump(s);

        Assert.That(s.Ship.Manager, Is.SameAs(s.FarSide.Manager), "arrived in the destination system");
        Assert.That(shipPos.Parent, Is.SameAs(s.FarSide), "parented to the destination jump point");
        Assert.That(shipPos.RelativePosition.Length(), Is.LessThan(1.0), "zero offset from the destination jump point");
        Assert.That((shipPos.AbsolutePosition - Pos(s.FarSide).AbsolutePosition).Length(), Is.LessThan(1.0),
            "absolute position is the destination jump point's, not twice its distance from the star");
    }

    [Test]
    public void SetParent_ToAMasslessJumpPoint_KeepsThePositionRelativeToIt()
    {
        var s = Build();
        var shipPos = Pos(s.Ship);
        var gatePos = Pos(s.Gate.OwningEntity!);
        var before = shipPos.AbsolutePosition;
        shipPos.SetParent(s.Gate.OwningEntity);
        Assert.That((shipPos.RelativePosition - (before - gatePos.AbsolutePosition)).Length(), Is.LessThan(1.0));
        Assert.That((shipPos.AbsolutePosition - before).Length(), Is.LessThan(1.0), "re-parenting does not move the ship");
    }

    [Test]
    public void CompletingAJump_PublishesJumpExited_ForTheFactionInTheDestinationSystem()
    {
        var s = Build();
        var log = Log(s);
        Assert.That(s.Game.Settings.DefaultHaltOnEvents[EventType.JumpExited], Is.True, "JumpExited pauses by default");
        Assert.That(log.HaltsOn(EventType.JumpExited), Is.True, "a new faction pauses on JumpExited");

        Jump(s);

        var farSystem = (StarSystem)s.FarSide.Manager;
        var events = log.GetEvents().Where(e => e.EventType == EventType.JumpExited).ToList();
        Assert.That(events, Has.Count.EqualTo(1));
        var ev = events[0];
        Assert.That(ev.FactionId, Is.EqualTo(s.Faction));
        Assert.That(ev.SystemId, Is.EqualTo(farSystem.ManagerID));
        Assert.That(ev.EntityId, Is.EqualTo(s.Ship.Id));
        Assert.That(ev.Message, Does.Contain(farSystem.NameDB.GetName(s.Faction)));
    }
}

