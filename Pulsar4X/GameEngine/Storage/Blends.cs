using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Storage
{
    /// <summary>
    /// Blended goods in a store (industry-water plan §6, §6A). One fungible cargo (scrap, food, luxury goods) and, per store,
    /// one share map (<see cref="CargoStorageDB.BlendMaps"/>). Cargo lists, freighters, stock rules and recipes see the plain
    /// good; only these helpers read or change the map:
    /// <list type="bullet">
    /// <item>add with a mix: mass-weighted blend with what is there (<see cref="BlendMath.Mix"/>, capped at 8 entries);</item>
    /// <item>remove: a proportional slice, so the pile keeps its shares (nothing to do);</item>
    /// <item>move: the moved mass carries the source's shares into the destination's blend.</item>
    /// </list>
    /// A plain add (code that does not know the source) keeps the pile's shares; into an empty pile it takes the material's
    /// default blend.
    /// </summary>
    public static class Blends
    {
        /// <summary>True for a blended good (its material has a Blend spec).</summary>
        public static bool IsBlended(ICargoable? cargo) => cargo is ProcessedMaterial { Blend: not null };

        /// <summary>True for Food and its tiers, whose blends keep their kinds (<see cref="FoodBlend"/>).</summary>
        public static bool IsFood(ICargoable? cargo) => cargo is ProcessedMaterial { Blend: not null } m && (m.UniqueID == BlendMath.FoodId || CivilianTiers.IsFood(m));

        /// <summary>The material's default blend (normalised), or empty.</summary>
        public static Dictionary<string, double> Default(ICargoable cargo)
            => cargo is ProcessedMaterial { Blend.Default: { } d } ? BlendMath.Normalise(d) : new Dictionary<string, double>();

        /// <summary>The store's blend for the good: its map, else the default; empty for a plain good.</summary>
        public static IReadOnlyDictionary<string, double> Of(CargoStorageDB storage, ICargoable cargo)
        {
            if (!IsBlended(cargo))
                return new Dictionary<string, double>();
            if (storage.BlendMaps.TryGetValue(cargo.UniqueID, out var mix) && mix.Count > 0)
                return mix;
            return Default(cargo);
        }

        /// <summary>
        /// Adds units of a good with a known blend. The store's map becomes the mass-weighted mix of what it held and what
        /// came in. Returns units added (what fits).
        /// </summary>
        public static long Add(CargoStorageDB storage, ICargoable cargo, long units, IReadOnlyDictionary<string, double>? mix)
        {
            long before = storage.GetUnitsStored(cargo, false);
            long added = storage.AddCargoByUnit(cargo, units);
            Received(storage, cargo, before, added, mix);
            return added;
        }

        /// <summary>
        /// Blends <paramref name="added"/> units of <paramref name="mix"/> into a store that held <paramref name="before"/>
        /// units before them. For code that has already put the units in. Null mix: the pile keeps its shares.
        /// </summary>
        public static void Received(CargoStorageDB storage, ICargoable cargo, long before, long added, IReadOnlyDictionary<string, double>? mix)
        {
            if (!IsBlended(cargo) || added <= 0 || mix == null || mix.Count == 0)
                return;
            var current = before > 0 ? Of(storage, cargo) : null;
            double held = before * (double)cargo.MassPerUnit, came = added * (double)cargo.MassPerUnit;
            storage.BlendMaps[cargo.UniqueID] = IsFood(cargo) ? FoodBlend.Mix(current, held, mix, came) : BlendMath.Mix(current, held, mix, came);
        }

        /// <summary>Sets a store's blend outright (normalised and capped); for scenario seeding and tests.</summary>
        public static void Set(CargoStorageDB storage, ICargoable cargo, IReadOnlyDictionary<string, double> mix)
        {
            if (IsBlended(cargo))
                storage.BlendMaps[cargo.UniqueID] = IsFood(cargo) ? FoodBlend.Cap(mix) : BlendMath.Cap(mix);
        }

        /// <summary>
        /// Moves units of a good from one store to another as a proportional slice: the destination blends in the source's
        /// shares; the source keeps its own. What does not fit stays at the source. Returns units moved.
        /// </summary>
        public static long Move(CargoStorageDB from, CargoStorageDB to, ICargoable cargo, long units)
        {
            var mix = IsBlended(cargo) ? new Dictionary<string, double>(Of(from, cargo)) : null;
            long taken = from.RemoveCargoByUnit(cargo, units);
            if (taken <= 0)
                return 0;
            long added = Add(to, cargo, taken, mix);
            if (added < taken)
                Add(from, cargo, taken - added, mix);
            return added;
        }
    
        /// <summary>A colony smaller than this grows plain <see cref="StapleRations"/> (industry-water slice 3).</summary>
        public const long RationsBelowPeople = 5_000;

        /// <summary>The food staple: what a small colony's farms grow, and the default blend.</summary>
        public const string StapleRations = "Staple Rations";

        /// <summary>
        /// The origin tag of food a colony's farms grow: "Staple Rations" under <see cref="RationsBelowPeople"/> people, else
        /// "&lt;colony&gt; Harvest" where people live in the open (Earth) or "&lt;colony&gt; Hydroponics" elsewhere.
        /// </summary>
        public static string FoodOrigin(Entity colony)
        {
            if (ColonyNeeds.People(colony) < RationsBelowPeople)
                return StapleRations;
            return colony.GetName(colony.FactionOwnerID) + (ColonyNeeds.Habitable(colony) ? " Harvest" : " Hydroponics");
        }

        /// <summary>
        /// The origin tag of luxury goods a colony makes: "&lt;body&gt; Crafts", or "&lt;body&gt; Spice Delicacies" on a body with a
        /// spice deposit (worth <see cref="BlendMath.SpiceOriginBonus"/> more away from home).
        /// </summary>
        public static string LuxuryOrigin(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null)
                return "Common Luxuries";
            var body = info.PlanetEntity;
            string name = body.GetName(colony.FactionOwnerID);
            bool spice = body.TryGetDataBlob<MineralsDB>(out var minerals) && minerals.Minerals != null
                && colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                && faction.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var fi)
                && fi.Data.CargoGoods.GetAny(Spice.MineralId) is { } spiceGood && minerals.Minerals.ContainsKey(spiceGood.ID);
            return name + (spice ? " " + BlendMath.SpiceTag + " Delicacies" : " Crafts");
        }
    }
}
