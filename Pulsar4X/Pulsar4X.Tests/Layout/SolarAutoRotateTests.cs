using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using static Pulsar4X.Tests.Layout.LayoutTestData;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Solar wings placed flush on the flanks of probes and ships, and exposed slots (solar, guns, sensors, engines) turned to point
/// out of the armour face they sit on, both by the auto-layout and when dropped in the Ship Designer, with mirrored twins.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SolarAutoRotateTests
{
    const double Tol = 1e-6;

    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void CreateWarpTechGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503);
        _game = created.Game;
        _game.Settings.EnforceSingleThread = true;
        Assert.That(_game.Factions[_game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _info = info!;
    }

    ModDataStore Data => _game.StartingGameData;

    ShipDesign DesignNamed(string name) => _info.ShipDesigns.Values.Single(d => d.Name == name).Clone(_info);

    static string SlotOf(ShipDesign design, string id, int copy) => ShipFactory.SlotId(copy, design.Components.First(c => c.design.UniqueID == id).design);

    /// <summary>The slot is outside the armour and its inner edge lies on it: no overlap, no gap.</summary>
    static void AssertFlush(SlotPlacement slot, Polygon2 outline, string label)
    {
        var face = LayoutRules.OutwardFace(slot.RectM, outline);
        Assert.That(outline.IntersectionArea(slot.RectM), Is.LessThanOrEqualTo(Tol), $"{label} overlaps the hull");
        double? inset = LayoutSnap.ArmourInset(slot.RectM, face, outline, 0);
        Assert.That(inset, Is.Not.Null, $"{label} is not beside the hull");
        Assert.That(inset!.Value, Is.EqualTo(0).Within(1e-4), $"{label} floats {inset:0.####} m off the {face} armour");
    }

    /// <summary>A small probe: a fore sensor dish, a battery and <paramref name="panels"/> solar wings like the basemod Solar Array.</summary>
    static List<LayoutSlotInput> Probe(int panels)
    {
        var slots = new List<LayoutSlotInput>
        {
            Slot("a1", "sensor", 0.15, CoreCategory.Sensors, LayoutMountKind.Surface) with
            {
                AllowedFaces = LayoutFace.Fore,
                ClearArc = new ClearArcRequirement(LayoutFace.None, 60, 0),
            },
            Slot("b1", "battery", 0.01, CoreCategory.Other),
        };
        for (int i = 0; i < panels; i++)
            slots.Add(Slot($"c{i}", "solar", 2.0, CoreCategory.Solar, LayoutMountKind.External) with { AspectHint = 0.25, AllowedFaces = LayoutFace.Both });
        return slots;
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void ProbeSolarWings_SitFlushOnTheFlanks_ReachOutward_AndPairsMirror(int panels)
    {
        var slots = Probe(panels);
        var style = ResolvedLayoutStyle.Defaults;
        var layout = new AutoLayoutSolver().Solve(slots, new LayoutHullInput(1.1, null, 0.001), style);
        var result = new LayoutValidator().Validate(layout, slots, style);
        Assert.That(result.Errors, Is.Empty, string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.SlotId}: {e.Message}")));

        var solar = layout.Slots.Where(s => s.ComponentDesignId == "solar").ToList();
        foreach (var s in solar)
        {
            var face = LayoutRules.OutwardFace(s.RectM, layout.ArmorOutlineM);
            Assert.That(face, Is.EqualTo(LayoutFace.Port).Or.EqualTo(LayoutFace.Starboard), s.SlotId);
            Assert.That(s.Side, Is.EqualTo(SlotSide.Outside), s.SlotId);
            Assert.That(s.RectM.Width, Is.GreaterThan(s.RectM.Length), $"{s.SlotId} wing reaches out from the flank");
            Assert.That(s.RotationDeg, Is.EqualTo(face == LayoutFace.Port ? 0 : 180), $"{s.SlotId} on {face}");
            AssertFlush(s, layout.ArmorOutlineM, s.SlotId);
        }
        int port = solar.Count(s => s.RectM.Centre.Y > 0);
        Assert.That(port, Is.EqualTo((panels + 1) / 2));
        foreach (var s in solar.Where(s => s.RectM.Centre.Y < 0))
        {
            Assert.That(solar.Any(p => Math.Abs(p.RectM.Centre.X - s.RectM.Centre.X) <= Tol && Math.Abs(p.RectM.Centre.Y + s.RectM.Centre.Y) <= Tol
                                       && p.RectM.Length == s.RectM.Length && p.RectM.Width == s.RectM.Width), Is.True, $"{s.SlotId} has a port twin");
        }
    }

    [Test]
    public void SensorSat_AndGunship_SolarPanels_AreFlushOnTheFlanks_WithNoLayoutProblems()
    {
        foreach (var name in new[] { "Sensor Sat", "Sanctum Adroit Gunship" })
        {
            var design = DesignNamed(name);
            design.RefreshLayout(Data);
            // Job solar-mounts-layout-1219: the panels stand on the spine by default; this is about them on the sides.
            var layout = design.SetSideMountSlots(ShipDesignLayout.SlotInputs(design, Data).Where(i => i.Category == CoreCategory.Solar).Select(i => i.SlotId).ToList(), Data);
            var names = ShipDesignLayout.SlotNames(design);
            var solar = layout.Slots.Where(s => s.ComponentDesignId.StartsWith("default-design_solarpanel", StringComparison.Ordinal)).ToList();
            Assert.That(solar, Is.Not.Empty, name);
            foreach (var s in solar)
            {
                string label = $"{name}: {names[s.SlotId]}";
                Assert.That(LayoutRules.OutwardFace(s.RectM, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Port).Or.EqualTo(LayoutFace.Starboard), label);
                Assert.That(s.RectM.Width, Is.GreaterThan(s.RectM.Length), label);
                AssertFlush(s, layout.ArmorOutlineM, label);
            }
            Assert.That(design.LayoutProblems(Data).Where(p => solar.Any(s => p.Contains(names[s.SlotId], StringComparison.Ordinal))), Is.Empty, name);
        }
    }

    [TestCase(LayoutFace.Fore, LayoutFace.Fore, 0)]
    [TestCase(LayoutFace.Fore, LayoutFace.Port, 90)]
    [TestCase(LayoutFace.Fore, LayoutFace.Aft, 180)]
    [TestCase(LayoutFace.Fore, LayoutFace.Starboard, 270)]
    [TestCase(LayoutFace.Aft, LayoutFace.Aft, 0)]
    [TestCase(LayoutFace.Aft, LayoutFace.Port, 270)]
    [TestCase(LayoutFace.Port, LayoutFace.Port, 0)]
    [TestCase(LayoutFace.Port, LayoutFace.Starboard, 180)]
    [TestCase(LayoutFace.Port, LayoutFace.Fore, 270)]
    public void RotationFor_TurnsTheOwnFrameOntoTheFace(LayoutFace natural, LayoutFace face, int expected)
    {
        Assert.That(LayoutRules.RotationFor(natural, face), Is.EqualTo(expected));
        // The twin across the centreline gets the mirrored turn: reflecting the direction a + r (a the natural face's angle)
        // across the centreline gives -(a + r), so the twin turns -2a - r; for a fore-pointing slot that is just -r.
        int twin = LayoutRules.RotationFor(natural, LayoutRules.MirrorFace(face));
        int a = LayoutRules.RotationFor(LayoutFace.Fore, natural);
        Assert.That(twin, Is.EqualTo(((-2 * a - expected) % 360 + 360) % 360));
    }

    [Test]
    public void AutoLayout_TurnsGunsEnginesAndSolarToTheirFaces()
    {
        var slots = Warship();
        // Three long fore-pointing guns that may also go on the flanks: a mirrored pair on port and starboard, the odd one fore.
        for (int i = 0; i < 3; i++)
            slots.Add(Slot($"g{i}", "gun", 6, CoreCategory.Weapons) with { AspectHint = 3, AllowedFaces = LayoutFace.Fore | LayoutFace.Both });
        slots = SideMounted(slots);
        var layout = new AutoLayoutSolver().Solve(slots, Hull, Balanced);
        var guns = layout.Slots.Where(s => s.ComponentDesignId == "gun").ToList();

        var port = guns.Single(g => g.RectM.Centre.Y > Tol && LayoutRules.OutwardFace(g.RectM, layout.ArmorOutlineM) == LayoutFace.Port);
        var starboard = guns.Single(g => g.RectM.Centre.Y < -Tol);
        var fore = guns.Single(g => !ReferenceEquals(g, port) && !ReferenceEquals(g, starboard));
        Assert.That(port.RotationDeg, Is.EqualTo(90));
        Assert.That(starboard.RotationDeg, Is.EqualTo(270));
        Assert.That(fore.RotationDeg, Is.EqualTo(0));
        Assert.That(port.RectM.Width, Is.EqualTo(3 * port.RectM.Length).Within(1e-9), "barrel points out of port");
        Assert.That(fore.RectM.Length, Is.EqualTo(3 * fore.RectM.Width).Within(1e-9), "barrel points fore");
        Assert.That(starboard.RectM.Centre, Is.EqualTo(new Vec2(port.RectM.Centre.X, -port.RectM.Centre.Y)));
        Assert.That(LayoutRules.OutwardFace(fore.RectM, layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Fore));

        foreach (var engine in layout.Slots.Where(s => s.ComponentDesignId == "engine"))
            Assert.That(engine.RotationDeg, Is.EqualTo(0), "engines are drawn pointing aft");
        var solar = layout.Slots.Where(s => s.ComponentDesignId == "solar").ToList();
        Assert.That(solar.Select(s => (s.RectM.Centre.Y > 0, s.RotationDeg)), Is.EquivalentTo(new[] { (true, 0), (false, 180) }));

        var result = new LayoutValidator().Validate(layout, slots, Balanced);
        Assert.That(result.Errors.Where(e => guns.Any(g => g.SlotId == e.SlotId)), Is.Empty,
            string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.SlotId}: {e.Message}")));
    }

    /// <summary>A hull with a narrow nose: X -10..6 is 8 wide, then a step in to 3 wide out to the nose at X 10.</summary>
    static readonly Polygon2 SteppedNose = new(new[]
    {
        new Vec2(-10, -4), new Vec2(6, -4), new Vec2(6, -1.5), new Vec2(10, -1.5),
        new Vec2(10, 1.5), new Vec2(6, 1.5), new Vec2(6, 4), new Vec2(-10, 4),
    });

    [Test]
    public void OutwardFace_FollowsTheContour_WhereTheBoundingBoxGuessesWrong()
    {
        var besideNose = new RectM(9, 2, 0.4, 1);
        Assert.That(LayoutRules.FaceOf(besideNose, SteppedNose), Is.EqualTo(LayoutFace.Fore), "the bounding box calls the nose flank fore");
        Assert.That(LayoutRules.OutwardFace(besideNose, SteppedNose), Is.EqualTo(LayoutFace.Port));
        Assert.That(LayoutRules.OutwardFace(besideNose with { Centre = new Vec2(9, -2) }, SteppedNose), Is.EqualTo(LayoutFace.Starboard));
        Assert.That(LayoutRules.OutwardFace(new RectM(10.5, 0, 1, 1), SteppedNose), Is.EqualTo(LayoutFace.Fore));
        Assert.That(LayoutRules.OutwardFace(new RectM(-10.5, 1, 1, 1), SteppedNose), Is.EqualTo(LayoutFace.Aft));
        Assert.That(LayoutRules.OutwardFace(new RectM(6.3, 2.75, 0.6, 0.6), SteppedNose), Is.EqualTo(LayoutFace.Fore), "in front of the step");
        // A straddler across the nose line is on the face it crosses.
        Assert.That(LayoutRules.OutwardFace(new RectM(10, 0.5, 2, 1), SteppedNose), Is.EqualTo(LayoutFace.Fore));
    }

    [Test]
    public void OutwardFace_OnA45DegreeSlope_TakesOneOfItsTwoFaces_AndTheGunTurnsToIt()
    {
        var outline = LayoutRules.ChamferedOutline(-5, 5, 3, 1.5); // the fore-port slope runs (5, 1.5) to (3.5, 3)
        var nearFore = new RectM(4.7 + 0.101, 1.8 + 0.101, 0.2, 0.2); // just outside the slope, at its fore end
        var nearPort = new RectM(3.7 + 0.101, 2.8 + 0.101, 0.2, 0.2); // at its port end
        Assert.That(outline.IntersectionArea(nearFore), Is.EqualTo(0).Within(Tol));
        Assert.That(outline.IntersectionArea(nearPort), Is.EqualTo(0).Within(Tol));
        Assert.That(LayoutRules.OutwardFace(nearFore, outline), Is.EqualTo(LayoutFace.Fore));
        Assert.That(LayoutRules.OutwardFace(nearPort, outline), Is.EqualTo(LayoutFace.Port));
        Assert.That(LayoutRules.RotationFor(LayoutFace.Fore, LayoutRules.OutwardFace(nearPort, outline)), Is.EqualTo(90));
    }

    [Test]
    public void Validator_SolarBesideATaperedNose_IsOnItsFlank_NotTheForbiddenFore()
    {
        var inputs = new[] { Slot("solar", "solar", 1, CoreCategory.Solar) with { AllowedFaces = LayoutFace.Both } };
        var layout = new ShipLayout
        {
            LayoutVersion = 1, StyleId = "test", ArmorOutlineM = SteppedNose, SliceDepthM = 1,
            Slots = new[] { new SlotPlacement { SlotId = "solar", ComponentDesignId = "solar", RectM = new RectM(9, 2, 0.4, 1), Side = SlotSide.Outside } },
        };
        var result = new LayoutValidator().Validate(layout, inputs, ResolvedLayoutStyle.Defaults);
        Assert.That(result.Has(LayoutIssueCode.ForbiddenFace, "solar"), Is.False);

        var fore = layout with { Slots = new[] { layout.Slots[0] with { RectM = new RectM(10.6, 0, 1, 0.4) } } };
        Assert.That(new LayoutValidator().Validate(fore, inputs, ResolvedLayoutStyle.Defaults).Has(LayoutIssueCode.ForbiddenFace, "solar"), Is.True);
    }

    [Test]
    public void DroppedGun_TurnsToTheFaceItSnapsOnto_AndItsTwinTakesTheMirroredTurn()
    {
        var design = DesignNamed("Sanctum Adroit Gunship");
        string laser = SlotOf(design, "default-design-laser-weapon", 0);
        string? twin = ShipDesignLayout.MirrorTwinOf(design.Layout!, laser);
        Assert.That(twin, Is.EqualTo(SlotOf(design, "default-design-laser-weapon", 1)));
        // The auto layout mounts the pair on the flanks, each a quarter turn out of its own face.
        var before = design.Layout!.Find(laser)!;
        double startSide = before.RectM.Centre.Y >= 0 ? 1 : -1;
        Assert.That(LayoutRules.OutwardFace(before.RectM, design.Layout.ArmorOutlineM), Is.EqualTo(startSide > 0 ? LayoutFace.Port : LayoutFace.Starboard));
        Assert.That(before.RotationDeg, Is.EqualTo(startSide > 0 ? 90 : 270));
        Assert.That(design.Layout.Find(twin!)!.RotationDeg, Is.EqualTo(startSide > 0 ? 270 : 90));
        double naturalLength = before.RectM.Width, naturalWidth = before.RectM.Length;
        var box = design.Layout.ArmorOutlineM.Bounds;

        // Onto the other flank amidships: the pair swap turns.
        double side = -startSide;
        ShipDesignLayout.MoveSlot(design, laser, twin, 5, side * (box.MaxY + 1));
        ShipDesignLayout.DropSlot(design, laser, Data, snap: true, twinId: twin);
        var gun = design.Layout!.Find(laser)!;
        var pair = design.Layout.Find(twin!)!;
        var face = LayoutRules.OutwardFace(gun.RectM, design.Layout.ArmorOutlineM);
        Assert.That(face, Is.EqualTo(side > 0 ? LayoutFace.Port : LayoutFace.Starboard));
        Assert.That(gun.RotationDeg, Is.EqualTo(side > 0 ? 90 : 270));
        Assert.That(pair.RotationDeg, Is.EqualTo(side > 0 ? 270 : 90));
        Assert.That(gun.RectM.Length, Is.EqualTo(naturalWidth).Within(1e-9), "a quarter turn swaps length and width");
        Assert.That(gun.RectM.Width, Is.EqualTo(naturalLength).Within(1e-9));
        Assert.That(pair.RectM.Centre.X, Is.EqualTo(gun.RectM.Centre.X).Within(1e-9));
        Assert.That(pair.RectM.Centre.Y, Is.EqualTo(-gun.RectM.Centre.Y).Within(1e-9));
        Assert.That(gun.Side, Is.EqualTo(SlotSide.Straddle), "the turned gun snaps across the armour");
        Assert.That(ShipDesignLayout.MirrorTwinOf(design.Layout, laser), Is.EqualTo(twin), "the turned pair still mirrors");

        // Alone onto the aft face: a half turn.
        ShipDesignLayout.MoveSlot(design, laser, null, box.MinX - 3, 0.5);
        ShipDesignLayout.DropSlot(design, laser, Data, snap: true);
        gun = design.Layout!.Find(laser)!;
        Assert.That(LayoutRules.OutwardFace(gun.RectM, design.Layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Aft));
        Assert.That(gun.RotationDeg, Is.EqualTo(180));
        Assert.That(gun.RectM.Length, Is.EqualTo(naturalLength).Within(1e-9));

        // Alone onto the nose: the rounded nose is kept (designer overhaul Q3), so the gun lands on its curve and turns to
        // point out of whichever face it snapped onto.
        ShipDesignLayout.MoveSlot(design, laser, null, box.MaxX + 3, 0);
        ShipDesignLayout.DropSlot(design, laser, Data, snap: true);
        gun = design.Layout!.Find(laser)!;
        var noseFace = LayoutRules.OutwardFace(gun.RectM, design.Layout.ArmorOutlineM);
        Assert.That(gun.RotationDeg, Is.EqualTo(0).Or.EqualTo(LayoutRules.RotationFor(LayoutFace.Fore, noseFace)), "pointing fore, or out of its face");
    }

    [Test]
    public void DroppedSolarPanel_OnTheStarboardFlank_TurnsHalfWay()
    {
        var design = DesignNamed("Sensor Sat");
        // Job solar-panels-1219 gave the Sensor Sat mirrored pairs; this needs a lone panel, so it gets its three old panels back.
        var panelDesign = design.Components.First(c => c.design.UniqueID == "default-design_solarpanel").design;
        design.Components = design.Components.Where(c => ShipDesignLayout.CategoryOf(c.design) != CoreCategory.Solar).Append((panelDesign, 3)).ToList();
        design.Recalculate(_info);
        string panel = ShipFactory.SlotId(2, panelDesign); // the odd one, no twin
        // Job solar-mounts-layout-1219: on a side (they stand on the spine by default). Job mount-roll-thirds-1220: only this one,
        // a lone side panel (three side-mounted panels of one design now stand in a ring round the hull).
        design.SetSideMountSlots(new[] { panel }, Data);
        Assert.That(ShipDesignLayout.MirrorTwinOf(design.Layout!, panel), Is.Null);
        var box = design.Layout!.ArmorOutlineM.Bounds;
        ShipDesignLayout.MoveSlot(design, panel, null, -0.45, box.MinY - 3);
        ShipDesignLayout.DropSlot(design, panel, Data, snap: true);
        var s = design.Layout!.Find(panel)!;
        Assert.That(LayoutRules.OutwardFace(s.RectM, design.Layout.ArmorOutlineM), Is.EqualTo(LayoutFace.Starboard));
        Assert.That(s.RotationDeg, Is.EqualTo(180));
        Assert.That(s.RectM.Width, Is.GreaterThan(s.RectM.Length));
        Assert.That(design.Layout.ArmorOutlineM.IntersectionArea(s.RectM), Is.LessThanOrEqualTo(Tol));
        Assert.That(s.RectM.DistanceTo(design.Layout.ArmorOutlineM.Bounds), Is.LessThanOrEqualTo(1e-4), "snapped onto the hull, not left out in space");
    }
}
