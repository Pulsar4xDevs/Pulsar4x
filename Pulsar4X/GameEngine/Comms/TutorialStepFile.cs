using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Pulsar4X.Api;
using Pulsar4X.Engine;

namespace Pulsar4X.Comms;

/// <summary>
/// Reads, checks and writes the tutorial's steps: <c>GameData/basemod/tutorial.json</c>, one object with a <c>Steps</c> list
/// in play order. It sits beside the other basemod files and is copied with them, but it is not a blueprint file, so
/// <c>modInfo.json</c> does not list it. The same file is built into this assembly, for a run that has no data folder.
/// </summary>
public static class TutorialStepFile
{
    public const string FileName = "tutorial.json";

    sealed class Contents
    {
        [JsonProperty(Required = Required.Always)] public IReadOnlyList<TutorialStep> Steps { get; set; } = Array.Empty<TutorialStep>();
    }

    static readonly JsonSerializerSettings _settings = new()
    {
        Formatting = Formatting.Indented,
        NullValueHandling = NullValueHandling.Ignore,
        // A misspelt field is an error, not a silently dropped one.
        MissingMemberHandling = MissingMemberHandling.Error,
        Converters = { new StringEnumConverter { AllowIntegerValues = false } },
    };

    /// <summary>
    /// The file this run loads and saves, or null when there is none. A copy that carries its own data (<c>&lt;app&gt;/Data</c>:
    /// a published game, the tests) uses its mods folder. A build run from a checkout uses the checkout's own
    /// <c>GameData/basemod</c>, so an edit lands in the source. Anything else uses the mods folder.
    /// </summary>
    public static string? FindPath() => FindPath(AppContext.BaseDirectory, GameSetup.ModsPath);

    internal static string? FindPath(string appFolder, string? modsPath)
    {
        string shipped = Path.Combine(appFolder, "Data", "basemod", FileName);
        string? mods = modsPath == null ? null : Path.GetFullPath(Path.Combine(modsPath, "basemod", FileName));
        if (File.Exists(shipped))
            return mods != null && File.Exists(mods) ? mods : shipped;
        for (var folder = new DirectoryInfo(appFolder); folder != null; folder = folder.Parent)
        {
            string source = Path.Combine(folder.FullName, "GameData", "basemod", FileName);
            if (File.Exists(source) && File.Exists(Path.Combine(folder.FullName, "Pulsar4X.sln")))
                return source;
        }
        return mods != null && File.Exists(mods) ? mods : null;
    }

    /// <summary>True when <paramref name="path"/> is a checkout's source file, not a copy.</summary>
    public static bool IsSource(string path)
        => Path.GetDirectoryName(path) is { } basemod && File.Exists(Path.Combine(basemod, "..", "..", "Pulsar4X.sln"));

    /// <summary>The steps built into this assembly: <c>tutorial.json</c> as it was at compile time.</summary>
    public static IReadOnlyList<TutorialStep> BuiltIn()
    {
        using var stream = typeof(TutorialStepFile).Assembly.GetManifestResourceStream(FileName)
            ?? throw new InvalidOperationException(FileName + " is not built into the engine.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>The steps in <paramref name="path"/>, or null with the reason in <paramref name="problem"/>.</summary>
    public static IReadOnlyList<TutorialStep>? Load(string path, out string? problem)
    {
        try
        {
            var steps = Parse(File.ReadAllText(path));
            var problems = Validate(steps);
            problem = problems.Count == 0 ? null : string.Join("\n", problems);
            return problem == null ? steps : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>Write the steps to <paramref name="path"/>. Null when written, else the reason; the old file is then untouched.</summary>
    public static string? Save(string path, IReadOnlyList<TutorialStep> steps)
    {
        var problems = Validate(steps);
        if (problems.Count > 0)
            return string.Join("\n", problems);
        // Written beside it and moved over it, so a failed write does not leave half a file.
        string part = path + ".new";
        try
        {
            File.WriteAllText(part, ToJson(steps));
            File.Move(part, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>The steps in <paramref name="json"/>. Throws <see cref="JsonException"/> on bad JSON, a missing field or an unknown enum name.</summary>
    public static IReadOnlyList<TutorialStep> Parse(string json)
        => (JsonConvert.DeserializeObject<Contents>(json, _settings) ?? throw new JsonSerializationException("The file is empty.")).Steps;

    public static string ToJson(IReadOnlyList<TutorialStep> steps)
    {
        // The same line ends on every machine, so a save shows only what changed.
        using var text = new StringWriter { NewLine = "\n" };
        JsonSerializer.Create(_settings).Serialize(text, new Contents { Steps = steps });
        text.WriteLine();
        return text.ToString();
    }

    /// <summary>What is wrong with the list, one line each; empty when it can run.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<TutorialStep> steps)
    {
        var problems = new List<string>();
        if (steps.Count == 0)
            problems.Add("The tutorial needs at least one step.");
        var ids = new HashSet<string>();
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step == null)
            {
                problems.Add($"Step {i + 1} is empty.");
                continue;
            }
            string name = $"Step {i + 1}" + (string.IsNullOrWhiteSpace(step.Id) ? "" : $" ('{step.Id}')");
            if (string.IsNullOrWhiteSpace(step.Id))
                problems.Add($"{name} has no Id.");
            else if (step.Id != step.Id.Trim())
                problems.Add($"{name}: the Id starts or ends with a space.");
            else if (!ids.Add(step.Id))
                problems.Add($"{name}: another step has the same Id.");
            if (string.IsNullOrWhiteSpace(step.Title))
                problems.Add($"{name} has no Title.");
            if (string.IsNullOrWhiteSpace(step.Body))
                problems.Add($"{name} has no Body.");
            if (!Enum.IsDefined(step.Speaker))
                problems.Add($"{name}: unknown Speaker {step.Speaker}.");
            if (!Enum.IsDefined(step.Focus))
                problems.Add($"{name}: unknown Focus {step.Focus}.");
            if (!Enum.IsDefined(step.Trigger))
                problems.Add($"{name}: unknown Trigger {step.Trigger}.");
        }
        return problems;
    }
}
