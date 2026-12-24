using System.Collections.Generic;
using Pulsar4X.Engine;
using Pulsar4X.Colonies;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.Storage;
using Pulsar4X.Factions;

namespace Pulsar4X.Client
{
    public static class EntityExtensions
    {
        public static bool CanShowMiningTab(this Entity entity)
        {
            if(!entity.HasDataBlob<ColonyInfoDB>()) return false;
            if(!entity.HasDataBlob<MiningDB>()) return false;
            if (!entity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            if(!colonyInfoDB.PlanetEntity.HasDataBlob<MineralsDB>()) return false;
            if(!entity.HasDataBlob<CargoStorageDB>()) return false;

            return true;
        }

        public static string GetFactionName(this Entity entity)
        {
            if(entity.FactionOwnerID == Game.NeutralFactionId)
            {
                return "Neutral";
            }
            else if(entity.FactionOwnerID != -1 && entity.Manager != null)
            {
                var ownerFaction = entity.Manager.Game.Factions[entity.FactionOwnerID];
                if (!ownerFaction.TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
                return nameDB.OwnersName;
            }
            else
            {
                return entity.FactionOwnerID.ToString();
            }
        }

        public static string GetFactionAbbreviation(this Entity entity)
        {
            if(entity.FactionOwnerID == Game.NeutralFactionId)
            {
                return "~N~";
            }
            else if(entity.FactionOwnerID != -1 && entity.Manager != null)
            {
                var ownerFaction = entity.Manager.Game.Factions[entity.FactionOwnerID];
                if (!ownerFaction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
                return factionInfoDB.Abbreviation;
            }
            else
            {
                return entity.FactionOwnerID.ToString();
            }
        }
    }
}