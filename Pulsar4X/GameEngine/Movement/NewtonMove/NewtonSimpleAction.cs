using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Movement;

public class NewtonSimpleAction : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement;
    public override bool IsBlocking => true;
    public override string Name { get {return _name;}}

    string _name = "Newtonion Manuver";

    public override string Details
    {
        get
        {
            return _details;
        }
    }
    string _details = "";

    Entity _factionEntity;
    internal override Entity EntityCommanding { get { return _entityCommanding; } }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        AttachSimpleBurn();
    }

    void AttachSimpleBurn()
    {
        if (Status != ActionStatus.Running)
            return;
        if (_entityCommanding != null && _entityCommanding.TryGetDataBlob<NewtonSimpleMoveDB>(out var burn))
            _db = burn;
        else
            Fail("The burn is missing.");
    }
    public Vector3 OrbitrelativeDeltaV;
    public KeplerElements StartKE;
    public KeplerElements TargetKE;

    NewtonSimpleMoveDB _db;

    DateTime _vectorDateTime;

    public List<(string item, double value)> DebugDetails = new List<(string, double)>();

    public static NewtonSimpleAction CreateCommand(int faction, Entity orderEntity, Vector3 position, Vector3 startvelocity, Vector3 endvelocity, DateTime manuverNodeTime, string name="Newtonion thrust")
    {
        if (!orderEntity.TryGetDataBlob<OrbitDB>(out var orbitDB)) throw new KeyNotFoundException(nameof(OrbitDB));
        var sgp = orbitDB.GravitationalParameter_m3S2;
        KeplerElements startKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, position, startvelocity, manuverNodeTime);
        KeplerElements tgtKE = OrbitMath.KeplerFromPositionAndVelocity(sgp, position, endvelocity, manuverNodeTime);
        return CreateCommand(faction, orderEntity, manuverNodeTime, startKE, tgtKE, name);
    }

    /// <summary>
    /// Builds the action but does NOT queue it — the caller (usually an IGoalToActionsPlanner) submits it
    /// so that it can be tagged with the goal it belongs to. Same convention as
    /// WarpMoveAction.CreateCommandEZ.
    /// </summary>
    public static NewtonSimpleAction CreateCommand(int faction, Entity orderEntity, DateTime manuverNodeTime, KeplerElements startKE, KeplerElements finKE, string name="Newtonion Simple thrust")
    {

        var startVec = OrbitalMath.GetStateVectors(startKE, manuverNodeTime);

        var tgtVec = OrbitalMath.GetStateVectors(finKE, manuverNodeTime);


        var manuverVector = tgtVec.velocity - startVec.velocity;
        var manuverDV = manuverVector.Length();

        var cmd = new NewtonSimpleAction()
        {
            RequestingFactionGuid = faction,
            EntityCommandingGuid = orderEntity.Id,
            _entityCommanding = orderEntity,
            CreatedDate = orderEntity.Manager.ManagerSubpulses.StarSysDateTime,
            OrbitrelativeDeltaV = new Vector3(manuverVector.X, manuverVector.Y, 0),
            StartKE = startKE,
            TargetKE = finKE,
            _vectorDateTime = manuverNodeTime,
            ActionOnDate = manuverNodeTime,
            _name = name,

        };

        cmd.UpdateDetailString();
        return cmd;
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (!IsRunning && atDateTime >= ActionOnDate)
        {
            var parent = _entityCommanding.GetSOIParentEntity();

            if(parent == null) throw new NullReferenceException("parent cannot be null");

            // var currentVel = _entityCommanding.GetRelativeFutureVelocity(atDateTime);

            // var parentMass = _entityCommanding.GetSOIParentEntity().GetDataBlob<MassVolumeDB>().MassTotal;
            // var myMass = _entityCommanding.GetDataBlob<MassVolumeDB>().MassTotal;
            // var sgp = GeneralMath.StandardGravitationalParameter(myMass + parentMass);

            // var futurePosition = _entityCommanding.GetRelativeFuturePosition(_vectorDateTime);
            // var futureVector = _entityCommanding.GetRelativeFutureVelocity(_vectorDateTime);

            _db = new NewtonSimpleMoveDB(parent, StartKE, TargetKE, ActionOnDate);
            _entityCommanding.SetDataBlob(_db);
            // Apply at this action's datetime. The 30s hotloop is for burns that span ticks;
            // an instantaneous circularise must not wait for the next NewtonSimple cadence.
            NewtonSimpleProcessor.ProcessEntity(_entityCommanding, atDateTime);

            UpdateDetailString();
            MarkRunning();
        }
    }

    public override void Stop(DateTime at)
    {
        if (_entityCommanding == null || _db == null)
            return;
        NewtonSimpleProcessor.Abort(_entityCommanding, at);
    }

    public override void UpdateDetailString()
    {
        if(ActionOnDate > _entityCommanding.StarSysDateTime)
            _details = "Waiting " + (ActionOnDate - _entityCommanding.StarSysDateTime).ToString("d'd 'h'h 'm'm 's's'") + "\n"
                       + "   to expend  " + Stringify.Velocity(OrbitrelativeDeltaV.Length()) + " Δv";
        else if(Status is ActionStatus.Running or ActionStatus.Succeeded)
            _details = "Manuvering ";
    }

    protected override void CheckProgress()
    {
        if (!IsRunning || _db == null)
            return;
        if (_db.IsFailed)
        {
            Fail("not enough ΔV");
            return;
        }
        if (_db.IsComplete)
            Succeed();
    }

    internal override bool IsValidCommand(Game game)
    {
        if (CommandHelpers.IsCommandValid(game.GlobalManager, RequestingFactionGuid, EntityCommandingGuid, out _factionEntity, out _entityCommanding))
            return true;
        else
            return false;
    }

    public override EntityAction Clone()
    {
        var copy = new NewtonSimpleAction
        {
            UseActionLanes = UseActionLanes,
            ParentGoalId = ParentGoalId,
            RequestingFactionGuid = RequestingFactionGuid,
            EntityCommandingGuid = EntityCommandingGuid,
            _entityCommanding = _entityCommanding,
            CreatedDate = CreatedDate,
            ActionOnDate = ActionOnDate,
            OrbitrelativeDeltaV = OrbitrelativeDeltaV,
            StartKE = StartKE,
            TargetKE = TargetKE,
            _vectorDateTime = _vectorDateTime,
            _name = _name,
        };
        if (_entityCommanding != null)
            copy.UpdateDetailString();
        return copy;
    }

    /// <summary>Fuel already burned versus the burn's planned fuel, once the simple-move blob has a total.</summary>
    public double? TryGetProgress()
    {
        if (_db == null)
            return null;
        if (_db.IsComplete)
            return 1.0;
        return Pulsar4X.Api.OrderProgress.Fraction(_db.FuelBurned, _db.FuelTotal);
    }
}
