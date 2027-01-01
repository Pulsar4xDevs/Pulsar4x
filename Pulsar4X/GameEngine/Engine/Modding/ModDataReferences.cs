using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Modding
{
    /// <summary>
    /// Checks the loaded blueprints for references to ids that are not loaded: the component and ship
    /// design lists on a colony or faction start, the template id of a component design a start names, the
    /// component and armor ids on a ship design, template costs and recipe inputs, the cargo and industry types of goods
    /// and templates, tech unlocks, tech ids in template formulas, colony starting items, NPC kit installations, cargo
    /// and category, and engine roles claimed twice.
    /// <see cref="FindMissingCoreIds"/> checks the ids the engine itself names (<see cref="CoreIds.Required"/>).
    /// </summary>
    public static class ModDataReferences
    {
        /// <summary>Every missing reference in the store. Empty when the data is sound.</summary>
        public static List<ModLoadError> FindMissing(ModDataStore data)
        {
            var errors = new List<ModLoadError>();

            foreach (var colony in data.Colonies.Values)
            {
                AddMissing(errors, colony, nameof(ColonyBlueprint), colony.ComponentDesigns,
                    nameof(ColonyBlueprint.ComponentDesigns), id => data.ComponentDesigns.ContainsKey(id));
                AddMissing(errors, colony, nameof(ColonyBlueprint), colony.ShipDesigns,
                    nameof(ColonyBlueprint.ShipDesigns), id => data.ShipDesigns.ContainsKey(id));
            }

            foreach (var faction in data.Factions.Values)
            {
                AddMissing(errors, faction, nameof(FactionBlueprint), faction.ComponentDesigns,
                    nameof(FactionBlueprint.ComponentDesigns), id => data.ComponentDesigns.ContainsKey(id));
                AddMissing(errors, faction, nameof(FactionBlueprint), faction.ShipDesigns,
                    nameof(FactionBlueprint.ShipDesigns), id => data.ShipDesigns.ContainsKey(id));
            }

            // The component designs a start builds must name a loaded template; otherwise the
            // design factory fails later with a bare exception. Designs no start names are left
            // alone: the shipped data keeps some whose templates are not loaded.
            var startDesignIds = data.Colonies.Values.SelectMany(c => c.ComponentDesigns ?? new List<string>())
                .Concat(data.Factions.Values.SelectMany(f => f.ComponentDesigns ?? new List<string>()))
                .Distinct();
            foreach (var id in startDesignIds)
            {
                if (!data.ComponentDesigns.TryGetValue(id, out var componentDesign))
                    continue;
                if (!data.ComponentTemplates.ContainsKey(componentDesign.TemplateId ?? ""))
                {
                    errors.Add(new ModLoadError(
                        componentDesign.ModNamespace,
                        componentDesign.JsonFileName,
                        nameof(ComponentDesignBlueprint),
                        componentDesign.UniqueID,
                        nameof(ComponentDesignBlueprint.TemplateId),
                        componentDesign.TemplateId ?? ""));
                }
            }

            foreach (var shipDesign in data.ShipDesigns.Values)
            {
                foreach (var component in shipDesign.Components ?? new List<ShipDesignBlueprint.ShipComponentBlueprint>())
                {
                    if (!data.ComponentDesigns.ContainsKey(component.Id))
                    {
                        errors.Add(new ModLoadError(
                            shipDesign.ModNamespace,
                            shipDesign.JsonFileName,
                            nameof(ShipDesignBlueprint),
                            shipDesign.UniqueID,
                            nameof(ShipDesignBlueprint.Components),
                            component.Id));
                    }
                }

                string armorId = shipDesign.Armor.Id;
                if (!string.IsNullOrEmpty(armorId) && !data.Armor.ContainsKey(armorId))
                {
                    errors.Add(new ModLoadError(
                        shipDesign.ModNamespace,
                        shipDesign.JsonFileName,
                        nameof(ShipDesignBlueprint),
                        shipDesign.UniqueID,
                        "Armor.Id",
                        armorId));
                }
            }

            // A cost or recipe input is a good (or a component design). The designer skips an unknown template cost
            // with only a trace warning, so the part comes out cheaper than its data says.
            bool isGood(string id) => data.Minerals.ContainsKey(id) || data.ProcessedMaterials.ContainsKey(id) || data.ComponentDesigns.ContainsKey(id);
            foreach (var template in data.ComponentTemplates.Values)
                AddMissing(errors, template, nameof(ComponentTemplateBlueprint), template.ResourceCost?.Keys.ToList(),
                    nameof(ComponentTemplateBlueprint.ResourceCost), isGood);
            foreach (var material in data.ProcessedMaterials.Values)
                AddMissing(errors, material, nameof(ProcessedMaterialBlueprint), material.ResourceCosts?.Keys.ToList(),
                    nameof(ProcessedMaterialBlueprint.ResourceCosts), isGood);

            foreach (var cell in data.SolarCells.Values)
                AddMissing(errors, cell, nameof(SolarCellBlueprint), cell.Resources_kgPerM2.Keys.ToList(),
                    nameof(SolarCellBlueprint.Resources_kgPerM2), isGood);

            // Cargo and industry types a good or template names. An empty field is allowed.
            foreach (var mineral in data.Minerals.Values)
                AddMissing(errors, mineral, nameof(MineralBlueprint), mineral.CargoTypeID,
                    nameof(MineralBlueprint.CargoTypeID), data.CargoTypes.ContainsKey);
            foreach (var material in data.ProcessedMaterials.Values)
            {
                AddMissing(errors, material, nameof(ProcessedMaterialBlueprint), material.CargoTypeID,
                    nameof(ProcessedMaterialBlueprint.CargoTypeID), data.CargoTypes.ContainsKey);
                AddMissing(errors, material, nameof(ProcessedMaterialBlueprint), material.IndustryTypeID,
                    nameof(ProcessedMaterialBlueprint.IndustryTypeID), data.IndustryTypes.ContainsKey);
            }
            foreach (var template in data.ComponentTemplates.Values)
            {
                // "None" marks a template whose designs are not carried as cargo (installations, power plants).
                AddMissing(errors, template, nameof(ComponentTemplateBlueprint), template.CargoTypeID,
                    nameof(ComponentTemplateBlueprint.CargoTypeID), id => id == "None" || data.CargoTypes.ContainsKey(id));
                AddMissing(errors, template, nameof(ComponentTemplateBlueprint), template.IndustryTypeID,
                    nameof(ComponentTemplateBlueprint.IndustryTypeID), data.IndustryTypes.ContainsKey);
                // A formula that names a tech which is not loaded throws when the template is first designed.
                AddMissing(errors, template, nameof(ComponentTemplateBlueprint), FormulaTechIds(template).ToList(),
                    nameof(ComponentTemplateBlueprint.Formulas), data.Techs.ContainsKey);
            }

            // What a tech unlocks, and a colony's starting items, go through FactionDataStore.Unlock, which skips an
            // unknown id without a word.
            bool unlockable(string id) => data.Techs.ContainsKey(id)
                || data.ComponentTemplates.ContainsKey(id)
                || data.Armor.ContainsKey(id)
                || data.CargoTypes.ContainsKey(id)
                || data.IndustryTypes.ContainsKey(id)
                || data.SolarCells.ContainsKey(id)
                || data.Minerals.ContainsKey(id)
                || data.ProcessedMaterials.ContainsKey(id);
            foreach (var tech in data.Techs.Values)
            {
                foreach (var level in tech.Unlocks ?? new Dictionary<int, List<string>>())
                    AddMissing(errors, tech, nameof(TechBlueprint), level.Value, nameof(TechBlueprint.Unlocks), unlockable);
            }
            foreach (var colony in data.Colonies.Values)
            {
                AddMissing(errors, colony, nameof(ColonyBlueprint), colony.StartingItems,
                    nameof(ColonyBlueprint.StartingItems), unlockable);
                AddMissing(errors, colony, nameof(ColonyBlueprint), colony.StartingResearchable,
                    nameof(ColonyBlueprint.StartingResearchable), data.Techs.ContainsKey);
            }

            // What a ground component is adjusted by, and what research does for it. An unknown one would do nothing, without a word.
            foreach (var part in data.GroundComponents.Values)
            {
                AddMissing(errors, part, nameof(GroundComponentBlueprint), part.Fitting,
                    nameof(GroundComponentBlueprint.Fitting), data.GroundKitTemplates.ContainsKey);
                AddMissing(errors, part, nameof(GroundComponentBlueprint), part.Techs.Select(t => t.Tech).ToList(),
                    nameof(GroundComponentBlueprint.Techs), data.Techs.ContainsKey);
                AddMissing(errors, part, nameof(GroundComponentBlueprint), part.Techs.Select(t => t.Property).ToList(),
                    nameof(GroundTechEffectBlueprint.Property), Pulsar4X.GroundCombat.GroundTech.Figures.Contains);
            }

            // The techs that ground kit is locked by. An unknown one, or a level that it does not have, would lock it for good.
            foreach (var (blueprint, field, tech, level) in Pulsar4X.GroundCombat.GroundTech.AllNeeds(data))
            {
                if (!data.Techs.TryGetValue(tech, out var needed))
                    errors.Add(new ModLoadError(blueprint.ModNamespace, blueprint.JsonFileName, blueprint.GetType().Name, blueprint.UniqueID, field, tech));
                else if (level < 1 || level > needed.MaxLevel)
                    errors.Add(new ModLoadError(blueprint.ModNamespace, blueprint.JsonFileName, blueprint.GetType().Name, blueprint.UniqueID, field, $"{tech} level {level}"));
            }
            foreach (var rules in data.GroundCombatRules.Values)
                AddMissing(errors, rules, rules.GetType().Name, rules.CustomHull.MaterialTechs.Keys.ToList(),
                    nameof(rules.CustomHull.MaterialTechs), rules.CustomHull.Materials.Contains);
            // An unknown good could never be paid.
            foreach (var rules in data.GroundCombatRules.Values.Where(r => r.Raising != null))
            {
                AddMissing(errors, rules, rules.GetType().Name, rules.Raising!.GoodsPerKg.Values.SelectMany(g => g.Keys).ToList(), nameof(rules.Raising.GoodsPerKg), isGood);
                AddMissing(errors, rules, rules.GetType().Name, rules.Raising.PlateGoodsPerKg.Values.SelectMany(g => g.Keys).ToList(), nameof(rules.Raising.PlateGoodsPerKg), isGood);
            }

            // An NPC company kit's installations are component designs; its cargo is goods.
            foreach (var kit in data.NpcCompanyKits.Values)
            {
                AddMissing(errors, kit, nameof(NpcCompanyKitBlueprint), kit.Installations?.Select(i => i.Id).ToList(),
                    nameof(NpcCompanyKitBlueprint.Installations), data.ComponentDesigns.ContainsKey);
                AddMissing(errors, kit, nameof(NpcCompanyKitBlueprint), kit.Cargo?.Select(i => i.Id).ToList(),
                    nameof(NpcCompanyKitBlueprint.Cargo),
                    isGood);
                // The engine picks and sizes a kit by its category; an unknown word would never be chosen.
                AddMissing(errors, kit, nameof(NpcCompanyKitBlueprint), kit.Category,
                    nameof(NpcCompanyKitBlueprint.Category),
                    category => NpcCompanyKitBlueprint.Categories.Contains(category, StringComparer.OrdinalIgnoreCase));
            }

            // Two goods (or cargo or industry types) that claim one engine role: the engine would use only one.
            errors.AddRange(CoreRoles.FindDuplicates(data));

            return errors;
        }

        /// <summary>
        /// Every id in <see cref="CoreIds.Required"/> that the store does not define (a cargo good, cargo type or industry
        /// type counts when an entry is tagged with it as a role, <see cref="CoreRoles"/>). The engine looks these up by id
        /// and carries on quietly without them, so a full mod load that lacks one should not start. Run on a store a
        /// new game is set up from (<see cref="Pulsar4X.Engine.GameSetup.Create"/>), not on the partial stores tests build.
        /// </summary>
        public static List<ModLoadError> FindMissingCoreIds(ModDataStore data)
        {
            var errors = new List<ModLoadError>();
            foreach (var (kind, name, role) in CoreIds.Required)
            {
                // A cargo good, cargo type or industry type may be renamed and tagged with the role (CoreRoles).
                string id = CoreRoles.Kinds.Contains(kind) ? CoreRoles.Id(data, kind, role) : role;
                bool loaded = kind switch
                {
                    CoreIdKind.CargoGood => data.Minerals.ContainsKey(id) || data.ProcessedMaterials.ContainsKey(id),
                    CoreIdKind.CargoType => data.CargoTypes.ContainsKey(id),
                    CoreIdKind.IndustryType => data.IndustryTypes.ContainsKey(id),
                    CoreIdKind.Tech => data.Techs.ContainsKey(id),
                    CoreIdKind.TechCategory => data.TechCategories.ContainsKey(id),
                    CoreIdKind.ComponentTemplate => data.ComponentTemplates.ContainsKey(id),
                    CoreIdKind.AtmosphericGas => data.AtmosphericGas.ContainsKey(id),
                    CoreIdKind.Armor => data.Armor.ContainsKey(id),
                    CoreIdKind.SystemGenSettings => data.SystemGenSettings.ContainsKey(id),
                    _ => true,
                };
                if (!loaded)
                    errors.Add(new ModLoadError("engine", "Pulsar4X.Api/CoreIds.cs", kind.ToString(), name, nameof(CoreIds.Required), id));
            }
            return errors;
        }

        static readonly Regex TechIdInFormula = new(@"Tech(?:Data|Level)\(\s*'([^']+)'\s*\)", RegexOptions.Compiled);

        /// <summary>The literal tech ids in a template's formulas, e.g. 'tech-rail-launchers' in TechData('tech-rail-launchers').</summary>
        static IEnumerable<string> FormulaTechIds(ComponentTemplateBlueprint template)
        {
            var formulas = new List<string?>();
            formulas.AddRange(template.Formulas?.Values ?? Enumerable.Empty<string>());
            formulas.AddRange(template.ResourceCost?.Values ?? Enumerable.Empty<string>());
            foreach (var property in template.Properties ?? new List<ComponentTemplatePropertyBlueprint>())
            {
                formulas.Add(property.PropertyFormula);
                formulas.Add(property.DescriptionFormula);
                formulas.Add(property.GuiIsEnabledFormula);
                formulas.Add(property.MaxFormula);
                formulas.Add(property.MinFormula);
                formulas.Add(property.StepFormula);
                formulas.Add(property.MaxRangeFormula);
                formulas.Add(property.LinkedFormula);
                formulas.AddRange(property.DataDict?.Values ?? Enumerable.Empty<string>());
            }
            return formulas.Where(f => !string.IsNullOrEmpty(f))
                .SelectMany(f => TechIdInFormula.Matches(f!).Select(m => m.Groups[1].Value))
                .Distinct();
        }

        /// <summary>
        /// The entry named <paramref name="preferredId"/>, else the entry with the lowest id (ordinal), else null. For a
        /// default the code would like by id (an armour, the system generation settings) that a mod may rename or omit.
        /// </summary>
        public static T? PreferredOrFirst<T>(IEnumerable<KeyValuePair<string, T>> entries, string preferredId) where T : class
        {
            T? lowest = null;
            string? lowestId = null;
            foreach (var (id, value) in entries)
            {
                if (id == preferredId && value != null)
                    return value;
                if (value != null && (lowestId == null || string.CompareOrdinal(id, lowestId) < 0))
                {
                    lowest = value;
                    lowestId = id;
                }
            }
            return lowest;
        }

        private static void AddMissing(
            List<ModLoadError> errors,
            Blueprint blueprint,
            string objectType,
            string? id,
            string field,
            Func<string, bool> isLoaded)
        {
            if (!string.IsNullOrEmpty(id) && !isLoaded(id))
                errors.Add(new ModLoadError(blueprint.ModNamespace, blueprint.JsonFileName, objectType, blueprint.UniqueID, field, id));
        }

        private static void AddMissing(
            List<ModLoadError> errors,
            Blueprint blueprint,
            string objectType,
            List<string>? ids,
            string field,
            Func<string, bool> isLoaded)
        {
            foreach (var id in ids ?? new List<string>())
            {
                if (!isLoaded(id))
                    errors.Add(new ModLoadError(blueprint.ModNamespace, blueprint.JsonFileName, objectType, blueprint.UniqueID, field, id));
            }
        }
    }
}
