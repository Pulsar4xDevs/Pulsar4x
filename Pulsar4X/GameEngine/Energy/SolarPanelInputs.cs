using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;

namespace Pulsar4X.Energy;

/// <summary>
/// The choices a Solar Array or Solar Farm design is made of, by the names of their template properties, and the rules they keep.
/// The rules are the same for a player's design, an NPC's and a stock one.
/// </summary>
public static class SolarPanelInputs
{
    public const int MaxLayers = 4;
    public const string TunedFor = "Tuned For";
    public const string StarTemperature = "Star Temperature";
    public const string Wiring = "Wiring";
    public const string Converter = "Down-Shift Converter";
    /// <summary>The value of a layer that is left out.</summary>
    public const string None = "none";

    public static string LayerName(int layer) => $"Layer {layer} Material";

    /// <summary>True for a design with layers to choose: not a prefab, which takes the best it can.</summary>
    public static bool Has(ComponentDesigner designer) => designer.ComponentDesignProperties.ContainsKey(LayerName(1));

    /// <summary>
    /// The SolarCells function of the templates: tech factor, what it is tuned for, this star's temperature (K), separate wiring,
    /// converter, then the material of each layer. Alloys are tuned here, once for each set of choices, so the design holds fixed cutoffs.
    /// </summary>
    internal static SolarCellStack Cells(ComponentDesigner designer, object[] args)
    {
        string key = string.Join("|", args);
        if (designer.LastSolarCells is { } last && last.Key == key)
            return last.Cells;
        var materials = args.Skip(5).Select(a => (string)a).Where(id => id != None).Select(designer.FactionData.SolarCell).ToList();
        var cells = SolarCellTuning.Tune(materials, Convert.ToDouble(args[0]), Convert.ToBoolean(args[3]), Convert.ToBoolean(args[4]),
            SolarCellTuning.Stars((string)args[1], Convert.ToDouble(args[2])));
        designer.LastSolarCells = (key, cells);
        return cells;
    }

    /// <summary>
    /// What the faction cannot build in this design, or null: a material, a layer, separate wiring or a converter it has not
    /// researched, or a material in two layers.
    /// </summary>
    public static string? Problem(ComponentDesigner designer)
    {
        if (!Has(designer))
            return null;
        var used = new HashSet<string>();
        for (int layer = 1; layer <= MaxLayers; layer++)
        {
            var property = designer.ComponentDesignProperties[LayerName(layer)];
            string material = property.ValueString;
            if (material == None)
                continue;
            if (!property.IsEnabled)
                return $"{property.Name}: panels of {layer} layers are not researched.";
            if (!designer.FactionData.SolarCells.TryGetValue(material, out var cell) || cell == null)
                return $"{property.Name}: {designer.FactionData.GetName(material)} is not researched.";
            if (!used.Add(material))
                return $"{property.Name}: {cell.Name} is already in another layer.";
        }
        if (used.Count == 0)
            return "The panel has no cells.";
        var wiring = designer.ComponentDesignProperties[Wiring];
        if (wiring.ValueString != "series" && !wiring.IsEnabled)
            return "Separate wiring needs panels of several layers, which are not researched.";
        var converter = designer.ComponentDesignProperties[Converter];
        if (converter.Value > 0 && !converter.IsEnabled)
            return "The down-shift converter is not researched.";
        return null;
    }
}
