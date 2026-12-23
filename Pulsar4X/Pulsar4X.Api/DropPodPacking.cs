using System;

namespace Pulsar4X.Api;

/// <summary>
/// Cargo drop pods 1219: the numbers for packing ordinary cargo (minerals, materials, fuel, components...) into expendable drop pods
/// while it is loaded onto a ship, shared by the engine (which packs, drops and unpacks it) and the client (which shows the pods and
/// the overhead before the order is given).
/// <para>
/// Packed cargo travels in packs: a pack is <see cref="UnitsPerPack"/> units of the goods, about <see cref="PackKg"/> (one unit to a
/// pack when a unit is heavier), plus its share of the pod shell, rounded up to whole kg. A drop pod holds <see cref="KgPerPod"/> of
/// contents. The shell is expended when the pods land: the contents unpack into the colony's stores and what is
/// left of the shell becomes scrap there (<see cref="ScrapKgPerPack"/>).
/// </para>
/// <para>
/// Drop pod parts 1224: the shell is made of <see cref="PartsId"/>, 1 kg a unit, taken from the store the goods are packed at, so the
/// parts used are the shell's mass. How heavy it is depends on where the goods are going: <see cref="AerobrakeShare"/> for a world
/// with air, <see cref="RetroShare"/> for an airless one, <see cref="ShellShare"/> (as for thick air) when no destination is named.
/// </para>
/// <para>
/// Hold space (<see cref="PackVolumeM3"/>): the goods do not fill a pod solid, so a pack takes the contents' volume plus
/// <see cref="PackingVoidShare"/> for padding and gaps, plus the shell's own volume (its mass at <see cref="ShellKgPerM3"/>). The
/// contents count at least their mass at <see cref="MaxContentKgPerM3"/>, so goods listed with no volume still take room once packed.
/// </para>
/// </summary>
public static class DropPodPacking
{
    /// <summary>Contents one drop pod carries, kg: as a prefab's or colonists' drop pod.</summary>
    public const double KgPerPod = 750;

    /// <summary>The good pod shells are made of, 1 kg a unit.</summary>
    public const string PartsId = "drop-pod-parts";

    /// <summary>
    /// The pod shell (heat shield, parachute, frame) as a share of the contents' mass for a world with thick air (1 atm or more), and
    /// for goods packed with no destination named. Also the frame of a retro-landing pod, so an airless world never takes less.
    /// </summary>
    public const double ShellShare = 0.10;

    /// <summary>Added to <see cref="ShellShare"/> for each tenfold the air is thinner than 1 atm: a bigger shield and parachute.</summary>
    public const double ThinAirShare = 0.025;

    /// <summary>What a shell for a world with air weighs once Composite Materials is researched, x the plain one.</summary>
    public const double CompositeShell = 0.8;

    /// <summary>Exhaust velocity of a retro-landing pod's rockets, m/s, before techs: storable propellant, Isp about 296 s.</summary>
    public const double RetroExhaustVelocity_mps = 2900;

    /// <summary>Padding and gaps around the goods inside a pod, as a share of the contents' volume.</summary>
    public const double PackingVoidShare = 0.25;

    /// <summary>Density of the pod shell, kg/m³: the hold space one kg of shell takes is 1 / this.</summary>
    public const double ShellKgPerM3 = 1500;

    /// <summary>The densest the contents of a pack count as, kg/m³ (about osmium): sets the least hold space a pack takes.</summary>
    public const double MaxContentKgPerM3 = 20000;

    /// <summary>
    /// About how much one pack of light goods holds, kg. Units heavier than this go one to a pack. The shell is whole kg a pack, so
    /// this also sets how finely its share counts: steps of 2%. 15 packs fill a pod.
    /// </summary>
    public const long PackKg = 50;

    /// <summary>
    /// Shell share for a world with air of <paramref name="pressureAtm"/>, where pods aerobrake: <see cref="ShellShare"/> at 1 atm and
    /// up, <see cref="ThinAirShare"/> more for each tenfold thinner (0.006 atm: about 16%). <paramref name="composites"/>:
    /// Composite Materials is researched.
    /// </summary>
    public static double AerobrakeShare(double pressureAtm, bool composites = false)
        => (ShellShare + ThinAirShare * Math.Max(0, -Math.Log10(Math.Max(pressureAtm, 1e-3)))) * (composites ? CompositeShell : 1);

    /// <summary>
    /// Shell share for an airless world, where pods brake on rockets all the way down: the rocket equation over
    /// <paramref name="landingDv_mps"/> (orbit to ground) at <paramref name="exhaustVelocity_mps"/>, for the goods and a frame of
    /// <see cref="ShellShare"/>. About 26% for Ceres (400 m/s) and 108% for Luna (1850 m/s) before techs.
    /// </summary>
    public static double RetroShare(double landingDv_mps, double exhaustVelocity_mps = RetroExhaustVelocity_mps)
        => (1 + ShellShare) * Math.Exp(Math.Max(0, landingDv_mps) / exhaustVelocity_mps) - 1;

    /// <summary>Units of goods weighing <paramref name="massPerUnitKg"/> each in one pack: as many as fit in <see cref="PackKg"/>, at least one.</summary>
    public static long UnitsPerPack(double massPerUnitKg)
        => massPerUnitKg > 0 ? Math.Max(1, (long)Math.Floor(PackKg / massPerUnitKg + 1e-9)) : 1;

    /// <summary>The pod shell one pack carries, kg (and the parts it takes): <paramref name="shellShare"/> of its contents, rounded up, at least 1 kg.</summary>
    public static long ShellKgPerPack(double massPerUnitKg, double shellShare = ShellShare)
        => Math.Max(1, (long)Math.Ceiling(UnitsPerPack(massPerUnitKg) * massPerUnitKg * shellShare - 1e-9));

    /// <summary>
    /// Scrap one dropped pack leaves where it lands, kg: the dry part of its shell of <paramref name="shellKg"/>. In air
    /// (<paramref name="atmosphere"/>) the shell is all heat shield, parachute and frame, so all of it, up to the heaviest shell made for
    /// a world with air: more than that is the propellant of a pod packed for an airless world. On an airless world the propellant is
    /// burned on the way down and the frame is left (<see cref="ShellShare"/>).
    /// </summary>
    public static long ScrapKgPerPack(double massPerUnitKg, long shellKg, bool atmosphere)
        => Math.Min(shellKg, ShellKgPerPack(massPerUnitKg, atmosphere ? AerobrakeShare(0) : ShellShare));

    /// <summary>
    /// Hold space one pack of goods weighing <paramref name="massPerUnitKg"/> and filling <paramref name="volumePerUnitM3"/> each takes,
    /// m³: the contents (at least their mass at <see cref="MaxContentKgPerM3"/>) plus <see cref="PackingVoidShare"/>, plus the shell.
    /// </summary>
    public static double PackVolumeM3(double massPerUnitKg, double volumePerUnitM3, double shellShare = ShellShare)
    {
        long per = UnitsPerPack(massPerUnitKg);
        double contents = Math.Max(per * Math.Max(0, volumePerUnitM3), per * Math.Max(0, massPerUnitKg) / MaxContentKgPerM3);
        return contents * (1 + PackingVoidShare) + ShellKgPerPack(massPerUnitKg, shellShare) / ShellKgPerM3;
    }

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

    /// <summary>Pod shell mass, kg, that <paramref name="units"/> of goods weighing <paramref name="massPerUnitKg"/> each carry once packed: the parts it takes.</summary>
    public static long ShellKg(long units, double massPerUnitKg, double shellShare = ShellShare)
    {
        long per = UnitsPerPack(massPerUnitKg);
        return units <= 0 ? 0 : (units + per - 1) / per * ShellKgPerPack(massPerUnitKg, shellShare);
    }
}
