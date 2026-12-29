using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Fuel tanks of different sizes in the unit designer.</summary>
public partial class ArmyTests
{
    /// <summary>The one that is picked is set, and the others, their places, their figures and the gun mount stay as they are.</summary>
    [Test]
    public void TheSizeOfOneFuelTank_IsSetAlone_AndStaysWithIt()
    {
        BattleTests.FullField();
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1360, 1400);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            const string tank = "large-fuel-tank";
            var units = OpenUnitDesigner(screen, "tank");
            viewer.Looks = GroundDesignViewer.Look.Cutaway;
            var hull = Field<GroundHullEditor>(units, "_hull");
            var properties = GroundForcesSource.Get(screen.Client).Fittings.Single(f => f.Id == "fuel-tank").Properties;
            GroundPlacedPartView Part(int n) => hull.Made!.Parts.Single(p => p.SlotId == tank + "." + n);
            double[] Lengths() => hull.Made!.Parts.Where(p => p.Place.Component == tank).OrderBy(p => p.Place.Number).Select(p => p.SizeM[0]).ToArray();
            float Drawn(int n) => Around(viewer.FiguresForTest[tank + "." + n]) is var (low, high) ? high.X - low.X : 0;
            Dictionary<string, GroundPartPlace> Places() => hull.Made!.Parts.ToDictionary(p => p.SlotId, p => p.Place);
            void Pick(int n)
            {
                hull.Pick(tank + "." + n);
                screen.Frame(3);
            }
            void OneMore()
            {
                screen.Click("tab-Design");
                screen.Click("more-" + tank);
            }
            double usual = Part(1).SizeM[0];
            OneMore();
            OneMore();
            Assert.That(Lengths(), Is.EqualTo(new[] { usual, usual, usual }));
            float drawn = Drawn(1);

            // On the middle of the sliders, with the parts to stay.
            screen.Click("tab-Design");
            screen.Click("keep-places");
            var places = Places();
            double floor = Part(2).Place.ZM - Part(2).SizeM[2] / 2;
            Pick(2);
            screen.Click("fitting-LengthM");
            screen.Click("fitting-HeightM");
            double grown = Part(2).SizeM[0];
            Assert.That(grown, Is.GreaterThan(usual + 0.1));
            Assert.That(Lengths(), Is.EqualTo(new[] { usual, grown, usual }));
            Assert.That(Part(2).Place.ZM - Part(2).SizeM[2] / 2, Is.EqualTo(floor).Within(0.001), "on the same floor");
            Assert.That(Drawn(1), Is.EqualTo(drawn).Within(0.001));
            Assert.That(Drawn(3), Is.EqualTo(drawn).Within(0.001));
            Assert.That(Drawn(2), Is.GreaterThan(drawn + 0.1));
            Assert.That(Places().Where(p => p.Value != places[p.Key]).Select(p => p.Key), Is.SubsetOf(new[] { tank + ".2" }), "nothing else moves, and nothing on the gun mount");

            // A shorter third, and out with the first: the others keep theirs, and a new one is as they all were.
            units.SetFitting(tank, properties.Single(p => p.Id == "LengthM") with { Default = usual }, 0.5, 3);
            screen.Frame(3);
            Assert.That(Lengths(), Is.EqualTo(new[] { usual, grown, 0.5 }));
            Assert.That(Field<GroundDesignStats>(units, "_stats").Fitted.Single(f => f.Id == tank).Facts.Single(f => f.Name == "Size").Value,
                Does.Contain("No. 1: ").And.Contain("No. 2: ").And.Contain("No. 3: "));
            Pick(1);
            screen.Click("inspect-remove");
            Assert.That(Lengths(), Is.EqualTo(new[] { grown, 0.5 }));
            OneMore();
            Assert.That(Lengths(), Is.EqualTo(new[] { grown, 0.5, usual }));

            // Saved, opened again and copied.
            screen.Click("keep-places");
            screen.Click("re-auto-place");
            typeof(GroundUnitDesigner).GetField("_name", HeadlessClient.Any)!.SetValue(units, "Unequal tank");
            screen.Frame(3);
            screen.Click("save-bar");
            string saved = Field<string>(units, "_saved");
            Assert.That(saved, Is.Not.Empty, Field<GroundDesignStats>(units, "_stats").Problem);
            OpenUnitDesigner(screen, "fighter-jet");
            OpenUnitDesigner(screen, saved);
            Assert.That(Lengths(), Is.EqualTo(new[] { grown, 0.5, usual }));
            screen.Click("copy-design");
            Assert.That(Lengths(), Is.EqualTo(new[] { grown, 0.5, usual }));

            // All three sizes go to all, and one goes back to how it comes without what they share.
            units.SetFitting(tank, properties.Single(p => p.Id == "OwnOxygen"), 1);
            Pick(1);
            double high = Part(1).SizeM[2];
            Assert.That(Part(2).SizeM[2], Is.Not.EqualTo(high));
            screen.Click("fitting-all-HeightM");
            Assert.That(Lengths(), Is.EqualTo(new[] { grown, grown, grown }));
            Assert.That(Enumerable.Range(1, 3).Select(n => Part(n).SizeM[2]), Is.All.EqualTo(high));
            screen.Click("fitting-reset");
            Assert.That(Lengths(), Is.EqualTo(new[] { usual, grown, grown }));
            Assert.That(Field<Dictionary<string, Dictionary<string, double>>>(units, "_fittings")[tank]["OwnOxygen"], Is.EqualTo(1));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }

    /// <summary>A picture to look at of a tank with fuel tanks of three sizes. Run by name.</summary>
    [Test, Explicit("Writes a picture to look at.")]
    public void PictureOfFuelTanksOfDifferentSizes()
    {
        string folder = Path.Combine(Path.GetTempPath(), "per-tank-size-previews");
        Directory.CreateDirectory(folder);
        BattleTests.FullField();
        var world = new World(NewWorld(retired: false));
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1920, 1080);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            const string tank = "large-fuel-tank";
            var units = OpenUnitDesigner(screen, "tank");
            for (int more = 0; more < 2; more++)
            {
                screen.Click("tab-Design");
                screen.Click("more-" + tank);
            }
            var properties = GroundForcesSource.Get(screen.Client).Fittings.Single(f => f.Id == "fuel-tank").Properties;
            foreach (var (number, id, metres) in new[] { (2, "LengthM", 1.5), (2, "HeightM", 0.5), (3, "LengthM", 0.4), (3, "WidthM", 0.5), (3, "HeightM", 1.0) })
                units.SetFitting(tank, properties.Single(p => p.Id == id), metres, number);
            viewer.Looks = GroundDesignViewer.Look.Cutaway;
            screen.Frame(2);
            Field<GroundHullEditor>(units, "_hull").Pick(tank + ".2");
            screen.Frame(3);
            viewer.Camera.SetView(125, 35);
            screen.Frame(2);
            screen.Save(Path.Combine(folder, "tank-fuel-tanks-mixed.png"));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
