using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Tests;

/// <summary>
/// The snapshot carries what the map needs to draw true-scale outlines: each ship's design hull outline (shared per
/// design, so projections compare equal) and each missile's body size. Uses the Sol Flashpoint fight at Ceres.
/// </summary>
[TestFixture]
[NonParallelizable]
public class MapOutlineSnapshotTests
{
    [Test, Timeout(600_000)]
    public void ShipsCarryTheirHullOutline_AndMissilesTheirBodySize()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.ExpanseFlashpoint", 12345);
        created.Game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        var game = created.Game;
        var system = created.System;
        var start = game.TimePulse.GameGlobalDateTime;
        var medina = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Single(s => s.DebuggerDisplay.Contains("OPAS Medina"));
        var projector = new Pulsar4X.Engine.Api.GameProjector(game);

        game.TimePulse.TimeStep(start.AddSeconds(5));
        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);

        var first = projector.ProjectSystem(system, medina.FactionOwnerID);
        var second = projector.ProjectSystem(system, medina.FactionOwnerID);

        var ships = first.Entities.Where(e => e.HasView<ShipView>()).ToList();
        Assert.That(ships, Is.Not.Empty);
        foreach (var ship in ships)
        {
            var view = ship.GetView<ShipView>()!;
            Assert.That(view.HullOutlineM, Is.Not.Null, $"ship {ship.Id} {view.DesignName} ({ship.Relation}) has a hull outline");
            Assert.That(view.HullOutlineM!.Count, Is.GreaterThanOrEqualTo(6));
            Assert.That(view.HullOutlineM.Count % 2, Is.EqualTo(0), "flat x,y pairs");
            Assert.That(view.HullLengthM, Is.GreaterThan(1), "metres, true scale");
            Assert.That(view.HullWidthM, Is.GreaterThan(0.5));
            var again = second.Entities.Single(e => e.Id == ship.Id).GetView<ShipView>()!;
            Assert.That(ReferenceEquals(view.HullOutlineM, again.HullOutlineM), Is.True, "the outline array is shared across projections");
        }
        TestContext.Out.WriteLine(string.Join(", ", ships.Select(s => s.GetView<ShipView>()!).Select(v => $"{v.DesignName} {v.HullLengthM:F1}x{v.HullWidthM:F1} m")));

        var missiles = first.Entities.Where(e => e.HasView<ProjectileView>()).ToList();
        Assert.That(missiles, Is.Not.Empty, "Medina launched missiles");
        foreach (var m in missiles)
        {
            var p = m.GetView<ProjectileView>()!;
            Assert.That(p.BodyLengthM, Is.GreaterThan(0.1));
            Assert.That(p.BodyRadiusM, Is.GreaterThan(0.01));
            Assert.That(p.BodyLengthM / (2 * p.BodyRadiusM), Is.EqualTo(4).Within(1e-9));
        }
    }
}
