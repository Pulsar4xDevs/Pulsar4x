using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>The picture of the weapon in the kit designer: its shape by the sliders, the model of that, and the window that shows it.</summary>
[TestFixture, NonParallelizable]
public class GroundKitWeaponPreviewTests
{
    const string Slugthrower = "chemical-slugthrower", Laser = "energy-weapon", Railgun = "ground-railgun";

    Game _game = null!;
    int _faction;
    IGameClient _client = null!;
    IReadOnlyList<GroundKitTemplateView> _templates = Array.Empty<GroundKitTemplateView>();

    [OneTimeSetUp]
    public void AGame()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.GroundCombatTest", NewGameRequests.DefaultMasterSeed);
        (_game, _faction) = (created.Game, created.Faction.Id);
        _client = ClientFactory.CreateLocalClient(new EngineGameServer(_game));
        Assert.That(_client.ConnectAsync(new ConnectRequest { PlayerName = "Tester", FactionId = _faction }).Result.Success, Is.True);
        _client.Update();
        _templates = _client.GetGroundForces().KitTemplates;
    }

    [OneTimeTearDown]
    public void NoGame() => _client.DisconnectAsync();

    GroundKitTemplateView Template(string id) => _templates.Single(t => t.Id == id);

    Dictionary<string, double> Values(string template, string preset, params (string Id, double Value)[] changes)
    {
        var values = new Dictionary<string, double>(Template(template).Presets.Single(p => p.Name == preset).Values);
        foreach (var (id, value) in changes)
            values[id] = value;
        return values;
    }

    /// <summary>As the window makes it, with the engine's own word on who carries it.</summary>
    GroundWeaponShape Shape(string template, string preset, params (string Id, double Value)[] changes)
    {
        var values = Values(template, preset, changes);
        return GroundWeaponShape.Of(Template(template), values, _client.PreviewGroundKit(new GroundKitSpec("", template, values)).ForSoldiers)!;
    }

    /// <summary>A model with faces, all of them finite, and all in the picture that the window opens with.</summary>
    static GroundModel3D Sound(GroundWeaponShape shape, string what = "")
    {
        var model = GroundModel3D.MakeWeapon(shape);
        Assert.That(model.Faces.Count, Is.GreaterThan(50), what);
        foreach (var face in model.Faces)
        {
            foreach (var p in new[] { face.A, face.B, face.C, face.Normal })
                Assert.That(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z), Is.True, $"{what}: {face}");
            Assert.That(face.Normal.Length(), Is.EqualTo(1).Within(0.001), $"{what}: {face}");
        }
        Assert.That(float.IsFinite(model.Muzzle.X + model.Muzzle.Z + model.HeightM), Is.True, what);
        foreach (var size in new[] { new Vector2(480, 200), new Vector2(90, 160) })
        {
            var camera = new GroundModelCamera();
            GroundWeaponPicture.Open(camera, shape);
            camera.Look(model, size);
            foreach (var p in model.Faces.SelectMany(f => new[] { f.A, f.B, f.C }))
            {
                var from = p - camera.Eye;
                float depth = Vector3.Dot(from, camera.Ahead);
                Assert.That(depth, Is.GreaterThan(camera.NearM), what);
                Assert.That(MathF.Abs(Vector3.Dot(from, camera.Right)) * camera.Focal / depth, Is.LessThan(size.X / 2), what);
                Assert.That(MathF.Abs(Vector3.Dot(from, camera.Up)) * camera.Focal / depth, Is.LessThan(size.Y / 2), what);
            }
        }
        return model;
    }

    static float LowestZ(GroundModel3D model) => model.Faces.Min(f => MathF.Min(f.A.Z, MathF.Min(f.B.Z, f.C.Z)));

    [Test]
    public void EveryPreset_HasASoundModel_AndAnEngineHasNone()
    {
        foreach (var template in _templates)
            foreach (var preset in template.Presets)
            {
                bool carried = _client.PreviewGroundKit(new GroundKitSpec("", template.Id, preset.Values)).ForSoldiers;
                var shape = GroundWeaponShape.Of(template, preset.Values, carried);
                Assert.That(shape != null, Is.EqualTo(template.Kind == "Weapon"), preset.Name);
                if (shape == null)
                    continue;
                Assert.That(shape.Carried, Is.EqualTo(carried), preset.Name);
                Assert.That(shape.Caption, carried ? Does.StartWith("Carried by a soldier") : Does.Match("^(On a gun carriage|On a vehicle|In an aircraft|Under an aircraft)"), preset.Name);
                Sound(shape, preset.Name);
            }
    }

    /// <summary>Every slider at either end, in the hand and on a carriage, whether the engine would let it or not.</summary>
    [Test]
    public void TheExtremesOfTheSliders_StayInThePicture()
    {
        foreach (var template in _templates.Where(t => t.Kind == "Weapon"))
        {
            var sliders = template.Properties.Where(p => p.Options.Count == 0 && !p.Toggle).ToList();
            foreach (bool carried in new[] { true, false })
                for (int ends = 0; ends < 1 << sliders.Count; ends++)
                {
                    var values = sliders.Select((p, i) => (p.Id, Value: (ends >> i & 1) == 0 ? p.Min : p.Max)).ToDictionary(p => p.Id, p => p.Value);
                    Sound(GroundWeaponShape.Of(template, values, carried)!, $"{template.Id} {string.Join(", ", values)}");
                }
        }
    }

    [Test]
    public void AHandheldRifle_HasItsRealBarrel_AndALongerOneGrows()
    {
        var rifle = Shape(Slugthrower, "Infantry rifle");
        Assert.That((rifle.Kind, rifle.Carried, rifle.Feed, rifle.Bolt, rifle.Optic, rifle.Support),
            Is.EqualTo((GroundWeaponKind.Gun, true, GroundWeaponFeed.Magazine, false, GroundWeaponOptic.IronSights, GroundWeaponSupport.None)));
        Assert.That(rifle.BarrelM, Is.EqualTo(0.0055f * 85).Within(0.001), "calibre x length in calibres");
        var model = Sound(rifle);
        Assert.That(model.Faces.Min(f => f.A.X), Is.LessThan(-0.2f), "a stock behind the receiver");

        var shorter = Shape(Slugthrower, "Infantry rifle", ("BarrelCalibres", 40));
        Assert.That(shorter.BarrelM, Is.EqualTo(0.22f).Within(0.001));
        Assert.That(model.Muzzle.X - Sound(shorter).Muzzle.X, Is.EqualTo(rifle.BarrelM - shorter.BarrelM).Within(0.001));
        Assert.That(shorter with { }, Is.EqualTo(Shape(Slugthrower, "Infantry rifle", ("BarrelCalibres", 40))), "the same sliders, the same shape");
        Assert.That(Shape(Slugthrower, "Infantry rifle", ("RoundsPerMinute", 5)), Is.EqualTo(rifle), "what does not show makes no new model");

        var thicker = Shape(Slugthrower, "Infantry rifle", ("CalibreMm", 8));
        Assert.That((thicker.Carried, thicker.BarrelThickM > rifle.BarrelThickM, thicker.BodyM.Z > rifle.BodyM.Z, thicker.BodyM.Y > rifle.BodyM.Y), Is.EqualTo((true, true, true, true)));
    }

    [Test]
    public void Loading_IsABolt_AMagazine_OrABeltBox()
    {
        var bolt = Shape(Slugthrower, "Sniper rifle");
        Assert.That((bolt.Bolt, bolt.Feed), Is.EqualTo((true, GroundWeaponFeed.None)));
        var machineGun = Shape(Slugthrower, "Machine gun");
        Assert.That((machineGun.Carried, machineGun.Bolt, machineGun.Feed, machineGun.Support), Is.EqualTo((true, false, GroundWeaponFeed.BeltBox, GroundWeaponSupport.Bipod)));
        var selfLoading = GroundWeaponShape.Of(Template(Slugthrower), Values(Slugthrower, "Machine gun", ("Loading", 1)), true)!;
        Vector3 box = machineGun.FeedM, magazine = selfLoading.FeedM;
        Assert.That(box.X * box.Y * box.Z, Is.GreaterThan(3 * magazine.X * magazine.Y * magazine.Z));
        Assert.That(LowestZ(Sound(machineGun)), Is.EqualTo(0).Within(0.001), "it stands on its bipod");
        Sound(selfLoading);
        Sound(bolt);
    }

    [Test]
    public void EachOpticAndSupport_LooksDifferent_ButNotOnACarriage()
    {
        var template = Template(Slugthrower);
        GroundWeaponShape Rifle(int optics, int support, bool carried = true) => GroundWeaponShape.Of(template, Values(Slugthrower, "Infantry rifle", ("Optics", optics), ("Support", support)), carried)!;
        Assert.That(Enumerable.Range(0, 4).Select(o => Rifle(o, 0).Optic), Is.EqualTo(new[] { GroundWeaponOptic.IronSights, GroundWeaponOptic.RedDot, GroundWeaponOptic.Scope, GroundWeaponOptic.Ballistic }));
        Assert.That(Enumerable.Range(0, 3).Select(s => Rifle(0, s).Support), Is.EqualTo(new[] { GroundWeaponSupport.None, GroundWeaponSupport.Bipod, GroundWeaponSupport.Tripod }));

        // Each larger than the one before: what is on the receiver, over its top.
        var plain = Rifle(0, 0);
        float Bulk(int optics)
        {
            var model = Sound(Rifle(optics, 0), $"optics {optics}");
            var over = model.Faces.SelectMany(f => new[] { f.A, f.B, f.C }).Where(p => p.Z > model.HeightM + 0.002f).ToList();
            float Wide(Func<Vector3, float> of) => over.Max(of) - over.Min(of);
            // The front post of iron sights is far from the rear one.
            return (optics == 0 ? 0.02f : Wide(p => p.X)) * Wide(p => p.Y) * Wide(p => p.Z);
        }
        Assert.That(Enumerable.Range(0, 4).Select(Bulk), Is.Ordered.Ascending);

        int Feet(int support) => Sound(Rifle(0, support), $"support {support}").Faces.Where(f => MathF.Abs(f.A.Z) + MathF.Abs(f.B.Z) + MathF.Abs(f.C.Z) < 1e-5f)
            .Select(f => (MathF.Sign(f.A.X - plain.BodyM.X), MathF.Sign(f.A.Y))).Distinct().Count();
        Assert.That(new[] { Feet(0), Feet(1), Feet(2) }, Is.EqualTo(new[] { 0, 2, 3 }));

        Assert.That(Rifle(3, 2, false), Is.EqualTo(Rifle(0, 0, false)), "a carriage aims and steadies it already");
    }

    [Test]
    public void TooHeavyForASoldier_OrIndirect_IsOnACarriage()
    {
        var rifle = Shape(Slugthrower, "Infantry rifle");
        var heavy = Shape(Slugthrower, "Infantry rifle", ("CalibreMm", 30));
        Assert.That((heavy.Carried, heavy.Bolt, heavy.Carriage > 0, rifle.Carriage), Is.EqualTo((false, false, true, 0f)));
        Assert.That((rifle.Caption, heavy.Caption), Is.EqualTo(($"Carried by a soldier. The barrel is {0.4675f:0.00} m long.", $"On a gun carriage. The barrel is {2.55f:0.00} m long.")));

        var gun = Shape(Slugthrower, "Anti-tank gun");
        Assert.That(gun.BarrelM, Is.EqualTo(3.45f).Within(0.001));
        var model = Sound(gun);
        Assert.That(model.Muzzle.Z, Is.LessThan(1.5f), "it fires straight ahead");
        Assert.That(LowestZ(model), Is.EqualTo(0).Within(0.05), "on its wheels");

        var howitzer = Shape(Slugthrower, "Howitzer");
        Assert.That((howitzer.Carried, howitzer.Indirect), Is.EqualTo((false, true)));
        var lobs = Sound(howitzer);
        Assert.That((lobs.Muzzle.Z > 2, LowestZ(lobs) > -0.05f), Is.EqualTo((true, true)), "its barrel points up, and nothing is in the ground");
        Assert.That(Shape(Slugthrower, "Infantry rifle", ("Indirect", 1)).Carried, Is.False, "no soldier carries what lobs");
        Assert.That(Shape(Slugthrower, "Tank cannon").Carriage, Is.GreaterThan(gun.Carriage));

        // The loader of a gun on a carriage shows as well.
        var counts = Enumerable.Range(0, 3).Select(loading => Sound(Shape(Slugthrower, "Howitzer", ("Loading", loading))).Faces.Count).ToList();
        Assert.That(counts, Is.Ordered.Ascending.And.Unique);
    }

    [Test]
    public void ALaserHasALens_AndARailgunRailsWithCapacitors()
    {
        var rifle = Shape(Laser, "Laser rifle");
        Assert.That((rifle.Kind, rifle.Carried, rifle.Feed, rifle.LensM), Is.EqualTo((GroundWeaponKind.Laser, true, GroundWeaponFeed.PowerPack, 0.08f)));
        Assert.That(Sound(rifle).Faces.Any(f => f.Paint == GroundPaint.Lens), Is.True);
        Assert.That(Shape(Laser, "Laser rifle", ("ApertureMm", 120)).LensM, Is.EqualTo(0.12f));
        Assert.That(Shape(Laser, "Laser rifle", ("ApertureMm", 200)).Carried, Is.False, "too wide a lens to carry");
        Assert.That(Sound(Shape(Laser, "Laser cannon")).Faces.Any(f => f.Paint == GroundPaint.Lens), Is.True);

        var railgun = Shape(Railgun, "Heavy-weapons railgun");
        Assert.That((railgun.Kind, railgun.Carried, railgun.Feed, railgun.BarrelM), Is.EqualTo((GroundWeaponKind.Railgun, true, GroundWeaponFeed.Capacitors, 0.8f)));
        var tank = Shape(Railgun, "Tank railgun");
        Assert.That((tank.Carried, tank.BarrelM, tank.Capacitors > railgun.Capacitors), Is.EqualTo((false, 6f, true)));
        Sound(railgun);
        Sound(tank);
    }

    /// <summary>In the window: a new model only when the shape changes, painted only then or when the camera moves. With a folder in the test parameter "pictures", it leaves pictures.</summary>
    [Test]
    public void TheWindow_ShowsTheWeapon_AndPaintsItOnlyWhenItChanges()
    {
        using var screen = new HeadlessClient(_game, _faction);
        FunctionBar.GetInstance().SetActive();
        var panel = DesignPanel.GetInstance();
        var kit = GroundKitDesignWindow.GetInstance();
        panel.OpenDesigner(DesignTabs.GroundKit, null);
        var picture = kit.PictureForTest;
        foreach (string template in new[] { Slugthrower, Laser, Railgun })
            foreach (var preset in Template(template).Presets)
            {
                kit.SelectTemplate("electric-drive");
                screen.Frame();
                Assert.That(kit.ShapeForTest, Is.Null, "an engine has no picture");
                kit.SelectTemplate(template);
                foreach (var (id, value) in preset.Values)
                    kit.Set(id, value);
                screen.Frame(3);
                Assert.That(kit.ShapeForTest, Is.EqualTo(Shape(template, preset.Name)), preset.Name);
                if (TestContext.Parameters["pictures"] is { } folder)
                    screen.Save(Path.Combine(folder, $"weapon-{preset.Name.Replace(' ', '-')}.png"));
            }

        kit.SelectTemplate("electric-drive");
        kit.SelectTemplate(Slugthrower);
        screen.Frame(3);
        var (made, painted) = (picture.MadeForTest, picture.PaintedForTest);
        screen.Frame(5);
        Assert.That((picture.MadeForTest, picture.PaintedForTest), Is.EqualTo((made, painted)), "nothing has changed");
        kit.Set("RoundsPerMinute", 4);
        screen.Frame(3);
        Assert.That((picture.MadeForTest, picture.PaintedForTest), Is.EqualTo((made, painted)), "that does not show");
        kit.Set("BarrelCalibres", 60);
        screen.Frame(3);
        Assert.That((picture.MadeForTest, picture.PaintedForTest), Is.EqualTo((made + 1, painted + 1)));

        // The wheel and a right-drag over the picture, which is under the sliders.
        var io = ImGui.GetIO();
        var at = picture.OriginForTest + new Vector2(60, 60);
        io.AddMousePosEvent(at.X, at.Y);
        screen.Frame(2);
        io.AddMouseWheelEvent(0, 1);
        screen.Frame(2);
        Assert.That((picture.MadeForTest, picture.PaintedForTest), Is.EqualTo((made + 1, painted + 2)), "zoomed");
        io.AddMouseButtonEvent(1, true);
        screen.Frame();
        io.AddMousePosEvent(at.X + 40, at.Y + 10);
        screen.Frame();
        io.AddMouseButtonEvent(1, false);
        screen.Frame(2);
        Assert.That((picture.MadeForTest, picture.PaintedForTest), Is.EqualTo((made + 1, painted + 3)), "turned");

        // A low window still shows it, and one with no height to spare leaves all of it to the sliders.
        foreach (var (height, shown) in new[] { (560, true), (380, false) })
        {
            int before = picture.PaintedForTest;
            io.DisplaySize = new Vector2(1000, height);
            screen.Frame(4);
            kit.Set("BarrelCalibres", height / 10);
            screen.Frame(3);
            Assert.That(picture.PaintedForTest > before, Is.EqualTo(shown), $"{height} pixels high");
            if (TestContext.Parameters["pictures"] is { } folder)
                screen.Save(Path.Combine(folder, $"window-{height}.png"));
        }
        panel.SetActive(false);
        screen.Frame();
    }
}
