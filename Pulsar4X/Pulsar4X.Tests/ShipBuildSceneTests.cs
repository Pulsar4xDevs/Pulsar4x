using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;
using Pulsar4X.Tests.GroundCombat;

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
    public void Yard_IsTheSavedShipyardPlot_NotTheLotAfterTheSpaceport_AndLaunchesTakeTheStoredDownrange()
    {
        static ColonyLotView Lot(string kind, double x)
            => new("d-" + kind, kind, kind, kind, 1, 1, 40, 40, 10, 1000, x - 20, -20, 40, 40, new[] { new ColonyCellView(x, 0, 1) },
                Array.Empty<ColonyZoneView>());
        static ColonyPlotView Plot(string role, string status, string? design)
            => new("c-" + role, status, role, "c", status == "Built" ? "i-" + role : null, design, new ColonyPointView(0, 0), 40, 40, 0.3, null, 0, 0);
        var pad = new ColonyPadAnchor(10, 5, 3, ColonyPadSource.SpaceportPad);
        var lots = new[] { Lot("farm", 0), Lot("spaceport", 60), Lot("industry", 120), Lot("shipyard", 240) };
        var none = Array.Empty<ColonyWayView>();
        ColonyLayoutView With(params ColonyPlotView[] plots)
            => new(300, 60, lots) { Saved = new ColonySavedLayoutView(1, plots, none, Array.Empty<ColonyWaterLineView>(), Array.Empty<ColonyOutlineView>()) };

        var built = With(Plot("spaceport", "Built", "d-spaceport"), Plot("shipyard", "Built", "d-shipyard"));
        Assert.That(ShipBuildScene.YardOf(built, pad), Is.EqualTo(new ColonyPadAnchor(240, 0, 3, ColonyPadSource.SpaceportPad)), "the saved shipyard's lot");
        // A reserved, unbuilt shipyard slot is no yard, and nor is the lot listed after the Spaceport.
        var reserved = With(Plot("spaceport", "Built", "d-spaceport"), Plot("shipyard", "Reserved", null));
        Assert.That(ShipBuildScene.YardOf(reserved, pad).EastM, Is.EqualTo(10 + ShipBuildScene.YardFallbackEastM));
        Assert.That(ShipBuildScene.YardOf(new ColonyLayoutView(300, 60, lots), pad).EastM, Is.EqualTo(10 + ShipBuildScene.YardFallbackEastM));
        Assert.That(ShipBuildScene.YardOf(null, pad).EastM, Is.EqualTo(10 + ShipBuildScene.YardFallbackEastM));

        var stored = built with { Saved = built.Saved! with { LaunchPads = new[] { new ColonyLaunchPadView("c", new ColonyPointView(1, 2), 2.0) } } };
        Assert.That(ShipBuildScene.DownrangeOf(stored, pad, ShipBuildScene.YardOf(stored, pad)), Is.EqualTo(2.0), "the pad's stored downrange heading");
        var away = ShipBuildScene.DownrangeOf(built, pad, new ColonyPadAnchor(10, 50, 3, ColonyPadSource.SpaceportPad));
        Assert.That(away, Is.EqualTo(-Math.PI / 2).Within(1e-9), "without a stored pad, away from the yard");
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

    /// <summary>
    /// Pictures of the live layer (<see cref="PlanetaryTrafficLayer.UpdateBuilds"/>) at a start game's colony and one of its ships, a
    /// replay and a launch set going, in the folder in PULSAR_SHOTS or the one for temporary files. Checks only that each is drawn.
    /// </summary>
    [Test, Explicit, Category("Slow")]
    public void Draw()
    {
        string folder = Environment.GetEnvironmentVariable("PULSAR_SHOTS") ?? System.IO.Path.GetTempPath();
        var (game, faction, colony) = LaunchPanelTests.Start();
        using var screen = new HeadlessClient(game, faction.Id, 1280, 720);
        screen.Client.Update();
        var system = screen.Client.Galaxy.GetSystem(colony.Manager!.ManagerID)!;
        var site = system.GetEntity(colony.Id)!.GetView<ColonyView>()!;
        int planetId = site.PlanetEntityId!.Value;
        var planet = system.GetEntity(planetId)!;
        double radiusM = planet.GetView<MassVolumeView>()!.RadiusMetres;
        var planetAt = new Pulsar4X.Orbital.Vector3(1.49e11, 2.1e9, 0);
        var body = new SysBodyIcon(planet, system.SystemId, new StaticPosition(planetAt), radiusM / 1.495978707e11);
        var bodies = new System.Collections.Generic.Dictionary<int, Icon> { [planetId] = body };
        var ships = new System.Collections.Generic.Dictionary<int, Icon>();
        const string design = "default-ship-design-freighter";
        var siteAt = FerryGround.Of(planetAt, body.SurfaceInWorld(site.SiteLatitudeDeg!.Value, site.SiteLongitudeDeg!.Value),
            ColonyPadAnchor.SiteCentre).PadM;
        var traffic = new PlanetaryTrafficLayer();
        var camera = new Camera(() => new Vector2(1280, 720));
        double Wall() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        void Shot(string name, int pinned, Pulsar4X.Orbital.Vector3 at, double pxPerM)
        {
            // A colony is pinned on its ground, as the map pins it: on the planet's centre, held over the site.
            bool ground = pinned == colony.Id;
            camera.PinToPositionForTest(pinned, new StaticPosition(ground ? planetAt : at));
            camera.PinnedOnSurface = ground;
            camera.RenderZoom = 1;
            camera.SetZoomLevel((float)(pxPerM * 1.495978707e11));
            camera.SnapView();
            if (ground)
            {
                camera.FaceSite();
                var held = new SurfaceSite(planetAt, body.SurfaceInWorld(site.SiteLatitudeDeg!.Value, site.SiteLongitudeDeg!.Value));
                camera.HoldSite(held);
                camera.HoldSite(held);
            }
            // The design's model comes on a background task: a few frames for it.
            for (int k = 0; k < 40 && (k < 3 || traffic.BuildsDrawn == 0); k++)
            {
                var matrix = camera.GetZoomMatrix();
                body.OnFrameUpdate(matrix, camera);
                foreach (var icon in ships.Values)
                    icon.OnFrameUpdate(matrix, camera);
                // As the map does each frame: the traffic first (which clears the last frame's), then the builds.
                traffic.Update(system, camera, DateTime.Now, ships, bodies, new System.Collections.Generic.HashSet<int>());
                traffic.UpdateBuilds(screen.Client, system, camera, ships, bodies, null);
                System.Threading.Thread.Sleep(50);
            }
            screen.Map = r =>
            {
                body.Draw(r, camera);
                foreach (var icon in ships.Values)
                    icon.Draw(r, camera);
                traffic.Draw(r);
            };
            screen.Frame(2);
            screen.Save(System.IO.Path.Combine(folder, name));
            Assert.That(traffic.BuildsDrawn, Is.EqualTo(1), name);
        }

        ShipBuildReplay.Start(colony.Id, design, Wall() - 0.7 * ShipBuildReplay.Seconds);
        Shot("item62-live-colony-build.png", colony.Id, siteAt, 0.35);

        ShipBuildReplay.Start(-1, "", -1000);
        ShipBuildScene.StartLaunch(colony.Id, design, Wall() - 0.45 * ShipBuildScene.LaunchSeconds);
        Shot("item62-live-launch.png", colony.Id, siteAt, 0.12);

        ShipBuildScene.Clear();
        var stationAt = planetAt + new Pulsar4X.Orbital.Vector3(radiusM + 400e3, 0, 0);
        int stationId = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>())
            .First(s => s.FactionOwnerID == faction.Id && system.GetEntity(s.Id) != null).Id;
        ships[stationId] = new ShipIcon(new StaticPosition(stationAt), null, (200, 200, 200), null);
        ShipBuildReplay.Start(stationId, design, Wall() - 0.985 * ShipBuildReplay.Seconds);
        Shot("item62-live-station-build.png", stationId, stationAt, 3);
        screen.Map = null;
    }

    [TestCase(0.0)]
    [TestCase(45.0)]
    [TestCase(90.0)]
    [TestCase(180.0)]
    [TestCase(270.0)]
    public void StationGantryBasis_RotatesWithStationHeading(double deg)
    {
        double rad = deg * Math.PI / 180.0;
        var (forward, side, up) = ShipBuildScene.StationBasis(rad);

        Assert.That(forward.X, Is.EqualTo(Math.Cos(rad)).Within(1e-9));
        Assert.That(forward.Y, Is.EqualTo(Math.Sin(rad)).Within(1e-9));
        Assert.That(forward.Z, Is.EqualTo(0).Within(1e-9));

        Assert.That(side.X, Is.EqualTo(-Math.Sin(rad)).Within(1e-9));
        Assert.That(side.Y, Is.EqualTo(Math.Cos(rad)).Within(1e-9));
        Assert.That(side.Z, Is.EqualTo(0).Within(1e-9));

        Assert.That(up, Is.EqualTo(new Vector3(0, 0, 1)));
        // Orthonormal: forward . side == 0
        Assert.That(forward.X * side.X + forward.Y * side.Y, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void StationGantryBasis_FollowsTurnInProgress_AndFallsBackToDefaultHeading()
    {
        // Default heading when null or non-finite -> +X / +Y / +Z
        foreach (double? missing in new double?[] { null, double.NaN, double.PositiveInfinity })
        {
            var (f, s, u) = ShipBuildScene.StationBasis(missing);
            Assert.That(f, Is.EqualTo(new Vector3(1, 0, 0)));
            Assert.That(s, Is.EqualTo(new Vector3(0, 1, 0)));
            Assert.That(u, Is.EqualTo(new Vector3(0, 0, 1)));
        }

        // Turn in progress via ShipAttitude: basis matches intermediate smoothed heading
        var attitude = new ShipAttitude();
        attitude.Update(0.0, 0.0);
        double mid = attitude.Update(Math.PI / 2, 0.5)!.Value; // partway from 0° toward 90°
        Assert.That(mid, Is.GreaterThan(0.05).And.LessThan(Math.PI / 2 - 0.05));
        var (mf, ms, _) = ShipBuildScene.StationBasis(mid);
        Assert.That(Math.Atan2(mf.Y, mf.X), Is.EqualTo(mid).Within(1e-9));
        Assert.That(mf.X * ms.X + mf.Y * ms.Y, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void YardPose_UsesSavedFootprintHeading_AndSequenceFlowsEndToEndFromSlipwayToOpenCountry()
    {
        double heading = 0.65;
        double cos = Math.Cos(heading), sin = Math.Sin(heading);
        var yardCentre = new ColonyPointView(100, -40);
        var yardPlot = new ColonyPlotView("c-yard", "Built", "shipyard", "c", "i-yard", "d-yard", yardCentre, 370, 130, heading, yardCentre, 240, 80);
        var outwardRad = Math.Atan2(cos, -sin);
        var padPos = new ColonyPointView(yardCentre.X - sin * 220, yardCentre.Y + cos * 220);
        var pad = new ColonyPadAnchor(padPos.X, padPos.Y, 5, ColonyPadSource.SpaceportPad);
        var lot = new ColonyLotView("d-yard", "Shipyard", "Shipyard", "shipyard", 1, 1, 240, 80, 60, 1000, -120, -40, 240, 80,
            new[] { new ColonyCellView(0, 0, 1) },
            new[] { new ColonyZoneView("slipway", "rect", -120, -18, 60, 18, 0, null, "space-crete", 0.5) })
        {
            Solids = new[] { new ColonySolidView(0, "Box", -120, -18, 0, 60, 18, 3.6, 0) },
        };
        var saved = new ColonySavedLayoutView(1, new[] { yardPlot }, Array.Empty<ColonyWayView>(), Array.Empty<ColonyWaterLineView>(), Array.Empty<ColonyOutlineView>())
        {
            LaunchPads = new[] { new ColonyLaunchPadView("c", padPos, outwardRad) },
        };
        var view = new ColonyLayoutView(500, 500, new[] { lot }) { Saved = saved };

        var yardPose = ShipBuildScene.YardPoseOf(view, pad);
        // Slipway centre is at local (-30, 0), rotated by heading.
        Assert.That(yardPose.Anchor.EastM, Is.EqualTo(yardCentre.X - 30 * cos).Within(1e-6));
        Assert.That(yardPose.Anchor.NorthM, Is.EqualTo(yardCentre.Y - 30 * sin).Within(1e-6));
        Assert.That(yardPose.SlipwayHeadingRad, Is.EqualTo(heading).Within(1e-9));
        Assert.That(yardPose.ExitHeadingRad, Is.EqualTo(heading + Math.PI).Within(1e-9));

        double downrange = ShipBuildScene.DownrangeOf(view, pad, yardPose.Anchor);
        Assert.That(downrange, Is.EqualTo(outwardRad).Within(1e-9));

        var path = HullLaunchFlight.TransferPath((yardPose.Anchor.EastM, yardPose.Anchor.NorthM), yardPose.ExitHeadingRad, yardPose.ClearDistanceM,
            (pad.EastM, pad.NorthM), downrange);
        Assert.That(path.Count, Is.GreaterThanOrEqualTo(5));
        Assert.That(path[0].EastM, Is.EqualTo(yardPose.Anchor.EastM).Within(1e-6));
        Assert.That(path[^1].EastM, Is.EqualTo(pad.EastM).Within(1e-6));
        Assert.That(path[^1].NorthM, Is.EqualTo(pad.NorthM).Within(1e-6));

        var roll = HullLaunchFlight.SequencePose(0.10, 120, 8, pad.UpM, path, downrange);
        Assert.That(roll.Stage, Is.EqualTo(HullLaunchStage.Rollout));
        Assert.That(roll.At.UpM, Is.EqualTo(pad.UpM + 8).Within(1e-6));
        Assert.That(roll.Heading.UpM, Is.EqualTo(0).Within(1e-6));

        var erect = HullLaunchFlight.SequencePose(HullLaunchFlight.RolloutShare + 0.05, 120, 8, pad.UpM, path, downrange);
        Assert.That(erect.Stage, Is.EqualTo(HullLaunchStage.Erect));
        Assert.That(erect.Heading.UpM, Is.GreaterThan(0.1).And.LessThan(0.99));

        var ign = HullLaunchFlight.SequencePose(HullLaunchFlight.TransferShare + 0.01, 120, 8, pad.UpM, path, downrange);
        Assert.That(ign.Stage, Is.EqualTo(HullLaunchStage.Ignition));

        var climb = HullLaunchFlight.SequencePose(0.55, 120, 8, pad.UpM, path, downrange);
        Assert.That(climb.Stage, Is.EqualTo(HullLaunchStage.Climb));

        var sep = HullLaunchFlight.SequencePose(0.90, 120, 8, pad.UpM, path, downrange);
        Assert.That(sep.Stage, Is.EqualTo(HullLaunchStage.Separated));
        double movedOut = (sep.At.EastM - pad.EastM) * Math.Cos(downrange) + (sep.At.NorthM - pad.NorthM) * Math.Sin(downrange);
        Assert.That(movedOut, Is.GreaterThan(100), "pitches over downrange toward open country");
    }
}
