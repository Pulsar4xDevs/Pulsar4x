using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Storage;

namespace Pulsar4X.Colonies
{
    /// <summary>Marks a farm facility's kind (<see cref="FarmKinds"/>).</summary>
    public class FarmKindAtb : IComponentDesignAttribute
    {
        public string Kind { get; set; } = "";

        public FarmKindAtb() { }

        public FarmKindAtb(string kind) => Kind = kind ?? "";

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

        public string AtbName() => "Farm kind";

        public string AtbDescription() => Kind switch
        {
            FarmKinds.Field => $"Grows Field Crops: {FarmKinds.Suited:0.#}x on a habitable world, {FarmKinds.Unsuited:0.#}x elsewhere.",
            FarmKinds.Fish => $"Grows Fish: {FarmKinds.Suited:0.#}x with open water, {FarmKinds.Unsuited:0.#}x elsewhere.",
            FarmKinds.Hydroponic => "Grows Hydroponic Greens on any world.",
            _ => "Grows Lab Protein on any world.",
        };
    }

    /// <summary>
    /// The four specialised farms (docs/plans/tiered-civilian-goods.md), each growing its own food. The plain Farm and the
    /// Hydroponics Hall keep growing Food as before.
    /// </summary>
    public static class FarmKinds
    {
        public const string Field = "field", Hydroponic = "hydroponic", Fish = "fish", Lab = "lab";
        public const string CropsId = "field-crops", GreensId = "hydroponic-greens", FishId = "fish", ProteinId = "lab-protein";
        /// <summary>Facilities whose stock design the player gets on researching them.</summary>
        public static readonly HashSet<string> GrantedTemplates = new(StringComparer.Ordinal) { "field-farm", "fish-farm", "hydroponic-farm", "lab-farm", "food-works" };
        public const double Suited = 1.5, Unsuited = 0.5;

        /// <summary>True for a food that only its farm grows.</summary>
        public static bool IsGrown(IConstructableDesign? design)
            => design is ProcessedMaterial { CivilianTier: { Tier: <= 1, Need: ColonyNeeds.FoodId } };

        public static string Of(IndustryAbilityDB.ProductionLine line)
            => line.FarmKind ?? "";

        /// <summary>How well the colony's world suits a kind of farm.</summary>
        public static double Yield(Entity colony, string kind) => kind switch
        {
            Field => ColonyNeeds.Habitable(colony) ? Suited : Unsuited,
            Fish => ColonyNeeds.HasLocalWater(colony) ? Suited : Unsuited,
            _ => 1,
        };

        /// <summary>The food a kind of farm grows on this colony.</summary>
        public static string Output(Entity colony, string kind)
        {
            string food = ColonyNeeds.Good(colony, ColonyNeeds.FoodId);
            string id = kind switch
            {
                Field => CropsId,
                Hydroponic => GreensId,
                Fish => FishId,
                Lab => ProteinId,
                _ => food,
            };
            return Known(colony, id) != null ? id : food;
        }

        static ICargoable? Known(Entity colony, string id)
            => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
               && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info.Data.CargoGoods.GetAny(id) : null;

        /// <summary>The blend tag of food a kind of farm grows here: its kind and its origin.</summary>
        public static string Tag(Entity colony, string kind)
        {
            string name = kind switch { Field => "Field Crops", Hydroponic => "Hydroponic Greens", Fish => "Fish", Lab => "Lab Protein", _ => "" };
            if (name == "")
                return Blends.FoodOrigin(colony);
            return colony.GetName(colony.FactionOwnerID) + " " + name;
        }

        /// <summary>A farm line's points a day, with its sector and its world's yield.</summary>
        public static double LinePoints(Entity colony, IndustryAbilityDB.ProductionLine line, int rate, IConstructableDesign? food)
            => (food == null ? rate : rate * Sectors.PointFactor(line, food)) * Yield(colony, Of(line));

        /// <summary>Puts grown food into the store, shared over the colony's farms by their points. Returns kg added.</summary>
        internal static long Grow(Entity colony, IndustryAbilityDB industry, CargoStorageDB storage, ICargoable food, long kg)
        {
            string agriculture = ColonyNeeds.Agriculture(colony);
            var shares = new Dictionary<string, double>(StringComparer.Ordinal);
            double total = 0;
            foreach (var line in industry.ProductionLines.Values)
            {
                if (line.IndustryTypeRates == null || !line.IndustryTypeRates.TryGetValue(agriculture, out var rate))
                    continue;
                double points = LinePoints(colony, line, rate, food as IConstructableDesign);
                string kind = Of(line);
                shares[kind] = shares.GetValueOrDefault(kind) + points;
                total += points;
            }
            long left = kg, added = 0;
            var kinds = shares.OrderBy(kv => Output(colony, kv.Key) == food.UniqueID ? 1 : 0).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            for (int i = 0; i < kinds.Count && left > 0; i++)
            {
                var (kind, points) = kinds[i];
                long part = i == kinds.Count - 1 || total <= 0 ? left : Math.Min(left, (long)Math.Floor(kg * points / total));
                if (part <= 0)
                    continue;
                left -= part;
                var good = Known(colony, Output(colony, kind)) ?? food;
                string tag = good.UniqueID == food.UniqueID ? Blends.FoodOrigin(colony) : Tag(colony, kind);
                added += Blends.Add(storage, good, part, new Dictionary<string, double> { [tag] = 1 });
            }
            return added;
        }
    }
}
