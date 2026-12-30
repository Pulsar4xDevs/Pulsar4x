using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Damage;

/// <summary>
/// What <see cref="ShipSceneBuilder"/> worked out for a layout's recent scenes, kept beside that layout and let go with it. A ship
/// is hit many times with the same structure, so the costly parts are worked out once. An entry is used only when every input
/// it was made from is the same, bit for bit.
/// </summary>
internal sealed class ShipSceneCache
{
    /// <summary>The most entries of each kind kept for one layout: ships of one design that have lost different parts.</summary>
    internal const int Capacity = 8;

    static readonly ConditionalWeakTable<ShipLayout, ShipSceneCache> ByLayout = new();

    internal static ShipSceneCache For(ShipLayout layout) => ByLayout.GetValue(layout, _ => new ShipSceneCache());

    readonly object _lock = new();

    // Replaced whole, never changed in place, so a lookup needs no lock. The newest is last.
    volatile HullEntry[] _hulls = Array.Empty<HullEntry>();

    static T[] With<T>(T[] entries, T entry)
    {
        int keep = Math.Min(entries.Length, Capacity - 1);
        var next = new T[keep + 1];
        Array.Copy(entries, entries.Length - keep, next, 0, keep);
        next[keep] = entry;
        return next;
    }

    sealed record HullEntry(HullBody3D Hull, HullBody3D Plan, SlotPlacement[] Slots, bool[] Live, (string SlotId, string? ZoneId, ZoneSolid3D Solid)[] Solids,
        double MarginM, (double MinX, double MaxX)[] DoorParts, HullBody3D Shaped);

    /// <summary>
    /// The hull shaped round the parts: <see cref="ShipSceneBuilder.Wrap"/>, <see cref="ShipSceneBuilder.Slopes"/> and
    /// <see cref="ShipSceneBuilder.Mould"/> in turn, or what they gave for the same inputs before.
    /// </summary>
    internal HullBody3D ShapedHull(HullBody3D hull, HullBody3D plan, ShipLayout layout, ISet<string> live, IReadOnlyList<ModuleVolume3D> volumes,
        ISet<string> insideSlots, double marginM, IReadOnlyList<(double MinX, double MaxX)> doorParts)
    {
        var hulls = _hulls;
        for (int i = hulls.Length - 1; i >= 0; i--)
            if (Matches(hulls[i], hull, plan, layout, live, volumes, marginM, doorParts))
                return hulls[i].Shaped;

        // A bay's lozenge solids are fitted inside the hull already (Lozenges): the rest of the parts inside wrap it.
        var shaped = ShipSceneBuilder.Wrap(hull, volumes.Where(v => insideSlots.Contains(v.SlotId) && v.Solid is { Section: null } && v.ZoneId != "strut").Select(v => v.Solid!), marginM);
        shaped = ShipSceneBuilder.Slopes(shaped, plan, layout.Ends.SideSlope, doorParts);
        // Lateral moulding (armour-standoff-1219): the section comes in round the parts across the ship, as the plan's sides do along it.
        shaped = ShipSceneBuilder.Mould(shaped, layout, live, volumes, insideSlots, marginM, layout.Ends, doorParts);

        var slots = layout.Slots.ToArray();
        var solids = new List<(string, string?, ZoneSolid3D)>(volumes.Count);
        foreach (var v in volumes)
            if (v.Solid != null)
                solids.Add((v.SlotId, v.ZoneId, v.Solid));
        var entry = new HullEntry(hull, plan, slots, slots.Select(s => live.Contains(s.SlotId)).ToArray(), solids.ToArray(), marginM, doorParts.ToArray(), shaped);
        lock (_lock)
            _hulls = With(_hulls, entry);
        return shaped;
    }

    static bool Matches(HullEntry e, HullBody3D hull, HullBody3D plan, ShipLayout layout, ISet<string> live, IReadOnlyList<ModuleVolume3D> volumes,
        double marginM, IReadOnlyList<(double MinX, double MaxX)> doorParts)
    {
        if (!Same(e.MarginM, marginM) || e.DoorParts.Length != doorParts.Count || e.Slots.Length != layout.Slots.Count)
            return false;
        for (int i = 0; i < e.Slots.Length; i++)
        {
            var slot = layout.Slots[i];
            if (!ReferenceEquals(e.Slots[i], slot) || e.Live[i] != live.Contains(slot.SlotId))
                return false;
        }
        if (!Same(e.Hull, hull) || !Same(e.Plan, plan))
            return false;
        for (int i = 0; i < doorParts.Count; i++)
            if (!Same(e.DoorParts[i].MinX, doorParts[i].MinX) || !Same(e.DoorParts[i].MaxX, doorParts[i].MaxX))
                return false;
        int k = 0;
        for (int i = 0; i < volumes.Count; i++)
        {
            var v = volumes[i];
            if (v.Solid == null)
                continue;
            if (k >= e.Solids.Length)
                return false;
            var s = e.Solids[k++];
            if (s.SlotId != v.SlotId || s.ZoneId != v.ZoneId || !Same(s.Solid, v.Solid))
                return false;
        }
        return k == e.Solids.Length;
    }

    static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    static bool Same(Vec2d a, Vec2d b) => Same(a.X, b.X) && Same(a.Y, b.Y);
    static bool Same(Vec3d a, Vec3d b) => Same(a.X, b.X) && Same(a.Y, b.Y) && Same(a.Z, b.Z);
    static bool Same(HullStation a, HullStation b) => Same(a.XM, b.XM) && Same(a.HalfWidthM, b.HalfWidthM) && Same(a.HalfHeightM, b.HalfHeightM);

    /// <summary>A plain hull before it is shaped: its size, section and stations.</summary>
    static bool Same(HullBody3D a, HullBody3D b)
    {
        if (a.Section != b.Section || !Same(a.SectionCorner, b.SectionCorner) || !Same(a.LengthM, b.LengthM) || !Same(a.BeamM, b.BeamM)
            || !Same(a.DiameterM, b.DiameterM) || a.Stations.Count != b.Stations.Count)
            return false;
        for (int i = 0; i < a.Stations.Count; i++)
            if (!Same(a.Stations[i], b.Stations[i]))
                return false;
        return true;
    }

    static bool Same(IReadOnlyList<Vec2d>? a, IReadOnlyList<Vec2d>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a == null || b == null || a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
            if (!Same(a[i], b[i]))
                return false;
        return true;
    }

    static bool Same(ZoneSolid3D a, ZoneSolid3D b) => ReferenceEquals(a, b) || (a.Form == b.Form && Same(a.CenterM, b.CenterM) && Same(a.AxisM, b.AxisM)
        && Same(a.LengthM, b.LengthM) && Same(a.WidthM, b.WidthM) && Same(a.HeightM, b.HeightM) && Same(a.VolumeM3, b.VolumeM3)
        && a.Elliptic == b.Elliptic && Same(a.HollowLengthM, b.HollowLengthM) && Same(a.HollowWidthM, b.HollowWidthM)
        && a.Domed == b.Domed && a.Dish == b.Dish && a.ZoneId == b.ZoneId && a.BendM.HasValue == b.BendM.HasValue
        && (!a.BendM.HasValue || Same(a.BendM.Value, b.BendM!.Value)) && Same(a.Profile, b.Profile) && Same(a.Section, b.Section));
}
