using System.Collections.Generic;

namespace Pulsar4X.Blueprints
{
    /// <summary>
    /// A material for the light-absorbing layers of solar panels (basemod <c>solarCells.json</c>). It absorbs the light bluer
    /// than its cutoff, its bandgap, and lets the rest through. What it does with the light: <see cref="Pulsar4X.Energy.SolarCellStack"/>.
    /// </summary>
    public class SolarCellBlueprint : Blueprint
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>The cutoff wavelength, nm. An alloy can be mixed for any cutoff between the two; otherwise they are the same.</summary>
        public double MinCutoff_nm { get; set; }
        public double MaxCutoff_nm { get; set; }
        /// <summary>The share, 0-1, of the current an ideal cell would give that a cell of this material gives, before Solar Panel Efficiency.</summary>
        public double Quality { get; set; }
        /// <summary>Made as a flexible film rather than cut from a wafer, so it can go on a prefab's fold-out panels.</summary>
        public bool ThinFilm { get; set; }
        /// <summary>A faction has it from the start, with no research.</summary>
        public bool KnownAtStart { get; set; }
        /// <summary>Credits for a square metre of one layer.</summary>
        public double CreditCost_perM2 { get; set; }
        /// <summary>What a square metre of one layer is made of, kg of each good. Their sum is its mass.</summary>
        public Dictionary<string, double> Resources_kgPerM2 { get; set; } = new();
    }
}
