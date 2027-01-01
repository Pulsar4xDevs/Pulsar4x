using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Ships.Layout;

public enum LayoutIssueSeverity
{
    /// <summary>The layout breaks a rule and must not be used.</summary>
    Error,
    /// <summary>The layout works but goes against the style.</summary>
    Warning,
}

public enum LayoutIssueCode
{
    // Hard errors.
    /// <summary>An engine (not internal) lies wholly inside the armor.</summary>
    BuriedEngine,
    /// <summary>A solar panel touches the inside of the armor.</summary>
    BuriedSolar,
    /// <summary>A surface, straddling or external sensor lies wholly inside the armor.</summary>
    BuriedSensor,
    /// <summary>Any other exposed slot is buried (wholly inside, or for externals any part inside).</summary>
    BuriedMount,
    /// <summary>An exposed slot sits on a face it is not allowed on.</summary>
    ForbiddenFace,
    /// <summary>A slot's clear arc is crossed by another slot or by the hull.</summary>
    BlockedClearArc,
    /// <summary>MountedOnSlotId names a slot the layout does not have.</summary>
    MissingMountTarget,
    /// <summary>MountedOnSlotId names the slot itself, or a slot it does not touch.</summary>
    InvalidMountTarget,
    /// <summary>RotationDeg is not 0, 90, 180 or 270.</summary>
    InvalidRotation,
    /// <summary>Two slots overlap (a mount may overlap its own target).</summary>
    OverlappingSlots,
    /// <summary>An internal slot pokes out of the armor.</summary>
    InternalOutsideHull,
    /// <summary>An input slot has no placement.</summary>
    MissingPlacement,
    /// <summary>A placement has no input slot.</summary>
    UnknownSlot,
    /// <summary>Two placements share a slot id.</summary>
    DuplicateSlot,
    /// <summary>An outer part (a gun, sensor, solar panel or anything else through or outside the armour) stands over a bay door.</summary>
    BlocksBayDoor,
    /// <summary>A solar panel on the hull's spine (dorsal or ventral) does not have its root (its middle) over the armour outline in the plan: it is off the hull's end or side.</summary>
    OffTheHull,

    // Soft warnings.
    /// <summary>A more protected internal slot sits shallower than a less protected one.</summary>
    ProtectPriorityViolation,
    /// <summary>The style is symmetric but an exposed slot off the centreline has no mirror twin.</summary>
    SymmetryViolation,
    /// <summary>A part does not fit the hull at its own shape (<see cref="ShipLayout.Unfitted"/>): it is placed unsquashed anyway.</summary>
    PartDoesNotFit,
}

public sealed record LayoutIssue(LayoutIssueCode Code, LayoutIssueSeverity Severity, string SlotId, string Message);

public sealed record LayoutValidationResult(IReadOnlyList<LayoutIssue> Errors, IReadOnlyList<LayoutIssue> Warnings)
{
    public bool IsValid => Errors.Count == 0;

    public bool Has(LayoutIssueCode code) => Errors.Any(i => i.Code == code) || Warnings.Any(i => i.Code == code);

    public bool Has(LayoutIssueCode code, string slotId)
        => Errors.Concat(Warnings).Any(i => i.Code == code && string.Equals(i.SlotId, slotId, StringComparison.Ordinal));
}

/// <summary>
/// Checks a <see cref="ShipLayout"/> against its input slots and style. Hard errors make a layout unusable; soft warnings
/// say it goes against the style. The armor outline may be concave (the solver makes a contour, see <see cref="HullContour"/>).
/// Plan view: +X fore, +Y port (see <see cref="ShipLayout"/>).
/// </summary>
public sealed class LayoutValidator
{
    public LayoutValidator(LayoutSettings? settings = null)
    {
        Settings = settings ?? LayoutSettings.Default;
    }

    public LayoutSettings Settings { get; }

    public static bool IsHard(LayoutIssueCode code)
        => code != LayoutIssueCode.ProtectPriorityViolation && code != LayoutIssueCode.SymmetryViolation && code != LayoutIssueCode.PartDoesNotFit;

    public LayoutValidationResult Validate(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle style)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(style);

        var issues = new List<LayoutIssue>();
        void Report(LayoutIssueCode code, string slotId, string message)
            => issues.Add(new LayoutIssue(code, IsHard(code) ? LayoutIssueSeverity.Error : LayoutIssueSeverity.Warning, slotId, message));

        var settings = style.ApplyTo(Settings);
        double areaTol = Settings.AreaToleranceM2;
        double distTol = Settings.DistanceToleranceM;
        var outline = layout.ArmorOutlineM;

        var inputById = new Dictionary<string, LayoutSlotInput>(StringComparer.Ordinal);
        foreach (var input in inputs.OrderBy(i => i.SlotId, StringComparer.Ordinal))
            inputById.TryAdd(input.SlotId, input);

        var slots = layout.Slots.OrderBy(s => s.SlotId, StringComparer.Ordinal).ToList();
        var byId = new Dictionary<string, SlotPlacement>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            if (!byId.TryAdd(slot.SlotId, slot))
                Report(LayoutIssueCode.DuplicateSlot, slot.SlotId, $"Slot '{slot.SlotId}' is placed more than once.");
        }
        foreach (var id in inputById.Keys.Where(id => !byId.ContainsKey(id)))
            Report(LayoutIssueCode.MissingPlacement, id, $"Slot '{id}' has no placement.");

        var faceById = new Dictionary<string, LayoutFace>(StringComparer.Ordinal);
        foreach (var slot in byId.Values)
        {
            var rect = slot.RectM;
            if (!LayoutRules.IsValidRotation(slot.RotationDeg))
                Report(LayoutIssueCode.InvalidRotation, slot.SlotId, $"Rotation {slot.RotationDeg} is not 0, 90, 180 or 270.");

            if (slot.MountedOnSlotId != null)
            {
                if (string.Equals(slot.MountedOnSlotId, slot.SlotId, StringComparison.Ordinal))
                    Report(LayoutIssueCode.InvalidMountTarget, slot.SlotId, "Slot is mounted on itself.");
                else if (!byId.TryGetValue(slot.MountedOnSlotId, out var target))
                    Report(LayoutIssueCode.MissingMountTarget, slot.SlotId, $"Mount target '{slot.MountedOnSlotId}' is not in the layout.");
                else if (rect.DistanceTo(target.RectM) > distTol)
                    Report(LayoutIssueCode.InvalidMountTarget, slot.SlotId, $"Slot does not touch its mount target '{target.SlotId}'.");
            }

            if (!inputById.TryGetValue(slot.SlotId, out var slotInput))
            {
                Report(LayoutIssueCode.UnknownSlot, slot.SlotId, $"Slot '{slot.SlotId}' has no input.");
                continue;
            }

            var kind = LayoutRules.ClassifyKind(slotInput);
            // Job solar-mounts-layout-1219: a spine panel stands above or below the hull; it has no face of the plan. It must stand
            // over the hull and clear of it. (Overlaps at its height, arcs and doors are checked below.)
            // Job dorsal-ventral-sensors-1219: so may a sensor or scanner, sitting on the hull's top or under its bottom; its clear
            // arc is checked against the parts standing at its height.
            if (slot.OnSpine)
            {
                string where = slot.RadialDeg is double deg ? FormattableString.Invariant($"Ring ({deg:0}°)") : slot.Spine == SpineMount.Dorsal ? "Dorsal" : "Ventral";
                string what = slotInput.Category == CoreCategory.Solar ? "solar panel" : slotInput.Scanner ? "scanner" : "part";
                // Item 47 R3: a part whose template lists the Dorsal face (the Command Room) may sit on top of the hull, not under it.
                if (!LayoutRules.CanMountOnSpine(slotInput))
                    Report(LayoutIssueCode.ForbiddenFace, slot.SlotId, "Only a solar panel, a sensor or scanner outside the armour, or a part made to sit dorsally may mount dorsally or ventrally.");
                else if (slot.Spine == SpineMount.Ventral && !LayoutRules.CanMountVentral(slotInput))
                    Report(LayoutIssueCode.ForbiddenFace, slot.SlotId, "This part may mount dorsally, not ventrally.");
                else if (SpineMounts.IntoHull(layout, slot, style.ArmorClearanceM) && !(slotInput.DorsalMount && !slotInput.Scanner && slot.Spine == SpineMount.Dorsal))
                    Report(slotInput.Category switch
                    {
                        CoreCategory.Solar => LayoutIssueCode.BuriedSolar,
                        CoreCategory.Sensors => LayoutIssueCode.BuriedSensor,
                        _ => LayoutIssueCode.BuriedMount,
                    }, slot.SlotId, $"{where} {what} reaches into the hull.");
                if (!SpineMounts.OverHull(outline, slot))
                    Report(LayoutIssueCode.OffTheHull, slot.SlotId, $"{where} {what}'s root is off the hull's end or side.");
                // Job mount-roll-thirds-1220: a spine scanner looks straight up (dorsal) or down (ventral), not over the bow.
                if (LayoutRules.CanMountOnSpine(slotInput) && slotInput.Scanner && !SpineMounts.IsFin(slotInput.Category))
                {
                    var blockers = SpineMounts.ArcBlockers(slot, slotInput, slots, areaTol).Select(o => o.SlotId).ToList();
                    if (blockers.Count > 0)
                        Report(LayoutIssueCode.BlockedClearArc, slot.SlotId, $"{where} clear arc is blocked by {string.Join(", ", blockers)}.");
                }
                continue;
            }
            double inside = outline.IntersectionArea(rect);
            if (kind == LayoutMountKind.Internal)
            {
                if (rect.Area - inside > areaTol)
                    Report(LayoutIssueCode.InternalOutsideHull, slot.SlotId, "Internal slot reaches outside the armor.");
                continue;
            }

            bool buried = kind == LayoutMountKind.External || slotInput.Category == CoreCategory.Solar
                ? inside > areaTol
                : LayoutRules.SideOf(rect, outline, areaTol) == SlotSide.Inside;
            if (buried)
            {
                var code = slotInput.Category switch
                {
                    CoreCategory.Engines => LayoutIssueCode.BuriedEngine,
                    CoreCategory.Solar => LayoutIssueCode.BuriedSolar,
                    CoreCategory.Sensors => LayoutIssueCode.BuriedSensor,
                    _ => LayoutIssueCode.BuriedMount,
                };
                Report(code, slot.SlotId, $"{kind} {slotInput.Category} slot is buried in the hull.");
            }

            var allowed = LayoutRules.AllowedFaces(slotInput, style);
            var face = LayoutRules.PlacedFace(slotInput, rect, outline, style);
            faceById[slot.SlotId] = face;
            if ((allowed & face) == 0)
                Report(LayoutIssueCode.ForbiddenFace, slot.SlotId, $"Slot is on the {face} face; allowed: {allowed}.");

            // Its cone (a plume, a field of fire) must be clear of the other parts and the hull; cones may cross one another, and a
            // docking zone, freely (ship designer 1224).
            var arc = LayoutRules.EffectiveArc(slotInput, kind, rect, face, settings);
            if (arc != null)
            {
                var region = LayoutRules.ArcPolygon(rect, arc.Value, slot.TiltDeg);
                var blockers = new List<string>();
                foreach (var other in slots)
                {
                    if (ReferenceEquals(other, slot)
                        || string.Equals(other.SlotId, slot.SlotId, StringComparison.Ordinal)
                        || string.Equals(other.MountedOnSlotId, slot.SlotId, StringComparison.Ordinal)
                        || string.Equals(slot.MountedOnSlotId, other.SlotId, StringComparison.Ordinal))
                        continue;
                    // A spine panel rooted over the armour stands above or below any side part's arc; one of a ring at an angle
                    // (job mount-roll-thirds-1220) only where it does not reach the part's height.
                    if (other.OnSpine && SpineMounts.OverHull(outline, other) && (other.RadialDeg == null || !other.SharesHeightWith(slot, distTol)))
                        continue;
                    if (region.IntersectionArea(other.RectM) > areaTol)
                        blockers.Add(other.SlotId);
                }
                if (outline.IntersectionArea(region) > areaTol)
                    blockers.Add("hull");
                if (blockers.Count > 0)
                    Report(LayoutIssueCode.BlockedClearArc, slot.SlotId, $"{arc.Value.Direction} clear arc is blocked by {string.Join(", ", blockers)}.");
            }
        }

        bool IsInternal(SlotPlacement s) => inputById.TryGetValue(s.SlotId, out var input) && LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal;
        for (int i = 0; i < slots.Count; i++)
        {
            for (int j = i + 1; j < slots.Count; j++)
            {
                var a = slots[i];
                var b = slots[j];
                if (string.Equals(a.MountedOnSlotId, b.SlotId, StringComparison.Ordinal)
                    || string.Equals(b.MountedOnSlotId, a.SlotId, StringComparison.Ordinal))
                    continue;
                // Parts in decks share a footprint at different heights.
                if (a.RectM.OverlapArea(b.RectM) > areaTol && a.SharesHeightWith(b, distTol))
                {
                    // An outer part pushed onto an internal one is the one out of place: the error is its, so Fix moves it.
                    if (IsInternal(a) && !IsInternal(b))
                        (a, b) = (b, a);
                    Report(LayoutIssueCode.OverlappingSlots, a.SlotId, $"Slot '{a.SlotId}' overlaps slot '{b.SlotId}'.");
                }
            }
        }

        // Job bay-doors-1218: nothing through or outside the armour stands over a bay door that opens through it.
        var doors = BayDoorSpans.Of(layout, inputs, style.ArmorClearanceM);
        if (doors.Count > 0)
        {
            foreach (var slot in byId.Values)
            {
                if (!inputById.TryGetValue(slot.SlotId, out var slotInput) || LayoutRules.ClassifyKind(slotInput) == LayoutMountKind.Internal)
                    continue;
                // A spine panel rooted over the armour stands above or below the hull's side doors; one of a ring at an angle
                // (job mount-roll-thirds-1220) unless it reaches down to the plan.
                if (slot.OnSpine && SpineMounts.OverHull(outline, slot) && (slot.RadialDeg == null || Math.Abs(slot.ZM) >= slot.HeightM / 2))
                    continue;
                foreach (var door in BayDoorSpans.Blocked(slot.RectM, doors, areaTol).Where(d => d.SlotId != slot.SlotId).Take(1))
                    Report(LayoutIssueCode.BlocksBayDoor, slot.SlotId, $"Slot stands over the bay door of '{door.SlotId}'.");
            }
        }

        foreach (var part in layout.Unfitted)
            Report(LayoutIssueCode.PartDoesNotFit, part.SlotId, part.Message);

        CheckProtection(byId, inputById, style, outline, distTol, Report);
        if (style.Symmetric)
            CheckSymmetry(byId, inputById, distTol, Report);

        return new LayoutValidationResult(
            issues.Where(i => i.Severity == LayoutIssueSeverity.Error).ToList(),
            issues.Where(i => i.Severity == LayoutIssueSeverity.Warning).ToList());
    }

    /// <summary>Among protected internal slots, a more protected one must be at least as deep as a less protected one.</summary>
    private static void CheckProtection(Dictionary<string, SlotPlacement> byId, Dictionary<string, LayoutSlotInput> inputById,
        ResolvedLayoutStyle style, Polygon2 outline, double distTol, Action<LayoutIssueCode, string, string> report)
    {
        var protectedSlots = byId.Values
            .Where(s => inputById.TryGetValue(s.SlotId, out var input)
                        && LayoutRules.ClassifyKind(input) == LayoutMountKind.Internal
                        && LayoutRules.IsProtected(input, style))
            .Select(s => (Slot: s, Input: inputById[s.SlotId], Depth: LayoutRules.Depth(s.RectM, outline)))
            .ToList();
        foreach (var a in protectedSlots)
        {
            foreach (var b in protectedSlots)
            {
                if (LayoutRules.CompareProtection(a.Input, b.Input, style) < 0 && a.Depth < b.Depth - distTol)
                {
                    report(LayoutIssueCode.ProtectPriorityViolation, a.Slot.SlotId,
                        $"Slot '{a.Slot.SlotId}' is {a.Depth:0.###} m deep but less protected '{b.Slot.SlotId}' is {b.Depth:0.###} m deep.");
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Every exposed slot off the centreline needs a twin of the same design mirrored across it, except the odd one out: a
    /// design with an odd number of exposed slots, none of them on the centreline, may have one slot off it alone (a lone sensor
    /// pushed aside by the guns, or a single slot the player dragged off the centreline).
    /// </summary>
    private static void CheckSymmetry(Dictionary<string, SlotPlacement> byId, Dictionary<string, LayoutSlotInput> inputById,
        double distTol, Action<LayoutIssueCode, string, string> report)
    {
        // Job mount-roll-thirds-1220: a ring's panels at an angle are even round the ship's axis, not mirrored across the centreline.
        var exposed = byId.Values
            .Where(s => inputById.TryGetValue(s.SlotId, out var input) && LayoutRules.ClassifyKind(input) != LayoutMountKind.Internal && s.RadialDeg == null)
            .ToList();
        foreach (var design in exposed.GroupBy(s => s.ComponentDesignId, StringComparer.Ordinal))
        {
            var members = design.ToList();
            bool anyCentred = members.Any(s => Math.Abs(s.RectM.Centre.Y) <= distTol);
            var alone = members.Where(slot =>
            {
                var r = slot.RectM;
                if (Math.Abs(r.Centre.Y) <= distTol)
                    return false;
                return !members.Any(o => !ReferenceEquals(o, slot)
                    && Math.Abs(o.RectM.Centre.X - r.Centre.X) <= distTol
                    && Math.Abs(o.RectM.Centre.Y + r.Centre.Y) <= distTol
                    && Math.Abs(o.RectM.Length - r.Length) <= distTol
                    && Math.Abs(o.RectM.Width - r.Width) <= distTol);
            }).ToList();
            if (alone.Count == 1 && members.Count % 2 == 1 && !anyCentred)
                continue;
            foreach (var slot in alone)
                report(LayoutIssueCode.SymmetryViolation, slot.SlotId, $"Slot '{slot.SlotId}' has no mirror twin across the centreline.");
        }
    }
}
