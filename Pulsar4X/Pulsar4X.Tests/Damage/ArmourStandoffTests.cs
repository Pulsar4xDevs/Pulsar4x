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
/// Armour-standoff-1219: the layout style's armour standoff (<see cref="LayoutStyle.ArmorStandoffM"/>) stands the armour that much
/// further off the internal parts, on top of the bulkhead gap: in the plan, the 3D hull, the armour's mass and area, the bay doors,
/// the parts mounted on the hull and the checks. 0 (the default) is the armour where it always was.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ArmourStandoffTests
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

    /// <summary>The stock Starship with the hold and bay it had (as <see cref="HullMouldingTests"/>), its armour standoff
    /// <paramref name="standoffM"/> (null: inherited).</summary>
    ShipDesign Starship(double? standoffM)
    {
        var design = ArmouredStarshipFixture.Create(_early);
        int at = design.Components.FindIndex(c => c.design.UniqueID == "default-design-fuel-tank-1000") + 1;
        design.Components.Insert(at, (_early.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        design.Components.Insert(at + 1, (_early.ComponentDesigns["default-design-shuttlebay-light-1"], 1));
        design.LayoutStyleOverrides = standoffM == null ? null : new LayoutStyle { Id = "starship", Scope = LayoutStyleScope.Design, ArmorStandoffM = standoffM };
        design.Recalculate(_early);
        design.Relayout(_data);
        return design;
    }

    static double Perimeter(Polygon2 outline)
    {
        var v = outline.Vertices;
        return Enumerable.Range(0, v.Count).Sum(i => (v[(i + 1) % v.Count] - v[i]).Length);
    }

    static double ArmourMassKg(ShipScene scene) => scene.Slices.SelectMany(s => s.Blocks).Where(b => b.Contents == BlockContents.Armor).Sum(b => b.MassKg);

    static double HullAreaM2(ShipScene scene)
    {
        var model = DesignModel3D.From(scene);
        double area = 0;
        foreach (var p in model.Plates.Where(p => p.Name == "hull"))
        {
            var a = model.Vertices[p.A];
            var b = model.Vertices[p.B];
            var c = model.Vertices[p.C];
            var u = new Vec3d(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            var w = new Vec3d(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
            double nx = u.Y * w.Z - u.Z * w.Y, ny = u.Z * w.X - u.X * w.Z, nz = u.X * w.Y - u.Y * w.X;
            area += Math.Sqrt(nx * nx + ny * ny + nz * nz) / 2;
        }
        return area;
    }

    [Test]
    public void TheDefault_IsNoStandoff_TheOldClearance_AndTheStyleChecksItsRange()
    {
        var d = ResolvedLayoutStyle.Defaults;
        Assert.That(d.ArmorStandoffM, Is.EqualTo(0));
        Assert.That(d.ArmorClearanceM, Is.EqualTo(d.BulkheadGapM));
        Assert.That(LayoutStyle.Resolve(LayoutStylePresets.BalancedWarship).ArmorStandoffM, Is.EqualTo(0), "a preset that does not set it: none");
        Assert.That(d.Problems(), Is.Empty);
        Assert.That((d with { ArmorStandoffM = -0.1 }).Problems(), Has.Some.Contains("ArmorStandoffM"));
        Assert.That((d with { ArmorStandoffM = ResolvedLayoutStyle.MaxArmorStandoffM + 0.1 }).Problems(), Has.Some.Contains("ArmorStandoffM"));
        Assert.That((d with { ArmorStandoffM = ResolvedLayoutStyle.MaxArmorStandoffM }).Problems(), Is.Empty);
        Assert.That((d with { BulkheadGapM = 0.3, ArmorStandoffM = 0.7 }).ArmorClearanceM, Is.EqualTo(1.0).Within(1e-12), "added to the bulkhead gap");
        // A design override of it alone is an override; it falls back to the faction's.
        var over = new LayoutStyle { Id = "x", Scope = LayoutStyleScope.Design, ArmorStandoffM = 1.5 };
        Assert.That(over.IsEmpty, Is.False);
        Assert.That(LayoutStyle.Resolve(LayoutStyle.From(d, "house", null) with { ArmorStandoffM = 0.4 }, over).ArmorStandoffM, Is.EqualTo(1.5));
        Assert.That(LayoutStyle.Resolve(LayoutStyle.From(d, "house", null) with { ArmorStandoffM = 0.4 }, new LayoutStyle { Id = "x", Scope = LayoutStyleScope.Design }).ArmorStandoffM,
            Is.EqualTo(0.4));
    }

    [Test]
    public void AStandoffOfNothing_LeavesTheShipAsItWas()
    {
        var inherited = Starship(null);
        var zero = Starship(0);
        Assert.That(zero.Layout!.ArmorOutlineM, Is.EqualTo(inherited.Layout!.ArmorOutlineM));
        Assert.That(ShipSceneBuilder.BuildForDesign(zero, _data)!.Hull!.Stations, Is.EqualTo(ShipSceneBuilder.BuildForDesign(inherited, _data)!.Hull!.Stations));
    }

    [Test]
    public void TheStandoff_StandsThePlanArmourOffTheParts_AndItGrows()
    {
        const double standoff = 1.0;
        var plain = Starship(null);
        var spaced = Starship(standoff);
        double clearance = ResolvedLayoutStyle.Defaults.BulkheadGapM + standoff;
        var inputs = ShipDesignLayout.SlotInputs(spaced, _data).ToDictionary(i => i.SlotId);
        var outline = spaced.Layout!.ArmorOutlineM;
        foreach (var slot in spaced.Layout.Slots.Where(s => LayoutRules.ClassifyKind(inputs[s.SlotId]) == LayoutMountKind.Internal))
        {
            Assert.That(slot.Side, Is.EqualTo(SlotSide.Inside), slot.SlotId);
            foreach (var corner in slot.RectM.Corners())
                Assert.That(outline.SignedDistanceInside(corner), Is.GreaterThanOrEqualTo(clearance - 1e-6), $"{slot.SlotId}: the gap and the standoff to the armour");
        }
        Assert.That(outline.Area, Is.GreaterThan(plain.Layout!.ArmorOutlineM.Area));
        // Round the internals the armour stands out by the standoff each side: its perimeter grows by about 2π times it, or more.
        Assert.That(Perimeter(outline) - Perimeter(plain.Layout.ArmorOutlineM), Is.GreaterThan(4 * standoff));
        var validation = spaced.ValidateLayout(_data);
        var before = plain.ValidateLayout(_data).Errors.Concat(plain.ValidateLayout(_data).Warnings).Select(i => i.Code).ToHashSet();
        Assert.That(validation.Errors.Concat(validation.Warnings).Select(i => i.Code).Where(c => !before.Contains(c)), Is.Empty, "no new layout issues");
    }

    [Test]
    public void TheStandoff_StandsThe3DHullOffTheParts_AndTheArmourWeighsMore()
    {
        const double standoff = 1.0;
        var plain = Starship(null);
        var spaced = Starship(standoff);
        var plainScene = ShipSceneBuilder.BuildForDesign(plain, _data)!;
        var scene = ShipSceneBuilder.BuildForDesign(spaced, _data)!;
        var hull = scene.Hull!;
        Assert.That(hull.Stations.Max(s => s.HalfHeightM), Is.GreaterThan(plainScene.Hull!.Stations.Max(s => s.HalfHeightM) + 0.9 * standoff));
        Assert.That(ArmourMassKg(scene), Is.GreaterThan(ArmourMassKg(plainScene) * 1.05), "the armour's mass grows with its perimeter");
        Assert.That(HullAreaM2(scene), Is.GreaterThan(HullAreaM2(plainScene) * 1.05), "the 3D hull's skin grows");
        // Overlap audit M3: the design's own armour mass follows the layout skin, so the standoff costs mass too.
        Assert.That(spaced.ArmorMassKg, Is.GreaterThan(plain.ArmorMassKg * 1.05), "the design's armour mass grows with the standoff");

        // Every part inside stays inside, the gap and the standoff (most of it) round it out from the axis.
        var inside = spaced.Layout!.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
        Assert.That(HullPokeThrough.Measure(scene, inside), Is.Empty);
        double clearance = ResolvedLayoutStyle.Defaults.BulkheadGapM + standoff;
        foreach (var v in scene.Geometry3D!.Modules.Where(m => inside.Contains(m.SlotId) && m.Solid != null && m.ZoneId is not ("warp-ring" or "warp-spoke" or "strut")))
            foreach (var p in HullPokeThrough.Points(v.Solid!))
            {
                double r = Math.Sqrt(p.Y * p.Y + p.Z * p.Z);
                if (r < 1e-9)
                    continue;
                double push = (r + 0.9 * clearance) / r;
                Assert.That(HullPokeThrough.Outside(hull, new Vec3d(p.X, p.Y * push, p.Z * push)), Is.LessThanOrEqualTo(HullPokeThrough.ToleranceM),
                    $"{v.SlotId} {v.ZoneId} at {p.X:0.00}, {p.Y:0.00}, {p.Z:0.00}: the standoff round it inside the skin");
            }
    }

    [Test]
    public void WithAStandoff_TheBayDoorsStillOpen_OnTheSkin_AndTheMountsSitOnIt()
    {
        const double standoff = 1.0;
        var plain = Starship(null);
        var spaced = Starship(standoff);
        var clearance = ShipDesignLayout.StyleFor(spaced).ArmorClearanceM;
        var doors = BayDoorSpans.Of(spaced.Layout!, ShipDesignLayout.SlotInputs(spaced, _data), clearance);
        var plainDoors = BayDoorSpans.Of(plain.Layout!, ShipDesignLayout.SlotInputs(plain, _data), ShipDesignLayout.StyleFor(plain).ArmorClearanceM);
        Assert.That(plainDoors, Is.Not.Empty);
        Assert.That(doors.Select(d => d.ZoneId), Is.EqualTo(plainDoors.Select(d => d.ZoneId)), "the same doors open through the armour");
        foreach (var d in doors)
            Assert.That(d.ArmourY - d.DoorY, Is.GreaterThanOrEqualTo(clearance - 1e-6).And.LessThanOrEqualTo(clearance + BayDoorSpans.ReachM),
                $"{d.ZoneId}: the armour the gap and the standoff out from the door");
        var scene = ShipSceneBuilder.BuildForDesign(spaced, _data)!;
        var hull = scene.Hull!;
        Assert.That(hull.Openings, Has.Count.EqualTo(doors.Count));
        // Each opening's edges lie on the skin there (the section the doors were fitted to).
        foreach (var o in hull.Openings!)
        {
            double x = (o.MinXM + o.MaxXM) / 2;
            foreach (var edge in new[] { o.Lower, o.Upper })
                Assert.That(HullPokeThrough.Outside(hull, new Vec3d(x, edge.X, edge.Y)), Is.LessThanOrEqualTo(HullPokeThrough.ToleranceM), $"{o.ZoneId}: its edge in the hull");
        }
        // The spine panels stand the style's external standoff off the 3D hull as built, which the armour standoff has moved out.
        double external = ShipDesignLayout.StyleFor(spaced).ApplyTo(LayoutSettings.Default).ExternalStandoffM;
        var spine = spaced.Layout!.Slots.Where(s => s.OnSpine).ToList();
        Assert.That(spine, Is.Not.Empty);
        var plainSpine = plain.Layout!.Slots.Where(s => s.OnSpine).ToDictionary(s => s.SlotId);
        foreach (var slot in spine)
        {
            int sign = slot.Spine == SpineMount.Ventral ? -1 : 1;
            var solids = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.Solid != null).ToList();
            double root = sign > 0 ? solids.Min(m => m.CenterM.Z - m.HalfExtentsM.Z) : -solids.Max(m => m.CenterM.Z + m.HalfExtentsM.Z);
            double top = ShipSceneBuilder.HullTopAt(hull, slot.RectM.MinX, slot.RectM.MaxX, sign);
            Assert.That(root - top, Is.EqualTo(external + SpineMounts.ClearanceM).Within(0.05), $"{slot.SlotId}: its root just off the hull");
            Assert.That(Math.Abs(slot.ZM), Is.GreaterThan(Math.Abs(plainSpine[slot.SlotId].ZM) + 0.5 * standoff), $"{slot.SlotId}: further out than without the standoff");
        }
        // A part mounted on the hull has its plate reaching in to the skin: not floating off it.
        var model = DesignModel3D.From(scene);
        var mounts = scene.Modules!.Where(m => m.Mount is ModuleMount.Surface or ModuleMount.Straddle).Select(m => m.SlotId).ToHashSet();
        int checkedPlates = 0;
        foreach (var module in model.Modules.Where(m => mounts.Contains(m.SlotId)))
        {
            var plates = (module.Solids ?? Array.Empty<ReplaySolid3D>()).Where(s => s.MaterialKey == model.Plates.FirstOrDefault()?.MaterialKey && s.Solid.Form == SolidForm.Cuboid).ToList();
            foreach (var plate in plates)
            {
                var c = plate.Solid.CenterM;
                double l = plate.Solid.LengthM / 2, w = plate.Solid.WidthM / 2;
                // The end of the plate nearer the hull lies in it: across the ship on the side, along it off the nose or stern.
                bool end = c.X + l > hull.Stations[^1].XM + 1e-6 || c.X - l < hull.Stations[0].XM - 1e-6;
                double atX = c.X;
                if (plate.Solid.ZoneId == ShipPartFigures.MountPlate)
                {
                    // A side part near the nose may reach past the hull's end: its plate still runs across the ship.
                    var own = scene.Geometry3D!.Modules.Where(m => m.SlotId == module.SlotId).ToList();
                    if (own.Count > 0)
                    {
                        double minX = own.Min(m => m.CenterM.X - m.HalfExtentsM.X), maxX = own.Max(m => m.CenterM.X + m.HalfExtentsM.X);
                        end = minX >= hull.Stations[^1].XM - 1e-6 || maxX <= hull.Stations[0].XM + 1e-6;
                        if (!end)
                        {
                            double lo = Math.Max(c.X - l, hull.Stations[0].XM), hi = Math.Min(c.X + l, hull.Stations[^1].XM);
                            if (lo <= hi)
                                atX = Math.Clamp(c.X, lo, hi);
                        }
                    }
                }
                var inner = end
                    ? new Vec3d(c.X - Math.Sign(c.X - (hull.Stations[0].XM + hull.Stations[^1].XM) / 2) * l, c.Y, c.Z)
                    : new Vec3d(atX, c.Y - Math.Sign(c.Y) * w, c.Z);
                double outside = HullPokeThrough.Outside(hull, inner);
                if (!end && (c.X > hull.Stations[^1].XM || c.X < hull.Stations[0].XM))
                {
                    // Its middle is past the pointed end: any part of the inner edge that meets the hull joins it there.
                    double lo = Math.Max(c.X - l, hull.Stations[0].XM), hi = Math.Min(c.X + l, hull.Stations[^1].XM);
                    if (lo <= hi)
                        for (int k = 0; k <= 20; k++)
                            outside = Math.Min(outside, HullPokeThrough.Outside(hull, new Vec3d(lo + (hi - lo) * k / 20.0, inner.Y, inner.Z)));
                }
                Assert.That(outside, Is.LessThanOrEqualTo(HullPokeThrough.ToleranceM), $"{module.SlotId}: its plate reaches the skin");
                checkedPlates++;
            }
        }
        Assert.That(checkedPlates, Is.GreaterThan(0), "the Starship has parts mounted on its hull");
    }
}
