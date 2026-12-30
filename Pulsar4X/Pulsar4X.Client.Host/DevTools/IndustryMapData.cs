using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Host;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Technology;

namespace Pulsar4X.Client;

/// <summary>
/// Maps the engine's loaded <see cref="ModDataStore"/> into an <see cref="IndustryMapInput"/>. Component templates are
/// costed by the game's own <see cref="ComponentDesigner"/>, at their default settings and with no tech researched.
/// </summary>
public static class IndustryMapData
{
    /// <summary>The current game's data, else the enabled mods' (<see cref="TechTreeData.LoadStore"/>).</summary>
    public static (IndustryMapInput? Input, string Source) Load()
    {
        var (store, source) = TechTreeData.LoadStore();
        return (store == null ? null : From(store), source);
    }

    public static IndustryMapInput From(ModDataStore store)
    {
        // A sensor's design takes a cargo id: not one of the running game's.
        using var ids = EntityIDGenerator.EnterScratch();
        var data = new FactionDataStore(store);
        var embodied = EmbodiedEnergy.For(data);
        var techOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tech in store.Techs.Values)
            foreach (var id in tech.Unlocks?.Values.SelectMany(u => u) ?? Enumerable.Empty<string>())
                techOf.TryAdd(id, tech.Name);

        var items = new List<IndustryMapItem>();
        foreach (var mineral in store.Minerals.Values)
            items.Add(new IndustryMapItem(mineral.UniqueID, mineral.Name, IndustryMapKind.Raw)
            {
                Detail = "Mined",
                Mined = true,
                Family = FamilyOf(mineral.UniqueID, IndustryMapFamily.Metals),
                Energy = embodied.PerUnit(mineral.UniqueID),
                Mass = mineral.MassPerUnit,
            });

        foreach (var material in store.ProcessedMaterials.Values.Where(m => m.UniqueID != CoreIds.Electricity))
        {
            bool recipe = material.ResourceCosts?.Count > 0;
            bool factory = material.IndustryTypeID == CoreIds.Manufacturing;
            var kind = !recipe ? IndustryMapKind.Raw : factory ? IndustryMapKind.Made : IndustryMapKind.Refined;
            string type = recipe && store.IndustryTypes.TryGetValue(material.IndustryTypeID ?? "", out var industry) ? industry.Name : "No recipe";
            items.Add(new IndustryMapItem(material.UniqueID, material.Name, kind)
            {
                Detail = string.Join(". ", new[]
                {
                    type + (string.IsNullOrEmpty(material.Sector) ? "" : ", " + material.Sector + " sector"),
                    material.ZeroG == Sectors.ZeroGRequired ? "Zero-G only" : material.ZeroG == Sectors.ZeroGBonus ? "Zero-G bonus" : "",
                    techOf.TryGetValue(material.UniqueID, out var tech) ? "Needs " + tech : "",
                }.Where(s => s.Length > 0)),
                Family = FamilyOf(material.UniqueID, factory ? IndustryMapFamily.Machinery : IndustryMapFamily.Carbon),
                Inputs = recipe ? material.ResourceCosts!.ToDictionary(c => c.Key, c => (double)c.Value) : new Dictionary<string, double>(),
                ByProducts = material.ByProducts?.ToDictionary(b => b.Key, b => (double)b.Value) ?? new Dictionary<string, double>(),
                Output = material.OutputAmount,
                Points = material.IndustryPointCosts,
                Energy = recipe ? material.BatchEnergy : embodied.PerUnit(material.UniqueID),
                EnergyFollowsPoints = recipe && material.EnergyCost == null,
                Mass = material.MassPerUnit,
                Returns = material.SiftReturnFraction is { } sift ? $"{sift:P0} of it as the body's crust minerals"
                    : material.ScrapRecoveryYield is { } yield ? $"{yield:P0} of what is in it" + (material.ScrapLeavesResidue ? ", and the hard parts as residue" : "") : "",
            });
        }

        var failed = new List<string>();
        var factionTech = new FactionTechDB();
        foreach (var template in store.ComponentTemplates.Values)
        {
            try
            {
                var designer = new ComponentDesigner(template, data, factionTech, template.UniqueID);
                var costs = designer.ResourceCostValues;
                items.Add(new IndustryMapItem(template.UniqueID, template.Name, IndustryMapKind.Product)
                {
                    Detail = template.ComponentType + (techOf.TryGetValue(template.UniqueID, out var tech) ? ". Needs " + tech : ""),
                    Group = GroupOf(template),
                    Inputs = costs.ToDictionary(c => c.Key, c => (double)c.Value),
                    OptionalInputs = template.ResourceCost.Keys.Where(id => !costs.ContainsKey(id)).ToList(),
                    Points = designer.IndustryPointCostsValue,
                    Energy = designer.EnergyCostValue,
                    EnergyFollowsPoints = !template.Formulas.TryGetValue("EnergyCost", out var formula) || string.IsNullOrWhiteSpace(formula),
                    Mass = Math.Max(1, designer.MassValue),
                });
            }
            catch (Exception e)
            {
                // A template being edited may hold a broken formula: list it, and show the rest.
                failed.Add($"{template.Name}: {e.Message}");
            }
        }

        var plates = store.Armor.Values.Select(armour =>
        {
            string? partMat = !string.IsNullOrEmpty(armour.PartMatUniqueID) ? armour.PartMatUniqueID : MaterialTable.PartMatIdOf(store, armour.ResourceID);
            var physics = partMat != null ? store.ParticleMaterials.GetValueOrDefault(partMat) : null;
            string name = !string.IsNullOrEmpty(armour.Name) ? armour.Name : items.FirstOrDefault(i => i.Id == armour.ResourceID)?.Name ?? armour.ResourceID;
            return new IndustryMapPlate(name, armour.ResourceID, physics?.Density ?? 0, (physics?.YieldStrength ?? 0) / 1e6);
        }).ToList();
        return new IndustryMapInput(items, UsesOf(store, plates.Select(p => p.GoodId).ToList()), plates, failed);
    }

    /// <summary>What takes goods without a recipe. Each is a rule in the engine; the ids come from there where it names them.</summary>
    static List<IndustryMapUse> UsesOf(ModDataStore store, List<string> plates)
    {
        var fuels = store.ProcessedMaterials.Values.Where(m => m.Formulas?.ContainsKey("FuelType") == true).Select(m => m.UniqueID).ToList();
        var generators = store.ComponentTemplates.Values.Where(t => t.ComponentType == "Energy Generator")
            .SelectMany(t => t.Properties).Select(p => p.PropertyFormula ?? "").Where(f => f.Contains("AtbConstrArgs")).ToList();
        var burned = store.Minerals.Keys.Concat(store.ProcessedMaterials.Keys)
            .Where(id => id != CoreIds.Electricity && generators.Any(f => f.Contains("'" + id + "'"))).ToList();
        return new List<IndustryMapUse>
        {
            new("Colony needs", ColonyNeeds.NeedIds.Append(CoreIds.Spice).Concat(store.ProcessedMaterials.Values.Where(m => m.CivilianTier != null).Select(m => m.UniqueID)).ToList(), "What a colony's people use up."),
            new("Ship propellant", fuels, "Burned by ship engines."),
            new("Power plant fuel", burned, "Burned by reactors, turbines and fuel cells as they run."),
            new("Farms", new[] { Fertiliser.Id }, "Raises a farm's yield while it lasts."),
            new("Research labs", new[] { LabInstruments.Id }, "Speeds a lab up while it lasts."),
            new("Cargo drops", new[] { DropPodPacking.PartsId }, "Packs cargo to land where there is no spaceport."),
            new("Ship armour", plates, "Hull plate, picked in the ship designer. Charged by mass in the material picked.", true, true),
            new("Ship supports", plates, $"The struts between a ship's parts, picked in the ship designer. The game sizes them to hold {ShipSupports.DesignLoadG:0.#} g with a safety factor of {ShipSupports.SafetyFactor:0.#}, and their mass is charged in the material picked.", true, true),
            new("Missile skin", plates, "Optional armour on a missile, charged by mass in the material picked.", true, true),
            new("Station frame", new[] { Stations.StructureMaterialId }, "A station's structure, charged by mass.", true),
        };
    }

    static string GroupOf(ComponentTemplateBlueprint template)
    {
        var mount = template.MountType;
        string type = template.ComponentType ?? "";
        if (mount == ComponentMountType.Missile)
            return "Missile parts";
        if (type.StartsWith("Energy", StringComparison.Ordinal))
            return mount.HasFlag(ComponentMountType.ShipComponent) ? "Ship power" : "Colony power";
        if (type is "Engine")
            return "Engines";
        if (type is "Weapon")
            return "Weapons";
        if (type is "Sensor" or "Science")
            return "Sensors and survey";
        if (type.Contains("Storage") || type.Contains("Cargo"))
            return "Storage and cargo";
        if (mount.HasFlag(ComponentMountType.ShipComponent))
            return "Ship modules";
        return mount.HasFlag(ComponentMountType.ShipCargo) ? "Prefab facilities" : "Site-built facilities";
    }

    // Only a colour on the map: a good a mod adds takes its kind's family.
    static readonly Dictionary<string, IndustryMapFamily> Families = new(StringComparer.Ordinal)
    {
        ["stainless-steel"] = IndustryMapFamily.Metals, ["zero-g-alloy"] = IndustryMapFamily.Metals,
        ["hydrocarbons"] = IndustryMapFamily.Carbon, ["graphite"] = IndustryMapFamily.Carbon, ["fissionables"] = IndustryMapFamily.Carbon,
        ["explosives"] = IndustryMapFamily.Carbon,
        ["regolith"] = IndustryMapFamily.Rock, ["water"] = IndustryMapFamily.Rock, ["oxygen"] = IndustryMapFamily.Rock, ["space-crete"] = IndustryMapFamily.Rock,
        ["structural-steel"] = IndustryMapFamily.Structure, ["light-structure"] = IndustryMapFamily.Structure, ["pressure-vessel"] = IndustryMapFamily.Structure,
        ["silicon"] = IndustryMapFamily.Electrical, ["rare-earth-elements"] = IndustryMapFamily.Electrical, ["electronics"] = IndustryMapFamily.Electrical,
        ["power-harness"] = IndustryMapFamily.Electrical, ["control-unit"] = IndustryMapFamily.Electrical, ["advanced-control-unit"] = IndustryMapFamily.Electrical,
        ["magnet-coil"] = IndustryMapFamily.Electrical, ["superalloy"] = IndustryMapFamily.Metals, ["zero-g-crystal"] = IndustryMapFamily.Electrical,
        ["zero-g-optics"] = IndustryMapFamily.Electrical, ["casimir-lattice"] = IndustryMapFamily.Electrical,
    };

    static IndustryMapFamily FamilyOf(string id, IndustryMapFamily fallback) => Families.GetValueOrDefault(id, fallback);
}
