using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NCalc;
using NCalc.Domain;
using Pulsar4X.Blueprints;
using Pulsar4X.Energy;
using Pulsar4X.Factions;
using Pulsar4X.Industry;

namespace Pulsar4X.Components
{
    public class ChainedExpression
    {
        private FactionDataStore _factionDataStore;
        private FactionTechDB _factionTechDB;
        private ComponentDesigner _designer;
        private ComponentDesignProperty _designProperty;
        private Expression _expression;

        // ReSharper disable once NotAccessedField.Local (Used for debuging puroposes. though maybe it could be public and shown in the UI?)
        internal string RawExpressionString;

        //this bool is used for tempory created ChainedExpressions that will not have dependants or be dependant. if these are alowed to be dependants they tend to change a dependee's dependant list while itterating.
        private bool _isDependant = true;
        public List<ChainedExpression> DependantExpressions = new List<ChainedExpression>();

        /// <summary>
        /// returns Result as an object. consider using IntResult or DResult
        /// </summary>
        public object Result { get; private set; }

        /// <summary>
        /// This should probilby be avoided, but can be usefull for another formula reading this one, doing another calc, then setting this result again.
        /// Note that doing so will not recalc other dependants.
        /// if I can avoid using this I will remove it.
        /// </summary>
        internal object SetResult { set { Result = value; } }

        /// <summary>
        /// Returns Result as an Int. note that if the result was a double you will loose the fraction (ie 1.8 will be 1)
        /// Getting this will fire the Evaluate if Result is null (but won't know if it's old)
        /// </summary>
        public int IntResult
        {
            get
            {
                switch (Result)
                {
                    case null:
                        Evaluate();
                        if(Result is null)
                            throw new Exception("Result type is unexpectedly null");
                        else
                            return IntResult;
                    case double val:
                        return (int)val;
                    case float val:
                        return (int)val;
                    case decimal val:
                        return (int)val;
                    case long val:
                        return Convert.ToInt32(val);
                    case int val:
                        return val;
                    default:
                        throw new Exception("Unexpected Result data Type " + Result.GetType() + " is not double or int");

                }
            }
        }

        /// <summary>
        /// Returns Result as a Long. note that if the result was a double you will loose the fraction (ie 1.8 will be 1)
        /// Getting this will fire the Evaluate if Result is null (but won't know if it's old)
        /// </summary>
        public long LongResult
        {
            get
            {
                switch (Result)
                {
                    case null:
                        Evaluate();
                        if (Result is null)
                            throw new Exception("Result type is unexpectedly null");
                        else
                            return LongResult;
                    case double val:
                        return (long)val;
                    case float val:
                        return (long)val;
                    case decimal val:
                        return (long)val;
                    case int val:
                        return Convert.ToInt64(val);
                    case long val:
                        return val;
                    default:
                        throw new Exception("Unexpected Result data Type " + Result.GetType() + " is not double or long");

                }
            }
        }

        /// <summary>
        /// Returns Result as a double
        /// Getting this will fire the Evaluate if Result is null (but won't know if its old)
        /// </summary>
        public double DResult
        {
            get
            {
                switch (Result)
                {
                    case null:
                        Evaluate();
                        if(Result is null)
                            throw new Exception("Result type is unexpectedly null");
                        else
                            return DResult;
                    case double val:
                        return val;
                    case float val:
                        return val;
                    case decimal val:
                        return (double)val;
                    case int val:
                        return val;
                    default:
                        throw new Exception("Unexpected Result data Type " + Result.GetType() + " is not double or int");

                }
            }
        }


        public bool BoolResult
        {
            get{
                switch (Result)
                {
                 case null:
                     Evaluate();
                     if(Result is null)
                        throw new Exception("Result type is unexpectedly null");
                     else
                         return BoolResult;
                 case bool val:
                     return val;
                 default:
                     throw new Exception("Unexpected Result data Type " + Result.GetType() + " is not a boolian value");

                }
            }
        }

        public string StrResult
        {
            get{
                switch (Result)
                {
                    case null:
                        Evaluate();
                        if(Result is null)
                            throw new Exception("Result type is unexpectedly null");
                        else
                            return StrResult;
                    case string val:
                        return val;
                    default:
                        try
                        {
                            return (string)Result;
                        }
                        catch
                        {
                            throw new Exception("Unexpected Result data Type " + Result.GetType() + " could not be cast to a string");
                        }

                }
            }
        }

        /// <summary>
        /// Evaluates the expression and updates the Result.
        /// will also cause any other dependant ChainedExpressions to evaluate.
        /// </summary>
        internal void Evaluate()
        {
            Result = _expression.Evaluate();
            // Snapshot: a dependant (e.g. a Text() description) may register new temporary
            // expressions on this list while it is being evaluated.
            foreach (var dependant in DependantExpressions.ToArray())
            {
                dependant.Evaluate();
            }

        }

        internal bool HasErrors()
        {
            return _expression.HasErrors();
        }

        internal string Error()
        {
            return _expression.Error;
        }

        internal ChainedExpression(string expressionString, ComponentDesigner designer, FactionDataStore factionTech, FactionTechDB factionTechDB)
        {
            _factionDataStore = factionTech;
            _factionTechDB = factionTechDB;
            _designer = designer;
            ReplaceExpression(expressionString);
        }

        /// <summary>
        /// Primary Constructor for ComponentDesignAbilityDB
        /// </summary>
        /// <param name="expressionString"></param>
        /// <param name="designAbility"></param>
        /// <param name="factionTech"></param>
        /// <param name="staticDataStore"></param>
        internal ChainedExpression(string expressionString, ComponentDesignProperty designAbility, FactionDataStore factionTech, FactionTechDB factionTechDB)
        {
            _factionDataStore = factionTech;
            _factionTechDB = factionTechDB;
            _designer = designAbility.ParentComponent;
            _designProperty = designAbility;
            ReplaceExpression(expressionString);
        }

        /// <summary>
        /// a private constructor that is used internaly for a one use Expression
        /// </summary>
        /// <param name="expression"></param>
        /// <param name="designer"></param>
        /// <param name="factionTech"></param>
        /// <param name="staticDataStore"></param>
        private ChainedExpression(Expression expression, ComponentDesigner designer, FactionDataStore factionTech, FactionTechDB factionTechDB)
        {
            _isDependant = false;
            _factionDataStore = factionTech;
            _factionTechDB = factionTechDB;
            _designer = designer;
            _expression = expression;
            SetupExpression();

        }

        /// <summary>
        /// a private constructor that is used internaly for a one use Expression
        /// </summary>
        /// <param name="expression"></param>
        /// <param name="designAbility"></param>
        /// <param name="factionTech"></param>
        /// <param name="staticDataStore"></param>
        private ChainedExpression(Expression expression, ComponentDesignProperty designAbility, FactionDataStore factionTech, FactionTechDB factionTechDB)
        {
            _isDependant = false;
            _factionDataStore = factionTech;
            _factionTechDB = factionTechDB;
            _designer = designAbility.ParentComponent;
            _designProperty = designAbility;
            _expression = expression;
            SetupExpression();
        }

        /// <summary>
        /// replaces the expression with a new expression, without having to recreate the whole chainedExpression with deisgn, tech, staticdata.
        /// </summary>
        /// <param name="expressionString"></param>
        internal void ReplaceExpression(string expressionString)
        {
            RawExpressionString = expressionString;
            _expression = NewExpression(expressionString);
            SetupExpression();
        }

        /// <summary>
        /// Parsed formulas by their text. NCalc's own cache holds its trees by weak reference, so in practice every new
        /// Expression parsed its string again (most of the time of building a component design, and of a new game).
        /// A tree is only read when evaluated, so one is shared by every Expression made from the same text.
        /// A formula that does not parse is stored as null and made the old way, so its Expression reports the error.
        /// </summary>
        private static readonly ConcurrentDictionary<string, LogicalExpression?> ParsedFormulas = new();

        private static Expression NewExpression(string expressionString)
        {
            var parsed = ParsedFormulas.GetOrAdd(expressionString, static text =>
            {
                try { return Expression.Compile(text, true); }
                catch (EvaluationException) { return null; }
            });
            return parsed != null ? new Expression(parsed) : new Expression(expressionString);
        }

        /// <summary>
        /// it's better to use the string version of this, as that will store the original string.
        /// </summary>
        /// <param name="expression"></param>
        internal void ReplaceExpression(Expression expression)
        {

            _expression = expression;
            SetupExpression();
            RawExpressionString = _expression.ParsedExpression.ToString();
        }

        /// <summary>
        /// adds this to the given ChainedExpressions dependants list.
        /// </summary>
        /// <param name="dependee"></param>
        private void MakeThisDependant(ChainedExpression dependee)
        {
            if (!dependee.DependantExpressions.Contains(this) && _isDependant)
                dependee.DependantExpressions.Add(this);
        }

        /// <summary>
        /// adds teh given exression to this expressions dependant list
        /// </summary>
        /// <param name="dependant"></param>
        public void AddDependee(ChainedExpression dependant)
        {
            if (!DependantExpressions.Contains(dependant) && dependant._isDependant)
                DependantExpressions.Add(dependant);
        }


        /// <summary>
        /// sets the function and parameter stuff.
        /// https://github.com/ncalc/ncalc/wiki/Parameters
        /// </summary>
        private void SetupExpression()
        {
            _expression.EvaluateFunction += NCalcPulsarFunctions;
            _expression.EvaluateParameter += NCalcPulsarParameters;

            //put extra parameters that don't require extra processing here.ie:
            //_expression.Parameters["X"] = 5;
        }


        /// <summary>
        /// extra parameters that requre additional stuff done go here
        /// </summary>
        /// <param name="name"></param>
        /// <param name="args"></param>
        private void NCalcPulsarParameters(string name, ParameterArgs args)
        {

            switch (name)
            {
                case "Pi":
                    args.Result = Math.PI;
                    break;

                case "Mass":
                    MakeThisDependant(_designer.MassFormula); //we do this so that when the mass value changes, whatever formula is referencing mass gets updated also.
                    args.Result = (double)_designer.MassValue; //this is the resulting value from the mass value.
                    break;

                case "Volume_km3":

                    MakeThisDependant(_designer.VolumeFormula);
                    args.Result = _designer.VolumeM3Value;
                    break;
                case "Crew":
                    MakeThisDependant(_designer.CrewFormula);
                    args.Result = _designer.CrewReqValue;
                    break;

                case "HTK":
                    MakeThisDependant(_designer.DestructionPercentFormula);
                    args.Result = _designer.DestructionPercentValue;
                    break;

                case "ResearchCost":
                    MakeThisDependant(_designer.ResearchCostFormula);
                    args.Result = _designer.ResearchCostValue;
                    break;

                case "ResourceCosts":
                    foreach (var formula in _designer.ResourceCostFormulas.Values)
                    {
                        MakeThisDependant(formula);
                    }

                    args.Result = _designer.ResourceCostValues;
                    break;

                case "MineralCosts":
                    foreach (var formula in _designer.ResourceCostFormulas.Values)
                    {
                        MakeThisDependant(formula);
                    }

                    args.Result = _designer.ResourceCostValues;
                    break;

                case "CreditCost":
                    MakeThisDependant(_designer.CreditCostFormula);
                    args.Result = _designer.ResearchCostValue;
                    break;

                case "GuidDict":
                    var dict = new Dictionary<string, double>();
                    foreach (var (key, expression) in _designProperty.GuidDictionary)
                    {
                        dict.Add(key, expression.DResult);
                    }

                    args.Result = dict;
                    break;
            }
        }


        IEnumerable<SolarCellBlueprint> CellMaterials(object cells)
            => ((SolarCellStack)cells).Layers.Select(l => _factionDataStore.SolarCell(l.Material));

        /// <summary>
        /// extra custom functinos go in here.
        /// </summary>
        /// <param name="name"></param>
        /// <param name="args"></param>
        private void NCalcPulsarFunctions(string name, FunctionArgs args)
        {
            string key = "Unknown Key";
            int index = -1;
            string techID;
            string typeID;

            switch (name)
            {
                case "PropertyValue":
                    try
                    {
                        key = (string)args.Parameters[0].Evaluate();

                        ChainedExpression result = _designer.ComponentDesignProperties[key].Formula;
                        if (result.Result == null)
                            result.Evaluate();
                        MakeThisDependant(result);
                        args.Result = result.Result;
                    }
                    catch (KeyNotFoundException e)
                    {

                        throw new Exception("Cannot find an PropertyValue named " + key + ", in " + _designer.Name + " " + e);
                    }

                    //TODO: the two catches below will be unnesiary once ComponentDesignAttributeList is gone.
                    catch (InvalidCastException e)
                    {
                        throw new Exception("Parameter must be an intiger. " + e);
                    }
                    catch (IndexOutOfRangeException e)
                    {
                        throw new Exception("This component does not have an ComponentAbilitySD at index " + index + ". " + e);
                    }
                    break;

                case "SetPropertyValue": //I might remove this..
                    try
                    {
                        key = (string)args.Parameters[0].Evaluate();

                        ChainedExpression expression = _designer.ComponentDesignProperties[key].Formula;
                        expression.SetResult = args.Parameters[1].Evaluate();
                    }
                    //TODO: maybe log this catch and throw the component out. (instead of throwing)
                    catch (KeyNotFoundException e)
                    {
                        throw new Exception("Cannot find an PropertyValue named " + key + ". " + e);
                    }

                    //TODO: the two catches below will be unnesiary once ComponentDesignAttributeList is gone.
                    catch (InvalidCastException e)
                    {
                        throw new Exception("Parameter must be an intiger. " + e);
                    }
                    catch (IndexOutOfRangeException e)
                    {
                        throw new Exception("This component does not have an ComponentAbilitySD at index " + index + ". " + e);
                    }

                    break;

                case "EnumDict":
                    string typeAsString = (string)args.Parameters[0].Evaluate();
                    Type? type = Type.GetType(typeAsString);
                    if (type == null)
                    {
                        throw new Exception("Type not found: " + typeAsString + " Check spelling and namespaces");
                    }

                    Type dictType = typeof(Dictionary<,>).MakeGenericType(type, typeof(double));
                    dynamic? dict = Activator.CreateInstance(dictType);

                    Type enumDictType = typeof(Dictionary<,>).MakeGenericType(typeof(string), type);
                    dynamic? enumConstants = Activator.CreateInstance(enumDictType);
                    foreach (dynamic value in Enum.GetValues(type))
                    {
                        enumConstants.Add(Enum.GetName(type, value), value);
                    }

                    foreach (var kvp in _designProperty.GuidDictionary)
                    {
                        dynamic keyd = enumConstants[(string)kvp.Key];
                        dict.Add(keyd, kvp.Value.DResult);
                    }

                    args.Result = dict;
                    break;

                case "Text":
                    var text = "";
                    foreach (var argParam in args.Parameters)
                    {
                        var argExpression = new ChainedExpression(argParam, _designProperty, _factionDataStore, _factionTechDB);
                        argExpression._isDependant = false;
                        argExpression.Evaluate();
                        text += argExpression.Result;
                    }
                    args.Result = text;
                    break;

                case "TechData":
                    techID = (string)args.EvaluateParameters()[0];
                    // A tech the faction has not opened yet counts at level 0.
                    var tech = _factionDataStore.Techs.TryGetValue(techID, out var openTech) && openTech != null
                        ? openTech
                        : _factionDataStore.LockedTechs[techID];
                    args.Result = tech.TechDataFormula();
                    break;

                //Returns the tech level for the given guid
                case "TechLevel":
                    techID = (string)args.EvaluateParameters()[0];
                    if (_factionDataStore.Techs.ContainsKey(techID))
                        args.Result = _factionDataStore.Techs[techID].Level;
                    else args.Result = 0;
                    break;
                //currently not used, but an future experiment to pass the CargoTypeSD as a parameter
                case "CargoType":
                    typeID = (string)args.EvaluateParameters()[0];
                    CargoTypeBlueprint typeSD = _factionDataStore.CargoTypes[typeID];
                    args.Result = typeSD;
                    break;
                //used for datablob args for when a guid is required as a parameter
                case "UniqueID":
                    typeID = (string)args.EvaluateParameters()[0];
                    args.Result = typeID;
                    break;

                //This sets the DatablobArgs. it's up to the user to ensure the right number of args for a specific datablob
                //The datablob will be the one defined in designAbility.AttributeType
                //TODO document blobs and what args they take!!
                case "AtbConstrArgs":
                    if (_designProperty.AttributeType == null)
                        throw new Exception( _designProperty.Name +" does not have a type defined! define an AttributeType for this Attribute!");
                    //_designAbility.AtbConstrArgs = new List<double>();
                    List<object> argList = new List<object>();
                    foreach (var argParam in args.Parameters)
                    {
                        ChainedExpression argExpression = new ChainedExpression(argParam, _designProperty, _factionDataStore, _factionTechDB);
                        argExpression._isDependant = false;
                        argExpression.Evaluate();
                        argList.Add(argExpression.Result);
                    }

                    _designProperty.AtbConstrArgs = argList.ToArray();
                    args.Result = argList;
                    break;
                case "ExhaustVelocityLookup":
                    var cargo = (ProcessedMaterialBlueprint?)_factionDataStore.CargoGoods.GetAny((string)args.EvaluateParameters()[0]);
                    Expression dataExpression = new Expression(cargo.Formulas["ExhaustVelocity"]);
                    args.Result = dataExpression.Evaluate();
                    break;
                // Chemical energy of a propellant mix, kJ per kg of fuel and oxidiser (the material's
                // "ChemicalEnergy" formula). 0 for a material without one.
                case "ChemicalEnergyLookup":
                {
                    string fuelId = (string)args.EvaluateParameters()[0];
                    var fuel = (_factionDataStore.CargoGoods.GetAny(fuelId) ?? _factionDataStore.LockedCargoGoods.GetAny(fuelId)) as ProcessedMaterialBlueprint;
                    double energy = 0;
                    if (fuel?.Formulas != null && fuel.Formulas.TryGetValue("ChemicalEnergy", out var formula))
                        energy = Convert.ToDouble(new Expression(formula).Evaluate());
                    args.Result = energy;
                    break;
                }
                // Dedicated-mine rate map: primary at amount, plus each known by-product at
                // amount * EffectiveFraction(fraction, optional byProductMultiplier).
                // mineralId is a UniqueID ("iron") or the mineral's display Name ("Iron").
                case "MineRateDict":
                {
                    var values = args.EvaluateParameters();
                    if (values == null || values.Length < 2)
                        throw new Exception("MineRateDict(mineralId, amount) needs two arguments");
                    string? id = values[0]?.ToString();
                    double amount = Convert.ToDouble(values[1]);
                    double multiplier = values.Length >= 3 ? Convert.ToDouble(values[2]) : 1;
                    args.Result = MineRates.Dict(_factionDataStore, id, amount, multiplier);
                    break;
                }
                // The cells of a solar panel, as an EnergySolarGenerationAtb takes them, from the designer's choices (SolarPanelInputs).
                case "SolarCells":
                    args.Result = SolarPanelInputs.Cells(_designer, args.EvaluateParameters());
                    break;
                // The cells of a prefab's fold-out panels: PrefabSolarCells(tech factor, layers).
                case "PrefabSolarCells":
                {
                    var values = args.EvaluateParameters();
                    args.Result = _factionDataStore.PrefabSolarCells(Convert.ToInt32(values[1]), Convert.ToDouble(values[0]));
                    break;
                }
                // The layers of such cells together: kg and credits per m², kg of one good per m², how many there are, their names.
                case "SolarCellMass":
                    args.Result = CellMaterials(args.EvaluateParameters()[0]).Sum(m => m.Resources_kgPerM2.Values.Sum());
                    break;
                case "SolarCellCost":
                    args.Result = CellMaterials(args.EvaluateParameters()[0]).Sum(m => m.CreditCost_perM2);
                    break;
                case "SolarCellResource":
                {
                    var values = args.EvaluateParameters();
                    args.Result = CellMaterials(values[0]).Sum(m => m.Resources_kgPerM2.GetValueOrDefault((string)values[1]));
                    break;
                }
                case "SolarCellLayers":
                    args.Result = ((SolarCellStack)args.EvaluateParameters()[0]).Layers.Count;
                    break;
                case "SolarCellNames":
                    args.Result = string.Join(" + ", CellMaterials(args.EvaluateParameters()[0]).Select(m => m.Name));
                    break;
                // The share, 0-1, of the light of a star of this temperature (K) that they turn into power.
                case "SolarEfficiency":
                {
                    var values = args.EvaluateParameters();
                    args.Result = ((SolarCellStack)values[0]).Efficiency(Convert.ToDouble(values[1]));
                    break;
                }
                // 1 + sum of known effective by-product fractions, for power draw on a dedicated mine.
                case "MineRateFactor":
                {
                    var values = args.EvaluateParameters();
                    if (values == null || values.Length < 1)
                        throw new Exception("MineRateFactor(mineralId) needs a mineral id");
                    double multiplier = values.Length >= 2 ? Convert.ToDouble(values[1]) : 1;
                    args.Result = MineRates.Factor(_factionDataStore, values[0]?.ToString(), multiplier);
                    break;
                }
            }
        }
    }
}
