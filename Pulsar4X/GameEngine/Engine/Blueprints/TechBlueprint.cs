using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    public class TechBlueprint : Blueprint
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public int MaxLevel { get; set; }
        public string CostFormula { get; set; }
        public string DataFormula { get; set; }
        public string Category { get; set; }
        public Dictionary<int, List<string>> Unlocks { get; set; } = new ();
        public List<string> Themes { get; set; } = new ();
    }
}