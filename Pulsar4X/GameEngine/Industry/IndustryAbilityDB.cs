using Newtonsoft.Json;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Interfaces;
using Pulsar4X.Factions;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Industry
{
    public class IndustryAbilityDB : BaseDataBlob, IAbilityDescription
    {
        /// <summary>A finished hull waiting on a shipyard line. A Spaceport launch pad is what puts it in orbit.</summary>
        public class YardHull
        {
            public string DesignId = "";
            public string Name = "";
            public long Mass;
        }

        public class ProductionLine
        {
            public string Name;
            public double MaxVolume;
            public Dictionary<string, int> IndustryTypeRates = new ();
            public List<IndustryJob> Jobs = new ();
            public List<YardHull> Hulls = new ();
            /// <summary>Build energy the line spent in its last daily pass, kWh (energy economy phase 3).</summary>
            public double EnergyUsedLastDay;
            /// <summary>Fuel the line burnt in its last daily pass, kWh (its recipes' FuelEnergyCost): colony waste heat.</summary>
            public double FuelUsedLastDay;
        }

        public Dictionary<string, ProductionLine> ProductionLines { get; } = new ();

        [JsonConstructor]
        private IndustryAbilityDB()
        {
        }

        public IndustryAbilityDB(Dictionary<string, ProductionLine> productionLines)
        {
            ProductionLines = productionLines;
        }
        public IndustryAbilityDB(string componentID, ProductionLine productionLine)
        {
            ProductionLines.Add(componentID, productionLine);
        }

        public IndustryAbilityDB(IndustryAbilityDB db)
        {
            ProductionLines = new Dictionary<string, ProductionLine>(db.ProductionLines);
        }

        public override object Clone()
        {
            return new IndustryAbilityDB(this);
        }


        public List<IConstructableDesign> GetJobItems(FactionInfoDB factionInfoDB)
        {
            return factionInfoDB.IndustryDesigns.Values.ToList();
        }

        public string AbilityName()
        {
            return "Production Industry";
        }

        public string AbilityDescription()
        {
            //string time = StaticRefLib.Game.Settings.EconomyCycleTime.ToString();
            string desc = "Refines and Constructs Materials and Items at Rates of: \n";
            foreach (var kvpLines in ProductionLines)
            {

                desc += kvpLines.Value.Name + "\n";
                // foreach (var kvpRates in kvpLines.Value.IndustryTypeRates)
                // {
                //     string industryName =  "   " + StaticRefLib.StaticData.IndustryTypes[kvpRates.Key].Name;
                //     desc += industryName + "\t" + kvpRates.Value + "\n";
                // }

            }

            return desc; //+ "per " + time;
        }
    }
}
