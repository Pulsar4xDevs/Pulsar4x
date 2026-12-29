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
            /// <summary>A shipyard slip's rating, kg: on the ground what it holds on Earth (<see cref="Pulsar4X.Ships.SurfaceLimits.Slip_kg"/> elsewhere).</summary>
            public double MaxVolume;
            public Dictionary<string, int> IndustryTypeRates = new ();
            public List<IndustryJob> Jobs = new ();
            public List<YardHull> Hulls = new ();
            /// <summary>Build energy the line spent in its last daily pass, kWh (energy economy phase 3).</summary>
            public double EnergyUsedLastDay;
            /// <summary>Fuel the line burnt in its last daily pass, kWh (its recipes' FuelEnergyCost): colony waste heat.</summary>
            public double FuelUsedLastDay;
            /// <summary>A specialist line's sector (plan §4.4), from the facility's <see cref="SectorAtb"/>; null for a generalist.</summary>
            public string? Sector;
            /// <summary>A farm line's kind, from the facility's <see cref="Pulsar4X.Colonies.FarmKindAtb"/>; null for the Farm, Prefab Farm and Hydroponics Hall (<see cref="Pulsar4X.Colonies.FarmKinds.Of"/>).</summary>
            public string? FarmKind;
            /// <summary>The line is in orbit: an orbital facility's (<see cref="OrbitalAtb"/>), or any on a station. Its hulls need no launch pad.</summary>
            public bool Orbital;
            /// <summary>The recipe (item id) this line has practised (plan v2 item 7, <see cref="RepeatEfficiency"/>); null when none.</summary>
            public string? RepeatItemId;
            /// <summary>Batches of <see cref="RepeatItemId"/> finished in a row, less idle days; 0 to <see cref="RepeatEfficiency.MaxBatches"/>.</summary>
            public int RepeatBatches;
            /// <summary>
            /// The part of a line point a finished batch or a day left unused on a line that does other than one job point a line point
            /// (a specialist's sector rate, practice). The next job on the line starts with it, so 1.5x is 1.5x however small the batch.
            /// </summary>
            public double PointCredit;
        }

        public Dictionary<string, ProductionLine> ProductionLines { get; } = new ();

        /// <summary>Calendar month (first day) that <see cref="OutputThisMonth"/> counts. Null before anything was made.</summary>
        [JsonProperty]
        public System.DateTime? OutputMonth { get; internal set; }

        /// <summary>Units finished per item id (design or good id) in <see cref="OutputMonth"/>. See <see cref="ProductionOutput"/>.</summary>
        [JsonProperty]
        public Dictionary<string, long> OutputThisMonth { get; internal set; } = new ();

        /// <summary>Units finished per item id in the month before <see cref="OutputMonth"/>.</summary>
        [JsonProperty]
        public Dictionary<string, long> OutputLastMonth { get; internal set; } = new ();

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
            OutputMonth = db.OutputMonth;
            OutputThisMonth = new Dictionary<string, long>(db.OutputThisMonth);
            OutputLastMonth = new Dictionary<string, long>(db.OutputLastMonth);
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
