using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job mount-roll-thirds-1220, items 2 and 3: the solar panels of one design stand in a ring round the hull, evenly spaced, each
/// pointing straight out from the ship's axis. Mounted dorsal/ventral (the default) the ring starts straight up; mounted on a side
/// it is the same ring rolled a quarter turn back, starting out to port, from three panels on (one or two stay on the plan's
/// sides, port and starboard). Three are 120° apart, four a cross, five 72°, six 60°; each panel's root just off the hull's skin
/// in the layout and in 3D, clear of the other parts, with no layout error.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SolarRingTests
{
    const string Panel = "default-design_solarpanel-half";

    Game _game = null!;
    FactionInfoDB _info = null!;

    [OneTimeSetUp]
    public void Setup()
    {
        _game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503).Game;
        _game.Settings.EnforceSingleThread = true;
        if (!_game.Factions[_game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _info = factionInfoDB;
    }

    ModDataStore Data => _game.StartingGameData;

    /// <summary>The Sanctum Adroit Gunship (guns on its sides, fuel tanks, a cargo hold) with <paramref name="count"/> half solar panels.</summary>
    ShipDesign Gunship(int count)
    {
        var design = _info.ShipDesigns.Values.Single(d => d.Name == "Sanctum Adroit Gunship").Clone(_info);
        design.Components = design.Components.Select(c => c.design.UniqueID == Panel ? (c.design, count) : c).ToList();
        design.Recalculate(_info);
        design.GetOrCreateLayout(Data);
        return design;
    }

    List<SlotPlacement> Panels(ShipDesign design) => design.Layout!.Slots.Where(s => s.ComponentDesignId == Panel).ToList();

    static double Angle(double y, double z) => (Math.Atan2(z, y) * 180 / Math.PI + 360) % 360;

    static double Gap(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return Math.Min(d, 360 - d);
    }

    /// <summary>
    /// The panels stand in one ring at one spot along the ship, at <paramref name="expected"/> (degrees from port toward dorsal),
    /// on the spine (out of the plan's sides), roots just off the hull; in 3D each points straight out along its angle, its root
    /// just off the hull's skin there, and meets no other part.
    /// </summary>
    void AssertRing(ShipDesign design, double[] expected, bool side, string label)
    {
        var panels = Panels(design);
        Assert.That(panels.All(p => p.OnSpine && p.Side == SlotSide.Outside && p.SideRing == side), Is.True, $"{label}: every panel in the ring, {(side ? "side" : "dorsal/ventral")}-mounted");
        Assert.That(panels.Select(p => p.RectM.Centre.X).Distinct().Count(), Is.EqualTo(1), $"{label}: at one spot along the ship");
        Assert.That(panels.Select(p => p.AroundDeg).OrderBy(a => a), Is.EqualTo(expected.OrderBy(a => a)).Within(1e-6), $"{label}: the ring's angles");
        var layout = design.Layout!;
        double margin = ShipDesignLayout.StyleFor(design).BulkheadGapM;
        foreach (var p in panels)
        {
            Assert.That(Gap(Angle(p.RectM.Centre.Y, p.ZM), p.AroundDeg), Is.LessThan(1e-6), $"{label}: {p.SlotId}'s middle lies out along its angle");
            Assert.That(SpineMounts.IntoHull(layout, p, margin), Is.False, $"{label}: {p.SlotId} clear of the hull");
            Assert.That(SpineMounts.OverHull(layout.ArmorOutlineM, p), Is.True, $"{label}: {p.SlotId} rooted over the hull");
            foreach (var o in layout.Slots.Where(o => o.SlotId != p.SlotId))
                Assert.That(o.RectM.OverlapArea(p.RectM) > 1e-6 && o.SharesHeightWith(p), Is.False, $"{label}: {p.SlotId} meets {o.SlotId}");
        }
        var result = design.ValidateLayout(Data);
        Assert.That(result.Errors, Is.Empty, $"{label}: " + string.Join("\n", design.LayoutProblems(Data)));

        var scene = ShipSceneBuilder.BuildForDesign(design, Data)!;
        double standoff = ShipDesignLayout.StyleFor(design).ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        foreach (var p in panels)
        {
            double a = p.AroundDeg * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            var solids = scene.Geometry3D!.Modules.Where(v => v.SlotId == p.SlotId && v.Solid != null).ToList();
            Assert.That(solids, Is.Not.Empty);
            var points = solids.SelectMany(v => HullPokeThrough.Points(v.Solid!)).ToList();
            double rootOut = points.Min(q => q.Y * c + q.Z * s), tipOut = points.Max(q => q.Y * c + q.Z * s);
            double across = points.Max(q => -q.Y * s + q.Z * c) - points.Min(q => -q.Y * s + q.Z * c);
            Assert.That(tipOut - rootOut, Is.EqualTo(p.Span).Within(1e-6), $"{label}: 3D {p.SlotId} reaches its span out along {p.AroundDeg:0}°");
            Assert.That(across, Is.LessThan(0.2 * p.Span), $"{label}: 3D {p.SlotId} thin across its direction");
            // Its root on the skin: as far off it as a spine panel's, measured along its direction, not sunk in, not floating.
            var (minX, maxX) = (points.Min(q => q.X), points.Max(q => q.X));
            double skin = ShipSceneBuilder.SkinAlong(scene.Hull!, minX, maxX, p.AroundDeg, across / 2);
            Assert.That(rootOut - skin, Is.EqualTo(SpineMounts.ClearanceM + Math.Max(0, standoff)).Within(1e-6), $"{label}: 3D {p.SlotId}'s root just off the hull");
            foreach (var q in points)
                Assert.That(HullPokeThrough.Outside(scene.Hull!, q), Is.GreaterThan(0), $"{label}: 3D {p.SlotId} outside the hull at ({q.X:0.##}, {q.Y:0.##}, {q.Z:0.##})");
            foreach (var v in solids)
                foreach (var o in scene.Geometry3D.Modules.Where(o => o.SlotId != p.SlotId))
                {
                    bool meets = Math.Abs(v.CenterM.X - o.CenterM.X) < v.HalfExtentsM.X + o.HalfExtentsM.X - 1e-6
                                 && Math.Abs(v.CenterM.Y - o.CenterM.Y) < v.HalfExtentsM.Y + o.HalfExtentsM.Y - 1e-6
                                 && Math.Abs(v.CenterM.Z - o.CenterM.Z) < v.HalfExtentsM.Z + o.HalfExtentsM.Z - 1e-6;
                    Assert.That(meets, Is.False, $"{label}: 3D {p.SlotId}'s {v.ZoneId} meets {o.SlotId}'s {o.ZoneId}");
                }
        }
    }

    [Test]
    public void RingAngles_AreEven_ThirdsQuartersFifthsSixths_AndTheSideRingIsTheSameRolledAQuarterTurn()
    {
        Assert.That(SpineMounts.RingAngles(1, false), Is.EqualTo(new[] { 90.0 }));
        Assert.That(SpineMounts.RingAngles(2, false), Is.EqualTo(new[] { 90.0, 270.0 }));
        Assert.That(SpineMounts.RingAngles(3, false), Is.EqualTo(new[] { 90.0, 210.0, 330.0 }).Within(1e-9));
        Assert.That(SpineMounts.RingAngles(3, true), Is.EqualTo(new[] { 0.0, 120.0, 240.0 }).Within(1e-9));
        Assert.That(SpineMounts.RingAngles(4, true), Is.EqualTo(new[] { 0.0, 90.0, 180.0, 270.0 }));
        for (int n = 1; n <= 8; n++)
        {
            var spine = SpineMounts.RingAngles(n, false);
            var side = SpineMounts.RingAngles(n, true);
            for (int k = 0; k < n; k++)
            {
                Assert.That(Gap(spine[k], side[k]), Is.EqualTo(90).Within(1e-9), $"{n}: the side ring is the dorsal one rolled a quarter turn");
                if (n > 1)
                    Assert.That(Gap(spine[k], spine[(k + 1) % n]), Is.EqualTo(Math.Min(360.0 / n, 360 - 360.0 / n)).Within(1e-9), $"{n}: evenly spaced");
            }
            // Mirrored: the dorsal ring across the vertical plane (port for starboard), the side ring across the plan.
            foreach (var a in spine)
                Assert.That(spine.Any(b => Gap(b, 180 - a) < 1e-9), Is.True, $"{n}: {a}° has its mirror across the centreline");
            foreach (var a in side)
                Assert.That(side.Any(b => Gap(b, -a) < 1e-9), Is.True, $"{n}: {a}° has its mirror across the plan");
        }
    }

    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    public void SideMountedPanels_FromThree_StandInARing_EvenlyRoundTheHull(int count)
    {
        using var scope = _game.EnterScope();
        var design = Gunship(count);
        design.SetSideMountSlots(Panels(design).Select(p => p.SlotId).ToList(), Data);
        AssertRing(design, SpineMounts.RingAngles(count, side: true), side: true, $"{count} on a side");
        // A re-layout and Reset Pins keep the ring.
        design.Relayout(Data);
        AssertRing(design, SpineMounts.RingAngles(count, side: true), side: true, $"{count} on a side, laid out again");
    }

    [TestCase(1)]
    [TestCase(2)]
    public void OneOrTwoSideMountedPanels_StayOnThePlansSides(int count)
    {
        using var scope = _game.EnterScope();
        var design = Gunship(count);
        design.SetSideMountSlots(Panels(design).Select(p => p.SlotId).ToList(), Data);
        var panels = Panels(design);
        Assert.That(panels.Any(p => p.OnSpine), Is.False, "on the plan's sides");
        Assert.That(panels.Count(p => p.RectM.Centre.Y > 0), Is.EqualTo((count + 1) / 2), "port first");
        Assert.That(panels.Count(p => p.RectM.Centre.Y < 0), Is.EqualTo(count / 2), "then starboard");
        Assert.That(design.ValidateLayout(Data).Errors, Is.Empty, string.Join("\n", design.LayoutProblems(Data)));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    [TestCase(6)]
    public void DorsalVentralPanels_StandInARing_FromStraightUp_AndTheMountSwitchRollsIt(int count)
    {
        using var scope = _game.EnterScope();
        var design = Gunship(count);
        var panels = Panels(design);
        Assert.That(panels.All(p => p.SpineMounted), Is.True, "dorsal/ventral by default");
        AssertRing(design, SpineMounts.RingAngles(count, side: false), side: false, $"{count} dorsal/ventral");
        if (count == 2)
            Assert.That(panels.Select(p => p.Spine), Is.EquivalentTo(new[] { SpineMount.Dorsal, SpineMount.Ventral }), "a pair is a dorsal and a ventral panel, as before");

        // The mount switch on any one panel rolls the whole ring a quarter turn (to the sides, and back).
        Assert.That(ShipDesignLayout.MountOnSpine(design, panels[^1].SlotId, false, Data), Is.True);
        if (count >= SpineMounts.RingFrom)
            AssertRing(design, SpineMounts.RingAngles(count, side: true), side: true, $"{count} switched to the side");
        else
            Assert.That(Panels(design).Any(p => p.OnSpine), Is.False, $"{count} switched to the plan's sides");
        Assert.That(ShipDesignLayout.MountOnSpine(design, Panels(design)[0].SlotId, true, Data), Is.True);
        AssertRing(design, SpineMounts.RingAngles(count, side: false), side: false, $"{count} switched back");
    }

    [Test]
    public void ARingMovesAsOne_AndKeepsThroughASave()
    {
        using var scope = _game.EnterScope();
        var design = Gunship(3);
        design.SetSideMountSlots(Panels(design).Select(p => p.SlotId).ToList(), Data);
        var before = Panels(design);
        double x = before[0].RectM.Centre.X;
        // As the designer drags and drops it, snapping; not far, as a warp ring stands just aft of the panels.
        ShipDesignLayout.MoveSlot(design, before[1].SlotId, ShipDesignLayout.MirrorTwinOf(design.Layout!, before[1].SlotId), x - 0.2, 0);
        ShipDesignLayout.DropSlot(design, before[1].SlotId, Data, snap: true);
        design.RefreshLayout(Data);
        var moved = Panels(design);
        Assert.That(moved.All(p => Math.Abs(p.RectM.Centre.X - (x - 0.2)) < 1e-6 && p.Pinned), Is.True, "the whole ring moved and is pinned");
        AssertRing(design, SpineMounts.RingAngles(3, side: true), side: true, "after a drag");
        // The side mount goes with the save: the slots the designer sends as side-mounted.
        var sideMounted = design.Layout!.Slots.Where(s => s.ComponentDesignId == Panel && !s.SpineMounted).Select(s => s.SlotId).ToList();
        Assert.That(sideMounted, Has.Count.EqualTo(3));
        design.SetSideMountSlots(sideMounted, Data);
        AssertRing(design, SpineMounts.RingAngles(3, side: true), side: true, "after the save's mount list");
    }
    [Test]
    public void ASideRing_KeepsThroughAGameSave_AndARelayoutAfterIt()
    {
        // Its own game: this edits the faction's stored design, which the other tests clone.
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 503).Game;
        game.Settings.EnforceSingleThread = true;
        using var scope = game.EnterScope();
        if (!game.Factions[game.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var data = game.StartingGameData;
        var design = info.ShipDesigns.Values.Single(d => d.Name == "Sanctum Adroit Gunship");
        design.Components = design.Components.Select(c => c.design.UniqueID == Panel ? (c.design, 3) : c).ToList();
        design.Recalculate(info);
        design.GetOrCreateLayout(data);
        design.SetSideMountSlots(Panels(design).Select(p => p.SlotId).ToList(), data);
        var ring = Panels(design).Select(p => (p.SlotId, p.RadialDeg, p.SideRing, p.RectM, p.ZM)).OrderBy(p => p.SlotId).ToList();
        Assert.That(ring.All(p => p.SideRing), Is.True);

        var loaded = Game.Load(Game.Save(game));
        if (!loaded.Factions[loaded.LocalHumanFactionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var loadedDesign = factionInfoDB.ShipDesigns[design.UniqueID];
        var back = loadedDesign.Layout!.Slots.Where(s => s.ComponentDesignId == Panel).Select(p => (p.SlotId, p.RadialDeg, p.SideRing, p.RectM, p.ZM)).OrderBy(p => p.SlotId).ToList();
        Assert.That(back, Is.EqualTo(ring), "the saved layout keeps the ring");
        loadedDesign.Relayout(loaded.StartingGameData);
        Assert.That(loadedDesign.Layout!.Slots.Where(s => s.ComponentDesignId == Panel).All(p => p.SideRing && p.OnSpine), Is.True, "Auto-Layout after loading keeps the side ring");
    }
}
