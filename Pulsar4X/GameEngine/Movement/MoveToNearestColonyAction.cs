using System.Collections.Generic;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;

namespace Pulsar4X.Movement
{
    public class MoveToNearestColonyAction : MoveToNearestAction
    {
        public override string Name => "Move to Nearest Colony";
        public override string Details => "Moves the fleet to the nearest colony.";
        private static bool ColonyFilter(Entity entity)
        {
            return entity.HasDataBlob<ColonyInfoDB>();
        }

        private static Entity ColonySelector(Entity entity)
        {
            if (!entity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            return positionDB.Parent ?? entity;
        }

        public static MoveToNearestColonyAction CreateCommand(int factionId, Entity commandingEntity)
        {
            var command = MoveToNearestAction.CreateCommand<MoveToNearestColonyAction>(factionId, commandingEntity);
            command.Filter = ColonyFilter;
            command.TargetSelector = ColonySelector;
            return command;
        }
    }
}