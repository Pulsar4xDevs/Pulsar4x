using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;
using Pulsar4X.Factions;

namespace Pulsar4X.Technology;

public class AddTechToQueueOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Add Tech To Queue";

    public override string Details => "Instantly adds the given tech to the given labs queue";

    internal override Entity EntityCommanding => _labEntity;
    protected override void BindCommanding(Entity entity) => _labEntity = entity;

    private Entity _labEntity;
    private string _techId;

    private AddTechToQueueOrder(Entity labEntity, string techId)
    {
        _labEntity = labEntity;
        _techId = techId;
    }

    public static AddTechToQueueOrder Create(Entity labEntity, string techId)
    {
        return new AddTechToQueueOrder(labEntity, techId);
    }

    /// <summary>Why <paramref name="techId"/> cannot be queued: unknown, locked (not yet unlocked by research), or for an obsolete design.
    /// Null when it can. A maxed tech is still accepted; the research processor drops it as before.</summary>
    public static string? QueueRefusal(FactionDataStore data, string? techId)
    {
        if (string.IsNullOrEmpty(techId))
            return "No tech given.";
        if (data.LockedTechs.TryGetValue(techId, out var locked) && !data.Techs.ContainsKey(techId))
            return $"{locked.Name} is locked: research what unlocks it first.";
        if (!data.Techs.TryGetValue(techId, out var tech))
            return $"Unknown tech '{techId}'.";
        if (Pulsar4X.Industry.ObsoleteDesigns.ClosesResearch(tech))
            return Pulsar4X.Industry.ObsoleteDesigns.Refusal;
        return null;
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    internal override void Execute(DateTime atDateTime)
    {
        // Finished only after this runs. IsFinished is queried before Execute, so a
        // constant true skips the order and the queue never changes.
        _isFinished = true;
        if(!_labEntity.TryGetDataBlob<ResearcherDB>(out var researcherDB))
            return;

        if(string.IsNullOrEmpty(_techId))
            return;

        researcherDB.TechQueue.Enqueue(_techId);

        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.TechnologyQueued,
                    atDateTime,
                    "Technology added to queue",
                    _labEntity.FactionOwnerID,
                    _labEntity.Manager.ManagerID,
                    _labEntity.Id));

        // A lab with or without a project draws differently: refresh its colony's demand now.
        Pulsar4X.Energy.ColonyPowerProcessor.RefreshLab(_labEntity);
    }

    internal override bool IsFinished()
    {
        return _isFinished;
    }

    internal override bool IsValidCommand(Game game)
    {
        return game.Factions.TryGetValue(_labEntity.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info)
            && QueueRefusal(info.Data, _techId) == null;
    }
}