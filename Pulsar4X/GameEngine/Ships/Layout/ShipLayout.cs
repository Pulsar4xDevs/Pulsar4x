using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

/// <summary>
/// Where one slot sits in a <see cref="ShipLayout"/>.
/// </summary>
public sealed record SlotPlacement
{
    /// <summary>The persistent slot id, e.g. "s1".</summary>
    public required string SlotId { get; init; }
    public required string ComponentDesignId { get; init; }
    /// <summary>The footprint in the plan view, after rotation (metres).</summary>
    public RectM RectM { get; init; }
    /// <summary>0, 90, 180 or 270. Anything else is reported by the validator as InvalidRotation.</summary>
    public int RotationDeg { get; init; }
    public SlotSide Side { get; init; }
    public string? MountedOnSlotId { get; init; }
    public bool Pinned { get; init; }
    /// <summary>
    /// Designer overhaul (Q4, stable layout): left where it is when another part was moved, so a refresh keeps it there as it keeps
    /// a pinned part; unlike a pin it is not the player's own choice, shows no pin, and Auto-Layout or Reset Pins let it go.
    /// Never set together with <see cref="Pinned"/>.
    /// </summary>
    public bool Held { get; init; }
    /// <summary>
    /// Designer overhaul (Q5, free angles for outer parts): a further turn, degrees counter-clockwise, on top of
    /// <see cref="RotationDeg"/>, within -45..45. The part's whole angle is <see cref="AngleDeg"/>. <see cref="RectM"/> stays the
    /// quarter-turned box the part is measured by; views and the 3D solids turn the part by the tilt about its centre.
    /// </summary>
    public double TiltDeg { get; init; }

    /// <summary>The part's whole angle, degrees counter-clockwise: <see cref="RotationDeg"/> plus <see cref="TiltDeg"/>.</summary>
    public double AngleDeg => RotationDeg + TiltDeg;
    /// <summary>
    /// Height of the part's centre above the plan (Z, metres; job component-shapes). Parts stand at their own height
    /// (<see cref="HeightM"/>), so copies of a part can stand one above another in decks at one spot of the plan: their
    /// footprints overlap in the plan, their Z ranges do not. 0 on the centre plane.
    /// </summary>
    public double ZM { get; init; }
    /// <summary>The part's own height (Z extent, metres), from its shape and design volume. 0: not known (a layout from before shapes).</summary>
    public double HeightM { get; init; }

    /// <summary>
    /// Job solar-panels-1219: mounted ventrally, flat under the hull's underside (-Z) instead of on a side of the plan. Only a solar
    /// panel may be (<see cref="LayoutRules.CanMountVentral"/>). Its <see cref="RectM"/> is where it lies under the hull in the plan,
    /// its <see cref="ZM"/> below the hull's belly there (<see cref="VentralMounts"/>); it is always <see cref="SlotSide.Outside"/>.
    /// The player's choice, kept with the layout: a re-layout keeps it ventral.
    /// </summary>
    public bool Ventral { get; init; }

    /// <summary>True when the two placements' Z ranges overlap (either height unknown counts as overlapping).</summary>
    public bool SharesHeightWith(SlotPlacement other, double toleranceM = 1e-6)
        => !(HeightM > 0 && other.HeightM > 0) || Math.Abs(ZM - other.ZM) < (HeightM + other.HeightM) / 2 - toleranceM;
}

/// <summary>A part the layout could not fit at its own shape (job component-shapes): placed anyway, never squashed, and reported.</summary>
public sealed record UnfittedPart(string SlotId, string Message);

/// <summary>
/// A ship's plan-view layout.
/// <para>Coordinates: top-down plan view in metres; +X = fore (nose), -X = aft, +Y = port, -Y = starboard.
/// Ships are treated as roughly 4-way symmetric (there is no "up" in space).</para>
/// <para>Each part keeps its own 3D shape (job component-shapes): its footprint is its own length and width, it stands its own
/// height (<see cref="SlotPlacement.HeightM"/>) at <see cref="SlotPlacement.ZM"/>, and copies of a part may stand one above
/// another in decks. The hull's diameter D (<see cref="SliceDepthM"/> = PI * D / 4) holds the tallest part.</para>
/// </summary>
public sealed record ShipLayout
{
    /// <summary>1 for a first layout; each re-layout from a previous layout adds one.</summary>
    public int LayoutVersion { get; init; }
    public required string StyleId { get; init; }
    /// <summary>Placements ordered by SlotId (ordinal).</summary>
    public required IReadOnlyList<SlotPlacement> Slots { get; init; }
    /// <summary>The closed armor outline, the outer face of the armor belt: a contour round the slots it holds (see <see cref="HullContour"/>), usually concave.</summary>
    public required Polygon2 ArmorOutlineM { get; init; }
    /// <summary>The outer spaced-armor skin when the style asks for spaced armor, else null.
    /// The skin is a thin plate with openings: it does not bury slots or block arcs.</summary>
    public Polygon2? SpacedArmorOutlineM { get; init; }
    /// <summary>
    /// The nose and stern shapes the outline was wrapped with: the style's, or simpler ones when the style's would not lay out
    /// cleanly (see <see cref="AutoLayoutSolver"/>). A layout saved before nose shapes has the default, the 45-degree cut it was made with.
    /// </summary>
    public HullEnds Ends { get; init; }
    /// <summary>
    /// Parts that do not fit the hull at their own shape (a hull of fixed diameter lower than a part): each is placed at its own
    /// size anyway and named here; <see cref="LayoutValidator"/> reports each as a <see cref="LayoutIssueCode.PartDoesNotFit"/> warning.
    /// </summary>
    public IReadOnlyList<UnfittedPart> Unfitted { get; init; } = Array.Empty<UnfittedPart>();
    /// <summary>
    /// PI * D / 4 for the hull's diameter D, which the layout grows to hold its tallest part (unless the design fixes it). Since
    /// job component-shapes a part's footprint is its own length and width, not its volume over this depth; parts stand at their
    /// own height (<see cref="SlotPlacement.HeightM"/>) and copies may stand in decks.
    /// </summary>
    public double SliceDepthM { get; init; }
    public double SliceAreaScale { get; init; } = 1.0;

    public SlotPlacement? Find(string slotId) => Slots.FirstOrDefault(s => string.Equals(s.SlotId, slotId, StringComparison.Ordinal));
}
