using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pulsar4X.Api;

/// <summary>How a faction lays its paint out on a hull.</summary>
public enum LiveryPattern : byte
{
    /// <summary>Collars round the hull forward of the middle.</summary>
    Collars,
    /// <summary>A stripe down the back with a pinstripe each side.</summary>
    Spine,
    /// <summary>Three chevrons over the back, pointing to the nose.</summary>
    Chevrons,
    /// <summary>The nose painted, and a band at the tail.</summary>
    Nose,
    /// <summary>Three slanted bars over the back.</summary>
    Slashes,
    /// <summary>A long stripe down each side.</summary>
    Flanks,
}

/// <summary>
/// The parts of a ship livery a player has chosen, for the whole faction or for one ship class. Each part left null is taken from
/// the next one down: a class from its faction, the faction from the livery its id gives it (the client's ShipLivery.Of).
/// </summary>
/// <param name="Primary">The hull's own colour, "#RRGGBB"; null all the way down is the armour's.</param>
/// <param name="Accent">The colour of the pattern, the emblem and the code, "#RRGGBB".</param>
/// <param name="Secondary">The colour of the pattern's trim, "#RRGGBB".</param>
/// <param name="Pattern">How the paint is laid out.</param>
/// <param name="Emblem">The emblem, 0 to <see cref="Emblems"/> - 1.</param>
/// <param name="CodePrefix">What the hull code starts with, in place of the faction's letter: 1 to <see cref="MaxPrefix"/> of A-Z, 0-9 and "-".</param>
/// <param name="PrimarySpecular">Reflectivity / specular sheen of the primary hull paint, 0 (matte) to 1 (glossy); null inherits or defaults to matte.</param>
/// <param name="AccentSpecular">Reflectivity / specular sheen of the accent paint, 0 (matte) to 1 (glossy); null inherits or defaults to matte.</param>
/// <param name="SecondarySpecular">Reflectivity / specular sheen of the secondary trim paint, 0 (matte) to 1 (glossy); null inherits or defaults to matte.</param>
public sealed record ShipLiverySpec(string? Primary = null, string? Accent = null, string? Secondary = null,
    LiveryPattern? Pattern = null, int? Emblem = null, string? CodePrefix = null,
    float? PrimarySpecular = null, float? AccentSpecular = null, float? SecondarySpecular = null)
{
    public const int Emblems = 8;
    public const int MaxPrefix = 4;

    /// <summary>Nothing is chosen.</summary>
    public bool IsEmpty() => this == new ShipLiverySpec();

    /// <summary>A class's choices over its faction's, part by part; null when neither has chosen anything.</summary>
    public static ShipLiverySpec? Resolve(ShipLiverySpec? shipClass, ShipLiverySpec? faction)
    {
        var both = new ShipLiverySpec(
            shipClass?.Primary ?? faction?.Primary,
            shipClass?.Accent ?? faction?.Accent,
            shipClass?.Secondary ?? faction?.Secondary,
            shipClass?.Pattern ?? faction?.Pattern,
            shipClass?.Emblem ?? faction?.Emblem,
            shipClass?.CodePrefix ?? faction?.CodePrefix,
            shipClass?.PrimarySpecular ?? faction?.PrimarySpecular,
            shipClass?.AccentSpecular ?? faction?.AccentSpecular,
            shipClass?.SecondarySpecular ?? faction?.SecondarySpecular);
        return both.IsEmpty() ? null : both;
    }

    /// <summary>What is wrong with it, one line each; none when it can be painted.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        foreach (var (name, colour) in new[] { ("primary", Primary), ("accent", Accent), ("secondary", Secondary) })
            if (colour != null && ColourOf(colour) == null)
                problems.Add($"The {name} colour {colour} is not #RRGGBB.");
        foreach (var (name, spec) in new[] { ("primary", PrimarySpecular), ("accent", AccentSpecular), ("secondary", SecondarySpecular) })
            if (spec is { } s && (!float.IsFinite(s) || s < 0f || s > 1f))
                problems.Add($"The {name} specular {s} must be between 0 and 1.");
        if (Pattern is { } pattern && !Enum.IsDefined(pattern))
            problems.Add($"There is no pattern {pattern}.");
        if (Emblem is < 0 or >= Emblems)
            problems.Add($"There is no emblem {Emblem}.");
        if (CodePrefix != null && (CodePrefix.Length is 0 or > MaxPrefix || !CodePrefix.All(IsCodeCharacter)))
            problems.Add($"The hull code prefix must be 1 to {MaxPrefix} of A-Z, 0-9 and -.");
        return problems;
    }

    public static bool IsCodeCharacter(char c) => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-';

    /// <summary>Clamps a valid specular value to 0..1, or returns 0 when null or invalid.</summary>
    public static float SpecularOf(float? specular)
        => specular is { } s && float.IsFinite(s) ? Math.Clamp(s, 0f, 1f) : 0f;

    /// <summary>The colour "#RRGGBB" names, or null.</summary>
    public static (byte r, byte g, byte b)? ColourOf(string? hex)
        => hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb)
            ? ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;

    public static string Hex((byte r, byte g, byte b) colour) => $"#{colour.r:X2}{colour.g:X2}{colour.b:X2}";
}

/// <summary>Set the livery the faction's ships wear where their class does not say otherwise (commanded entity: the faction itself).
/// Null, or one with nothing chosen, goes back to the livery the faction's id gives it. A class's own is part of
/// <see cref="SaveShipDesignCommand"/>.</summary>
public sealed record SetFactionLiveryCommand(int TargetEntityId, ShipLiverySpec? Livery) : GameCommand(TargetEntityId);
