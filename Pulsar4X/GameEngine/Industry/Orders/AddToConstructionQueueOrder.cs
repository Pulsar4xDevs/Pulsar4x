using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry.Orders;

public class AddToConstructionQueueOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Add To Construction Queue";

    public override string Details => _upgradeLineId != null
        ? "Upgrade to " + (_design?.Name ?? "design")
        : _instance != null
            ? "Install " + (_instance.Design?.Name ?? "component")
            : "Install " + (_design?.Name ?? "design");

    internal override Entity EntityCommanding => _actor;
    protected override void BindCommanding(Entity entity) => _actor = entity;

    private Entity _actor;
    private Entity? _targetColony;
    private ComponentDesign? _design;
    private ComponentInstance? _instance;
    private string? _upgradeLineId;

    /// <summary>A station builds onto itself; <see cref="Stations.InPlaceRefusal"/> says which parts.</summary>
    private bool OnItsOwnStation => _targetColony == null && Stations.IsStation(_actor);

    private AddToConstructionQueueOrder(Entity actor, ComponentDesign? design, ComponentInstance? instance, Entity? targetColony)
    {
        _actor = actor;
        _targetColony = targetColony;
        _design = design;
        _instance = instance;
        RequestingFactionGuid = actor.FactionOwnerID;
        EntityCommandingGuid = actor.Id;
        CreatedDate = actor.StarSysDateTime;
        UseActionLanes = false;
    }

    public static AddToConstructionQueueOrder CreateMount(Entity actor, ComponentInstance instance)
        => new AddToConstructionQueueOrder(actor, instance.Design, instance, null);

    public static AddToConstructionQueueOrder CreateMount(Entity actor, ComponentInstance instance, Entity colony)
        => new AddToConstructionQueueOrder(actor, instance.Design, instance, colony);

    public static AddToConstructionQueueOrder CreateAssemble(Entity actor, ComponentDesign design)
        => new AddToConstructionQueueOrder(actor, design, null, null);

    public static AddToConstructionQueueOrder CreateAssemble(Entity actor, ComponentDesign design, Entity colony)
        => new AddToConstructionQueueOrder(actor, design, null, colony);

    /// <summary>
    /// Replace the facility behind <paramref name="lineId"/> with <paramref name="design"/>.
    /// A crate design names the warehouse crate to mount. A site-only design passes null and assembles.
    /// </summary>
    public static AddToConstructionQueueOrder CreateUpgrade(Entity colony, string lineId, ComponentDesign design, ComponentInstance? crate)
        => new AddToConstructionQueueOrder(colony, design, crate, null) { _upgradeLineId = lineId };

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    internal override void Execute(DateTime atDateTime)
    {
        if (!_actor.TryGetDataBlob<LocalConstructionDB>(out var constructionDB))
            return;

        LocalConstructionJob job;
        if (OnItsOwnStation && _actor.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var info))
            job = Stations.InPlaceJob(info, _instance?.Design ?? _design!, _instance);
        else
            job = _instance != null
                ? new LocalConstructionJob(_instance.Design, _instance)
                : new LocalConstructionJob(_design!);
        if (_targetColony != null)
            job.TargetEntityId = _targetColony.Id;
        job.UpgradeLineId = _upgradeLineId;
        if (_upgradeLineId != null)
            job.ScrapEnergy = FacilityUpgrade.ScrapEnergy(_actor, _upgradeLineId);
        constructionDB.BuildQueue.Enqueue(job);
        if (_targetColony == null)
            IndustryTools.FeedAssembly(_actor, job);
        // An upgrade's scrap energy is a grid load from now.
        Pulsar4X.Energy.ColonyPowerProcessor.RefreshDemand(_actor);
    }


    internal override bool IsValidCommand(Game game)
    {
        if (_actor == null)
            return false;
        if (_upgradeLineId != null)
            return _design != null && FacilityUpgrade.Rejection(_actor, _upgradeLineId, _design, _instance) == null;
        if (Pulsar4X.GeoSurveys.GeoSurveyLevels.InstallRefusal(_instance?.Design ?? _design, _targetColony ?? _actor) != null)
            return false;
        if (!_actor.TryGetDataBlob<LocalConstructionDB>(out var construction) || construction.PointsPerDay <= 0)
            return false;
        if (_targetColony != null)
        {
            if (!_targetColony.HasDataBlob<ColonyInfoDB>()
                || _targetColony.FactionOwnerID != _actor.FactionOwnerID
                || !LocalConstructionProcessor.InMountRange(_actor, _targetColony))
                return false;
        }
        else if (!_actor.HasDataBlob<ColonyInfoDB>() && !OnItsOwnStation)
            return false;

        if (_instance != null)
        {
            if (!OnItsOwnStation && !LocalConstructionJob.IsCrate(_instance.Design))
                return false;
            if (!_actor.TryGetDataBlob<CargoStorageDB>(out var storage)
                || storage.GetUnitsStored(_instance, false) < 1)
                return false;
            foreach (var job in construction.BuildQueue)
            {
                if (job.Instance != null && job.Instance.ID == _instance.ID)
                    return false;
            }
            return true;
        }

        return _design != null && (OnItsOwnStation || LocalConstructionJob.IsSiteOnly(_design))
            && game.Factions.TryGetValue(_actor.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var info)
            && LocalConstructionJob.ResearchRefusal(info, _design) == null;
    }
}
