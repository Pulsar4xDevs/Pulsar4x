using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Events;
using Pulsar4X.People;

namespace Pulsar4X.Technology;

public class UnassignScientistOrder : EntityAction
{
    public override ActionLaneTypes ActionLanes => ActionLaneTypes.InstantOrder;

    public override bool IsBlocking => false;

    public override string Name => "Unassign Scientist from Lab";

    public override string Details => "Instantly unassigns a scientist from a lab";

    internal override Entity EntityCommanding => _labEntity;
    protected override void BindCommanding(Entity entity) => _labEntity = entity;

    private Entity _labEntity;
    private int _scientistId;

    private readonly bool _silent;

    private UnassignScientistOrder(Entity labEntity, int scientistId, bool silent)
    {
        _labEntity = labEntity;
        _scientistId = scientistId;
        _silent = silent;
        UseActionLanes = false;
    }

    public static UnassignScientistOrder Create(Entity labEntity, int scientistId, bool silent = false)
    {
        return new UnassignScientistOrder(labEntity, scientistId, silent);
    }

    public override EntityAction Clone()
    {
        throw new NotImplementedException();
    }

    internal override void Execute(DateTime atDateTime)
    {
        _isFinished = true;
        if(!_labEntity.TryGetDataBlob<ResearcherDB>(out var researcherDB))
            return;

        if(!_labEntity.Manager.TryGetGlobalEntityById(_scientistId, out var scientist))
            return;

        if(!scientist.TryGetDataBlob<CommanderDB>(out var commanderDB))
            return;

        // Clear the assignments
        commanderDB.AssignedTo = -1;
        researcherDB.ScientistId = -1;
        if (!_silent)
        {
            var book = ShipLogBook.LabBook(_labEntity);
            if (book != null)
                ShipLogBook.NoteLeftPost(book, scientist, atDateTime, "the lab");
        }

        // From the lab perspective
        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.TechnologyLabScientistUnassigned,
                    atDateTime,
                    "Lab was unassigned a scientist",
                    _labEntity.FactionOwnerID,
                    _labEntity.Manager.ManagerID,
                    _labEntity.Id));

        // From the scientist perspective
        _labEntity.Manager.Game.Events.Publish(
            Event.Create(
                    EventType.ScientistUnassignedFromLab,
                    atDateTime,
                    "Scientist was unassigned from lab",
                    _labEntity.FactionOwnerID,
                    _labEntity.Manager.ManagerID,
                    _scientistId));
    }

    internal override bool IsFinished()
    {
        return _isFinished;
    }

    internal override bool IsValidCommand(Game game)
    {
        return true;
    }
}