using System.Collections.Generic;
using Newtonsoft.Json.Linq;

// The templates of ground weapons and vehicle engines (basemod groundKitTemplates.json), read by GameEngine/GroundCombat/GroundKitDesigner. See docs/design/ground-kit-templates.md.
namespace Pulsar4X.Blueprints
{
    /// <summary>
    /// A kind of weapon or engine that players design for their soldiers and vehicles: what they can set, and formulas that make a
    /// <see cref="GroundComponentBlueprint"/>, its <see cref="GroundRoundBlueprint"/>s and their ammunition of it. A formula is NCalc's, and names
    /// the <see cref="Properties"/> and the other <see cref="Formulas"/>. A text can have them in braces, with a number format: {CalibreMm:0.##}.
    /// </summary>
    public class GroundKitTemplateBlueprint : Blueprint
    {
        /// <summary>
        /// The <see cref="Kind"/> of a template that the kit designer does not offer: it says how a stock component is adjusted on the unit that has it
        /// (<see cref="Pulsar4X.GroundCombat.GroundFittings"/>). Its <see cref="Component"/> has only the figures that change, and its formulas know
        /// those of the component as it comes by their names with Base in front, and Count.
        /// </summary>
        public const string FittingKind = "Fitting";
        /// <summary>
        /// The <see cref="Kind"/> of the engine templates. An engine is adjusted by the one it was made from on the unit that has it, and no designer makes engines any more; those that
        /// were made, and those in faction profiles, go on.
        /// </summary>
        public const string EngineKind = "Engine";

        public string Name { get; set; } = "";
        /// <summary>What the list of templates files it under.</summary>
        public string Kind { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>The tech that a faction needs for anything made from it, at <see cref="NeedsTechLevel"/> or higher. Empty: none. Single settings can need more (<see cref="GroundKitPropertyBlueprint.Gates"/>).</summary>
        public string NeedsTech { get; set; } = "";
        public int NeedsTechLevel { get; set; } = 1;
        public List<GroundKitPropertyBlueprint> Properties { get; set; } = new();
        /// <summary>By name, in any order.</summary>
        public Dictionary<string, string> Formulas { get; set; } = new();
        /// <summary>For a fitting: what has to be researched before a figure that follows from several settings can be above something.</summary>
        public List<GroundKitLimitBlueprint> Limits { get; set; } = new();
        public List<GroundKitCheckBlueprint> Checks { get; set; } = new();
        public List<GroundKitStatBlueprint> Stats { get; set; } = new();
        /// <summary>What it makes, as in the data of any <see cref="GroundComponentBlueprint"/>, where a text that begins with = is a formula. Without a Kind it is a gun, whose rounds are filled in. All of its SizeM 0: a soldier's.</summary>
        public JObject Component { get; set; } = new();
        /// <summary>For a gun: the first that is there is the one it is made for.</summary>
        public List<GroundKitRoundBlueprint> Rounds { get; set; } = new();
        public List<GroundKitPresetBlueprint> Presets { get; set; } = new();
        /// <summary>For the fitting of a component that comes in pairs, one on each side of the hull. Null: one is one.</summary>
        public GroundKitPairBlueprint? Pair { get; set; }
        /// <summary>For the fitting of one without a <see cref="Pair"/>: the most of it that a design can have. Null: any number.</summary>
        public int? Most { get; set; }
        /// <summary>For the fitting of one that a design can have several of: what the slider for their number is called, and what it says. Empty: there is no slider.</summary>
        public string CountName { get; set; } = "";
        public string CountText { get; set; } = "";
    }

    /// <summary>
    /// A component that always has its like on the other side: every one of it in the list of a design is a pair, and its formulas make one side. With properties that
    /// each can have a value of its own for (<see cref="GroundKitPropertyBlueprint.Each"/>), it is the n-th pair that has one.
    /// </summary>
    public class GroundKitPairBlueprint
    {
        public int Most { get; set; } = 20;
        /// <summary>What there is of it, for the list of parts: "{Wheels:0} road wheels a side".</summary>
        public string Text { get; set; } = "";
    }

    /// <summary>Something the player sets: a slider, a choice or a switch.</summary>
    public class GroundKitPropertyBlueprint
    {
        /// <summary>What formulas call it.</summary>
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Unit { get; set; } = "";
        public double Min { get; set; }
        public double Max { get; set; }
        public double Step { get; set; }
        public double Default { get; set; }
        /// <summary>Equal steps of the slider multiply the value.</summary>
        public bool Log { get; set; }
        /// <summary>A switch: 0 or 1.</summary>
        public bool Toggle { get; set; }
        /// <summary>A choice: the value is the place in this list, from 0.</summary>
        public List<string> Options { get; set; } = new();
        /// <summary>For a fitting: each of the part on a unit, or each pair of it, can have a value of its own (<see cref="Pulsar4X.Api.GroundDesignSpec.OwnKey"/>).</summary>
        public bool Each { get; set; }
        /// <summary>Of a weapon: a formula that says when this can be set at all. When it is not so, the designer does not show it and it counts as its <see cref="Default"/>. It must not hang on a property that has one itself. Empty: always.</summary>
        public string When { get; set; } = "";
        /// <summary>What has to be researched before some of its values can be set.</summary>
        public List<GroundKitGateBlueprint> Gates { get; set; } = new();
    }

    /// <summary>A tech that a faction needs for some values of a property: those above <see cref="Over"/> (a switch that is on is above 0), or one <see cref="Option"/> of a choice.</summary>
    public class GroundKitGateBlueprint
    {
        public double Over { get; set; }
        /// <summary>For a choice: the place in its list, from 0. Then <see cref="Over"/> does not count.</summary>
        public int? Option { get; set; }
        public string NeedsTech { get; set; } = "";
        public int NeedsTechLevel { get; set; } = 1;

        public bool AppliesTo(double value) => Option is { } option ? value == option : value > Over;
    }

    /// <summary>A tech that a faction needs for a <see cref="Formula"/> above <see cref="GroundKitGateBlueprint.Over"/>, as the weight of a set of tracks.</summary>
    public class GroundKitLimitBlueprint : GroundKitGateBlueprint
    {
        /// <summary>What the player reads: "Weight of a track set".</summary>
        public string Name { get; set; } = "";
        public string Formula { get; set; } = "";
        public string Unit { get; set; } = "";
    }

    /// <summary>Something that keeps it from being built.</summary>
    public class GroundKitCheckBlueprint
    {
        /// <summary>A formula that is true, or not 0, when it is wrong.</summary>
        public string When { get; set; } = "";
        public string Text { get; set; } = "";
    }

    public class GroundKitStatBlueprint
    {
        public string Name { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>A formula; empty for always.</summary>
        public string When { get; set; } = "";
    }

    public class GroundKitRoundBlueprint
    {
        /// <summary>Ends the ids of the round and its ammunition.</summary>
        public string Id { get; set; } = "";
        /// <summary>A formula; empty for always.</summary>
        public string When { get; set; } = "";
        /// <summary>A formula: how many of its ammunition the unit designer puts with the weapon, as far as there is room.</summary>
        public string Loads { get; set; } = "1";
        /// <summary>As in the data of any <see cref="GroundRoundBlueprint"/>, with formulas.</summary>
        public JObject Round { get; set; } = new();
        /// <summary>The <see cref="GroundComponentBlueprint"/> that holds it, with formulas. Which round it holds is filled in.</summary>
        public JObject Ammunition { get; set; } = new();
    }

    /// <summary>Values to start from; a property that is not named has its default.</summary>
    public class GroundKitPresetBlueprint
    {
        public string Name { get; set; } = "";
        public Dictionary<string, double> Values { get; set; } = new();
    }
}
