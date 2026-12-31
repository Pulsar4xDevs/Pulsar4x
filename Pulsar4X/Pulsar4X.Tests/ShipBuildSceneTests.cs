using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>
/// Item 62 live (<see cref="ShipBuildScene"/>): the build drawn at a pinned colony or station follows its shipyard's ship job or a
/// Launch panel replay, the cradle stands on the lot after the Spaceport, and a hull leaving the yard starts a launch that runs out.
/// </summary>
[TestFixture, NonParallelizable]
public class ShipBuildSceneTests
{
    [SetUp]
    public void Reset()
    {
        ShipBuildScene.Clear();
        // Ends any replay a test left playing.
        ShipBuildReplay.Start(-1, "", -1000);
        ShipBuildReplay.Progress(0);
    }

    static IndustryJobView Job(string design, double percent, int completed = 0)
        => new("j-" + design, design, completed, 5, false, "Processing", false, percent, 100) { DesignId = design };

    static IndustryView Industry(bool orbital, params YardHullView[] hulls)
        => new(new[]
        {
            new ProductionLineView("factory", "Factory", 10) { Jobs = new[] { Job("widget", 80) } },
            new ProductionLineView("yard", "Yard", 10) { IsShipyard = true, IsOrbital = orbital, Jobs = new[] { Job("frigate", 42) }, Hulls = hulls },
        });

    [Test]
    public void ColonyBuild_FollowsTheShipJob_AndAReplayOverridesIt()
    {
        var industry = Industry(false);
        Assert.That(ShipBuildScene.Build(7, industry, false, 100), Is.EqualTo(("frigate", 0.42)));
        Assert.That(ShipBuildScene.Build(7, industry, true, 100), Is.Null, "a ground yard is not a station's");

        ShipBuildReplay.Start(7, "corvette", 100);
        var replay = ShipBuildScene.Build(7, industry, false, 100 + ShipBuildReplay.Seconds / 2);
        Assert.That(replay?.DesignId, Is.EqualTo("corvette"));
        Assert.That(replay!.Value.Progress, Is.EqualTo(0.5).Within(1e-9));
        Assert.That(ShipBuildScene.Build(8, industry, false, 106), Is.EqualTo(("frigate", 0.42)), "the replay is at colony 7 only");

        // Over: back to the job, and the replayed hull launches.
        Assert.That(ShipBuildScene.Build(7, industry, false, 100 + ShipBuildReplay.Seconds + 1), Is.EqualTo(("frigate", 0.42)));
        Assert.That(ShipBuildScene.LaunchPhase(7, 113)?.Run.DesignId, Is.EqualTo("corvette"));
    }

    [Test]
    public void StationBuild_FollowsItsOrbitalYard_ClampsRetractAndLightsComeOnAtTheEnd()
    {
        var industry = Industry(true);
        var build = ShipBuildScene.Build(3, industry, true, 0);
        Assert.That(build, Is.EqualTo(("frigate", 0.42)));
        Assert.That(ShipBuildScene.Build(3, industry, false, 0), Is.Null);

        var holding = ShipAssembly.At(build!.Value.Progress);
        var arms = ShipAssembly.Clamps(-50, 50, 10, holding);
        Assert.That(arms, Has.Count.EqualTo(6));
        Assert.That(Math.Abs(arms[0].Tip.Y), Is.EqualTo(10).Within(1e-9), "closed on the hull while building");
        Assert.That(holding.Lights, Is.EqualTo(0));

        var reveal = ShipAssembly.At(0.985);
        Assert.That(Math.Abs(ShipAssembly.Clamps(-50, 50, 10, reveal)[0].Tip.Y), Is.GreaterThan(10).And.LessThan(18));
        Assert.That(reveal.Lights, Is.GreaterThan(0).And.LessThan(1));
    }

    [Test]
    public void Yard_IsTheLotAfterTheSpaceport_ElseBesideThePad()
    {
        static ColonyLotView Lot(string kind, double x)
            => new("d-" + kind, kind, kind, kind, 1, 1, 40, 40, 10, 1000, x - 20, -20, 40, 40, new[] { new ColonyCellView(x, 0, 1) },
                Array.Empty<ColonyZoneView>());
        var pad = new ColonyPadAnchor(10, 5, 3, ColonyPadSource.SpaceportPad);
        var layout = new ColonyLayoutView(300, 60, new[] { Lot("farm", 0), Lot("spaceport", 60), Lot("industry", 120) });
        Assert.That(ShipBuildScene.YardOf(layout, pad), Is.EqualTo(new ColonyPadAnchor(120, 0, 3, ColonyPadSource.SpaceportPad)));
        Assert.That(ShipBuildScene.YardOf(null, pad).EastM, Is.EqualTo(10 + ShipBuildScene.YardFallbackEastM));
    }

    [Test]
    public void HullLeavingTheYard_StartsALaunch_ThatTicksAndEnds()
    {
        var hull = new YardHullView("frigate", "Frigate", "Frigate 1", 1000, "");
        ShipBuildScene.Watch(5, Industry(false, hull), 10);
        Assert.That(ShipBuildScene.LaunchPhase(5, 10), Is.Null, "nothing has left yet");

        ShipBuildScene.Watch(5, Industry(false), 11);
        var start = ShipBuildScene.LaunchPhase(5, 11);
        Assert.That(start?.Run.DesignId, Is.EqualTo("frigate"));
        Assert.That(start!.Value.Phase, Is.EqualTo(0));

        double mid = 11 + 0.5 * ShipBuildScene.LaunchSeconds;
        var phase = ShipBuildScene.LaunchPhase(5, mid)!.Value.Phase;
        Assert.That(phase, Is.EqualTo(0.5).Within(1e-9));
        var pose = HullLaunchFlight.Pose(phase, 120, 8);
        Assert.That(pose.Stage, Is.EqualTo(HullLaunchStage.Separated));
        Assert.That(pose.Boosters, Has.Count.EqualTo(6));

        Assert.That(ShipBuildScene.LaunchPhase(5, 11 + ShipBuildScene.LaunchSeconds + 0.1), Is.Null, "over and forgotten");

        // A ship job finishing with no hull waiting went straight up.
        ShipBuildScene.Watch(6, new IndustryView(new[] { new ProductionLineView("y", "Y", 1) { IsShipyard = true, Jobs = new[] { Job("scout", 10) } } }), 0);
        ShipBuildScene.Watch(6, new IndustryView(new[] { new ProductionLineView("y", "Y", 1) { IsShipyard = true, Jobs = new[] { Job("scout", 0, 1) } } }), 1);
        Assert.That(ShipBuildScene.LaunchPhase(6, 1)?.Run.DesignId, Is.EqualTo("scout"));
    }
}
