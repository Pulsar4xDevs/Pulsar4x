using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Client.Host;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.Client;

/// <summary>Maps the engine's loaded <see cref="ModDataStore"/> tech blueprints into a <see cref="TechTreeInput"/>.</summary>
public static class TechTreeData
{
    static readonly Regex TechRefRegex = new(@"Tech(?:Data|Level)\(\s*'([^']+)'\s*\)", RegexOptions.Compiled);

    /// <summary>Short curated list for techs read directly in engine C# code rather than template formulas.</summary>
    static readonly Dictionary<string, (string Target, string Summary)[]> EngineOnlyEffects = new(StringComparer.Ordinal)
    {
        ["tech-colony-automation"] = new[] { ("Colony industry", "L1: administrator fills vacant industry seat; L2+: automates routine orders") },
        ["tech-life-support-efficiency"] = new[] { ("Colony life support (WaterSector)", "Reduces water & life-support loss per level") },
        ["tech-composite-materials"] = new[] { ("Drop pods (DropPods)", "Reduces drop-pod shell mass") },
        ["tech-conventional-engine-exhaust-velocity"] = new[] { ("Drop pods (DropPods)", "Reduces airless landing rocket mass") },
        ["tech-conventional-engine-fuel-consumption"] = new[] { ("Drop pods (DropPods)", "Reduces airless landing propellant") },
        ["tech-spice-harvesting"] = new[] { ("Arrakis spice", "Unlocks spice market trading and harvesting") },
    };

    public static TechTreeInput From(ModDataStore store)
    {
        var categories = store.TechCategories ?? new Dictionary<string, TechCategoryBlueprint>();
        var techMap = store.Techs ?? new Dictionary<string, TechBlueprint>();
        var effectsByTech = CollectEffects(store, techMap);

        var techs = new List<TechTreeSpec>();
        foreach (var tech in techMap.Values)
        {
            if (tech == null || string.IsNullOrEmpty(tech.UniqueID))
                continue;
            string categoryId = tech.Category ?? "";
            string categoryName = categories.TryGetValue(categoryId, out var category) && !string.IsNullOrEmpty(category.Name)
                ? category.Name
                : categoryId;
            effectsByTech.TryGetValue(tech.UniqueID, out var effects);
            techs.Add(new TechTreeSpec(
                tech.UniqueID,
                string.IsNullOrEmpty(tech.Name) ? tech.UniqueID : tech.Name,
                tech.Description ?? "",
                categoryId,
                categoryName,
                tech.CostFormula ?? "",
                tech.MaxLevel,
                Flatten(tech.Unlocks),
                tech.Themes ?? new List<string>(),
                effects ?? (IReadOnlyList<TechTreeEffect>)Array.Empty<TechTreeEffect>()));
        }

        var unlockables = new List<TechTreeUnlockable>();
        Add(unlockables, store.ComponentTemplates, "component", t => t.Name);
        Add(unlockables, store.Armor, "armor", a => string.IsNullOrEmpty(a.ResourceID) ? a.UniqueID : a.ResourceID);
        Add(unlockables, store.CargoTypes, "cargo-type", c => c.Name);
        Add(unlockables, store.IndustryTypes, "industry-type", i => i.Name);
        Add(unlockables, store.SolarCells, "solar-cell", c => c.Name);
        Add(unlockables, store.Minerals, "mineral", m => m.Name);
        Add(unlockables, store.ProcessedMaterials, "material", m => m.Name);
        return new TechTreeInput(techs, unlockables);
    }

    static Dictionary<string, List<TechTreeEffect>> CollectEffects(ModDataStore store, Dictionary<string, TechBlueprint> techMap)
    {
        var map = new Dictionary<string, List<TechTreeEffect>>(StringComparer.Ordinal);
        void AddEffect(string techId, string target, string summary, string source)
        {
            if (string.IsNullOrWhiteSpace(techId)) return;
            if (!map.TryGetValue(techId, out var list))
                map[techId] = list = new List<TechTreeEffect>();
            if (!list.Any(e => e.Target == target && e.Summary == summary && e.Source == source))
                list.Add(new TechTreeEffect(target, summary, source));
        }

        // 1. Component templates: scan Formulas, ResourceCost, and Properties for TechData('...') / TechLevel('...').
        if (store.ComponentTemplates != null)
        {
            foreach (var tmpl in store.ComponentTemplates.Values.OrderBy(t => t.Name ?? t.UniqueID, StringComparer.Ordinal))
            {
                if (tmpl == null) continue;
                string target = string.IsNullOrEmpty(tmpl.Name) ? tmpl.UniqueID : tmpl.Name;
                if (tmpl.Formulas != null)
                {
                    foreach (var (propName, formula) in tmpl.Formulas)
                        ScanFormula(formula, propName, target, techMap, AddEffect);
                }
                if (tmpl.ResourceCost != null)
                {
                    foreach (var (resId, formula) in tmpl.ResourceCost)
                        ScanFormula(formula, $"Resource {resId}", target, techMap, AddEffect);
                }
                if (tmpl.Properties != null)
                {
                    foreach (var prop in tmpl.Properties)
                    {
                        if (prop == null) continue;
                        string pname = string.IsNullOrEmpty(prop.Name) ? "Property" : prop.Name;
                        ScanFormula(prop.PropertyFormula, pname, target, techMap, AddEffect);
                        ScanFormula(prop.MaxFormula, $"Max {pname}", target, techMap, AddEffect);
                        ScanFormula(prop.MinFormula, $"Min {pname}", target, techMap, AddEffect);
                        ScanFormula(prop.StepFormula, $"Step {pname}", target, techMap, AddEffect);
                        ScanFormula(prop.GuiIsEnabledFormula, $"Opens {pname}", target, techMap, AddEffect);
                    }
                }
            }
        }

        // 2. Ground kit templates: NeedsTech, property Gates, and Component.Techs.
        if (store.GroundKitTemplates != null)
        {
            foreach (var kit in store.GroundKitTemplates.Values.OrderBy(k => k.Name ?? k.UniqueID, StringComparer.Ordinal))
            {
                if (kit == null) continue;
                string target = string.IsNullOrEmpty(kit.Name) ? kit.UniqueID : kit.Name;
                if (!string.IsNullOrEmpty(kit.NeedsTech))
                {
                    int lvl = Math.Max(1, kit.NeedsTechLevel);
                    AddEffect(kit.NeedsTech, target, lvl > 1 ? $"Unlocks kit template (level {lvl})" : "Unlocks kit template", "ground-kit");
                }
                if (kit.Properties != null)
                {
                    foreach (var prop in kit.Properties)
                    {
                        if (prop?.Gates == null) continue;
                        foreach (var gate in prop.Gates)
                        {
                            if (string.IsNullOrEmpty(gate.NeedsTech)) continue;
                            int lvl = Math.Max(1, gate.NeedsTechLevel);
                            string cond = gate.Option is { } opt && prop.Options != null && opt >= 0 && opt < prop.Options.Count
                                ? $"{prop.Name} = {prop.Options[opt]}"
                                : prop.Toggle ? prop.Name
                                : FormattableString.Invariant($"{prop.Name} > {gate.Over:0.##} {prop.Unit}").Trim();
                            AddEffect(gate.NeedsTech, target, $"Gate: {cond} (level {lvl})", "ground-kit");
                        }
                    }
                }
                if (kit.Limits != null)
                    foreach (var limit in kit.Limits)
                        AddEffect(limit.NeedsTech, target, FormattableString.Invariant($"Gate: {limit.Name} > {limit.Over:0.##} {limit.Unit} (level {Math.Max(1, limit.NeedsTechLevel)})"), "ground-kit");
                if (kit.Component != null && kit.Component["Techs"] is JArray kitTechs)
                {
                    foreach (var entry in kitTechs.OfType<JObject>())
                    {
                        string tid = entry.Value<string>("Tech") ?? "";
                        string prop = entry.Value<string>("Property") ?? "";
                        double per = entry.Value<double?>("PerLevel") ?? 0;
                        if (!string.IsNullOrEmpty(tid) && !string.IsNullOrEmpty(prop))
                            AddEffect(tid, target, FormattableString.Invariant($"{prop} +{per * 100:0.#}% per level"), "ground-kit");
                    }
                }
            }
        }

        // 3. Ground components: Techs entries and NeedsTech.
        if (store.GroundComponents != null)
        {
            foreach (var part in store.GroundComponents.Values.OrderBy(p => p.Name ?? p.UniqueID, StringComparer.Ordinal))
            {
                if (part == null) continue;
                string target = string.IsNullOrEmpty(part.Name) ? part.UniqueID : part.Name;
                if (!string.IsNullOrEmpty(part.NeedsTech))
                {
                    int lvl = Math.Max(1, part.NeedsTechLevel);
                    AddEffect(part.NeedsTech, target, lvl > 1 ? $"Requires level {lvl}" : "Unlocks component", "ground-component");
                }
                if (part.Techs != null)
                {
                    foreach (var t in part.Techs)
                    {
                        if (string.IsNullOrEmpty(t.Tech)) continue;
                        AddEffect(t.Tech, target, FormattableString.Invariant($"{t.Property} +{t.PerLevel * 100:0.#}% per level"), "ground-component");
                    }
                }
            }
        }

        // 4. Ground combat rules: CustomHull material techs.
        if (store.GroundCombatRules != null)
        {
            foreach (var rules in store.GroundCombatRules.Values)
            {
                if (rules?.CustomHull?.MaterialTechs == null) continue;
                foreach (var (mat, tid) in rules.CustomHull.MaterialTechs)
                    AddEffect(tid, $"Custom hull ({mat})", "Unlocks hull material", "ground-kit");
            }
        }

        // 5. Curated engine-only effects.
        foreach (var (tid, entries) in EngineOnlyEffects)
        {
            foreach (var (target, summary) in entries)
                AddEffect(tid, target, summary, "engine");
        }

        return map;
    }

    static void ScanFormula(
        string? formula,
        string propertyName,
        string targetName,
        Dictionary<string, TechBlueprint> techMap,
        Action<string, string, string, string> addEffect)
    {
        if (string.IsNullOrWhiteSpace(formula))
            return;
        foreach (Match m in TechRefRegex.Matches(formula))
        {
            string techId = m.Groups[1].Value;
            string summary = DescribeFormulaEffect(propertyName, formula, techId, techMap);
            addEffect(techId, targetName, summary, "component");
        }
    }

    static string DescribeFormulaEffect(string propertyName, string formula, string techId, Dictionary<string, TechBlueprint> techMap)
    {
        bool inverted = Regex.IsMatch(formula, @"/\s*TechData\(\s*'" + Regex.Escape(techId) + @"'\s*\)");
        if (techMap.TryGetValue(techId, out var bp) && !string.IsNullOrWhiteSpace(bp.DataFormula))
        {
            double? v0 = EvaluateData(bp.DataFormula, 0);
            double? v1 = EvaluateData(bp.DataFormula, 1);
            if (v0.HasValue && v1.HasValue && Math.Abs(v1.Value - v0.Value) > 1e-9)
            {
                double delta = v1.Value - v0.Value;
                if (Math.Abs(v0.Value) > 1e-9 && Math.Abs(v0.Value - 1.0) < 0.25 && Math.Abs(delta) < 0.5)
                {
                    // Multiplicative factor around 1.0 (e.g. 1 - 0.02*Level or 1 + 0.1*Level).
                    double pct = (inverted ? -delta : delta) / Math.Abs(v0.Value) * 100.0;
                    string sign = pct >= 0 ? "+" : "";
                    return FormattableString.Invariant($"{propertyName} {sign}{pct:0.#}% per level");
                }
                double signedDelta = inverted ? -delta : delta;
                string dSign = signedDelta >= 0 ? "+" : "";
                return FormattableString.Invariant($"{propertyName} {dSign}{signedDelta:0.##} per level");
            }
        }
        return $"{propertyName} (reads tech)";
    }

    static double? EvaluateData(string dataFormula, int level)
    {
        try
        {
            var tech = new Tech { DataFormula = dataFormula, Level = level };
            return tech.TechDataFormula();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Prefer the current game's loaded data. If no game is running, load the enabled mods
    /// (or every available mod) so the visualiser still works as a tuning tool.
    /// </summary>
    public static (TechTreeInput? Input, string Source) Load()
    {
        var (store, source) = LoadStore();
        return (store == null ? null : From(store), source);
    }

    /// <summary>The data behind <see cref="Load"/>, and where it came from; null with no mods.</summary>
    internal static (ModDataStore? Store, string Source) LoadStore()
    {
        var store = GameLifecycle.Instance?.Game?.StartingGameData;
        if (store != null)
            return (store, "current game");

        if (ModsState.AvailableMods.Count == 0)
            return (null, "no mods");

        var enabled = ModsState.AvailableMods
            .Where(m => ModsState.IsModEnabled.TryGetValue(m.Mod.Namespace, out bool on) && on)
            .Select(m => m.Path)
            .ToList();
        if (enabled.Count == 0)
            enabled = ModsState.AvailableMods.Select(m => m.Path).ToList();

        return (GameLifecycle.LoadModStore(enabled, ModsState.AvailableMods.Select(m => m.Path)), "enabled mods");
    }

    /// <summary>
    /// Evaluates a tech CostFormula the same way <see cref="Tech.TechCostFormula"/> does:
    /// NCalc with the parameter Level. Returns null when the formula cannot be evaluated.
    /// </summary>
    public static long? EvaluateCost(string formula, int formulaLevel)
    {
        if (string.IsNullOrWhiteSpace(formula))
            return null;
        try
        {
            var tech = new Tech { CostFormula = formula, Level = formulaLevel };
            int value = tech.TechCostFormula();
            return value < 0 ? 0 : value;
        }
        catch
        {
            return null;
        }
    }

    static IReadOnlyList<TechTreeUnlock> Flatten(Dictionary<int, List<string>>? unlocks)
    {
        var list = new List<TechTreeUnlock>();
        if (unlocks == null)
            return list;
        foreach (var kv in unlocks.OrderBy(k => k.Key))
        {
            if (kv.Value == null)
                continue;
            foreach (var id in kv.Value)
            {
                if (!string.IsNullOrEmpty(id))
                    list.Add(new TechTreeUnlock(kv.Key, id));
            }
        }
        return list;
    }

    static void Add<T>(List<TechTreeUnlockable> list, Dictionary<string, T>? source, string kind, Func<T, string?> name)
        where T : Blueprint
    {
        if (source == null)
            return;
        foreach (var kv in source)
        {
            if (string.IsNullOrEmpty(kv.Key) || kv.Value == null)
                continue;
            string label = name(kv.Value) ?? kv.Key;
            list.Add(new TechTreeUnlockable(kv.Key, string.IsNullOrEmpty(label) ? kv.Key : label, kind));
        }
    }
}
