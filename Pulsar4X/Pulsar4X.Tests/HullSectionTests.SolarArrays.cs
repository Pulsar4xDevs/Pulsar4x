using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Energy;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Tests;

/// <summary>Solar arrays of one to four panels on hull sections: one on a hub of its own, more round the section.</summary>
public partial class HullSectionTests
{
    /// <summary>The start's 100 m² array of so many panels.</summary>
    ComponentDesign Array(int panels) => Part(panels == 1 ? "default-design_solarpanel" : "default-design_solararray-" + panels);

    static SolarArrayModel Unfolded(ComponentDesign array) => SolarArrayModel.Of(array)!;

    /// <summary>The rocket with the array on it, a third of the way aft: number 5.</summary>
    ShipHullSpec RocketWith(ComponentDesign array) => Rocket(Skin(5, array, 0, along: -0.3));

    [Test]
    public void AnArray_UnfoldsItsPanelsEvenly_ForTheSameAreaPowerAndMass([Values(1, 2, 3, 4)] int panels)
    {
        var array = Array(panels);
        var model = Unfolded(array);
        Assert.That(model.Array.Panels, Is.EqualTo(panels));
        Assert.That(panels * model.Array.PanelLengthM * model.Array.PanelWidthM, Is.EqualTo(100).Within(1e-6), "true to its area");
        Assert.That(array.MassPerUnit, Is.EqualTo(Array(1).MassPerUnit));
        Assert.That(array.VolumePerUnit, Is.EqualTo(Array(1).VolumePerUnit));
        array.TryGetAttribute<EnergySolarGenerationAtb>(out var collector);
        Assert.That(collector.Area_m2, Is.EqualTo(100));

        var boxes = model.Boxes().Skip(1).ToList();
        Assert.That(boxes, Has.Count.EqualTo(panels));
        for (int i = 0; i < panels; i++)
        {
            var (a, b) = (boxes[i].Pose.Position - model.HubM, boxes[(i + 1) % panels].Pose.Position - model.HubM);
            Assert.That(a.X, Is.EqualTo(0).Within(1e-9), "straight out from the hub");
            Assert.That(a.Length, Is.EqualTo(model.HubDiameterM / 2 + model.Array.PanelLengthM / 2).Within(1e-9));
            if (panels > 1)
                Assert.That(a.Normalized().Dot(b.Normalized()), Is.EqualTo(Math.Cos(2 * Math.PI / panels)).Within(1e-9), "evenly spaced");
        }

        // Everything of it is in its box, by itself and round a hull.
        foreach (var on in new[] { model, SolarArrayModel.Of(array, 9)! })
        foreach (var solids in new[] { on.Solids(), on.ViewSolids() })
        {
            var half = on.SizeM * 0.5;
            foreach (var s in solids)
            {
                var v = ZoneSolids.Module(new SceneBlock("s", BlockShape.Rectangle, new Rect2d(0, 0, 1, 1), "m", BondKind.Welded, BlockContents.Structure, 1), "z", s);
                Assert.That(Math.Abs(v.CenterM.X) + v.HalfExtentsM.X, Is.LessThanOrEqualTo(half.X + 1e-6));
                Assert.That(Math.Abs(v.CenterM.Y) + v.HalfExtentsM.Y, Is.LessThanOrEqualTo(half.Y + 0.05));
                Assert.That(Math.Abs(v.CenterM.Z) + v.HalfExtentsM.Z, Is.LessThanOrEqualTo(half.Z + 0.05));
            }
            Assert.That(on.Solids().Sum(s => s.VolumeM3), Is.EqualTo(array.VolumePerUnit).Within(1e-9));
        }
    }

    [Test]
    public void AnArray_StandsRoundAShip_AndIsBuiltIntoItsSceneAndModel([Values(1, 2, 3, 4)] int panels, [Values(0f, 5f)] float armour)
    {
        var array = Array(panels);
        var spec = RocketWith(array);
        var ship = Built(spec, All);
        Assert.That(ship.Problems(), Is.Empty);
        Assert.That(ship.Warnings(), Is.Empty, "the panels run into nothing");
        if (panels > 1)
        {
            Near(ship.Find(5)!.Pose.Position, new Vec3d(-9, 0, 0), "the hull goes through its middle");
            foreach (var (pose, size) in SolarArrayModel.Of(array, 9)!.Boxes())
                Assert.That(pose.Position.Length - size.Y / 2, Is.InRange(4.5, 5.5), "its panels stand on the skin");
        }

        var design = Design(spec, armour, false, All);
        Assert.That(design.IsValid, Is.True);
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        string slot = ship.Find(5)!.SlotId;
        var volumes = scene.Geometry3D!.Modules.Where(v => v.SlotId == slot).ToList();
        Assert.That(volumes.Select(v => v.ZoneId).Distinct(), Is.EquivalentTo(Enumerable.Range(1, panels).Select(i => "panel-" + i).Prepend("hub")));
        Assert.That(volumes.Sum(v => v.MassKg), Is.EqualTo(array.MassPerUnit).Within(0.02 * array.MassPerUnit));
        double each = volumes.Where(v => v.ZoneId == "panel-1").Sum(v => v.MassKg), hub = volumes.Where(v => v.ZoneId == "hub").Sum(v => v.MassKg);
        Assert.That(each * panels, Is.GreaterThan(hub), "most of it is panel");
        for (int i = 2; i <= panels; i++)
            Assert.That(volumes.Where(v => v.ZoneId == "panel-" + i).Sum(v => v.MassKg), Is.EqualTo(each).Within(array.MassPerUnit * 4.0 / array.ResourceCosts.Values.Sum() + 1e-6), "alike, but for a unit of each of its four materials: they are shared out whole");

        foreach (var mesh in new[] { ShipMapModels.Of(design, _data)!.Coarse, ShipMapModels.Of(design, _data)!.Fine })
        {
            var ys = Enumerable.Range(0, mesh.Points.Length / 3).Select(i => mesh.Points[3 * i + 1]).ToList();
            Assert.That(ys.Max() - ys.Min(), Is.GreaterThan(Unfolded(array).Array.PanelLengthM), "the panels are on the map's model");
        }

        // Armour is plating on the ship, not on its panels.
        if (armour > 0)
            Assert.That(design.MassPerUnit, Is.LessThan(1.5 * Design(Rocket(), armour, false, All).MassPerUnit));
    }

    [Test]
    public void PartsStandBetweenThePanels_AndNotInThem()
    {
        // A cross of panels: a tank beside the ship is clear of them half-way between two, and not on one.
        var array = Array(4);
        var model = Unfolded(array);
        HullPart3D At(int id, ComponentDesign d, Vec3d at) => new(Root(id, d), "", d, HullPose.Identity with { Position = at }, HullParts.SizeOf(d, _data), null, SectionShape.Of(d));
        var cross = At(0, array, Vec3d.Zero);
        double off = model.HubDiameterM + HullParts.SizeOf(Sensor, _data).Length;
        Assert.That(off, Is.LessThan(model.ReachM), "inside the array's box");
        Assert.That(HullAssembly.Overlap(cross, At(1, Sensor, new Vec3d(0, off * 0.8, off * 0.8))), Is.False, "between two panels");
        Assert.That(HullAssembly.Overlap(cross, At(1, Sensor, new Vec3d(0, off, 0))), Is.True, "on the port panel");
        Assert.That(HullAssembly.Overlap(cross, At(1, Sensor, new Vec3d(0, 0, -off))), Is.True, "on the lower panel");
    }

    [Test]
    public void Panels_StandOutEvenlyWithSymmetry()
    {
        var spec = Put(Rocket(), Array(1), new HullSpot(0, ShipHullPlace.Skin, "side"), 3);
        var ship = Built(spec, All);
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        var ways = ship.Parts.Where(p => p.Design == Array(1)).Select(p => p.Pose.Port).ToList();
        Assert.That(ways, Has.Count.EqualTo(3));
        for (int i = 0; i < 3; i++)
            Assert.That(ways[i].Dot(ways[(i + 1) % 3]), Is.EqualTo(-0.5).Within(1e-9));
    }

    [Test]
    public void TheAutoLayout_StandsAnyArrayUpAsOnePanel()
    {
        ShipDesign Auto(ComponentDesign array)
        {
            var armor = _info.Data.Armor["aluminium-armor"];
            var design = new ShipDesign(_info, "Auto " + Guid.NewGuid().ToString("N"), new List<(ComponentDesign, int)> { (Engine, 1), (Tank, 1), (Hold, 1), (array, 1) }, (armor, 5f)) { Layout = null };
            design.Initialise(_info);
            design.GetOrCreateLayout(_data);
            return design;
        }
        var one = Auto(Array(1)).Layout!.Slots.Single(s => s.ComponentDesignId == Array(1).UniqueID);
        var four = Auto(Array(4)).Layout!.Slots.Single(s => s.ComponentDesignId == Array(4).UniqueID);
        Assert.That(four.RectM, Is.EqualTo(one.RectM));
        Assert.That(four.HeightM, Is.EqualTo(one.HeightM));
    }

    /// <summary>DamageSim3D takes such a ship as it was built (refusing one, it packs the parts into a hull of its own), and a shot at the root of its first panel hurts it.</summary>
    [Test]
    public void TheDamageEngine_TakesTheShipAsBuilt_AndAShotAtTheArraysRootHurtsIt([Values(1, 2, 3, 4)] int panels)
    {
        var array = Array(panels);
        var design = Design(RocketWith(array), 5, false, All);
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        string slot = Built(design.Hull!, All).Find(5)!.SlotId;
        var log = new List<string>();
        var engine = _game.Damage.Registry.Create("damagesim3d", new DamageEngineContext(new Dictionary<string, string>(), 1, log.Add));
        using var prepared = engine.PrepareScene(scene, null);
        var target = HullPose.Of(design.Layout!.Find(slot)!.Pose).Place(SolarArrayModel.Of(array, panels > 1 ? 9 : 0)!.Solids()[0].CenterM);
        // Past the hull, not through it.
        var along = SectionShape.Out(Unfolded(array).AnglesDeg[0] - 90);
        var hit = new KineticHit(new ImpactGeometry(null, target - along * 40, along), 0.5, along * 15000);
        var result = engine.Resolve(prepared, new DamageBatch("ship", 1, new DamageEvent[] { hit }, new DateTime(2100, 1, 1)), DamageBudget.Unlimited);
        Assert.That(log.Where(l => l.Contains("not placed")), Is.Empty);
        Assert.That(result.Status, Is.EqualTo(DamageStatus.Completed), result.Message);
        Assert.That(result.Components.Where(c => c.NewHealth < c.PriorHealth).Select(c => c.SlotId), Does.Contain(slot));
    }

    [Test]
    public void AnArrayFromBeforePanels_KeepsItsShape()
    {
        // A design of an older save has no SolarArrayAtb.
        var old = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(_faction, _info.Data,
            new ComponentDesignBlueprint { UniqueID = "test-old-solar", Name = "Old Panel", TemplateId = "solarArray" });
        old.AttributesByType.Remove(typeof(SolarArrayAtb));
        Assert.That(SolarArrayModel.Of(old), Is.Null);
        Assert.That(HullParts.Grips(old, "side", _data).Select(p => p.Id), Is.EqualTo(new[] { "root", "aft", "fore" }));
        Assert.That(HullShipModel.SolidsOf(old, _data), Is.Not.Empty);
    }
}
