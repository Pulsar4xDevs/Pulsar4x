using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Client;

/// <summary>One option of a designer dropdown as the comparison table shows it.</summary>
public sealed record DesignerOptionRow(string Label, bool Selected, string Mass, string Cost, string BuildPoints, string Details);

/// <summary>
/// ImGui-free helpers for the component designer widgets: linked slider pairs (a fuel tank's volume and radius),
/// the per-option comparison under a dropdown (a fuel tank's shell material), and the fuel capacity row.
/// </summary>
public static class DesignerWidgetHelper
{
    /// <summary>
    /// A good a design names (a resource cost, a fuel type), looked up in the faction's unlocked goods, then its locked
    /// goods (a processed material such as carbon-fibre before its tech), then its industry designs. Null when none has it.
    /// </summary>
    public static ICargoable? FindGood(FactionInfoDB info, string id)
    {
        var good = info.Data.CargoGoods.GetAny(id) ?? info.Data.LockedCargoGoods.GetAny(id);
        if (good == null && info.IndustryDesigns.TryGetValue(id, out var design))
            good = design as ICargoable;
        return good;
    }

    /// <summary>The name of <see cref="FindGood"/>, or the id itself when the faction does not know it.</summary>
    public static string GoodName(FactionInfoDB info, string id) => FindGood(info, id)?.Name ?? id;

    /// <summary>
    /// A prototype (<see cref="PrototypeDesignUi"/>): a component design whose <see cref="ComponentDesign.DesignVersion"/>
    /// is 0, the same rule as a ship design. It is 0 until its design research is done (the design is then unlocked into
    /// <c>CargoGoods</c> and goes to 1). <paramref name="data"/> is no longer read; kept so the callers do not change.
    /// </summary>
    public static bool IsPrototype(FactionDataStore data, ComponentDesign design)
        => design.DesignVersion == 0;

    /// <summary>
    /// The partner of a linked pair drawn as one widget, when both are plain sliders. Other linked pairs are left
    /// to the generic property loop.
    /// </summary>
    public static bool TryGetLinkedPartner(ComponentDesigner designer, ComponentDesignProperty property, out ComponentDesignProperty partner)
    {
        partner = null!;
        if (property.GuiHint != GuiHint.GuiSelectionMaxMin || string.IsNullOrEmpty(property.LinkedPropertyName))
            return false;
        if (!designer.ComponentDesignProperties.TryGetValue(property.LinkedPropertyName, out var found)
            || found.GuiHint != GuiHint.GuiSelectionMaxMin)
            return false;
        partner = found;
        return true;
    }

    /// <summary>
    /// The second of each linked pair in property order. The first draws the pair, so the property loop skips these,
    /// as it skips the upper half of a range slider.
    /// </summary>
    public static HashSet<string> LinkedPartnersDrawnEarlier(ComponentDesigner designer)
    {
        var skip = new HashSet<string>();
        foreach (var property in designer.ComponentDesignProperties.Values)
        {
            if (skip.Contains(property.Name))
                continue;
            if (TryGetLinkedPartner(designer, property, out var partner))
                skip.Add(partner.Name);
        }
        return skip;
    }

    /// <summary>The heading of one slider of a linked pair, e.g. "Tank Radius (m), follows Tank Volume".</summary>
    public static string LinkedLabel(ComponentDesignProperty property)
    {
        string label = property.Name;
        if (!string.IsNullOrEmpty(property.Unit))
            label += " (" + property.Unit + ")";
        return property.IsLinkDerived
            ? label + ", follows " + property.LinkedPropertyName
            : label + ", input";
    }

    /// <summary>
    /// The labels of a dropdown (<see cref="GuiHint.GuiTextSelectionFormula"/>) the player may pick, in option order.
    /// An option is hidden when its value is a good the faction has not unlocked (still in its locked goods, e.g.
    /// carbon-fibre before Composite Materials), or when it is a value only an old template id gives (the template's
    /// <see cref="ComponentTemplateBlueprint.FormerIds"/>, e.g. a fuel tank's legacy shells). An option whose value is
    /// <paramref name="keepValue"/> (the value of the design being edited) is always listed.
    /// </summary>
    public static List<string> VisibleOptions(FactionDataStore data, ComponentTemplateBlueprint template,
        ComponentDesignProperty property, string? keepValue)
    {
        var legacy = new HashSet<string>();
        if (template.FormerIds != null)
        {
            foreach (var inputs in template.FormerIds.Values)
            {
                foreach (var input in inputs)
                {
                    if (input.Key == property.Name && input.Value != null)
                        legacy.Add(input.Value.ToString());
                }
            }
        }

        var visible = new List<string>();
        if (property.GuidDictionary == null)
            return visible;
        foreach (var (label, expression) in property.GuidDictionary)
        {
            // StrResult evaluates the option; it throws on a number, which is then read as text.
            string value;
            try { value = expression.StrResult; }
            catch { value = expression.Result?.ToString() ?? ""; }
            if (value != keepValue && (data.LockedCargoGoods.Contains(value) || legacy.Contains(value)))
                continue;
            visible.Add(label);
        }
        return visible;
    }

    /// <summary>
    /// The option to switch a dropdown to when its selection is not among <paramref name="visible"/>: the template's
    /// default option when it is visible, else the first visible one. Null when the selection is visible (or nothing is).
    /// </summary>
    public static string? FallbackOption(ComponentTemplateBlueprint template, ComponentDesignProperty property,
        IReadOnlyList<string> visible)
    {
        var selected = property.SelectedDictionaryKey;
        if (visible.Count == 0 || (selected != null && visible.Contains(selected)))
            return null;
        var blueprint = template.Properties.FirstOrDefault(p => p.Name == property.Name);
        foreach (var label in visible)
        {
            if (blueprint?.DataDict != null && blueprint.DataDict.TryGetValue(label, out var expression)
                && expression == blueprint.PropertyFormula)
                return label;
        }
        return visible[0];
    }

    /// <summary>
    /// True when picking a different option changes the design's mass, volume, credits, build points or resources.
    /// A dropdown whose options all cost the same (a mine's mineral) gets no comparison table.
    /// </summary>
    public static bool OptionsDiffer(IReadOnlyList<DesignerOptionStats> options)
    {
        if (options.Count < 2)
            return false;
        var first = options[0];
        foreach (var option in options)
        {
            if (option.Mass != first.Mass || option.Volume != first.Volume || option.CreditCost != first.CreditCost
                || option.BuildPoints != first.BuildPoints)
                return true;
            if (option.ResourceCosts.Count != first.ResourceCosts.Count
                || option.ResourceCosts.Any(kvp => !first.ResourceCosts.TryGetValue(kvp.Key, out var amount) || amount != kvp.Value))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The comparison rows, in option order. Details (shown on hover) lists each display stat with its unit and the
    /// resources the option needs.
    /// </summary>
    public static List<DesignerOptionRow> OptionRows(IReadOnlyList<DesignerOptionStats> options, string? selectedLabel,
        IReadOnlyDictionary<string, string> units, Func<string, string> resourceName)
    {
        var rows = new List<DesignerOptionRow>();
        foreach (var option in options)
        {
            var details = new StringBuilder();
            foreach (var (name, value) in option.DisplayStats)
            {
                units.TryGetValue(name, out var unit);
                details.AppendLine(name + ": " + ComponentUpgradeHelper.FormatValue(value, unit));
            }
            foreach (var (id, amount) in option.ResourceCosts)
                details.AppendLine(resourceName(id) + ": " + amount.ToString(Styles.IntFormat));

            rows.Add(new DesignerOptionRow(option.Label, option.Label == selectedLabel,
                Stringify.Mass(option.Mass),
                option.CreditCost.ToString(Styles.IntFormat),
                option.BuildPoints.ToString(Styles.IntFormat),
                details.ToString().TrimEnd()));
        }
        return rows;
    }

    /// <summary>
    /// The fuel a design holds, as the part will have it (its fuel-storage <see cref="CargoStorageAtb"/>). False for
    /// a design that stores no fuel. A new designer has no attributes until an input changes, so they are built here
    /// once when the template has a storage attribute.
    /// </summary>
    public static bool TryGetFuelCapacity(ComponentDesigner designer, out double capacity)
    {
        capacity = 0;
        if (!designer.TryGetAttribute<CargoStorageAtb>(out var storage))
        {
            if (!designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(CargoStorageAtb)))
                return false;
            designer.SetAttributes();
            if (!designer.TryGetAttribute(out storage))
                return false;
        }
        if (storage.StoreTypeID != "fuel-storage")
            return false;
        capacity = storage.MaxVolume;
        return true;
    }
}
