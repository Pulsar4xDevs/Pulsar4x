using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The components of a design as they are on it: adjusted as its player set them (<see cref="GroundDesignBlueprint.Fittings"/>), by the
/// <see cref="GroundComponentBlueprint.Fitting"/> of each, and those that come in pairs with one on each side. Everything that asks what a unit is
/// made of asks here; the components of the game data are what is on the list to pick from.
/// </summary>
internal static class GroundFittings
{
    /// <summary>What was made of a component, so that the same settings give the very same one: duel tables are kept by it. Forgotten with the component, and when the game data change.</summary>
    static readonly ConditionalWeakTable<GroundComponentBlueprint, Dictionary<string, GroundComponentBlueprint>> _made = new();

    static readonly JsonSerializer _overlay = JsonSerializer.Create(new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });

    static readonly PropertyInfo[] _figures = typeof(GroundComponentBlueprint).GetProperties().Where(p => p.PropertyType == typeof(double) || p.PropertyType == typeof(int)).ToArray();

    /// <summary>The template by which a component is adjusted, or null. An engine goes by the one that it was made from, also in a game from before engines were adjusted on the unit.</summary>
    public static GroundKitTemplateBlueprint? TemplateOf(GroundComponentBlueprint part, ModDataStore data)
        => data.GroundKitTemplates.GetValueOrDefault(part.Fitting != "" ? part.Fitting : part.Kind == GroundComponentKind.Engine ? part.Template : "");

    /// <summary>What is set for a property on the unit; when nothing is, what the component comes with: an engine has values of its own.</summary>
    internal static double ValueOf(GroundComponentBlueprint part, GroundKitPropertyBlueprint property, IReadOnlyDictionary<string, double>? values)
        => GroundKitDesigner.ValueOf(property, values?.ContainsKey(property.Id) == true ? values : part.TemplateValues);

    static bool AsItComes(GroundComponentBlueprint part, GroundKitPropertyBlueprint property, IReadOnlyDictionary<string, double>? values) => ValueOf(part, property, values) == ValueOf(part, property, null);

    /// <summary>What is set for one of a component: its own value where it has one (<see cref="GroundKitPropertyBlueprint.Each"/>), and else that of all.</summary>
    /// <param name="number">Which of them, from 1.</param>
    static IReadOnlyDictionary<string, double>? ValuesOf(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double>? values, int number)
    {
        if (values == null || !template.Properties.Any(p => p.Each && values.ContainsKey(GroundDesignSpec.OwnKey(p.Id, number))))
            return values;
        var its = new Dictionary<string, double>(values);
        foreach (var property in template.Properties.Where(p => p.Each))
            if (values.TryGetValue(GroundDesignSpec.OwnKey(property.Id, number), out double own))
                its[property.Id] = own;
        return its;
    }

    /// <summary>What is set for each of so many of a component. Only once when they cannot differ.</summary>
    internal static List<IReadOnlyDictionary<string, double>?> ValuesOfEach(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double>? values, int count)
        => Enumerable.Range(1, template.Properties.Any(p => p.Each) ? Math.Max(1, count) : 1).Select(n => ValuesOf(template, values, n)).ToList();

    /// <summary>All components of a design as they are on it, without its own hull. What the data do not have is left out.</summary>
    public static IEnumerable<GroundComponentBlueprint> GearIn(this GroundDesignBlueprint design, ModDataStore data)
    {
        if (design.Fittings is not { } fittings)
            return design.Components.Where(data.GroundComponents.ContainsKey).Select(c => AsBefore(data.GroundComponents[c], design));
        var parts = new List<GroundComponentBlueprint>();
        var paired = new HashSet<string>();
        var numbers = new Dictionary<string, int>();
        foreach (string id in design.Components)
        {
            if (!data.GroundComponents.TryGetValue(id, out var part))
                continue;
            part = AsBefore(part, design);
            if (TemplateOf(part, data) is not { } template)
            {
                parts.Add(part);
                continue;
            }
            var values = fittings.GetValueOrDefault(id);
            if (template.Pair == null)
                parts.Add(Fitted(part, template, 1, ValuesOf(template, values, numbers[id] = numbers.GetValueOrDefault(id) + 1)));
            else if (template.Pair.Each)
                parts.AddRange(Enumerable.Repeat(Fitted(part, template, 1, values), 2));
            else if (paired.Add(id))
                parts.AddRange(Enumerable.Repeat(Fitted(part, template, Within(template.Pair, design.Components.Count(c => c == id)), values), 2));
        }
        return parts;
    }

    /// <summary>The components of a design, its own hull with them.</summary>
    public static IEnumerable<GroundComponentBlueprint> PartsIn(this GroundDesignBlueprint design, ModDataStore data) => design.GearIn(data).WithHullOf(design);

    /// <summary>With the size that it had when the design was made (<see cref="GroundDesignBlueprint.SizesBefore"/>).</summary>
    static GroundComponentBlueprint AsBefore(GroundComponentBlueprint part, GroundDesignBlueprint design)
    {
        if (design.SizesBefore?.GetValueOrDefault(part.UniqueID) is not { } size)
            return part;
        string key = "size;" + string.Join(';', size.Select(m => m.ToString("R", CultureInfo.InvariantCulture)));
        var made = _made.GetOrCreateValue(part);
        lock (made)
        {
            if (made.TryGetValue(key, out var known))
                return known;
            var before = part.Copy();
            before.SizeM = size;
            return made[key] = before;
        }
    }

    static int Within(GroundKitPairBlueprint pair, int count) => Math.Clamp(count, pair.Least, pair.Most);

    static GroundComponentBlueprint Fitted(GroundComponentBlueprint part, GroundKitTemplateBlueprint template, int count, IReadOnlyDictionary<string, double>? values)
    {
        // As it comes.
        if (template.Pair is null or { Each: true } && template.Properties.All(p => AsItComes(part, p, values)))
            return part;
        string key = string.Join(';', template.Properties.Select(p => ValueOf(part, p, values).ToString("R", CultureInfo.InvariantCulture))
            .Prepend(count.ToString(CultureInfo.InvariantCulture)).Prepend(template.UniqueID));
        var made = _made.GetOrCreateValue(part);
        lock (made)
        {
            if (made.TryGetValue(key, out var known))
                return known;
            var fitted = part.Copy();
            using (var figures = FormulasOf(part, template, count, values).Filled(template.Component).CreateReader())
                _overlay.Populate(figures, fitted);
            if (part.Kind == GroundComponentKind.Engine)
                InProportion(part, template, fitted, values);
            if (fitted.LayerShare != part.LayerShare)
                fitted.Layers = part.Layers.Select(l => new GroundLayerBlueprint { Zones = l.Zones, Area = l.Area, Material = l.Material, ThicknessMm = l.ThicknessMm * fitted.LayerShare, GapMm = l.GapMm }).ToList();
            return made[key] = fitted;
        }
    }

    /// <summary>
    /// An engine has just got the figures that its template gives for what is set. One of the game data has figures of its own, near to those of the template for its values:
    /// it keeps the difference, so that a little more of something never makes it another engine. One that a player designed has the template's to begin with.
    /// </summary>
    static void InProportion(GroundComponentBlueprint part, GroundKitTemplateBlueprint template, GroundComponentBlueprint fitted, IReadOnlyDictionary<string, double>? values)
    {
        var plain = part.Copy();
        using (var figures = FormulasOf(part, template, 1, null).Filled(template.Component).CreateReader())
            _overlay.Populate(figures, plain);
        static double Of(double own, double before, double now, int digits) => Math.Round(before > 0 ? own * now / before : now, digits);
        (fitted.MassKg, fitted.HitPoints) = (Of(part.MassKg, plain.MassKg, fitted.MassKg, 1), Of(part.HitPoints, plain.HitPoints, fitted.HitPoints, 0));
        (fitted.FuelKg, fitted.FuelKgPerKm) = (Of(part.FuelKg, plain.FuelKg, fitted.FuelKg, 0), Of(part.FuelKgPerKm, plain.FuelKgPerKm, fitted.FuelKgPerKm, 3));
        fitted.SizeM = part.SizeM.Select((m, i) => Of(m, plain.SizeM[i], fitted.SizeM[i], 2)).ToArray();
        // One that sets no limit gets the template's, and one that needs no oxygen goes on without.
        fitted.HaulsKg = Of(part.HaulsKg, part.HaulsKg > 0 ? plain.HaulsKg : 0, fitted.HaulsKg, 0);
        fitted.NeedsOxygenKPa = Of(part.NeedsOxygenKPa, plain.NeedsOxygenKPa, fitted.NeedsOxygenKPa, 1);
        fitted.TemplateValues = template.Properties.ToDictionary(p => p.Id, p => ValueOf(part, p, values));
    }

    /// <summary>The formulas of a fitting, which know the figures of the component as it comes: BaseMassKg and so on, and BaseLengthM, BaseWidthM and BaseHeightM.</summary>
    static GroundKitDesigner.Formulas FormulasOf(GroundComponentBlueprint part, GroundKitTemplateBlueprint template, int count, IReadOnlyDictionary<string, double>? values)
    {
        var known = template.Properties.ToDictionary(p => p.Id, p => ValueOf(part, p, values));
        known["Count"] = count;
        foreach (var figure in _figures)
            known["Base" + figure.Name] = Convert.ToDouble(figure.GetValue(part), CultureInfo.InvariantCulture);
        (known["BaseLengthM"], known["BaseWidthM"], known["BaseHeightM"]) = (part.SizeM[0], part.SizeM[1], part.SizeM[2]);
        return new GroundKitDesigner.Formulas(template, known, part.Name);
    }

    /// <summary>Why a component cannot be as a design has it, or null.</summary>
    public static string? Problem(GroundDesignBlueprint design, ModDataStore data)
    {
        if (design.Fittings is not { } fittings)
            return null;
        foreach (string id in design.Components.Distinct())
        {
            if (!data.GroundComponents.TryGetValue(id, out var part) || TemplateOf(part, data) is not { } template)
                continue;
            int count = design.Components.Count(c => c == id);
            if ((template.Pair?.Most ?? template.Most) is { } most && count > most)
                return $"There can be at most {most} of {part.Name}.";
            foreach (var values in ValuesOfEach(template, fittings.GetValueOrDefault(id), count))
            {
                var formulas = FormulasOf(part, template, count, values);
                if (template.Checks.FirstOrDefault(c => formulas.Holds(c.When)) is { } wrong)
                    return formulas.Text(wrong.Text);
            }
        }
        return null;
    }

    /// <summary>What the player is told of a component as a design has it: what there is of a pair, and the texts of its fitting.</summary>
    public static (string Text, List<GroundStatView> Facts) Told(GroundComponentBlueprint part, int count, IReadOnlyDictionary<string, double>? values, ModDataStore data)
    {
        if (TemplateOf(part, data) is not { } template)
            return ("", new());
        // The figures that an engine really has, by the names that all engines have them under.
        if (part.Kind == GroundComponentKind.Engine)
        {
            var power = FormulasOf(part, template, 1, values);
            return ("", template.Stats.Take(1).Select(s => new GroundStatView("Fitting", s.Name, power.Text(s.Text))).Concat(GroundKitDesigner.Facts(Fitted(part, template, 1, values), data).Skip(1)).ToList());
        }
        // Those that are alike together: "1 reclining: ...", "3 sitting: ...". Those that are set by numbers go by which they are: "No. 1, 3: ...".
        var each = template.Properties.Where(p => p.Each).ToList();
        bool inWords = each.All(p => p.Options.Count > 0);
        var kinds = ValuesOfEach(template, values, count).Select((v, i) => (Values: v, Number: i + 1))
            .GroupBy(v => string.Join(", ", each.Select(p => ValueOf(part, p, v.Values) is var set && inWords ? p.Options[(int)set].ToLowerInvariant() : set.ToString("R", CultureInfo.InvariantCulture))))
            .Select(g => (Named: inWords ? $"{g.Count()} {g.Key}" : "No. " + string.Join(", ", g.Select(v => v.Number)), Formulas: FormulasOf(part, template, count, g.First().Values))).ToList();
        if (kinds.Count > 1)
            return ("", template.Stats.Select(s => new GroundStatView("Fitting", s.Name, string.Join("\n", kinds.Where(k => k.Formulas.Holds(s.When)).Select(k => $"{k.Named}: {k.Formulas.Text(s.Text)}")))).Where(s => s.Value != "").ToList());
        var formulas = template.Pair is { } pair ? FormulasOf(part, template, Within(pair, count), values) : kinds[0].Formulas;
        return (template.Pair == null ? "" : formulas.Text(template.Pair.Text),
            template.Stats.Where(s => formulas.Holds(s.When)).Select(s => new GroundStatView("Fitting", s.Name, formulas.Text(s.Text))).ToList());
    }

    /// <summary>The settings that a design can have, each brought to what it can be: those of its own components that are not as they come.</summary>
    public static Dictionary<string, Dictionary<string, double>> Within(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> asked, IReadOnlyCollection<string> components, ModDataStore data)
    {
        var within = new Dictionary<string, Dictionary<string, double>>();
        foreach (string id in components.Distinct())
        {
            if (!asked.TryGetValue(id, out var values) || !data.GroundComponents.TryGetValue(id, out var part) || TemplateOf(part, data) is not { } template)
                continue;
            var set = template.Properties.Where(p => !AsItComes(part, p, values)).ToDictionary(p => p.Id, p => ValueOf(part, p, values));
            // One that is as all are has none of its own.
            foreach (var property in template.Properties.Where(p => p.Each))
                for (int n = 1; n <= components.Count(c => c == id); n++)
                    if (ValueOf(part, property, ValuesOf(template, values, n)) is var own && own != ValueOf(part, property, values))
                        set[GroundDesignSpec.OwnKey(property.Id, n)] = own;
            if (set.Count > 0)
                within[id] = set;
        }
        return within;
    }

    /// <summary>
    /// The list of components of a design from before there were pairs (<see cref="GroundDesignBlueprint.Fittings"/> null) as it is written now, for the game data of a mod and for
    /// the designer: two tracks are the <see cref="GroundKitPairBlueprint.OldPair"/> of a pair, and two more add <see cref="GroundKitPairBlueprint.Further"/>;
    /// two wheels are one pair. An odd one gets its other side.
    /// </summary>
    public static List<string> Renewed(IReadOnlyList<string> components, ModDataStore data)
    {
        var renewed = new List<string>();
        var paired = new HashSet<string>();
        foreach (string id in components)
        {
            if (!data.GroundComponents.TryGetValue(id, out var part) || TemplateOf(part, data)?.Pair is not { } pair)
                renewed.Add(id);
            else if (paired.Add(id))
                renewed.AddRange(Enumerable.Repeat(id, Math.Min(pair.Most, pair.OldPair + ((components.Count(c => c == id) + 1) / 2 - 1) * pair.Further)));
        }
        return renewed;
    }

    /// <summary>
    /// What <see cref="GroundKitPairBlueprint.OldPair"/> of a track was while the least that a track could be was 5 road wheels, which was one component. Now there is one for
    /// each road wheel. The difference is what a design from then is short of, whatever its length.
    /// </summary>
    const int OldPairBefore = 2;

    /// <summary>The list of components of a design that counts its tracks as they were counted when their <see cref="GroundKitPairBlueprint.OldPair"/> was another, with as many road wheels as it had.</summary>
    /// <param name="before">By fitting; one that is not here is as it was.</param>
    public static List<string> Recounted(IReadOnlyCollection<string> components, IReadOnlyDictionary<string, int> before, ModDataStore data)
    {
        var recounted = components.ToList();
        foreach (string id in components.Distinct())
            if (data.GroundComponents.TryGetValue(id, out var part) && TemplateOf(part, data) is { Pair: { Each: false } pair } template && before.TryGetValue(template.UniqueID, out int old) && old < pair.OldPair)
                recounted.InsertRange(recounted.IndexOf(id), Enumerable.Repeat(id, pair.OldPair - old));
        return recounted;
    }

    /// <summary>The same for a design from a faction profile, which does not have the game data that it was made with.</summary>
    public static List<string> Recounted(IReadOnlyCollection<string> components, ModDataStore data)
        => Recounted(components, data.GroundKitTemplates.Values.Where(t => t.Pair is { Each: false }).ToDictionary(t => t.UniqueID, _ => OldPairBefore), data);

    /// <summary>For when the components of the game data have been changed in place.</summary>
    public static void Forget() => _made.Clear();
}
