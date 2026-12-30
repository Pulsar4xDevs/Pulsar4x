using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Hulls;

namespace Pulsar4X.Tests;

/// <summary>The sections that take research: ports that branch a hull, spheres, disks and bends.</summary>
public partial class HullSectionTests
{
    int _made;

    /// <summary>A section made in the Component Designer at the sizes given.</summary>
    ComponentDesign Made(string template, params (string Name, double Value)[] sizes)
    {
        _info.Data.Unlock(template);
        return Pulsar4X.Engine.Factories.ComponentDesignFromJson.Create(_faction, _info.Data, new ComponentDesignBlueprint
        {
            UniqueID = $"test-{template}-{++_made}", Name = $"{template} {string.Join(" ", sizes.Select(s => s.Value))}", TemplateId = template,
            Properties = sizes.Select(s => new ComponentDesignBlueprint.Property { Key = s.Name, Value = JToken.FromObject(s.Value) }).ToList(),
        });
    }

    ComponentDesign Port(double width = 9, double length = 2) => Made("hull-port", ("Diameter", width), ("Length", length));
    ComponentDesign Bend(double angle, double length = 18, double width = 9) => Made("hull-bend", ("Diameter", width), ("Angle", angle), ("Length", length));

    ComponentDesign[] Shapes() => new[]
    {
        Port(), Port(3, 0.5), Section("hull-sphere"), Made("hull-sphere", ("Diameter", 36)), Section("hull-disk"), Made("hull-disk", ("Diameter", 54), ("Thickness", 4)),
        Section("hull-bend"), Bend(90, 2), Bend(45, 30), Bend(5, 10), Bend(0, 12),
    };

    [Test]
    public void AShape_IsAsLargeAsItWasMade()
    {
        SectionShape Of(ComponentDesign d) => SectionShape.Of(d)!;
        Near(Of(Made("hull-disk", ("Diameter", 54), ("Thickness", 4))).SizeM, new Vec3d(4, 54, 54), "disk");
        var sphere = Of(Made("hull-sphere", ("Diameter", 27)));
        Assert.That(sphere.SizeM.Y, Is.EqualTo(27));
        Assert.That(2 * sphere.EndRadius("fore"), Is.EqualTo(9).Within(1e-9), "a hull a third as wide joins it flush");
        var quarter = Of(Bend(90, 18));
        double axis = 18 / (Math.PI / 2);
        Near(quarter.SizeM, new Vec3d(axis + 4.5, 9, axis + 4.5), "a quarter turn");
        var tight = Bend(90, 2);
        Assert.That(Of(tight).Atb.LengthM, Is.EqualTo(Math.PI / 2 * 4.5).Within(0.01), "no tighter than on the spot");
        Assert.That(tight.MassPerUnit, Is.EqualTo(4 * Math.PI * 9 * Math.PI / 2 * 4.5).Within(5), "and weighs as much as it is long");
        Assert.That(Of(Bend(0, 12)).IsBent, Is.False);
        Near(Of(Bend(0, 12)).SizeM, new Vec3d(12, 9, 9), "a bend that does not turn is a straight tube");
        foreach (var shape in Shapes().Select(Of))
            Assert.That(shape.RoomM3, Is.GreaterThan(0).And.LessThan(shape.SizeM.X * shape.SizeM.Y * shape.SizeM.Z), shape.Atb.Shape);
        // In the Component Designer the widest there is goes by how wide a hull can be: 18 m at this start.
        foreach (var (template, widest) in new[] { ("hull-port", 18), ("hull-bend", 18), ("hull-sphere", 36), ("hull-disk", 54) })
        {
            _info.Data.Unlock(template);
            var designer = new ComponentDesigner(_info.Data.ComponentTemplates[template], _info.Data, _faction.Blob<FactionTechDB>());
            designer.ComponentDesignProperties["Diameter"].SetValueFromInput(500);
            designer.SetAttributes();
            Assert.That(designer.TryGetAttribute<HullSectionAtb>(out var atb), Is.True);
            Assert.That(atb.DiameterM, Is.EqualTo(widest), template);
        }
    }

    [Test]
    public void ARayMeetsAShape_WhereTheSkinPointIs()
    {
        var random = new Random(7);
        foreach (var hull in Shapes())
        {
            var shape = SectionShape.Of(hull)!;
            for (int i = 0; i < 200; i++)
            {
                string face = (i % 4) switch { 0 => "aft", 1 => "fore", _ => "side" };
                double along = face == "side" ? random.NextDouble() * 1.8 - 0.9 : random.NextDouble() * 0.9, angle = random.NextDouble() * 360;
                var point = shape.SkinPoint(face, along, angle);
                // From close by: the other arm of a bend is not in the way.
                var way = (-point.Normal + new Vec3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5) * 0.2).Normalized();
                var hit = shape.Hit(point.Position - way * 0.4, way);
                Assert.That(hit, Is.Not.Null, $"{hull.Name} {face} {along} {angle}");
                Assert.That(hit!.Value.Face, Is.EqualTo(face), $"{hull.Name} {along} {angle}");
                Assert.That((shape.SkinPoint(hit.Value.Face, hit.Value.Along, hit.Value.AngleDeg).Position - point.Position).Length, Is.LessThan(0.02), $"{hull.Name} {face} {along} {angle}");
            }
            // From afar, whatever it meets first is on the skin and faces the eye.
            for (int i = 0; i < 100; i++)
            {
                var from = new Vec3d(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5).Normalized() * 150;
                var way = (shape.Frame(0).Position - from).Normalized();
                var hit = shape.Hit(from, way);
                Assert.That(hit, Is.Not.Null, hull.Name);
                var skin = shape.SkinPoint(hit!.Value.Face, hit.Value.Along, hit.Value.AngleDeg);
                Assert.That((skin.Position - (from + way * hit.Value.Distance)).Length, Is.LessThan(0.1), $"{hull.Name} {hit}");
                Assert.That(skin.Normal.Dot(way), Is.LessThan(0.05), $"{hull.Name} {hit}");
            }
            Assert.That(shape.Hit(new Vec3d(0, 90, 0), Vec3d.Fore), Is.Null, "past it");
        }
    }

    [Test]
    public void WhatIsInsideAShape_LiesUnderItsSkin()
    {
        foreach (var hull in Shapes())
        {
            var shape = SectionShape.Of(hull)!;
            var (aft, fore, width) = shape.Hold;
            for (int k = 0; k < 24; k++)
                foreach (double x in new[] { aft, (aft + fore) / 2, fore })
                {
                    var p = shape.HoldPose.Place(new Vec3d(x, 0, 0) + SectionShape.Out(15 * k) * (width / 2));
                    // The skin straight out from the axis nearest the point is further out than it.
                    double nearest = Enumerable.Range(0, 401).Select(i => (i / 200.0 - 1) * shape.HalfLengthM).Min(s => (p - shape.Frame(s).Position).Length / shape.RadiusAt(s));
                    Assert.That(nearest, Is.LessThanOrEqualTo(1 + 1e-3), $"{hull.Name} at {x} {15 * k}");
                }
        }
    }

    [Test]
    public void APort_BranchesAHullAtARightAngle([Values(0, 90, 200)] double angle)
    {
        var main = Part("default-design-hull-body-18-24");
        var port = Port(9, 2);
        var ship = Built(new ShipHullSpec(new[] { Root(0, main), Skin(1, port, 0, along: 0.25, angle: angle), End(2, Short, "aft", 1, "fore") }), main, port, Short);
        var outward = SectionShape.Out(angle);
        Near(ship.Find(1)!.Pose.Position, new Vec3d(3, 0, 0) + outward * (9 + 1), "the port");
        Near(ship.Find(2)!.Pose.Fore, outward, "the branch");
        Near(ship.Find(2)!.Pose.Position, new Vec3d(3, 0, 0) + outward * (9 + 2 + 6), "the branch");
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        // Its tube goes on under the skin, to where the hull has curved away at its sides.
        double gap = 9 - Math.Sqrt(81 - 20.25);
        Assert.That(ship.Find(1)!.Fit!.Value.SkirtM, Is.EqualTo(gap).Within(1e-9));
        Assert.That(ship.FreeEnds().Select(e => (e.Part.Id, e.End.Id)), Is.EquivalentTo(new[] { (0, "fore"), (0, "aft"), (2, "fore") }));
        // Near the end of the hull it stays whole on it.
        var edge = Built(new ShipHullSpec(new[] { Root(0, main), Skin(1, port, 0, along: 1, angle: angle) }), main, port);
        Assert.That(edge.Find(1)!.Pose.Position.X, Is.EqualTo(12 - 4.5).Within(1e-9));
    }

    [Test]
    public void PortsBySymmetry_CarryAHullEach_OnASphereAndADisk([Values("hull-sphere", "hull-disk")] string template)
    {
        var hub = Section(template);
        var port = Port();
        var parts = new[] { hub, port, Short, Tank };
        var spec = new ShipHullSpec(new[] { Root(0, hub) });
        spec = HullEdits.Put(spec, HullEdits.NewPiece(spec, port), new HullSpot(0, ShipHullPlace.Skin, "side"), 4);
        spec = HullEdits.Put(spec, HullEdits.NewPiece(spec, Short), new HullSpot(1, ShipHullPlace.End, "fore", "aft"));
        var ship = Built(spec, parts);
        var arms = ship.Parts.Where(p => p.Design == Short).ToList();
        Assert.That(arms, Has.Count.EqualTo(4));
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        for (int k = 0; k < 4; k++)
            Assert.That(arms.Any(a => (a.Pose.Fore - SectionShape.Out(90 * k)).Length < 1e-9), $"an arm at {90 * k}");
        // And with the parts list's + button it finds a place of its own.
        var added = Built(HullEdits.AutoAdd(ship, port, _data, out bool attached), parts);
        Assert.That(attached);
        Assert.That(added.Warnings(), Is.Empty);
    }

    [Test]
    public void APortOnADisksRim_StandsStraightOut_WhereverOnIt([Values(-1, -0.4, 0, 0.7)] double along)
    {
        var disk = Made("hull-disk", ("Diameter", 40), ("Thickness", 8));
        var port = Port(4, 2);
        var ship = Built(new ShipHullSpec(new[] { Root(0, disk), Skin(1, port, 0, along: along, angle: 30) }), disk, port);
        Near(ship.Find(1)!.Pose.Fore, SectionShape.Out(30));
        Near(ship.Find(1)!.Pose.Up, Vec3d.Fore);
    }

    [Test]
    public void ADisk_HeldByItsRim_LiesLevel_AndRolledStandsUpright()
    {
        var disk = Made("hull-disk", ("Diameter", 40), ("Thickness", 8));
        HullAssembly Saucer(double roll) => Built(new ShipHullSpec(new[] { Root(0, Short), End(1, disk, "port", 0, "fore", roll), End(2, Short, "aft", 1, "starboard") }), Short, disk);
        var level = Saucer(0);
        Near(level.Find(1)!.Pose.Fore, new Vec3d(0, 0, 1), "level: its faces look up and down");
        Near(level.Find(1)!.Pose.Position, new Vec3d(6 + 20, 0, 0));
        Near(level.Find(2)!.Pose.Fore, Vec3d.Fore, "a hull on the far side of it runs on fore");
        Near(level.Find(2)!.Pose.Position, new Vec3d(6 + 40 + 6, 0, 0));
        Assert.That(level.Problems().Concat(level.Warnings()), Is.Empty);
        Assert.That(level.Find(1)!.HalfBox.Z, Is.EqualTo(4).Within(1e-9));
        var upright = Saucer(90);
        Assert.That(Math.Abs(upright.Find(1)!.Pose.Fore.Y), Is.EqualTo(1).Within(1e-9), "upright: its faces look to the sides");
        Near(upright.Find(2)!.Pose.Position, new Vec3d(52, 0, 0));
        // Each hull goes on in under the rim, by the end that is on it.
        double under = SectionShape.Of(disk)!.SagUnder("side", 0, 4.5);
        Assert.That(under, Is.GreaterThan(1));
        Assert.That(level.Find(0)!.Fit, Is.EqualTo(new HullFit(0, 0, 0, ForeSkirtM: under)));
        Assert.That(level.Find(2)!.Fit, Is.EqualTo(new HullFit(0, 0, 0, SkirtM: under)));
        Near(level.Find(0)!.SizeM, new Vec3d(12, 9, 9), "it is no longer for that");
        Assert.That(HullShipModel.SolidsOf(Short, level.Find(0)!.Fit, _data).Any(s => s.Solid.CenterM.X > 6 && Math.Abs(s.Solid.LengthM - under) < 1e-9), "and is seen to");
        var saved = Save(null, "Saucer", new[] { (Short, 2), (disk, 1) }, upright.Spec);
        Assert.That(saved.Design?.Hull, Is.Not.Null, saved.Result.ToString());
        Assert.That(saved.Design!.Layout!.Slots, Has.Count.EqualTo(3));
    }

    [Test]
    public void ADisksRim_TakesHullsRoundIt_ButNotAnotherDisk_NorWhereAPortStands()
    {
        var disk = Made("hull-disk", ("Diameter", 40), ("Thickness", 8));
        var port = Port(9, 2);
        var spec = new ShipHullSpec(new[] { Root(0, disk) });
        var round = Built(HullEdits.Put(spec, HullEdits.NewPiece(spec, Short), new HullSpot(0, ShipHullPlace.End, "port", "aft"), 4), disk, Short);
        Assert.That(round.Parts.Where(p => p.Design == Short).Select(p => p.Node.ParentPoint), Is.EquivalentTo(new[] { "port", "dorsal", "starboard", "ventral" }));
        Assert.That(round.Problems().Concat(round.Warnings()), Is.Empty);
        Assert.That(HullAssembly.Build(new ShipHullSpec(new[] { Root(0, disk), End(1, disk, "aft", 0, "port") }), _ => disk, _data, out string error), Is.Null);
        Assert.That(error, Does.Contain("rim"));
        var ported = Built(new ShipHullSpec(new[] { Root(0, disk), Skin(1, port, 0, angle: 90) }), disk, port, Short);
        Assert.That(ported.IsFree(0, "dorsal"), Is.False);
        Assert.That(ported.IsFree(0, "port", 4.5), Is.True);
        // The parts list's + button puts nothing on another part, nor a disk on a rim.
        foreach (var more in new[] { Short, disk })
        {
            var ship = ported;
            for (int i = 0; i < 6; i++)
            {
                ship = Built(HullEdits.AutoAdd(ship, more, _data, out _), disk, port, Short);
                Assert.That(ship.Parts.Where(p => p.Node.ParentId == 0 && p.Node.Place == ShipHullPlace.End).Any(p => HullAssembly.Overlap(p, ship.Find(1)!)), Is.False);
            }
        }
    }

    [Test]
    public void TheFirstSection_IsTiltedAndRolled_WithAllOfTheShip()
    {
        var disk = Section("hull-disk");
        var spec = new ShipHullSpec(new[] { Root(0, disk), End(1, Short, "aft", 0, "fore") });
        var level = Built(HullEdits.Tilt(spec, 0, 90), disk, Short);
        Near(level.Find(0)!.Pose.Fore, new Vec3d(0, 0, 1), "level");
        Near(level.Find(1)!.Pose.Fore, new Vec3d(0, 0, 1), "with what it holds");
        Assert.That(level.Problems().Concat(level.Warnings()), Is.Empty);
        var side = Built(HullEdits.Tilt(HullEdits.Roll(spec, 0, 90), 0, 90), disk, Short);
        Assert.That(Math.Abs(side.Find(0)!.Pose.Fore.Y), Is.EqualTo(1).Within(1e-9), "rolled first, it faces to the side");
        var back = spec;
        for (int i = 0; i < 4; i++)
            back = HullEdits.Tilt(back, 0, 90);
        Near(Built(back, disk, Short).Find(1)!.Pose.Position, Built(spec, disk, Short).Find(1)!.Pose.Position, "four times round");
        Assert.That(HullEdits.Tilt(spec, 1, 90), Is.SameAs(spec), "one that is joined is turned about its joint instead");
    }

    [Test]
    public void ADisksFace_TakesASectionInItsMiddle_AndPartsRoundIt()
    {
        var disk = Made("hull-disk", ("Diameter", 54), ("Thickness", 6));
        var port = Port(3, 1);
        var ship = Built(new ShipHullSpec(new[] { Root(0, disk), End(1, Short, "aft", 0, "fore"), Skin(2, port, 0, "fore", 0.6, 0), Skin(3, port, 0, "fore", 0.6, 90), Skin(4, Engine, 0, "aft", 0.5, 30) }), disk, Short, port, Engine);
        Assert.That(ship.Problems().Concat(ship.Warnings()), Is.Empty);
        Near(ship.Find(2)!.Pose.Fore, Vec3d.Fore, "a port on the face looks fore");
        // Turned alike about the middle of the face.
        Near(ship.Find(2)!.Pose.Up, SectionShape.Out(0));
        Near(ship.Find(3)!.Pose.Up, SectionShape.Out(90));
        Assert.That(ship.IsClear(0, "fore", 0.6), Is.True);
        Assert.That(ship.IsClear(0, "fore", 0.05), Is.False);
        Assert.That(ship.IsFree(0, "aft", 4.5), Is.True, "the engine stands clear of a 9 m hull");
        Assert.That(ship.IsFree(0, "aft", 20), Is.False);
        Assert.That(ship.IsFree(0, "aft"), Is.False);
        Assert.That(HullAssembly.Build(new ShipHullSpec(new[] { Root(0, disk), End(1, Short, "aft", 0, "fore"), Skin(2, port, 0, "fore", 0.05, 0) }),
            id => new[] { disk, Short, port }.First(d => d.UniqueID == id), _data, out var error), Is.Null);
        Assert.That(error, Does.Contain("another section is joined to"));
        Assert.That(HullAssembly.Build(new ShipHullSpec(new[] { Root(0, disk), End(1, port, "fore", 0, "fore") }), id => id == disk.UniqueID ? disk : port, _data, out error), Is.Null);
        Assert.That(error, Does.Contain("skin"));
    }

    [Test]
    public void Bends_TurnAHullByTheirAngle_AndFourQuartersCloseARing()
    {
        var gentle = Bend(30);
        var arm = Built(new ShipHullSpec(new[] { Root(0, Short), End(1, gentle, "aft", 0, "fore"), End(2, Short, "aft", 1, "fore") }), Short, gentle);
        Near(arm.Find(2)!.Pose.Fore, new Vec3d(Math.Cos(Math.PI / 6), 0, 0.5), "turned up by 30 degrees");
        var other = Built(new ShipHullSpec(new[] { Root(0, Short), End(1, gentle, "aft", 0, "fore", 90), End(2, Short, "aft", 1, "fore") }), Short, gentle);
        Assert.That(Math.Abs(other.Find(2)!.Pose.Fore.Y), Is.EqualTo(0.5).Within(1e-9), "rolled a quarter it turns to the side");

        var quarter = Bend(90);
        var ring = Built(new ShipHullSpec(new[] { Root(0, quarter), End(1, quarter, "aft", 0, "fore"), End(2, quarter, "aft", 1, "fore"), End(3, quarter, "aft", 2, "fore") }), quarter);
        var (first, last) = (ring.Find(0)!, ring.Find(3)!);
        Near(last.Pose.Place(last.End("fore")!.Position), first.Pose.Place(first.End("aft")!.Position), "the ring closes");
        Assert.That(ring.Problems().Concat(ring.Warnings()), Is.Empty);
        // Held the wrong way round, one runs into another.
        var crossed = Built(new ShipHullSpec(new[] { Root(0, Body), Skin(1, quarter, 0), End(2, Body, "aft", 1, "fore", 180), End(3, Body, "aft", 1, "aft", 180) }), Body, quarter);
        Assert.That(crossed.Warnings(), Is.Not.Empty);
    }

    [Test]
    public void ABend_IsDrawnWhereItsSkinIs()
    {
        foreach (var bend in new[] { Bend(90), Bend(40, 25, 5) })
        {
            var ship = Built(new ShipHullSpec(new[] { Root(0, Short), End(1, bend, "aft", 0, "fore", 30) }), Short, bend);
            var part = ship.Find(1)!;
            var shape = part.Section!;
            var tris = new List<SolidMeshes.SolidTri>();
            SolidMeshes.Tessellate(new ReplaySolid3D(part.Pose.Apply(HullSectionModels.Of(bend)[0]), 0, 1, null, false), 0, tris, new());
            var drawn = tris.SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => part.Pose.Unturn(new Vec3d(v.X, v.Y, v.Z) - part.Pose.Position)).Distinct().ToList();
            foreach (var d in drawn)
            {
                double off = Enumerable.Range(0, 801).Min(i => (d - shape.Frame((i / 800.0 - 0.5) * shape.Atb.LengthM).Position).Length);
                Assert.That(off, Is.EqualTo(shape.WidestM / 2).Within(0.02).Or.LessThan(0.02), $"{bend.Name} {d}");
            }
            Vec3d Corner(Func<double, double, double> pick) => drawn.Aggregate((a, b) => new Vec3d(pick(a.X, b.X), pick(a.Y, b.Y), pick(a.Z, b.Z)));
            Assert.That((Corner(Math.Max) + Corner(Math.Min)).Length, Is.LessThan(0.2), "the middle of its box is its middle");
            Assert.That((Corner(Math.Max) - Corner(Math.Min) - shape.SizeM).Length, Is.LessThan(0.3), "and its size the box's");
        }
    }

    /// <summary>A station with one of each: its layout, damage scene, map models, and the damage engine.</summary>
    [TestCase(0f)]
    [TestCase(5f)]
    public void AStationOfShapes_IsBuiltAsItStands(float armour)
    {
        ComponentDesign sphere = Section("hull-sphere"), disk = Section("hull-disk"), port = Port(), quarter = Bend(90);
        var parts = new[] { sphere, disk, port, quarter, Short, Tank, Hold };
        var spec = new ShipHullSpec(new[]
        {
            Root(0, disk), End(1, Short, "aft", 0, "fore"), End(2, sphere, "aft", 1, "fore"), Skin(3, port, 2, angle: 0), End(4, quarter, "aft", 3, "fore"),
            End(5, Short, "aft", 4, "fore"), Skin(6, port, 0, angle: 180), End(7, Short, "aft", 6, "fore"), In(8, Hold, 2), In(9, Tank, 0),
        });
        var assembly = Built(spec, parts);
        Assert.That(assembly.Problems().Concat(assembly.Warnings()), Is.Empty);
        var design = Design(spec, armour, true, parts);
        var (min, max) = assembly.Bounds();
        var middle = (min + max) * 0.5;
        var scene = ShipSceneBuilder.BuildForDesign(design, _data)!;
        foreach (var p in assembly.Parts)
        {
            var volumes = scene.Geometry3D!.Modules.Where(v => v.SlotId == p.SlotId).ToList();
            Assert.That(volumes, Is.Not.Empty, p.Design.Name);
            foreach (var v in volumes)
            {
                var off = v.CenterM - (p.Pose.Position - middle);
                // The straight lengths a bend is taken as stand out of it a little at its ends.
                double slack = p.Section is { IsBent: true } ? 1 : 0;
                foreach (var (o, h, b) in new[] { (off.X, v.HalfExtentsM.X, p.HalfBox.X), (off.Y, v.HalfExtentsM.Y, p.HalfBox.Y), (off.Z, v.HalfExtentsM.Z, p.HalfBox.Z) })
                    Assert.That(Math.Abs(o) + h, Is.LessThanOrEqualTo(b * 1.02 + 0.06 + slack), $"{p.Design.Name} {v.ZoneId}");
            }
        }
        var model = ShipMapModels.Of(design, _data)!;
        foreach (var mesh in new[] { model.Coarse, model.Fine })
        {
            Assert.That(mesh.Points.All(float.IsFinite), Is.True);
            var zs = Enumerable.Range(0, mesh.Points.Length / 3).Select(i => mesh.Points[3 * i + 1]).ToList();
            Assert.That(zs.Max() - zs.Min(), Is.EqualTo(max.Y - min.Y).Within(0.05 * (max.Y - min.Y)), "as wide as it was built");
        }
        var log = new List<string>();
        var engine = _game.Damage.Registry.Create("damagesim3d", new DamageEngineContext(new Dictionary<string, string>(), 1, log.Add));
        using var prepared = engine.PrepareScene(scene, null);
        Assert.That(log.Where(l => l.Contains("not placed")), Is.Empty);

        var loaded = Game.Load(Game.Save(_game));
        var again = loaded.Factions[_faction.Id].Blob<FactionInfoDB>().ShipDesigns[design.UniqueID];
        Assert.That(again.Layout!.Slots.Select(s => s.Fit), Is.EqualTo(design.Layout!.Slots.Select(s => s.Fit)));
        var ship = HullAssembly.Of(again, loaded.StartingGameData)!;
        Assert.That(ship.Parts.Select(p => p.SizeM), Is.EqualTo(assembly.Parts.Select(p => p.SizeM)), "a bend is as bent after a save");
    }

    [Test]
    public void EachShape_IsOpenedByItsTechnology()
    {
        var early = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
        var data = early.Faction.Blob<FactionInfoDB>().Data;
        data.IncrementTechLevel("tech-industry-basics");
        data.IncrementTechLevel("tech-hull-shapes");
        foreach (var (tech, template) in new[] { ("tech-hull-ports", "hull-port"), ("tech-hull-bends", "hull-bend"), ("tech-hull-spheres", "hull-sphere"), ("tech-hull-disks", "hull-disk") })
        {
            Assert.That(data.ComponentTemplates.ContainsKey(template), Is.False, template);
            Assert.That(data.Techs.ContainsKey(tech), Is.True, tech);
            data.IncrementTechLevel(tech);
            Assert.That(data.ComponentTemplates.ContainsKey(template), Is.True, template);
        }
    }
}
