using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// A colony's trained ship crew waiting for a berth, by species id (crew plan phase 2). The academy's
    /// crew course fills it; a launch draws from it, largest species first; scrapping a ship, a crew-down
    /// order and a refit that drops berths return crew to it. People in the pool are not in the colony's
    /// population.
    /// </summary>
    public class ColonyCrewPoolDB : BaseDataBlob
    {
        public Dictionary<int, long> Trained { get; internal set; } = new();

        /// <summary>Phase 8: crew offered on this colony's crew market (the crew above <see cref="Reserve"/>).</summary>
        [JsonProperty] public bool Listed { get; internal set; }
        /// <summary>Phase 8: crew the seller keeps back from the market.</summary>
        [JsonProperty] public long Reserve { get; internal set; }
        /// <summary>Phase 8: the seller's asking fee per crew; null means the default fee. Never below the default.</summary>
        [JsonProperty] public decimal? Ask { get; internal set; }
        /// <summary>Phase 8: an NPC bloc has set its listing up (so a player's later change is not overwritten).</summary>
        [JsonProperty] public bool NpcSetUp { get; internal set; }
        /// <summary>Phase 8: last academy refill of an NPC colony's pool.</summary>
        [JsonProperty] public DateTime? LastRefill { get; internal set; }

        public ColonyCrewPoolDB() { }

        public ColonyCrewPoolDB(ColonyCrewPoolDB db)
        {
            Trained = new Dictionary<int, long>(db.Trained);
            Listed = db.Listed; Reserve = db.Reserve; Ask = db.Ask; NpcSetUp = db.NpcSetUp; LastRefill = db.LastRefill;
        }

        public override object Clone() => new ColonyCrewPoolDB(this);

        public long Total => Trained.Values.Sum();

        public void Add(int speciesId, long count)
        {
            if (count <= 0)
                return;
            Trained.TryGetValue(speciesId, out long have);
            Trained[speciesId] = have + count;
        }

        /// <summary>
        /// Takes up to <paramref name="count"/> crew, largest species pool first (ties by lower species id),
        /// and returns how many were taken. Crew aboard is not tracked by species yet.
        /// TODO(crew): track crew aboard by species so scrapping returns the same species.
        /// </summary>
        public long Take(long count, out int firstSpeciesId)
        {
            firstSpeciesId = -1;
            long taken = 0;
            while (taken < count)
            {
                var best = Trained.Where(p => p.Value > 0).OrderByDescending(p => p.Value).ThenBy(p => p.Key).FirstOrDefault();
                if (best.Value <= 0)
                    break;
                long take = Math.Min(best.Value, count - taken);
                if (best.Value - take <= 0)
                    Trained.Remove(best.Key);
                else
                    Trained[best.Key] = best.Value - take;
                if (firstSpeciesId < 0)
                    firstSpeciesId = best.Key;
                taken += take;
            }
            return taken;
        }

        /// <summary>
        /// Discharges up to <paramref name="count"/> idle crew back into the colony's civilian population, taking
        /// them in the same order as <see cref="Take"/> (largest species first, ties by lower species id) and
        /// returning each species' count to its own bucket in <see cref="ColonyInfoDB.Population"/>.
        /// A count above the pool discharges the whole pool. Returns how many were discharged.
        /// </summary>
        public long Discharge(ColonyInfoDB info, long count)
        {
            long discharged = 0;
            while (discharged < count)
            {
                var best = Trained.Where(p => p.Value > 0).OrderByDescending(p => p.Value).ThenBy(p => p.Key).FirstOrDefault();
                if (best.Value <= 0)
                    break;
                long take = Math.Min(best.Value, count - discharged);
                if (best.Value - take <= 0)
                    Trained.Remove(best.Key);
                else
                    Trained[best.Key] = best.Value - take;
                info.Population.TryGetValue(best.Key, out long have);
                info.Population[best.Key] = have + take;
                discharged += take;
            }
            return discharged;
        }

        public static ColonyCrewPoolDB Of(Pulsar4X.Engine.Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyCrewPoolDB>(out var pool))
            {
                pool = new ColonyCrewPoolDB();
                colony.SetDataBlob(pool);
            }
            return pool;
        }
    }
}
