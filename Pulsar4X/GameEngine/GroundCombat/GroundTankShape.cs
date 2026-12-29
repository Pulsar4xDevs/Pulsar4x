using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// For saves and faction profiles from before a fuel tank was set by its length, width and height: it was set by the kilograms in it, and held diesel or petrol. It gets the size that
/// it had for as many kilograms, and there is one fuel now, which is as diesel was. What has a size is left alone, so it can be done any number of times.
/// </summary>
internal static class GroundTankShape
{
    static readonly string[] _sides = { "LengthM", "WidthM", "HeightM" };

    /// <summary>How much more petrol than diesel engines burnt.</summary>
    const double PetrolBurn = 0.3 / 0.23;

    /// <summary>The length, width and height of a tank for so many kilograms, by the formulas that made them of the kilograms then.</summary>
    internal static Dictionary<string, double> Holding(double kg, bool oxygen)
    {
        double m3 = 1.1 * kg / (oxygen ? 1000 : 840), high = Math.Min(0.95, 0.8 * Math.Pow(m3 / 0.8, 0.3333)), wide = Math.Sqrt(m3 / high / 1.1);
        return new() { ["LengthM"] = Math.Round(1.1 * wide, 4), ["WidthM"] = Math.Round(wide, 4), ["HeightM"] = Math.Round(high, 4) };
    }

    /// <summary>It is a fuel tank that is set by its size, by the game data that there are now.</summary>
    static bool IsBySize(GroundComponentBlueprint part, ModDataStore data) => part.Kind == GroundComponentKind.FuelTank && GroundFittings.TemplateOf(part, data) is { } template
        && _sides.All(s => template.Properties.Any(p => p.Id == s)) && template.Properties.All(p => p.Id != "FuelKg");

    /// <summary>What was set on a tank of a design, as it is set now. The tank may have been converted or not.</summary>
    static Dictionary<string, double> BySize(IReadOnlyDictionary<string, double> values, GroundComponentBlueprint tank)
    {
        var set = values.Where(v => v.Key is not ("Fuel" or "FuelKg")).ToDictionary(v => v.Key, v => v.Value);
        double own = tank.TemplateValues.GetValueOrDefault("FuelKg", tank.FuelKg), kg = values.GetValueOrDefault("FuelKg", own);
        bool oxygen = values.TryGetValue("OwnOxygen", out double has) ? has != 0 : tank.OwnOxygen;
        if (!_sides.Any(values.ContainsKey) && (kg != own || oxygen != tank.OwnOxygen))
            foreach (var (side, metres) in Holding(kg, oxygen))
                set[side] = metres;
        return set;
    }

    /// <summary>The settings of a design from a profile that has its tanks by the kilogram.</summary>
    internal static Dictionary<string, Dictionary<string, double>> BySize(IReadOnlyDictionary<string, Dictionary<string, double>> fittings, ModDataStore data)
        => fittings.ToDictionary(f => f.Key, f => data.GroundComponents.TryGetValue(f.Key, out var part) && IsBySize(part, data) ? BySize(f.Value, part) : f.Value);

    /// <summary>Converts the tanks and designs of a save.</summary>
    internal static void AfterLoad(ModDataStore data)
    {
        // An engine that kept its tank, since its designs have no place for another part.
        foreach (var engine in data.GroundComponents.Values.Where(p => p.FuelKg > 0 && GroundPropulsion.OfTheGround(p) && p.TemplateValues.GetValueOrDefault("Fuel") == 1))
        {
            engine.FuelKgPerKm = Math.Round(engine.FuelKgPerKm / PetrolBurn, 3);
            engine.TemplateValues = engine.TemplateValues.Where(v => v.Key != "Fuel").ToDictionary(v => v.Key, v => v.Value);
        }

        var tanks = data.GroundComponents.Values.Where(p => p.TemplateValues.ContainsKey("FuelKg") && IsBySize(p, data)).ToDictionary(p => p.UniqueID);
        if (tanks.Count == 0)
            return;
        // Petrol took more room: the hull is wrapped anew round the smaller tank.
        var smaller = new List<(GroundDesignBlueprint Design, string Tank)>();
        foreach (var design in data.GroundDesigns.Values.Where(d => d.Fittings != null))
            foreach (string id in design.Components.Where(tanks.ContainsKey).Distinct())
            {
                var values = design.Fittings!.GetValueOrDefault(id) ?? new();
                if (values.GetValueOrDefault("Fuel", tanks[id].TemplateValues.GetValueOrDefault("Fuel")) == 1)
                    smaller.Add((design, id));
                if (BySize(values, tanks[id]) is { Count: > 0 } set)
                    design.Fittings![id] = set;
                else
                    design.Fittings!.Remove(id);
            }
        foreach (var tank in tanks.Values)
        {
            var size = Holding(tank.TemplateValues["FuelKg"], tank.OwnOxygen);
            if (tank.TemplateValues.GetValueOrDefault("Fuel") == 1)
                (tank.SizeM, tank.FuelBurnShare) = (_sides.Select(s => Math.Round(size[s], 2)).ToArray(), Math.Round(tank.FuelBurnShare / PetrolBurn, 3));
            tank.TemplateValues = tank.TemplateValues.Where(v => v.Key is not ("Fuel" or "FuelKg")).Concat(size).ToDictionary(v => v.Key, v => v.Value);
        }
        GroundFittings.Forget();
        foreach (var (design, tank) in smaller)
            data.GroundDesigns[design.UniqueID] = GroundDesigner.WithChangedPart(data.GroundDesigns[design.UniqueID], tank, false, data);
    }
}
