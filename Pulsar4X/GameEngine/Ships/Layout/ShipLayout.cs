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
    /// Ship designer 1224: a copy of a part inside the armour that the player stood side by side with its other copies, port and
    /// starboard of the centreline, instead of in decks on it (the designer's Arrangement switch). A re-layout keeps the choice.
    /// </summary>
    public bool SideBySide { get; init; }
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
    /// Job solar-mounts-layout-1219: a solar panel standing upright on the hull's spine, above it (<see cref="SpineMount.Dorsal"/>,
    /// +Z) or below it (<see cref="SpineMount.Ventral"/>, -Z), instead of on a side of the plan; <see cref="SpineMount.None"/> for
    /// every other part and a side-mounted panel. The default mount of a solar panel (<see cref="LayoutRules.CanMountOnSpine"/>).
    /// Its <see cref="RectM"/> is the thin strip it shows from above, along the ship on the centreline (its own length by its own
    /// thickness); <see cref="HeightM"/> is its span and <see cref="ZM"/> puts its root just clear of the hull's top or bottom there
    /// (<see cref="SpineMounts"/>). It is always <see cref="SlotSide.Outside"/>. A side panel stays on its side across a re-layout:
    /// a solar panel with <see cref="SpineMount.None"/> in the previous layout is the player's choice (<see cref="LayoutSlotInput.SideMount"/>).
    /// </summary>
    public SpineMount Spine { get; init; }

    /// <summary>Standing on the hull's spine (<see cref="Spine"/> dorsal or ventral).</summary>
    public bool OnSpine => Spine != SpineMount.None;

    /// <summary>
    /// Job mount-roll-thirds-1220: a solar panel of a ring (<see cref="SpineMounts"/>) standing out of the hull at an angle between
    /// straight up and straight down: the direction it points out along, degrees about the ship's X axis from port (+Y, 0) toward
    /// dorsal (+Z, 90), starboard 180, ventral 270. Null for a part straight up or down (dorsal or ventral, by <see cref="Spine"/>)
    /// and every part off the spine. Such a panel's <see cref="RectM"/> is the box it covers seen from above, <see cref="ZM"/> and
    /// <see cref="HeightM"/> the middle and the height of the box it covers seen from the side (so overlaps keep their meaning),
    /// <see cref="Spine"/> dorsal above the plan (or level with it) and ventral below it, and <see cref="SpanM"/> its span.
    /// </summary>
    public double? RadialDeg { get; init; }

    /// <summary>Job mount-roll-thirds-1220: the span of a panel at an angle (<see cref="RadialDeg"/>): how far it reaches out from its root, metres. 0 for the rest.</summary>
    public double SpanM { get; init; }

    /// <summary>
    /// Job mount-roll-thirds-1220: a solar panel the player mounted on a side, standing in the side ring of its design (three or
    /// more mounted on a side stand in a ring, <see cref="SpineMounts.RingFrom"/>; the ring starts at port). On the spine
    /// (<see cref="OnSpine"/>) but side-mounted: Auto-Layout keeps it on a side.
    /// </summary>
    public bool SideRing { get; init; }

    /// <summary>Job mount-roll-thirds-1220: the direction a spine part points out along (<see cref="RadialDeg"/>): 90 straight up, 270 straight down.</summary>
    public double AroundDeg => RadialDeg ?? (Spine == SpineMount.Ventral ? 270 : 90);

    /// <summary>Job mount-roll-thirds-1220: on the spine and not side-mounted: a solar panel mounted dorsal/ventral (the default), or a scanner mounted dorsal or ventral.</summary>
    public bool SpineMounted => OnSpine && !SideRing;

    /// <summary>Job mount-roll-thirds-1220: how far a spine part reaches out from its root: its <see cref="SpanM"/> at an angle, its height straight up or down.</summary>
    public double Span => RadialDeg != null ? SpanM : HeightM;

    /// <summary>
    /// On a ship built from hull sections (<see cref="Pulsar4X.Ships.Hulls.HullAssembly"/>): where the part stands and which way it faces, exactly;
    /// <see cref="RectM"/>, <see cref="ZM"/> and <see cref="HeightM"/> are then the box round it. Null for every other layout.
    /// </summary>
    public Pulsar4X.Api.ShipHullPose? Pose { get; init; }

    /// <summary>With a <see cref="Pose"/>: the size the part is built to when it is not its own, as inside a hull section. Null: its own.</summary>
    public Pulsar4X.Ships.Hulls.HullFit? Fit { get; init; }

    /// <summary>True when the two placements' Z ranges overlap (either height unknown counts as overlapping).</summary>
    public bool SharesHeightWith(SlotPlacement other, double toleranceM = 1e-6)
        => !(HeightM > 0 && other.HeightM > 0) || Math.Abs(ZM - other.ZM) < (HeightM + other.HeightM) / 2 - toleranceM;
}

/// <summary>Job solar-mounts-layout-1219: where a solar panel stands on the hull's spine (<see cref="SlotPlacement.Spine"/>).</summary>
public enum SpineMount
{
    /// <summary>Not on the spine: an ordinary part of the plan (a side-mounted panel too).</summary>
    None,
    /// <summary>Upright above the hull (+Z).</summary>
    Dorsal,
    /// <summary>Upright below the hull (-Z).</summary>
    Ventral,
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
