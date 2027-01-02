using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.GroundCombat;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Sets of tracks in the unit designer, with the mouse.</summary>
public partial class ArmyTests
{
    [Test]
    public void ATrackThatIsAdded_IsAnotherSet_WithItsOwnSettingsAndPlace()
    {
        var world = new World(_start);
        using var screen = new HeadlessClient(world.Game, world.Colony("Red home").FactionOwnerID, 1360, 1500);
        var before = GroundUnitDesigner.Picture;
        var viewer = new GroundDesignViewer();
        GroundUnitDesigner.Picture = viewer;
        try
        {
            var units = OpenUnitDesigner(screen, "tank");
            var hull = Field<GroundHullEditor>(units, "_hull");
            List<GroundPlacedPartView> Tracks() => hull.Made!.Parts.Where(p => p.Place.Component == "tank-track").ToList();
            Dictionary<string, double> Set() => Field<Dictionary<string, Dictionary<string, double>>>(units, "_fittings")["tank-track"];
            PickCategory(screen, "Running Gear");
            screen.Click("add-tank-track");
            Assert.That(Field<List<string>>(units, "_parts").Count(p => p == "tank-track"), Is.EqualTo(2));
            Assert.That(Tracks().Select(t => t.Set), Is.EqualTo(new[] { 1, 1, 2, 2 }));
            Assert.That(Field<GroundDesignStats>(units, "_stats").Problem, Is.Empty);
            Assert.That(viewer.Shown!.Model.Modules.Count(m => m.SlotId.StartsWith("tank-track.")), Is.EqualTo(4), "all are in the picture");

            // The second set gets more wheels, and the first stays as it was.
            screen.Click("row-tank-track");
            screen.Click("fitting-set-2");
            Assert.That(hull.Picked?.SlotId, Is.EqualTo("tank-track.3"));
            screen.Click("fitting-Wheels");
            Assert.That(Set().Keys, Is.EqualTo(new[] { "Wheels.2" }));
            double wheels = Set()["Wheels.2"];
            Assert.That(Tracks()[2].SizeM[0], Is.GreaterThan(Tracks()[0].SizeM[0]));
            Assert.That(Tracks()[3].SizeM, Is.EqualTo(Tracks()[2].SizeM));

            // To the front, both sides of it, and only that set.
            Assert.That(screen.Items.Keys, Does.Contain("place-X").And.Contain("place-Y").And.Not.Contain("place-Z"));
            var (first, second) = (Tracks()[0].Place, Tracks()[2].Place);
            ClickStep(screen, "place-X");
            Assert.That(Tracks().Skip(2).Select(t => t.Place.XM), Is.All.EqualTo(second.XM + 0.1).Within(0.0011));
            Assert.That(Tracks()[3].Place.YM, Is.EqualTo(-Tracks()[2].Place.YM));
            Assert.That(Tracks()[0].Place, Is.EqualTo(first));
            var moved = Tracks()[2].Place;

            // Without the first set the second is the first, as it was set and where it was put.
            screen.Click("fitting-set-1");
            screen.Click("inspect-remove");
            Assert.That(Tracks(), Has.Count.EqualTo(2));
            Assert.That(Set(), Is.EqualTo(new Dictionary<string, double> { ["Wheels.1"] = wheels }));
            Assert.That((Tracks()[0].Place.XM, Tracks()[0].Place.YM), Is.EqualTo((moved.XM, moved.YM)));
        }
        finally
        {
            GroundUnitDesigner.Picture = before;
            CloseUnitDesigner(screen);
        }
    }
}
