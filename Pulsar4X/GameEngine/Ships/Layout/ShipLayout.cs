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
}

/// <summary>
/// A ship's plan-view layout.
/// <para>Coordinates: top-down plan view in metres; +X = fore (nose), -X = aft, +Y = port, -Y = starboard.
/// Ships are treated as roughly 4-way symmetric (there is no "up" in space).</para>
/// <para>The plan is one slice of the ship, <see cref="SliceDepthM"/> deep. For a hull of diameter D the slice is PI * D / 4 deep,
/// so a D-wide, L-long plan rectangle times the depth is the volume of the D-diameter, L-long cylinder.
/// Each slot's footprint area is its volume divided by the slice depth, times <see cref="SliceAreaScale"/>.</para>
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
    public double SliceDepthM { get; init; }
    public double SliceAreaScale { get; init; } = 1.0;

    public SlotPlacement? Find(string slotId) => Slots.FirstOrDefault(s => string.Equals(s.SlotId, slotId, StringComparison.Ordinal));
}
