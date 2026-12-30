using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Power armour in the unit designer: a class to begin with, and its figure from outside and cut open.</summary>
public partial class ArmyTests
{
    [Test]
    public void PowerArmour_IsAClassOfItsOwnInTheDesigner()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var units = OpenUnitDesigner(screen, "rifle-soldier");
        try
        {
            List<string> Parts() => Field<List<string>>(units, "_parts");
            GroundDesignStats Stats() => Field<GroundDesignStats>(units, "_stats");
            screen.Click("create-new");
            screen.Click("new-Power Armour");
            Assert.That((Field<string>(units, "_species") != "", Field<bool>(units, "_powered")), Is.EqualTo((true, true)));
            OpenUnitDesigner(screen, "sealed-power-armour");
            Assert.That(Field<bool>(units, "_powered"), Is.True);
            Assert.That(Stats().Problem, Is.Empty);
            Assert.That(Parts(), Does.Contain("armour-frame"));
            OpenUnitDesigner(screen, "rifle-soldier");
            Assert.That(Field<bool>(units, "_powered"), Is.False);
        }
        finally { CloseUnitDesigner(screen); }
    }

    /// <summary>The figure is drawn outside alone: what is shot at is the same in both views, and the machines of the cutaway are where the damage engine has them.</summary>
    [Test]
    public void PowerArmourOutside_IsAFigure_AndTheCutawayHasThePilotAndTheMachines()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            void Look(GroundDesignViewer.Look look)
            {
                viewer.Looks = look;
                screen.Frame(2);
            }
            foreach (var (design, guns) in new[] { ("light-exoskeleton", new[] { "gear.weapon" }), ("sealed-power-armour", new[] { "gear.weapon", "gear.mounted" }) })
            {
                OpenUnitDesigner(screen, design);
                Look(GroundDesignViewer.Look.Outside);
                var model = viewer.Shown!.Model;
                Assert.That(viewer.FiguresForTest.Keys, Is.EquivalentTo(guns.Append("gear.exterior.soldier")), design);
                Assert.That(Field<DamageReplay>(viewer, "_drawn").Model!.Plates, Is.EqualTo(model.Plates), "what is shot at is as it was");
                foreach (int side in new[] { -1, 1 })
                {
                    viewer.Camera.SetView(80 * side, 6);
                    Look(GroundDesignViewer.Look.Cutaway);
                    Assert.That(viewer.Shown!.Model, Is.SameAs(model));
                    Assert.That(viewer.FiguresForTest.Keys, Is.SupersetOf(guns.Append(GroundPowerArmour.PackSlot).Append("gear.pilot")), design);
                    float cut = viewer.CutPlane(viewer.Shown).Normal.Y;
                    Assert.That(MathF.Abs(cut), Is.EqualTo(1));
                    Assert.That(viewer.FiguresForTest["gear.pilot"].Max(f => f.A.Y * cut), Is.LessThan(0.001f), "the half that is left");
                }
                Assert.That(viewer.FiguresForTest.Keys.Count(k => k.StartsWith(GroundPowerArmour.ActuatorSlot)), Is.EqualTo(4), design);
                foreach (var machine in model.Modules.Where(m => viewer.Shown.Target.Roles.GetValueOrDefault(m.SlotId) == Blueprints.GroundPartRole.Power))
                    foreach (var corner in viewer.FiguresForTest[machine.SlotId].Select(f => f.A))
                        Assert.That(corner.X > machine.Min.X - 0.02 && corner.X < machine.Max.X + 0.02 && corner.Z > machine.Min.Z - 0.02 && corner.Z < machine.Max.Z + 0.02, Is.True, machine.SlotId);
            }
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    [Test]
    public void ThePowerArmourFigure_StandsOnTheGround_AndTheSealedOneIsBulkier() => Assert.Multiple(() =>
    {
        var steel = new SoldierLook { Head = SoldierGuard.Plate, Face = SoldierGuard.Plate, Chest = SoldierGuard.Plate, Back = SoldierGuard.Plate, Belly = SoldierGuard.Plate, Arms = SoldierGuard.Plate, Legs = SoldierGuard.Plate, Sealed = true };
        var pack = new System.Numerics.Vector3(0.4f, 0.34f, 0.14f);
        var (open, _, _) = GroundModel3D.MakePowerArmour(new SoldierLook(), new PoweredLook { PackM = pack, CarriesKg = 150 }, _handgun, null, 1.8f);
        var (closed, _, _) = GroundModel3D.MakePowerArmour(steel, new PoweredLook { Closed = true, PackM = pack, ShellMm = 8, CarriesKg = 330 }, _handgun, null, 1.8f);
        foreach (var figure in new[] { open, closed })
        {
            var (low, high) = Around(figure);
            Assert.That(low.Z, Is.EqualTo(0).Within(0.01));
            Assert.That(high.Z, Is.InRange(1.83f, 2.05f));
            Assert.That(figure.Faces.All(f => float.IsFinite(f.A.X + f.B.Y + f.C.Z + f.Normal.X) && MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True);
        }
        Assert.That(open.Faces.Any(f => f.Paint == GroundPaint.Skin), Is.True, "the face of the pilot is open");
        float Wide(GroundModel3D figure) => Around(figure).High.Y - Around(figure).Low.Y;
        Assert.That(Wide(closed), Is.GreaterThan(Wide(open)));
    });

    /// <summary>Pictures to look at of power armour from outside and cut open. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Explicit("Writes pictures to look at.")]
    [Test]
    public void PicturesOfPowerArmour()
    {
        string folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "power-armour-previews");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            void Save(string name, GroundDesignViewer.Look look, float yaw, float pitch)
            {
                viewer.Looks = look;
                screen.Frame(2);
                viewer.Camera.SetView(yaw, pitch);
                screen.Frame(2);
                screen.Save(Path.Combine(folder, name + ".png"));
            }
            foreach (string design in new[] { "light-exoskeleton", "sealed-power-armour" })
            {
                OpenUnitDesigner(screen, design);
                Save(design + "-outside", GroundDesignViewer.Look.Outside, -35, 10);
                Save(design + "-outside-front", GroundDesignViewer.Look.Outside, 0, 4);
                Save(design + "-outside-rear", GroundDesignViewer.Look.Outside, 145, 15);
                Save(design + "-cutaway", GroundDesignViewer.Look.Cutaway, -80, 6);
                Save(design + "-cutaway-front", GroundDesignViewer.Look.Cutaway, -20, 6);
            }
            TestContext.Out.WriteLine(folder);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
