using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests.Layout;

/// <summary>
/// Job bay-doors-1218: shuttlebay and cargo hold doors in the armour. They cut the skin over their span whatever the edges
/// there (straight, slanted, curved), in the ship designer's plan outline and its 3D hull skin; in the damage scene the closed door is
/// plates of its own there, as thick as the armour round it (item 75); a bay with doors is a lozenge seen front-on, its doors sloping with the oval hull and meeting the armour; cargo holds
/// that meet the hull get doors; nothing through or outside the armour stands over a door; and the Early Tech Starship with a
/// shuttlebay added wraps it without poke-through. On the Warp Tech start's Freighter and the Early Tech start's Starship.
/// </summary>
[TestFixture]
[NonParallelizable]
public class BayDoorsDesignerTests
{
    FactionInfoDB _warp = null!, _early = null!;
    ModDataStore _warpData = null!, _earlyData = null!;

    static (FactionInfoDB Info, ModDataStore Data) Quickstart(string scenario)
    {
        ModsState.RefreshModsList("Data");
        var mods = ModsState.AvailableMods;
        var paths = new[] { mods.Single(m => m.Mod.ModName == "Pulsar4x").Path }.ToList();
        var store = GameLifecycle.LoadModStore(paths, mods.Select(m => m.Path), scenario);
        var created = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345));
        Assert.That(created, Is.Not.Null);
        created!.Value.game.Settings.EnforceSingleThread = true;
        if (!created.Value.faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        return (factionInfoDB, created.Value.game.StartingGameData);
    }

    [OneTimeSetUp]
    public void QuickstartBoth()
    {
        (_warp, _warpData) = Quickstart("Pulsar4x.Scenario.WarpTechStart");
        (_early, _earlyData) = Quickstart("Pulsar4x.Scenario.EarlyTech");
    }

    ShipDesign Freighter()
    {
        var design = _warp.ShipDesigns.Values.Single(d => d.Name == "Freighter").Clone(_warp);
        design.Recalculate(_warp);
        design.GetOrCreateLayout(_warpData);
        return design;
    }

    ShipDesign Starship(bool withShuttlebay)
    {
        var design = ArmouredStarshipFixture.Create(_early);
        // Early Tech tutorial 1219: the stock Starship starts with no hold or bay (the player designs them in). These tests fit the
        // 1000 m³ hold it had, and the stock 1 Light bay when asked, where they were: after the fuel tank.
        int at = design.Components.FindIndex(c => c.design.UniqueID == "default-design-fuel-tank-1000") + 1;
        design.Components.Insert(at, (_early.ComponentDesigns["default-design-cargo-hold-1t"], 1));
        if (withShuttlebay)
            design.Components.Insert(at + 1, (_early.ComponentDesigns["default-design-shuttlebay-light-1"], 1));
        design.Recalculate(_early);
        design.GetOrCreateLayout(_earlyData);
        return design;
    }

    static List<BayDoorSpan> Doors(ShipDesign design, ModDataStore data, ShipLayout? layout = null)
        => BayDoorSpans.Of(layout ?? design.Layout!, ShipDesignLayout.SlotInputs(design, data), ShipDesignLayout.StyleFor(design).BulkheadGapM);

    static SlotPlacement Slot(ShipDesign design, string part)
        => design.Layout!.Slots.First(s => s.ComponentDesignId.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>How much of <paramref name="outline"/> lies over the doors' spans on their sides, metres (each edge clipped to the span).</summary>
    static double LengthOverDoors(Polygon2 outline, IReadOnlyList<BayDoorSpan> doors)
    {
        double sum = 0;
        var v = outline.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            if (Math.Abs(q.X - p.X) < 1e-9)
                continue;
            foreach (var d in doors.Where(d => d.Side * p.Y >= -1e-9 && d.Side * q.Y >= -1e-9 && (Math.Abs(p.Y) > 1e-9 || Math.Abs(q.Y) > 1e-9)))
            {
                double lo = Math.Max(Math.Min(p.X, q.X), d.MinX), hi = Math.Min(Math.Max(p.X, q.X), d.MaxX);
                if (hi > lo)
                    sum += (q - p).Length * (hi - lo) / Math.Abs(q.X - p.X);
            }
        }
        return sum;
    }

    static double Perimeter(Polygon2 outline)
        => Enumerable.Range(0, outline.Vertices.Count).Sum(i => (outline.Vertices[(i + 1) % outline.Vertices.Count] - outline.Vertices[i]).Length);

    /// <summary>
    /// Each closed door is plates of its own in the plan and in 3D: those over its span on its side start and end at its ends, line it
    /// whole, and are of the side armour's thickness and material.
    /// </summary>
    static void AssertClosedDoorsAreArmour(ShipDesign design, ShipScene scene, IReadOnlyList<BayDoorSpan> doors, ModDataStore data)
    {
        double t = design.Armor.thickness / 1000.0;
        string material = scene.Materials.Single(m => m.Key.StartsWith(DamageMaterials.ArmorKeyPrefix, StringComparison.Ordinal)).Key;
        var blocks = scene.Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor).ToDictionary(b => b.SlotId);
        foreach (var d in doors)
        {
            bool OverIt(double y, double x0, double x1) => d.Side * y > 0 && Math.Min(x0, x1) < d.MaxX - 1e-6 && Math.Max(x0, x1) > d.MinX + 1e-6;
            void Lines(IEnumerable<(string? Id, double From, double To)> plates, string where)
            {
                double at = d.MinX;
                foreach (var (id, from, to) in plates.OrderBy(p => p.From))
                {
                    Assert.That(from, Is.EqualTo(at).Within(1e-6), $"{id} on {d.SlotId} {d.ZoneId} {where}");
                    at = to;
                }
                Assert.That(at, Is.EqualTo(d.MaxX).Within(1e-6), $"{d.SlotId} {d.ZoneId} {where}");
            }
            var plan = ShipArmorBreaches.Plates(design.Layout!.ArmorOutlineM, Doors(design, data))
                .Where(p => OverIt(p.Y0 + p.Y1, p.X0, p.X1)).ToList();
            Lines(plan.Select(p => ((string?)p.Id, Math.Min(p.X0, p.X1), Math.Max(p.X0, p.X1))), "in the plan");
            foreach (var p in plan)
                Assert.That((blocks[p.Id].ThicknessM, blocks[p.Id].MaterialKey), Is.EqualTo((t, material)), p.Id);
            var solid = scene.Geometry3D!.Plates.Where(p => p.Zone is not (HullZone.Dorsal or HullZone.Ventral)
                && OverIt(p.VerticesM.Sum(v => v.Y), p.VerticesM.Min(v => v.X), p.VerticesM.Max(v => v.X))).ToList();
            Lines(solid.Select(p => (p.SlotId, p.VerticesM.Min(v => v.X), p.VerticesM.Max(v => v.X))), "in 3D");
            foreach (var p in solid)
                Assert.That((p.ThicknessM, p.MaterialKey), Is.EqualTo((t, material)), p.SlotId);
        }
    }

    /// <summary>Items 1 and 2: the Freighter's shuttlebay and cargo hold each have a door each side; closed, each is armour of its own in the plan and in 3D, and the whole weighs its outline.</summary>
    [Test]
    public void Freighter_BayAndCargoHold_HaveADoorEachSide_ArmourWhenClosed()
    {
        var design = Freighter();
        var doors = Doors(design, _warpData);
        foreach (string part in new[] { "shuttlebay", "cargo-hold" })
        {
            var slot = Slot(design, part);
            var own = doors.Where(d => d.SlotId == slot.SlotId).ToList();
            // Shuttlebay rework 1219: the 6 Standard bay has a door per shuttle column (2) each side; the hold one hatch each side.
            Assert.That(own.Count(d => d.Side > 0), Is.EqualTo(part == "shuttlebay" ? 2 : 1), part + ": doors to port");
            Assert.That(own.Count(d => d.Side < 0), Is.EqualTo(part == "shuttlebay" ? 2 : 1), part + ": doors to starboard");
        }
        var scene = ShipSceneBuilder.BuildForDesign(design, _warpData)!;
        AssertClosedDoorsAreArmour(design, scene, doors, _warpData);
        var outline = design.Layout!.ArmorOutlineM;
        double t = design.Armor.thickness / 1000.0;
        var armour = scene.Materials.Single(m => m.Key.StartsWith(DamageMaterials.ArmorKeyPrefix, StringComparison.Ordinal));
        double mass = scene.Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor).Sum(b => b.MassKg);
        Assert.That(mass, Is.EqualTo(Perimeter(outline) * t * scene.Slices[0].DepthM * armour.DensityKgM3)
            .Within(1e-6 * mass), "the armour weighs its outline once, the closed doors a part of it");
    }

    /// <summary>
    /// Item 1: a door is cut cleanly into curved and slanted armour, not only a straight edge: the Freighter's outline beside its shuttlebay
    /// bowed out (many short edges) to port and slanted to starboard; each closed door lined from end to end, the whole weighing what it should.
    /// </summary>
    [Test]
    public void ADoor_InCurvedAndSlantedArmour_IsArmour()
    {
        var design = Freighter();
        var bay = Slot(design, "shuttlebay");
        var straight = Doors(design, _warpData).Where(d => d.SlotId == bay.SlotId).ToList();
        double minX = straight.Min(d => d.MinX) - 0.5, maxX = straight.Max(d => d.MaxX) + 0.5;
        double y = straight[0].ArmourY;
        var bent = new List<Vec2>();
        var v = design.Layout!.ArmorOutlineM.Vertices;
        for (int i = 0; i < v.Count; i++)
        {
            var p = v[i];
            var q = v[(i + 1) % v.Count];
            bent.Add(p);
            bool port = Math.Abs(p.Y - y) < 1e-9 && Math.Abs(q.Y - y) < 1e-9 && p.X > maxX && q.X < minX;
            bool starboard = Math.Abs(p.Y + y) < 1e-9 && Math.Abs(q.Y + y) < 1e-9 && p.X < minX && q.X > maxX;
            if (port)
            {
                // Fore to aft along the port side: a gentle bow outward, 16 short edges.
                for (int k = 0; k <= 16; k++)
                {
                    double x = maxX - (maxX - minX) * k / 16;
                    bent.Add(new Vec2(x, y + 0.3 * Math.Sin(Math.PI * k / 16)));
                }
            }
            else if (starboard)
            {
                // Aft to fore along the starboard side: one long slant out and back.
                bent.Add(new Vec2(minX, -y));
                bent.Add(new Vec2(maxX, -y - 0.4));
            }
        }
        Assert.That(bent.Count, Is.GreaterThan(v.Count + 10), "the outline beside the bay was bent");
        design.Layout = design.Layout with { ArmorOutlineM = new Polygon2(bent) };

        var doors = Doors(design, _warpData).Where(d => d.SlotId == bay.SlotId).ToList();
        Assert.That(doors.Select(d => d.Side).Distinct(), Is.EquivalentTo(new[] { 1, -1 }), "the doors still open through the bent armour");
        var outline = design.Layout.ArmorOutlineM;
        foreach (var d in doors)
        {
            int besideIt = Enumerable.Range(0, outline.Vertices.Count).Count(i =>
            {
                var p = outline.Vertices[i];
                var q = outline.Vertices[(i + 1) % outline.Vertices.Count];
                return d.Side * p.Y > 0 && Math.Max(p.X, q.X) > d.MinX && Math.Min(p.X, q.X) < d.MaxX && Math.Abs(p.Y - q.Y) > 1e-6;
            });
            Assert.That(besideIt, Is.GreaterThan(0), "a curved or slanted edge beside the door on side " + d.Side);
        }
        var scene = ShipSceneBuilder.BuildForDesign(design, _warpData)!;
        var all = Doors(design, _warpData);
        AssertClosedDoorsAreArmour(design, scene, all, _warpData);
        double t = design.Armor.thickness / 1000.0;
        var armour = scene.Materials.Single(m => m.Key.StartsWith(DamageMaterials.ArmorKeyPrefix, StringComparison.Ordinal));
        double mass = scene.Slices[0].Blocks.Where(b => b.Contents == BlockContents.Armor).Sum(b => b.MassKg);
        Assert.That(mass, Is.EqualTo(Perimeter(outline) * t * scene.Slices[0].DepthM * armour.DensityKgM3)
            .Within(1e-6 * mass));
    }

    /// <summary>
    /// Item 1: a bay with doors is a lozenge seen front-on: its hull's section six-sided, pointed at mid-height to port and
    /// starboard, flat top and bottom narrower; its doors the bands of those sloping sides, the door's outer point at its plan face;
    /// the hull's skin at the door the plan armour's outer face (the door meets the armour), every corner of the bay inside the hull.
    /// </summary>
    [TestCase("Freighter", "shuttlebay")]
    [TestCase("Starship+bay", "shuttlebay")]
    public void ABayWithDoors_IsALozengeFrontOn_ItsDoorsMeetingTheArmour(string ship, string part)
    {
        var design = ship == "Freighter" ? Freighter() : Starship(ship.EndsWith("+bay"));
        var data = ship == "Freighter" ? _warpData : _earlyData;
        var slot = Slot(design, part);
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var solids = scene.Geometry3D!.Modules.Where(m => m.SlotId == slot.SlotId && m.Solid != null).ToList();
        var hullZone = solids.First(m => m.ZoneId is "hangar" or "wall").Solid!;
        var section = hullZone.Section;
        Assert.That(section, Is.Not.Null.And.Count.EqualTo(6), "the bay's hull is six-sided seen front-on");
        double half = slot.RectM.Width / 2;
        Assert.That(section!.Max(p => p.X), Is.EqualTo(half).Within(1e-6), "its point to port is as wide as the plan");
        Assert.That(section!.Where(p => Math.Abs(p.X - half) < 1e-6).All(p => Math.Abs(p.Y) < 1e-6), Is.True, "the point is at mid-height");
        double top = section!.Max(p => p.Y);
        var flat = section!.Where(p => Math.Abs(p.Y - top) < 1e-6).ToList();
        Assert.That(flat, Has.Count.EqualTo(2), "a flat top");
        Assert.That(flat.Max(p => Math.Abs(p.X)), Is.LessThan(0.65 * half).And.GreaterThan(0.2 * half), "the top narrower: the doors slope");

        var doors = Doors(design, data).Where(d => d.SlotId == slot.SlotId).ToList();
        // Shuttlebay rework 1219: a door per shuttle column each side.
        Assert.That(doors.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That(doors.Count(d => d.Side > 0), Is.EqualTo(doors.Count(d => d.Side < 0)));
        foreach (var d in doors)
        {
            var (hw, _) = ShipSceneBuilder.HullHalvesAt(scene.Hull!, (d.MinX + d.MaxX) / 2);
            Assert.That(hw, Is.EqualTo(d.ArmourY).Within(1e-6), d.ZoneId + ": the hull's skin at the door is the plan armour's outer face");
            // A cargo hold's door is its wall (ShapePlacement.SideDoors): the hold's sloping side shows in the opening.
            var leaf = solids.FirstOrDefault(m => m.ZoneId == d.ZoneId)?.Solid;
            if (leaf == null)
            {
                var component = design.Components.Select(c => c.design).First(c => c.UniqueID == slot.ComponentDesignId);
                var shape = ShipDesignLayout.ShapeOf(component, data);
                Assert.That(shape.Placement.SideDoors && shape.Zones.All(z => z.Id != d.ZoneId), Is.True, d.ZoneId + ": only a door in the wall has no solid");
                continue;
            }
            Assert.That(leaf.Section, Is.Not.Null, d.ZoneId + " slopes with the lozenge");
            var points = HullPokeThrough.Points(leaf).ToList();
            Assert.That(points.Max(p => d.Side * p.Y), Is.EqualTo(d.DoorY).Within(1e-6), d.ZoneId + ": its outer point at the door's plan face");
            Assert.That(points.Min(p => p.Z), Is.LessThan(-0.9 * top + leaf.CenterM.Z), d.ZoneId + " runs from the bottom...");
            Assert.That(points.Max(p => p.Z), Is.GreaterThan(0.9 * top + leaf.CenterM.Z), "...to the top");
        }
        foreach (var m in solids.Where(m => m.Solid!.Section != null))
            foreach (var p in HullPokeThrough.Points(m.Solid!))
                Assert.That(HullPokeThrough.Outside(scene.Hull!, p), Is.LessThan(1e-9), $"{m.ZoneId} inside the hull at ({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})");
    }

    /// <summary>Item 1: the Freighter's hull round its shuttlebay is no longer blown out round the bay's box corners: its 3D beam there is the plan's.</summary>
    [Test]
    public void TheFreighter_HullRoundItsBays_IsNoWiderThanThePlan()
    {
        var design = Freighter();
        var scene = ShipSceneBuilder.BuildForDesign(design, _warpData)!;
        foreach (string part in new[] { "shuttlebay", "cargo-hold" })
        {
            var r = Slot(design, part).RectM;
            foreach (var st in scene.Hull!.Stations.Where(s => s.XM > r.MinX && s.XM < r.MaxX))
            {
                double plan = BayDoorSpans.SideY(design.Layout!.ArmorOutlineM, st.XM, 1)!.Value;
                // Shuttlebay rework 1219: a cargo hold is a box with upright sides, which no oval as narrow as the plan holds: the hull
                // is a little wider there (BoxWidths), at most an eighth for the sides, and where the box's top fits under the hull's,
                // its top corners widen it by up to BoxTopWiden more (the stock Freighter since the Passenger Quarters rebalance,
                // 031b2d297: 0.24 m deeper, so the top now fits; 10.48 m against 8.66 m).
                if (part == "cargo-hold")
                    Assert.That(st.HalfWidthM, Is.InRange(plan - 1e-6, 1.125 * ShipSceneBuilder.BoxTopWiden * plan),
                        $"{part}: the hull at {st.XM:0.#} m a little wider than the plan's armour");
                else
                    Assert.That(st.HalfWidthM, Is.EqualTo(plan).Within(1e-6), $"{part}: the hull at {st.XM:0.#} m is as wide as the plan's armour");
            }
        }
    }

    /// <summary>Item 2: cargo holds that meet the hull get doors (the Freighter's 5000 m³ hold, the Starship's 1000 m³); a hold buried inside does not.</summary>
    [Test]
    public void CargoHolds_ThatMeetTheHull_GetDoors_ABuriedOneDoesNot()
    {
        foreach (var (design, data) in new[] { (Freighter(), _warpData), (Starship(false), _earlyData) })
        {
            var hold = Slot(design, "cargo-hold");
            Assert.That(ShipDesignLayout.SlotInputs(design, data).Single(i => i.SlotId == hold.SlotId).BayDoors, Has.Count.EqualTo(2), "a hold has a door zone each side");
            var doors = Doors(design, data).Where(d => d.SlotId == hold.SlotId).ToList();
            Assert.That(doors.Select(d => d.Side), Is.EquivalentTo(new[] { 1, -1 }), design.Name + ": its hold opens a door each side");
            var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
            AssertClosedDoorsAreArmour(design, scene, doors, data);
            Assert.That(scene.Hull!.Openings!.Count(o => o.SlotId == hold.SlotId), Is.EqualTo(2), design.Name + ": the hull opens over them");

            // The same hold with the armour well out from it (twice as far from the centreline): buried, no door.
            var wide = design.Layout! with { ArmorOutlineM = new Polygon2(design.Layout.ArmorOutlineM.Vertices.Select(p => new Vec2(p.X, p.Y * 2))) };
            Assert.That(Doors(design, data, wide).Where(d => d.SlotId == hold.SlotId), Is.Empty, design.Name + ": a buried hold has no door");
        }
    }

    /// <summary>Item 3: the plan draws the armour outline broken across each door's span (and a spaced-armour skin the same), unbroken without doors.</summary>
    [Test]
    public void ThePlanOutline_IsBrokenAcrossEachDoor()
    {
        var design = Freighter();
        var doors = Doors(design, _warpData);
        var outline = design.Layout!.ArmorOutlineM;
        Assert.That(ShipLayoutView.OutlineStrokes(outline, Array.Empty<BayDoorSpan>()).Single().Closed, Is.True, "no doors: one closed loop");
        var skin = new Polygon2(outline.Vertices.Select(p => new Vec2(p.X * 1.02, p.Y * 1.05)));
        foreach (var polygon in new[] { outline, skin })
        {
            var strokes = ShipLayoutView.OutlineStrokes(polygon, doors);
            Assert.That(strokes.Any(s => s.Closed), Is.False, "broken at the doors");
            Assert.That(strokes, Has.Count.EqualTo(2 * 2), "two doors each side: the outline in four runs (nose round to the hold, hold to bay, each side)");
            double drawn = 0;
            foreach (var (points, _) in strokes)
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    var a = points[i];
                    var b = points[i + 1];
                    drawn += (b - a).Length;
                    var mid = (a + b) * 0.5;
                    foreach (var d in doors)
                        Assert.That(d.Side * mid.Y > 0 && mid.X > d.MinX + 1e-6 && mid.X < d.MaxX - 1e-6, Is.False, $"a stroke over {d.SlotId} {d.ZoneId}");
                }
            Assert.That(drawn, Is.EqualTo(Perimeter(polygon) - LengthOverDoors(polygon, doors)).Within(1e-6), "the rest of the outline is drawn");
        }
    }

    /// <summary>Item 4: the 3D view's lofted skin has an opening over each door (and skin either side of it); the door shows in it.</summary>
    [TestCase("Freighter")]
    [TestCase("Starship")]
    [TestCase("Starship+bay")]
    public void The3DSkin_HasAnOpeningOverEachDoor(string ship)
    {
        var design = ship == "Freighter" ? Freighter() : Starship(ship.EndsWith("+bay"));
        var data = ship == "Freighter" ? _warpData : _earlyData;
        var scene = ShipSceneBuilder.BuildForDesign(design, data)!;
        var doors = Doors(design, data);
        Assert.That(scene.Hull!.Openings, Has.Count.EqualTo(doors.Count).And.Count.GreaterThan(0));
        var model = DesignModel3D.From(scene);
        var tris = model.Plates.Where(p => p.Name == "hull").Select(p => (A: model.Vertices[p.A], B: model.Vertices[p.B], C: model.Vertices[p.C])).ToList();
        Vec3d Centroid((Vec3d A, Vec3d B, Vec3d C) t) => new((t.A.X + t.B.X + t.C.X) / 3, (t.A.Y + t.B.Y + t.C.Y) / 3, (t.A.Z + t.B.Z + t.C.Z) / 3);
        foreach (var o in scene.Hull.Openings!)
        {
            double edge = Math.Min(o.Upper.Y, -o.Lower.Y);
            bool Beside(Vec3d c) => o.Side * c.Y > 0 && Math.Abs(c.Z) < 0.5 * edge;
            Assert.That(tris.Count(t => { var c = Centroid(t); return Beside(c) && c.X > o.MinXM && c.X < o.MaxXM; }), Is.Zero, $"no skin over {o.SlotId} {o.ZoneId}");
            // The skin goes on up to its ends: a quad of it ends at each.
            // (A shuttlebay's door columns stand side by side: between two of them the next door, not skin.)
            bool doorAft = scene.Hull.Openings!.Any(n => n != o && n.Side == o.Side && Math.Abs(n.MaxXM - o.MinXM) < 1e-6);
            bool doorFore = scene.Hull.Openings!.Any(n => n != o && n.Side == o.Side && Math.Abs(n.MinXM - o.MaxXM) < 1e-6);
            if (!doorAft)
                Assert.That(tris.Count(t => Beside(Centroid(t)) && Math.Abs(Math.Max(t.A.X, Math.Max(t.B.X, t.C.X)) - o.MinXM) < 1e-6), Is.GreaterThan(0), "skin aft of it");
            if (!doorFore)
                Assert.That(tris.Count(t => Beside(Centroid(t)) && Math.Abs(Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)) - o.MaxXM) < 1e-6), Is.GreaterThan(0), "skin fore of it");
            // Above and below the opening the skin goes on over the bay.
            Assert.That(tris.Count(t => { var c = Centroid(t); return c.X > o.MinXM && c.X < o.MaxXM && o.Side * c.Y > 0 && c.Z > o.Upper.Y; }), Is.GreaterThan(0), "skin above it");
            // Shuttlebay rework 1219: in it, the closed door, an armour plate set in from the skin.
            Assert.That(model.Plates.Where(p => p.Name == DesignModel3D.DoorPlateName).Select(p => model.Vertices[p.A])
                .Any(v => v.X >= o.MinXM - 1e-6 && v.X <= o.MaxXM + 1e-6 && o.Side * v.Y > 0), Is.True, "a closed door plate in the opening");
            if (!o.SplitDoor)
                continue; // a cargo hold is a box: behind its hatch its flat wall
            var shaped = model.Modules.Single(m => m.SlotId == o.SlotId).Solids!.Where(s => s.Solid.Section != null).ToList();
            Assert.That(shaped.Any(s => s.Solid.CenterM.X - s.Solid.LengthM / 2 < o.MaxXM && s.Solid.CenterM.X + s.Solid.LengthM / 2 > o.MinXM
                                        && s.Solid.Section!.Max(p => p.X) > 0), Is.True, "the door is in the opening");
        }
        // The map's coarser model opens the same doors.
        var coarse = DesignModel3D.From(scene, 8);
        Assert.That(coarse.Plates.Count(p => p.Name == "hull"), Is.LessThan(model.Plates.Count(p => p.Name == "hull")));
    }

    /// <summary>Item 5: an outer part (the Starship's solar panel) dragged over a cargo hold door and dropped goes on to the nearest spot clear of it.</summary>
    [Test]
    public void AnOuterPart_DroppedOnADoor_SnapsToTheNearestSpotClearOfIt()
    {
        var design = Starship(false);
        // Job solar-mounts-layout-1219: the panels on the sides (they stand on the hull's spine by default, clear of the doors).
        design.SetSideMountSlots(design.Layout!.Slots.Where(s => s.ComponentDesignId.Contains("solarpanel")).Select(s => s.SlotId).ToList(), _earlyData);
        var hold = Slot(design, "cargo-hold");
        var door = Doors(design, _earlyData).Single(d => d.SlotId == hold.SlotId && d.Side > 0);
        var solar = Slot(design, "solarpanel");
        var start = design.Layout!;
        ShipDesignLayout.MoveSlot(design, solar.SlotId, ShipDesignLayout.MirrorTwinOf(start, solar.SlotId), (door.MinX + door.MaxX) / 2,
            door.ArmourY + solar.RectM.Width / 2 + 0.2);
        design.Layout = ShipDesignLayout.Recontour(design, design.Layout!, _earlyData);
        var dropped = design.Layout.Find(solar.SlotId)!;
        Assert.That(BayDoorSpans.Blocked(dropped.RectM, new[] { door }, 1e-6), Is.Not.Empty, "dragged over the door");
        ShipDesignLayout.DropSlot(design, solar.SlotId, _earlyData, true, ShipDesignLayout.MirrorTwinOf(start, solar.SlotId), out var message, start);
        var now = design.Layout!.Find(solar.SlotId)!;
        Assert.That(BayDoorSpans.Blocked(now.RectM, Doors(design, _earlyData), 1e-6), Is.Empty, "it is off every door now: " + message);
        Assert.That(design.ValidateLayout(_earlyData).Has(LayoutIssueCode.BlocksBayDoor), Is.False);
        Assert.That((now.RectM.Centre - dropped.RectM.Centre).Length, Is.LessThan(20), "to a spot near where it was dropped");
    }

    /// <summary>Item 5: a part already standing over a door (an older design, pinned there) is flagged as an error, not moved.</summary>
    [Test]
    public void APartAlreadyOverADoor_IsFlagged_NotMoved()
    {
        var design = Starship(false);
        // Job solar-mounts-layout-1219: the panels on the sides (they stand on the hull's spine by default, clear of the doors).
        design.SetSideMountSlots(design.Layout!.Slots.Where(s => s.ComponentDesignId.Contains("solarpanel")).Select(s => s.SlotId).ToList(), _earlyData);
        var hold = Slot(design, "cargo-hold");
        var door = Doors(design, _earlyData).Single(d => d.SlotId == hold.SlotId && d.Side > 0);
        var solar = Slot(design, "solarpanel");
        double x = (door.MinX + door.MaxX) / 2, y = door.ArmourY + solar.RectM.Width / 2 + 0.2;
        design.Layout = ShipDesignLayout.WithPinned(design.Layout!, solar.SlotId, x, y, solar.RotationDeg);
        design.Layout = ShipDesignLayout.Recontour(design, design.Layout!, _earlyData);
        var check = design.ValidateLayout(_earlyData);
        Assert.That(check.Has(LayoutIssueCode.BlocksBayDoor, solar.SlotId), Is.True, "flagged");
        Assert.That(check.Errors.Single(e => e.Code == LayoutIssueCode.BlocksBayDoor).Severity, Is.EqualTo(LayoutIssueSeverity.Error));
        var kept = design.GetOrCreateLayout(_earlyData).Find(solar.SlotId)!;
        Assert.That(kept.RectM.Centre.X, Is.EqualTo(x).Within(1e-6), "left where it is");
        Assert.That(kept.RectM.Centre.Y, Is.EqualTo(y).Within(1e-6));
    }

    /// <summary>Item 5: auto-layout keeps outer parts off the doors: a gunship given a cargo hold has its guns, sensors and panels clear of the hold's doors.</summary>
    [Test]
    public void AutoLayout_KeepsOuterPartsOffTheDoors()
    {
        int checkedDesigns = 0;
        foreach (var stock in _warp.ShipDesigns.Values.Where(d => d.Components.Any(c => ShipDesignLayout.CategoryOf(c.design) == CoreCategory.Weapons)).Take(3))
        {
            var design = stock.Clone(_warp);
            design.Components.Add((_warp.ComponentDesigns["default-design-cargo-hold-5t"], 1));
            design.Recalculate(_warp);
            design.Relayout(_warpData);
            var doors = Doors(design, _warpData);
            if (doors.Count == 0)
                continue;
            checkedDesigns++;
            var inputs = ShipDesignLayout.SlotInputs(design, _warpData).ToDictionary(i => i.SlotId);
            foreach (var slot in design.Layout!.Slots.Where(s => LayoutRules.ClassifyKind(inputs[s.SlotId]) != LayoutMountKind.Internal))
                Assert.That(BayDoorSpans.Blocked(slot.RectM, doors, 1e-6).Where(d => d.SlotId != slot.SlotId), Is.Empty, $"{design.Name}: {slot.SlotId} over a door");
            Assert.That(design.ValidateLayout(_warpData).Has(LayoutIssueCode.BlocksBayDoor), Is.False, design.Name);
        }
        Assert.That(checkedDesigns, Is.GreaterThan(0), "a gunship with a cargo hold whose doors open");
    }

    /// <summary>Item 6 (shuttlebay rework 1219: its stock 1 Light bay): the Early Tech Starship with a shuttlebay wraps it with no poke-through, in the plan and in 3D, and its doors open.</summary>
    [Test]
    public void TheEarlyStarship_WithAShuttlebay_WrapsItWithoutPokeThrough()
    {
        var design = Starship(true);
        var bay = Slot(design, "shuttlebay");
        var check = design.ValidateLayout(_earlyData);
        Assert.That(check.Has(LayoutIssueCode.InternalOutsideHull), Is.False, "the plan's armour holds every part");
        Assert.That(design.Layout!.ArmorOutlineM.IntersectionArea(bay.RectM), Is.EqualTo(bay.RectM.Area).Within(1e-6), "the bay inside the plan's armour");
        var scene = ShipSceneBuilder.BuildForDesign(design, _earlyData)!;
        var inside = design.Layout.Slots.Where(s => s.Side == SlotSide.Inside).Select(s => s.SlotId).ToHashSet();
        Assert.That(HullPokeThrough.Measure(scene, inside), Is.Empty, "nothing pokes through the 3D hull");
        Assert.That(scene.Hull!.Openings!.Count(o => o.SlotId == bay.SlotId), Is.EqualTo(Doors(design, _earlyData).Count(d => d.SlotId == bay.SlotId))
            .And.GreaterThanOrEqualTo(2), "the bay's doors open through it");
        // The hull is raised round the bay only as much as the lozenge needs, not ballooned round a box.
        // Over the bay (shuttlebay rework 1219: the stock 1 Light bay is narrower than the fuel tank, whose round side widens the
        // hull elsewhere as Wrap always has): no wider than the plan's armour there.
        foreach (var st in scene.Hull.Stations.Where(s => s.XM > bay.RectM.MinX + 1e-6 && s.XM < bay.RectM.MaxX - 1e-6))
            Assert.That(st.HalfWidthM, Is.EqualTo(BayDoorSpans.SideY(design.Layout.ArmorOutlineM, st.XM, 1)!.Value).Within(1e-6), "no wider than the plan over the bay");
        foreach (var st in scene.Hull.Stations.Where(s => s.XM > bay.RectM.MinX + 1e-6 && s.XM < bay.RectM.MaxX - 1e-6))
            Assert.That(st.HalfHeightM, Is.LessThanOrEqualTo(Math.Max(st.HalfWidthM, 1.25 * (bay.HeightM / 2 + 0.5 + design.Armor.thickness / 1000.0)) + 1e-6),
                "over the bay, round or a little taller than the bay");
    }
}
