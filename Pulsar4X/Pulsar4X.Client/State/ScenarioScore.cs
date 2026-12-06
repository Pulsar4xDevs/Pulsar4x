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
    public const string NotScoredYet = "Not scored yet. Press Score the start; press it again after changes.";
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
