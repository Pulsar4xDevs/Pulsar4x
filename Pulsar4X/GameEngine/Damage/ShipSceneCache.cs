using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;
using MaterialProfile = Pulsar4X.Damage.Abstractions.MaterialProfile;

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
        // Item 47 R4: smooth nose waists on the shared hull itself so drawn and damage hulls agree.
        shaped = ShipSceneBuilder.SmoothNose(shaped);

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

    volatile HashEntry[] _hashes = Array.Empty<HashEntry>();

    sealed record HashEntry(string DesignId, int DesignVersion, SceneSlice Slice, SceneBlock[] Blocks, HashSet<string> Keys, MaterialProfile[] Materials, SceneModule[] Modules,
        HullBody3D Hull, IReadOnlyList<ArmorPlate3D> Plates, ModuleVolume3D[] Volumes, string Hash);

    /// <summary>
    /// The scene hash of <see cref="ShipSceneBuilder"/>: the one worked out before from the same inputs, else <paramref name="compute"/>'s.
    /// Every value that hash reads is compared.
    /// </summary>
    internal string Hash(string designId, int designVersion, SceneSlice slice, List<MaterialProfile> materials, HashSet<SceneBlock> stored,
        List<SceneModule> modules, HullBody3D hull, Scene3D geometry, HashSet<ModuleVolume3D> storedVolumes, Func<string> compute)
    {
        var hashes = _hashes;
        for (int i = hashes.Length - 1; i >= 0; i--)
            if (Matches(hashes[i], designId, designVersion, slice, materials, stored, modules, hull, geometry, storedVolumes))
                return hashes[i].Hash;

        string hash = compute();
        var blocks = slice.Blocks.Where(b => !stored.Contains(b)).ToArray();
        var keys = new HashSet<string>(blocks.Select(b => b.MaterialKey), StringComparer.Ordinal);
        var entry = new HashEntry(designId, designVersion, slice, blocks, keys, materials.Where(m => keys.Contains(m.Key)).ToArray(), modules.ToArray(), hull,
            geometry.Plates, geometry.Modules.Where(v => !storedVolumes.Contains(v) && v.Solid != null).ToArray(), hash);
        lock (_lock)
            _hashes = With(_hashes, entry);
        return hash;
    }

    static bool Matches(HashEntry e, string designId, int designVersion, SceneSlice slice, List<MaterialProfile> materials, HashSet<SceneBlock> stored,
        List<SceneModule> modules, HullBody3D hull, Scene3D geometry, HashSet<ModuleVolume3D> storedVolumes)
    {
        if (e.DesignId != designId || e.DesignVersion != designVersion || !Same(e.Slice.WidthM, slice.WidthM) || !Same(e.Slice.HeightM, slice.HeightM)
            || !Same(e.Slice.DepthM, slice.DepthM) || e.Modules.Length != modules.Count || e.Plates.Count != geometry.Plates.Count)
            return false;
        if (!Same(e.Hull, hull) || !SameMould(e.Hull.Mould, hull.Mould) || !SameOpenings(e.Hull.Openings, hull.Openings))
            return false;
        if (!Same(e.Slice.ArmorOutlineM, slice.ArmorOutlineM))
            return false;

        int k = 0;
        var blocks = slice.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (stored.Contains(b))
                continue;
            if (k >= e.Blocks.Length || !Same(e.Blocks[k++], b))
                return false;
        }
        if (k != e.Blocks.Length)
            return false;

        // The blocks are the same, so the structural materials are those of the same keys.
        k = 0;
        foreach (var m in materials)
        {
            if (!e.Keys.Contains(m.Key))
                continue;
            if (k >= e.Materials.Length || !Same(e.Materials[k++], m))
                return false;
        }
        if (k != e.Materials.Length)
            return false;

        for (int i = 0; i < modules.Count; i++)
            if (!Same(e.Modules[i], modules[i]))
                return false;
        for (int i = 0; i < e.Plates.Count; i++)
            if (!Same(e.Plates[i], geometry.Plates[i]))
                return false;

        k = 0;
        var volumes = geometry.Modules;
        for (int i = 0; i < volumes.Count; i++)
        {
            var v = volumes[i];
            if (v.Solid == null || storedVolumes.Contains(v))
                continue;
            if (k >= e.Volumes.Length)
                return false;
            var was = e.Volumes[k++];
            if (was.SlotId != v.SlotId || was.ZoneId != v.ZoneId || !Same(was.Solid!, v.Solid))
                return false;
        }
        return k == e.Volumes.Length;
    }

    static bool SameMould(IReadOnlyList<IReadOnlyList<double>>? a, IReadOnlyList<IReadOnlyList<double>>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if ((a?.Count ?? 0) != (b?.Count ?? 0))
            return false;
        for (int i = 0; i < (a?.Count ?? 0); i++)
        {
            var x = a![i];
            var y = b![i];
            if (x.Count != y.Count)
                return false;
            for (int j = 0; j < x.Count; j++)
                if (!Same(x[j], y[j]))
                    return false;
        }
        return true;
    }

    static bool SameOpenings(IReadOnlyList<HullOpening>? a, IReadOnlyList<HullOpening>? b)
    {
        if ((a?.Count ?? 0) != (b?.Count ?? 0))
            return false;
        for (int i = 0; i < (a?.Count ?? 0); i++)
        {
            var x = a![i];
            var y = b![i];
            if (x.SlotId != y.SlotId || x.ZoneId != y.ZoneId || x.Side != y.Side || !Same(x.MinXM, y.MinXM) || !Same(x.MaxXM, y.MaxXM)
                || !Same(x.Lower, y.Lower) || !Same(x.Upper, y.Upper))
                return false;
        }
        return true;
    }

    static bool Same(SceneBlock a, SceneBlock b) => ReferenceEquals(a, b) || (a.Shape == b.Shape && a.Bond == b.Bond && a.Contents == b.Contents
        && Same(a.BoundsM.X, b.BoundsM.X) && Same(a.BoundsM.Y, b.BoundsM.Y) && Same(a.BoundsM.Width, b.BoundsM.Width) && Same(a.BoundsM.Height, b.BoundsM.Height)
        && Same(a.MassKg, b.MassKg) && Same(a.ThicknessM, b.ThicknessM) && Same(a.RadiusM, b.RadiusM) && a.SlotId == b.SlotId && a.MaterialKey == b.MaterialKey);

    static bool Same(SceneModule a, SceneModule b)
    {
        if (a.Role != b.Role || a.Crew != b.Crew || a.Mount != b.Mount || !Same(a.MassKg, b.MassKg) || !Same(a.VolumeM3, b.VolumeM3)
            || a.SlotId != b.SlotId || a.DesignId != b.DesignId || a.Name != b.Name || a.AlsoRoles.Count != b.AlsoRoles.Count)
            return false;
        for (int i = 0; i < a.AlsoRoles.Count; i++)
            if (a.AlsoRoles[i] != b.AlsoRoles[i])
                return false;
        return true;
    }

    static bool Same(ArmorPlate3D a, ArmorPlate3D b) => a.SlotId == b.SlotId && a.Zone == b.Zone && a.Layer == b.Layer && Same(a.StandoffM, b.StandoffM)
        && Same(a.ThicknessM, b.ThicknessM) && a.MaterialKey == b.MaterialKey;

    static bool Same(double? a, double? b) => a.HasValue == b.HasValue && (!a.HasValue || Same(a.Value, b!.Value));

    static bool Same(MaterialProfile a, MaterialProfile b) => ReferenceEquals(a, b) || (a.Key == b.Key && Same(a.DensityKgM3, b.DensityKgM3)
        && Same(a.HeatCapacityJKgK, b.HeatCapacityJKgK) && Same(a.ThermalConductivityWmK, b.ThermalConductivityWmK) && Same(a.MeltingPointK, b.MeltingPointK)
        && Same(a.YieldStrengthPa, b.YieldStrengthPa) && Same(a.TensileStrengthPa, b.TensileStrengthPa) && Same(a.HardnessBrinell, b.HardnessBrinell)
        && Same(a.Reflectivity, b.Reflectivity) && Same(a.Elasticity, b.Elasticity) && Same(a.ReflectivityOnsetNm, b.ReflectivityOnsetNm)
        && Same(a.ReflectivityFullNm, b.ReflectivityFullNm) && Same(a.YoungsModulusPa, b.YoungsModulusPa) && Same(a.FractureStrain, b.FractureStrain)
        && Same(a.CompressiveStrengthPa, b.CompressiveStrengthPa) && Same(a.BoilingPointK, b.BoilingPointK) && Same(a.LatentHeatFusionJKg, b.LatentHeatFusionJKg)
        && Same(a.LatentHeatVaporisationJKg, b.LatentHeatVaporisationJKg) && Same(a.SoundSpeedMs, b.SoundSpeedMs) && Same(a.HugoniotC0Ms, b.HugoniotC0Ms)
        && Same(a.HugoniotS, b.HugoniotS) && Same(a.Emissivity, b.Emissivity) && Same(a.MolarMassKgMol, b.MolarMassKgMol)
        && Same(a.LiquidDensityKgM3, b.LiquidDensityKgM3) && Same(a.LiquidHeatCapacityJKgK, b.LiquidHeatCapacityJKgK)
        && Same(a.LiquidConductivityWmK, b.LiquidConductivityWmK) && Same(a.LiquidSoundSpeedMs, b.LiquidSoundSpeedMs)
        && Same(a.VapourHeatCapacityJKgK, b.VapourHeatCapacityJKgK) && Same(a.HeatOfCombustionJKg, b.HeatOfCombustionJKg)
        && Same(a.IgnitionTemperatureK, b.IgnitionTemperatureK) && Same(a.StoichO2PerKg, b.StoichO2PerKg) && a.IsOxidiser == b.IsOxidiser
        && Same(a.OxidiserFraction, b.OxidiserFraction) && a.CombustionProductKey == b.CombustionProductKey
        && Same(a.SelfOxidisedFraction, b.SelfOxidisedFraction));

    /// <summary>The most zones' structures kept for one set of mod data; when full it starts again.</summary>
    internal const int StructureCapacity = 4096;

    static readonly ConditionalWeakTable<ModDataStore, Dictionary<ZoneKey, StructureEntry>> Structures = new();

    sealed record StructureEntry((string Id, MaterialProfile? Profile)[] Resources, (MaterialProfile Material, double MassShare, double VolumeShare)[] Parts);

    readonly struct ZoneKey : IEquatable<ZoneKey>
    {
        readonly (string Id, long Mass)[] _masses;
        readonly int _hash;

        public ZoneKey(SortedDictionary<string, long> masses)
        {
            _masses = new (string, long)[masses.Count];
            var hash = new HashCode();
            int i = 0;
            foreach (var (id, mass) in masses)
            {
                _masses[i++] = (id, mass);
                hash.Add(id, StringComparer.Ordinal);
                hash.Add(mass);
            }
            _hash = hash.ToHashCode();
        }

        public (string Id, long Mass)[] Masses => _masses;

        public bool Equals(ZoneKey other) => _hash == other._hash && _masses.AsSpan().SequenceEqual(other._masses);
        public override bool Equals(object? obj) => obj is ZoneKey other && Equals(other);
        public override int GetHashCode() => _hash;
    }

    /// <summary>
    /// <see cref="ShipSceneBuilder.StructureParts"/> of a zone with resources that have a physics profile, kept by the zone's masses
    /// and used again while each resource's profile is the same. Null when the zone has no such resource.
    /// </summary>
    internal static (MaterialProfile Material, double MassShare, double VolumeShare)[]? Structure(MaterialTable table, ModDataStore data, ZoneMass zoneMass,
        Pulsar4X.Components.ComponentDesign component)
    {
        var key = new ZoneKey(zoneMass.Masses);
        var kept = Structures.GetValue(data, _ => new Dictionary<ZoneKey, StructureEntry>());
        StructureEntry? entry;
        lock (kept)
            kept.TryGetValue(key, out entry);
        if (entry != null)
        {
            bool same = true;
            foreach (var (id, profile) in entry.Resources)
            {
                var now = ProfileOf(table, data, id);
                if (profile == null ? now != null : now == null || !Same(profile, now))
                {
                    same = false;
                    break;
                }
            }
            if (same)
                return entry.Parts;
        }

        var resources = key.Masses.Where(m => m.Mass > 0).Select(m => (m.Id, Profile: ProfileOf(table, data, m.Id))).ToArray();
        if (!resources.Any(r => r.Profile != null))
            return null;
        var parts = ShipSceneBuilder.StructureParts(table, data, zoneMass, component).ToArray();
        lock (kept)
        {
            if (kept.Count >= StructureCapacity)
                kept.Clear();
            kept[key] = new StructureEntry(resources, parts);
        }
        return parts;
    }

    // Each resource's profile as the engines take it, once for each table (a table is used on one thread).
    static readonly ConditionalWeakTable<MaterialTable, Dictionary<string, MaterialProfile?>> TableProfiles = new();

    static MaterialProfile? ProfileOf(MaterialTable table, ModDataStore data, string id)
    {
        var profiles = TableProfiles.GetValue(table, _ => new Dictionary<string, MaterialProfile?>(StringComparer.Ordinal));
        if (!profiles.TryGetValue(id, out var profile))
            profiles[id] = profile = MaterialTable.PartMatIdOf(data, id) != null ? DamageMaterials.FromShape(table.ProfileOf(id)) : null;
        return profile;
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
