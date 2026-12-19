using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// Armour-standoff-1219, lateral moulding (Jon: "the armor molding and slope look like they only affect the front to back, not the
/// side direction"): the 3D section comes in round the parts across the ship as the plan's sides do along it
/// (<see cref="ShipSceneBuilder.Mould"/>), at the style's side slope and moulding; port and starboard each to their own parts; the
/// loft, the poke-through check and the mount plates all read the moulded section.
/// </summary>
[TestFixture]
[NonParallelizable]
public class HullLateralMouldingTests
{
    FactionInfoDB _early = null!;
    ModDataStore _data = null!;

    [OneTimeSetUp]
    public void QuickstartEarlyTech()
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), "Pulsar4x.Scenario.EarlyTech");
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        Assert.That(created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var info), Is.True);
        _early = info!;
        _data = created.Value.game.StartingGameData;
    }

    /// <summary>The stock Starship with the hold and bay it had (as <see cref="HullMouldingTests"/>), laid out with <paramref name="overrides"/>.</summary>
    ShipDesign Starship(LayoutStyle? overrides = null)
    {
        var design = _early.ShipDesigns.Values.Single(d => d.Name == "Starship").Clone(_early);
        int at = design.Components.FindIndex(c => c.design.UniqueID == "default-design-fuel-tank-1000") + 1;
        design.Components.Insert(at, (_early.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        design.Components.Insert(at + 1, (_early.ComponentDesigns["default-design-shuttlebay-light-1"], 1));
        design.LayoutStyleOverrides = overrides;
        design.Recalculate(_early);
        design.Relayout(_data);
        return design;
    }

    static LayoutStyle Style(double moulding, double slope = 45, HullSectionShape section = HullSectionShape.Oval)
        => new() { Id = "starship", Scope = LayoutStyleScope.Design, HullMoulding = moulding, SideSlopeDeg = slope, CrossSection = section };

    const double Gap = 0.5, Armour = 0.01, Margin = Gap + Armour;

    /// <summary>A tall narrow core on the centreline and a low pod off to port beside it (3 to 5 m out), 10 m long.</summary>
    static ShipLayout CoreAndPod(HullEnds ends)
    {
        var core = new SlotPlacement { SlotId = "core", ComponentDesignId = "core", RectM = new RectM(0, 0, 10, 2), HeightM = 8, Side = SlotSide.Inside };
        var pod = new SlotPlacement { SlotId = "pod", ComponentDesignId = "pod", RectM = new RectM(0, 4, 10, 2), HeightM = 2, Side = SlotSide.Inside };
        var parts = new[] { core, pod }.Select(s => new HullPart(s.RectM, LayoutMountKind.Internal, LayoutFace.None)).ToList();
        var outline = HullContour.Outline(parts, Gap, Armour, 0.5, 0, ends);
        return new ShipLayout { StyleId = "test", Slots = new[] { core, pod }, ArmorOutlineM = outline, Ends = ends, SliceDepthM = 8 };
    }

    /// <summary><paramref name="layout"/>'s plain 3D hull (each station as wide as the plan, as tall as its parts) and that hull moulded.</summary>
    static (HullBody3D Plain, HullBody3D Moulded) Hulls(ShipLayout layout)
    {
        var outline = layout.ArmorOutlineM.Vertices.Select(v => new Vec2d(v.X, v.Y)).ToList();
        var live = layout.Slots.Select(s => s.SlotId).ToHashSet();
        var plain = ShipSceneBuilder.HullOf(outline, layout.SliceDepthM, ShipSceneBuilder.Tops(layout, live, Margin));
        return (plain, ShipSceneBuilder.Mould(plain, layout, live, new List<ModuleVolume3D>(), new HashSet<string>(), Margin, layout.Ends,
            new List<(double, double)>()));
    }

    /// <summary>How high the skin of <paramref name="ring"/> reaches at <paramref name="y"/> (the ring read with Y and Z swapped).</summary>
    static double TopAt((double Y, double Z)[] ring, double y) => HullSection.SideReach(ring.Select(p => (p.Z, p.Y)).ToArray(), y, 1);

    static HullEnds Ends(double moulding, double slope) => new(HullEndShape.Cut45, 0.5, HullEndShape.Cut45, 0.5, slope, 1 - moulding);

    [Test]
    public void AcrossTheShip_TheSkinHugsEachSide_ToItsOwnParts()
    {
        var (plain, moulded) = Hulls(CoreAndPod(Ends(1, 45)));
        Assert.That(moulded.Mould, Is.Not.Null);
        var ring = HullSection.Ring(moulded, 0);
        var plainRing = HullSection.Ring(plain, 0);
        // The plain section is as wide to starboard as to port (the pod's side); moulded, the starboard side comes in to the core.
        Assert.That(HullSection.SideReach(plainRing, 0, -1), Is.EqualTo(HullSection.SideReach(plainRing, 0, 1)).Within(1e-9));
        Assert.That(HullSection.SideReach(ring, 0, 1), Is.EqualTo(5 + Margin).Within(0.05), "to port: the pod and the armour round it");
        Assert.That(HullSection.SideReach(ring, 0, -1), Is.EqualTo(1 + Margin).Within(0.15), "to starboard: the core and the armour round it");
        Assert.That(TopAt(ring, 0), Is.EqualTo(4 + Margin).Within(0.05), "up: the core's top");
        // The plan's sides at the plan's level, port and starboard alike (2D/3D parity).
        Assert.That(HullSection.SideReach(ring, 0, 1), Is.EqualTo(BayDoorSpans.SideY(CoreAndPod(Ends(1, 45)).ArmorOutlineM, 0, 1)!.Value).Within(0.05));
    }

    [Test]
    public void AcrossTheShip_TheSkinFallsFromATallerPartAtTheSideSlope()
    {
        // Over the pod (4 m to port) the roof falls from the core's top: a long, shallow plane at 10 degrees, the pod's own top at 80.
        double TopOverPod(double slope) => TopAt(HullSection.Ring(Hulls(CoreAndPod(Ends(1, slope))).Moulded, 0), 4);
        double shallow = TopOverPod(10), mid = TopOverPod(45), steep = TopOverPod(80);
        Assert.That(shallow, Is.GreaterThan(mid + 0.3), "a shallow slope bridges the step");
        Assert.That(mid, Is.GreaterThan(steep + 0.2), "45 degrees falls between");
        Assert.That(steep, Is.EqualTo(1 + Margin).Within(0.35), "a steep slope hugs the pod");
        // Moulding 0 keeps the plain section: no mould at all.
        Assert.That(Hulls(CoreAndPod(Ends(0, 45))).Moulded.Mould, Is.Null);
    }

    [Test]
    public void AcrossTheShip_TheMouldingBridgesAShortGapBetweenTwoParts()
    {
        // A core and a pod each side of it, 4 m clear of it with the armour round both: hugged at moulding 1 (the skin dips between
        // them at a steep slope), bridged at the pods' height when the moulding's bridge (a third of the 15 m width at 0.75) is longer.
        var core = new SlotPlacement { SlotId = "core", ComponentDesignId = "core", RectM = new RectM(0, 0, 10, 2), HeightM = 8, Side = SlotSide.Inside };
        var port = new SlotPlacement { SlotId = "port", ComponentDesignId = "pod", RectM = new RectM(0, 6.5, 10, 1), HeightM = 2, Side = SlotSide.Inside };
        var starboard = port with { SlotId = "starboard", RectM = new RectM(0, -6.5, 10, 1) };
        ShipLayout Layout(double moulding)
        {
            var ends = Ends(moulding, 80);
            var slots = new[] { core, port, starboard };
            var outline = HullContour.Outline(slots.Select(s => new HullPart(s.RectM, LayoutMountKind.Internal, LayoutFace.None)).ToList(), Gap, Armour, 0.5, 0, ends);
            return new ShipLayout { StyleId = "test", Slots = slots, ArmorOutlineM = outline, Ends = ends, SliceDepthM = 8 };
        }
        double InTheGap(double moulding) => TopAt(HullSection.Ring(Hulls(Layout(moulding)).Moulded, 0), 3.75);
        double hugged = InTheGap(0.999), bridged = InTheGap(0.75);
        Assert.That(hugged, Is.LessThan(1.3), "hugged: the skin dips between the core and the pod");
        Assert.That(bridged, Is.GreaterThan(1 + Margin), "bridged at the pods' height (and a quarter of the way out to the plain section)");
    }

    [Test]
    public void TheStarship_MouldedAcross_KeepsEveryPartInside_InEverySectionAndSlope()
    {
        foreach (double slope in new double[] { ResolvedLayoutStyle.MinSideSlopeDeg, 45, ResolvedLayoutStyle.MaxSideSlopeDeg })
            foreach (var section in new[] { HullSectionShape.Oval, HullSectionShape.Chamfered, HullSectionShape.Blocky })
                foreach (double moulding in new[] { 0.8, 1.0 })
                {
                    string label = $"slope {slope}, {section}, moulding {moulding}";
                    var design = Starship(Style(moulding, slope, section));
                    var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
                    var hull = scene.Hull!;
                    Assert.That(hull.Mould, Is.Not.Null, label);
                    Assert.That(hull.Mould!.SelectMany(f => f).Any(f => f < 0.95), Is.True, $"{label}: the section comes in somewhere");
                    Assert.That(hull.Mould!.SelectMany(f => f).All(f => f > 0 && f <= 1), Is.True, $"{label}: never past the plain section");
                    var inside = design.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
                    Assert.That(HullPokeThrough.Measure(scene, inside).Select(p => $"{p.SlotId} {p.DepthM:0.00} m"), Is.Empty, label);
                    // The loft is drawn at the moulded section: its hull vertices lie on the rings poke-through measures against (a bay
                    // door's edge on a plain station lies on the curve, just out from the ring's side there: under 1%). A pointed station
                    // (no width or height: the nose's tip) has no inside to measure.
                    var model = DesignModel3D.From(scene);
                    var points = hull.Stations.Where(st => st.HalfWidthM < 1e-6 || st.HalfHeightM < 1e-6).Select(st => st.XM).ToList();
                    foreach (var v in model.Plates.Where(p => p.Name == "hull").SelectMany(p => new[] { p.A, p.B, p.C }).Distinct().Select(i => model.Vertices[i])
                                 .Where(v => !points.Any(x => Math.Abs(x - v.X) < 1e-9)))
                    {
                        Assert.That(HullPokeThrough.Outside(hull, new Vec3d(v.X, v.Y * 0.99, v.Z * 0.99)), Is.EqualTo(0).Within(1e-6), $"{label}: a loft vertex outside the hull");
                        if (Math.Abs(v.Y) + Math.Abs(v.Z) > 0.1)
                            Assert.That(HullPokeThrough.Outside(hull, new Vec3d(v.X, v.Y * 1.01, v.Z * 1.01)), Is.GreaterThan(0), $"{label}: a loft vertex inside the hull");
                    }
                }
    }

    [Test]
    public void TheStarship_MouldedAcross_KeepsItsBayDoorsOnThePlainSection_AndStillHasNoRidge()
    {
        var design = Starship(Style(1));
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        var hull = scene.Hull!;
        Assert.That(hull.Openings, Is.Not.Null.And.Not.Empty);
        // A part with bay doors keeps the plain section its doors were fitted to.
        foreach (var o in hull.Openings!)
        {
            var slot = design.Layout!.Find(o.SlotId)!;
            for (int i = 0; i < hull.Stations.Count; i++)
                if (hull.Stations[i].XM >= slot.RectM.MinX - 1e-6 && hull.Stations[i].XM <= slot.RectM.MaxX + 1e-6)
                    Assert.That(hull.Mould![i], Is.All.EqualTo(1.0), $"station {hull.Stations[i].XM:0.00} over {o.SlotId}");
        }
        // Along the ship the moulded skin falls from one station to the next no faster than the side slope (no ridge where it meets them).
        double slope = design.Layout!.Ends.SideSlope;
        for (int i = 1; i < hull.Stations.Count; i++)
        {
            double dx = hull.Stations[i].XM - hull.Stations[i - 1].XM;
            for (int k = 0; k < ShipSceneBuilder.MouldSides; k++)
            {
                double angle = 2 * Math.PI * k / ShipSceneBuilder.MouldSides;
                double Reach(int s) { var (y, z) = HullSection.Point(hull, s, angle); return Math.Sqrt(y * y + z * z); }
                bool moulded = hull.Mould![i].Any(f => f < 1) || hull.Mould[i - 1].Any(f => f < 1);
                if (moulded)
                    Assert.That(Math.Abs(Reach(i) - Reach(i - 1)), Is.LessThanOrEqualTo(Math.Max(slope * dx, Math.Abs(PlainReach(hull, i, angle) - PlainReach(hull, i - 1, angle))) + 1e-3),
                        $"stations {hull.Stations[i - 1].XM:0.00} to {hull.Stations[i].XM:0.00} at {angle * 180 / Math.PI:0}°");
            }
        }
    }

    static double PlainReach(HullBody3D hull, int station, double angle)
    {
        var (u, v) = HullSection.Unit(hull, angle);
        var s = hull.Stations[station];
        return Math.Sqrt(s.HalfWidthM * u * s.HalfWidthM * u + s.HalfHeightM * v * s.HalfHeightM * v);
    }

    [Test]
    public void AMountPlate_ReachesInToTheMouldedSkin()
    {
        // A hull 3 m across, moulded in to 60% to port: a part standing 3.2 to 4 m out to port is seated on the moulded skin, not on
        // the plain one it would float off.
        var stations = new[] { new HullStation(-5, 3, 3), new HullStation(5, 3, 3) };
        var plain = new HullBody3D(10, 6, 6, stations);
        int n = ShipSceneBuilder.MouldSides;
        var factors = Enumerable.Range(0, n).Select(k => Math.Cos(2 * Math.PI * k / n) > 0.5 ? 0.6 : 1.0).ToArray();
        var moulded = plain with { Mould = new[] { factors, factors } };
        var min = new Vec3d(-1, 3.2, -0.3);
        var max = new Vec3d(1, 4, 0.3);
        var plainPlate = DesignModel3D.MountPlate(plain, min, max, "armour");
        var plate = DesignModel3D.MountPlate(moulded, min, max, "armour");
        Assert.That(plainPlate, Is.Not.Null);
        Assert.That(plate, Is.Not.Null);
        double Inner(ReplaySolid3D p) => p.Solid.CenterM.Y - p.Solid.WidthM / 2;
        double skin = Math.Min(HullSection.SideReach(HullSection.Ring(moulded, 0), min.Z, 1), HullSection.SideReach(HullSection.Ring(moulded, 0), max.Z, 1));
        Assert.That(skin, Is.LessThan(2.0), "the moulded skin stands well in from the plain one");
        Assert.That(Inner(plate!), Is.LessThanOrEqualTo(skin).And.GreaterThan(skin - 0.1), "the plate reaches just under the moulded skin");
        Assert.That(Inner(plate!), Is.LessThan(Inner(plainPlate!) - 0.5), "further in than on the plain hull");
    }
}
