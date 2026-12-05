using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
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
            // Queue a warp command if the ship isn't already at the gate
            var shipParent = ship.GetDataBlob<PositionDB>().Parent;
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

        IsRunning = true;
    }

    internal override bool IsFinished()
    {
        if (!IsRunning)
            return _isFinished = false;

        foreach (var cmd in _shipJumpCommands)
        {
            if (!cmd.IsFinished())
                return _isFinished = false;
        }

        // All ships have jumped — transfer the fleet entity to the destination system
        if (!_isFinished)
        {
            if (JumpGate.OwningEntity.Manager.TryGetGlobalEntityById(JumpGate.DestinationId, out var destinationEntity))
            {
                destinationEntity.Manager.Game.Transfers.Transfer(_entityCommanding, destinationEntity.Manager);
            }
            _isFinished = true;
        }

        return _isFinished;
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

    public override bool IsBlocking => false;

    public override string Name => "Transit jump gate";

    public override string Details => "Transit through the jump gate";

    Entity _factionEntity;
    [JsonProperty]
    JumpPointDB _jumpGate;

    internal override Entity EntityCommanding => _entityCommanding;

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed)
            return;
        if (_jumpGate == null)
            Fail("The jump gate is missing.");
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
        if (IsRunning) return;
        if (_jumpGate.OwningEntity == null) { _isFinished = true; return; }

        // Lazy galaxy: the far side is not built yet. Ask for it (it is built on the main thread before the next step)
        // and try again then.
        if (_jumpGate.IsStub && _entityCommanding.Manager.Game.Galaxy is { } galaxy)
        {
            galaxy.RequestBuild(_jumpGate.TargetStarId!.Value);
            return;
        }

        if (_entityCommanding.Manager.TryGetGlobalEntityById(_jumpGate.DestinationId, out var destinationEntity))
        {
            // Transfer this ship to the destination system. During a step the transfer and everything in the callback
            // wait for the main thread at the end of the step (Game.Transfers). The order finishes there too, so an agent
            // woken by it plans from the far gate, not from the near one the ship is still at.
            IsRunning = true;
            _entityCommanding.Manager.Game.Transfers.Transfer(_entityCommanding, destinationEntity.Manager, () =>
            {
                // Drop any warp bubble. The next plan in the new system moves on from the gate.
                if (_entityCommanding.HasDataBlob<WarpMovingDB>())
                    _entityCommanding.RemoveDataBlob<WarpMovingDB>();

                var positionDB = _entityCommanding.GetDataBlob<PositionDB>();
                positionDB.MoveType = PositionDB.MoveTypes.None;
                positionDB.Velocity = Vector2.Zero;
                positionDB.AbsolutePosition = destinationEntity.GetDataBlob<PositionDB>().AbsolutePosition;
                positionDB.SetParent(destinationEntity);
                _isFinished = true;
            });
            return;
        }

        _isFinished = true;
    }

    internal override bool IsFinished()
    {
        return _isFinished;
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
