using System;

namespace Pulsar4X.Api;

/// <summary>
/// Cargo drop pods 1219: the numbers for packing ordinary cargo (minerals, materials, fuel, components...) into expendable drop pods
/// while it is loaded onto a ship, shared by the engine (which packs, drops and unpacks it) and the client (which shows the pods and
/// the overhead before the order is given).
/// <para>
/// Packed cargo travels in packs: a pack is <see cref="UnitsPerPack"/> units of the goods, about <see cref="PackKg"/> (one unit to a
/// pack when a unit is heavier), plus its share of the pod shell, <see cref="ShellShare"/> of the contents' mass rounded up to whole
/// kg. Its hold volume is the contents' plus the same share. A drop pod holds <see cref="KgPerPod"/> of contents. The shell is
/// expended when the pods land: the contents unpack into the colony's stores and the shell is left on the ground.
/// </para>
/// </summary>
public static class DropPodPacking
{
    /// <summary>Contents one drop pod carries, kg: as a prefab's or colonists' drop pod.</summary>
    public const double KgPerPod = 750;

    /// <summary>The pod shell (heat shield, parachute or retro-rockets, frame) as a share of the contents' mass and volume.</summary>
    public const double ShellShare = 0.10;

    /// <summary>About how much one pack of light goods holds, kg. Units heavier than this go one to a pack.</summary>
    public const long PackKg = 10;

    /// <summary>Units of goods weighing <paramref name="massPerUnitKg"/> each in one pack: as many as fit in <see cref="PackKg"/>, at least one.</summary>
    public static long UnitsPerPack(double massPerUnitKg)
        => massPerUnitKg > 0 ? Math.Max(1, (long)Math.Floor(PackKg / massPerUnitKg + 1e-9)) : 1;

    /// <summary>The pod shell one pack carries, kg: <see cref="ShellShare"/> of its contents, rounded up, at least 1 kg.</summary>
    public static long ShellKgPerPack(double massPerUnitKg)
        => Math.Max(1, (long)Math.Ceiling(UnitsPerPack(massPerUnitKg) * massPerUnitKg * ShellShare - 1e-9));

    /// <summary>Drop pods <paramref name="units"/> of goods weighing <paramref name="massPerUnitKg"/> each fill: their mass over <see cref="KgPerPod"/>, rounded up.</summary>
    public static long Pods(long units, double massPerUnitKg)
        => units <= 0 || !(massPerUnitKg > 0) ? 0 : Math.Max(1, (long)Math.Ceiling(units * massPerUnitKg / KgPerPod - 1e-9));

    /// <summary>
    /// The units actually packed when <paramref name="units"/> are asked for: whole packs only, rounded up, but no more than the
    /// <paramref name="available"/> whole packs hold. Returns the packs and the units in them.
    /// </summary>
    public static (long Packs, long Units) Packed(long units, long available, double massPerUnitKg)
    {
        long per = UnitsPerPack(massPerUnitKg);
        long packs = Math.Min((units + per - 1) / per, available / per);
        packs = Math.Max(0, packs);
        return (packs, packs * per);
    }

    /// <summary>Pod shell mass, kg, that <paramref name="units"/> of goods weighing <paramref name="massPerUnitKg"/> each carry once packed.</summary>
    public static long ShellKg(long units, double massPerUnitKg)
    {
        long per = UnitsPerPack(massPerUnitKg);
        return units <= 0 ? 0 : (units + per - 1) / per * ShellKgPerPack(massPerUnitKg);
    }
}
