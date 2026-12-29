using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// For saves and faction profiles from before fuel tanks and power supplies were parts of their own: the engine of a ground vehicle had them in it. It becomes the bare engine, and its
/// designs get the tank and the power supply as components, so that they weigh, measure and reach as much as before.
/// </summary>
internal static class GroundTankSplit
{
    const string Tank = "fuel-tank", Supply = "power-supply", WithTank = "with-tank-";

    /// <summary>What was set on an engine then and is set on its tank or its power supply now. An engine keeps them in its <see cref="GroundComponentBlueprint.TemplateValues"/>, for old designs to come.</summary>
    static readonly string[] _moved = { "Fuel", "FuelKg", "OwnOxygen", "Source" };

    /// <summary>It has its fuel or its power supply in it, and is not one that was left so for good.</summary>
    static bool IsWhole(GroundComponentBlueprint part) => GroundPropulsion.OfTheGround(part) && !part.UniqueID.StartsWith(WithTank, StringComparison.Ordinal) && (part.FuelKg > 0 || part.NeedsKw <= 0 && GroundPropulsion.DriveOf(part) == GroundDrive.Electric);

    /// <summary>Converts the engines and designs of a save.</summary>
    /// <param name="current">What its mods have now.</param>
    internal static void AfterLoad(ModDataStore data, ModLoader.UnlockableData current)
    {
        var rules = data.GroundCombatRules[CoreIds.GroundCombatRules];
        if (current.GroundCombatRules.TryGetValue(CoreIds.GroundCombatRules, out var now))
        {
            if (now.LostAtDamage.TryGetValue(GroundPartRole.Fuel, out double lost))
                rules.LostAtDamage.TryAdd(GroundPartRole.Fuel, lost);
            if (rules.Raising != null && now.Raising != null)
                foreach (var kind in new[] { GroundComponentKind.FuelTank, GroundComponentKind.PowerSupply })
                    if (now.Raising.GoodsPerKg.TryGetValue(kind, out var goods))
                        rules.Raising.GoodsPerKg.TryAdd(kind, goods);
        }
        var whole = data.GroundComponents.Values.Where(IsWhole).ToDictionary(p => p.UniqueID);
        if (whole.Count == 0 || !data.GroundComponents.ContainsKey(Tank) || !data.GroundComponents.ContainsKey(Supply))
            return;
        var having = data.GroundDesigns.Values.Where(d => d.Components.Any(whole.ContainsKey)).ToList();
        var fit = having.Where(d => GroundDesigner.Problem(d, 1, data) == null).ToHashSet();
        // One from before parts were adjusted has places for just the parts that it has: it keeps the engine as it was.
        var kept = new Dictionary<string, GroundComponentBlueprint>();
        foreach (var design in having.Where(d => d.Fittings == null))
        {
            foreach (string id in design.Components.Where(whole.ContainsKey).Distinct())
            {
                var before = whole[id].Copy();
                (before.UniqueID, before.Name, before.Superseded) = (WithTank + id, before.Name + " with its tank", true);
                kept[before.UniqueID] = before;
            }
            string Renamed(string id) => whole.ContainsKey(id) ? WithTank + id : id;
            GroundCustomHullSpec? Moved(GroundCustomHullSpec? spec) => spec == null ? null : spec with { Places = spec.Places.Select(p => p with { Component = Renamed(p.Component) }).ToList() };
            design.Components = design.Components.Select(Renamed).ToList();
            if (design.SizesBefore != null)
                design.SizesBefore = design.SizesBefore.ToDictionary(s => Renamed(s.Key), s => s.Value);
            if (design.CustomHull is { } hull)
                (hull.Spec, hull.Asked) = (Moved(hull.Spec)!, Moved(hull.Asked));
        }
        var engineOf = new Dictionary<GroundDesignBlueprint, string>();
        foreach (var design in having.Where(d => d.Fittings != null))
        {
            engineOf[design] = design.Components.First(whole.ContainsKey);
            (design.Components, design.Fittings) = WithTanks(design.Components, design.Fittings!, data);
        }

        foreach (var part in whole.Values)
            Split(part);
        foreach (var part in kept.Values)
            data.GroundComponents[part.UniqueID] = part;
        foreach (var (id, template) in current.GroundKitTemplates)
            if (template.Kind == GroundKitTemplateBlueprint.EngineKind && template.Properties.All(p => p.Id != "FuelKg") && data.GroundKitTemplates.TryGetValue(id, out var had) && had.Properties.Any(p => p.Id == "FuelKg"))
                data.GroundKitTemplates[id] = template;
        GroundFittings.Forget();
        foreach (var (design, engine) in engineOf)
            data.GroundDesigns[design.UniqueID] = GroundDesigner.WithChangedPart(design, engine, fit.Contains(design), data);
    }

    /// <summary>
    /// The components of a design whose engines had their tanks in them, with a tank for each of those and a power supply for each electric drive, and what is set on them. One that has a tank
    /// or a power supply is as it was. All tanks of a design are alike: two engines with other tanks each get half of what both had.
    /// </summary>
    internal static (List<string> Components, Dictionary<string, Dictionary<string, double>> Fittings) WithTanks(IReadOnlyCollection<string> components, IReadOnlyDictionary<string, Dictionary<string, double>> fittings, ModDataStore data)
    {
        var parts = components.Select(c => data.GroundComponents.GetValueOrDefault(c)).OfType<GroundComponentBlueprint>().ToList();
        var renewed = components.ToList();
        var set = fittings.ToDictionary(f => f.Key, f => new Dictionary<string, double>(f.Value));
        var engines = parts.Where(GroundPropulsion.OfTheGround).ToList();
        if (engines.Count == 0 || parts.Any(p => p.Kind is GroundComponentKind.FuelTank or GroundComponentKind.PowerSupply) || !data.GroundComponents.TryGetValue(Tank, out var tank) || !data.GroundComponents.ContainsKey(Supply))
            return (renewed, set);
        double Of(GroundComponentBlueprint engine, string property, double otherwise) => set.GetValueOrDefault(engine.UniqueID)?.TryGetValue(property, out double value) == true ? value : engine.TemplateValues.GetValueOrDefault(property, otherwise);

        var electric = engines.Where(e => GroundPropulsion.DriveOf(e) == GroundDrive.Electric).ToList();
        if (electric.Count > 0)
        {
            renewed.AddRange(Enumerable.Repeat(Supply, electric.Count));
            set[Supply] = new() { ["Source"] = Of(electric[0], "Source", 0), ["PowerKw"] = Of(electric[0], "PowerKw", 200), ["Casing"] = Of(electric[0], "Casing", 1) };
        }
        var burning = engines.Where(e => !electric.Contains(e) || Of(e, "Source", 0) == 0).ToList();
        if (burning.Count > 0)
        {
            renewed.AddRange(Enumerable.Repeat(Tank, burning.Count));
            double oxygen = Of(burning[0], "OwnOxygen", 0);
            set[Tank] = GroundTankShape.Holding(burning.Average(e => Of(e, "FuelKg", e.FuelKg > 0 ? e.FuelKg : tank.FuelKg)), oxygen != 0);
            (set[Tank]["OwnOxygen"], set[Tank]["ForOthers"]) = (oxygen, 0);
        }
        foreach (var engine in engines)
            foreach (string property in _moved)
                set.GetValueOrDefault(engine.UniqueID)?.Remove(property);
        return (GroundDesigner.Ordered("", renewed, data), set.Where(f => f.Value.Count > 0).ToDictionary(f => f.Key, f => f.Value));
    }

    /// <summary>What an engine of a profile was made with then, for the designs with it (<see cref="WithTanks"/>).</summary>
    internal static void Remember(GroundComponentBlueprint engine, IReadOnlyDictionary<string, double> values)
    {
        if (GroundPropulsion.OfTheGround(engine))
            foreach (string property in _moved.Where(values.ContainsKey))
                engine.TemplateValues.TryAdd(property, values[property]);
    }

    /// <summary>Takes the tank, and the power supply of an electric drive, out of an engine: their weight and room, by the formulas that they are made by, and what they made it burn.</summary>
    static void Split(GroundComponentBlueprint part)
    {
        double Value(string property, double otherwise = 0) => part.TemplateValues.GetValueOrDefault(property, otherwise);
        bool petrol = Value("Fuel") == 1, oxygen = Value("OwnOxygen") != 0, electric = GroundPropulsion.DriveOf(part) == GroundDrive.Electric;
        double kg = part.FuelKg * (oxygen ? 1.15 : 1.05), m3 = 1.1 * part.FuelKg / (oxygen ? 1000 : petrol ? 750 : 840), kw = Value("PowerKw"), casing = Value("Casing", 1);
        if (electric)
        {
            bool reactor = Value("Source") == 1;
            kg += (reactor ? 3450 + 4.2 * kw : 50 + 2 * kw) * (1 + 0.4 * (casing - 1));
            m3 += reactor ? 0.88 + 0.0012 * kw : 0.03 + 0.0019 * kw;
            (part.NeedsKw, part.FuelKgPerKm, part.NeedsOxygenKPa) = (kw, 0, 0);
        }
        else
        {
            part.FuelKgPerKm = Math.Round(part.FuelKgPerKm / (petrol ? 0.3 / 0.23 : 1) / (oxygen ? 4.4 : 1), 3);
            // The oxygen is in the tank now.
            if (oxygen)
                part.NeedsOxygenKPa = 8;
        }
        double had = part.SizeM.Aggregate(1.0, (all, m) => all * m), share = had <= 0 ? 1 : Math.Pow(Math.Max(0.05, (had - m3) / had), 1.0 / 3);
        part.SizeM = part.SizeM.Select(m => Math.Round(m * share, 2)).ToArray();
        part.MassKg = Math.Round(Math.Max(0.05 * part.MassKg, part.MassKg - kg), 1);
        part.TemplateValues.TryAdd("FuelKg", part.FuelKg);
        part.FuelKg = 0;
    }
}
