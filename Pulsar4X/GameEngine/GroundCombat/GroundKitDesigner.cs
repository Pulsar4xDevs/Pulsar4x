using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NCalc;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The designer of ground weapons: a <see cref="GroundKitTemplateBlueprint"/> and what a player has set make a gun, its rounds and their
/// ammunition of a faction's own. They go into the game's own copy of the mod data, as the designs of <see cref="GroundDesigner"/> do, and like
/// those are never changed again.
/// </summary>
public static class GroundKitDesigner
{
    /// <param name="Problem">Empty when it can be built.</param>
    internal sealed record Kit(GroundComponentBlueprint Gun, List<GroundRoundBlueprint> Rounds, List<GroundComponentBlueprint> Ammunition, List<GroundStatView> Stats, string Problem);

    /// <summary>What a template makes of these values. Throws <see cref="ArgumentException"/> when a formula of the template is wrong.</summary>
    internal static Kit Make(GroundKitTemplateBlueprint template, GroundKitSpec spec, string id, int? factionId)
    {
        string name = spec.Name.Trim();
        var values = template.Properties.ToDictionary(p => p.Id, p => ValueOf(p, spec.Values));
        var formulas = new Formulas(template, values, name.Length > 0 ? name : template.Name);

        var gun = formulas.Fill<GroundComponentBlueprint>(template.Component);
        (gun.UniqueID, gun.Name, gun.Kind, gun.OwnerFactionId, gun.Template, gun.TemplateValues) = (id, name, GroundComponentKind.Gun, factionId, template.UniqueID, values);
        var rounds = new List<GroundRoundBlueprint>();
        var ammunition = new List<GroundComponentBlueprint>();
        var loads = new List<(string Id, int Count)>();
        foreach (var kind in template.Rounds.Where(r => formulas.Holds(r.When)))
        {
            var round = formulas.Fill<GroundRoundBlueprint>(kind.Round);
            (round.UniqueID, round.OwnerFactionId) = ($"{id}-{kind.Id}", factionId);
            rounds.Add(round);
            var load = formulas.Fill<GroundComponentBlueprint>(kind.Ammunition);
            (load.UniqueID, load.Kind, load.Round, load.OwnerFactionId) = ($"{id}-{kind.Id}-load", GroundComponentKind.Ammunition, round.UniqueID, factionId);
            ammunition.Add(load);
            loads.Add((load.UniqueID, (int)formulas.Evaluate(kind.Loads)));
        }
        gun.Round = rounds.FirstOrDefault()?.UniqueID ?? "";
        gun.AlsoFires = rounds.Skip(1).Select(r => r.UniqueID).ToList();
        // One of each before a second of any, since they may not all find room.
        for (int i = 0; i < loads.Select(l => l.Count).DefaultIfEmpty(0).Max(); i++)
            gun.StandardLoad.AddRange(loads.Where(l => l.Count > i).Select(l => l.Id));

        string problem = rounds.Count == 0 ? "It needs at least one kind of round." : template.Checks.Where(c => formulas.Holds(c.When)).Select(c => formulas.Text(c.Text)).FirstOrDefault() ?? "";
        var stats = template.Stats.Where(s => formulas.Holds(s.When)).Select(s => new GroundStatView("Weapon", s.Name, formulas.Text(s.Text))).ToList();
        foreach (var (round, load) in rounds.Zip(ammunition))
            stats.Add(new GroundStatView("Rounds", round.Name, (round.Beam is { } beam ? $"{Energy(beam.EnergyJ)} a pulse, {beam.SpotRadiusM * 2000:0.#} mm spot"
                : $"{Weight(round.MassKg)} at {round.MuzzleSpeedMs:0} m/s, {Energy(round.MassKg * round.MuzzleSpeedMs * round.MuzzleSpeedMs / 2)}")
                + (round.Burst is { BlastKg: > 0 } burst ? $", bursts like {burst.BlastKg:0.#} kg of TNT" : round.Burst != null ? ", bursts" : round.Smoke > 0 ? ", smoke" : "") + $"; {load.Rounds} weigh {Weight(load.MassKg)}"));
        return new Kit(gun, rounds, ammunition, stats, problem);

        static string Weight(double kg) => kg < 1 ? $"{kg * 1000:0.#} g" : kg < 1000 ? $"{kg:0.#} kg" : $"{kg / 1000:0.0} t";
        static string Energy(double joule) => joule < 1e5 ? $"{joule / 1000:0.0} kJ" : $"{joule / 1e6:0.0} MJ";
    }

    /// <summary>What was set for a property, brought to what it can be.</summary>
    static double ValueOf(GroundKitPropertyBlueprint property, IReadOnlyDictionary<string, double> values)
    {
        if (!values.TryGetValue(property.Id, out double value) || !double.IsFinite(value))
            value = property.Default;
        return property.Toggle ? value != 0 ? 1 : 0
            : property.Options.Count > 0 ? Math.Clamp(Math.Round(value), 0, property.Options.Count - 1)
            : Math.Clamp(value, property.Min, property.Max);
    }

    /// <summary>What the player is told about a weapon.</summary>
    internal static GroundKitStats Stats(Game game, int factionId, GroundKitSpec spec)
    {
        var data = game.StartingGameData;
        if (!data.GroundKitTemplates.TryGetValue(spec.Template, out var template))
            return GroundKitStats.None($"There is no template '{spec.Template}' in the game data.");
        try
        {
            var kit = Make(template, spec, "draft", factionId);
            var goods = new Dictionary<string, double>();
            if (data.GroundCombatRules[CoreIds.GroundCombatRules].Raising is { } raising && raising.GoodsPerKg.TryGetValue(GroundComponentKind.Gun, out var perKg))
                foreach (var (good, share) in perKg)
                    goods[good] = share * kit.Gun.MassKg;
            return new GroundKitStats(kit.Problem, GroundDesigner.ForSoldiers(kit.Gun), kit.Gun.MassKg, kit.Stats, goods);
        }
        catch (ArgumentException e)
        {
            return GroundKitStats.None(e.Message);
        }
    }

    /// <summary>Saves a weapon for a faction, with its rounds and ammunition. Its id; null, with what is wrong, when it cannot be.</summary>
    internal static string? Save(Game game, int factionId, GroundKitSpec spec, out string problem)
    {
        var data = game.StartingGameData;
        if (!data.GroundKitTemplates.TryGetValue(spec.Template, out var template))
        {
            problem = $"There is no template '{spec.Template}' in the game data.";
            return null;
        }
        int n = 1;
        while (data.GroundComponents.ContainsKey($"kit-{factionId}-{n}"))
            n++;
        Kit kit;
        try
        {
            kit = Make(template, spec, $"kit-{factionId}-{n}", factionId);
        }
        catch (ArgumentException e)
        {
            problem = e.Message;
            return null;
        }
        string name = kit.Gun.Name;
        problem = name.Length is 0 or > 60 ? "The weapon needs a name of up to 60 letters."
            : data.GroundComponents.Values.Any(c => (c.OwnerFactionId ?? factionId) == factionId && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ? $"There is ground kit named {name} already. Give this one another name."
                : kit.Problem;
        if (problem != "")
            return null;
        // New dictionaries, since a clash may be reading the old ones.
        var rounds = new Dictionary<string, GroundRoundBlueprint>(data.GroundRounds);
        foreach (var round in kit.Rounds)
            rounds[round.UniqueID] = round;
        var components = new Dictionary<string, GroundComponentBlueprint>(data.GroundComponents);
        foreach (var component in kit.Ammunition.Prepend(kit.Gun))
            components[component.UniqueID] = component;
        data.GroundRounds = rounds;
        data.GroundComponents = components;
        return kit.Gun.UniqueID;
    }

    internal static GroundKitTemplateView ViewOf(GroundKitTemplateBlueprint t) => new(t.UniqueID, t.Name, t.Kind, t.Description,
        t.Properties.Select(p => new GroundKitPropertyView(p.Id, p.Name, p.Description, p.Unit, p.Min, p.Max, p.Step, p.Default, p.Log, p.Toggle, p.Options)).ToList(),
        t.Presets.Select(p => new GroundKitPresetView(p.Name, p.Values)).ToList());

    /// <summary>A save from before there were templates gets those that its mods have now. Nothing else of it changes.</summary>
    internal static void AfterLoad(Game game)
    {
        var data = game.StartingGameData;
        if (data == null || data.GroundKitTemplates.Count > 0 || data.GroundCombatRules.Count == 0)
            return;
        foreach (var (id, template) in TechUnlockRecheck.LoadCurrentTechs(game)?.Data.GroundKitTemplates ?? new())
            data.GroundKitTemplates[id] = template;
    }

    /// <summary>The formulas of a template with what a player has set.</summary>
    sealed class Formulas
    {
        readonly GroundKitTemplateBlueprint _template;
        readonly Dictionary<string, double> _values;
        readonly HashSet<string> _open = new();
        readonly string _name;

        public Formulas(GroundKitTemplateBlueprint template, IReadOnlyDictionary<string, double> properties, string name)
        {
            _template = template;
            _values = new(properties);
            _name = name;
        }

        public bool Holds(string when) => when == "" || Evaluate(when) != 0;

        public double Evaluate(string formula)
        {
            var expression = new Expression(formula);
            expression.EvaluateParameter += (name, args) => args.Result = Value(name);
            // NCalc's own would turn the second into the type of the first.
            expression.EvaluateFunction += (name, args) =>
            {
                if (name is "Min" or "Max")
                {
                    var of = args.Parameters.Select(p => Convert.ToDouble(p.Evaluate(), CultureInfo.InvariantCulture));
                    args.Result = name == "Min" ? of.Min() : of.Max();
                }
            };
            try
            {
                return Convert.ToDouble(expression.Evaluate(), CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is not ArgumentException { Source: Source })
            {
                throw Wrong($"cannot work out '{formula}': {e.Message}");
            }
        }

        double Value(string name)
        {
            if (_values.TryGetValue(name, out double value))
                return value;
            if (!_template.Formulas.TryGetValue(name, out var formula))
                throw Wrong($"has nothing called '{name}'");
            if (!_open.Add(name))
                throw Wrong($"needs '{name}' to work out '{name}'");
            return _values[name] = Evaluate(formula);
        }

        const string Source = nameof(GroundKitDesigner);

        /// <summary>Passes through the formulas it was met in as it is.</summary>
        ArgumentException Wrong(string what) => new($"The template {_template.UniqueID} {what}.") { Source = Source };

        public string Text(string text) => Regex.Replace(text, @"\{(\w+)(?::([^}]*))?\}",
            m => m.Groups[1].Value == "Name" ? _name : Value(m.Groups[1].Value).ToString(m.Groups[2].Value, CultureInfo.InvariantCulture));

        public T Fill<T>(JObject payload) where T : Blueprint => Fill((JToken)payload).ToObject<T>()!;

        JToken Fill(JToken token) => token switch
        {
            JObject o => new JObject(o.Properties().Select(p => new JProperty(p.Name, Fill(p.Value)))),
            JArray a => new JArray(a.Select(Fill)),
            { Type: JTokenType.String } when (string)token! is var text => !text.StartsWith('=') ? new JValue(Text(text)) : Number(Evaluate(text[1..])),
            _ => token.DeepClone(),
        };

        /// <summary>Whole numbers as such, for counts and switches.</summary>
        static JValue Number(double value) => double.IsFinite(value) && value == Math.Round(value) && Math.Abs(value) < int.MaxValue ? new JValue((int)value) : new JValue(value);
    }
}
