using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// A <see cref="LayoutStyle"/>'s rules to and from the API's <see cref="ShipLayoutRules"/>, which carries enums as their names.
/// </summary>
public static class LayoutStyleRules
{
    public static ShipLayoutRules ToRules(LayoutStyle style) => new(
        style.TargetAspect,
        style.CoreOrderForeToAft?.Select(c => c.ToString()).ToArray(),
        style.ProtectFirst?.ToArray(),
        style.SolarFace?.ToString(),
        style.SensorFace?.ToString(),
        style.BulkheadGapM,
        style.SpacedArmor,
        style.SpacedArmorGapM,
        style.Symmetric,
        style.NoseShape?.ToString(),
        style.NoseFineness,
        style.SternShape?.ToString(),
        style.SternFineness,
        style.StraddleInsideFraction,
        style.MountSpacingM,
        style.ExternalStandoffM,
        style.PlumeHalfAngleDeg,
        style.SideSlopeDeg,
        style.EnginesSideBySide,
        style.CrossSection?.ToString(),
        style.CornerRounding,
        style.HullMoulding,
        style.ArmorStandoffM);

    /// <summary>
    /// The style <paramref name="rules"/> describe, with <paramref name="id"/> and <paramref name="name"/>; null with
    /// <paramref name="error"/> set when a name is not a known core category, face, end shape or cross-section.
    /// </summary>
    public static LayoutStyle? FromRules(ShipLayoutRules rules, string id, string? name, LayoutStyleScope scope, out string? error)
    {
        error = null;
        var order = new List<CoreCategory>();
        foreach (var text in rules.CoreOrderForeToAft ?? Array.Empty<string>())
        {
            if (!Enum.TryParse<CoreCategory>(text, out var category) || !Enum.IsDefined(category))
            {
                error = $"Unknown core category '{text}'.";
                return null;
            }
            order.Add(category);
        }
        LayoutFace? solar = null, sensor = null;
        HullEndShape? nose = null, stern = null;
        HullSectionShape? section = null;
        if (rules.SolarFace != null && (solar = Face(rules.SolarFace)) == null)
            error = $"Unknown solar face '{rules.SolarFace}'.";
        else if (rules.SensorFace != null && (sensor = Face(rules.SensorFace)) == null)
            error = $"Unknown sensor face '{rules.SensorFace}'.";
        else if (rules.NoseShape != null && (nose = Shape(rules.NoseShape)) == null)
            error = $"Unknown nose shape '{rules.NoseShape}'.";
        else if (rules.SternShape != null && (stern = Shape(rules.SternShape)) == null)
            error = $"Unknown stern shape '{rules.SternShape}'.";
        else if (rules.CrossSection != null && (section = Section(rules.CrossSection)) == null)
            error = $"Unknown cross-section '{rules.CrossSection}'.";
        if (error != null)
            return null;
        return new LayoutStyle
        {
            Id = id,
            Name = name,
            Scope = scope,
            TargetAspect = rules.TargetAspect,
            CoreOrderForeToAft = rules.CoreOrderForeToAft != null ? order : null,
            ProtectFirst = rules.ProtectFirst?.ToArray(),
            SolarFace = solar,
            SensorFace = sensor,
            BulkheadGapM = rules.BulkheadGapM,
            SpacedArmor = rules.SpacedArmor,
            SpacedArmorGapM = rules.SpacedArmorGapM,
            Symmetric = rules.Symmetric,
            NoseShape = nose,
            NoseFineness = rules.NoseFineness,
            SternShape = stern,
            SternFineness = rules.SternFineness,
            StraddleInsideFraction = rules.StraddleInsideFraction,
            MountSpacingM = rules.MountSpacingM,
            ExternalStandoffM = rules.ExternalStandoffM,
            PlumeHalfAngleDeg = rules.PlumeHalfAngleDeg,
            SideSlopeDeg = rules.SideSlopeDeg,
            EnginesSideBySide = rules.EnginesSideBySide,
            CrossSection = section,
            CornerRounding = rules.CornerRounding,
            HullMoulding = rules.HullMoulding,
            ArmorStandoffM = rules.ArmorStandoffM,
        };
    }

    static LayoutFace? Face(string text)
        => Enum.TryParse<LayoutFace>(text, out var face) && face != LayoutFace.None && (face & ~LayoutFace.All) == 0 ? face : null;

    static HullEndShape? Shape(string text)
        => Enum.TryParse<HullEndShape>(text, out var shape) && Enum.IsDefined(shape) ? shape : null;

    static HullSectionShape? Section(string text)
        => Enum.TryParse<HullSectionShape>(text, out var section) && Enum.IsDefined(section) ? section : null;
}
