using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>Shared inputs for the layout tests: a small warship, its hull, and a structural comparison of layouts.</summary>
internal static class LayoutTestData
{
    public static LayoutHullInput Hull { get; } = new(DiameterM: 8.0, LengthHintM: null, ArmorThicknessM: 0.3);

    public static ResolvedLayoutStyle Balanced => LayoutStyle.Resolve(LayoutStylePresets.BalancedWarship);

    public static LayoutSlotInput Slot(string id, string design, double volume, CoreCategory category,
        LayoutMountKind kind = LayoutMountKind.Auto)
        => new() { SlotId = id, ComponentDesignId = design, VolumeM3 = volume, Category = category, MountKind = kind };

    /// <summary>
    /// Internal spine (sensor core, bridge, two crew, reactor, fuel, cargo), two engines, a port/starboard solar pair,
    /// a port/starboard turret pair with a 30-degree field of fire, a fore sensor dish and an antenna mounted on the dish.
    /// </summary>
    public static List<LayoutSlotInput> Warship() => new()
    {
        Slot("s1", "bridge", 40, CoreCategory.Bridge),
        Slot("s2", "sensor-core", 20, CoreCategory.Sensors),
        Slot("s3", "crew", 80, CoreCategory.Crew),
        Slot("s4", "crew", 80, CoreCategory.Crew),
        Slot("s5", "reactor", 120, CoreCategory.Reactor),
        Slot("s6", "fuel", 150, CoreCategory.Fuel),
        Slot("s7", "cargo", 100, CoreCategory.Cargo),
        Slot("s8", "engine", 60, CoreCategory.Engines),
        Slot("s9", "engine", 60, CoreCategory.Engines),
        Slot("s10", "solar", 10, CoreCategory.Solar) with { AspectHint = 4 },
        Slot("s11", "solar", 10, CoreCategory.Solar) with { AspectHint = 4 },
        Slot("s12", "turret", 15, CoreCategory.Weapons) with
        {
            AllowedFaces = LayoutFace.Both,
            ClearArc = new ClearArcRequirement(LayoutFace.None, 30, 4),
        },
        Slot("s13", "turret", 15, CoreCategory.Weapons) with
        {
            AllowedFaces = LayoutFace.Both,
            ClearArc = new ClearArcRequirement(LayoutFace.None, 30, 4),
        },
        Slot("s14", "dish", 3, CoreCategory.Sensors, LayoutMountKind.Surface) with
        {
            ClearArc = new ClearArcRequirement(LayoutFace.Fore, 45, 5),
        },
        Slot("s15", "antenna", 1, CoreCategory.Antenna) with { MountedOnSlotId = "s14" },
    };

    /// <summary>
    /// Job solar-mounts-layout-1219: the slots with every solar panel mounted on the sides, for the tests of side-mounted outer parts
    /// (solar panels stand on the hull's spine by default).
    /// </summary>
    public static List<LayoutSlotInput> SideMounted(IEnumerable<LayoutSlotInput> slots)
        => slots.Select(s => s.Category == CoreCategory.Solar ? s with { SideMount = true } : s).ToList();

    public static void AssertIdentical(ShipLayout expected, ShipLayout actual)
    {
        Assert.That(actual.LayoutVersion, Is.EqualTo(expected.LayoutVersion));
        Assert.That(actual.StyleId, Is.EqualTo(expected.StyleId));
        Assert.That(actual.SliceDepthM, Is.EqualTo(expected.SliceDepthM));
        Assert.That(actual.ArmorOutlineM, Is.EqualTo(expected.ArmorOutlineM), "armor outline");
        Assert.That(actual.SpacedArmorOutlineM, Is.EqualTo(expected.SpacedArmorOutlineM), "spaced armor skin");
        Assert.That(actual.Slots.Select(s => s.SlotId), Is.EqualTo(expected.Slots.Select(s => s.SlotId)));
        for (int i = 0; i < expected.Slots.Count; i++)
            Assert.That(actual.Slots[i], Is.EqualTo(expected.Slots[i]), $"slot {expected.Slots[i].SlotId}");
    }
}
