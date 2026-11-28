using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Messaging;
using Pulsar4X.Movement;

namespace Pulsar4X.GeoSurveys;


public class GeoSurveyOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.Movement | ActionLaneTypes.InteractWithExternalEntity;

    public override bool IsBlocking => true;

    public override string Name
    {
        get
        {
            if (Target == null)
                return "Geo Survey";
            return $"Geo Survey {Target.GetOwnersName()} ({GetProgressPercent():0}%)";
        }
    }

    public override string Details => $"{GetProgressPercent():0}%";

    public Entity Target { get; private set; }
    public GeoSurveyableDB? TargetGeoSurveyDB { get; private set; } = null;
    public DateTime? PreviousUpdate { get; private set; } = null;
    [JsonIgnore]
    public GeoSurveyProcessor? Processor { get; private set; } = null;

    internal override Entity EntityCommanding
    {
        get { return _entityCommanding; }
    }

    public override void Rehydrate(Game game)
    {
        base.Rehydrate(game);
        if (Status == ActionStatus.Failed)
            return;
        if (Target != null && Target.TryGetDataBlob<GeoSurveyableDB>(out var survey))
            TargetGeoSurveyDB = survey;
        if (Status != ActionStatus.Running)
            return;
        if (_entityCommanding == null || Target == null || TargetGeoSurveyDB == null)
        {
            Fail("The survey target is missing.");
            return;
        }

        uint before = PointsRemaining();
        Processor = new GeoSurveyProcessor(_entityCommanding, Target);
        if (PointsRemaining() != before)
            Fail("The survey could not be reattached.");
    }

    int ShipTier()
    {
        int factionId = EntityCommanding != null ? EntityCommanding.FactionOwnerID : RequestingFactionGuid;
        return GeoSurveyLevels.ShipSurveyTier(EntityCommanding?.Manager?.Game, factionId);
    }

    uint PointsRemaining()
    {
        if (TargetGeoSurveyDB == null)
            return 0;
        int factionId = EntityCommanding != null ? EntityCommanding.FactionOwnerID : RequestingFactionGuid;
        return GeoSurveyLevels.CurrentStageRemaining(TargetGeoSurveyDB, factionId, ShipTier());
    }

    public GeoSurveyOrder() { }
    
    
    public GeoSurveyOrder(Entity commandingEntity, Entity target)
    {
        _entityCommanding = commandingEntity;
        Target = target;
        RequestingFactionGuid = commandingEntity.FactionOwnerID;
        EntityCommandingGuid = commandingEntity.Id;
        if(Target.TryGetDataBlob<GeoSurveyableDB>(out var geoSurveyableDB))
        {
            TargetGeoSurveyDB = geoSurveyableDB;
        }
    }

    public override EntityAction Clone()
    {
        var command = new GeoSurveyOrder(EntityCommanding, Target)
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
        if (TargetGeoSurveyDB == null)
            return _isFinished = true;
        int factionId = EntityCommanding != null ? EntityCommanding.FactionOwnerID : RequestingFactionGuid;
        return _isFinished = !TargetGeoSurveyDB.NeedsSurvey(factionId, ShipTier());
    }

    internal override void Execute(DateTime atDateTime)
    {
        if(!IsRunning)
        {
            IsRunning = true;
            PreviousUpdate = atDateTime;
            Processor = new GeoSurveyProcessor(EntityCommanding, Target);
            PublishSurveyChanged();
        }
        else if (PreviousUpdate != null && atDateTime - PreviousUpdate >= TimeSpan.FromDays(1))
        {
            Processor?.ProcessEntity(EntityCommanding, atDateTime);
            PreviousUpdate = atDateTime;
            PublishSurveyChanged();
        }
    }

    void PublishSurveyChanged()
    {
        // EntityCard re-reads the open entity's snapshot each frame. The ship snapshot
        // carries the order line; the body snapshot carries GeoSurveyView and the mineral
        // reveal. Push both, addressed to the surveying faction, or the body window stays stale.
        int? factionId = EntityCommanding?.FactionOwnerID;
        PublishChanged(EntityCommanding, factionId);
        if (Target != null && !ReferenceEquals(Target, EntityCommanding))
            PublishChanged(Target, factionId);
    }

    static void PublishChanged(Entity? entity, int? factionId)
    {
        if (entity?.Manager == null)
            return;
        MessagePublisher.Instance.Publish(Message.Create(
            MessageTypes.EntityChanged,
            entityId: entity.Id,
            systemId: entity.Manager.ManagerID,
            factionId: factionId));
    }

    internal override bool IsValidCommand(Game game)
    {
        return TargetGeoSurveyDB != null;
    }

    public static GeoSurveyOrder CreateCommand(int requestingFactionId, Entity fleet, Entity target)
    {
        var command = new GeoSurveyOrder(fleet, target)
        {
            RequestingFactionGuid = requestingFactionId
        };

        return command;
    }

    private float GetProgressPercent()
    {
        if (TargetGeoSurveyDB == null) return 0f;

        // Planner constructs this without going through CreateCommand; faction is the ship owner.
        int factionId = EntityCommanding != null
            ? EntityCommanding.FactionOwnerID
            : RequestingFactionGuid;
        return GeoSurveyLevels.StagePercent(TargetGeoSurveyDB, factionId, ShipTier());
    }

    /// <summary>Survey points completed versus required. Null if the required total is zero.</summary>
    public double? TryGetProgress()
    {
        if (TargetGeoSurveyDB == null)
            return null;
        int factionId = EntityCommanding != null
            ? EntityCommanding.FactionOwnerID
            : RequestingFactionGuid;
        int tier = GeoSurveyLevels.ShipSurveyTier(EntityCommanding?.Manager?.Game, factionId);
        uint required = GeoSurveyLevels.CurrentStageCost(TargetGeoSurveyDB, factionId, tier);
        if (required == 0)
            return GeoSurveyLevels.HasSurveyStarted(TargetGeoSurveyDB, factionId) ? null : 0.0;
        uint remaining = GeoSurveyLevels.CurrentStageRemaining(TargetGeoSurveyDB, factionId, tier);
        return Pulsar4X.Api.OrderProgress.Fraction(required - remaining, required);
    }
}
