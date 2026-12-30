using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Names;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Fleets;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// Fleet-level jump order. Creates per-ship warp + jump commands so each ship
/// independently warps to the gate and jumps through when it arrives.
/// </summary>
public class JumpOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;

    public override bool IsBlocking => true;

    public override string Name => "Jump fleet through gate";

    public override string Details => "Warp fleet to jump gate and transit";

    Entity _factionEntity;

    public JumpPointDB JumpGate { get; private set; }

    internal override Entity EntityCommanding { get { return _entityCommanding; } }

    [JsonProperty]
    List<ShipJumpAction> _shipJumpCommands = new List<ShipJumpAction>();

    /// <summary>The fleet entity's own transfer is waiting for the end of the step. Not saved: the queue is applied before
    /// any save, and <see cref="CheckProgress"/> asks again (it is a no-op once the fleet is on the far side).</summary>
    [JsonIgnore]
    bool _fleetTransitQueued;

    public static bool CreateAndExecute(Game game, Entity faction, Entity fleetEntity, JumpPointDB jumpGate)
    {
        var cmd = new JumpOrder()
        {
            RequestingFactionGuid = faction.Id,
            EntityCommandingGuid = fleetEntity.Id,
            CreatedDate = fleetEntity.Manager.ManagerSubpulses.StarSysDateTime,
            JumpGate = jumpGate
        };

        return game.OrderHandler.HandleOrder(cmd);
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (IsRunning) return;
        if (!_entityCommanding.TryGetDataBlob<FleetDB>(out var fleetDB)) return;
        if (JumpGate.OwningEntity == null) return;

        var gateEntity = JumpGate.OwningEntity;
        var ships = fleetDB.Children.Where(c => c.HasDataBlob<ShipInfoDB>());

        foreach (var ship in ships)
        {
            // Warp only moves a ship; a ship with no jump drive cannot go through.
            if (!ship.HasDataBlob<JumpDriveAbilityDB>()) continue;

            // Queue a warp command if the ship isn't already at the gate
            if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var shipParent = positionDB.Parent;
            if (shipParent != gateEntity)
            {
                if (!ship.HasDataBlob<WarpAbilityDB>()) continue;

                var warpCmd = WarpMoveAction.CreateCommandEZ(ship, gateEntity, atDateTime);
                ship.Manager.Game.OrderHandler.HandleOrder(warpCmd);
            }

            // Queue a per-ship jump command (will execute after warp completes)
            var jumpCmd = ShipJumpAction.Create(ship, JumpGate);
            ship.Manager.Game.OrderHandler.HandleOrder(jumpCmd);
            _shipJumpCommands.Add(jumpCmd);
        }

        // Nothing could go through: the fleet entity must not jump on its own.
        if (_shipJumpCommands.Count == 0)
        {
            Fail("No ship in the fleet has a jump drive.");
            return;
        }

        MarkRunning();
    }

    protected override void CheckProgress()
    {
        if (!IsRunning)
            return;

        if (_shipJumpCommands.Any(c => c.Status == ActionStatus.Failed))
        {
            Fail("A ship of the fleet could not make the jump.");
            return;
        }

        foreach (var cmd in _shipJumpCommands)
        {
            if (!cmd.PollFinished())
                return;
        }

        // All ships have jumped: the fleet entity follows them. During a step the transfer waits for the end of the step
        // (Game.Transfers), and the order finishes only when it has happened.
        var gateEntity = JumpGate.OwningEntity;
        if (gateEntity?.Manager == null || !gateEntity.Manager.TryGetGlobalEntityById(JumpGate.DestinationId, out var destinationEntity))
        {
            Fail("The far side of the jump gate is missing.");
            return;
        }
        if (_entityCommanding.Manager == destinationEntity.Manager)
        {
            Succeed();
            return;
        }
        if (!_fleetTransitQueued)
        {
            _fleetTransitQueued = true;
            var fleet = _entityCommanding;
            fleet.Manager.Game.Transfers.Transfer(fleet, destinationEntity.Manager!,
                arrived: Succeed,
                stillWanted: () => ShipJumpAction.StillQueued(fleet, this),
                failed: message => Fail("The fleet could not follow its ships: " + message),
                wake: () => ShipJumpAction.WakeActionQueue(fleet));
        }
    }

    internal override bool IsValidCommand(Game game)
    {
        if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
        {
            return true;
        }
        return false;
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Per-ship jump command. Transfers a single ship through a jump gate
/// when executed (typically after a warp command completes).
/// </summary>
public class ShipJumpAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;

    /// <summary>Blocks the movement lane: a later movement line must not start at the near gate while the transit is
    /// still to come (or waiting for the end of the step), and a replaced order waits for it.</summary>
    public override bool IsBlocking => true;

    public override string Name => "Transit jump gate";

    public override string Details => _charging ? "Charging the jump drive" : "Transit through the jump gate";

    Entity _factionEntity;
    [JsonProperty]
    JumpPointDB _jumpGate;

    /// <summary>
    /// This ship's transit is waiting for the end of the step. Not saved: a transit waiting for the end of a step is not
    /// saved either (the queue is applied before any save). Should a save ever catch one, the jump runs again instead of
    /// waiting for ever; Execute finishes at once if the ship is already through.
    /// </summary>
    [JsonIgnore]
    bool _transitBooked;

    /// <summary>The last try found the store short of the jump energy. Not saved: the next try asks again.</summary>
    [JsonIgnore]
    bool _charging;

    internal override Entity EntityCommanding => _entityCommanding;

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed)
            return;
        if (_jumpGate == null)
        {
            Fail("The jump gate is missing.");
            return;
        }
    }

    /// <summary>The action is still in the entity's queue (not cancelled or replaced while its transit waited).</summary>
    internal static bool StillQueued(Entity entity, EntityAction action)
        => entity.TryGetDataBlob<ActionQueueDB>(out var queue) && queue.ActionList.Contains(action);

    /// <summary>
    /// After its transit applied at the end of a step: an action queue interrupt for the entity at the new system's
    /// current time, so the finished jump is noted and the next line (or the agent's next plan) starts at the arrival
    /// instant, first thing in the next step, instead of at the queue's next hotloop pass (5-10 game minutes later).
    /// <para>An interrupt rather than a <c>ProcessEntity</c> call here: a follow-on that moves the entity again (straight
    /// back through the same gate) would otherwise transfer it into a manager that still holds it tagged for removal,
    /// which throws; the next step removes tagged entities before it runs interrupts. It also keeps every line running on
    /// its system's thread, and anything it transfers goes through the next step's queue.</para>
    /// </summary>
    internal static void WakeActionQueue(Entity entity)
    {
        if (!entity.IsValid || entity.Manager?.ManagerSubpulses is not { } pulses)
            return;
        pulses.AddEntityInterupt(pulses.NextSafeInterruptTime, nameof(ActionQueueProcessor), entity);
    }

    public static ShipJumpAction Create(Entity ship, JumpPointDB jumpGate)
    {
        return new ShipJumpAction()
        {
            RequestingFactionGuid = ship.FactionOwnerID,
            EntityCommandingGuid = ship.Id,
            CreatedDate = ship.Manager.ManagerSubpulses.StarSysDateTime,
            _jumpGate = jumpGate,
        };
    }

    internal override void Execute(DateTime atDateTime)
    {
        // The transit is already waiting for the end of the step.
        if (_transitBooked) return;
        if (_jumpGate.OwningEntity == null) { Fail("The jump gate is gone."); return; }

        // Lazy galaxy: the far side is not built yet. Ask for it (it is built on the main thread before the next step)
        // and try again then.
        if (_jumpGate.IsStub && _entityCommanding.Manager.Game.Galaxy is { } galaxy)
        {
            galaxy.RequestBuild(_jumpGate.TargetStarId!.Value);
            return;
        }

        if (_entityCommanding.Manager.TryGetGlobalEntityById(_jumpGate.DestinationId, out var destinationEntity))
        {
            // Already through (a rehydrated jump whose transit had applied): finish.
            if (_entityCommanding.Manager == destinationEntity.Manager)
            {
                Succeed();
                return;
            }

            // The jump drive: a ship that can never jump fails; one whose store is short waits and tries again.
            if (!JumpDrive.CanJump(_entityCommanding, out var refusal))
            {
                Fail("Cannot jump: " + refusal + ".");
                return;
            }
            _charging = !JumpDrive.TryPayEnergy(_entityCommanding, atDateTime);
            if (_charging)
                return;

            // Transfer this ship to the destination system. During a step the transfer and everything in the callback
            // wait for the main thread at the end of the step (Game.Transfers). The order finishes there too, so an agent
            // woken by it plans from the far gate, not from the near one the ship is still at. A jump cancelled meanwhile
            // does not happen; a transit that cannot happen, or an arrival that throws, fails the order; after the step
            // the ship's action queue runs at once (wake).
            MarkRunning();
            _transitBooked = true;
            var ship = _entityCommanding;
            ship.Manager.Game.Transfers.Transfer(ship, destinationEntity.Manager!, arrived: () =>
            {
                // Drop any warp bubble. The next plan in the new system moves on from the gate.
                if (_entityCommanding.HasDataBlob<WarpMovingDB>())
                    _entityCommanding.RemoveDataBlob<WarpMovingDB>();

                if (!_entityCommanding.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                positionDB.MoveType = PositionDB.MoveTypes.None;
                positionDB.Velocity = Vector2.Zero;
                // Arrive sitting on the far gate, as a warp exit parks on its target: parent first, then the offset.
                positionDB.SetParent(destinationEntity);
                positionDB.RelativePosition = Vector3.Zero;
                // The first ship through is what reveals the system it arrived in.
                if (_jumpGate.OwningEntity != null)
                    JumpPointReveal.Transited(ship.Manager.Game, ship.FactionOwnerID, _jumpGate.OwningEntity,
                        ship.Manager.ManagerSubpulses?.StarSysDateTime ?? ship.StarSysDateTime);
                PublishJumpExited(ship, destinationEntity);
                Succeed();
            },
            stillWanted: () => StillQueued(ship, this),
            failed: message => Fail("The jump did not complete. " + message),
            wake: () => WakeActionQueue(ship));
            return;
        }

        // The far side does not exist (and is not an unbuilt star): nothing to jump to.
        Fail("The far side of the jump gate is missing.");
    }


    internal override bool IsValidCommand(Game game)
    {
        if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
        {
            return true;
        }
        return false;
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    /// <summary>A ship finished its transit through a jump gate: <see cref="EventType.JumpExited"/> for its faction,
    /// in the destination system, naming the ship and the system it arrived in.</summary>
    static void PublishJumpExited(Entity ship, Entity destinationGate)
    {
        string name = ship.TryGetDataBlob<NameDB>(out var names)
            ? names.GetName(ship.FactionOwnerID)
            : "Ship";
        var destination = destinationGate.Manager as StarSystem;
        string message = destination != null
            ? $"{name} jumped to {destination.NameDB.GetName(ship.FactionOwnerID)}"
            : $"{name} jumped through a jump gate";
        var ev = Event.Create(
            EventType.JumpExited,
            ship.Manager?.ManagerSubpulses?.StarSysDateTime ?? ship.StarSysDateTime,
            message,
            ship.FactionOwnerID,
            destinationGate.Manager?.ManagerID,
            ship.Id);
        ship.Manager?.Game.Events.Publish(ev);
    }
}
