using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pulsar4X.Damage.Abstractions;

/// <summary>Where a <see cref="MaterialProfile.Key"/> came from. See <see cref="MaterialKeys"/>.</summary>
public enum MaterialKeyKind
{
    /// <summary>A plain resource: the key is the resource id (e.g. "stainless-steel", "aluminium", "water").</summary>
    Resource,
    /// <summary>A mass-weighted blend of several resources in one zone: "composite:copper=0.300|stainless-steel=0.700".</summary>
    Composite,
    /// <summary>A hull armour plate: "armor:&lt;resource id&gt;".</summary>
    Armor,
    /// <summary>A component with no resource physics data: "component:&lt;component design id&gt;", a generic structure and machinery blend.</summary>
    Component,
    /// <summary>Something a tank or hold holds that has no physics profile of its own: "contents:&lt;cargo id&gt;" (a loose bulk material).</summary>
    Contents,
}

/// <summary>One resource of a <see cref="MaterialKeyInfo"/> and its share of the material's mass (0..1, the parts sum to 1).</summary>
public readonly record struct MaterialPart(string Id, double MassFraction);

/// <summary>A <see cref="MaterialProfile.Key"/> taken apart.</summary>
/// <param name="Id">The resource, component design or cargo id for every kind but <see cref="MaterialKeyKind.Composite"/>; the whole key for a composite.</param>
/// <param name="Parts">The resources the material is made of, in ordinal id order, with their mass fractions. A plain resource,
/// armour or contents key has the one part (<paramref name="Id"/>, 1); a composite has every part of its blend; a component
/// has none (its blend is generic).</param>
public sealed record MaterialKeyInfo(MaterialKeyKind Kind, string Id, IReadOnlyList<MaterialPart> Parts)
{
    /// <summary>The part with the largest mass fraction (ties go to the smaller id, ordinal), or null when there are no parts.</summary>
    public MaterialPart? Dominant => Parts.Count == 0
        ? null
        : Parts.OrderByDescending(p => p.MassFraction).ThenBy(p => p.Id, StringComparer.Ordinal).First();
}

/// <summary>
/// Reads the structure of a <see cref="MaterialProfile.Key"/>. Pulsar builds these keys deterministically (one key always means
/// one profile), so an engine can map a scene material to one of its own by resource id without Pulsar dependencies:
/// <list type="bullet">
/// <item><c>stainless-steel</c> a plain resource id.</item>
/// <item><c>composite:copper=0.300|stainless-steel=0.700</c> a blend; fractions are mass fractions to three places, parts in ordinal id order.</item>
/// <item><c>armor:aluminium</c> an armour plate of that resource.</item>
/// <item><c>component:&lt;design id&gt;</c> a generic structure blend; use the profile's numbers, not a resource.</item>
/// <item><c>contents:&lt;cargo id&gt;</c> loose bulk stored goods with no physics profile; use the profile's numbers.</item>
/// </list>
/// The profile's own numbers (<see cref="MaterialProfile.DensityKgM3"/> and so on) are always the authority for the material's
/// properties, a blend's included; the key only says what it is made of.
/// </summary>
public static class MaterialKeys
{
    public const string CompositePrefix = "composite:";
    public const string ArmorPrefix = "armor:";
    public const string ComponentPrefix = "component:";
    public const string ContentsPrefix = "contents:";

    /// <summary>
    /// Pulsar's default material: wherever an engine needs a material nobody named (bulkheads, an untagged round, an unknown key),
    /// it takes this one from <see cref="ShipScene.MaterialLibrary"/>.
    /// </summary>
    public const string DefaultMaterialId = "stainless-steel";

    /// <summary>Takes a key apart. A key it does not recognise is a plain <see cref="MaterialKeyKind.Resource"/>; never throws.</summary>
    public static MaterialKeyInfo Parse(string key)
    {
        key ??= "";
        if (key.StartsWith(CompositePrefix, StringComparison.Ordinal))
        {
            var parts = new List<MaterialPart>();
            foreach (var piece in key.Substring(CompositePrefix.Length).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = piece.LastIndexOf('=');
                if (eq <= 0 || !double.TryParse(piece.AsSpan(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double f)
                    || !double.IsFinite(f) || f < 0)
                    return new MaterialKeyInfo(MaterialKeyKind.Resource, key, new[] { new MaterialPart(key, 1) });
                parts.Add(new MaterialPart(piece.Substring(0, eq), f));
            }
            if (parts.Count > 0)
            {
                double total = parts.Sum(p => p.MassFraction);
                if (total > 0)
                    return new MaterialKeyInfo(MaterialKeyKind.Composite, key,
                        parts.Select(p => p with { MassFraction = p.MassFraction / total }).OrderBy(p => p.Id, StringComparer.Ordinal).ToList());
            }
            return new MaterialKeyInfo(MaterialKeyKind.Resource, key, new[] { new MaterialPart(key, 1) });
        }
        if (key.StartsWith(ArmorPrefix, StringComparison.Ordinal))
            return Single(MaterialKeyKind.Armor, key.Substring(ArmorPrefix.Length));
        if (key.StartsWith(ContentsPrefix, StringComparison.Ordinal))
            return Single(MaterialKeyKind.Contents, key.Substring(ContentsPrefix.Length));
        if (key.StartsWith(ComponentPrefix, StringComparison.Ordinal))
            return new MaterialKeyInfo(MaterialKeyKind.Component, key.Substring(ComponentPrefix.Length), Array.Empty<MaterialPart>());
        return Single(MaterialKeyKind.Resource, key);
    }

    static MaterialKeyInfo Single(MaterialKeyKind kind, string id)
        => new(kind, id, new[] { new MaterialPart(id, 1) });

    /// <summary>
    /// The scene's materials by key, for an engine's lookups. Throws when two materials share a key, which a scene never does.
    /// </summary>
    public static IReadOnlyDictionary<string, MaterialProfile> Index(ShipScene scene)
        => scene.Materials.ToDictionary(m => m.Key, StringComparer.Ordinal);
}
