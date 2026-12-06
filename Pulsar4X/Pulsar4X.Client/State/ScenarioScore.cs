using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>The start score of a draft: its assets valuation, or the text shown when it could not be
/// computed (then <see cref="Valuation"/> is null).</summary>
public sealed record ScenarioScoreResult(AssetsValuationView? Valuation, string? Error);

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md): the scenario creator's score of the starting setup,
/// without ImGui. It is a displayed score only, not a cap, and a failure never stops a save.
/// </summary>
public static class ScenarioScore
{
    public const string Heading = "Start score";
    public const string NotCapNote = "The assets valuation of the player corporation at the start. A score only, not a cap.";
    public const string NotScoredYet = "Not scored yet. Press Score the start.";
    public const string Scoring = "Scoring the start in the background...";
    public const string Rescoring = "Rescoring after your changes; the greyed score is the previous one.";
    public const string GameLoadedNote = "The start is not scored while a game is loaded: building a start would disturb the running game.";
    public const string ButtonTooltip = "Scores the start again now. It also rescores by itself a moment after each change, in the background, without saving.";
    public const string Fallback = "The start could not be scored";

    public static ScenarioScoreResult Compute(IScenarioStore store, IReadOnlyList<string> modManifestPaths, ScenarioDraft draft)
    {
        try
        {
            return new ScenarioScoreResult(store.Appraise(modManifestPaths, draft), null);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Scenario creator: failed to score the start: {ex}");
            return new ScenarioScoreResult(null, Fallback + ": " + ex.Message);
        }
    }
}
