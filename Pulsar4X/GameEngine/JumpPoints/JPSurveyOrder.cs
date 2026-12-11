using System;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;

namespace Pulsar4X.JumpPoints;

public class JPSurveyOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement | ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name => $"Jump Point Survey {Target.GetOwnersName()} ({GetProgressPercent()}%)";

    public override string Details => $"{GetProgressPercent():0}%";

    public Entity Target { get; private set; }
    public JPSurveyableDB? TargetSurveyDB { get; private set; } = null;
    public DateTime? PreviousUpdate { get; private set; } = null;
    [JsonIgnore]
    public JPSurveyProcessor? Processor { get; private set; } = null;

    internal override Entity EntityCommanding
    {
        get { return _entityCommanding; }
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed)
            return;
        if (Target != null && Target.TryGetDataBlob<JPSurveyableDB>(out var survey))
            TargetSurveyDB = survey;
        if (Status != ActionStatus.Running)
            return;
        if (_entityCommanding == null || !_entityCommanding.HasDataBlob<JPSurveyDB>())
            Fail("The jump-point survey is missing.");
    }

    public JPSurveyOrder() { }
    public JPSurveyOrder(Entity commandingEntity, Entity target)
    {
        _entityCommanding = commandingEntity;
        Target = target;
        RequestingFactionGuid = commandingEntity.FactionOwnerID;
        EntityCommandingGuid = commandingEntity.Id;
        if(Target.TryGetDataBlob<JPSurveyableDB>(out var jpSurveyableDB))
        {
            TargetSurveyDB = jpSurveyableDB;
        }
    }

    public override EntityAction Clone()
    {
        var command = new JPSurveyOrder(EntityCommanding, Target)
        {
            UseActionLanes = this.UseActionLanes,
            RequestingFactionGuid = this.RequestingFactionGuid,
            EntityCommandingGuid = this.EntityCommandingGuid,
            CreatedDate = this.CreatedDate,
            ActionOnDate = this.ActionOnDate,
            ActionedOnDate = this.ActionedOnDate,
            IsRunning = this.IsRunning
        };

        return command;
    }

    internal override bool IsFinished()
    {
        return _isFinished = TargetSurveyDB == null ? true : TargetSurveyDB.IsSurveyComplete(EntityCommanding.FactionOwnerID);
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (IsFinished())
        {
            Status = ActionStatus.Succeeded;
            return;
        }

        if(Status != ActionStatus.Running)
        {
            Status = ActionStatus.Running;
            PreviousUpdate = atDateTime;
            _entityCommanding.SetDataBlob(new JPSurveyDB() { TargetId = Target.Id });
        }
    }

    internal override bool IsValidCommand(Game game)
    {
        return TargetSurveyDB != null;
    }
    

    
    public static JPSurveyOrder CreateCommand(int requestingFactionId, Entity fleet, Entity target)
    {
        var command = new JPSurveyOrder(fleet, target)
        {
            RequestingFactionGuid = requestingFactionId
        };

        return command;
    }

    private float GetProgressPercent()
    {
        if(TargetSurveyDB == null) return 0f;
        int factionId = EntityCommanding != null
            ? EntityCommanding.FactionOwnerID
            : RequestingFactionGuid;
        if(!TargetSurveyDB.HasSurveyStarted(factionId)) return 0f;

        uint pointsRequired = TargetSurveyDB.PointsRequired;
        uint currentValue = TargetSurveyDB.SurveyPointsRemaining[factionId];

        return (1f - ((float)currentValue / (float)pointsRequired)) * 100f;
    }

    /// <summary>Survey points completed versus required. Null if the required total is zero.</summary>
    public double? TryGetProgress()
    {
        if (TargetSurveyDB == null)
            return null;
        int factionId = EntityCommanding != null
            ? EntityCommanding.FactionOwnerID
            : RequestingFactionGuid;
        if (!TargetSurveyDB.HasSurveyStarted(factionId))
            return 0.0;
        uint required = TargetSurveyDB.PointsRequired;
        if (required == 0)
            return null;
        uint remaining = TargetSurveyDB.SurveyPointsRemaining[factionId];
        return Pulsar4X.Api.OrderProgress.Fraction(required - remaining, required);
    }
}