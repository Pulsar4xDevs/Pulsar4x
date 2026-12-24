using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// One species of people, as freight. The cargo id is the species id, so a hold of
    /// passengers keeps track of which species they are. Colonists are not trade goods:
    /// they are added to a colony's <see cref="ColonyInfoDB.Population"/> and nothing else,
    /// so they never feed industry and never sit in a warehouse.
    /// </summary>
    public class SpeciesCargo : ICargoable
    {
        public const string CargoType = CoreIds.PassengerStorage;

        /// <summary>Average mass of one person, kg.</summary>
        public const long MassPerPerson = 100;

        /// <summary>Volume of one person, m^3.</summary>
        public const double VolumePerPerson = 0.065;

        /// <summary>
        /// Credits paid to the transporting faction per person delivered. Paid on landing only;
        /// created as income for the carrier, not charged to the exporting or importing faction.
        /// </summary>
        public const decimal FareCreditsPerPerson = 10;

        public int ID { get; private set; } = Game.GetEntityID();

        public string UniqueID => SpeciesId.ToString();

        public string CargoTypeID => CargoType;

        public string Name { get; private set; } = "";

        /// <summary>The species entity this cargo belongs to.</summary>
        [JsonProperty]
        public int SpeciesId { get; private set; }

        public long MassPerUnit => MassPerPerson;

        public double VolumePerUnit => VolumePerPerson;

        [JsonConstructor]
        public SpeciesCargo()
        {
        }

        public SpeciesCargo(Entity species)
        {
            SpeciesId = species.Id;
            if (species.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var name))
                Name = name.DefaultName;
        }

        public static bool IsColonist(ICargoable cargo)
        {
            return cargo is SpeciesCargo;
        }

        /// <summary>
        /// Every species a faction knows, as passenger cargo, so a ship's hold, a market listing and
        /// an order can resolve a person by id. They go into the ordinary cargo definitions, not into
        /// a production recipe: a species is not a material, so no industry line can consume one.
        /// Idempotent; an id already there is left alone.
        /// </summary>
        /// <summary>Register every species this faction already has. Idempotent.</summary>
        public static void RegisterOwned(Entity faction)
        {
            if (faction != null && faction.TryGetDataBlob<FactionInfoDB>(out var info))
                Register(info.Data, info.Species);
        }

        /// <summary>
        /// Make <paramref name="cargoId"/> resolvable for a faction when it names a species entity.
        /// A carrier faction hauling another faction's migrants never owned that species, so its cargo
        /// library would otherwise not know the id and every pickup, delivery or route check would fail.
        /// Returns true when the faction's library now holds the id. Ids that are not a species are left
        /// alone and return false. Idempotent.
        /// </summary>
        public static bool EnsureKnown(Game? game, int factionId, string cargoId)
        {
            if (game == null || string.IsNullOrEmpty(cargoId))
                return false;
            if (!game.Factions.TryGetValue(factionId, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
                || info.Data == null)
                return false;
            if (info.Data.CargoGoods.Contains(cargoId))
                return true;
            if (!int.TryParse(cargoId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int speciesId))
                return false;
            var manager = game.GlobalManager;
            if (manager == null || !manager.TryGetGlobalEntityById(speciesId, out var species))
                return false;
            if (species == null || !species.IsValid || !species.HasDataBlob<SpeciesDB>())
                return false;
            Register(info.Data, new[] { species });
            return info.Data.CargoGoods.Contains(cargoId);
        }

        /// <summary>
        /// The instance a hold already keeps these people under, else <paramref name="good"/> itself.
        /// Every faction registers its own <see cref="SpeciesCargo"/> with its own cargo id, and a hold keys
        /// by that id. A carrier boarding another faction's migrants stores them under the origin faction's
        /// instance, so a later look-up with the carrier's own instance must find them by species.
        /// Anything that is not passenger cargo is returned unchanged.
        /// </summary>
        public static ICargoable AsStoredIn(CargoStorageDB? store, ICargoable good)
        {
            if (good is not SpeciesCargo people || store == null)
                return good;
            if (!store.TypeStores.TryGetValue(people.CargoTypeID, out var type))
                return good;
            if (type.CurrentStoreInUnits.TryGetValue(people.ID, out var own) && own > 0)
                return good;
            foreach (var (id, stored) in type.Cargoables)
            {
                if (stored is SpeciesCargo other
                    && other.SpeciesId == people.SpeciesId
                    && type.CurrentStoreInUnits.TryGetValue(id, out var units)
                    && units > 0)
                    return other;
            }
            return good;
        }

        public static void Register(FactionDataStore data, IEnumerable<Entity> species)
        {
            if (data == null || species == null)
                return;
            foreach (var entity in species)
            {
                if (entity == null || !entity.IsValid || !entity.HasDataBlob<SpeciesDB>())
                    continue;
                // Checked by id first: making a SpeciesCargo takes a cargoable id, and a load or a daily pass must not take one for nothing.
                string id = entity.Id.ToString();
                // A faction's colonies and passenger ships register from their own systems' threads.
                lock (data)
                {
                    if (!data.LockedCargoGoods.Contains(id) && !data.CargoGoods.Contains(id))
                        data.CargoGoods.Add(new SpeciesCargo(entity));
                }
            }
        }
    }
}
