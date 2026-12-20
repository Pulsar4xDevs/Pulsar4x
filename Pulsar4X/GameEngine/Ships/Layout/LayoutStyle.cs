using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Layout;

public enum LayoutStyleScope
{
    /// <summary>A faction's house style.</summary>
    Faction,
    /// <summary>Overrides for one design, layered on the faction style.</summary>
    Design,
}

/// <summary>How the armour ends at the nose or the stern (see <see cref="HullContour"/>).</summary>
public enum HullEndShape
{
    /// <summary>The corners cut at 45 degrees round the internals.</summary>
    Cut45,
    /// <summary>An elliptical cap from full width down to a round tip; fore (or aft) items are tucked into it.</summary>
    Rounded,
    /// <summary>A flat end with rounded corners; fore (or aft) items are tucked into it.</summary>
    Blunt,
    /// <summary>A straight wedge from full width to a point (sloped armour at the end); its fineness sets the angle, see
    /// <see cref="HullEnds.TaperAngleDeg"/>. Fore (or aft) items are tucked into it.</summary>
    Taper,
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
    /// <summary>
    /// Armour standoff (armour-standoff-1219), metres: clearance between the internal parts and the inside of the armour on top of
    /// <see cref="BulkheadGapM"/> (which is also the space between sections and stays so). 0 (the default) is the armour where it
    /// always was, the bulkhead gap off the parts. See <see cref="ResolvedLayoutStyle.ArmorClearanceM"/>.
    /// </summary>
    public double? ArmorStandoffM { get; init; }
    public bool? SpacedArmor { get; init; }
    /// <summary>Gap between the armor belt and the spaced-armor skin.</summary>
    public double? SpacedArmorGapM { get; init; }
    /// <summary>Mirror port and starboard exposed mounts.</summary>
    public bool? Symmetric { get; init; }
    public HullEndShape? NoseShape { get; init; }
    /// <summary>Rounded: nose length as a share of the hull width. Blunt: corner radius as a share of half the width.</summary>
    public double? NoseFineness { get; init; }
    public HullEndShape? SternShape { get; init; }
    /// <summary>As <see cref="NoseFineness"/>, for the stern.</summary>
    public double? SternFineness { get; init; }
    /// <summary>The angle to the axis at which the hull's side falls from a taller part to a lower one (see <see cref="HullEnds.SideSlopeDeg"/>);
    /// across the ship too, the 3D section's skin falling from one part to a lower or narrower one beside it (ShipSceneBuilder.Mould).</summary>
    public double? SideSlopeDeg { get; init; }
    /// <summary>Hull moulding 1219: the 3D hull's section seen from the bow (Oval, Chamfered or Blocky). A blocky or chamfered
    /// hull holds a box-shaped hold without ballooning wide round its corners.</summary>
    public HullSectionShape? CrossSection { get; init; }
    /// <summary>How much of each corner of a Chamfered or Blocky section is taken off, 0..1 (see <see cref="HullBody3D.SectionCorner"/>).</summary>
    public double? CornerRounding { get; init; }
    /// <summary>How tightly the armour moulds to each part along the ship and across it, 0..1: 1 hugs every part, dipping into each gap
    /// between two; less bridges the shorter gaps at the lower part's height (0 bridges every gap). See <see cref="HullEnds.Relax"/>.
    /// Across the ship (armour-standoff-1219, ShipSceneBuilder.Mould) the 3D section comes in round the parts that share of the way
    /// from the plain section (oval, chamfered or blocky): 1 follows the parts' own sections, 0 is the plain section.</summary>
    public double? HullMoulding { get; init; }
    /// <summary>Overrides <see cref="LayoutSettings.StraddleInsideFraction"/>.</summary>
    public double? StraddleInsideFraction { get; init; }
    /// <summary>Overrides <see cref="LayoutSettings.MountSpacingM"/>.</summary>
    public double? MountSpacingM { get; init; }
    /// <summary>Overrides <see cref="LayoutSettings.ExternalStandoffM"/>.</summary>
    public double? ExternalStandoffM { get; init; }
    /// <summary>Overrides <see cref="LayoutSettings.DefaultPlumeHalfAngleDeg"/>.</summary>
    public double? PlumeHalfAngleDeg { get; init; }
    /// <summary>
    /// Designer-fixes item 2: a cluster of one engine design at the stern stands side by side in one row across the ship, instead of
    /// in a ring round the stern (the default).
    /// </summary>
    public bool? EnginesSideBySide { get; init; }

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
            ArmorStandoffM = design.ArmorStandoffM ?? faction.ArmorStandoffM,
            SpacedArmor = design.SpacedArmor ?? faction.SpacedArmor,
            SpacedArmorGapM = design.SpacedArmorGapM ?? faction.SpacedArmorGapM,
            Symmetric = design.Symmetric ?? faction.Symmetric,
            NoseShape = design.NoseShape ?? faction.NoseShape,
            NoseFineness = design.NoseFineness ?? faction.NoseFineness,
            SternShape = design.SternShape ?? faction.SternShape,
            SternFineness = design.SternFineness ?? faction.SternFineness,
            SideSlopeDeg = design.SideSlopeDeg ?? faction.SideSlopeDeg,
            CrossSection = design.CrossSection ?? faction.CrossSection,
            CornerRounding = design.CornerRounding ?? faction.CornerRounding,
            HullMoulding = design.HullMoulding ?? faction.HullMoulding,
            StraddleInsideFraction = design.StraddleInsideFraction ?? faction.StraddleInsideFraction,
            MountSpacingM = design.MountSpacingM ?? faction.MountSpacingM,
            ExternalStandoffM = design.ExternalStandoffM ?? faction.ExternalStandoffM,
            PlumeHalfAngleDeg = design.PlumeHalfAngleDeg ?? faction.PlumeHalfAngleDeg,
            EnginesSideBySide = design.EnginesSideBySide ?? faction.EnginesSideBySide,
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
            ArmorStandoffM = merged.ArmorStandoffM ?? d.ArmorStandoffM,
            SpacedArmor = merged.SpacedArmor ?? d.SpacedArmor,
            SpacedArmorGapM = merged.SpacedArmorGapM ?? d.SpacedArmorGapM,
            Symmetric = merged.Symmetric ?? d.Symmetric,
            NoseShape = merged.NoseShape ?? d.NoseShape,
            NoseFineness = merged.NoseFineness ?? d.NoseFineness,
            SternShape = merged.SternShape ?? d.SternShape,
            SternFineness = merged.SternFineness ?? d.SternFineness,
            SideSlopeDeg = merged.SideSlopeDeg ?? d.SideSlopeDeg,
            CrossSection = merged.CrossSection ?? d.CrossSection,
            CornerRounding = merged.CornerRounding ?? d.CornerRounding,
            HullMoulding = merged.HullMoulding ?? d.HullMoulding,
            StraddleInsideFraction = merged.StraddleInsideFraction ?? d.StraddleInsideFraction,
            MountSpacingM = merged.MountSpacingM ?? d.MountSpacingM,
            ExternalStandoffM = merged.ExternalStandoffM ?? d.ExternalStandoffM,
            PlumeHalfAngleDeg = merged.PlumeHalfAngleDeg ?? d.PlumeHalfAngleDeg,
            EnginesSideBySide = merged.EnginesSideBySide ?? d.EnginesSideBySide,
        };
    }

    /// <summary>True when no rule field is set (an override that overrides nothing).</summary>
    public bool IsEmpty => TargetAspect == null && CoreOrderForeToAft == null && ProtectFirst == null && SolarFace == null
                           && SensorFace == null && BulkheadGapM == null && ArmorStandoffM == null && SpacedArmor == null && SpacedArmorGapM == null
                           && Symmetric == null && NoseShape == null && NoseFineness == null && SternShape == null
                           && SternFineness == null && SideSlopeDeg == null && CrossSection == null && CornerRounding == null
                           && HullMoulding == null && StraddleInsideFraction == null && MountSpacingM == null
                           && ExternalStandoffM == null && PlumeHalfAngleDeg == null && EnginesSideBySide == null;

    /// <summary>A faction-scope style with every field of <paramref name="resolved"/> set, named <paramref name="id"/>.</summary>
    public static LayoutStyle From(ResolvedLayoutStyle resolved, string id, string? name) => new()
    {
        Id = id,
        Name = name,
        Scope = LayoutStyleScope.Faction,
        TargetAspect = resolved.TargetAspect,
        CoreOrderForeToAft = resolved.CoreOrderForeToAft.ToArray(),
        ProtectFirst = resolved.ProtectFirst.ToArray(),
        SolarFace = resolved.SolarFace,
        SensorFace = resolved.SensorFace,
        BulkheadGapM = resolved.BulkheadGapM,
        ArmorStandoffM = resolved.ArmorStandoffM,
        SpacedArmor = resolved.SpacedArmor,
        SpacedArmorGapM = resolved.SpacedArmorGapM,
        Symmetric = resolved.Symmetric,
        NoseShape = resolved.NoseShape,
        NoseFineness = resolved.NoseFineness,
        SternShape = resolved.SternShape,
        SternFineness = resolved.SternFineness,
        SideSlopeDeg = resolved.SideSlopeDeg,
        CrossSection = resolved.CrossSection,
        CornerRounding = resolved.CornerRounding,
        HullMoulding = resolved.HullMoulding,
        StraddleInsideFraction = resolved.StraddleInsideFraction,
        MountSpacingM = resolved.MountSpacingM,
        ExternalStandoffM = resolved.ExternalStandoffM,
        PlumeHalfAngleDeg = resolved.PlumeHalfAngleDeg,
        EnginesSideBySide = resolved.EnginesSideBySide,
    };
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
        ArmorStandoffM = 0,
        SpacedArmor = false,
        SpacedArmorGapM = 1.0,
        Symmetric = true,
        NoseShape = HullEndShape.Rounded,
        NoseFineness = 0.5,
        SternShape = HullEndShape.Cut45,
        SternFineness = 0.5,
        SideSlopeDeg = 45,
        CrossSection = HullSectionShape.Oval,
        CornerRounding = 0.3,
        HullMoulding = 0.8,
    };

    /// <summary>Lowest and highest nose or stern fineness the style accepts.</summary>
    public const double MinFineness = 0.05, MaxFineness = 3.0;

    /// <summary>Lowest and highest side slope the style accepts, degrees.</summary>
    public const double MinSideSlopeDeg = 10, MaxSideSlopeDeg = 80;

    /// <summary>Lowest and highest corner rounding and hull moulding the style accepts.</summary>
    public const double MinShare = 0, MaxShare = 1;

    /// <summary>The most armour standoff the style accepts, metres (<see cref="ArmorStandoffM"/>; the least is 0).</summary>
    public const double MaxArmorStandoffM = 3;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public LayoutStyleScope Scope { get; init; }
    public double TargetAspect { get; init; }
    public required IReadOnlyList<CoreCategory> CoreOrderForeToAft { get; init; }
    public required IReadOnlyList<string> ProtectFirst { get; init; }
    public LayoutFace SolarFace { get; init; }
    public LayoutFace SensorFace { get; init; }
    public double BulkheadGapM { get; init; }
    /// <summary>Clearance between the internal parts and the armour on top of the bulkhead gap (<see cref="LayoutStyle.ArmorStandoffM"/>).</summary>
    public double ArmorStandoffM { get; init; }
    public bool SpacedArmor { get; init; }
    public double SpacedArmorGapM { get; init; }
    public bool Symmetric { get; init; }
    public HullEndShape NoseShape { get; init; }
    public double NoseFineness { get; init; }
    public HullEndShape SternShape { get; init; }
    public double SternFineness { get; init; }
    public double SideSlopeDeg { get; init; }
    /// <summary>The 3D hull's section (<see cref="LayoutStyle.CrossSection"/>); the default is the oval.</summary>
    public HullSectionShape CrossSection { get; init; }
    /// <summary>How much of each corner of a Chamfered or Blocky section is taken off (<see cref="LayoutStyle.CornerRounding"/>).</summary>
    public double CornerRounding { get; init; }
    /// <summary>How tightly the armour moulds to each part (<see cref="LayoutStyle.HullMoulding"/>): 1 hugs every part.</summary>
    public double HullMoulding { get; init; }
    /// <summary>The <see cref="LayoutSettings"/> knobs this style sets; null keeps the solver's own setting.</summary>
    public double? StraddleInsideFraction { get; init; }
    public double? MountSpacingM { get; init; }
    public double? ExternalStandoffM { get; init; }
    public double? PlumeHalfAngleDeg { get; init; }
    /// <summary>A cluster of one engine design stands side by side across the stern; false (the default): in a ring round it.</summary>
    public bool EnginesSideBySide { get; init; }

    /// <summary>
    /// True when the design itself (a design override) or the faction's house style chose the nose or stern: the solver keeps
    /// those ends even when they add a layout error, which the designer then shows, instead of quietly falling back to plainer
    /// ends. Ends from a preset or the defaults are not kept.
    /// </summary>
    public bool KeepEnds { get; init; }

    /// <summary>
    /// Armour standoff (armour-standoff-1219): how far the inside of the armour stands off the internal parts, metres: the bulkhead
    /// gap plus the armour standoff. What the plan's contour, the 3D hull, the bay doors, the spine mounts and the hull's sizing keep
    /// between a part and the armour; the space between sections stays the bulkhead gap alone.
    /// </summary>
    public double ArmorClearanceM => Math.Max(0, BulkheadGapM) + Math.Max(0, ArmorStandoffM);

    /// <summary>The nose and stern shapes, the side slope and how far the armour bridges gaps, as the contour takes them.</summary>
    public HullEnds Ends => new(NoseShape, NoseFineness, SternShape, SternFineness, SideSlopeDeg, 1 - HullMoulding);

    /// <summary><paramref name="settings"/> with this style's knobs on top.</summary>
    public LayoutSettings ApplyTo(LayoutSettings settings) => settings with
    {
        StraddleInsideFraction = StraddleInsideFraction ?? settings.StraddleInsideFraction,
        MountSpacingM = MountSpacingM ?? settings.MountSpacingM,
        ExternalStandoffM = ExternalStandoffM ?? settings.ExternalStandoffM,
        DefaultPlumeHalfAngleDeg = PlumeHalfAngleDeg ?? settings.DefaultPlumeHalfAngleDeg,
    };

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
        if (!(ArmorStandoffM >= 0 && ArmorStandoffM <= MaxArmorStandoffM))
            problems.Add($"ArmorStandoffM must be between 0 and {MaxArmorStandoffM}.");
        if (SpacedArmor && !(SpacedArmorGapM > 0))
            problems.Add("SpacedArmorGapM must be above zero when SpacedArmor is on.");
        if (!Enum.IsDefined(NoseShape) || !Enum.IsDefined(SternShape))
            problems.Add("NoseShape and SternShape must be Cut45, Rounded, Blunt or Taper.");
        if (!(NoseFineness >= MinFineness && NoseFineness <= MaxFineness) || !(SternFineness >= MinFineness && SternFineness <= MaxFineness))
            problems.Add($"NoseFineness and SternFineness must be between {MinFineness} and {MaxFineness}.");
        if (!(SideSlopeDeg >= MinSideSlopeDeg && SideSlopeDeg <= MaxSideSlopeDeg))
            problems.Add($"SideSlopeDeg must be between {MinSideSlopeDeg} and {MaxSideSlopeDeg}.");
        if (!Enum.IsDefined(CrossSection))
            problems.Add("CrossSection must be Oval, Chamfered or Blocky.");
        if (!(CornerRounding >= MinShare && CornerRounding <= MaxShare))
            problems.Add($"CornerRounding must be between {MinShare} and {MaxShare}.");
        if (!(HullMoulding >= MinShare && HullMoulding <= MaxShare))
            problems.Add($"HullMoulding must be between {MinShare} and {MaxShare}.");
        if (StraddleInsideFraction is { } f && !(f >= 0 && f <= 1))
            problems.Add("StraddleInsideFraction must be between 0 and 1.");
        if (MountSpacingM is { } m && !(m >= 0))
            problems.Add("MountSpacingM must not be negative.");
        if (ExternalStandoffM is { } x && !(x >= 0))
            problems.Add("ExternalStandoffM must not be negative.");
        if (PlumeHalfAngleDeg is { } p && !(p >= 0 && p <= 89))
            problems.Add("PlumeHalfAngleDeg must be between 0 and 89.");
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
