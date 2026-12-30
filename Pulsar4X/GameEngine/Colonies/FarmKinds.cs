using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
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
            FarmKinds.Field => $"Grows Food as Crops: {FarmKinds.FieldBonus:0.##}x on a habitable world, 1x elsewhere.",
            FarmKinds.Fish => $"Grows Food as Fish: {FarmKinds.Suited:0.#}x with open water, {FarmKinds.Unsuited:0.#}x elsewhere.",
            FarmKinds.Hydroponic => "Grows Food as Greens on any world.",
            _ => "Grows Food as Lab Protein on any world.",
        };
    }

    /// <summary>
    /// The kinds of farm (docs/plans/tiered-civilian-goods.md). Every farm grows Food; its kind goes into the Food's blend.
    /// </summary>
    public static class FarmKinds
    {
        public const string Field = "field", Hydroponic = "hydroponic", Fish = "fish", Lab = "lab";
        /// <summary>Facilities whose stock design the player gets on researching them.</summary>
        public static readonly HashSet<string> GrantedTemplates = new(StringComparer.Ordinal) { "fish-farm", "lab-farm", "food-works" };
        public const double Suited = 1.5, Unsuited = 0.5;
        /// <summary>A field farm's yield on a habitable world; elsewhere it keeps its plain 1x.</summary>
        public const double FieldBonus = 1.25;

        /// <summary>A farm line's kind: the plain Farm and Prefab Farm are field farms, the Hydroponics Hall a hydroponic one.</summary>
        public static string Of(IndustryAbilityDB.ProductionLine line)
            => line.FarmKind ?? (line.Sector == Sectors.Bio ? Hydroponic : Field);

        /// <summary>How well the colony's world suits a kind of farm.</summary>
        public static double Yield(Entity colony, string kind) => kind switch
        {
            Field => ColonyNeeds.Habitable(colony) ? FieldBonus : 1,
            Fish => ColonyNeeds.HasLocalWater(colony) ? Suited : Unsuited,
            _ => 1,
        };

        /// <summary>The blend entry of food a kind of farm grows here: its kind and its origin.</summary>
        public static string Tag(Entity colony, string kind)
        {
            string food = kind switch { Hydroponic => FoodBlend.Greens, Fish => FoodBlend.Fish, Lab => FoodBlend.LabProtein, _ => FoodBlend.Crops };
            string? origin = ColonyNeeds.People(colony) < Blends.RationsBelowPeople ? null : colony.GetName(colony.FactionOwnerID);
            return FoodBlend.Tag(food, origin);
        }

        /// <summary>A farm line's points a day, with its sector and its world's yield.</summary>
        public static double LinePoints(Entity colony, IndustryAbilityDB.ProductionLine line, int rate, IConstructableDesign? food)
            => (food == null ? rate : rate * Sectors.PointFactor(line, food)) * Yield(colony, Of(line));

        /// <summary>Puts grown food into the store with the blend of the colony's farms, shared by their points. Returns kg added.</summary>
        internal static long Grow(Entity colony, IndustryAbilityDB industry, CargoStorageDB storage, ICargoable food, long kg)
        {
            string agriculture = ColonyNeeds.Agriculture(colony);
            var mix = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var line in industry.ProductionLines.Values)
            {
                if (line.IndustryTypeRates == null || !line.IndustryTypeRates.TryGetValue(agriculture, out var rate))
                    continue;
                double points = LinePoints(colony, line, rate, food as IConstructableDesign);
                if (points <= 0)
                    continue;
                string tag = Tag(colony, Of(line));
                mix[tag] = mix.GetValueOrDefault(tag) + points;
            }
            return Blends.Add(storage, food, kg, mix);
        }
    }
}
