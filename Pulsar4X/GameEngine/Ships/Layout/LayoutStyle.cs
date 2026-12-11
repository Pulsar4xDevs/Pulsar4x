using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

public enum LayoutStyleScope
{
    /// <summary>A faction's house style.</summary>
    Faction,
    /// <summary>Overrides for one design, layered on the faction style.</summary>
    Design,
}

/// <summary>
/// A layout house style. Every rule field is nullable: a design-scoped style only sets what it overrides,
/// and <see cref="Resolve(LayoutStyle, LayoutStyle?)"/> fills the rest from the faction style, then from the defaults.
/// </summary>
public sealed record LayoutStyle
{
    public required string Id { get; init; }
    public string? Name { get; init; }
    public LayoutStyleScope Scope { get; init; } = LayoutStyleScope.Faction;
    /// <summary>Wanted internal length:width.</summary>
    public double? TargetAspect { get; init; }
    /// <summary>Spine order from the nose aft. Engines are always laid aft-most whatever this says.</summary>
    public IReadOnlyList<CoreCategory>? CoreOrderForeToAft { get; init; }
    /// <summary>Categories (by name), slot ids or component design ids kept deepest, near the centreline; first is most protected.</summary>
    public IReadOnlyList<string>? ProtectFirst { get; init; }
    public LayoutFace? SolarFace { get; init; }
    public LayoutFace? SensorFace { get; init; }
    /// <summary>Clearance between internals and the armor, and between spine sections.</summary>
    public double? BulkheadGapM { get; init; }
    public bool? SpacedArmor { get; init; }
    /// <summary>Gap between the armor belt and the spaced-armor skin.</summary>
    public double? SpacedArmorGapM { get; init; }
    /// <summary>Mirror port and starboard exposed mounts.</summary>
    public bool? Symmetric { get; init; }

    /// <summary>Layer <paramref name="design"/> on <paramref name="faction"/>: every null field of the design falls back to the faction.</summary>
    public static LayoutStyle Merge(LayoutStyle faction, LayoutStyle? design)
    {
        if (design == null)
            return faction;
        return new LayoutStyle
        {
            Id = design.Id,
            Name = design.Name ?? faction.Name,
            Scope = LayoutStyleScope.Design,
            TargetAspect = design.TargetAspect ?? faction.TargetAspect,
            CoreOrderForeToAft = design.CoreOrderForeToAft ?? faction.CoreOrderForeToAft,
            ProtectFirst = design.ProtectFirst ?? faction.ProtectFirst,
            SolarFace = design.SolarFace ?? faction.SolarFace,
            SensorFace = design.SensorFace ?? faction.SensorFace,
            BulkheadGapM = design.BulkheadGapM ?? faction.BulkheadGapM,
            SpacedArmor = design.SpacedArmor ?? faction.SpacedArmor,
            SpacedArmorGapM = design.SpacedArmorGapM ?? faction.SpacedArmorGapM,
            Symmetric = design.Symmetric ?? faction.Symmetric,
        };
    }

    /// <summary>Merge, then fill anything still null from <see cref="ResolvedLayoutStyle.Defaults"/>.</summary>
    public static ResolvedLayoutStyle Resolve(LayoutStyle faction, LayoutStyle? design = null)
    {
        var merged = Merge(faction, design);
        var d = ResolvedLayoutStyle.Defaults;
        return new ResolvedLayoutStyle
        {
            Id = merged.Id,
            Name = merged.Name ?? merged.Id,
            Scope = merged.Scope,
            TargetAspect = merged.TargetAspect ?? d.TargetAspect,
            CoreOrderForeToAft = merged.CoreOrderForeToAft ?? d.CoreOrderForeToAft,
            ProtectFirst = merged.ProtectFirst ?? d.ProtectFirst,
            SolarFace = merged.SolarFace ?? d.SolarFace,
            SensorFace = merged.SensorFace ?? d.SensorFace,
            BulkheadGapM = merged.BulkheadGapM ?? d.BulkheadGapM,
            SpacedArmor = merged.SpacedArmor ?? d.SpacedArmor,
            SpacedArmorGapM = merged.SpacedArmorGapM ?? d.SpacedArmorGapM,
            Symmetric = merged.Symmetric ?? d.Symmetric,
        };
    }
}

/// <summary>A layout style with every field set; what the solver and validator read.</summary>
public sealed record ResolvedLayoutStyle
{
    public static ResolvedLayoutStyle Defaults { get; } = new()
    {
        Id = "default",
        Name = "Default",
        Scope = LayoutStyleScope.Faction,
        TargetAspect = 4,
        CoreOrderForeToAft = new[]
        {
            CoreCategory.Bridge, CoreCategory.Sensors, CoreCategory.Crew, CoreCategory.Reactor,
            CoreCategory.Cargo, CoreCategory.Fuel, CoreCategory.Engines,
        },
        ProtectFirst = Array.Empty<string>(),
        SolarFace = LayoutFace.Both,
        SensorFace = LayoutFace.Fore,
        BulkheadGapM = 0.5,
        SpacedArmor = false,
        SpacedArmorGapM = 1.0,
        Symmetric = true,
    };

    public required string Id { get; init; }
    public required string Name { get; init; }
    public LayoutStyleScope Scope { get; init; }
    public double TargetAspect { get; init; }
    public required IReadOnlyList<CoreCategory> CoreOrderForeToAft { get; init; }
    public required IReadOnlyList<string> ProtectFirst { get; init; }
    public LayoutFace SolarFace { get; init; }
    public LayoutFace SensorFace { get; init; }
    public double BulkheadGapM { get; init; }
    public bool SpacedArmor { get; init; }
    public double SpacedArmorGapM { get; init; }
    public bool Symmetric { get; init; }

    /// <summary>What is wrong with this style, if anything. An empty list means the style is usable.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(Id))
            problems.Add("Id is empty.");
        if (!(TargetAspect > 0))
            problems.Add("TargetAspect must be above zero.");
        if (CoreOrderForeToAft.Count == 0)
            problems.Add("CoreOrderForeToAft is empty.");
        if (CoreOrderForeToAft.Distinct().Count() != CoreOrderForeToAft.Count)
            problems.Add("CoreOrderForeToAft repeats a category.");
        if (ProtectFirst.Any(string.IsNullOrWhiteSpace))
            problems.Add("ProtectFirst has an empty entry.");
        if ((SolarFace & ~LayoutFace.All) != 0 || SolarFace == LayoutFace.None)
            problems.Add("SolarFace must name at least one face.");
        if ((SensorFace & ~LayoutFace.All) != 0 || SensorFace == LayoutFace.None)
            problems.Add("SensorFace must name at least one face.");
        if (!(BulkheadGapM >= 0))
            problems.Add("BulkheadGapM must not be negative.");
        if (SpacedArmor && !(SpacedArmorGapM > 0))
            problems.Add("SpacedArmorGapM must be above zero when SpacedArmor is on.");
        return problems;
    }
}

/// <summary>Built-in faction house styles.</summary>
public static class LayoutStylePresets
{
    /// <summary>A compact, armored, symmetric warship: reactor and bridge buried deep, spaced armor, sensors fore.</summary>
    public static LayoutStyle BalancedWarship { get; } = new()
    {
        Id = "balanced-warship",
        Name = "Balanced Warship",
        Scope = LayoutStyleScope.Faction,
        TargetAspect = 4,
        CoreOrderForeToAft = new[]
        {
            CoreCategory.Sensors, CoreCategory.Bridge, CoreCategory.Crew, CoreCategory.Reactor,
            CoreCategory.Fuel, CoreCategory.Cargo, CoreCategory.Engines,
        },
        ProtectFirst = new[] { nameof(CoreCategory.Reactor), nameof(CoreCategory.Bridge), nameof(CoreCategory.Crew) },
        SolarFace = LayoutFace.Both,
        SensorFace = LayoutFace.Fore,
        BulkheadGapM = 0.5,
        SpacedArmor = true,
        SpacedArmorGapM = 1.0,
        Symmetric = true,
    };

    /// <summary>A long, thin freighter: cargo amidships, light bulkheads, no spaced armor, solar on both sides.</summary>
    public static LayoutStyle SlimFreighter { get; } = new()
    {
        Id = "slim-freighter",
        Name = "Slim Freighter",
        Scope = LayoutStyleScope.Faction,
        TargetAspect = 8,
        CoreOrderForeToAft = new[]
        {
            CoreCategory.Bridge, CoreCategory.Sensors, CoreCategory.Crew, CoreCategory.Cargo,
            CoreCategory.Fuel, CoreCategory.Reactor, CoreCategory.Engines,
        },
        ProtectFirst = new[] { nameof(CoreCategory.Bridge), nameof(CoreCategory.Reactor) },
        SolarFace = LayoutFace.Both,
        SensorFace = LayoutFace.Fore | LayoutFace.Both,
        BulkheadGapM = 0.3,
        SpacedArmor = false,
        SpacedArmorGapM = 0.5,
        Symmetric = true,
    };

    public static IReadOnlyList<LayoutStyle> All { get; } = new[] { BalancedWarship, SlimFreighter };
}
