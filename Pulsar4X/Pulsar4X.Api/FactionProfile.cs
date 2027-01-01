using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulsar4X.Api;

/// <summary>Toggle loading/unlocking and auto-saving designs for the faction's attached user-space profile.</summary>
public sealed record SetFactionProfileLibraryEnabledCommand(int TargetEntityId, bool Enabled) : GameCommand(TargetEntityId);

/// <summary>A lightweight summary of a user-space faction profile for dropdowns and pickers.</summary>
public sealed record FactionProfileSummary(
    string FolderName,
    string Name,
    string Abbreviation,
    bool LibraryEnabled,
    int DesignCount,
    ShipLiverySpec? ShipLivery = null);

/// <summary>A named reference to a component design (plus optional id fallback) with a count, used by ship and ordnance blueprints.</summary>
public sealed record SavedNamedComponentCount(string ComponentName, int Count, string? FallbackId = null);

/// <summary>A saved house ship layout style in a faction profile.</summary>
public sealed record SavedLayoutStyle(string StyleId, string Name, ShipLayoutRules Rules);

/// <summary>Saved faction auto-naming rules.</summary>
public sealed class SavedNamingRules
{
    public string? ComponentDefault { get; set; }
    public string? Ship { get; set; }
    public Dictionary<string, string> ComponentTemplates { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>A component design saved in a faction profile (replayed onto the component designer once prerequisites are met).</summary>
public sealed class SavedComponentDesign
{
    public string Name { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public List<DesignerInput> Inputs { get; set; } = new();
}

/// <summary>An ordnance/missile design saved in a faction profile.</summary>
public sealed class SavedOrdnanceDesign
{
    public string Name { get; set; } = "";
    public double FuelAmountKg { get; set; }
    public List<SavedNamedComponentCount> Components { get; set; } = new();
    public string? ArmorId { get; set; }
    public float ArmorThickness { get; set; }
}

/// <summary>A ship or station design saved in a faction profile.</summary>
public sealed class SavedShipDesign
{
    public string Name { get; set; } = "";
    public List<SavedNamedComponentCount> Components { get; set; } = new();
    public string ArmorId { get; set; } = "";
    /// <summary>The sides' (belt's) thickness, mm.</summary>
    public float ArmorThickness { get; set; }
    /// <summary>The top and bottom's thickness, mm; null: as thick as the sides.</summary>
    public float? ArmorTopBottom { get; set; }
    public bool Tanker { get; set; }
    public bool Station { get; set; }
    public string? LayoutStyleId { get; set; }
    public List<ShipLayoutPin>? LayoutPins { get; set; }
    public ShipLayoutRules? LayoutOverrides { get; set; }
    public string? SupportMaterialId { get; set; }
    public List<string>? SideMountSlots { get; set; }
    public List<ShipSpineMount>? SpineMountSlots { get; set; }
    public ShipLiverySpec? Livery { get; set; }
}

/// <summary>A custom ground kit weapon or vehicle engine saved in a faction profile.</summary>
public sealed class SavedGroundKitDesign
{
    public string Name { get; set; } = "";
    public string Template { get; set; } = "";
    public Dictionary<string, double> Values { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>A ground unit design saved in a faction profile. Custom ground kit entries are stored as <c>name:&lt;KitName&gt;</c>
/// (or built-in component ids directly) so they resolve cleanly across campaigns.</summary>
public sealed class SavedGroundDesign
{
    public string Name { get; set; } = "";
    public string Species { get; set; } = "";
    public List<string> Components { get; set; } = new();
    public int Members { get; set; }
    /// <summary>The hull wrapped round its parts, whose places name components as <see cref="Components"/> does; null for a design without one.</summary>
    public GroundCustomHullSpec? CustomHull { get; set; }
    /// <summary>As <see cref="GroundDesignSpec.Fittings"/>, with components named as in <see cref="Components"/>. Null for one that was saved before there were any: its tracks and wheels are counted one by one.</summary>
    public Dictionary<string, Dictionary<string, double>>? Fittings { get; set; }
    /// <summary>There is a track in <see cref="Components"/> for each road wheel on a side. Not so in one from when the shortest track had 5 of them and was there once.</summary>
    public bool CountsRoadWheels { get; set; }
    /// <summary>Each track in <see cref="Components"/> is a set, whose road wheels are in <see cref="Fittings"/>. Not so in one from when there was one for each road wheel.</summary>
    public bool CountsTrackSets { get; set; }
    /// <summary>The fuel tanks in <see cref="Fittings"/> are set by length, width and height. Not so in one from when they were set by the kilogram, or were in the engine.</summary>
    public bool TanksBySize { get; set; }
}

/// <summary>A ground group saved in a faction profile. Keys are built-in design ids or <c>name:&lt;DesignName&gt;</c>.</summary>
public sealed class SavedGroundGroup
{
    public string Name { get; set; } = "";
    public Dictionary<string, int> Members { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>A ground formation saved in a faction profile. Keys are built-in ids or <c>name:&lt;Name&gt;</c>.</summary>
public sealed class SavedGroundFormation
{
    public string Name { get; set; } = "";
    public Dictionary<string, int> Groups { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Formations { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A persistent user-space faction profile: identity, livery, ship design rules, naming rules, and a design library
/// covering components, ordnance, ships, and ground kit/units/groups/formations. Stored as <c>profile.json</c> inside
/// <c>&lt;AppData&gt;/Profiles/&lt;FolderName&gt;/</c>.
/// </summary>
public sealed class FactionProfileData
{
    public int FormatVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Abbreviation { get; set; } = "";
    public bool LibraryEnabled { get; set; } = true;
    public ShipLiverySpec? ShipLivery { get; set; }
    public ShipLayoutRules? DefaultShipLayoutRules { get; set; }
    public List<SavedLayoutStyle> LayoutStyles { get; set; } = new();
    public SavedNamingRules? NamingRules { get; set; }

    public List<SavedComponentDesign> ComponentDesigns { get; set; } = new();
    public List<SavedOrdnanceDesign> OrdnanceDesigns { get; set; } = new();
    public List<SavedShipDesign> ShipDesigns { get; set; } = new();
    public List<SavedGroundKitDesign> GroundKitDesigns { get; set; } = new();
    public List<SavedGroundDesign> GroundDesigns { get; set; } = new();
    public List<SavedGroundGroup> GroundGroups { get; set; } = new();
    public List<SavedGroundFormation> GroundFormations { get; set; } = new();

    [JsonIgnore]
    public int TotalDesignCount =>
        ComponentDesigns.Count + OrdnanceDesigns.Count + ShipDesigns.Count
        + GroundKitDesigns.Count + GroundDesigns.Count + GroundGroups.Count + GroundFormations.Count;

    public static void UpsertByName<T>(List<T> list, T item, Func<T, string> getName)
    {
        string key = (getName(item) ?? "").Trim();
        int idx = list.FindIndex(existing => string.Equals((getName(existing) ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            list[idx] = item;
        else
            list.Add(item);
    }
}

/// <summary>
/// Reads and writes user-space faction profiles under a root directory (normally <c>&lt;AppData&gt;/Profiles</c>,
/// or a temp directory in tests). Each profile lives in its own folder with <c>profile.json</c>.
/// </summary>
public static class FactionProfileStore
{
    public const string ProfileFileName = "profile.json";
    public const string LastProfileFileName = "last-profile.json";
    public const string DefaultProfilesFolderName = "Profiles";

    private sealed class LastProfileRecord
    {
        public string? FolderName { get; set; }
        public bool ExplicitNone { get; set; }
    }
    public const string CustomNamePrefix = "name:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Sanitizes a profile display name into a safe single-segment folder name.</summary>
    public static string SanitizeFolderName(string name)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            return "default-profile";

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            if (Array.IndexOf(invalid, c) >= 0 || c == '/' || c == '\\')
                sb.Append('_');
            else
                sb.Append(c);
        }
        string result = sb.ToString().Trim().Trim('.');
        return string.IsNullOrWhiteSpace(result) ? "default-profile" : result;
    }

    public static string ProfileFilePath(string profilesRoot, string folderName)
        => Path.Combine(profilesRoot, folderName, ProfileFileName);

    public static bool HasAnyProfiles(string? profilesRoot)
        => ListProfiles(profilesRoot).Count > 0;

    /// <summary>Lists all valid profiles under <paramref name="profilesRoot"/>, sorted by display name.</summary>
    public static List<FactionProfileSummary> ListProfiles(string? profilesRoot)
    {
        var result = new List<FactionProfileSummary>();
        if (string.IsNullOrWhiteSpace(profilesRoot) || !Directory.Exists(profilesRoot))
            return result;

        foreach (string dir in Directory.GetDirectories(profilesRoot))
        {
            string folderName = Path.GetFileName(dir);
            string filePath = Path.Combine(dir, ProfileFileName);
            if (!File.Exists(filePath))
                continue;
            try
            {
                var data = Load(profilesRoot, folderName);
                if (data == null)
                    continue;
                string displayName = string.IsNullOrWhiteSpace(data.Name) ? folderName : data.Name;
                result.Add(new FactionProfileSummary(
                    folderName,
                    displayName,
                    data.Abbreviation ?? "",
                    data.LibraryEnabled,
                    data.TotalDesignCount,
                    data.ShipLivery));
            }
            catch
            {
                // Skip unreadable profile folders rather than breaking New Game.
            }
        }

        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>Loads one profile by its folder name (or null if missing/unreadable).</summary>
    public static FactionProfileData? Load(string? profilesRoot, string? folderName)
    {
        if (string.IsNullOrWhiteSpace(profilesRoot) || string.IsNullOrWhiteSpace(folderName))
            return null;

        string path = ProfileFilePath(profilesRoot, folderName);
        if (!File.Exists(path))
            return null;

        string json = File.ReadAllText(path);
        var data = JsonSerializer.Deserialize<FactionProfileData>(json, JsonOptions);
        if (data == null)
            return null;

        EnsureCollections(data);
        return data;
    }

    /// <summary>Saves a profile atomically under <paramref name="profilesRoot"/> and returns its folder name.</summary>
    public static string Save(string profilesRoot, FactionProfileData profile, string? folderName = null)
    {
        if (string.IsNullOrWhiteSpace(profilesRoot))
            throw new ArgumentException("Profiles root path is required.", nameof(profilesRoot));
        if (profile == null)
            throw new ArgumentNullException(nameof(profile));

        EnsureCollections(profile);
        string folder = string.IsNullOrWhiteSpace(folderName)
            ? SanitizeFolderName(profile.Name)
            : SanitizeFolderName(folderName);

        string dir = Path.Combine(profilesRoot, folder);
        Directory.CreateDirectory(dir);

        string target = Path.Combine(dir, ProfileFileName);
        string temp = target + ".tmp";
        string json = JsonSerializer.Serialize(profile, JsonOptions);
        File.WriteAllText(temp, json, Encoding.UTF8);
        File.Move(temp, target, overwrite: true);
        return folder;
    }

    /// <summary>Creates a fresh profile with a unique folder name if one already exists with the same sanitized name.</summary>
    public static string CreateNew(string profilesRoot, FactionProfileData profile)
    {
        string baseFolder = SanitizeFolderName(profile.Name);
        string folder = baseFolder;
        int n = 2;
        while (File.Exists(ProfileFilePath(profilesRoot, folder)))
        {
            folder = $"{baseFolder}-{n}";
            n++;
        }
        return Save(profilesRoot, profile, folder);
    }

    public static string LastProfileFilePath(string profilesRoot)
        => Path.Combine(profilesRoot, LastProfileFileName);

    /// <summary>
    /// Returns the last-played profile folder name if recorded and still present on disk;
    /// returns null if none was recorded, "None" was chosen, or the folder was deleted.
    /// </summary>
    public static string? GetLastPlayedProfileFolder(string? profilesRoot)
    {
        TryGetLastPlayedProfileChoice(profilesRoot, out string? folder, out _);
        return folder;
    }

    /// <summary>
    /// Reads the persisted last-played profile choice.
    /// Returns true if a valid choice was found (either an existing profile folder, or an explicit "None" selection).
    /// Returns false if no file exists, it is unreadable, or the recorded profile folder was deleted.
    /// </summary>
    public static bool TryGetLastPlayedProfileChoice(string? profilesRoot, out string? folderName, out bool explicitNone)
    {
        folderName = null;
        explicitNone = false;
        if (string.IsNullOrWhiteSpace(profilesRoot))
            return false;

        string path = LastProfileFilePath(profilesRoot);
        if (!File.Exists(path))
            return false;

        try
        {
            string json = File.ReadAllText(path);
            var rec = JsonSerializer.Deserialize<LastProfileRecord>(json, JsonOptions);
            if (rec == null)
                return false;
            if (rec.ExplicitNone)
            {
                explicitNone = true;
                return true;
            }
            if (string.IsNullOrWhiteSpace(rec.FolderName))
                return false;
            if (!File.Exists(ProfileFilePath(profilesRoot, rec.FolderName)))
                return false;
            folderName = rec.FolderName;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Persists the last-played profile folder name (or explicit "None" when <paramref name="folderName"/> is null).</summary>
    public static void SetLastPlayedProfileFolder(string profilesRoot, string? folderName)
    {
        if (string.IsNullOrWhiteSpace(profilesRoot))
            throw new ArgumentException("Profiles root path is required.", nameof(profilesRoot));

        Directory.CreateDirectory(profilesRoot);
        var rec = string.IsNullOrWhiteSpace(folderName)
            ? new LastProfileRecord { FolderName = null, ExplicitNone = true }
            : new LastProfileRecord { FolderName = folderName.Trim(), ExplicitNone = false };

        string target = LastProfileFilePath(profilesRoot);
        string temp = target + ".tmp";
        string json = JsonSerializer.Serialize(rec, JsonOptions);
        File.WriteAllText(temp, json, Encoding.UTF8);
        File.Move(temp, target, overwrite: true);
    }

    private static void EnsureCollections(FactionProfileData data)
    {
        data.LayoutStyles ??= new();
        data.ComponentDesigns ??= new();
        data.OrdnanceDesigns ??= new();
        data.ShipDesigns ??= new();
        data.GroundKitDesigns ??= new();
        data.GroundDesigns ??= new();
        data.GroundGroups ??= new();
        data.GroundFormations ??= new();
    }
}
