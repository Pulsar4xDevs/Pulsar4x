using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Components;
using Pulsar4X.Interfaces;
using Newtonsoft.Json;

namespace Pulsar4X.Industry
{
    public class IndustryAtb : IComponentDesignAttribute
    {
        [JsonProperty]
        public Dictionary<string, int> IndustryPoints { get; private set; } = new ();

        [JsonProperty]
        private double MaxProductionVolume;
        /// <summary>The heaviest hull a shipyard's slip holds, kg; infinite on a line with no limit.</summary>
        internal double MaxVolume => MaxProductionVolume;
        [JsonProperty]
        private IndustryAbilityDB.ProductionLine _productionLine;

        /// <summary>
        /// The line is the installing colony's, saved with its IndustryAbilityDB. Not written here: in a design it
        /// dragged a live job list (and a refit's part instances) into the faction's designs, which made a
        /// reference cycle that broke loading. Still read from older saves, which hold the line's only copy.
        /// </summary>
        public bool ShouldSerialize_productionLine() => false;

        [JsonConstructor]
        private IndustryAtb(){}
        public IndustryAtb(Dictionary<string, double> industryRates)
        {
            MaxProductionVolume = double.PositiveInfinity;

            int i = 0;
            foreach (var kvp in industryRates)
            {
                IndustryPoints[kvp.Key] = (int)kvp.Value;
                i++;
            }
        }

        public IndustryAtb(Dictionary<string, double> industryRates, double maxProductionVolume)
        {
            MaxProductionVolume = maxProductionVolume;

            int i = 0;
            foreach (var kvp in industryRates)
            {
                IndustryPoints[kvp.Key] = (int)kvp.Value;
                i++;
            }
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            _productionLine = new() {
                MaxVolume = MaxProductionVolume,
                IndustryTypeRates = IndustryPoints,
                Name = componentInstance.Name,
                Sector = componentInstance.Design.TryGetAttribute<SectorAtb>(out var sector) ? sector.Sector : null,
                FarmKind = componentInstance.Design.TryGetAttribute<Pulsar4X.Colonies.FarmKindAtb>(out var farm) ? farm.Kind : null,
                Orbital = componentInstance.Design.HasAttribute<OrbitalAtb>() || Pulsar4X.Ships.Stations.IsStation(parentEntity),
            };

            if (!parentEntity.TryGetDataBlob<IndustryAbilityDB>(out var db))
            {
                db = new IndustryAbilityDB(componentInstance.UniqueID, _productionLine);
                parentEntity.SetDataBlob(db);
            }
            else
            {
                db.ProductionLines.Add(componentInstance.UniqueID, _productionLine);
            }
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.TryGetDataBlob<IndustryAbilityDB>(out var db)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            db.ProductionLines.Remove(componentInstance.UniqueID);
        }

        public string AtbName()
        {
            return "Industry";
        }

        public string AtbDescription()
        {
            string industryTypesAndPoints = "";
            // foreach (var kvp in IndustryPoints)
            // {
            //     var name =StaticRefLib.StaticData.IndustryTypes[kvp.Key].Name;
            //     var amount = kvp.Value;

            //     industryTypesAndPoints += name + "\t" + amount + "\n";
            // }
            return industryTypesAndPoints;
        }

    }
}