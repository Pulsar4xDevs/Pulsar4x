using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies.Layout;
using Pulsar4X.Ships.Layout;

namespace Pulsar4X.Tests;

/// <summary>Item 74: Pad 0 outside the shipyard slipway exit, and launches drawn from the pad the engine assigned.</summary>
[TestFixture]
public class Item74PadAlignmentTests
{
    [Test]
    public void Pad0_StandsOnTheSlipwayAxis_JustOutsideItsOpenEnd_MirroredOrNot()
    {
        foreach (var scene in ColonyLayoutPreviews.Scenes())
        {
            var layout = scene.Layout;
            foreach (var complex in layout.Complexes.Where(c => c.DefinitionId == "spaceport-complex"))
            {
                var yard = layout.Plots.Where(p => p.ComplexId == complex.Id && p.Role == "shipyard" && p.Footprint != null)
                    .OrderBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
                if (yard?.Footprint is not { } fp || complex.LaunchPads.Count == 0)
                    continue;
                var along = new Vec2(Math.Cos(fp.HeadingRad), Math.Sin(fp.HeadingRad));
                var exit = fp.Centre - along * (fp.Length / 2);
                var pad = complex.LaunchPads[0].PositionM;
                var d = pad - exit;
                double outAlong = -(d.X * along.X + d.Y * along.Y);
                double sideways = Math.Abs(d.X * along.Y - d.Y * along.X);
                Assert.That(sideways, Is.LessThan(1), $"{scene.Name}: Pad 0 is on the slipway axis");
                Assert.That(outAlong, Is.GreaterThan(40).And.LessThan(120), $"{scene.Name}: Pad 0 is just outside the open end");
                Assert.That(complex.ReservedBoundary.Count, Is.EqualTo(4));
                Assert.That(ColonyGeometry.Contains(complex.ReservedBoundary, pad), $"{scene.Name}: Pad 0 is inside the reserved plot");
            }
        }
    }

    [Test]
    public void DrawnPad_FollowsTheEnginePadKey_AndRepeatsWhenMoreEnginePadsThanDrawn()
    {
        var pads = new[]
        {
            new ColonyLaunchPadView("c", new ColonyPointView(0, 0), 1),
            new ColonyLaunchPadView("c", new ColonyPointView(100, 0), 1),
            new ColonyLaunchPadView("c", new ColonyPointView(200, 0), 1),
        };
        var view = new ColonyLayoutView(300, 60, Array.Empty<ColonyLotView>())
        {
            Saved = new ColonySavedLayoutView(1, Array.Empty<ColonyPlotView>(), Array.Empty<ColonyWayView>(), Array.Empty<ColonyWaterLineView>(), Array.Empty<ColonyOutlineView>()) { LaunchPads = pads },
        };
        var industry = new IndustryView(Array.Empty<ProductionLineView>())
        {
            Pads = new[] { new LaunchPadStateView(1, true) { Id = "a" }, new LaunchPadStateView(1, true) { Id = "a#2" }, new LaunchPadStateView(1, true) { Id = "a#3" }, new LaunchPadStateView(1, true) { Id = "a#4" } },
        };
        Assert.That(ShipBuildScene.DrawnPadFor(view, industry, "a")!.Position.X, Is.EqualTo(0), "engine pad 0 is Pad 0");
        Assert.That(ShipBuildScene.DrawnPadFor(view, industry, "a#2")!.Position.X, Is.EqualTo(100));
        Assert.That(ShipBuildScene.DrawnPadFor(view, industry, "a#3")!.Position.X, Is.EqualTo(200));
        Assert.That(ShipBuildScene.DrawnPadFor(view, industry, "a#4")!.Position.X, Is.EqualTo(0), "a fourth engine pad repeats from Pad 0");
        Assert.That(ShipBuildScene.DrawnPadFor(view, industry, "")!.Position.X, Is.EqualTo(0), "unknown pad: Pad 0");
    }
}
