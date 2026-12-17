using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// The validator on hand-built layouts: a 20 x 8 m box hull from X -10..10, Y -4..4, with slots put exactly where a rule breaks.
/// Every hard error code and both soft warning codes are produced at least once.
/// </summary>
[TestFixture]
public class LayoutValidatorTests
{
    private static readonly Polygon2 Box = Polygon2.FromRect(RectM.FromMinMax(-10, -4, 10, 4));

    private static readonly ResolvedLayoutStyle Plain = ResolvedLayoutStyle.Defaults with { Symmetric = false };

    private static SlotPlacement Place(string id, string design, double cx, double cy, double length, double width,
        int rotation = 0, string? mountedOn = null)
        => new()
        {
            SlotId = id, ComponentDesignId = design, RectM = new RectM(cx, cy, length, width),
            RotationDeg = rotation, MountedOnSlotId = mountedOn,
        };

    private static ShipLayout Layout(params SlotPlacement[] slots)
        => new() { LayoutVersion = 1, StyleId = "test", Slots = slots, ArmorOutlineM = Box, SliceDepthM = 1 };

    private static LayoutValidationResult Validate(ShipLayout layout, IReadOnlyList<LayoutSlotInput> inputs, ResolvedLayoutStyle? style = null)
        => new LayoutValidator().Validate(layout, inputs, style ?? Plain);

    private static string Describe(LayoutValidationResult result)
        => string.Join("; ", result.Errors.Concat(result.Warnings).Select(i => $"{i.Code} {i.SlotId}: {i.Message}"));

    private static void AssertError(LayoutValidationResult result, LayoutIssueCode code, string slotId)
    {
        Assert.That(result.Errors.Any(i => i.Code == code && i.SlotId == slotId), Is.True, $"expected {code} on {slotId}; got {Describe(result)}");
        Assert.That(result.IsValid, Is.False);
    }

    // A clean baseline: bridge inside, engine across the aft belt with a clear plume, solar outside on port.
    private static readonly LayoutSlotInput[] BaseInputs =
    {
        Slot("bridge", "bridge", 1, CoreCategory.Bridge),
        Slot("engine", "engine", 1, CoreCategory.Engines),
        Slot("solar", "solar", 1, CoreCategory.Solar),
    };

    private static SlotPlacement[] BasePlacements() => new[]
    {
        Place("bridge", "bridge", 0, 0, 2, 2),
        Place("engine", "engine", -10, 0, 2, 2),
        Place("solar", "solar", 0, 5, 2, 1),
    };

    [Test]
    public void Baseline_IsClean()
    {
        var result = Validate(Layout(BasePlacements()), BaseInputs);
        Assert.That(result.Errors, Is.Empty, Describe(result));
        Assert.That(result.Warnings, Is.Empty, Describe(result));
        Assert.That(result.IsValid, Is.True);
    }

    [Test]
    public void BuriedEngine()
    {
        var slots = BasePlacements();
        slots[1] = Place("engine", "engine", -6, 0, 2, 2);
        AssertError(Validate(Layout(slots), BaseInputs), LayoutIssueCode.BuriedEngine, "engine");
    }

    [Test]
    public void BuriedSolar_EvenPartly()
    {
        var slots = BasePlacements();
        slots[2] = Place("solar", "solar", 0, 4, 2, 1); // half inside the port belt
        AssertError(Validate(Layout(slots), BaseInputs), LayoutIssueCode.BuriedSolar, "solar");
    }

    [Test]
    public void BuriedSensor()
    {
        var inputs = BaseInputs.Append(Slot("dish", "dish", 1, CoreCategory.Sensors, LayoutMountKind.Surface)).ToArray();
        var slots = BasePlacements().Append(Place("dish", "dish", 8, 0, 1, 1)).ToArray();
        AssertError(Validate(Layout(slots), inputs), LayoutIssueCode.BuriedSensor, "dish");

        // An internal sensor core inside the hull is fine.
        var core = BaseInputs.Append(Slot("dish", "core", 1, CoreCategory.Sensors)).ToArray();
        Assert.That(Validate(Layout(slots), core).IsValid, Is.True);
    }

    [Test]
    public void BuriedMount()
    {
        var inputs = BaseInputs.Append(Slot("rad", "radiator", 1, CoreCategory.Radiator)).ToArray();
        var slots = BasePlacements().Append(Place("rad", "radiator", 5, 0, 1, 1)).ToArray();
        AssertError(Validate(Layout(slots), inputs), LayoutIssueCode.BuriedMount, "rad");
    }

    [Test]
    public void ForbiddenFace()
    {
        var slots = BasePlacements();
        slots[2] = Place("solar", "solar", 11, 0, 1, 2); // fore of the nose; solar may only go port or starboard
        AssertError(Validate(Layout(slots), BaseInputs), LayoutIssueCode.ForbiddenFace, "solar");
    }

    [Test]
    public void BlockedClearArc_BySlotAndByHull()
    {
        var inputs = BaseInputs.Append(Slot("rad", "radiator", 1, CoreCategory.Radiator) with { AllowedFaces = LayoutFace.All }).ToArray();
        var slots = BasePlacements().Append(Place("rad", "radiator", -14, 0, 1, 1)).ToArray();
        AssertError(Validate(Layout(slots), inputs), LayoutIssueCode.BlockedClearArc, "engine");

        // A turret whose field of fire points back into the hull.
        var turretInputs = BaseInputs.Append(Slot("gun", "turret", 1, CoreCategory.Weapons) with
        {
            AllowedFaces = LayoutFace.Both,
            ClearArc = new ClearArcRequirement(LayoutFace.Starboard, 30, 3),
        }).ToArray();
        var turretSlots = BasePlacements().Append(Place("gun", "turret", 4, 4, 1, 1)).ToArray();
        var result = Validate(Layout(turretSlots), turretInputs);
        AssertError(result, LayoutIssueCode.BlockedClearArc, "gun");
        Assert.That(result.Errors.Single(e => e.SlotId == "gun").Message, Does.Contain("hull"));
    }

    [Test]
    public void MissingMountTarget()
    {
        var inputs = BaseInputs.Append(Slot("ant", "antenna", 1, CoreCategory.Antenna) with { MountedOnSlotId = "ghost" }).ToArray();
        var slots = BasePlacements().Append(Place("ant", "antenna", 0, -5, 1, 1, mountedOn: "ghost")).ToArray();
        AssertError(Validate(Layout(slots), inputs), LayoutIssueCode.MissingMountTarget, "ant");
    }

    [Test]
    public void InvalidMountTarget_SelfOrNotTouching()
    {
        var inputs = BaseInputs.Append(Slot("ant", "antenna", 1, CoreCategory.Antenna)).ToArray();
        var self = BasePlacements().Append(Place("ant", "antenna", 0, -5, 1, 1, mountedOn: "ant")).ToArray();
        AssertError(Validate(Layout(self), inputs), LayoutIssueCode.InvalidMountTarget, "ant");

        var far = BasePlacements().Append(Place("ant", "antenna", 0, -5, 1, 1, mountedOn: "solar")).ToArray();
        AssertError(Validate(Layout(far), inputs), LayoutIssueCode.InvalidMountTarget, "ant");

        // Touching its target is fine, and a mount may overlap its own target.
        var touching = BasePlacements().Append(Place("ant", "antenna", 0, 6, 1, 1, mountedOn: "solar")).ToArray();
        var ok = Validate(Layout(touching), inputs);
        Assert.That(ok.IsValid, Is.True, Describe(ok));
        var overlapping = BasePlacements().Append(Place("ant", "antenna", 0, 5.4, 1, 1, mountedOn: "solar")).ToArray();
        ok = Validate(Layout(overlapping), inputs);
        Assert.That(ok.IsValid, Is.True, Describe(ok));
    }

    [Test]
    public void InvalidRotation()
    {
        var slots = BasePlacements();
        slots[0] = Place("bridge", "bridge", 0, 0, 2, 2, rotation: 45);
        AssertError(Validate(Layout(slots), BaseInputs), LayoutIssueCode.InvalidRotation, "bridge");

        foreach (var good in new[] { 0, 90, 180, 270 })
            Assert.That(LayoutRules.IsValidRotation(good), Is.True);
        foreach (var bad in new[] { -90, 45, 360 })
            Assert.That(LayoutRules.IsValidRotation(bad), Is.False);
    }

    [Test]
    public void OverlappingSlots_ButTouchingIsFine()
    {
        var inputs = BaseInputs.Append(Slot("crew", "crew", 1, CoreCategory.Crew)).ToArray();
        var overlap = BasePlacements().Append(Place("crew", "crew", 1.5, 0, 2, 2)).ToArray();
        AssertError(Validate(Layout(overlap), inputs), LayoutIssueCode.OverlappingSlots, "bridge");

        var touching = BasePlacements().Append(Place("crew", "crew", 2, 0, 2, 2)).ToArray();
        Assert.That(Validate(Layout(touching), inputs).IsValid, Is.True);
    }

    [Test]
    public void InternalOutsideHull()
    {
        var slots = BasePlacements();
        slots[0] = Place("bridge", "bridge", 9.5, 0, 2, 2);
        AssertError(Validate(Layout(slots), BaseInputs), LayoutIssueCode.InternalOutsideHull, "bridge");
    }

    [Test]
    public void MissingPlacement_UnknownSlot_DuplicateSlot()
    {
        var missing = BasePlacements().Where(s => s.SlotId != "bridge").ToArray();
        AssertError(Validate(Layout(missing), BaseInputs), LayoutIssueCode.MissingPlacement, "bridge");

        var unknown = BasePlacements().Append(Place("stray", "x", 5, 0, 1, 1)).ToArray();
        AssertError(Validate(Layout(unknown), BaseInputs), LayoutIssueCode.UnknownSlot, "stray");

        var duplicate = BasePlacements().Append(Place("bridge", "bridge", 5, 0, 1, 1)).ToArray();
        AssertError(Validate(Layout(duplicate), BaseInputs), LayoutIssueCode.DuplicateSlot, "bridge");
    }

    [Test]
    public void ProtectPriorityViolation_IsASoftWarning()
    {
        var style = Plain with { ProtectFirst = new[] { "Reactor", "Bridge" } };
        var inputs = BaseInputs.Append(Slot("reactor", "reactor", 1, CoreCategory.Reactor)).ToArray();
        var shallow = BasePlacements().Append(Place("reactor", "reactor", 6, 2.5, 2, 2)).ToArray();
        var result = Validate(Layout(shallow), inputs, style);
        Assert.That(result.IsValid, Is.True, Describe(result));
        Assert.That(result.Warnings.Single().Code, Is.EqualTo(LayoutIssueCode.ProtectPriorityViolation), Describe(result));
        Assert.That(result.Warnings.Single().SlotId, Is.EqualTo("reactor"));
        Assert.That(result.Warnings.Single().Severity, Is.EqualTo(LayoutIssueSeverity.Warning));

        // A slot's own ProtectPriority counts after the list.
        var byPriority = new[]
        {
            Slot("bridge", "bridge", 1, CoreCategory.Bridge) with { ProtectPriority = 1 },
            BaseInputs[1], BaseInputs[2],
            Slot("reactor", "reactor", 1, CoreCategory.Reactor) with { ProtectPriority = 5 },
        };
        result = Validate(Layout(shallow), byPriority, Plain);
        Assert.That(result.Has(LayoutIssueCode.ProtectPriorityViolation, "reactor"), Is.True, Describe(result));

        var deep = BasePlacements().Append(Place("reactor", "reactor", 3, 0, 2, 2)).ToArray();
        Assert.That(Validate(Layout(deep), inputs, style).Warnings, Is.Empty);
    }

    [Test]
    public void SymmetryViolation_IsASoftWarning()
    {
        var symmetric = Plain with { Symmetric = true };
        var inputs = BaseInputs.Append(Slot("solar2", "solar", 1, CoreCategory.Solar)).ToArray();
        var unmirrored = BasePlacements().Append(Place("solar2", "solar", 2, -5, 2, 1)).ToArray();
        var result = Validate(Layout(unmirrored), inputs, symmetric);
        Assert.That(result.IsValid, Is.True, Describe(result));
        Assert.That(result.Warnings.Select(w => w.Code), Is.All.EqualTo(LayoutIssueCode.SymmetryViolation), Describe(result));
        Assert.That(result.Warnings.Select(w => w.SlotId), Is.EquivalentTo(new[] { "solar", "solar2" }));

        var mirrored = BasePlacements().Append(Place("solar2", "solar", 0, -5, 2, 1)).ToArray();
        result = Validate(Layout(mirrored), inputs, symmetric);
        Assert.That(result.Errors, Is.Empty, Describe(result));
        Assert.That(result.Warnings, Is.Empty, Describe(result));
    }

    [Test]
    public void SymmetryViolation_LetsTheOddOneOutSitOffTheCentrelineAlone()
    {
        var symmetric = Plain with { Symmetric = true };
        // One solar panel off the centreline: it has no twin to mirror, so the layout is not asymmetric by choice.
        Assert.That(Validate(Layout(BasePlacements()), BaseInputs, symmetric).Warnings, Is.Empty);

        // Three: a mirrored pair and the odd one off the centreline is fine; with the odd one on the centreline, a slot moved off
        // it alone leaves its pair broken, and that warns.
        var inputs = BaseInputs.Append(Slot("solar2", "solar", 1, CoreCategory.Solar)).Append(Slot("solar3", "solar", 1, CoreCategory.Solar)).ToArray();
        var oddOff = BasePlacements().Append(Place("solar2", "solar", 0, -5, 2, 1)).Append(Place("solar3", "solar", 4, -6, 2, 1)).ToArray();
        Assert.That(Validate(Layout(oddOff), inputs, symmetric).Warnings, Is.Empty);
        var brokenPair = BasePlacements().Append(Place("solar2", "solar", 2, -5, 2, 1)).Append(Place("solar3", "solar", 0, 0, 2, 1)).ToArray();
        var result = Validate(Layout(brokenPair), inputs, symmetric);
        Assert.That(result.Warnings.Where(w => w.Code == LayoutIssueCode.SymmetryViolation).Select(w => w.SlotId), Is.EquivalentTo(new[] { "solar", "solar2" }));
    }

    [Test]
    public void Severity_SplitsHardAndSoftCodes()
    {
        var soft = new[] { LayoutIssueCode.ProtectPriorityViolation, LayoutIssueCode.SymmetryViolation, LayoutIssueCode.PartDoesNotFit };
        foreach (var code in Enum.GetValues<LayoutIssueCode>())
            Assert.That(LayoutValidator.IsHard(code), Is.EqualTo(!soft.Contains(code)), code.ToString());
    }
}
