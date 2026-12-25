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

/// <summary>Solar arrays of one to four panels round a hub, on hull mounts.</summary>
public partial class HullMountTests
{
    /// <summary>The start's 100 m² array of so many panels.</summary>
    ComponentDesign Array(int panels) => Part(panels == 1 ? "default-design_solarpanel" : "default-design_solararray-" + panels);

    static SolarArrayModel Unfolded(ComponentDesign array) => SolarArrayModel.Of(array)!;

    /// <summary>Engine, ring, tank, ring, array, ring, hold: the array has number 4.</summary>
    ShipHullSpec LineWith(ComponentDesign array) => HullEdits.Stack(new[] { Engine, Tank, array, Hold }, (_, _) => Ring, _data);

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

        // It is held by its hub, and everything of it is in its box.
        var points = MountPoints.Of(array, _data);
        Assert.That(points.Select(p => p.Id), Is.EquivalentTo(panels == 1 ? new[] { "root", "aft", "fore" } : new[] { "aft", "fore" }));
        foreach (var p in points.Where(p => p.Id != "root"))
            Near(p.Position, model.HubM + p.Normal * (model.HubLengthM / 2), p.Id);
        var half = MountPoints.SizeOf(array, _data) * 0.5;
        foreach (var solids in new[] { model.Solids(), model.ViewSolids() })
            foreach (var s in solids)
            {
                var v = ZoneSolids.Module(new SceneBlock("s", BlockShape.Rectangle, new Rect2d(0, 0, 1, 1), "m", BondKind.Welded, BlockContents.Structure, 1), "z", s);
                Assert.That(Math.Abs(v.CenterM.X) + v.HalfExtentsM.X, Is.LessThanOrEqualTo(half.X + 1e-6));
                Assert.That(Math.Abs(v.CenterM.Y) + v.HalfExtentsM.Y, Is.LessThanOrEqualTo(half.Y + 0.05));
                Assert.That(Math.Abs(v.CenterM.Z) + v.HalfExtentsM.Z, Is.LessThanOrEqualTo(half.Z + 0.05));
            }
        Assert.That(model.Solids().Sum(s => s.VolumeM3), Is.EqualTo(array.VolumePerUnit).Within(1e-9));
    }

    [Test]
    public void AnArray_StandsInTheLineOfAShip_AndIsBuiltIntoItsSceneAndModel([Values(1, 2, 3, 4)] int panels, [Values(0f, 5f)] float armour)
    {
        var array = Array(panels);
        var parts = new[] { Engine, Ring, Tank, array, Hold };
        var spec = LineWith(array);
        var ship = Built(spec, parts);
        Assert.That(ship.Problems(), Is.Empty);
        Assert.That(ship.Warnings(), Is.Empty, "the panels run into nothing");
        Near(ship.Find(6)!.Pose.Fore, Vec3d.Fore, "what is ahead of the array is in line");
        Assert.That(Math.Abs(ship.Find(6)!.Pose.Position.Y - ship.Find(0)!.Pose.Position.Y), Is.LessThan(1e-9), "the hub, not the panel, is in the line");

        var design = Design(spec, armour, false, parts);
        Assert.That(design.IsValid, Is.True);
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        string slot = ship.Find(4)!.SlotId;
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
            Assert.That(design.MassPerUnit, Is.LessThan(1.5 * Design(Line(), armour, false, Ring, Tank, Hold, Engine).MassPerUnit));
    }

    [Test]
    public void PartsStandBetweenThePanels_AndNotInThem()
    {
        // A cross of panels: a tank beside the ship is clear of them half-way between two, and not on one.
        var array = Array(4);
        var model = Unfolded(array);
        HullPart3D At(int id, ComponentDesign d, Vec3d at) => new(Root(id, d), "", d, HullPose.Identity with { Position = at }, MountPoints.SizeOf(d, _data), MountPoints.Of(d, _data));
        var cross = At(0, array, Vec3d.Zero);
        double off = model.HubDiameterM + MountPoints.SizeOf(Ring, _data).Y;
        Assert.That(off, Is.LessThan(model.ReachM), "inside the array's box");
        Assert.That(HullAssembly.Overlap(cross, At(1, Ring, new Vec3d(0, off * 0.8, off * 0.8))), Is.False, "between two panels");
        Assert.That(HullAssembly.Overlap(cross, At(1, Ring, new Vec3d(0, off, 0))), Is.True, "on the port panel");
        Assert.That(HullAssembly.Overlap(cross, At(1, Ring, new Vec3d(0, 0, -off))), Is.True, "on the lower panel");
    }

    [Test]
    public void SinglePanels_StandOutToPortAndStarboardInTurn()
    {
        var spec = HullEdits.Stack(new[] { Engine, Array(1), Tank, Array(1), Hold, Array(1) }, (_, _) => Ring, _data);
        var ship = Built(spec, Engine, Ring, Tank, Hold, Array(1));
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        Assert.That(ship.Parts.Where(p => p.Design == Array(1)).Select(p => Math.Sign(p.Pose.Position.Y)), Is.EqualTo(new[] { 1, -1, 1 }));
        foreach (var p in ship.Parts.Where(p => p.Design != Array(1) && !MountPoints.IsMount(p.Design)))
        {
            Near(p.Pose.Up, new Vec3d(0, 0, 1), p.Design.Name + " is upright");
            Assert.That(p.Pose.Position.Y, Is.EqualTo(0).Within(1e-9));
        }
    }

    [Test]
    public void AutoAdd_PutsASinglePanelAtASide_AndACrossInLine()
    {
        var truss = Mount("hull-truss");
        var start = Built(new ShipHullSpec(new[] { Root(0, truss) }), truss);
        var single = HullEdits.AutoAdd(start, Array(1), _data, out bool attached).Nodes.Last();
        Assert.That(attached && single.Point == "root", Is.True);
        var cross = HullEdits.AutoAdd(start, Array(4), _data, out attached).Nodes.Last();
        Assert.That(attached && cross.ParentPoint == "fore" && cross.Point == "aft", Is.True);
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

    /// <summary>DamageSim3D takes such a ship as it was built (refusing one, it packs the parts into a hull of its own), and a shot at the array's hub hurts it.</summary>
    [Test]
    public void TheDamageEngine_TakesTheShipAsBuilt_AndAShotAtTheHubHurtsTheArray([Values(1, 2, 3, 4)] int panels)
    {
        var array = Array(panels);
        var parts = new[] { Engine, Ring, Tank, array, Hold };
        var design = Design(LineWith(array), 5, false, parts);
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        string slot = Built(design.Hull!, parts).Find(4)!.SlotId;
        var log = new List<string>();
        var engine = _game.Damage.Registry.Create("damagesim3d", new DamageEngineContext(new Dictionary<string, string>(), 1, log.Add));
        using var prepared = engine.PrepareScene(scene, null);
        var target = HullPose.Of(design.Layout!.Find(slot)!.Pose).Place(Unfolded(array).HubM);
        // From above and to one side: between the panels, whatever their number.
        var along = new Vec3d(0, -Math.Sin(Math.PI / 4), -Math.Cos(Math.PI / 4));
        var hit = new KineticHit(new ImpactGeometry(null, target - along * 40, along), 0.5, along * 15000);
        var result = engine.Resolve(prepared, new DamageBatch("ship", 1, new DamageEvent[] { hit }, new DateTime(2100, 1, 1)), DamageBudget.Unlimited);
        Assert.That(log.Where(l => l.Contains("not placed")), Is.Empty);
        Assert.That(result.Status, Is.EqualTo(DamageStatus.Completed), result.Message);
        Assert.That(result.Components.Where(c => c.NewHealth < c.PriorHealth).Select(c => c.SlotId), Does.Contain(slot));
    }

    /// <summary>Every kind of mount, too.</summary>
    [Test]
    public void TheDamageEngine_TakesEveryMountAsBuilt([Values("hull-ring", "hull-truss", "hull-cluster", "hull-hub", "hull-wheel")] string template)
    {
        var mount = Mount(template);
        var design = Design(new ShipHullSpec(new[] { Root(0, Tank), On(1, mount, "aft", 0, "fore"), On(2, Hold, "aft", 1, "fore") }), 5, false, mount, Tank, Hold);
        var log = new List<string>();
        var engine = _game.Damage.Registry.Create("damagesim3d", new DamageEngineContext(new Dictionary<string, string>(), 1, log.Add));
        using var prepared = engine.PrepareScene(ShipSceneBuilder.BuildForDesign(design, _data)!, null);
        Assert.That(log.Where(l => l.Contains("not placed")), Is.Empty);
    }

    [Test]
    public void AnArrayFromBeforePanels_KeepsItsShape()
    {
        // A design of an older save has no SolarArrayAtb.
        var old = Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(_faction, _info.Data,
            new ComponentDesignBlueprint { UniqueID = "test-old-solar", Name = "Old Panel", TemplateId = "solarArray" });
        old.AttributesByType.Remove(typeof(SolarArrayAtb));
        Assert.That(SolarArrayModel.Of(old), Is.Null);
        Assert.That(MountPoints.Of(old, _data).Select(p => p.Id), Is.EqualTo(new[] { "root", "aft", "fore" }));
        Assert.That(HullShipModel.SolidsOf(old, _data), Is.Not.Empty);
    }
}
