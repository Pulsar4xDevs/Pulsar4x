using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Industry;
using Pulsar4X.DataStructures;
using System.Diagnostics;
using System.Runtime.Serialization;
using Pulsar4X.Storage;

namespace Pulsar4X.Components
{
    [DebuggerDisplay("{DebuggerDisplay}")]
    public class ComponentDesign : ICargoable, IConstructableDesign
    {
        public ConstructableGuiHints GuiHints { get; set; }
        public int ID { get; private set; } = Game.GetEntityID();
        public string UniqueID { get; internal set; }
        public string Name { get; internal set; } //player defined name. ie "5t 2kn Thruster".
        public string ComponentType { get; internal set; } = "";

        public string TemplateName; //ie the name in staticData. ie "Newtonion Thruster".
        public string TemplateID; //ie the UniqueID in staticData. ie "newtonion-thruster".
        public List<(string propName, Type valueType, object propValue)> TemplatePropertyValues = new ();

        /// <summary>
        /// Numeric GuiTextDisplay property values at design time, for upgrade comparisons.
        /// Missing from older saved JSON, which deserializes as an empty dictionary.
        /// </summary>
        [JsonProperty]
        public Dictionary<string, double> DisplayProperties { get; internal set; } = new();
        
        public bool IsValid {get; set; } = true;

        /// <summary>Set by the owning faction: not started as new production. Existing parts and queued jobs keep working.</summary>
        [JsonProperty]
        public bool IsObsolete { get; set; }

        /// <summary>
        /// Deleted by the owning faction, and obsolete with it: no list offers it any more. It stays among the faction's designs, because
        /// installed parts, stock, jobs and ship designs name it, until nothing does (<see cref="Industry.ObsoleteDesigns.RemoveUnused"/>).
        /// </summary>
        [JsonProperty]
        public bool IsDeleted { get; set; }

        /// <summary>
        /// 0 while the design is a prototype: designed, its design research not done, so it sits in the faction's
        /// LockedCargoGoods. 1 once that research completes (<see cref="Factions.FactionDataStore.Unlock"/>) or when
        /// it is created already researched. The same rule as <see cref="Ships.ShipDesign.DesignVersion"/>: 0 is a
        /// prototype. See docs/plans/ship-design-copy-on-save.md.
        /// </summary>
        [JsonProperty]
        public int DesignVersion { get; set; } = 0;

        /// <summary>
        /// Set on load when the save has no DesignVersion for this design (a save from before it). The design then
        /// loads at 1, and <see cref="ComponentDesignVersions.AfterLoad"/> puts the ones still locked back to 0.
        /// </summary>
        [JsonIgnore]
        internal bool DesignVersionMissingInSave;

        [OnDeserializing]
        void BeforeLoad(StreamingContext context) => DesignVersion = -1;

        [OnDeserialized]
        void AfterDeserialize(StreamingContext context)
        {
            if (DesignVersion == -1)
            {
                DesignVersion = 1;
                DesignVersionMissingInSave = true;
            }
        }

        public string CargoTypeID { get; internal set; }
        public long MassPerUnit { get; internal set; }

        public double VolumePerUnit { get; internal set; }

        public double Density { get; internal set; }

        public long ResearchCostValue;
        public string TechID;
        
        public string Description;
        //public int Volume_m3 = 1;
        public float DestructionPercent;
        public int CrewReq;
        public long IndustryPointCosts { get; set; }

        /// <summary>
        /// Build energy of one unit, kWh: a grid load while the job runs (energy economy phase 3).
        /// From the template's optional EnergyCost formula, else IP x the type's EnergyPerPoint.
        /// </summary>
        [JsonProperty]
        public double EnergyCost { get; internal set; }

        public string IndustryTypeID { get; set; }
        public ushort OutputAmount
        {
            get { return 1; }
        }


        public int CreditCost;

        //public int ResearchCostValue;
        public Dictionary<string, long> ResourceCosts { get; internal set; } = new Dictionary<string, long>();

        public ComponentMountType ComponentMountType;
        //public List<ComponentDesignAtbData> ComponentDesignAttributes;

        [JsonProperty]
        public Dictionary<Type, IComponentDesignAttribute> AttributesByType = new();
        public float AspectRatio = 1f;

        public void OnConstructionComplete(Entity industryEntity, CargoStorageDB storage, string productionLine, IndustryJob batchJob, IConstructableDesign designInfo)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            batchJob.NumberCompleted++;
            batchJob.ResourcesRequiredRemaining = new Dictionary<string, long>(designInfo.ResourceCosts);
            batchJob.ProductionPointsLeft = designInfo.IndustryPointCosts;

            var design = (ComponentDesign)designInfo;

            // A site-only design cannot sit in cargo. The factory already spent the
            // recipe and the build points, so the follow-up is the mount cost.
            if (batchJob.InstallOn != null
                && LocalConstructionJob.IsSiteOnly(design)
                && industryEntity.TryGetDataBlob<LocalConstructionDB>(out var siteConstruction)
                && siteConstruction.PointsPerDay > 0)
            {
                var assemble = new LocalConstructionJob(design);
                assemble.ResourcesRemaining.Clear();
                assemble.PointCost = LocalConstructionJob.MountCost(design.MassPerUnit);
                siteConstruction.BuildQueue.Enqueue(assemble);
            }
            else
            {
                var instance = new ComponentInstance(design);
                long stored = storage.AddCargoByUnit(instance, 1);

                // A checked box queues a mount of this crate. Colony construction pays it later.
                if (stored > 0
                    && batchJob.InstallOn != null
                    && LocalConstructionJob.IsCrate(design)
                    && industryEntity.TryGetDataBlob<LocalConstructionDB>(out var construction)
                    && construction.PointsPerDay > 0)
                {
                    construction.BuildQueue.Enqueue(new LocalConstructionJob(design, instance));
                }
            }

            if (batchJob.NumberCompleted == batchJob.NumberOrdered)
            {
                industryDB.ProductionLines[productionLine].Jobs.Remove(batchJob);
                if (batchJob.Auto)
                {
                    batchJob.NumberCompleted = 0;
                    industryDB.ProductionLines[productionLine].Jobs.Add(batchJob);
                }
            }
        }

        public bool HasAttribute<T>()
            where T : IComponentDesignAttribute
        {
            return AttributesByType.ContainsKey(typeof(T));
        }

        /// <summary>
        /// Will throw an exception if it doesn't have the type of attribute.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T GetAttribute<T>()
            where T : IComponentDesignAttribute
        {
            return (T)AttributesByType[typeof(T)];
        }

        public bool TryGetAttribute<T>(out T attribute)
            where T : IComponentDesignAttribute
        {
            if (HasAttribute<T>())
            {
                attribute = (T)AttributesByType[typeof(T)];
                return true;
            }
            attribute = default(T);
            return false;
        }

        [JsonIgnore]
        private string DebuggerDisplay => $"({UniqueID}) {Name}";
    }
}