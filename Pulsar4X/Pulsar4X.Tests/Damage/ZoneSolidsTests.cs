using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Ships.Shapes;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// A component zone's 3D form (Shape data) and its solid (<see cref="ZoneSolids"/>): the defaults, the fit rule (each zone keeps its
/// footprint; round forms are round, columns hold the rest of the volume, nothing past the cap) and the old share rule.
/// </summary>
[TestFixture]
public class ZoneSolidsTests
{
    static readonly Dictionary<string, long> Steel = new() { ["stainless-steel"] = 100 };

    [Test]
    public void Forms_DefaultToColumn_TanksAndThrustersCylinder_NozzlesBell_AndAZoneMayNameItsOwn()
    {
        var plain = ComponentShapes.Default(Steel);
        Assert.That(ComponentShapes.FormOf(plain, plain.Zones[0], thruster: false), Is.EqualTo(ZoneForm.Column));
        Assert.That(ComponentShapes.FormOf(plain, plain.Zones[0], thruster: true), Is.EqualTo(ZoneForm.Cylinder));

        var tank = ComponentShapes.Tank(Steel, "fuel");
        Assert.That(tank.Zones.Select(z => ComponentShapes.FormOf(tank, z, thruster: false)), Is.All.EqualTo(ZoneForm.Cylinder));

        var nozzle = new ShapeZone { Id = "nozzle", Op = ZoneOp.Bell };
        var engine = new ComponentShapeSpec { Form = ZoneForm.Cylinder, Zones = { nozzle, new ShapeZone { Id = "chamber" } } };
        Assert.That(ComponentShapes.FormOf(engine, nozzle, thruster: true), Is.EqualTo(ZoneForm.Bell));
        Assert.That(ComponentShapes.FormOf(engine, engine.Zones[1], thruster: true), Is.EqualTo(ZoneForm.Cylinder));

        var sphere = new ShapeZone { Id = "ball", Op = ZoneOp.Disc, Form = ZoneForm.Sphere };
        Assert.That(ComponentShapes.FormOf(tank, sphere, thruster: false), Is.EqualTo(ZoneForm.Sphere));
        Assert.That(ComponentShapes.FormOf(plain, new ShapeZone { Op = ZoneOp.Bell, Form = ZoneForm.Column }, thruster: true), Is.EqualTo(ZoneForm.Column));
    }

    [Test]
    public void TheFormsRoundTripThroughTheShapeEditorsJson()
    {
        var spec = ComponentShapes.Tank(Steel, "fuel");
        spec.Zones[1].Form = ZoneForm.Sphere;
        var json = ComponentShapeEditorLogic.ToJObject(spec);
        Assert.That((string?)json["Form"], Is.EqualTo("Cylinder"));
        Assert.That((string?)json["Zones"]![1]!["Form"], Is.EqualTo("Sphere"));
        Assert.That(json["Zones"]![0]!["Form"], Is.Null, "a zone without its own form writes none");
        var copy = ComponentShapeEditorLogic.DeepCopy(spec);
        Assert.That(copy.Form, Is.EqualTo(ZoneForm.Cylinder));
        Assert.That(copy.Zones[1].Form, Is.EqualTo(ZoneForm.Sphere));
    }

    static SlotPlacement Placed(double length, double width, int rotation = 0) => new()
    {
        SlotId = "s1",
        ComponentDesignId = "test",
        RectM = rotation is 90 or 270 ? new RectM(0, 0, width, length) : new RectM(0, 0, length, width),
        RotationDeg = rotation,
    };

    static ZoneForm[] Forms(ComponentShapeSpec shape, bool thruster = false) => shape.Zones.Select(z => ComponentShapes.FormOf(shape, z, thruster)).ToArray();

    static double Volume(ComponentShapeSpec shape, IReadOnlyList<ZoneForm> forms, double length, double width, double[] heights)
        => shape.Zones.Select((z, i) => ZoneSolids.SectionM2(z, forms[i], length, width) * heights[i]).Sum();

    [TestCase(ZoneForm.Column, 1.0)]
    [TestCase(ZoneForm.Cylinder, 4 / Math.PI)]
    [TestCase(ZoneForm.Sphere, 6 / Math.PI)]
    public void TheShareRule_GivesEachZoneItsPlanAreaShare_ItsFormSettingItsHeight(ZoneForm form, double heightOverH0)
    {
        var shape = new ComponentShapeSpec { Zones = { new ShapeZone { Id = "a", W = 0.6 }, new ShapeZone { Id = "b", X = 0.6, W = 0.4, H = 0.5 } } };
        var placement = Placed(10, 4);
        double volume = 50;
        double h0 = ZoneSolids.ColumnHeightM(shape, 10, 4, volume, 1);
        Assert.That(h0, Is.EqualTo(volume / (6 * 4 + 4 * 2)).Within(1e-12), "the volume over the zones' plan areas");

        var forms = new[] { form, form };
        var heights = ZoneSolids.ShareHeights(shape, forms, 10, 4, volume, 1);
        var a = ZoneSolids.Of(placement, shape.Zones[0], form, heights[0]);
        var b = ZoneSolids.Of(placement, shape.Zones[1], form, heights[1]);
        Assert.That(a.LengthM, Is.EqualTo(6).Within(1e-12));
        Assert.That(a.WidthM, Is.EqualTo(4).Within(1e-12));
        Assert.That(a.HeightM, Is.EqualTo(h0 * heightOverH0).Within(1e-9));
        Assert.That(a.VolumeM3 + b.VolumeM3, Is.EqualTo(volume).Within(1e-9), "the zones hold the component's volume");
        Assert.That(a.VolumeM3 / volume, Is.EqualTo(24.0 / 32).Within(1e-12), "each zone its plan-area share");
        Assert.That(a.CenterM.X, Is.EqualTo(-2).Within(1e-12));
        Assert.That(a.AxisM, Is.EqualTo(new Vec3d(1, 0, 0)));
    }

    [Test]
    public void APartWithColumns_KeepsItsRoundFormsRound_AndItsColumnsHoldTheRest()
    {
        // A gun: a mount block and a barrel a quarter as wide.
        var shape = new ComponentShapeSpec
        {
            Form = ZoneForm.Column,
            Zones = { new ShapeZone { Id = "mount", W = 0.4 }, new ShapeZone { Id = "barrel", X = 0.4, W = 0.6, H = 0.25, Form = ZoneForm.Cylinder } },
        };
        var forms = Forms(shape);
        double volume = 40, cap = 10;
        var heights = ZoneSolids.Heights(shape, forms, 12, 2, volume, cap, 1);
        Assert.That(heights[1], Is.EqualTo(0.5).Within(1e-12), "the barrel as tall as it is wide: round");
        Assert.That(Volume(shape, forms, 12, 2, heights), Is.EqualTo(volume).Within(1e-9), "the mount holds the rest");
        Assert.That(heights[0], Is.EqualTo((volume - Math.PI / 4 * 7.2 * 0.5 * 0.5) / 9.6).Within(1e-9));

        // Too much volume for the mount under the cap: it stops at the cap and the barrel stays round; the part holds less.
        var tall = ZoneSolids.Heights(shape, forms, 12, 2, 500, cap, 1);
        Assert.That(tall[0], Is.EqualTo(cap));
        Assert.That(tall[1], Is.EqualTo(0.5).Within(1e-12));
        Assert.That(Volume(shape, forms, 12, 2, tall), Is.LessThan(500));
    }

    [Test]
    public void APartOfRoundFormsOnly_HoldsItsVolume_AndASphereStaysUnderTheCap()
    {
        var shape = ComponentShapes.Tank(Steel, "fuel");
        var forms = Forms(shape);
        var heights = ZoneSolids.Heights(shape, forms, 8, 4, 100, 10, 1);
        Assert.That(Volume(shape, forms, 8, 4, heights), Is.EqualTo(100).Within(1e-6), "one scale for both, so they hold the volume");
        Assert.That(heights[0] / 4, Is.EqualTo(heights[1] / (0.9 * 4)).Within(1e-9), "each that many times its width tall");

        // A sphere that would need to stand 1.5 hull diameters tall to hold its share stops at the cap, inside the hull.
        var ball = new ComponentShapeSpec { Form = ZoneForm.Sphere, Zones = { new ShapeZone { Id = "ball" } } };
        double cap = 4, depth = Math.PI * cap / 4;
        double volume = 6 * 6 * depth; // the layout gives a 6 x 6 footprint to a part of this volume in a hull of diameter 4
        var share = ZoneSolids.ShareHeights(ball, Forms(ball), 6, 6, volume, 1);
        Assert.That(share[0], Is.EqualTo(1.5 * cap).Within(1e-9), "the old rule: a sphere 1.5 D tall");
        var fit = ZoneSolids.Heights(ball, Forms(ball), 6, 6, volume, cap, 1);
        Assert.That(fit[0], Is.EqualTo(cap).Within(1e-9), "held to the hull's diameter");
        Assert.That(Volume(ball, Forms(ball), 6, 6, fit), Is.EqualTo(Math.PI / 6 * 36 * cap).Within(1e-9), "an ellipsoid; its box's corners are empty");
    }

    [Test]
    public void AShellAndTheZoneInIt_SoTheContentsFitTheHollow()
    {
        var shape = ComponentShapes.Tank(Steel, "fuel");
        var placement = Placed(8, 8);
        var heights = ZoneSolids.Heights(shape, Forms(shape), 8, 8, 100, 100, 1);
        var wall = ZoneSolids.Of(placement, shape.Zones[0], ZoneForm.Cylinder, heights[0]);
        var contents = ZoneSolids.Of(placement, shape.Zones[1], ZoneForm.Cylinder, heights[1]);
        Assert.That(wall.HollowWidthM, Is.EqualTo(contents.WidthM).Within(1e-9));
        Assert.That(contents.HeightM, Is.LessThan(wall.HeightM), "the contents no taller than the wall round it");
        Assert.That(wall.VolumeM3 + contents.VolumeM3, Is.EqualTo(100).Within(1e-6));
        Assert.That(wall.VolumeM3, Is.EqualTo(Math.PI / 4 * wall.HeightM * (wall.LengthM * wall.WidthM - wall.HollowLengthM * wall.HollowWidthM)).Within(1e-9),
            "an elliptic tube less its hollow");
    }

    [Test]
    public void ABell_IsRoundInAPartWithColumns_AndATurnedPartTurnsItsAxis()
    {
        var nozzle = new ShapeZone { Id = "nozzle", Op = ZoneOp.Bell, W = 0.4, H = 0.8 };
        var shape = new ComponentShapeSpec { Zones = { nozzle, new ShapeZone { Id = "chamber", X = 0.4, W = 0.6, H = 0.6 } } };
        var placement = Placed(10, 5, rotation: 180);
        var forms = new[] { ZoneForm.Bell, ZoneForm.Column };
        var heights = ZoneSolids.Heights(shape, forms, 10, 5, 40, 100, 1);
        var bell = ZoneSolids.Of(placement, nozzle, ZoneForm.Bell, heights[0]);
        Assert.That(bell.Form, Is.EqualTo(SolidForm.Bell));
        Assert.That(bell.Profile, Is.Not.Null.And.Count.EqualTo(BellProfile.Stations.Count));
        Assert.That(bell.AxisM, Is.EqualTo(new Vec3d(-1, 0, 0)), "turned 180: the component's fore points aft");
        Assert.That(bell.HeightM, Is.EqualTo(bell.WidthM).Within(1e-12), "round");
        // The turned volume from the profile: pi/4 * W * H * integral of width^2 along the length.
        double integral = 0;
        var st = BellProfile.Stations;
        for (int i = 0; i + 1 < st.Count; i++)
            integral += (st[i + 1].Along - st[i].Along) * (st[i].Width * st[i].Width + st[i].Width * st[i + 1].Width + st[i + 1].Width * st[i + 1].Width) / 3;
        Assert.That(Math.PI / 4 * bell.WidthM * bell.HeightM * bell.LengthM * integral, Is.EqualTo(bell.VolumeM3).Within(1e-9));
        Assert.That(ZoneSolids.VolumeUpTo(bell, 1), Is.EqualTo(1).Within(1e-12));
        Assert.That(Volume(shape, forms, 10, 5, heights), Is.EqualTo(40).Within(1e-9));
    }

    [Test]
    public void ACut_SplitsASolidsVolume_ByShare()
    {
        var shape = new ComponentShapeSpec { Zones = { new ShapeZone { Id = "a" } } };
        var placement = Placed(6, 3);
        var cylinder = ZoneSolids.Of(placement, shape.Zones[0], ZoneForm.Cylinder, 1);
        var sphere = ZoneSolids.Of(placement, shape.Zones[0], ZoneForm.Sphere, 1);
        Assert.That(ZoneSolids.CutAt(cylinder, 0.3), Is.EqualTo(0.3).Within(1e-9));
        Assert.That(ZoneSolids.CutAt(sphere, 0.5), Is.EqualTo(0.5).Within(1e-9));
        double cut = ZoneSolids.CutAt(sphere, 0.2);
        Assert.That(ZoneSolids.VolumeUpTo(sphere, cut), Is.EqualTo(0.2).Within(1e-9));

        var block = new SceneBlock("s1", BlockShape.Rectangle, new Rect2d(-3, -1.5, 6, 3), "lox", BondKind.Loose, BlockContents.Fuel, 10);
        var aft = ZoneSolids.Module(block, "a", sphere, 0, cut);
        var fore = ZoneSolids.Module(block, "a", sphere, cut, 1);
        Assert.That(aft.VolumeM3, Is.EqualTo(0.2 * sphere.VolumeM3).Within(1e-9));
        Assert.That(aft.VolumeM3! + fore.VolumeM3!, Is.EqualTo(sphere.VolumeM3).Within(1e-9));
        Assert.That(aft.CenterM.X + aft.HalfExtentsM.X, Is.EqualTo(fore.CenterM.X - fore.HalfExtentsM.X).Within(1e-9), "the two parts meet at the cut");
        Assert.That(aft.CenterM.X - aft.HalfExtentsM.X, Is.EqualTo(-3).Within(1e-9));
    }
}
