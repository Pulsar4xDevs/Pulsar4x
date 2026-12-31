using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pulsar4X.Client;

/// <summary>
/// A user scenario being edited in the scenario creator. Engine-free: the store turns it into a
/// <c>scenarioInfo.json</c>, a <c>species.json</c> and a <c>creator.json</c>.
/// <see cref="FolderName"/> and <see cref="Namespace"/> are empty until the first save, and
/// never change after it, even when the scenario is renamed.
/// </summary>
public sealed class ScenarioDraft
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";

    /// <summary>The author's free-text version.</summary>
    public string Version { get; set; } = "1";

    /// <summary>The shipped scenario this one is applied on top of.</summary>
    public string BaseScenarioId { get; set; } = "";

    /// <summary><c>User.Scenario.&lt;slug&gt;</c>; empty until the first save.</summary>
    public string Namespace { get; set; } = "";

    /// <summary>The slug folder under the user scenario root; empty until the first save.</summary>
    public string FolderName { get; set; } = "";

    public string System { get; set; } = "";
    public string Body { get; set; } = "";
    public string Colony { get; set; } = "";
    public string Theme { get; set; } = "";
    public int StartingFunds { get; set; }
    public int MaxSystems { get; set; }
    public bool EleStart { get; set; }
    public string FactionName { get; set; } = "";
    public string FactionAbbreviation { get; set; } = "";

    /// <summary>Drives the creator's randomise buttons only; it is not the game's master seed.</summary>
    public int RandomSeed { get; set; }

    /// <summary>Optional pinned game seed (DefaultStart.MasterSeed). Null: the player picks the seed on New game.</summary>
    public int? PinnedMasterSeed { get; set; }

    public RaceDraft Race { get; set; } = new ();

    /// <summary>Component designs, starting ship designs and per colony or faction design lists.</summary>
    public ScenarioDesignsDraft Designs { get; set; } = new ();
}

/// <summary>The player race of a user scenario: the <c>SpeciesBlueprint</c> fields the creator
/// edits. It is always saved as playable.</summary>
public sealed class RaceDraft
{
    public string Name { get; set; } = "";
    public string PortraitPack { get; set; } = "human";
    public string BreathableGasSymbol { get; set; } = "";

    /// <summary>m/s².</summary>
    public double GravityIdeal { get; set; }
    public double GravityMinimum { get; set; }
    public double GravityMaximum { get; set; }

    /// <summary>atm.</summary>
    public double PressureIdeal { get; set; }
    public double PressureMinimum { get; set; }
    public double PressureMaximum { get; set; }

    /// <summary>°C.</summary>
    public double TemperatureIdeal { get; set; }
    public double TemperatureMinimum { get; set; }
    public double TemperatureMaximum { get; set; }

    public RaceDraft Copy() => (RaceDraft)MemberwiseClone();
}

/// <summary>The naming and versioning rules of user scenarios: slug, collision suffix, the
/// namespace and species id a folder gets, and the creator.json format check.</summary>
public static class ScenarioDraftRules
{
    /// <summary>The newest creator.json format this build reads and writes.</summary>
    public const int FormatVersion = 1;

    public const int MaxSlugLength = 40;

    public const string NamespacePrefix = "User.Scenario.";
    public const string SpeciesPrefix = "species-user-";

    /// <summary>Lower-case name, each run of characters outside a-z and 0-9 replaced by '-',
    /// trimmed of '-', at most 40 characters; "scenario" when nothing is left.</summary>
    public static string Slug(string name)
    {
        string slug = Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > MaxSlugLength)
            slug = slug.Substring(0, MaxSlugLength).Trim('-');
        if (slug.Length == 0)
            slug = "scenario";
        return slug;
    }

    public static string NamespaceFor(string folderName) => NamespacePrefix + folderName;

    public static string SpeciesIdFor(string folderName) => SpeciesPrefix + folderName;

    /// <summary>The folder a new scenario with this slug gets: the slug itself, or the slug with
    /// -2, -3 and so on when that folder already exists or its namespace is already taken.</summary>
    public static string ChooseFolder(string slug, IEnumerable<string> existingFolders, IEnumerable<string> takenNamespaces)
    {
        var folders = new HashSet<string>(existingFolders, StringComparer.OrdinalIgnoreCase);
        var namespaces = new HashSet<string>(takenNamespaces, StringComparer.Ordinal);

        string candidate = slug;
        int suffix = 2;
        while (folders.Contains(candidate) || namespaces.Contains(NamespaceFor(candidate)))
        {
            candidate = slug + "-" + suffix;
            suffix++;
        }
        return candidate;
    }

    /// <summary>Throws when a creator.json was written by a newer creator than this build.</summary>
    public static void CheckFormatVersion(int version, string folderName)
    {
        if (version > FormatVersion)
            throw new NotSupportedException(
                $"The scenario '{folderName}' was saved by a newer scenario creator (format {version}). This version reads format {FormatVersion} and older. It still lists and plays on New game.");
    }
}
