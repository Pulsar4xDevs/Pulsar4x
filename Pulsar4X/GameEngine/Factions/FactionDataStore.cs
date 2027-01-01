using System.Collections.Generic;
using System.Linq;
using Pulsar4X.DataStructures;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Modding;
using Pulsar4X.Storage;
using Pulsar4X.Technology;
using Newtonsoft.Json;

namespace Pulsar4X.Factions
{
    /// <summary>
    /// Stores all the game data per faction, since the factions will unlock things at their own pace
    /// </summary>
    public class FactionDataStore
    {
        /// <summary>
        /// Armor types that not been unlocked by the faction
        /// </summary>
        [JsonProperty]
        public SafeDictionary<string, ArmorBlueprint> LockedArmor { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, CargoTypeBlueprint> LockedCargoTypes { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, ComponentTemplateBlueprint> LockedComponentTemplates { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, IndustryTypeBlueprint> LockedIndustryTypes { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, Tech> LockedTechs { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, SolarCellBlueprint> LockedSolarCells { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, ArmorBlueprint> Armor { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, CargoTypeBlueprint> CargoTypes { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, ComponentTemplateBlueprint> ComponentTemplates { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, IndustryTypeBlueprint> IndustryTypes { get; private set; }
        [JsonProperty]
        public SafeDictionary<string, Tech> Techs { get; private set; }
        /// <summary>The materials the faction can make solar panels of.</summary>
        [JsonProperty]
        public SafeDictionary<string, SolarCellBlueprint> SolarCells { get; private set; }
        [JsonProperty]
        public CargoDefinitionsLibrary LockedCargoGoods { get; private set; }
        [JsonProperty]
        public CargoDefinitionsLibrary CargoGoods { get; private set; }

        public FactionDataStore()
        {
            LockedArmor = new ();
            LockedCargoTypes = new ();
            LockedComponentTemplates = new ();
            LockedIndustryTypes = new ();
            LockedTechs = new ();
            LockedSolarCells = new ();

            Armor = new ();
            CargoTypes = new ();
            ComponentTemplates = new ();
            IndustryTypes = new ();
            Techs = new ();
            SolarCells = new ();

            LockedCargoGoods = new ();
            CargoGoods = new ();
        }

        public FactionDataStore(ModDataStore modDataStore)
        {
            // By default all data is locked
            LockedArmor = new SafeDictionary<string, ArmorBlueprint>(modDataStore.Armor);
            LockedCargoTypes = new SafeDictionary<string, CargoTypeBlueprint>(modDataStore.CargoTypes);
            LockedComponentTemplates = new SafeDictionary<string, ComponentTemplateBlueprint>(modDataStore.ComponentTemplates);
            LockedIndustryTypes = new SafeDictionary<string, IndustryTypeBlueprint>(modDataStore.IndustryTypes);
            LockedTechs = new ();
            foreach(var (id, techBlueprint) in modDataStore.Techs)
            {
                LockedTechs.Add(id, new Tech(techBlueprint));
            }

            Armor = new ();
            CargoTypes = new ();
            ComponentTemplates = new ();
            IndustryTypes = new ();
            Techs = new ();

            LockedSolarCells = new ();
            SolarCells = new ();
            foreach (var (id, cell) in modDataStore.SolarCells)
                (cell.KnownAtStart ? SolarCells : LockedSolarCells).Add(id, cell);

            LockedCargoGoods = new CargoDefinitionsLibrary(modDataStore.Minerals.Values.ToList(), modDataStore.ProcessedMaterials.Values.ToList(), new List<ICargoable>());
            CargoGoods = new CargoDefinitionsLibrary();

            // A recipe without its own EnergyCost falls back to IP x its type's EnergyPerPoint.
            foreach (var material in modDataStore.ProcessedMaterials.Values)
            {
                double perPoint = material.IndustryTypeID != null
                    && modDataStore.IndustryTypes.TryGetValue(material.IndustryTypeID, out var type) ? type.EnergyPerPoint : 0;
                material.FallbackEnergyCost = material.IndustryPointCosts * perPoint;
            }
        }
        public FactionDataStore(FactionDataStore other)
        {
            LockedArmor = new SafeDictionary<string, ArmorBlueprint>(other.LockedArmor);
            LockedCargoTypes = new SafeDictionary<string, CargoTypeBlueprint>(other.LockedCargoTypes);
            LockedComponentTemplates = new SafeDictionary<string, ComponentTemplateBlueprint>(other.LockedComponentTemplates);
            LockedIndustryTypes = new SafeDictionary<string, IndustryTypeBlueprint>(other.LockedIndustryTypes);
            LockedTechs = new SafeDictionary<string, Tech>(other.LockedTechs);
            LockedSolarCells = new SafeDictionary<string, SolarCellBlueprint>(other.LockedSolarCells);

            Armor = new SafeDictionary<string, ArmorBlueprint>(other.Armor);
            CargoTypes = new SafeDictionary<string, CargoTypeBlueprint>(other.CargoTypes);
            ComponentTemplates = new SafeDictionary<string, ComponentTemplateBlueprint>(other.ComponentTemplates);
            IndustryTypes = new SafeDictionary<string, IndustryTypeBlueprint>(other.IndustryTypes);
            Techs = new SafeDictionary<string, Tech>(other.Techs);
            SolarCells = new SafeDictionary<string, SolarCellBlueprint>(other.SolarCells);

            LockedCargoGoods = new CargoDefinitionsLibrary(other.LockedCargoGoods);
            CargoGoods = new CargoDefinitionsLibrary(other.CargoGoods);
        }

        /// <summary>
        /// A copy holding only what <paramref name="other"/> has unlocked. The locked lists (what the faction
        /// has not discovered) are left empty, so a replica built from it reveals nothing the faction doesn't have.
        /// </summary>
        public static FactionDataStore UnlockedOnly(FactionDataStore other)
        {
            var copy = new FactionDataStore(other);
            copy.LockedArmor.Clear();
            copy.LockedCargoTypes.Clear();
            copy.LockedComponentTemplates.Clear();
            copy.LockedIndustryTypes.Clear();
            copy.LockedTechs.Clear();
            copy.LockedCargoGoods = new CargoDefinitionsLibrary();
            return copy;
        }

        /// <summary>
        /// Moves <paramref name="id"/> from its locked list to its unlocked one. Only adds: an id that is already unlocked
        /// (or researched), or unknown, is left alone. Returns true when something was unlocked.
        /// </summary>
        public bool Unlock(string id)
        {
            if(LockedArmor.ContainsKey(id))
            {
                var thing = LockedArmor[id];
                LockedArmor.Remove(id);
                Armor.Add(id, thing);
                return true;
            }
            else if(LockedCargoTypes.ContainsKey(id))
            {
                var thing = LockedCargoTypes[id];
                LockedCargoTypes.Remove(id);
                CargoTypes.Add(id, thing);
                return true;
            }
            else if(LockedComponentTemplates.ContainsKey(id))
            {
                var thing = LockedComponentTemplates[id];
                LockedComponentTemplates.Remove(id);
                ComponentTemplates.Add(id, thing);
                return true;
            }
            else if(LockedIndustryTypes.ContainsKey(id))
            {
                var thing = LockedIndustryTypes[id];
                LockedIndustryTypes.Remove(id);
                IndustryTypes.Add(id, thing);
                return true;
            }
            else if(LockedTechs.ContainsKey(id))
            {
                var thing = LockedTechs[id];
                LockedTechs.Remove(id);
                Techs.Add(id, thing);
                return true;
            }
            else if(LockedSolarCells.ContainsKey(id))
            {
                var thing = LockedSolarCells[id];
                LockedSolarCells.Remove(id);
                SolarCells.Add(id, thing);
                return true;
            }
            else if(LockedCargoGoods.Contains(id))
            {
                if(LockedCargoGoods.IsMaterial(id))
                {
                    var thing = LockedCargoGoods.GetMaterial(id);
                    LockedCargoGoods.Remove(thing);
                    CargoGoods.Add(thing);
                }
                else if(LockedCargoGoods.IsMineral(id))
                {
                    var thing = LockedCargoGoods.GetMineral(id);
                    LockedCargoGoods.Remove(thing);
                    CargoGoods.Add(thing);
                }
                else
                {
                    var thing = LockedCargoGoods.GetOther(id);
                    LockedCargoGoods.Remove(thing);
                    CargoGoods.Add(thing);
                    // Its design research is done: no longer a prototype.
                    if (thing is ComponentDesign design && design.DesignVersion < 1)
                        design.DesignVersion = 1;
                }
                return true;
            }
            return false;
        }

        /// <summary>A material for solar cells by its id, locked or not.</summary>
        public SolarCellBlueprint SolarCell(string id)
        {
            if (SolarCells.TryGetValue(id, out var known) && known != null)
                return known;
            if (LockedSolarCells.TryGetValue(id, out var locked) && locked != null)
                return locked;
            throw new KeyNotFoundException($"There is no solar cell material '{id}'.");
        }

        sealed record PrefabCells(int Materials, int Layers, double TechFactor, SolarCellStack Cells);
        PrefabCells? _prefabCells;

        /// <summary>
        /// The cells of the fold-out panels of the faction's prefabs (<see cref="SolarCellTuning.ForPrefab"/>). Kept until research
        /// changes them, as every prefab design asks for them several times.
        /// </summary>
        internal SolarCellStack PrefabSolarCells(int layers, double techFactor)
        {
            var last = _prefabCells;
            if (last == null || last.Materials != SolarCells.Count || last.Layers != layers || last.TechFactor != techFactor)
                _prefabCells = last = new PrefabCells(SolarCells.Count, layers, techFactor, SolarCellTuning.ForPrefab(SolarCells.Values, layers, techFactor));
            return last.Cells;
        }

        /// <summary>
        /// Build energy in kWh per industry point of the type, locked or not. 0 for an unknown type.
        /// </summary>
        public double EnergyPerPoint(string? industryTypeId)
        {
            if (string.IsNullOrEmpty(industryTypeId))
                return 0;
            if (IndustryTypes.TryGetValue(industryTypeId, out var open) && open != null)
                return open.EnergyPerPoint;
            if (LockedIndustryTypes.TryGetValue(industryTypeId, out var locked) && locked != null)
                return locked.EnergyPerPoint;
            return 0;
        }

        public string GetName(string id)
        {
            if(LockedArmor.TryGetValue(id, out var lockedArmor)) return ArmorName(lockedArmor);
            if(Armor.TryGetValue(id, out var armor)) return ArmorName(armor);
            if(LockedCargoTypes.TryGetValue(id, out var LockedCargoTypesItem)) return LockedCargoTypesItem.Name;
            if(CargoTypes.TryGetValue(id, out var CargoTypesItem)) return CargoTypesItem.Name;
            if(LockedComponentTemplates.TryGetValue(id, out var LockedComponentTemplatesItem)) return LockedComponentTemplatesItem.Name;
            if(ComponentTemplates.TryGetValue(id, out var ComponentTemplatesItem)) return ComponentTemplatesItem.Name;
            if(LockedIndustryTypes.TryGetValue(id, out var LockedIndustryTypesItem)) return LockedIndustryTypesItem.Name;
            if(IndustryTypes.TryGetValue(id, out var IndustryTypesItem)) return IndustryTypesItem.Name;
            if(LockedTechs.TryGetValue(id, out var LockedTechsItem)) return LockedTechsItem.Name;
            if(Techs.TryGetValue(id, out var TechsItem)) return TechsItem.Name;
            if(LockedSolarCells.TryGetValue(id, out var LockedSolarCellsItem)) return LockedSolarCellsItem.Name;
            if(SolarCells.TryGetValue(id, out var SolarCellsItem)) return SolarCellsItem.Name;
            if(LockedCargoGoods.GetAny(id) is { } lockedGood) return lockedGood.Name;
            if(CargoGoods.GetAny(id) is { } good) return good.Name;

            return string.Empty;
        }

        /// <summary>An armour's name is its material's, which may still be locked (zero-g alloy in the tech list).</summary>
        string ArmorName(ArmorBlueprint armor)
            => (CargoGoods.GetAny(armor.ResourceID) ?? LockedCargoGoods.GetAny(armor.ResourceID))?.Name ?? armor.ResourceID;

        public bool IsResearchable(string id)
        {
            return Techs.ContainsKey(id)
                    && Techs[id].Level < Techs[id].MaxLevel
                    && !Pulsar4X.Industry.ObsoleteDesigns.ClosesResearch(Techs[id]);
        }

        public void IncrementTechLevel(string id)
        {
            if(Techs.ContainsKey(id)) IncrementTechLevel(Techs[id]);
        }

        public void IncrementTechLevel(Tech tech)
        {
            if(!Techs.ContainsKey(tech.UniqueID)) return;

            tech.Level++;
            tech.ResearchProgress = 0;
            tech.ResearchCost = tech.TechCostFormula();

            if(tech.Unlocks.ContainsKey(tech.Level))
                ApplyUnlocks(tech.Unlocks[tech.Level]);
        }

        /// <summary>
        /// What researching a level unlocks: each id is unlocked (<see cref="Unlock"/>: only adds, already unlocked or
        /// researched ids are left alone) and an unlocked tech's research cost is set from its level. The research path
        /// (<see cref="IncrementTechLevel(Tech)"/>) and the load-time re-check (<see cref="TechUnlockRecheck"/>) share it.
        /// Returns how many ids were newly unlocked.
        /// </summary>
        internal int ApplyUnlocks(IEnumerable<string> ids)
        {
            int unlocked = 0;
            foreach(var item in ids)
            {
                if (Unlock(item))
                    unlocked++;

                if(Techs.ContainsKey(item))
                {
                    var unlockedTech = (Tech)Techs[item];
                    unlockedTech.ResearchCost = unlockedTech.TechCostFormula();
                }
            }
            return unlocked;
        }

        /// <summary>True when the faction's data has <paramref name="id"/> at all, locked or unlocked.</summary>
        internal bool Knows(string id)
            => LockedArmor.ContainsKey(id) || Armor.ContainsKey(id)
            || LockedCargoTypes.ContainsKey(id) || CargoTypes.ContainsKey(id)
            || LockedComponentTemplates.ContainsKey(id) || ComponentTemplates.ContainsKey(id)
            || LockedIndustryTypes.ContainsKey(id) || IndustryTypes.ContainsKey(id)
            || LockedTechs.ContainsKey(id) || Techs.ContainsKey(id)
            || LockedSolarCells.ContainsKey(id) || SolarCells.ContainsKey(id)
            || LockedCargoGoods.Contains(id) || CargoGoods.Contains(id);

        /// <summary>
        /// Adds a tech the faction's data has never seen (added to the mod data after the game started) to its locked
        /// list, as the faction's own copy (its unlock lists copied too). Returns true when it was added.
        /// </summary>
        internal bool AddLockedTech(TechBlueprint blueprint)
        {
            if (Knows(blueprint.UniqueID))
                return false;
            LockedTechs.Add(blueprint.UniqueID, new Tech(blueprint) { Unlocks = TechUnlockRecheck.CopyUnlocks(blueprint.Unlocks) });
            return true;
        }

        /// <summary>
        /// Adds an armor, cargo type, component template or industry type the faction's data has never seen to its
        /// locked list (the caller passes the faction's own copy). Returns true when it was added.
        /// </summary>
        internal bool AddLockedBlueprint(Blueprint blueprint)
        {
            if (Knows(blueprint.UniqueID))
                return false;
            switch (blueprint)
            {
                case ArmorBlueprint armor: LockedArmor.Add(armor.UniqueID, armor); return true;
                case CargoTypeBlueprint cargoType: LockedCargoTypes.Add(cargoType.UniqueID, cargoType); return true;
                case ComponentTemplateBlueprint template: LockedComponentTemplates.Add(template.UniqueID, template); return true;
                case IndustryTypeBlueprint industry: LockedIndustryTypes.Add(industry.UniqueID, industry); return true;
                default: return false;
            }
        }

        internal void AddTechPoints(Tech tech, int pointsToAdd)
        {
            if(!Techs.ContainsKey(tech.UniqueID)) return;

            var newPointsTotal = tech.ResearchProgress + pointsToAdd;
            if(newPointsTotal >= tech.ResearchCost)
            {
                int remainder = newPointsTotal - tech.ResearchCost;
                IncrementTechLevel(tech);
                tech.ResearchProgress = remainder;
            }
            else
            {
                tech.ResearchProgress = newPointsTotal;
            }
        }
    }
}