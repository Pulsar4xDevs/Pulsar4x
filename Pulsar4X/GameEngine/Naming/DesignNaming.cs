using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Naming
{
    /// <summary>The facts <see cref="AutoNaming"/> names designs from, read from the designers' own state.</summary>
    public static class DesignNaming
    {
        /// <summary>
        /// A component design's name facts as the designer has it now. Attributes in template order: sliders (with units),
        /// dropdowns (the option shown; fuel types by the fuel's name), checkboxes (the attribute's name when ticked); hidden and display-only ones are left out.
        /// </summary>
        public static ComponentNameFacts ComponentFacts(ComponentDesigner designer)
        {
            var partners = new HashSet<string>(designer.ComponentDesignProperties.Values
                .Where(p => p.GuiHint == GuiHint.GuiSelectionMinMaxRange && !string.IsNullOrEmpty(p.PairedPropertyName))
                .Select(p => p.PairedPropertyName));
            var attributes = new List<NameAttribute>();
            foreach (var property in designer.ComponentDesignProperties.Values)
            {
                if (partners.Contains(property.Name))
                    continue;
                string? text;
                bool slider = false;
                try
                {
                    if (!property.IsEnabled)
                        continue;
                    switch (property.GuiHint)
                    {
                        case GuiHint.GuiSelectionMaxMin:
                        case GuiHint.GuiSelectionMaxMinInt:
                        case GuiHint.GuiSelectionMinMaxRange:
                            text = AutoNaming.FormatQuantity(property.Value, property.Unit);
                            slider = true;
                            break;
                        case GuiHint.GuiCheckbox:
                            text = property.Value > 0.5 ? property.Name : "";
                            break;
                        case GuiHint.GuiEnumSelectionList:
                            text = property.EnumType != null ? EnumLabel(property.EnumType, (int)Math.Round(property.Value)) : "";
                            break;
                        case GuiHint.GuiTextSelectionFormula:
                            text = property.SelectedDictionaryKey ?? "";
                            break;
                        case GuiHint.GuiFuelTypeSelection:
                            string fuel = property.ValueString ?? "";
                            text = (designer.FactionData.CargoGoods.GetAny(fuel) ?? designer.FactionData.LockedCargoGoods.GetAny(fuel))?.Name ?? "";
                            break;
                        case GuiHint.GuiTechSelectionList:
                        case GuiHint.GuiOrdnanceSelectionList:
                        case GuiHint.GuiTechCategorySelection:
                            // Ids, not names: the token exists (so it collapses) but has no value.
                            text = "";
                            break;
                        default:
                            continue;
                    }
                }
                catch (Exception)
                {
                    // A formula that cannot be worked out yet: the token is known but empty.
                    text = "";
                }
                attributes.Add(new NameAttribute(property.Name, text, slider));
            }
            return new ComponentNameFacts(designer.TemplateID ?? "", designer.TemplateName ?? "", attributes,
                designer.MassValue, designer.VolumeM3Value, designer.IndustryPointCostsValue);
        }

        /// <summary>An enum value as the designer's dropdown shows it: its [Description], else its name split into words.</summary>
        static string EnumLabel(Type enumType, int value)
        {
            string name = Enum.GetName(enumType, value) ?? value.ToString(CultureInfo.InvariantCulture);
            // No flag deck or an empty seat is nothing to name.
            if (value == 0 && (enumType == typeof(GameEngine.People.FlagReach) || enumType == typeof(GameEngine.People.OfficerSeatRole)))
                return "";
            var field = enumType.GetField(name);
            if (field?.GetCustomAttributes(typeof(System.ComponentModel.DescriptionAttribute), false).FirstOrDefault()
                is System.ComponentModel.DescriptionAttribute described)
                return described.Description;
            return Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        }

        // The role each component type gives a ship, by its share of the components' mass.
        static readonly Dictionary<string, string> RoleByComponentType = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Weapon"] = "Warship",
            ["Cargo Hold"] = "Freighter",
            ["Science"] = "Surveyor",
            ["Sensor"] = "Scout",
            ["Salvage Module"] = "Salvager",
        };

        /// <summary>
        /// A ship design's role, worked out from its parts (ship designs have no role field): "Tanker" when it is set as a tanker,
        /// else the role of the component type with the most mass among weapons (Warship), cargo holds (Freighter), science
        /// parts (Surveyor), sensors (Scout) and salvage modules (Salvager). Empty when it has none of them.
        /// </summary>
        public static string ShipRole(IEnumerable<(ComponentDesign design, int count)> components, bool tanker)
        {
            if (tanker)
                return "Tanker";
            var massByRole = new Dictionary<string, double>();
            foreach (var (design, count) in components)
            {
                if (design == null || count <= 0 || !RoleByComponentType.TryGetValue(design.ComponentType ?? "", out var role))
                    continue;
                massByRole[role] = massByRole.GetValueOrDefault(role) + Math.Max(1, design.MassPerUnit) * (double)count;
            }
            return massByRole.Count == 0 ? "" : massByRole.OrderByDescending(kv => kv.Value).First().Key;
        }

        /// <summary>
        /// A ship design's size class by its mass (ship designs have no class field): Light under 500 t, Medium under 5,000 t,
        /// Heavy under 50,000 t, Super-heavy above. Empty for no mass.
        /// </summary>
        public static string ShipClass(double massKg)
        {
            double tonnes = massKg / 1000;
            if (tonnes <= 0)
                return "";
            if (tonnes < 500)
                return "Light";
            if (tonnes < 5000)
                return "Medium";
            if (tonnes < 50000)
                return "Heavy";
            return "Super-heavy";
        }

        public static ShipNameFacts ShipFacts(IEnumerable<(ComponentDesign design, int count)> components, bool tanker, double massKg,
            double deltaV, double buildPoints)
            => new(ShipRole(components, tanker), ShipClass(massKg), massKg, deltaV, buildPoints);
    }
}
