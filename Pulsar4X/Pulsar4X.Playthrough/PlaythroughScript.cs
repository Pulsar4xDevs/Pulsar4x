using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pulsar4X.Playthrough;

/// <summary>A script the parser rejected. The message names the step.</summary>
public sealed class ScriptFormatException : Exception
{
    public ScriptFormatException(string message) : base(message) { }
}

/// <summary>One script step: a verb and its argument (a string, number or object), plus any extra keys.</summary>
public sealed record ScriptStep(int Index, string Verb, JToken Arg, JObject Source)
{
    public JToken? Extra(string key) => Source[key];
    public override string ToString() => Source.ToString(Formatting.None);
}

/// <summary>
/// A playthrough script (JSON). Shape:
/// <code>
/// { "start": { "scenario": "Pulsar4x.Scenario.WarpTechStart", "seed": 12345 } | { "save": "path.json" },
///   "ignoreEvents": ["MarketTradeSettled", ...],   // optional: replaces the default noisy-event list
///   "stuckDays": 30,                               // optional
///   "steps": [ { "research": "tech" }, { "build": { "colony": "Earth", "design": "Iron Mine", "qty": 2 } }, { "days": 30, "until": "jobs-idle" }, ... ] }
/// </code>
/// Each step is an object with exactly one verb key. <c>days</c> may add <c>until</c>; <c>raw</c> adds <c>args</c>.
/// </summary>
public sealed class PlaythroughScript
{
    public static readonly IReadOnlyList<string> CommandVerbs = new[] { "research", "build", "refit", "move", "survey", "seatHead", "marketHead", "stockRule", "marketMin", "hire", "colonise", "raw" };
    public static readonly IReadOnlyList<string> DirectiveVerbs = new[] { "days", "snapshot", "save" };

    static readonly Dictionary<string, string[]> ExtraKeys = new()
    {
        ["days"] = new[] { "until" },
        ["raw"] = new[] { "args" },
    };

    public string? StartScenario { get; init; }
    public string? StartSave { get; init; }
    public int? Seed { get; init; }
    /// <summary>Null keeps the default list (<see cref="ScriptRunner.DefaultIgnoredEvents"/>).</summary>
    public IReadOnlyList<string>? IgnoreEvents { get; init; }
    public int StuckDays { get; init; } = 30;
    /// <summary>When true a failed name lookup is recorded as a refused step and the run goes on (long play scripts).</summary>
    public bool ContinueOnLookupError { get; init; }
    public IReadOnlyList<ScriptStep> Steps { get; init; } = Array.Empty<ScriptStep>();

    /// <summary>Total days the <c>days</c> directives ask for (before any <c>until</c> ends one early).</summary>
    public int TotalDays => Steps.Where(s => s.Verb == "days").Sum(s => s.Arg.Value<int>());

    public static PlaythroughScript Load(string path)
    {
        var script = Parse(File.ReadAllText(path));
        // A relative save start is relative to the script file.
        if (script.StartSave != null && !Path.IsPathRooted(script.StartSave))
            return new PlaythroughScript
            {
                StartSave = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "", script.StartSave),
                Seed = script.Seed, IgnoreEvents = script.IgnoreEvents, StuckDays = script.StuckDays, Steps = script.Steps,
                ContinueOnLookupError = script.ContinueOnLookupError,
            };
        return script;
    }

    public static PlaythroughScript Parse(string json)
    {
        JObject root;
        try
        {
            root = JObject.Parse(json);
        }
        catch (JsonReaderException e)
        {
            throw new ScriptFormatException("script is not a JSON object: " + e.Message);
        }

        foreach (var prop in root.Properties())
            if (prop.Name is not ("start" or "ignoreEvents" or "stuckDays" or "steps" or "comment" or "continueOnLookupError"))
                throw new ScriptFormatException($"unknown top-level key '{prop.Name}'");

        string? scenario = null, save = null;
        int? seed = null;
        if (root["start"] is JToken start)
        {
            if (start is not JObject so)
                throw new ScriptFormatException("'start' must be an object with 'scenario' or 'save'");
            scenario = so.Value<string>("scenario");
            save = so.Value<string>("save");
            seed = so["seed"]?.Type == JTokenType.Integer ? so.Value<int>("seed") : null;
            if ((scenario == null) == (save == null))
                throw new ScriptFormatException("'start' needs exactly one of 'scenario' or 'save'");
        }

        IReadOnlyList<string>? ignore = null;
        if (root["ignoreEvents"] is JToken ig)
        {
            if (ig is not JArray arr || arr.Any(t => t.Type != JTokenType.String))
                throw new ScriptFormatException("'ignoreEvents' must be an array of event type names");
            ignore = arr.Select(t => t.Value<string>()!).ToList();
            if (ignore.FirstOrDefault(n => !ScriptRunner.IsEventType(n)) is { } bad)
                throw new ScriptFormatException($"'ignoreEvents': '{bad}' is not an event type");
        }

        int stuckDays = 30;
        if (root["stuckDays"] is JToken sd)
        {
            if (sd.Type != JTokenType.Integer || sd.Value<int>() < 1)
                throw new ScriptFormatException("'stuckDays' must be a positive integer");
            stuckDays = sd.Value<int>();
        }

        if (root["steps"] is not JArray stepsArray)
            throw new ScriptFormatException("'steps' must be an array");

        var steps = new List<ScriptStep>();
        int index = 0;
        foreach (var token in stepsArray)
        {
            index++;
            if (token is not JObject step)
                throw new ScriptFormatException($"step {index}: must be an object");
            var verbs = step.Properties().Where(p => CommandVerbs.Contains(p.Name) || DirectiveVerbs.Contains(p.Name)).ToList();
            if (verbs.Count != 1)
                throw new ScriptFormatException($"step {index}: needs exactly one verb ({string.Join(", ", CommandVerbs.Concat(DirectiveVerbs))}), found "
                    + (verbs.Count == 0 ? "none" : string.Join(", ", verbs.Select(v => v.Name))));
            string verb = verbs[0].Name;
            var allowed = ExtraKeys.TryGetValue(verb, out var extra) ? extra : Array.Empty<string>();
            foreach (var p in step.Properties())
                if (p.Name != verb && p.Name != "comment" && !allowed.Contains(p.Name))
                    throw new ScriptFormatException($"step {index} ({verb}): unknown key '{p.Name}'");
            var arg = verbs[0].Value;
            Validate(index, verb, arg, step);
            steps.Add(new ScriptStep(index, verb, arg, step));
        }

        bool keepGoing = root["continueOnLookupError"]?.Type == JTokenType.Boolean && root.Value<bool>("continueOnLookupError");
        return new PlaythroughScript { StartScenario = scenario, StartSave = save, Seed = seed, IgnoreEvents = ignore, StuckDays = stuckDays, Steps = steps,
            ContinueOnLookupError = keepGoing };
    }

    static void Validate(int index, string verb, JToken arg, JObject step)
    {
        string where = $"step {index} ({verb})";
        bool isText = arg.Type == JTokenType.String && !string.IsNullOrWhiteSpace(arg.Value<string>());
        switch (verb)
        {
            case "days":
                if (arg.Type != JTokenType.Integer || arg.Value<int>() < 0)
                    throw new ScriptFormatException($"{where}: must be a whole number of days, 0 or more");
                if (step["until"] is JToken until && !ScriptRunner.IsUntilCondition(until.Value<string>()))
                    throw new ScriptFormatException($"{where}: 'until' must be \"jobs-idle\" or \"event:<EventType>\" with a known event type");
                break;
            case "snapshot":
            case "save":
                if (!isText)
                    throw new ScriptFormatException($"{where}: needs a name or path string");
                break;
            case "research":
            case "colonise":
                if (!isText && arg is not JObject)
                    throw new ScriptFormatException($"{where}: needs a name string or an object");
                break;
            case "raw":
                if (!isText)
                    throw new ScriptFormatException($"{where}: needs the Api command type name, e.g. \"QueueIndustryJobCommand\"");
                if (step["args"] is JToken a && a is not JObject)
                    throw new ScriptFormatException($"{where}: 'args' must be an object");
                break;
            case "marketMin":
                if (arg is not JObject mm)
                    throw new ScriptFormatException($"{where}: needs an object");
                if (mm["units"] is not JToken units || units.Type != JTokenType.Integer || units.Value<long>() < 0)
                    throw new ScriptFormatException($"{where}: 'units' must be a whole number, 0 or more");
                break;
            default:
                if (arg is not JObject)
                    throw new ScriptFormatException($"{where}: needs an object");
                break;
        }
    }
}
