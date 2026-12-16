using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job designer-3d item 11: weapons aim amidships. Small ones go in mirrored pairs on the sides from the middle of the hull out;
/// large ones (at least <see cref="LayoutSettings.LargeWeaponShare"/> of all the slots' volume) go in the fore and aft rows; a
/// ship with exactly one large weapon carries it on the bow centreline as a spinal mount, its other weapons clustered toward it.
/// </summary>
[TestFixture]
public class WeaponPlacementTests
{
    static ShipLayout Solve(List<LayoutSlotInput> slots) => new AutoLayoutSolver().Solve(slots, Hull, Balanced);

    static LayoutValidationResult Validate(ShipLayout layout, List<LayoutSlotInput> slots) => new LayoutValidator().Validate(layout, slots, Balanced);

    static LayoutSlotInput Gun(string id, string design, double volume) => Slot(id, design, volume, CoreCategory.Weapons);

    static (double Aft, double Fore) Ends(ShipLayout layout) => (layout.ArmorOutlineM.Bounds.MinX, layout.ArmorOutlineM.Bounds.MaxX);

    [Test]
    public void SmallWeapons_GoInPairsOnTheSides_Amidships()
    {
        var slots = Warship();
        slots.AddRange(new[] { Gun("g1", "gun", 4), Gun("g2", "gun", 4), Gun("g3", "gun", 4), Gun("g4", "gun", 4) });
        var layout = Solve(slots);
        Assert.That(Validate(layout, slots).Errors, Is.Empty);
        var (aft, fore) = Ends(layout);
        double middle = (aft + fore) / 2, third = (fore - aft) / 3;
        foreach (var id in new[] { "s12", "g1", "g2", "g3", "g4" })
        {
            var r = layout.Find(id)!.RectM;
            Assert.That(Math.Abs(r.Centre.Y), Is.GreaterThan(Hull.DiameterM / 4), id + " on a side");
            Assert.That(Math.Abs(r.Centre.X - middle), Is.LessThan(third), id + " amidships, not at the bow");
        }
        Assert.That(layout.Find("g2")!.RectM, Is.EqualTo(layout.Find("g1")!.RectM.MirroredY), "in mirrored pairs");
    }

    [Test]
    public void LargeWeapons_GoInTheForeAndAftRows_PairsTogether()
    {
        var slots = Warship();
        slots.AddRange(new[] { Gun("b1", "big-gun", 120), Gun("b2", "big-gun", 120), Gun("b3", "big-gun", 120), Gun("b4", "big-gun", 120) });
        var layout = Solve(slots);
        var (aft, fore) = Ends(layout);
        double middle = (aft + fore) / 2;
        Assert.That(layout.Find("b1")!.RectM.Centre.X, Is.GreaterThan(middle), "the first pair fore");
        Assert.That(layout.Find("b2")!.RectM.Centre.X, Is.GreaterThan(middle));
        Assert.That(layout.Find("b3")!.RectM.Centre.X, Is.LessThan(middle), "the second pair aft");
        Assert.That(layout.Find("b4")!.RectM.Centre.X, Is.LessThan(middle));
        Assert.That(layout.Find("b1")!.RectM.Centre.Y, Is.EqualTo(-layout.Find("b2")!.RectM.Centre.Y).Within(1e-6), "a pair either side of the centreline");
        Assert.That(Validate(layout, slots).Errors, Is.Empty, string.Join("; ", Validate(layout, slots).Errors.Select(e => e.Code + " " + e.SlotId + " " + e.Message)));
        Assert.That(layout.Find("s12")!.RectM.Centre.Y, Is.GreaterThan(Hull.DiameterM / 4), "a small one stays on its side");
    }

    [Test]
    public void OneLargeWeapon_IsASpinalMount_OnTheBowCentreline_TheOthersClusteredToward_It()
    {
        var slots = Warship();
        slots.Add(Gun("spinal", "spinal-gun", 150));
        var layout = Solve(slots);
        var (aft, fore) = Ends(layout);
        var spinal = layout.Find("spinal")!.RectM;
        Assert.That(spinal.Centre.Y, Is.EqualTo(0).Within(1e-6), "on the centreline");
        Assert.That(spinal.Centre.X, Is.GreaterThan(layout.Slots.Where(s => s.SlotId != "spinal" && s.Side != SlotSide.Outside).Max(s => s.RectM.Centre.X)), "at the bow");
        Assert.That(layout.Find("s12")!.RectM.Centre.X, Is.GreaterThan((aft + fore) / 2), "the turrets clustered toward the bow");
        Assert.That(Validate(layout, slots).Errors.Where(e => e.SlotId == "spinal"), Is.Empty);
    }
}
