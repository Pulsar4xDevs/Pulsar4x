using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;

namespace Pulsar4X.Client
{
    /// <summary>What a choice would do to a panel design: its output as a share of the present one, its mass and its cost.</summary>
    public sealed record SolarChoiceEffect(double Power, double Mass_kg, double Credits);

    /// <summary>The cell choices of a Solar Array or Solar Farm (<see cref="SolarPanelInputs"/>), ImGui-free.</summary>
    public static class SolarCellChoices
    {
        /// <summary>How many layers the faction can stack.</summary>
        public static int LayersAllowed(ComponentDesigner designer)
            => Enumerable.Range(1, SolarPanelInputs.MaxLayers).Count(l => designer.ComponentDesignProperties[SolarPanelInputs.LayerName(l)].IsEnabled);

        /// <summary>The materials (dropdown labels) that can be picked for a layer: those researched and not in another layer.</summary>
        public static List<string> Options(ComponentDesigner designer, FactionDataStore data, int layer)
        {
            var elsewhere = Enumerable.Range(1, SolarPanelInputs.MaxLayers).Where(l => l != layer)
                .Select(l => designer.ComponentDesignProperties[SolarPanelInputs.LayerName(l)].SelectedDictionaryKey).ToHashSet();
            var property = designer.ComponentDesignProperties[SolarPanelInputs.LayerName(layer)];
            return DesignerWidgetHelper.VisibleOptions(data, property, null)
                .Where(label => label == "None" || !elsewhere.Contains(label)).ToList();
        }

        /// <summary>
        /// Whether a layer's dropdown is shown: always the first two, and each further one when tech allows that many layers, there
        /// is another material for it and the layer before it is in use (or it is itself, so that it can be cleared).
        /// </summary>
        public static bool IsShown(ComponentDesigner designer, FactionDataStore data, int layer)
        {
            bool Used(int l) => designer.ComponentDesignProperties[SolarPanelInputs.LayerName(l)].ValueString != SolarPanelInputs.None;
            return layer <= 2 || Used(layer) || (layer <= LayersAllowed(designer) && layer <= data.SolarCells.Count && Used(layer - 1));
        }

        /// <summary>
        /// What the design in <paramref name="inputs"/> with one input changed would make of <paramref name="light"/>, weigh and cost,
        /// against the design as it is.
        /// </summary>
        public static SolarChoiceEffect Effect(FactionDataStore data, FactionTechDB techs, ComponentTemplateBlueprint template,
            IReadOnlyList<DesignerInput> inputs, DesignerInput change, List<EMData> light)
        {
            var now = DesignerInputs.Build(data, techs, template, inputs);
            var then = DesignerInputs.Build(data, techs, template, inputs.Append(change).ToList());
            double Power(ComponentDesigner designer) => EnergyGenHotloopProcessor.AbsorbedPower(SolarAt1AU.LivePanel(designer)!, light);
            double before = Power(now);
            return new SolarChoiceEffect(before > 0 ? Power(then) / before : 1, then.MassValue - now.MassValue, then.CreditCostValue - now.CreditCostValue);
        }
    }

    /// <summary>
    /// The designer's inputs for the cells of a Solar Array or Solar Farm, drawn together in place of the template's own rows: the
    /// material of each layer, what the alloys are tuned for, the wiring and the converter.
    /// </summary>
    internal sealed class SolarCellsView
    {
        /// <summary>The template properties this draws, which the property loop leaves out.</summary>
        public static readonly HashSet<string> Properties = Enumerable.Range(1, SolarPanelInputs.MaxLayers).Select(SolarPanelInputs.LayerName)
            .Concat(new[] { SolarPanelInputs.TunedFor, SolarPanelInputs.StarTemperature, SolarPanelInputs.Wiring, SolarPanelInputs.Converter }).ToHashSet();

        List<DesignerInput> _inputs = new();
        object? _light;
        SolarChoiceEffect? _wiring, _converter;

        /// <param name="star">The light the designer's graph shows, for "This star" and for what the wiring and the converter do; null before it is worked out.</param>
        public void Draw(ComponentDesigner designer, FactionInfoDB info, FactionTechDB techs, ComponentTemplateBlueprint template, SolarSpectrum? star)
        {
            ComponentDesignProperty Property(string name) => designer.ComponentDesignProperties[name];
            var data = info.Data;
            int allowed = SolarCellChoices.LayersAllowed(designer);

            for (int layer = 1; layer <= SolarPanelInputs.MaxLayers; layer++)
            {
                if (!SolarCellChoices.IsShown(designer, data, layer))
                    continue;
                var property = Property(SolarPanelInputs.LayerName(layer));
                var options = SolarCellChoices.Options(designer, data, layer);
                bool open = layer == 1 || (allowed >= layer && options.Count > 1);
                string tip = property.Description + (open ? "" : allowed < layer
                    ? "\n\nNeeds Solar Cell Junctions, which Solar Cell Materials leads on to."
                    : "\n\nNo other material is researched.");
                Heading(property.Name, tip);
                ImGui.BeginDisabled(!open);
                Dropdown(property, options, label => MaterialText(data, property, label), label => MaterialTip(info, property, label));
                ImGui.EndDisabled();
                if (!open && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    Tooltip(tip);
            }

            bool layered = Enumerable.Range(2, SolarPanelInputs.MaxLayers - 1).Any(l => Property(SolarPanelInputs.LayerName(l)).ValueString != SolarPanelInputs.None);
            var materials = Enumerable.Range(1, SolarPanelInputs.MaxLayers).Select(l => Property(SolarPanelInputs.LayerName(l)).ValueString)
                .Where(id => id != SolarPanelInputs.None).Select(data.SolarCell).ToList();
            DrawTunedFor(designer, star, materials.Any(m => m.MaxCutoff_nm > m.MinCutoff_nm));
            Refresh(designer, data, techs, template, star);

            var wiring = Property(SolarPanelInputs.Wiring);
            bool wires = wiring.IsEnabled && layered;
            string wiringTip = wiring.Description + (wires ? "" : "\n\nOnly matters with more than one layer.");
            Heading(wiring.Name, wiringTip);
            ImGui.BeginDisabled(!wires);
            Dropdown(wiring, wiring.GuidDictionary.Keys.ToList(), label => label, _ => wiringTip);
            ImGui.EndDisabled();
            if (wires && _wiring != null)
                PlainText.Wrapped((wiring.ValueString == "series" ? "Separate" : "Series") + " instead: " + EffectText(_wiring, star));

            var converter = Property(SolarPanelInputs.Converter);
            ImGui.BeginDisabled(!converter.IsEnabled);
            bool on = converter.Value > 0.5;
            if (ImGui.Checkbox(converter.Name, ref on))
                converter.SetValueFromInput(on ? 1 : 0);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                Tooltip(converter.Description + (converter.IsEnabled ? "" : "\n\nNeeds the Down-Shift Converter tech, which Solar Cell Materials 3 leads on to."));
            if (converter.IsEnabled && _converter != null)
                PlainText.Wrapped((on ? "Without it: " : "With it: ") + EffectText(_converter, star));
        }

        void DrawTunedFor(ComponentDesigner designer, SolarSpectrum? star, bool alloys)
        {
            var property = designer.ComponentDesignProperties[SolarPanelInputs.TunedFor];
            var temperature = designer.ComponentDesignProperties[SolarPanelInputs.StarTemperature];
            string tip = property.Description + (alloys ? "" : "\n\nNone of the materials in this panel is an alloy, so it makes no difference.");
            Heading(property.Name, tip);
            double here = star?.StarTemperature_K ?? 0;
            string Text(string label) => label switch
            {
                "This star" => property.ValueString == "this-star" ? $"This star ({temperature.Value:N0} K)"
                    : here > 0 ? $"This star ({star!.StarName}, {here:N0} K)" : "This star",
                "Red dwarf" => $"Red dwarf ({SolarCellTuning.RedDwarf_K:N0} K)",
                "Sun-like" => $"Sun-like ({SolarCellTuning.SunLike_K:N0} K)",
                "Blue star" => $"Blue star ({SolarCellTuning.BlueStar_K:N0} K)",
                _ => label,
            };
            ImGui.BeginDisabled(!alloys);
            var options = property.GuidDictionary.Keys.Where(label => label != "This star" || here > 0 || property.ValueString == "this-star").ToList();
            if (Dropdown(property, options, Text, _ => tip) && property.ValueString == "this-star" && here > 0)
                temperature.SetValueFromInput(here);
            // The design keeps the star it was tuned for when another is looked at.
            if (property.ValueString == "this-star" && here > 0 && Math.Abs(temperature.Value - here) > 1
                && ImGui.SmallButton($"Tune for {star!.StarName} ({here:N0} K)"))
                temperature.SetValueFromInput(here);
            ImGui.EndDisabled();
        }

        /// <summary>Works out what the other wiring and the converter would do, when the design or the light has changed.</summary>
        void Refresh(ComponentDesigner designer, FactionDataStore data, FactionTechDB techs, ComponentTemplateBlueprint template, SolarSpectrum? star)
        {
            if (star == null)
                return;
            var inputs = DesignerInputs.Extract(designer);
            if (ReferenceEquals(_light, star.Light) && inputs.SequenceEqual(_inputs))
                return;
            _inputs = inputs;
            _light = star.Light;
            var wiring = designer.ComponentDesignProperties[SolarPanelInputs.Wiring];
            var converter = designer.ComponentDesignProperties[SolarPanelInputs.Converter];
            _wiring = SolarCellChoices.Effect(data, techs, template, inputs,
                new DesignerInput(wiring.Name, StringValue: wiring.ValueString == "series" ? "separate" : "series"), star.Light);
            _converter = SolarCellChoices.Effect(data, techs, template, inputs, new DesignerInput(converter.Name, converter.Value > 0.5 ? 0 : 1), star.Light);
        }

        static string EffectText(SolarChoiceEffect effect, SolarSpectrum? star)
            => $"{(effect.Power - 1) * 100:+0.#;-0.#;0} % power under {star?.StarName}, {effect.Mass_kg:+#,0;-#,0;0} kg, {effect.Credits:+#,0;-#,0;0} credits.";

        /// <summary>A material's name with what sets it apart: its cutoff or range, and its quality.</summary>
        static string MaterialText(FactionDataStore data, ComponentDesignProperty property, string label)
        {
            if (label == "None")
                return label;
            var cell = data.SolarCell(property.GuidDictionary[label].StrResult);
            string cutoff = cell.MinCutoff_nm == cell.MaxCutoff_nm ? $"{cell.MinCutoff_nm:0} nm" : $"{cell.MinCutoff_nm:0}-{cell.MaxCutoff_nm:0} nm";
            return $"{label} ({cutoff}, {cell.Quality * 100:0} %)";
        }

        static string MaterialTip(FactionInfoDB info, ComponentDesignProperty property, string label)
        {
            if (label == "None")
                return property.Description;
            var cell = info.Data.SolarCell(property.GuidDictionary[label].StrResult);
            return cell.Description
                + "\n\nCutoff: " + (cell.MinCutoff_nm == cell.MaxCutoff_nm ? $"{cell.MinCutoff_nm:0} nm" : $"{cell.MinCutoff_nm:0} to {cell.MaxCutoff_nm:0} nm, mixed for the star the panel is tuned for")
                + $"\nQuality: {cell.Quality * 100:0} % of an ideal layer's current, before Solar Panel Efficiency"
                + $"\nA layer costs {cell.CreditCost_perM2:0.###} credits and weighs {cell.Resources_kgPerM2.Values.Sum() * 1000:0} g per m²: "
                + string.Join(", ", cell.Resources_kgPerM2.Select(r => $"{DesignerWidgetHelper.GoodName(info, r.Key)} {r.Value * 1000:0} g"));
        }

        /// <summary>A dropdown over some options of <paramref name="property"/>. True when one was picked.</summary>
        static bool Dropdown(ComponentDesignProperty property, List<string> options, Func<string, string> text, Func<string, string> tip)
        {
            bool picked = false;
            string selected = property.SelectedDictionaryKey ?? "";
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (ImGui.BeginCombo("###" + property.Name, selected.Length > 0 ? text(selected) : ""))
            {
                foreach (var label in options)
                {
                    if (ImGui.Selectable(text(label), label == selected))
                    {
                        property.SetValueFromDictionaryExpression(label);
                        picked = true;
                    }
                    if (ImGui.IsItemHovered())
                        Tooltip(tip(label));
                }
                ImGui.EndCombo();
            }
            else if (selected.Length > 0 && ImGui.IsItemHovered())
                Tooltip(tip(selected));
            return picked;
        }

        /// <summary>A tooltip wrapped like a paragraph, since what a material is and takes runs long.</summary>
        static void Tooltip(string text)
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 40);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }

        static void Heading(string title, string tip)
        {
            ImGui.TextUnformatted(title + " [?]");
            if (ImGui.IsItemHovered())
                Tooltip(tip);
        }
    }
}
