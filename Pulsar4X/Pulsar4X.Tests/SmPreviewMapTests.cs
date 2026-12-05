using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests;

/// <summary>
/// The SM preview map: a previewed system drawn like the main system map, in its own window, from the preview's plain
/// data. Covers the adapter (preview data to the main map's snapshots, positions and icon choices), the data the
/// engine side fills in, an off-screen draw with the main map's icon classes, and that none of it touches the live game.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SmPreviewMapTests
{
    const string Scenario = "Pulsar4x.Scenario.EarlyTech";
    const double Au = 1.495978707e11;
    static string ModsPath => Path.GetFullPath("Data");

    static Game NewGame(int seed) => GameSetup.NewFromScenario("Data", Scenario, seed).Game;

    static int UnbuiltNeighbourOfSol(Game game)
    {
        var graph = game.Galaxy!.Graph;
        return graph.LinksOf(graph.Anchor("system-sol").Id).First(id => id >= 0 && !game.Galaxy.IsBuilt(id));
    }

    static SmSystemPreview Preview(Game game, int star)
        => new EngineSmGalaxySource(() => game, () => ModsPath).BeginPreview(star, out _)!.GetAwaiter().GetResult();

    static List<List<UserOrbitSettings>> OrbitSettings()
    {
        var mtx = new List<List<UserOrbitSettings>>();
        for (int i = 0; i < Enum.GetValues<UserOrbitSettings.OrbitBodyType>().Length; i++)
        {
            mtx.Add(new List<UserOrbitSettings>());
            for (int j = 0; j < Enum.GetValues<UserOrbitSettings.OrbitTrajectoryType>().Length; j++)
                mtx[i].Add(new UserOrbitSettings());
        }
        UserOrbitSettings.ApplyMissingIconSizes(mtx);
        return mtx;
    }

    // ---- hand-made preview: the adapter alone ----------------------------------------------

    static SmMapEntity Star(int id, double massKg = 2e30)
        => new(id, BodyKind.Star, "Primary", new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), null), null,
            new MassVolumeView(massKg, 7e8, 1.4), new StarView("G", 2, "G2", "V", 5500, 1, 4.6e9, 0.9, 1.4) { SpectralTypeIndex = 4 }, null);

    static SmMapEntity Body(int id, BodyKind kind, double aM, int? parent, double x, double y = 0, double e = 0.1, double mu = 1.3e20)
        => new(id, kind, "Body " + id, new PositionView(new Vec3(x, y, 0), new Vec3(x, y, 0), parent),
            new OrbitView(aM / 1000, e, 1e7, parent) { SemiMajorAxisM = aM, StandardGravParameter = mu },
            new MassVolumeView(6e24, 6.4e6, 5.5), null,
            new BodyView("Terrestrial", 9.8, 15, TimeSpan.FromHours(24), 23, "Plates", 30, true));

    static SmSystemPreview HandMade() => new(5, "Test", "sys", Array.Empty<SmPreviewBody>(), Array.Empty<SmPreviewBody>(), Array.Empty<SmPreviewJumpPoint>())
    {
        Map = new[]
        {
            Star(1),
            Body(2, BodyKind.Planet, 1 * Au, 1, 1 * Au),
            Body(3, BodyKind.Planet, 5 * Au, 1, -5 * Au, e: 0.2),
            Body(4, BodyKind.Planet, 2 * Au, 1, 0, 2 * Au, e: 1.5) with { Orbit = new OrbitView(2e8, 1.5, 0, 1) { SemiMajorAxisM = -2e11, StandardGravParameter = 1e20, ParentSoiRadiusM = 1e12 } },
            Body(5, BodyKind.Planet, 3 * Au, 99, 3 * Au), // parent not in the preview
            Body(6, BodyKind.Asteroid, 0, 1, 2 * Au) with { Orbit = null },
            new SmMapEntity(7, BodyKind.Unknown, "JP to 12", new PositionView(new Vec3(4 * Au, 0, 0), new Vec3(4 * Au, 0, 0), null), null, null, null, null)
                { IsJumpPoint = true, JumpTargetStarId = 12, JumpLinked = false },
            new SmMapEntity(8, BodyKind.Unknown, "Nothing to draw", null, null, null, null, null),
        },
    };

    [Test]
    public void ToSnapshot_CarriesTheViewsTheMainMapReads()
    {
        var planet = HandMade().Map[1];
        var snap = SmPreviewMapModel.ToSnapshot(planet);
        Assert.That(snap.Id, Is.EqualTo(2));
        Assert.That(snap.Kind, Is.EqualTo(BodyKind.Planet));
        Assert.That(snap.GetView<NameView>()!.Name, Is.EqualTo("Body 2"));
        Assert.That(snap.GetView<OrbitView>(), Is.SameAs(planet.Orbit));
        Assert.That(snap.GetView<PositionView>(), Is.SameAs(planet.Position));
        Assert.That(snap.GetView<MassVolumeView>(), Is.SameAs(planet.MassVolume));
        Assert.That(snap.GetView<BodyView>(), Is.SameAs(planet.Body));
        Assert.That(snap.HasView<JumpPointView>(), Is.False);
        Assert.That(SmPreviewMapModel.ToSnapshot(HandMade().Map[6]).HasView<JumpPointView>(), Is.True);
    }

    [Test]
    public void PositionOf_KeepsAbsoluteAndParentRelativeApart()
    {
        var moon = new SmMapEntity(9, BodyKind.Moon, "Moon", new PositionView(new Vec3(1.1e11, 2, 3), new Vec3(4e8, 5, 6), 2), null, null, null, null);
        var p = SmPreviewMapModel.PositionOf(moon);
        Assert.That((p.AbsolutePosition.X, p.AbsolutePosition.Y, p.AbsolutePosition.Z), Is.EqualTo((1.1e11, 2.0, 3.0)));
        Assert.That((p.RelativePosition.X, p.RelativePosition.Y, p.RelativePosition.Z), Is.EqualTo((4e8, 5.0, 6.0)));
        var none = SmPreviewMapModel.PositionOf(new SmMapEntity(1, BodyKind.Unknown, "", null, null, null, null, null));
        Assert.That(none.AbsolutePosition.X, Is.EqualTo(0));
    }

    [Test]
    public void Plan_MakesTheMainMapsIconChoices()
    {
        var plans = SmPreviewMapModel.Plan(HandMade()).ToDictionary(p => p.Id);
        Assert.That(plans.Keys, Is.EquivalentTo(new[] { 1, 2, 3, 4, 5, 6, 7 }), "an entity with nothing to draw is left out");
        Assert.That((plans[1].Icon, plans[1].Ring), Is.EqualTo((SmMapIconKind.Star, SmMapOrbitRing.None)));
        Assert.That((plans[2].Icon, plans[2].Ring, plans[2].OrbitParentId), Is.EqualTo((SmMapIconKind.Body, SmMapOrbitRing.Ellipse, (int?)1)));
        Assert.That(plans[4].Ring, Is.EqualTo(SmMapOrbitRing.Hyperbola), "an unbound orbit clipped by the parent's sphere of influence");
        Assert.That(plans[5].OrbitParentId, Is.Null, "a parent outside the preview is not looked up");
        Assert.That((plans[6].Icon, plans[6].Ring), Is.EqualTo((SmMapIconKind.Body, SmMapOrbitRing.None)));
        Assert.That(plans[7].Icon, Is.EqualTo(SmMapIconKind.JumpPoint));
        Assert.That(plans[2].BodyType, Is.EqualTo(UserOrbitSettings.OrbitBodyType.Planet));
        Assert.That(plans[6].BodyType, Is.EqualTo(UserOrbitSettings.OrbitBodyType.Asteroid));
    }

    [Test]
    public void Plan_SkipsOrbitsTheMainMapWouldNotDraw()
    {
        var preview = HandMade() with { };
        var noMu = Body(2, BodyKind.Planet, Au, 1, Au) with { Orbit = new OrbitView(1, 0.1, 1, 1) { SemiMajorAxisM = Au, StandardGravParameter = 0 } };
        var hyperNoSoi = Body(3, BodyKind.Planet, Au, 1, Au) with { Orbit = new OrbitView(1, 1.5, 1, 1) { SemiMajorAxisM = -Au, StandardGravParameter = 1e20 } };
        var plans = SmPreviewMapModel.Plan(preview with { Map = new[] { Star(1), noMu, hyperNoSoi } }).ToDictionary(p => p.Id);
        Assert.That(plans[2].Ring, Is.EqualTo(SmMapOrbitRing.None));
        Assert.That(plans[3].Ring, Is.EqualTo(SmMapOrbitRing.None));
    }

    [Test]
    public void FitZoom_FitsTheFarthestApoapsis()
    {
        // Farthest point: body 3 at a = 5 AU, e = 0.2, so apoapsis 6 AU. Half of 0.9 x 600 px over 6 AU.
        var preview = HandMade();
        Assert.That(SmPreviewMapModel.FitZoom(preview, 800, 600), Is.EqualTo(0.45 * 600 / 6.0).Within(1e-3));
        Assert.That(SmPreviewMapModel.Centre(preview).X, Is.EqualTo(0));
        var empty = preview with { Map = Array.Empty<SmMapEntity>() };
        Assert.That(SmPreviewMapModel.FitZoom(empty, 800, 600), Is.EqualTo(200f));
    }

    [Test]
    public void Nearest_PicksTheClosestPointWithinTheRadius()
    {
        var points = new[] { (1, 10.0, 10.0), (2, 14.0, 10.0), (3, 100.0, 100.0) };
        Assert.That(SmPreviewMapModel.Nearest(points, 13, 10, 12), Is.EqualTo(2));
        Assert.That(SmPreviewMapModel.Nearest(points, 50, 50, 12), Is.Null);
    }

    [Test]
    public void Describe_NamesKindOrbitAndJumpTarget()
    {
        var map = HandMade().Map;
        Assert.That(SmPreviewMapModel.Describe(map[1]), Does.Contain("Body 2").And.Contain("a 1 AU").And.Contain("habitable"));
        Assert.That(SmPreviewMapModel.Describe(map[6]), Does.Contain("Jump point").And.Contain("to star 12 (stub)"));
    }

    [Test]
    public void TheMapDataSurvivesTheTripOutOfTheCopy()
    {
        // The preview crosses from the throwaway load context as JSON text.
        var preview = HandMade();
        var back = JsonConvert.DeserializeObject<SmSystemPreview>(JsonConvert.SerializeObject(preview))!;
        Assert.That(JsonConvert.SerializeObject(back), Is.EqualTo(JsonConvert.SerializeObject(preview)));
        Assert.That(back.Map[1].Orbit!.SemiMajorAxisM, Is.EqualTo(Au));
        Assert.That(back.Map[0].Star!.SpectralTypeIndex, Is.EqualTo(4));
        Assert.That(back.Map[6].JumpTargetStarId, Is.EqualTo(12));
    }

    // ---- off-screen drawing with the main map's icons -------------------------------------

    static int Lit(SmPreviewMapView view, int width, int height)
    {
        int lit = 0;
        for (int y = 0; y < height; y += 2)
        for (int x = 0; x < width; x += 2)
            if (IsLit(view, x, y)) lit++;
        return lit;
    }

    static bool IsLit(SmPreviewMapView view, int x, int y)
    {
        Assert.That(view.TryReadPixel(x, y, out byte r, out byte g, out byte b), Is.True);
        return r > 40 || g > 40 || b > 40; // the background is (8, 10, 16)
    }

    static bool LitNear(SmPreviewMapView view, double cx, double cy, int radius, int width, int height)
    {
        for (int y = (int)cy - radius; y <= (int)cy + radius; y++)
        for (int x = (int)cx - radius; x <= (int)cx + radius; x++)
            if (x >= 0 && y >= 0 && x < width && y < height && IsLit(view, x, y))
                return true;
        return false;
    }

    [Test]
    public void TheHandMadeSystem_IsDrawnWithStarBodiesOrbitsAndJumpPoint()
    {
        using var view = new SmPreviewMapView(HandMade(), OrbitSettings());
        Assert.That(view.Render(400, 300), Is.True);
        Assert.That(view.Render(400, 300), Is.False, "nothing changed, so nothing is redrawn");

        var points = view.ScreenPoints().ToDictionary(p => p.Id);
        Assert.That(points.Keys, Is.EquivalentTo(new[] { 1, 2, 3, 4, 5, 6, 7 }));
        Assert.That(points[1].X, Is.EqualTo(200).Within(1), "the star is centred");
        Assert.That(points[1].Y, Is.EqualTo(150).Within(1));
        Assert.That(points[2].X, Is.GreaterThan(points[1].X), "1 AU along +x is to the right");
        Assert.That(LitNear(view, points[1].X, points[1].Y, 10, 400, 300), Is.True, "the star icon (an outline with spikes)");
        Assert.That(LitNear(view, points[2].X, points[2].Y, 3, 400, 300), Is.True, "a planet icon");
        Assert.That(LitNear(view, points[7].X, points[7].Y, 6, 400, 300), Is.True, "the jump point marker");
        // Body 3's orbit (a = 5 AU around the star) passes through the empty top of the view at 5 AU up.
        double pxPerAu = view.Camera.ZoomLevel;
        Assert.That(LitNear(view, 200 + 1 * pxPerAu, 150 - 4.9 * pxPerAu, 3, 400, 300) || Lit(view, 400, 300) > 200, Is.True, "orbit lines");
    }

    [Test]
    public void PanningAndZooming_RedrawsTheImage()
    {
        using var view = new SmPreviewMapView(HandMade(), OrbitSettings());
        view.Render(300, 300);
        var starBefore = view.ScreenPoints().Single(p => p.Id == 1);
        view.Camera.WorldOffset_m(50, 0);
        Assert.That(view.Render(300, 300), Is.True);
        var starPanned = view.ScreenPoints().Single(p => p.Id == 1);
        Assert.That(starPanned.X, Is.EqualTo(starBefore.X - 50).Within(1));
        float zoom = view.Camera.ZoomLevel;
        view.Camera.ZoomIn(150, 150);
        Assert.That(view.Render(300, 300), Is.True);
        Assert.That(view.Camera.ZoomLevel, Is.GreaterThan(zoom));
        view.Fit();
        view.Render(300, 300);
        Assert.That(view.ScreenPoints().Single(p => p.Id == 1).X, Is.EqualTo(150).Within(1));
        Assert.That(view.Render(500, 200), Is.True, "a resize redraws");
    }

    // ---- the real engine side ------------------------------------------------------------

    [Test]
    public void APreviewCarriesEveryStarBodyAndJumpPoint_ForTheMap()
    {
        var game = NewGame(631);
        var preview = Preview(game, UnbuiltNeighbourOfSol(game));
        Assert.That(preview.Map.Count(e => e.Star != null), Is.EqualTo(preview.Stars.Count));
        Assert.That(preview.Map.Count(e => e.Body != null), Is.EqualTo(preview.Bodies.Count));
        Assert.That(preview.Map.Count(e => e.IsJumpPoint), Is.EqualTo(preview.JumpPoints.Count));
        Assert.That(preview.Map.Where(e => e.IsJumpPoint).Select(e => e.JumpTargetStarId!.Value).OrderBy(x => x),
            Is.EqualTo(preview.JumpPoints.Select(j => j.TargetStarId).OrderBy(x => x)));
        Assert.That(preview.Map.All(e => e.Position != null), Is.True);
        Assert.That(preview.Date, Is.EqualTo(game.TimePulse.GameGlobalDateTime));

        var plans = SmPreviewMapModel.Plan(preview);
        Assert.That(plans.Count(p => p.Icon == SmMapIconKind.Star), Is.EqualTo(preview.Stars.Count));
        Assert.That(plans.Count(p => p.Icon == SmMapIconKind.JumpPoint), Is.EqualTo(preview.JumpPoints.Count));
        var bodiesWithOrbits = preview.Map.Where(e => e.Body != null && e.Orbit is { SemiMajorAxisM: > 0, Eccentricity: < 1, StandardGravParameter: > 0 }).ToList();
        Assert.That(bodiesWithOrbits, Is.Not.Empty);
        foreach (var body in bodiesWithOrbits)
        {
            var plan = plans.Single(p => p.Id == body.Id);
            Assert.That(plan.Ring, Is.EqualTo(SmMapOrbitRing.Ellipse), body.Name);
            Assert.That(plan.OrbitParentId, Is.EqualTo(body.Orbit!.ParentId), body.Name + " orbits a body of this preview");
        }
    }

    [Test]
    public void ThePreviewMap_IsWhatTheLiveBuildShows_AtTheSameMoment()
    {
        // The real build, made at the same moment the preview copied, has the same map: ids, orbits and positions.
        var game = NewGame(632);
        int star = UnbuiltNeighbourOfSol(game);
        var preview = Preview(game, star);
        game.Galaxy!.RequestBuild(star);
        game.Galaxy.RunPendingBuilds();
        var real = SmSystemPreviewExtractor.Extract(game, star);
        Assert.That(JsonConvert.SerializeObject(preview.Map, Formatting.Indented),
            Is.EqualTo(JsonConvert.SerializeObject(real.Map, Formatting.Indented)));
        Assert.That(preview.Date, Is.EqualTo(real.Date));
    }

    [Test]
    public void ARealPreview_IsDrawnWithEveryPlanetOnScreenAfterFit()
    {
        var game = NewGame(633);
        var preview = Preview(game, UnbuiltNeighbourOfSol(game));
        using var view = new SmPreviewMapView(preview, OrbitSettings());
        view.Render(640, 480);
        Assert.That(Lit(view, 640, 480), Is.GreaterThan(20), "something was drawn");
        var points = view.ScreenPoints().ToDictionary(p => p.Id);
        foreach (var plan in view.Plans.Where(p => p.Icon == SmMapIconKind.Star || p.BodyType == UserOrbitSettings.OrbitBodyType.Planet))
            Assert.That(view.InView(points[plan.Id].X, points[plan.Id].Y), Is.True, plan.Name + " is on screen after fit");
        var primary = view.Plans.Where(p => p.Icon == SmMapIconKind.Star).Select(p => points[p.Id]).First();
        Assert.That(LitNear(view, primary.X, primary.Y, 10, 640, 480), Is.True, "the star is drawn");
    }

    [Test]
    public void OpeningTheMap_LeavesTheLiveGameAndItsSaveByteIdentical()
    {
        var game = NewGame(634);
        int star = UnbuiltNeighbourOfSol(game);
        var preview = Preview(game, star);
        string before = Game.Save(game);
        int nextId = EntityIDGenerator.NextId;
        int systems = game.Systems.Count;

        using (var view = new SmPreviewMapView(preview, OrbitSettings()))
        {
            view.Render(640, 480);
            view.Camera.WorldOffset_m(30, -20);
            view.Camera.ZoomIn(100, 100);
            view.Render(640, 480);
            view.Fit();
            view.Render(800, 600);
            foreach (var plan in view.Plans)
                SmPreviewMapModel.Describe(view.Entity(plan.Id));
        }

        Assert.That(EntityIDGenerator.NextId, Is.EqualTo(nextId), "no entity ids were taken");
        Assert.That(game.Systems.Count, Is.EqualTo(systems), "no system was added");
        Assert.That(game.Galaxy!.IsBuilt(star), Is.False);
        Assert.That(game.Galaxy.PendingBuildIds, Is.Empty);
        Assert.That(Game.Save(game), Is.EqualTo(before), "the save is byte-identical after opening, using and closing the map");
    }
}
