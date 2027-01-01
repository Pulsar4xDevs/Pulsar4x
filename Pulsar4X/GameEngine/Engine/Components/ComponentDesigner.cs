using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.Technology;
using Pulsar4X.Api;

namespace Pulsar4X.Components
{
    /// <summary>
    /// This object is what the UI manipulates to create a player design
    /// the ComponentDesignData is then set.
    /// </summary>
    public class ComponentDesigner
    {
        ComponentDesign _design = new ComponentDesign();
        internal static bool StartResearched = false;
        public ComponentDesigner(ComponentTemplateBlueprint componentSD, FactionDataStore factionDataStore, FactionTechDB factionTech, string? uniqueId = null)
        {
            TemplateName = componentSD.Name;
            TemplateID = componentSD.UniqueID;
            Name = componentSD.Name;
            if(!string.IsNullOrEmpty( componentSD.ComponentType))
                _design.ComponentType = componentSD.ComponentType;
            _design.UniqueID = uniqueId ?? Guid.NewGuid().ToString();

            // Description is optional: a template without one gets an empty description.
            componentSD.Formulas.TryGetValue("Description", out var descriptionFormula);
            if(!string.IsNullOrEmpty(descriptionFormula) && descriptionFormula[0] == '\'')
            {
                _design.Description = EvaluateDescription(new ChainedExpression(descriptionFormula, this, factionDataStore, factionTech));
            }
            else
            {
                _design.Description = descriptionFormula ?? "";
            }
            MassFormula = new ChainedExpression(componentSD.Formulas["Mass"], this, factionDataStore, factionTech);
            VolumeFormula = new ChainedExpression(componentSD.Formulas["Volume"], this, factionDataStore, factionTech);
            CrewFormula = new ChainedExpression(componentSD.Formulas["CrewReq"], this, factionDataStore, factionTech);
            DestructionPercentFormula = new ChainedExpression(componentSD.Formulas["HTK"], this, factionDataStore, factionTech);
            ResearchCostFormula = new ChainedExpression(componentSD.Formulas["ResearchCost"], this, factionDataStore, factionTech);
            BuildCostFormula = new ChainedExpression(componentSD.Formulas["BuildPointCost"], this, factionDataStore, factionTech);
            CreditCostFormula = new ChainedExpression(componentSD.Formulas["CreditCost"], this, factionDataStore, factionTech);
            // Optional: templates without an EnergyCost formula get IP x EnergyPerPoint of their type.
            _factionDataStore = factionDataStore;
            if (componentSD.Formulas.TryGetValue("EnergyCost", out var energyFormula) && !string.IsNullOrWhiteSpace(energyFormula))
                EnergyCostFormula = new ChainedExpression(energyFormula, this, factionDataStore, factionTech);
            ComponentMountType = componentSD.MountType;
            IndustryType = componentSD.IndustryTypeID;
            CargoTypeID = componentSD.CargoTypeID;
            _design.CargoTypeID = componentSD.CargoTypeID;
            if (componentSD.MountType.HasFlag(ComponentMountType.PlanetInstallation))
                _design.GuiHints = ConstructableGuiHints.CanBeInstalled;
            if(!string.IsNullOrEmpty(descriptionFormula))
                DescriptionFormula = new ChainedExpression(descriptionFormula, this, factionDataStore, factionTech);

            var resourceCostForulas = new Dictionary<string, ChainedExpression>();

            foreach (var kvp in componentSD.ResourceCost)
            {
                // A locked material (not yet researched or unlocked) is still a valid cost: the design
                // just can't be built until the faction can get it.
                if(factionDataStore.CargoGoods.GetAny(kvp.Key) != null || factionDataStore.LockedCargoGoods.GetAny(kvp.Key) != null)
                    resourceCostForulas.Add(kvp.Key, new ChainedExpression(kvp.Value, this, factionDataStore, factionTech));
                else // Unknown id: log and skip the cost rather than crash the designer.
                    System.Diagnostics.Trace.TraceWarning("Resource {" + kvp.Key + "} not found in resourceCosting for " + this.TemplateName + "; skipping it. It needs to be a mineral, material or component defined in the Data folder.");
            }

            ResourceCostFormulas = resourceCostForulas;

            foreach (var attrbSD in componentSD.Properties)
            {
                ComponentDesignProperty designProperty = new ComponentDesignProperty(this, attrbSD, factionDataStore, factionTech);
                ComponentDesignProperties.Add(designProperty.Name, designProperty);
                if (attrbSD.FormerNames != null)
                {
                    foreach (var formerName in attrbSD.FormerNames)
                        _formerPropertyNames[formerName] = designProperty.Name;
                }
            }

            EvalAll();
        }


        public void SetAttributes()
        {
            EvalAll();
            foreach (var designAttribute in ComponentDesignProperties.Values)
            {
                if (designAttribute.AttributeType != null && designAttribute.IsEnabled)
                {
                    //if (designAttribute.AtbConstrArgs == null)
                    designAttribute.SetValue();  //force recalc.

                    object[] constructorArgs = designAttribute.AtbConstrArgs;
                    try
                    {
                        dynamic? attrbute = (IComponentDesignAttribute?)Activator.CreateInstance(designAttribute.AttributeType, constructorArgs);
                        _design.AttributesByType[attrbute.GetType()] = attrbute;
                    }
                    catch (MissingMethodException e)
                    {
                        string argTypes = "";
                        foreach (var arg in constructorArgs ?? Array.Empty<object>())
                            argTypes += (arg == null ? "null" : arg.GetType() + ": " + arg) + ",\n";

                        string exstr = "The Attribute: " + designAttribute.AttributeType + " in "+ _design.Name + " was found, but the arguments did not match any constructors.\nThe given arguments are:\n"
                                       + argTypes
                                       + "The full exception is as follows:\n" + e;
                        throw new Exception(exstr);
                    }
                }
            }
            // An attribute whose property is now disabled (a dropdown switched away from it, e.g. a prefab's Power Source from
            // solar to RTG) leaves the design, unless an enabled property makes the same attribute type.
            var enabledTypes = ComponentDesignProperties.Values.Where(p => p.AttributeType != null && p.IsEnabled).Select(p => p.AttributeType).ToHashSet();
            foreach (var designAttribute in ComponentDesignProperties.Values)
            {
                if (designAttribute.AttributeType != null && !designAttribute.IsEnabled && !enabledTypes.Contains(designAttribute.AttributeType))
                    _design.AttributesByType.Remove(designAttribute.AttributeType);
            }
        }

        /// <summary>
        /// "Set" and returns the designdata
        /// this also sets up a research item for the design,
        /// and adds it to the factions designs.
        /// </summary>
        /// <returns></returns>
        public ComponentDesign CreateDesign(Entity factionEntity)
        {

            if (!factionEntity.TryGetDataBlob<FactionInfoDB>(out var faction)) throw new KeyNotFoundException(nameof(FactionInfoDB));

            //set up the research
            if (!factionEntity.TryGetDataBlob<FactionTechDB>(out var factionTech)) throw new KeyNotFoundException(nameof(FactionTechDB));
            Tech tech = new Tech()
            {
                UniqueID = "tech-" + _design.UniqueID,
                Name = _design.Name + " Design Research",
                Description = "Research into building " + _design.Name,
                Category = CoreIds.DesignsTechCategory,
                MaxLevel = 1,
                CostFormula = _design.ResearchCostValue.ToString(),
                Faction = factionEntity,
                Design = _design,
                Unlocks = new Dictionary<int, List<string>>() {
                    { 1, new List<string>{ _design.UniqueID } }
                }
            };

            tech.ResearchCost = tech.TechCostFormula();

            _design.TechID = tech.UniqueID;
            faction.Data.Techs.Add(tech.UniqueID, tech);

            SetAttributes();

            var rangePartners = new HashSet<string>();
            foreach (var property in ComponentDesignProperties.Values)
            {
                if (property.GuiHint == GuiHint.GuiSelectionMinMaxRange && !string.IsNullOrEmpty(property.PairedPropertyName))
                    rangePartners.Add(property.PairedPropertyName);
            }

            _design.DisplayProperties = new Dictionary<string, double>();
            foreach (var designAttribute in ComponentDesignProperties.Values)
            {
                var type = designAttribute.AttributeType;
                var hint = designAttribute.GuiHint;
                switch (hint)
                {
                    case GuiHint.GuiSelectionMaxMin:
                    {
                        // Of a linked pair only the input is kept; the other is derived from it on reload.
                        if (!designAttribute.IsLinkDerived)
                            _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(double), designAttribute.Value));
                        break;
                    }
                    case GuiHint.GuiSelectionMaxMinInt:
                    case GuiHint.GuiCheckbox:
                    {
                        _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(int), designAttribute.Value));
                        break;
                    }
                    case GuiHint.GuiSelectionMinMaxRange:
                    {
                        _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(double), designAttribute.Value));
                        break;
                    }
                    case GuiHint.GuiFuelTypeSelection:
                    {
                        _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(string), designAttribute.ValueString));
                        break;
                    }
                    case GuiHint.GuiTextDisplay:
                    {
                        if (designAttribute.IsEnabled)
                        {
                            try
                            {
                                double value = designAttribute.Value;
                                if (double.IsFinite(value))
                                    _design.DisplayProperties[designAttribute.Name] = value;
                            }
                            catch
                            {
                                // Non-numeric display text is not a comparable stat.
                            }
                        }
                        break;
                    }
                    case GuiHint.None:
                    {
                        // Range-slider upper bounds render as GuiHint.None but are player-set;
                        // persist them so reloading an infrastructure design keeps the full window.
                        if (rangePartners.Contains(designAttribute.Name))
                        {
                            try
                            {
                                _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(double), designAttribute.Value));
                            }
                            catch
                            {
                                // A partner that does not evaluate to a number cannot be replayed.
                            }
                        }
                        break;
                    }
                    case 0:
                    {
                        //ignore it, it's not player settable.
                        break;
                    }
                    case GuiHint.GuiEnumSelectionList:
                    {
                        _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(string), designAttribute.Value));
                        break;
                    }
                    default:
                    {
                        _design.TemplatePropertyValues.Add((designAttribute.Name, typeof(string), designAttribute.ValueString));
                        break;
                    }
                }
                
            }
            if(_design.ResearchCostValue == 0 || StartResearched)
            {
                tech.Level = tech.MaxLevel;
                _design.DesignVersion = 1; // researched already: never a prototype
                faction.IndustryDesigns[_design.UniqueID] = _design;
                faction.Data.CargoGoods.Add(_design);
            }
            else
            {
                faction.Data.LockedCargoGoods.Add(_design);
            }

            faction.InternalComponentDesigns[_design.UniqueID] = _design;
            return _design;
        }


        public void EvalAll()
        {
            SetMass();
            SetVolume();
            SetCreditCost();
            SetCrew();
            SetHTK();
            SetResearchCost();
            SetBuildCost();
            SetEnergyCost();
            SetResourceCosts();

        }

        /// <summary>
        /// Why a range pair's band breaks its uncovered stretch (<see cref="RangeGap"/>: a handle inside it, or a
        /// band across it), or why a single slider (a fire control's torch wavelength) sits inside its stretch, or
        /// null when every enabled property keeps it. The server refuses such a design.
        /// </summary>
        public string? RangeGapProblem()
        {
            foreach (var single in ComponentDesignProperties.Values)
            {
                if (single.GuiHint != GuiHint.GuiSelectionMaxMin || !single.IsEnabled)
                    continue;
                single.SetGap();
                if (RangeGap.IsOpen(single.GapMinValue, single.GapMaxValue)
                    && single.Value > single.GapMinValue && single.Value < single.GapMaxValue)
                    return $"{single.Name} ({single.Value:0.###}) lies in {single.GapMinValue:0.###} to "
                        + $"{single.GapMaxValue:0.###}, which nothing researched covers.";
            }
            foreach (var low in ComponentDesignProperties.Values)
            {
                if (low.GuiHint != GuiHint.GuiSelectionMinMaxRange || string.IsNullOrEmpty(low.PairedPropertyName)
                    || !low.IsEnabled
                    || !ComponentDesignProperties.TryGetValue(low.PairedPropertyName, out var high))
                    continue;
                low.SetGap();
                string? problem = RangeGap.Problem(low.Value, high.Value, low.GapMinValue, low.GapMaxValue);
                if (problem != null)
                    return $"{low.Name} to {high.Name} ({low.Value:0.###} to {high.Value:0.###}): {problem}, "
                        + $"{low.GapMinValue:0.###} to {low.GapMaxValue:0.###}, which nothing researched covers.";
            }
            return null;
        }

        public string TemplateName
        {
            get { return _design.TemplateName; }
            set { _design.TemplateName = value; }
        }

        public string TemplateID
        {
            get { return _design.TemplateID; }
            set { _design.TemplateID = value; }
        }

        public string Name
        {
            get { return _design.Name; }
            set { _design.Name = value; }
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



        public long MassValue
        {
            get { return _design.MassPerUnit; }
        }
        internal ChainedExpression MassFormula { get; set; }
        public void SetMass()
        {
            MassFormula.Evaluate();
            // Mass is whole kg: a small design whose formula comes to less than 1 kg (a Prefab Warehouse under
            // about 170 m3 is 0.6 kg) still has mass 1 rather than showing 0 mass.
            long mass = MassFormula.LongResult;
            if (mass == 0 && MassFormula.DResult > 0)
                mass = 1;
            _design.MassPerUnit = mass;
            _design.Density = _design.MassPerUnit / _design.VolumePerUnit;
        }

        /// <summary>The design as the sliders have it now, not yet created: for read-only previews. Do not change or keep it.</summary>
        public ComponentDesign Draft => _design;

        public double VolumeM3Value { get { return _design.VolumePerUnit; } }//TODO: check units are @SI UNITS kg/m^3
        internal ChainedExpression VolumeFormula { get; set; }
        public void SetVolume()
        {
            VolumeFormula.Evaluate();
            _design.VolumePerUnit = VolumeFormula.DResult;
            _design.Density = _design.MassPerUnit / _design.VolumePerUnit;
        }


        public float DestructionPercentValue { get { return _design.DestructionPercent; } }
        internal ChainedExpression DestructionPercentFormula { get; set; }
        public void SetHTK()
        {
            DestructionPercentFormula.Evaluate();
            _design.DestructionPercent = (float)DestructionPercentFormula.DResult;
        }

        public int CrewReqValue { get { return _design.CrewReq ; } }
        internal ChainedExpression CrewFormula { get; set; }
        public void SetCrew()
        {
            CrewFormula.Evaluate();
            _design.CrewReq = CrewFormula.IntResult;
        }

        public long ResearchCostValue { get { return _design.ResearchCostValue; } }
        internal ChainedExpression ResearchCostFormula { get; set; }
        public void SetResearchCost()
        {
            ResearchCostFormula.Evaluate();
            _design.ResearchCostValue = ResearchCostFormula.LongResult;
        }

        public long IndustryPointCostsValue { get { return _design.IndustryPointCosts; } }
        internal ChainedExpression BuildCostFormula { get; set; }
        public void SetBuildCost()
        {
            BuildCostFormula.Evaluate();
            // A small design whose build cost comes to less than 1 point still takes 1 point.
            long buildPoints = BuildCostFormula.LongResult;
            if (buildPoints == 0 && BuildCostFormula.DResult > 0)
                buildPoints = 1;
            _design.IndustryPointCosts = buildPoints;
        }

        readonly FactionDataStore _factionDataStore;
        internal FactionDataStore FactionData => _factionDataStore;

        /// <summary>The solar cells last worked out for this design and the choices they come from (<see cref="SolarPanelInputs.Cells"/>).</summary>
        internal (string Key, SolarCellStack Cells)? LastSolarCells;

        /// <summary>Build energy of one unit, kWh (energy economy phase 3).</summary>
        public double EnergyCostValue => _design.EnergyCost;

        /// <summary>The template's optional "EnergyCost" formula (kWh per unit). Null when the default applies.</summary>
        internal ChainedExpression? EnergyCostFormula { get; set; }

        /// <summary>
        /// Build energy, kWh per unit: the template's EnergyCost formula, or by default
        /// IndustryPointCosts x the industry type's EnergyPerPoint. Run after <see cref="SetBuildCost"/>.
        /// </summary>
        public void SetEnergyCost()
        {
            double kWh;
            if (EnergyCostFormula != null)
            {
                EnergyCostFormula.Evaluate();
                kWh = EnergyCostFormula.DResult;
            }
            else
            {
                kWh = _design.IndustryPointCosts * (_factionDataStore?.EnergyPerPoint(_design.IndustryTypeID) ?? 0);
            }
            _design.EnergyCost = double.IsFinite(kWh) ? Math.Max(0, kWh) : 0;
        }

        public Dictionary<string, long> ResourceCostValues => _design.ResourceCosts;
        internal Dictionary<string, ChainedExpression> ResourceCostFormulas { get; set; }
        public void SetResourceCosts()
        {
            Dictionary<string, long> dict = new Dictionary<string, long>();
            // Lines that come to more than 0 but less than 1 unit (costs are whole units, fractions are cut).
            string? largestFractionId = null;
            double largestFraction = 0;
            foreach (var kvp in ResourceCostFormulas)
            {
                kvp.Value.Evaluate();
                // A line that comes to 0 (e.g. a material the design does not use) is left out.
                if (kvp.Value.LongResult != 0)
                    dict.Add(kvp.Key, kvp.Value.LongResult);
                else if (kvp.Value.DResult > largestFraction)
                {
                    largestFraction = kvp.Value.DResult;
                    largestFractionId = kvp.Key;
                }
            }
            // A small design whose every line cuts to 0 (a Prefab Warehouse under about 400 m3) would cost no
            // resources at all, and industry crashed on such a job ("resources can't cost 0"). It costs 1 unit of
            // the material it uses most.
            if (dict.Count == 0 && largestFractionId != null)
                dict.Add(largestFractionId, 1);
            _design.ResourceCosts = dict;
        }

        /*
        public Dictionary<Guid, int> MineralCostValues => _design.MineralCosts;
        internal Dictionary<Guid, ChainedExpression> MineralCostFormulas { get; set; }
        public void SetMineralCosts()
        {
            Dictionary<Guid,int> dict = new Dictionary<Guid, int>();
            foreach (var kvp in MineralCostFormulas)
            {
                kvp.Value.Evaluate();
                dict.Add(kvp.Key, kvp.Value.IntResult);
            }
            _design.MineralCosts = dict;
        }

        public Dictionary<Guid, int> MaterialCostValues => _design.MaterialCosts;
        internal Dictionary<Guid, ChainedExpression> MaterialCostFormulas { get; set; }
        public void SetMaterialCosts()
        {
            Dictionary<Guid,int> dict = new Dictionary<Guid, int>();
            foreach (var kvp in MaterialCostFormulas)
            {
                kvp.Value.Evaluate();
                dict.Add(kvp.Key, kvp.Value.IntResult);
            }
            _design.MaterialCosts = dict;
        }

        public Dictionary<Guid, int> ComponentCostValues => _design.ComponentCosts;
        internal Dictionary<Guid, ChainedExpression> ComponentCostFormulas { get; set; }
        public void SetComponentCosts()
        {
            Dictionary<Guid,int> dict = new Dictionary<Guid, int>();
            foreach (var kvp in ComponentCostFormulas)
            {
                kvp.Value.Evaluate();
                dict.Add(kvp.Key, kvp.Value.IntResult);
            }
            _design.ComponentCosts = dict;
        }
        */

        public int CreditCostValue => _design.CreditCost;
        internal ChainedExpression CreditCostFormula { get; set; }
        public void SetCreditCost()
        {
            CreditCostFormula.Evaluate();
            _design.CreditCost = CreditCostFormula.IntResult;
        }

        public ComponentMountType ComponentMountType
        {
            get { return _design.ComponentMountType;}
            internal set { _design.ComponentMountType = value; } }
        public string IndustryType
        {
            get { return _design.IndustryTypeID; }
            internal set { _design.IndustryTypeID = value; }
        }
        public string CargoTypeID
        {
            get { return _design.CargoTypeID; }
            internal set { _design.CargoTypeID = value; }
        }

        public string ComponentType
        {
            get { return _design.ComponentType; }
            internal set { _design.ComponentType = value; }
        }

        public Dictionary<string, ComponentDesignProperty> ComponentDesignProperties = new Dictionary<string, ComponentDesignProperty>();

        // Former property name -> current name, from the template's FormerNames.
        Dictionary<string, string> _formerPropertyNames = new Dictionary<string, string>();

        /// <summary>
        /// Finds a property by its name, or by a name it had before a rename, so designs and
        /// saves keyed by the old name still apply.
        /// </summary>
        public bool TryGetProperty(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ComponentDesignProperty? property)
        {
            if (ComponentDesignProperties.TryGetValue(name, out property))
                return true;
            if (_formerPropertyNames.TryGetValue(name, out var currentName))
                return ComponentDesignProperties.TryGetValue(currentName, out property);
            return false;
        }
        public Dictionary<Type, IComponentDesignAttribute> Attributes
        {
            get { return _design.AttributesByType; }
        }

        public T GetAttribute<T>()
            where T : IComponentDesignAttribute
        {
            return (T)_design.AttributesByType[typeof(T)];
        }

        public bool TryGetAttribute<T>(out T attribute)
            where T : IComponentDesignAttribute
        {
            if (Attributes.ContainsKey(typeof(T)))
            {
                attribute = (T)_design.AttributesByType[typeof(T)];
                return true;
            }
            attribute = default(T);
            return false;
        }

        public List<ComponentMountType> GetActiveMountTypes()
        {
            List<ComponentMountType> setFlags = new List<ComponentMountType>();

            foreach (ComponentMountType flag in Enum.GetValues(typeof(ComponentMountType)))
            {
                if (flag != ComponentMountType.None && ComponentMountType.HasFlag(flag))
                {
                    setFlags.Add(flag);
                }
            }

            return setFlags;
        }

        private string EvaluateDescription(ChainedExpression expression)
        {
            expression.Evaluate();

            return expression.StrResult;
        }
    }
}