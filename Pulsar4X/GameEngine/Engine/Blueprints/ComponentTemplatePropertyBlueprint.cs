using System.Collections.Generic;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Blueprints
{
    public class ComponentTemplatePropertyBlueprint
    {
        public string Name { get; set; }
        public string DescriptionFormula { get; set; }
        public string Units { get; set; }
        public GuiHint GuiHint { get; set; }
        public string GuiIsEnabledFormula { get; set; }
        public Dictionary<string, string> DataDict { get; set; }
        public string EnumTypeName { get; set; }
        public string MaxFormula { get; set; }
        public string MinFormula { get; set; }
        public string StepFormula { get; set; }
        public string PropertyFormula { get; set; }
        public string AttributeType { get; set; }

        /// <summary>
        /// For GuiSelectionMinMaxRange: the Name of the partner property
        /// (the upper bound when this property is the lower bound).
        /// </summary>
        public string PairedPropertyName { get; set; }

        /// <summary>
        /// For GuiSelectionMinMaxRange: maximum allowed gap between this property's
        /// value and its partner's value (e.g. "TechData('tech-infra-gravity-range') * 2 * 9.81").
        /// If omitted, no gap constraint is applied.
        /// </summary>
        public string MaxRangeFormula { get; set; }

        /// <summary>
        /// For GuiSelectionMinMaxRange: an uncovered stretch of the track, from GapMinFormula to GapMaxFormula (a
        /// sensor's wavelengths with no researched detector). The designer greys it out and keeps the handles out
        /// of it, and a band may not span it (<see cref="Pulsar4X.Components.RangeGap"/>); a design that breaks
        /// this is refused. No gap when either is omitted or GapMax is not above GapMin.
        /// </summary>
        public string GapMinFormula { get; set; }
        public string GapMaxFormula { get; set; }

        /// <summary>
        /// Names this property had before a rename. Designs and saves that still key the
        /// old name apply to this property.
        /// </summary>
        public List<string> FormerNames { get; set; }

        /// <summary>
        /// Values this property no longer offers, each with the value it loads as (e.g. a fuel tank's removed legacy
        /// shells load as stainless steel). Design JSON and saved inputs that still carry an old value get the new one.
        /// </summary>
        public Dictionary<string, string> FormerValues { get; set; }

        /// <summary>
        /// A linked pair of inputs (e.g. a tank's volume and radius): the Name of the partner. Whichever of the two
        /// the player sets last is the input; the other follows its <see cref="LinkedFormula"/>.
        /// </summary>
        public string LinkedPropertyName { get; set; }

        /// <summary>
        /// This property's formula while its <see cref="LinkedPropertyName"/> partner is the input. The one of the
        /// pair whose PropertyFormula equals its LinkedFormula starts derived.
        /// </summary>
        public string LinkedFormula { get; set; }

        /// <summary>
        /// For GuiSelectionMaxMinInt and GuiSelectionMaxMin: the designer slider runs on a log scale
        /// (min * (max/min)^t), the dot sits under the pointer, and a dragged value snaps to the step
        /// (a whole-number slider with a step of 0 snaps to whole numbers; a decimal slider with a step
        /// of 0 does not snap, and its track ends give min and max exactly). Needs a min above zero and
        /// a max above min, else the slider stays linear. The number box is unchanged. Off when omitted.
        /// </summary>
        public bool LogScale { get; set; }

        /// <summary>
        /// "Lower" or "Higher": which way a change of this value is an improvement. The designer colours a design's
        /// upgrade deltas by it. Unset falls back to the designer's table of known property names.
        /// </summary>
        public BetterWhen Better { get; set; }
    }
}