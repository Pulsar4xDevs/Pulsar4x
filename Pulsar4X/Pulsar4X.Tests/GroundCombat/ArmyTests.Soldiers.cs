using System;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The soldier of the unit designer from outside: a figure over the body that is shot at, in what the design wears and carries.</summary>
public partial class ArmyTests
{
    static readonly GroundPartShape _handgun = GroundPartShape.Of(new GroundKitTemplateView("t", "T", "Weapon", "", new[] { ("CalibreMm", 5.56), ("BarrelCalibres", 92.0), ("Loading", 1.0), ("Optics", 0.0), ("Support", 1.0), ("Indirect", 0.0) }
        .Select(p => new GroundKitPropertyView(p.Item1, p.Item1, "", "", 0, 1000, 1, p.Item2, false, false, Array.Empty<string>())).ToList(), Array.Empty<GroundKitPresetView>()), new System.Collections.Generic.Dictionary<string, double>(), Array.Empty<double>())!;

    [Test]
    public void TheSoldier_StandsOnTheGround_AsTallAsThePeople_WithBothHandsAtTheWeapon([Values(1.8f, 2.3f)] float personM) => Assert.Multiple(() =>
    {
        var (soldier, weapon) = GroundModel3D.MakeInfantry(new SoldierLook(), _handgun, personM);
        var (low, high) = Around(soldier);
        Assert.That(low.Z, Is.EqualTo(0).Within(0.01));
        Assert.That(high.Z, Is.EqualTo(personM).Within(0.02));
        Assert.That(soldier.Faces.All(f => float.IsFinite(f.A.X + f.B.Y + f.C.Z + f.Normal.X) && MathF.Abs(f.Normal.Length() - 1) < 0.01f), Is.True);
        // The bare hands, below the head: one on each side of the chest's middle.
        var skin = soldier.Faces.Where(f => f.Paint == GroundPaint.Skin && f.A.Z < 0.78f * personM).Select(f => (f.A + f.B + f.C) / 3).ToList();
        var metal = weapon!.Faces.Select(f => (f.A + f.B + f.C) / 3).ToList();
        foreach (bool rightHand in new[] { true, false })
        {
            // The right one is at the grip, nearer to the butt.
            var by = skin.OrderBy(p => Vector3.Distance(p, weapon.Muzzle)).ToList();
            var hand = rightHand ? by.TakeLast(by.Count / 3) : by.Take(by.Count / 3);
            Assert.That(hand.Min(p => metal.Min(m => Vector3.Distance(p, m))), Is.LessThan(0.09f), rightHand ? "right" : "left");
        }
        var bare = GroundModel3D.MakePart(_handgun);
        Assert.That(Around(weapon).High.Z, Is.LessThan(0.85f * personM), "below the face");
        Assert.That(weapon.Faces, Has.Count.LessThan(bare.Faces.Count), "without its bipod");
    });

    /// <summary>The figure has the armour of the design where the design has it, and is drawn outside alone. What is shot at stays as it is.</summary>
    [Test]
    public void TheSoldierOutside_WearsWhatTheDesignDoes_AndTheCutawayHasTheBodyThatIsShotAt()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            int Of(GroundPaint paint) => viewer.FiguresForTest["gear.exterior.soldier"].Count(f => f.Colour == GroundModel3D.Colour(paint, GroundPartPicture.PartColour));
            void Look(GroundDesignViewer.Look look)
            {
                viewer.Looks = look;
                screen.Frame(2);
            }
            OpenUnitDesigner(screen, "rifle-soldier");
            Look(GroundDesignViewer.Look.Outside);
            var model = viewer.Shown!.Model;
            Assert.That(viewer.FiguresForTest.Keys, Is.EquivalentTo(new[] { "gear.exterior.soldier", "gear.weapon" }));
            Assert.That(Field<DamageReplay>(viewer, "_drawn").Model!.Plates, Is.EqualTo(model.Plates), "what is shot at is as it was");
            int vest = Of(GroundPaint.Canvas), plates = Of(GroundPaint.Metal);
            Look(GroundDesignViewer.Look.Cutaway);
            Assert.That(viewer.Shown!.Model, Is.SameAs(model));
            Assert.That(viewer.FiguresForTest.Keys, Is.EquivalentTo(new[] { "gear.weapon" }), "the body that is shot at");
            viewer.Painted = false;
            Look(GroundDesignViewer.Look.Outside);
            Assert.That(viewer.FiguresForTest.Keys, Is.EquivalentTo(new[] { "gear.weapon" }), "the colours of the armour are on the plates");
            viewer.Painted = true;

            OpenUnitDesigner(screen, "rifle-soldier-armoured");
            Look(GroundDesignViewer.Look.Outside);
            Assert.That(vest, Is.Zero);
            Assert.That(Of(GroundPaint.Canvas), Is.GreaterThan(100), "a vest");
            Assert.That(Of(GroundPaint.Metal), Is.GreaterThan(plates), "plates");
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>Pictures to look at of soldiers from outside and cut open. Run by name, with a folder for them in GROUND_DESIGNER_PICTURES.</summary>
    [Explicit("Writes pictures to look at.")]
    [TestCase("rifle"), TestCase("support"), TestCase("special")]
    public void PicturesOfSoldiers(string of)
    {
        string folder = Environment.GetEnvironmentVariable("GROUND_DESIGNER_PICTURES") ?? Path.Combine(Path.GetTempPath(), "soldier-previews");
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
            void All(string name)
            {
                screen.Frame(2);
                Save(name + "-outside", GroundDesignViewer.Look.Outside, -35, 10);
                Save(name + "-outside-front", GroundDesignViewer.Look.Outside, 0, 4);
                Save(name + "-outside-rear", GroundDesignViewer.Look.Outside, 145, 15);
                Save(name + "-outside-side", GroundDesignViewer.Look.Outside, -90, 4);
                Save(name + "-cutaway", GroundDesignViewer.Look.Cutaway, -80, 6);
                Save(name + "-cutaway-front", GroundDesignViewer.Look.Cutaway, -20, 6);
            }
            foreach (var (name, design) in of switch
            {
                "rifle" => new[] { ("rifleman", "rifle-soldier"), ("armoured-rifleman", "rifle-soldier-armoured") },
                "support" => new[] { ("machine-gunner", "machine-gunner"), ("missile-gunner", "missile-gunner"), ("forward-observer", "forward-observer") },
                _ => new[] { ("assault-trooper", "assault-trooper"), ("medic", "medic"), ("laser-trooper", "laser-trooper") },
            })
            {
                OpenUnitDesigner(screen, design);
                All(name);
            }
            if (of != "rifle")
                return;
            // All of the heaviest.
            var units = OpenUnitDesigner(screen, "machine-gunner");
            var parts = Field<System.Collections.Generic.List<string>>(units, "_parts");
            parts.RemoveAll(p => p is "helmet" or "rifle-plates");
            parts.AddRange(new[] { "heavy-helmet", "heavy-plates", "limb-plates", "supply-pack" });
            screen.Frame(2);
            All("heavy-trooper");
            TestContext.Out.WriteLine(folder);
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
