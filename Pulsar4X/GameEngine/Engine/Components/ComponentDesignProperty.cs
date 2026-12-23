using System.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Technology;

namespace Pulsar4X.Components
{
    public class ComponentDesignProperty
    {
        // Formula text must use a '.' decimal separator. InvariantCulture does that and
        // works when Linux releases run with InvariantGlobalization (no libicu / no en-GB).
        private readonly CultureInfo _toStringCulture = CultureInfo.InvariantCulture;

        private ComponentTemplatePropertyBlueprint _templateSD;
        public string Name { get { return _templateSD.Name; } }

        public string Unit { get { return _templateSD.Units; } }
        public GuiHint GuiHint { get { return _templateSD.GuiHint; } }
        public string PairedPropertyName { get { return _templateSD.PairedPropertyName; } }

        /// <summary>The template asks for a log-scale slider that snaps to the step.</summary>
        public bool LogScale { get { return _templateSD.LogScale; } }

        /// <summary>Which way a change of this value is an improvement, from the template; Unset when it does not say.</summary>
        public BetterWhen Better { get { return _templateSD.Better; } }

        /// <summary>The partner of a linked pair of inputs (volume and radius), or null.</summary>
        public string LinkedPropertyName { get { return _templateSD.LinkedPropertyName; } }

        /// <summary>
        /// True while this property of a linked pair follows its partner (the partner is the input). A derived one
        /// is not saved as an input: replaying the partner gives it back.
        /// </summary>
        public bool IsLinkDerived { get; private set; }
        public bool IsEnabled {
            get
            {
                if (IsEnabledFormula == null)
                    return true;
                IsEnabledFormula.Evaluate();
                return IsEnabledFormula.BoolResult;
            }
        }

        /// <summary>
        /// this is the IComponentDesignAttribute type
        /// </summary>
        public Type AttributeType;

        public Type EnumType;
        public int ListSelection;
        //public BaseDataBlob DataBlob;
        internal ComponentDesigner ParentComponent;
        
        public ComponentDesignProperty(ComponentDesigner parentComponent, ComponentTemplatePropertyBlueprint templateAtb, FactionDataStore factionDataStore, FactionTechDB factionTech)
        {
            ParentComponent = parentComponent;
            _templateSD = templateAtb;

            if (_templateSD.PropertyFormula != null)
            {
                Formula = new ChainedExpression(_templateSD.PropertyFormula, this, factionDataStore, factionTech);
            }
            IsLinkDerived = !string.IsNullOrEmpty(_templateSD.LinkedFormula) && _templateSD.PropertyFormula == _templateSD.LinkedFormula;

            if (!string.IsNullOrEmpty(_templateSD.DescriptionFormula ))
            {
                DescriptionFormula = new ChainedExpression(_templateSD.DescriptionFormula, this, factionDataStore, factionTech);
            }

            if (_templateSD.DataDict != null )
            {
                GuidDictionary = new Dictionary<string, ChainedExpression>();
                if (GuiHint == GuiHint.GuiTechSelectionList)
                {
                    foreach (var kvp in _templateSD.DataDict)
                    {
                        if(factionDataStore.Techs.ContainsKey(kvp.Key))
                        {
                            Tech techSD = factionDataStore.Techs[kvp.Key];
                            GuidDictionary.Add(kvp.Key, new ChainedExpression(techSD.TechDataFormula().ToString(), this, factionDataStore, factionTech));
                        }
                    }
                }
                else
                {
                    foreach (var kvp in _templateSD.DataDict)
                    {
                        GuidDictionary.Add(kvp.Key, new ChainedExpression(kvp.Value, this, factionDataStore, factionTech));
                    }
                }
            }
            // Initialize bounds whenever the template declares them. The GuiHint controls how
            // the property is *rendered*, not whether it has bounds — a property paired as the
            // upper half of a range slider uses GuiHint.None but still needs Min/Max/Step so
            // saved values can be loaded and clamped via SetValueFromInput.
            bool needsBounds = GuiHint == GuiHint.GuiSelectionMaxMin
                || GuiHint == GuiHint.GuiSelectionMaxMinInt
                || GuiHint == GuiHint.GuiSelectionMinMaxRange
                || !string.IsNullOrEmpty(_templateSD.MinFormula)
                || !string.IsNullOrEmpty(_templateSD.MaxFormula);
            if (needsBounds)
            {
                if (!string.IsNullOrEmpty(_templateSD.MaxFormula))
                    MaxValueFormula = new ChainedExpression(_templateSD.MaxFormula, this, factionDataStore, factionTech);
                if (!string.IsNullOrEmpty(_templateSD.MinFormula))
                    MinValueFormula = new ChainedExpression(_templateSD.MinFormula, this, factionDataStore, factionTech);
                if (!string.IsNullOrEmpty(_templateSD.StepFormula))
                    StepValueFormula = new ChainedExpression(_templateSD.StepFormula, this, factionDataStore, factionTech);
            }
            if (!string.IsNullOrEmpty(_templateSD.MaxRangeFormula))
                MaxRangeFormula = new ChainedExpression(_templateSD.MaxRangeFormula, this, factionDataStore, factionTech);
            if (!string.IsNullOrEmpty(_templateSD.GapMinFormula) && !string.IsNullOrEmpty(_templateSD.GapMaxFormula))
            {
                GapMinFormula = new ChainedExpression(_templateSD.GapMinFormula, this, factionDataStore, factionTech);
                GapMaxFormula = new ChainedExpression(_templateSD.GapMaxFormula, this, factionDataStore, factionTech);
            }
            if (_templateSD.AttributeType != null)
            {
                AttributeType = Type.GetType(_templateSD.AttributeType);
                if(AttributeType == null)
                    throw new Exception("Attribute Type Error. Attribute type not found: " + _templateSD.AttributeType + ". Try checking the namespace.");
            }

            if (GuiHint == GuiHint.GuiEnumSelectionList)
            {
                MaxValueFormula = new ChainedExpression(_templateSD.MaxFormula, this, factionDataStore, factionTech);
                MinValueFormula = new ChainedExpression(_templateSD.MinFormula, this, factionDataStore, factionTech);
                StepValueFormula = new ChainedExpression(_templateSD.StepFormula, this, factionDataStore, factionTech);
                SetMax();
                SetMin();
                SetStep();
                EnumType = Type.GetType(_templateSD.EnumTypeName);
                if(EnumType == null)
                    throw new Exception("EnumTypeName not found: " + _templateSD.EnumTypeName);
                //don't allow a value less than 0
                if (MinValue < 0)
                    MinValue = 0;
                //Dont set a max value above the enum's largest value.
                MaxValue = Math.Min(MaxValue, Enum.GetValues(EnumType).Cast<object>().Max(v => Convert.ToInt32(v)));

                ListSelection = (int)Value - (int)MinValue;
                //string[] names = Enum.GetNames(EnumType);
            }

            if (_templateSD.GuiIsEnabledFormula != null)
            {
                IsEnabledFormula = new ChainedExpression(_templateSD.GuiIsEnabledFormula, this, factionDataStore, factionTech);
            }

            if (GuiHint == GuiHint.GuiOrdnanceSelectionList)
            {

            }
        }

        internal ChainedExpression DescriptionFormula { get; set; }
        public string Description
        {
            get
            {
                if (DescriptionFormula == null)
                    return "";
                else
                    return DescriptionFormula.StrResult;
            }
        }

        internal ChainedExpression IsEnabledFormula { get; set; }
        public void RecalcIsEnabled()
        {
            IsEnabledFormula.Evaluate();
        }

        public Dictionary<string, ChainedExpression> GuidDictionary;

        public void SetValueFromDictionaryExpression(string key)
        {
            // Keep this property's Formula object so dependants (Power Draw, crew, etc.)
            // still re-evaluate. Replacing Formula used to leave those stats stale after
            // a dropdown change, because PropertyValue only re-evaluates a null Result.
            var selected = GuidDictionary[key];
            if (!ReferenceEquals(Formula, selected))
            {
                Formula.ReplaceExpression(selected.RawExpressionString);
                Formula.Evaluate();
            }
            ParentComponent.SetAttributes();
        }

        public void SetValueFromGuidList(Guid techguid)
        {
            Formula.ReplaceExpression("TechData('" + techguid + "')");
            ParentComponent.SetAttributes();
        }

        public void SetValueFromComponentList(Guid componentID)
        {
            Formula.ReplaceExpression("'" + componentID + "'");
            ParentComponent.SetAttributes();
        }

        public void SetValueFromGuid(Guid id)
        {
            Formula.ReplaceExpression("GuidString('" + id.ToString() + "')");
            Formula.Evaluate();
            ParentComponent.SetAttributes();
        }

        public void SetValueFromString(string id)
        {
            Formula.ReplaceExpression("'" + id + "'");
            Formula.Evaluate();
            ParentComponent.SetAttributes();
        }

        internal ChainedExpression Formula { get; set; }
        public void SetValue()
        {
            Formula.Evaluate();
            //ParentComponent.SetAttributes();
        }

        public void SetValueFromInput(double input, bool clampToTrack = true)
        {
            Debug.Assert(GuiHint != GuiHint.GuiTextDisplay || GuiHint != GuiHint.None, Name + " is not an editable value");
            // A saved design keeps the numbers it stored. The designer slider still clamps.
            if (clampToTrack)
            {
                SetMin();
                SetMax();
                if (input < MinValue)
                    input = MinValue;
                else if (input > MaxValue)
                    input = MaxValue;
            }
            // A whole-number slider stores a whole number, whoever sets it.
            if (GuiHint == GuiHint.GuiSelectionMaxMinInt)
                input = Math.Round(input, MidpointRounding.AwayFromZero);
            // One of a linked pair becomes the input: it stops following its partner (the stale dependency
            // would make the two formulas update each other forever) and the partner follows it.
            ComponentDesignProperty? partner = null;
            if (!string.IsNullOrEmpty(LinkedPropertyName))
                ParentComponent.ComponentDesignProperties.TryGetValue(LinkedPropertyName, out partner);
            if (partner != null)
                partner.Formula.DependantExpressions.Remove(Formula);

            Formula.ReplaceExpression(input.ToString(_toStringCulture));    //prevents it being reset to the default value on Evaluate;
            Formula.Evaluate();                                             //force dependants to recalc.

            if (partner != null)
            {
                IsLinkDerived = false;
                if (!partner.IsLinkDerived)
                {
                    partner.Formula.ReplaceExpression(partner._templateSD.LinkedFormula);
                    partner.IsLinkDerived = true;
                    partner.Formula.Evaluate();
                }
            }
            ParentComponent.SetAttributes();
        }

        public double Value { get { return Formula.DResult; } }
        public string ValueString {get { return Formula.StrResult; } }

        /// <summary>
        /// The current formula result as text, whether it is a number or a string.
        /// Use this for designer display of <see cref="GuiHint.GuiTextSelectionFormula"/>:
        /// <see cref="Value"/> / <c>DResult</c> throw when the result is a string (mineral UniqueIDs).
        /// Unlike <see cref="ValueString"/> this also stringifies numeric results.
        /// </summary>
        public string ResultAsString
        {
            get
            {
                if (Formula == null)
                    return "";
                if (Formula.Result == null)
                    Formula.Evaluate();
                return Formula.Result?.ToString() ?? "";
            }
        }

        /// <summary>
        /// The DataDict key whose expression matches the current formula result,
        /// or null if this property has no dictionary or no key matches.
        /// For <see cref="GuiHint.GuiTextSelectionFormula"/> this is the dropdown label
        /// (e.g. "Iron"), while <see cref="ValueString"/> is the formula result (e.g. "iron").
        /// </summary>
        public string? SelectedDictionaryKey
        {
            get
            {
                if (GuidDictionary == null || Formula == null)
                    return null;
                if (Formula.Result == null)
                    Formula.Evaluate();
                object? current = Formula.Result;
                foreach (var kvp in GuidDictionary)
                {
                    if (ReferenceEquals(Formula, kvp.Value))
                        return kvp.Key;
                    if (kvp.Value.Result == null)
                        kvp.Value.Evaluate();
                    if (Equals(kvp.Value.Result, current))
                        return kvp.Key;
                }
                return null;
            }
        }

        /// <summary>
        /// Point <see cref="ListSelection"/> at the DataDict entry that matches the
        /// current formula, so a reloaded design's combo shows the saved option.
        /// </summary>
        public void SyncListSelectionFromFormula()
        {
            if (GuidDictionary == null)
                return;
            string? key = SelectedDictionaryKey;
            int i = 0;
            foreach (var kvp in GuidDictionary)
            {
                if (key != null && kvp.Key == key)
                {
                    ListSelection = i;
                    return;
                }
                i++;
            }
        }

        public double MinValue = double.MinValue;
        internal ChainedExpression MinValueFormula { get; set; }
        public void SetMin()
        {
            if (MinValueFormula == null) return;
            MinValueFormula.Evaluate();
            MinValue = MinValueFormula.DResult;
        }
        public double MaxValue = double.MaxValue;
        internal ChainedExpression MaxValueFormula { get; set; }
        public void SetMax()
        {
            if (MaxValueFormula == null) return;
            MaxValueFormula.Evaluate();
            MaxValue = MaxValueFormula.DResult;
        }

        public double StepValue;
        internal ChainedExpression StepValueFormula { get; set; }
        public void SetStep()
        {
            if (StepValueFormula == null) return;
            StepValueFormula.Evaluate();
            StepValue = StepValueFormula.DResult;
        }

        /// <summary>
        /// For GuiSelectionMinMaxRange: the largest allowed difference between this property's
        /// value and its paired partner. double.PositiveInfinity means no gap constraint.
        /// </summary>
        public double MaxRangeValue = double.PositiveInfinity;
        internal ChainedExpression MaxRangeFormula { get; set; }
        public void SetMaxRange()
        {
            if (MaxRangeFormula == null) return;
            MaxRangeFormula.Evaluate();
            MaxRangeValue = MaxRangeFormula.DResult;
        }

        /// <summary>
        /// For GuiSelectionMinMaxRange: the uncovered stretch of the track (see <see cref="RangeGap"/>). No gap
        /// while GapMaxValue is not above GapMinValue.
        /// </summary>
        public double GapMinValue = 0;
        public double GapMaxValue = 0;
        internal ChainedExpression GapMinFormula { get; set; }
        internal ChainedExpression GapMaxFormula { get; set; }
        public void SetGap()
        {
            if (GapMinFormula == null || GapMaxFormula == null) return;
            GapMinFormula.Evaluate();
            GapMaxFormula.Evaluate();
            GapMinValue = GapMinFormula.DResult;
            GapMaxValue = GapMaxFormula.DResult;
        }

        internal object[] AtbConstrArgs { get; set; }
    }
}