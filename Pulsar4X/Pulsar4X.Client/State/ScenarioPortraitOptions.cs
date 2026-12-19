using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Client;

/// <summary>One portrait pack the scenario creator offers for a race.</summary>
public sealed record PortraitPackOption(string Id, string Name, string Author, string License);

/// <summary>
/// The scenario creator's portrait picker without ImGui (plans/scenario-creator.md, "Portrait
/// picker"): the packs a <see cref="PortraitCatalog"/> loaded, which one a race's pack id shows,
/// and the seeds of the preview faces. Only the pack id is saved; people get their own seeds in game.
/// </summary>
public sealed class ScenarioPortraitOptions
{
    /// <summary>The pack an unknown id shows, as <see cref="PortraitCatalog.ResolveSpecies"/> does.</summary>
    public const string FallbackPackId = PortraitIdentity.DefaultSpecies;

    /// <summary>How many faces the preview draws.</summary>
    public const int PreviewCount = 3;

    /// <summary>The loaded packs, in catalog order. Empty when no pack with layers was found
    /// (no Portraits folder, or no species packs in it).</summary>
    public IReadOnlyList<PortraitPackOption> Packs { get; }

    public bool Available => Packs.Count > 0;

    /// <summary>The pack ids to validate a race against; null when there are none to check
    /// (<see cref="RaceDraftRules.Validate"/> then skips the check).</summary>
    public IReadOnlyList<string>? PackIds => Available ? Packs.Select(p => p.Id).ToList() : null;

    private ScenarioPortraitOptions(IReadOnlyList<PortraitPackOption> packs)
    {
        Packs = packs;
    }

    /// <summary>The packs of <paramref name="catalog"/>. A pack with no layers is left out: it is
    /// the placeholder a catalog makes when its folder is missing, and it draws nothing.</summary>
    public static ScenarioPortraitOptions From(PortraitCatalog? catalog)
    {
        var packs = (catalog?.Packs ?? Array.Empty<PortraitSpeciesPack>())
            .Where(p => p.Layers.Count > 0)
            // A pack with its own roles (the Thrumbrood creature pack) is not a race's leader portraits.
            .Where(p => p.Roles.Count == 0)
            .Select(p => new PortraitPackOption(p.Id, p.Name, p.Author, p.License))
            .ToList();
        return new ScenarioPortraitOptions(packs);
    }

    /// <summary>The pack <paramref name="packId"/> shows, and whether it was a loaded pack. An
    /// unknown id shows human (or the first pack when human is missing), like the game does.
    /// The pack is null only when no packs are loaded.</summary>
    public (PortraitPackOption? Pack, bool Known) Resolve(string? packId)
    {
        var exact = Packs.FirstOrDefault(p => string.Equals(p.Id, packId?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return (exact, true);
        var fallback = Packs.FirstOrDefault(p => string.Equals(p.Id, FallbackPackId, StringComparison.OrdinalIgnoreCase))
                       ?? Packs.FirstOrDefault();
        return (fallback, false);
    }

    /// <summary>The seeds of the <see cref="PreviewCount"/> preview faces. The same draft seed and
    /// preview index always give the same faces; "Other faces" moves to the next index. Never 0,
    /// which draws an empty chair.</summary>
    public static int[] PreviewSeeds(int randomSeed, int previewIndex)
    {
        var start = new PortraitRng(randomSeed);
        var faces = new PortraitRng(unchecked((int)(start.NextUInt() + (uint)previewIndex * 0x9E3779B9u)));
        var seeds = new int[PreviewCount];
        for (int i = 0; i < seeds.Length; i++)
        {
            int seed;
            do
            {
                seed = (int)faces.NextUInt();
            } while (seed == 0);
            seeds[i] = seed;
        }
        return seeds;
    }
}
