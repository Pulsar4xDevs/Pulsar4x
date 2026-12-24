using System.Linq;
using System.Numerics;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

public partial class ArmyTests
{
    /// <summary>
    /// Fire was a button far under the picture that only counted, and nothing was seen of its shots. Pressed here with the mouse, with an
    /// anti-tank gun as the other design, as a player does.
    /// </summary>
    [Test]
    public void TestFire_WithAnAntiTankGun_ShowsItsShotInThePicture()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            FunctionBar.GetInstance().SetActive();
            var window = GroundForcesWindow.GetInstance();
            window.Open(GroundForcesWindow.View.Designer);
            screen.Frame(3);
            var designer = typeof(GroundForcesWindow).GetField("_designer", HeadlessClient.Any)!.GetValue(window)!;
            foreach (var (name, value) in new (string, object)[] { ("_species", ""), ("_parts", _heavyTank.ToList()), ("_against", "anti-tank-gun") })
                typeof(GroundUnitDesigner).GetField(name, HeadlessClient.Any)!.SetValue(designer, value);
            screen.Frame(3);
            bool Fired() => viewer.Shot != null || typeof(GroundDesignViewer).GetField("_firing", HeadlessClient.Any)!.GetValue(viewer) != null;
            // Down past the picture, till the button is met.
            for (float y = 600; y < 700 && !Fired(); y += 8)
                screen.Click(935, y);
            Assert.That(Fired(), Is.True, "the button is under the picture");
            for (int i = 0; i < 1200 && viewer.Shot == null; i++)
            {
                Thread.Sleep(50);
                screen.Frame();
            }
            Assert.That(viewer.Shot, Is.Not.Null);
            Assert.That(typeof(GroundDesignViewer).GetField("_round", HeadlessClient.Any)!.GetValue(viewer), Is.EqualTo("round-75mm-ap"), "the anti-tank gun's round");
            // Played to its end.
            screen.Frame(240);
            var drawn = (XRayRenderer)typeof(GroundDesignViewer).GetField("_xray", HeadlessClient.Any)!.GetValue(viewer)!;
            Vector2 Of(string field) => (Vector2)typeof(XRayCamera).GetField(field, HeadlessClient.Any)!.GetValue(viewer.Camera)!;
            var (min, max) = (Of("_vpMin"), Of("_vpMin") + Of("_vpSize"));
            var line = drawn.Prims.Where(p => p.Kind == XRayRenderer.PrimKind.Line && p.Col == XRayRenderer.RayStyle("shell").Col).ToList();
            Assert.That(line.Any(p => Vector2.Clamp(p.B, min, max) == p.B), Is.True, "the way of the shot ends in the picture");
            Assert.That(drawn.Prims.Any(p => p.Kind == XRayRenderer.PrimKind.Text && Vector2.Clamp(p.A, min, max) == p.A), Is.True, "and it says what became of it");
            Assert.That(min.Y, Is.GreaterThan(0));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
        }
    }
}
