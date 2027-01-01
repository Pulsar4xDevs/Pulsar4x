using System;
using System.Collections.Generic;

namespace Pulsar4X.Ships.Layout;

/// <summary>Where a slot sits relative to the armor belt. <see cref="Auto"/> picks from the slot's <see cref="CoreCategory"/>.</summary>
public enum LayoutMountKind
{
    /// <summary>Engines and weapons straddle, solar, radiators and antennas are external, everything else is internal.</summary>
    Auto,
    /// <summary>Inside the armor belt, in the internal spine.</summary>
    Internal,
    /// <summary>Flush on the outside of the armor belt (a sensor dish, a hatch).</summary>
    Surface,
    /// <summary>Outside the hull on booms or arms (solar panels, radiators, antennas); must not touch the hull's inside.</summary>
    External,
    /// <summary>Crosses the armor belt line: part inside, part outside (engine nozzles, turrets).</summary>
    Straddle,
}

/// <summary>What a slot is for, as far as layout is concerned. Drives the spine order and the default rules.</summary>
public enum CoreCategory
{
    Other,
    Bridge,
    Sensors,
    Crew,
    Reactor,
    Cargo,
    Fuel,
    Engines,
    Weapons,
    Solar,
    Radiator,
    Antenna,
}

/// <summary>Hull faces in the plan view. Port is +Y, starboard -Y, fore +X, aft -X.</summary>
[Flags]
public enum LayoutFace
{
    None = 0,
    Port = 1,
    Starboard = 2,
    Fore = 4,
    Aft = 8,
    /// <summary>Port and starboard.</summary>
    Both = Port | Starboard,
    All = Port | Starboard | Fore | Aft,
}

/// <summary>Where a placed slot ended up relative to the armor outline.</summary>
public enum SlotSide
{
    Inside,
    Outside,
    Straddle,
}

/// <summary>
/// A cone the slot needs kept clear: an engine plume, a sensor or turret field of fire.
/// The cone starts at the slot's edge that faces <see cref="Direction"/>, widens by <see cref="HalfAngleDeg"/> each side,
/// and runs <see cref="RangeM"/> metres out.
/// </summary>
/// <param name="Direction">One face (Fore, Aft, Port or Starboard); None means "outward from the face the slot was placed on".</param>
/// <param name="HalfAngleDeg">Half the opening angle, clamped to 0..80 degrees: the last 10 degrees grazing along the hull need not be clear, so a hemisphere turret is not blocked by a neighbour on its side that stands a little taller.</param>
/// <param name="RangeM">How far out the cone must be clear. Zero or less means <see cref="LayoutSettings.DefaultArcRangeFactor"/>
/// times the slot's extent along the direction.</param>
public sealed record ClearArcRequirement(LayoutFace Direction, double HalfAngleDeg, double RangeM);

/// <summary>A fixed placement for a pinned slot.</summary>
public sealed record PinnedPlacement(RectM RectM, int RotationDeg = 0, double ZM = 0, double TiltDeg = 0);

/// <summary>
/// One slot to lay out. A plain input record so the layout engine does not depend on ShipDesign or ComponentDesign.
/// </summary>
public sealed record LayoutSlotInput
{
    /// <summary>Persistent slot id, e.g. "s1". Kept across re-layouts; ties are broken by its ordinal order.</summary>
    public required string SlotId { get; init; }
    public required string ComponentDesignId { get; init; }
    /// <summary>Component volume in cubic metres. Without its own size (<see cref="LengthM"/>, <see cref="WidthM"/>, <see cref="HeightM"/>)
    /// the part is the default box of this volume: <see cref="AspectHint"/> long, as tall as wide.</summary>
    public double VolumeM3 { get; init; }
    /// <summary>The part's own length (along its X), from its shape and volume (job component-shapes). With <see cref="WidthM"/> and
    /// <see cref="HeightM"/> it is the footprint and height the layout gives it: never squashed or stretched.</summary>
    public double? LengthM { get; init; }
    /// <summary>The part's own width (across, its Y).</summary>
    public double? WidthM { get; init; }
    /// <summary>The part's own height (out of the plan, Z).</summary>
    public double? HeightM { get; init; }
    public CoreCategory Category { get; init; }
    public LayoutMountKind MountKind { get; init; } = LayoutMountKind.Auto;
    /// <summary>Preferred length:width (X:Y) of the footprint. Zero or less is treated as 1 (square).</summary>
    public double AspectHint { get; init; } = 1.0;
    /// <summary>Preferred length along X in metres. When set it wins over <see cref="AspectHint"/>; the width follows from the area.</summary>
    public double? PreferredLengthM { get; init; }
    /// <summary>Faces this slot may be placed on. None means the default for its category (see <see cref="LayoutRules.AllowedFaces"/>).</summary>
    public LayoutFace AllowedFaces { get; init; } = LayoutFace.None;
    /// <summary>Cone to keep clear. Engines that are not internal get a default aft plume when this is null.</summary>
    public ClearArcRequirement? ClearArc { get; init; }
    /// <summary>Higher is protected more. Used after the style's ProtectFirst list.</summary>
    public int ProtectPriority { get; init; }
    /// <summary>The slot this one is mounted on (a dish on a mast, a turret on a barbette), or null.</summary>
    public string? MountedOnSlotId { get; init; }
    /// <summary>
    /// An internal slot laid across the ship: on the centreline, as wide as the internal spine (its length follows from its area),
    /// never turned. A shuttlebay with a door on each side.
    /// </summary>
    public bool SpansBeam { get; init; }
    /// <summary>
    /// The part's door zones (a shuttlebay's, a cargo hold's), in its own frame; null or empty when it has none. A door that lies
    /// against the armour opens through it (<see cref="BayDoorSpans"/>), and no outer part may stand over it.
    /// </summary>
    public IReadOnlyList<BayDoorInput>? BayDoors { get; init; }
    /// <summary>A pinned slot keeps its placement across re-layouts; everything else flows around it.</summary>
    public bool Pinned { get; init; }
    /// <summary>The placement to keep when <see cref="Pinned"/>. When null the previous layout's placement is kept.</summary>
    public PinnedPlacement? PinnedPlacement { get; init; }
    /// <summary>
    /// Held where the previous layout put it (<see cref="SlotPlacement.Held"/>): kept like a pinned slot, but reported as held,
    /// not pinned. Ignored when <see cref="Pinned"/>.
    /// </summary>
    public bool Held { get; init; }
    /// <summary>
    /// Job solar-mounts-layout-1219: the player mounted this solar panel on a side of the plan. Without it a solar panel stands
    /// upright on the hull's spine, dorsal or ventral (<see cref="SlotPlacement.Spine"/>, <see cref="LayoutRules.CanMountOnSpine"/>).
    /// Ignored for anything that may not mount on the spine.
    /// </summary>
    public bool SideMount { get; init; }
    /// <summary>
    /// Job dorsal-ventral-sensors-1219: a sensor or survey scanner (a sensor receiver, a geological or gravitational surveyor). One
    /// outside the armour may stand on the hull's spine, dorsal or ventral, when the player mounts it there (<see cref="Spine"/>,
    /// <see cref="LayoutRules.CanMountOnSpine"/>); by default it keeps its usual mount.
    /// </summary>
    public bool Scanner { get; init; }
    /// <summary>
    /// Job dorsal-ventral-sensors-1219: the side of the hull the player mounted this <see cref="Scanner"/> on, on top of it
    /// (<see cref="SpineMount.Dorsal"/>) or under it (<see cref="SpineMount.Ventral"/>); <see cref="SpineMount.None"/>, the
    /// default, keeps its usual mount. Ignored for a solar panel (on the spine unless <see cref="SideMount"/>, the layout picks
    /// its side) and anything that may not mount on the spine.
    /// </summary>
    public SpineMount Spine { get; init; }
    /// <summary>
    /// Item 47 R3: a part whose template may sit on top of the hull (its Faces include Dorsal: a Command Room). Outside the armour
    /// it may stand on the hull's spine when the player mounts it dorsal (<see cref="Spine"/>), lying as it is, not pitched as a
    /// scanner is (<see cref="SpineMounts.SizeOf"/>); never ventral. By default it keeps its usual mount.
    /// </summary>
    public bool DorsalMount { get; init; }
    /// <summary>
    /// The slot's row in the design's component list (designer overhaul phase 4, Q2). Ship designer 1224: every part, inside or
    /// outside the armour, stands by its centre along the ship no further aft than the parts of an earlier row and no further
    /// fore than those of a later one (level is fine), wherever a spot allows. Equal (zero) on every slot when the list order is
    /// not known: the style's own order is used then.
    /// </summary>
    public int ListOrder { get; init; }
    /// <summary>
    /// Ship designer 1224: this outer part is placed by the style's rules alone, without regard to <see cref="ListOrder"/> (where the
    /// list's order leaves the guns no clear field of fire, <c>ShipDesignLayout.Solve</c>).
    /// </summary>
    public bool AnyOrder { get; init; }
    /// <summary>
    /// Ship designer 1224: the copies of this part inside the armour stand side by side, half of them each side of the centreline
    /// (an odd one on it), instead of in decks on it (<see cref="SlotPlacement.SideBySide"/>).
    /// </summary>
    public bool SideBySide { get; init; }
}

/// <summary>The hull the layout is wrapped to.</summary>
/// <param name="DiameterM">Hull diameter D in metres. Sets the slice depth (PI * D / 4), caps the internal width and the height of a
/// stack of decks. The layout grows it to hold its tallest part, unless <paramref name="FixedDiameter"/>.</param>
/// <param name="LengthHintM">Optional overall length; when set it, not the style's aspect, sets the internal width.</param>
/// <param name="ArmorThicknessM">Thickness of the armor belt in metres.</param>
/// <param name="FixedDiameter">The design fixes the diameter: a part too big for it is not squashed but reported
/// (<see cref="ShipLayout.Unfitted"/>, <see cref="LayoutIssueCode.PartDoesNotFit"/>).</param>
public sealed record LayoutHullInput(double DiameterM, double? LengthHintM = null, double ArmorThicknessM = 0, bool FixedDiameter = false);

/// <summary>Tunables for the solver and validator.</summary>
public sealed record LayoutSettings
{
    public static LayoutSettings Default { get; } = new();

    /// <summary>
    /// Recorded in the layout (<see cref="ShipLayout.SliceAreaScale"/>). Since job component-shapes footprints are the parts' own
    /// length and width, so it no longer scales them.
    /// </summary>
    public double SliceAreaScale { get; init; } = 1.0;
    /// <summary>Gap between neighbouring slots in one internal row.</summary>
    public double InternalSpacingM { get; init; }
    /// <summary>Gap kept between neighbouring straddlers and externals on a face.</summary>
    public double MountSpacingM { get; init; } = 0.25;
    /// <summary>How far external slots stand off the hull (or the spaced-armor skin).</summary>
    public double ExternalStandoffM { get; init; }
    /// <summary>The part of a straddler's depth that sits inside the armor outline (0..1).</summary>
    public double StraddleInsideFraction { get; init; } = 0.5;
    /// <summary>Default engine plume half angle.</summary>
    public double DefaultPlumeHalfAngleDeg { get; init; } = 15;
    /// <summary>
    /// A weapon whose volume is at least this share of all the slots' volume is large (job designer-3d item 11): it goes in the fore
    /// or aft row instead of on a side, and a ship with exactly one carries it on the centreline at the bow as a spinal mount, its
    /// other weapons clustered toward the bow round it. Smaller weapons go in mirrored pairs on the sides, from amidships out.
    /// 0.08 by default: a stock laser is about 1% of its gunship.
    /// </summary>
    public double LargeWeaponShare { get; init; } = 0.08;
    /// <summary>A clear arc with no range runs this many times the slot's extent along the arc direction.</summary>
    public double DefaultArcRangeFactor { get; init; } = 3;
    /// <summary>Overlaps smaller than this (square metres) count as touching.</summary>
    public double AreaToleranceM2 { get; init; } = 1e-6;
    /// <summary>Distances smaller than this count as equal.</summary>
    public double DistanceToleranceM { get; init; } = 1e-6;
    /// <summary>Rows outward from the hull an external may be pushed to before giving up.</summary>
    public int MaxScanRows { get; init; } = 6;
    /// <summary>Candidate positions tried per row when looking for a free spot on a face.</summary>
    public int MaxScanCandidates { get; init; } = 64;
}
