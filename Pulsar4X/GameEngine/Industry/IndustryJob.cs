using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Industry
{
    public class IndustryJob : JobBase
    {
        [JsonProperty]
        internal string TypeID;
        public IndustryJobStatus Status { get; internal set; } = IndustryJobStatus.Queued;

        /// <summary>
        /// Build energy per industry point of the item, kWh: the design's EnergyCost over its
        /// IndustryPointCosts, copied at queue time. 0 (a job from an old save) builds free.
        /// </summary>
        [JsonProperty]
        public double EnergyPerPoint { get; internal set; }

        /// <summary>
        /// Fuel burnt per industry point, kWh: a recipe's FuelEnergyCost over its IndustryPointCosts, copied at queue
        /// time. 0 for everything else.
        /// </summary>
        [JsonProperty]
        public double FuelPerPoint { get; internal set; }

        static double FuelPerPointOf(IConstructableDesign design)
            => design is ProcessedMaterial material && material.IndustryPointCosts > 0 && double.IsFinite(material.FuelEnergyCost)
                ? Math.Max(0, material.FuelEnergyCost) / material.IndustryPointCosts
                : 0;

        /// <summary>Build energy spent on this job so far, kWh, across every item built.</summary>
        [JsonProperty]
        public double EnergyUsed { get; internal set; }

        /// <summary>Build energy of the whole order, kWh (items ordered x energy per item).</summary>
        public double EnergyOrdered => EnergyPerPoint * ProductionPointsCost * NumberOrdered;

        /// <summary>The recipe's zero-G tag (<see cref="Sectors.ZeroGOf"/>), copied at queue time: which lines take the job.</summary>
        [JsonProperty]
        public string? ZeroG { get; internal set; }

        internal static double PerPoint(IConstructableDesign design)
            => design.IndustryPointCosts > 0 && double.IsFinite(design.EnergyCost)
                ? Math.Max(0, design.EnergyCost) / design.IndustryPointCosts
                : 0;

        [JsonConstructor]
        private IndustryJob()
        {
        }

        public IndustryJob(FactionInfoDB factionInfo, string itemID)
        {
            ItemGuid = itemID;
            var design = factionInfo.IndustryDesigns[itemID];
            TypeID = design.IndustryTypeID;
            ZeroG = Sectors.ZeroGOf(design);
            Name = design.Name;
            if(design.ResourceCosts != null)
            {
                ResourcesRequiredRemaining = new Dictionary<string, long>(design.ResourceCosts);
            }
            else
            {
                ResourcesRequiredRemaining = new ();
            }
            ResourcesCosts = design.ResourceCosts;
            ProductionPointsLeft = design.IndustryPointCosts;
            ProductionPointsCost = design.IndustryPointCosts;
            EnergyPerPoint = PerPoint(design);
            FuelPerPoint = FuelPerPointOf(design);
            NumberOrdered = 1;
        }

        internal IndustryJob(IConstructableDesign design)
        {
            ItemGuid = design.UniqueID;
            TypeID = design.IndustryTypeID;
            ZeroG = Sectors.ZeroGOf(design);
            Name = design.Name;
            ResourcesRequiredRemaining = new Dictionary<string, long>(design.ResourceCosts);
            ResourcesCosts = design.ResourceCosts;
            ProductionPointsLeft = design.IndustryPointCosts;
            ProductionPointsCost = design.IndustryPointCosts;
            EnergyPerPoint = PerPoint(design);
            FuelPerPoint = FuelPerPointOf(design);
            NumberOrdered = 1;
        }

        /// <summary>
        /// Saves from before the "when stock drops below" stock order was removed (the warehouse sliders do that job now)
        /// may hold its level and an idle status (4). The level is not read; an idle job goes back to the queue and runs
        /// on as a plain repeat job.
        /// </summary>
        [OnDeserialized]
        void DropOldStockOrder(StreamingContext context)
        {
            if (!Enum.IsDefined(Status))
                Status = IndustryJobStatus.Queued;
        }

        public Entity? InstallOn { get; set; } = null;

        /// <summary>
        /// The warehouse rule (cargo id) this job was queued for by <see cref="Pulsar4X.Logistics.StockRules.QueueTowardMin"/>.
        /// Clearing that rule cancels the job while it has not started. Null for every other job, and once the player edits it.
        /// </summary>
        [JsonProperty]
        public string? StockRuleCargoId { get; internal set; }

        /// <summary>Set on a shipyard refit job: the ship and the parts it moves. Null on every other job.</summary>
        public ShipRefitJob? Refit { get; set; }

        /// <summary>
        /// A scrap recipe's input blend for the batch in hand: the blend of the scrap (or residue) as the job took it, mass-weighted
        /// across the takes (industry progression plan §4.2). Null until the job takes any; cleared when the batch finishes.
        /// </summary>
        [JsonProperty]
        public Dictionary<string, double>? InputBlend { get; internal set; }

        /// <summary>Kilograms of blended input behind <see cref="InputBlend"/>.</summary>
        [JsonProperty]
        public long InputBlendKg { get; internal set; }

        /// <summary>Set on a recycle job: what it takes apart and what each item returns. Null on every other job.</summary>
        public RecycleJob? Recycle { get; set; }

        /// <summary>Why a refit job waits (ship out of range, part missing, no room), else empty. Set each daily pass.</summary>
        public string WaitReason { get; internal set; } = "";

        /// <summary>A refit as a normal industry job: one item, the yard's ship-refit points, no resources.</summary>
        internal static IndustryJob ForRefit(ShipRefitJob refit, string name)
        {
            var job = new IndustryJob(new ShipRefitDesign(name, refit.PointCost)) { Refit = refit };
            job.NumberOrdered = 1;
            return job;
        }

        /// <summary>A recycle as a normal industry job: the line's points of the item's type, no resources in.</summary>
        internal static IndustryJob ForRecycle(RecycleJob recycle, RecycleDesign design)
            => new IndustryJob(design) { Recycle = recycle };

        public override void InitialiseJob(ushort numberOrderd, bool auto)
        {
            NumberOrdered = numberOrderd;
            NumberCompleted = 0;
            Auto = auto;
        }

        /// <summary>
        /// A fresh job for the same item, used when Factory split divides an order across lines.
        /// The copy has its own job id and a new batch size; it has not started.
        /// </summary>
        internal IndustryJob CopyForSplit(ushort batches)
        {
            var copy = new IndustryJob
            {
                TypeID = TypeID,
                ZeroG = ZeroG,
                Status = IndustryJobStatus.Queued,
                EnergyPerPoint = EnergyPerPoint,
                FuelPerPoint = FuelPerPoint,
                EnergyUsed = 0,
                StockRuleCargoId = StockRuleCargoId,
            };
            copy.ItemGuid = ItemGuid;
            copy.Name = Name;
            copy.ResourcesRequiredRemaining = new Dictionary<string, long>(ResourcesRequiredRemaining);
            copy.ResourcesCosts = ResourcesCosts;
            copy.ProductionPointsLeft = ProductionPointsCost;
            copy.ProductionPointsCost = ProductionPointsCost;
            copy.NumberOrdered = batches;
            copy.NumberCompleted = 0;
            copy.Auto = Auto;
            return copy;
        }
    }
}
