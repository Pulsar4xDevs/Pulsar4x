using System.Collections.Generic;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Blueprints
{
    public class ProcessedMaterialBlueprint : Blueprint
    {
        public string Name { get; set; }
        public Dictionary<string, string> Formulas { get; set;}
        public Dictionary<string, long> ResourceCosts { get; set; }
        public long IndustryPointCosts { get; set; }

        /// <summary>
        /// Refining energy of one batch (OutputAmount units), kWh, charged at the refinery as the
        /// job runs. Optional: null falls back to IP x the industry type's EnergyPerPoint.
        /// </summary>
        public double? EnergyCost { get; set; }

        /// <summary>
        /// Fuel one batch burns, kWh of heating value (furnaces, kilns, crackers, reformers), on top of the electrical
        /// EnergyCost. It is not drawn from the grid; it ends as the colony's waste heat as the line works. 0 (the
        /// default) for a recipe that runs on electricity alone.
        /// </summary>
        public double FuelEnergyCost { get; set; }
        public string IndustryTypeID { get; set; }
        /// <summary>
        /// The engine roles this entry plays, by <see cref="Pulsar4X.Api.CoreIds"/> name (e.g. "food", "ship-assembly"):
        /// the engine finds the entry by role, so a mod may give it another id (docs/plans/mod-data-coupling.md, step 5).
        /// Optional: an entry whose id is the role name plays it untagged.
        /// </summary>
        public List<string>? Roles { get; set; }
        public string Description { get; set; }
        public ConstructableGuiHints GuiHints { get; set; }
        public ushort WealthCost { get; set;}
        public ushort OutputAmount { get; set; }

        /// <summary>
        /// Optional. Set on a sifting recipe (regolith): a finished batch adds nothing of itself; instead this fraction of
        /// its input mass comes back as the colony body's crust minerals, shared by amount x accessibility of each
        /// deposit, and the deposits are not touched (<see cref="Pulsar4X.Industry.Sifting"/>). Null for every other recipe.
        /// </summary>
        public double? SiftReturnFraction { get; set; }
        public string CargoTypeID { get; set; }
        public long MassPerUnit { get; set; }
        /// <summary>m^3 of a unit. Not given for a fuel (fuel-storage): the loader works it out from its PartMat or Composition (<see cref="Pulsar4X.Storage.FuelVolumes"/>).</summary>
        public double VolumePerUnit { get; set; }
        
        public string PartMatUniqueID { get; set; }

        /// <summary>
        /// Optional. A resource the game keeps as one good but that is really a mix: PartMat id -> mass fraction (they add up to 1).
        /// Set on the bipropellants (methalox, hydrolox, rp-1: a fuel and LOX at their mix ratio). Their volume comes from it
        /// (<see cref="Pulsar4X.Storage.FuelVolumes"/>), and a tank of such a good is two blocks in a damage scene, the fuel and the
        /// oxidiser (ShipSceneBuilder.StoredGoods). Null for everything else.
        /// </summary>
        public Dictionary<string, double> Composition { get; set; }

        /// <summary>
        /// Optional. Marks a blended good (industry-water plan §6, §6A): one fungible cargo whose pile in each store keeps a
        /// small share map (<see cref="Pulsar4X.Storage.Blends"/>). Null for every plain good.
        /// </summary>
        public BlendSpec? Blend { get; set; }

        /// <summary>
        /// Optional. A recycling recipe: a finished batch adds nothing of itself; instead each constituent of the store's
        /// scrap blend comes back as input mass x its share x this yield (<see cref="Pulsar4X.Industry.ScrapRecycling"/>).
        /// </summary>
        public double? ScrapRecoveryYield { get; set; }

        /// <summary>
        /// Optional, with <see cref="ScrapRecoveryYield"/>. An early recycler: it recovers only the easy constituents (iron,
        /// steel, aluminium, copper and the like) and leaves the hard ones (<see cref="Pulsar4X.Api.BlendMath.HardConstituents"/>)
        /// at full mass as blended residue, for a later specialist recycler (industry progression plan §4.2).
        /// </summary>
        public bool ScrapLeavesResidue { get; set; }

        /// <summary>
        /// Optional. Goods a finished batch gives besides its output, by id, units a batch (industry progression plan §4.3): the
        /// surplus oxygen of hydrolox, the metals of regolith smelting. What does not fit is lost (a by-product never blocks).
        /// A recipe with OutputAmount 0 and by-products makes only those (water electrolysis, regolith smelting).
        /// </summary>
        public Dictionary<string, long>? ByProducts { get; set; }

        /// <summary>
        /// Optional. Solid manufacturing only: this share of the batch's input mass comes back as blended scrap with the inputs'
        /// composition (process scrap, plan §4.2). Chemistry and thermal recipes leave it unset: their losses are vented.
        /// </summary>
        public double? ScrapShare { get; set; }

        /// <summary>
        /// Optional. The sector a recipe belongs to (plan §4.4: "smelting", "chemical", "electronics"). A specialist line of that
        /// sector runs it faster and cheaper (<see cref="Pulsar4X.Industry.Sectors"/>); a generalist line runs every recipe.
        /// </summary>
        public string? Sector { get; set; }

        /// <summary>
        /// Optional. What weightlessness does for the recipe: "required" runs only on a zero-G line (the Zero-G Module, or a
        /// sector's workshop on a station), "bonus" runs on the ground too but faster and with less scrap on a zero-G line, "none" (or unset) is ground work
        /// (<see cref="Pulsar4X.Industry.Sectors"/>).
        /// </summary>
        public string? ZeroG { get; set; }

        /// <summary>
        /// Optional. A further good that serves one of the colony's needs (docs/plans/tiered-civilian-goods.md): people take
        /// the highest tier first (<see cref="Pulsar4X.Colonies.CivilianTiers"/>). Null for every other good, the plain needs included.
        /// </summary>
        public CivilianTierSpec? CivilianTier { get; set; }
    }

    /// <summary>Which colony need a tiered good serves, and how well.</summary>
    public class CivilianTierSpec
    {
        /// <summary>The need's role name: "food", "consumer-goods", "medical-supplies" or "luxury-goods".</summary>
        public string Need { get; set; } = "";
        /// <summary>1 for a companion of the plain good (eaten after it), 2 and up for better goods.</summary>
        public int Tier { get; set; } = 1;
        /// <summary>Happiness multiplier on the need's 10 satisfaction points: 1.25 gives +2.5.</summary>
        public double Multiplier { get; set; } = 1;
        /// <summary>Food only: how many kinds of food its ingredients must hold before it is made. 0 for none.</summary>
        public int Kinds { get; set; }
    }

    /// <summary>How a blended good keeps its share map.</summary>
    public class BlendSpec
    {
        /// <summary>"Composition" (scrap: constituent material ids) or "Origin" (food, luxuries: variety / origin tags).</summary>
        public string Kind { get; set; } = "Origin";
        /// <summary>The blend of a pile whose source is unknown (starting cargo, a plain add into an empty store).</summary>
        public Dictionary<string, double>? Default { get; set; }
        /// <summary>Generic staple tags (food): they count toward Basic grade.</summary>
        public List<string>? Staples { get; set; }
    }
}