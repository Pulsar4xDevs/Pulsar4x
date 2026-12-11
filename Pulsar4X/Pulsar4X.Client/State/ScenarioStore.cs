using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// The scenario-creator seam: reading the shipped data and writing user scenarios is
/// composition-root work, so the creator window drives it through this engine-free interface
/// and <c>Pulsar4X.Client.Host</c> implements it.
/// </summary>
public interface IScenarioStore
{
    /// <summary>A new draft on top of the shipped scenario <paramref name="baseScenarioId"/>,
    /// filled from its effective DefaultStart and start species, and the catalog of that
    /// mod set and scenario for the creator's pick-lists.</summary>
    (ScenarioDraft Draft, NewGameCatalog Catalog) NewDraft(IReadOnlyList<string> modManifestPaths, string baseScenarioId);

    /// <summary>The templates, designs, armor, colonies and factions the shipped scenario
    /// <paramref name="baseScenarioId"/> loads, for checking and filling a designs draft.</summary>
    ScenarioDesignCatalog DesignCatalog(IReadOnlyList<string> modManifestPaths, string baseScenarioId);

    /// <summary>Writes the draft into its folder (choosing the folder and namespace on the first
    /// save) and returns the path of the saved scenarioInfo.json. Throws with a player-facing
    /// message when it cannot.</summary>
    string Save(ScenarioDraft draft);

    /// <summary>Reads the user scenario in folder <paramref name="folderName"/> back into a draft.
    /// Throws when it is broken or was saved by a newer creator.</summary>
    ScenarioDraft Load(string folderName);

    /// <summary>The user scenarios that can be listed for a new game.</summary>
    IReadOnlyList<ScenarioOption> List();

    /// <summary>Backlog 23: the assets valuation of the player corporation in a new game started from
    /// the draft as it is now. Nothing is saved and the draft is not changed. Throws when the
    /// starting game cannot be built (the same checks as saving, then the game's own).</summary>
    AssetsValuationView Appraise(IReadOnlyList<string> modManifestPaths, ScenarioDraft draft);
}
