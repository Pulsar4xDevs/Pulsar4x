using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Factions;

namespace Pulsar4X.Engine.Api
{
    public sealed partial class EngineGameServer : IComponentDesignPreviewer
    {
        /// <summary>
        /// The design a template gives with these inputs, for the browser's component designer (see <see cref="ComponentDesignPreview"/>).
        /// Built on a fresh designer exactly as <see cref="CreateComponentDesignCommand"/> builds it, and not registered.
        /// </summary>
        public ComponentDesignPreview PreviewComponentDesign(PlayerSession session, string templateId, IReadOnlyList<DesignerInput> inputs)
        {
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction))
                return ComponentDesignPreview.None(templateId, "not connected");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info) || !faction.TryGetDataBlob<FactionTechDB>(out var techs))
                return ComponentDesignPreview.None(templateId, "The faction has no design data.");
            if (templateId == null || !info.Data.ComponentTemplates.TryGetValue(templateId, out var template))
                return ComponentDesignPreview.None(templateId ?? "", "We have no such component template.");

            // The formulas look ids up through the current game: on this (the caller's) thread, this game.
            using var scope = _game.EnterScope();
            try
            {
                var designer = DesignerInputs.Build(info.Data, techs, template, inputs ?? Array.Empty<DesignerInput>());
                var draft = designer.Draft;
                return new ComponentDesignPreview(templateId, designer.RangeGapProblem() ?? "")
                {
                    Name = designer.Name ?? "",
                    Description = Text(() => designer.Description),
                    Properties = designer.ComponentDesignProperties.Values.Where(p => p.GuiHint != GuiHint.None).Select(p => View(p, info.Data)).ToList(),
                    MassPerUnit = designer.MassValue,
                    VolumePerUnit = designer.VolumeM3Value,
                    CreditCost = designer.CreditCostValue,
                    IndustryPoints = designer.IndustryPointCostsValue,
                    ResearchCost = designer.ResearchCostValue,
                    CrewRequired = designer.CrewReqValue,
                    EnergyCost = designer.EnergyCostValue,
                    ResourceCosts = draft.ResourceCosts.Where(c => c.Value > 0).Select(c => new ResourceCostLine(c.Key,
                        info.Data.CargoGoods != null && info.Data.CargoGoods.Contains(c.Key) ? info.Data.CargoGoods.GetAny(c.Key)!.Name : c.Key, c.Value)).ToList(),
                    Inputs = DesignerInputs.Extract(designer),
                };
            }
            catch (Exception e)
            {
                // The formulas are mod data: a bad combination is refused in words, as the save is.
                return ComponentDesignPreview.None(templateId, $"The design cannot be worked out: {e.Message}");
            }
        }

        private static ComponentDesignPropertyView View(ComponentDesignProperty p, FactionDataStore data)
        {
            // The bounds are formulas too, and are worked out only when a value is set: work them out for the slider's ends.
            if (p.GuiHint is GuiHint.GuiSelectionMaxMin or GuiHint.GuiSelectionMaxMinInt or GuiHint.GuiSelectionMinMaxRange)
            {
                try { p.SetMin(); p.SetMax(); p.SetStep(); }
                catch { /* a template without bounds keeps the defaults */ }
            }
            double? value = null;
            string text = "";
            try { value = p.Value; } catch { text = p.ResultAsString; }
            if (value is { } v && !double.IsFinite(v)) value = null;
            bool enabled;
            try { enabled = p.IsEnabled; } catch { enabled = true; }

            var options = new List<DesignOptionView>();
            if (p.GuiHint == GuiHint.GuiTextSelectionFormula && p.GuidDictionary != null)
            {
                options.AddRange(p.GuidDictionary.Keys.Select(k => new DesignOptionView(k, k)));
                text = p.SelectedDictionaryKey ?? text;
            }
            else if (p.GuiHint == GuiHint.GuiTechSelectionList && p.GuidDictionary != null)
            {
                options.AddRange(p.GuidDictionary.Keys.Select(k => new DesignOptionView(k, data.Techs.ContainsKey(k) ? data.Techs[k].Name : k)));
                text = p.SelectedDictionaryKey ?? text;
            }
            else if (p.GuiHint == GuiHint.GuiEnumSelectionList && p.EnumType != null)
            {
                foreach (var e in Enum.GetValues(p.EnumType))
                {
                    int n = Convert.ToInt32(e);
                    if (n >= p.MinValue && n <= p.MaxValue) options.Add(new DesignOptionView(n.ToString(), e.ToString() ?? n.ToString()));
                }
            }

            return new ComponentDesignPropertyView(p.Name, p.GuiHint.ToString(), p.Unit ?? "", Text(() => p.Description), enabled, value, text,
                Finite(p.MinValue), Finite(p.MaxValue), Finite(p.StepValue), p.LogScale, options)
            {
                PairedName = p.PairedPropertyName ?? "",
            };
        }

        /// <summary>A description, which is a formula: many templates write plain words there, which do not parse. Those are left out.</summary>
        private static string Text(Func<string> description)
        {
            try { return description() ?? ""; }
            catch { return ""; }
        }

        private static double Finite(double d) => double.IsFinite(d) && Math.Abs(d) < 1e300 ? d : 0;
    }
}
