using System;

namespace Pulsar4X.Client;

/// <summary>What saving a draft from the creator gave: the saved scenarioInfo.json path, or the
/// player-facing error when the save failed (nothing else was done then).</summary>
public sealed record ScenarioSaveResult(string? ManifestPath, string? Error)
{
    public bool Saved => Error == null;
}

/// <summary>
/// The creator's Save and "Save and play" without ImGui (plans/scenario-creator.md, slice 5).
/// The store saves the draft with its own checks; only a saved draft reaches
/// <c>afterSave</c>, which gets the saved namespace. The window passes a callback that opens
/// New game with that scenario selected (Save and play), or refreshes New game when it is open (Save).
/// </summary>
public static class ScenarioSaveAndPlay
{
    public static ScenarioSaveResult Save(IScenarioStore store, ScenarioDraft draft, Action<string> afterSave)
    {
        string manifestPath;
        try
        {
            manifestPath = store.Save(draft);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to save: {ex}");
            return new ScenarioSaveResult(null, $"Could not save the scenario: {ex.Message}");
        }

        afterSave(draft.Namespace);
        return new ScenarioSaveResult(manifestPath, null);
    }
}
