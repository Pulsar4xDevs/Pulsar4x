using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// The Ship Designer on the MCRN (Expanse Flashpoint) warships: symmetric auto-layout, a pair dragged or nudged together, the odd
/// one out moving alone without a symmetry warning, a dropped weapon snapping onto the armour, and weapons sized like warship systems.
/// </summary>
[TestFixture]
[NonParallelizable]
public class DesignerSymmetryWeaponsTests
{
    const string Mcrn = "Pulsar4x.Scenario.ExpanseFlashpoint.MCRN";

    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void CreateMcrnGame()
    {
        var created = GameSetup.NewFromScenario("Data", Mcrn, 12345);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(_game.Factions[_game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    ModDataStore Data => _game.StartingGameData;

    /// <summary>A working copy of a design, as the designer edits it.</summary>
    ShipDesign Design(string id) => _info.ShipDesigns[id].Clone(_info);

    string SlotNamed(ShipDesign design, string name) => ShipDesignLayout.SlotNames(design).Single(kv => kv.Value == name).Key;

    static bool Mirrors(SlotPlacement a, SlotPlacement b)
        => Math.Abs(a.RectM.Centre.X - b.RectM.Centre.X) <= 1e-6 && Math.Abs(a.RectM.Centre.Y + b.RectM.Centre.Y) <= 1e-6;

    static bool SymmetryWarning(ShipDesign design, ModDataStore data, string slotId)
        => design.ValidateLayout(data).Has(LayoutIssueCode.SymmetryViolation, slotId);

    [Test]
    public void McrnWarships_LayOutSymmetrically_PairsMirroredAndTheOddOneCentred()
    {
        var problems = new List<string>();
        foreach (var design in _info.ShipDesigns.Values.Where(d => d.UniqueID.StartsWith("flashpoint-ship-", StringComparison.Ordinal)))
        {
            var layout = design.Layout!;
            var names = ShipDesignLayout.SlotNames(design);
            foreach (var group in layout.Slots.GroupBy(s => s.ComponentDesignId))
            {
                var members = group.ToList();
                var alone = members.Where(s => Math.Abs(s.RectM.Centre.Y) > 1e-6 && !members.Any(o => !ReferenceEquals(o, s) && Mirrors(o, s))).ToList();
                bool anyCentred = members.Any(s => Math.Abs(s.RectM.Centre.Y) <= 1e-6);
                // Only the odd one of an odd count may sit off the centreline alone, and only when it could not be centred.
                int allowed = members.Count % 2 == 1 && !anyCentred ? 1 : 0;
                if (alone.Count > allowed)
                    problems.Add($"{design.Name}: {string.Join(", ", alone.Select(s => names[s.SlotId]))} off the centreline with no twin");
            }
            foreach (var line in design.LayoutProblems(Data))
                problems.Add($"{design.Name}: {line}");
        }
        Assert.That(problems, Is.Empty, string.Join("\n", problems));
    }

    [Test]
    public void MirrorTwinOf_FindsTheMirroredSlot_AndNoneForTheOddOneOut()
    {
        var donnager = Design("flashpoint-ship-donnager");
        string launcher = SlotNamed(donnager, "Lance BPL Launcher #1");
        string? twin = ShipDesignLayout.MirrorTwinOf(donnager.Layout!, launcher);
        Assert.That(twin, Is.EqualTo(SlotNamed(donnager, "Lance BPL Launcher #2")));
        Assert.That(ShipDesignLayout.MirrorTwinOf(donnager.Layout!, twin!), Is.EqualTo(launcher), "both ways");
        Assert.That(ShipDesignLayout.MirrorTwinOf(donnager.Layout!, ShipFactory.SlotId(0, _info.ComponentDesigns["default-design-bridge-system"])), Is.Null, "a centred slot moves alone");

        var tachi = Design("flashpoint-ship-tachi");
        Assert.That(ShipDesignLayout.MirrorTwinOf(tachi.Layout!, SlotNamed(tachi, "Keel Railgun")), Is.Null);
        Assert.That(ShipDesignLayout.MirrorTwinOf(tachi.Layout!, SlotNamed(tachi, "Military Sensor Suite")), Is.Null,
            "the lone sensor, off the centreline, has nothing to pair with");
    }

    [Test]
    public void DraggingOneOfAPair_TakesItsTwinToTheMirror_LiveAndOnTheDrop()
    {
        var design = Design("flashpoint-ship-donnager");
        string id = SlotNamed(design, "Lance BPL Launcher #1");
        string twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, id)!;
        var start = design.Layout!.Find(id)!.RectM.Centre;

        // While dragging: the twin is at the mirror image every move.
        Assert.That(ShipDesignLayout.MoveSlot(design, id, twin, start.X - 6, start.Y + 2), Is.True);
        Assert.That(design.Layout!.Find(twin)!.RectM.Centre, Is.EqualTo(new Vec2(start.X - 6, -(start.Y + 2))));
        Assert.That(design.Layout.Find(twin)!.Pinned, Is.True);

        // Dragged onto the centreline, the pair meets there instead of overlapping.
        ShipDesignLayout.MoveSlot(design, id, twin, start.X - 6, 0.1);
        var a = design.Layout!.Find(id)!.RectM;
        var b = design.Layout.Find(twin)!.RectM;
        Assert.That(a.OverlapArea(b), Is.LessThanOrEqualTo(1e-9));
        Assert.That(a.Centre.Y, Is.GreaterThan(0), "it stays on its own side");

        // Dropped well outboard: it snaps back onto the armour and the twin is mirrored where it lands.
        ShipDesignLayout.MoveSlot(design, id, twin, start.X - 6, start.Y + 4);
        Assert.That(ShipDesignLayout.DropSlot(design, id, Data, snap: true, twinId: twin), Is.True);
        var dropped = design.Layout!.Find(id)!;
        var mirrored = design.Layout.Find(twin)!;
        Assert.That(dropped.RectM.Centre.Y, Is.LessThan(start.Y + 4), "pulled back in onto the armour");
        Assert.That(Mirrors(dropped, mirrored), Is.True, $"{dropped.RectM} and {mirrored.RectM}");
        Assert.That(dropped.Pinned && mirrored.Pinned, Is.True);
        Assert.That(SymmetryWarning(design, Data, id) || SymmetryWarning(design, Data, twin), Is.False);
    }

    [Test]
    public void TheOddOneOut_DraggedOffTheCentreline_StaysThere_WithNoSymmetryWarning()
    {
        var design = Design("flashpoint-ship-tachi");
        string id = SlotNamed(design, "Keel Railgun");
        var start = design.Layout!.Find(id)!.RectM.Centre;
        Assert.That(start.Y, Is.EqualTo(0).Within(1e-9), "laid out on the centreline");
        Assert.That(ShipDesignLayout.MirrorTwinOf(design.Layout, id), Is.Null);

        ShipDesignLayout.MoveSlot(design, id, null, start.X, 1.5);
        ShipDesignLayout.DropSlot(design, id, Data, snap: true);
        var dropped = design.Layout!.Find(id)!;
        Assert.That(dropped.RectM.Centre.Y, Is.GreaterThan(LayoutSnap.CentrelineM), "not forced back onto the centreline");
        Assert.That(SymmetryWarning(design, Data, id), Is.False, "a lone slot has no twin to mirror");
    }

    [TestCase(4.0, TestName = "ADroppedWeapon_SnapsInOntoTheArmour_FromOutside")]
    [TestCase(-3.0, TestName = "ADroppedWeapon_SnapsOutOntoTheArmour_FromInside")]
    public void ADroppedWeapon_SnapsOntoTheArmour(double dy)
    {
        var design = Design("flashpoint-ship-donnager");
        string id = SlotNamed(design, "Hydra MIRV Launcher #1");
        var start = design.Layout!.Find(id)!.RectM;
        // About mid-ship on the port side, where no other outer part stands, dragged well out (or deep in).
        double span = Math.Max(start.Length, start.Width);
        double x = Enumerable.Range(0, 400).Select(k => (k % 2 == 0 ? 0.125 : -0.125) * k).First(at => !design.Layout.Slots.Any(o =>
            o.SlotId != id && o.Side != SlotSide.Inside && !o.OnSpine && o.RectM.MaxY > 0 && Math.Abs(o.RectM.Centre.X - at) < (o.RectM.Length + span) / 2 + 0.5));
        ShipDesignLayout.MoveSlot(design, id, null, x, start.Centre.Y + dy);
        ShipDesignLayout.DropSlot(design, id, Data, snap: true);

        var rect = design.Layout!.Find(id)!.RectM;
        var outline = design.Layout.ArmorOutlineM;
        double f = LayoutSettings.Default.StraddleInsideFraction;
        Assert.That(rect.Centre.X, Is.EqualTo(x).Within(1e-9), "straight across the side, not along it");
        Assert.That(LayoutRules.FaceOf(rect, outline), Is.EqualTo(LayoutFace.Port));
        Assert.That(outline.IntersectionArea(rect), Is.EqualTo(f * rect.Area).Within(1e-6),
            "the armour crosses it at its armour line: no floating weapon, no buried one");
        Assert.That(LayoutSnap.ArmourInset(rect, LayoutFace.Port, outline, f)!.Value, Is.EqualTo(0).Within(1e-6));
        var check = design.ValidateLayout(Data);
        Assert.That(check.Has(LayoutIssueCode.OverlappingSlots, id) || check.Has(LayoutIssueCode.BuriedMount, id), Is.False, string.Join("\n", design.LayoutProblems(Data)));
    }

    [Test]
    public void ArrowNudge_MovesThePairMirrored_AndShiftMovesOneAlone()
    {
        var design = Design("flashpoint-ship-donnager");
        string id = SlotNamed(design, "Lance BPL Launcher #1");
        string twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, id)!;
        var a0 = design.Layout!.Find(id)!.RectM.Centre;
        var b0 = design.Layout.Find(twin)!.RectM.Centre;

        // Left (fore) and Down (port), as the screen shows it with the nose left.
        var step = Pulsar4X.Client.ShipLayoutView.NudgeDelta(left: true, right: false, up: false, down: true, fine: false);
        Assert.That(ShipDesignLayout.NudgeSlot(design, id, step.X, step.Y, Data), Is.True);
        var a1 = design.Layout!.Find(id)!;
        var b1 = design.Layout.Find(twin)!;
        Assert.That(a1.RectM.Centre, Is.EqualTo(new Vec2(a0.X + 0.25, a0.Y + 0.25)));
        Assert.That(b1.RectM.Centre, Is.EqualTo(new Vec2(b0.X + 0.25, b0.Y - 0.25)), "the twin mirrors the Y step");
        Assert.That(a1.Pinned && b1.Pinned, Is.True);
        Assert.That(Mirrors(a1, b1), Is.True);

        ShipDesignLayout.NudgeSlot(design, id, 0, -0.05, Data, mirror: false);
        Assert.That(design.Layout!.Find(id)!.RectM.Centre.Y, Is.EqualTo(a0.Y + 0.20).Within(1e-9));
        Assert.That(design.Layout.Find(twin)!.RectM.Centre, Is.EqualTo(b1.RectM.Centre), "Shift: the twin stays put");
    }

    [Test]
    public void ArrowNudge_OnTheOddOneOut_MovesItAlone()
    {
        var design = Design("flashpoint-ship-tachi");
        string id = SlotNamed(design, "Keel Railgun");
        var before = design.Layout!.Slots.Where(s => s.SlotId != id && s.Pinned).ToList();
        var up = Pulsar4X.Client.ShipLayoutView.NudgeDelta(left: false, right: false, up: true, down: false, fine: false);
        ShipDesignLayout.NudgeSlot(design, id, up.X, up.Y, Data);
        Assert.That(design.Layout!.Find(id)!.RectM.Centre.Y, Is.EqualTo(-0.25).Within(1e-9), "Up is toward starboard, the top of the canvas");
        Assert.That(design.Layout.Slots.Count(s => s.Pinned), Is.EqualTo(before.Count + 1), "nothing else is pinned");
        Assert.That(SymmetryWarning(design, Data, id), Is.False);
    }

    [Test]
    public void Weapons_AreSizedLikeWarshipSystems_NotDots()
    {
        var problems = new List<string>();
        foreach (var design in _info.ShipDesigns.Values.Where(d => d.UniqueID.StartsWith("flashpoint-ship-", StringComparison.Ordinal)))
        {
            foreach (var (component, _) in design.Components)
            {
                bool weapon = component.HasAttribute<KineticWeaponAtb>() || component.HasAttribute<GenericBeamWeaponAtb>()
                              || component.HasAttribute<MissileLauncherAtb>() || component.HasAttribute<PointDefenceAtb>();
                double density = component.MassPerUnit / component.VolumePerUnit;
                if (weapon && (density < 150 || density > 400))
                    problems.Add($"{component.Name}: {density:0} kg/m^3, not a mount's bulk density (150..400)");
            }
        }
        Assert.That(problems, Is.Empty, string.Join("\n", problems));

        var donnager = _info.ShipDesigns["flashpoint-ship-donnager"];
        SlotPlacement Slot(ShipDesign d, string name) => d.Layout!.Find(ShipDesignLayout.SlotNames(d).Single(kv => kv.Value == name).Key)!;
        RectM Rect(ShipDesign d, string name) => Slot(d, name).RectM;
        // Length and width of the part itself, whichever face it was turned to.
        static double Along(SlotPlacement s) => s.RotationDeg % 180 == 0 ? s.RectM.Length : s.RectM.Width;
        static double Across(SlotPlacement s) => s.RotationDeg % 180 == 0 ? s.RectM.Width : s.RectM.Length;
        var railgun = Slot(donnager, "Mk-7 High-Velocity Railgun #1");
        var engine = donnager.Layout!.Find(ShipFactory.SlotId(0, _info.ComponentDesigns["default-design-raptor"]))!;
        Assert.That(Along(railgun), Is.GreaterThan(Along(engine)), "a main gun is longer than one of the engines beside it");
        Assert.That(Along(railgun) / Across(railgun), Is.GreaterThanOrEqualTo(5.9), "a long barrel, not a block");
        Assert.That(Rect(donnager, "Lance BPL Launcher #1").Width, Is.GreaterThan(1.0), "a launcher a metre across");
        Assert.That(Rect(donnager, "Point Defence Mount #1").Width, Is.GreaterThan(1.4));

        var tachi = _info.ShipDesigns["flashpoint-ship-tachi"];
        Assert.That(Along(Slot(tachi, "Keel Railgun")), Is.GreaterThan(4.0), "the spinal gun runs a tenth of the corvette");
    }
}
