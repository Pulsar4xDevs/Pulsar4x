using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>Zoom-level choice for the map "Zoom to this" command. No window or ImGui.</summary>
[TestFixture]
public class MapZoomToTests
{
    const float Viewport = 800f;

    [Test]
    public void ZoomLevel_FitsRadiusToThreeQuartersOfTheViewport()
    {
        // 1 AU radius at 800 px short side: 800 * 0.375 = 300 px, so ZoomLevel is 300 px/AU.
        // This is the same convention WarpOrderWindow uses to fit an SOI.
        float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(Distance.AuToMt(1), Viewport);
        Assert.That(zoom, Is.EqualTo(Viewport * MapZoomTo.ViewportRadiusFitFraction).Within(1e-3f));
    }

    [Test]
    public void ZoomLevel_ClampsToCameraMinAndMax()
    {
        // A huge radius would zoom out past the minimum.
        float? tooWide = MapZoomTo.ZoomLevelForWorldRadiusM(Distance.AuToMt(1e15), Viewport);
        Assert.That(tooWide, Is.EqualTo((float)Camera.MinZoomLevel).Within(1e-6f));

        // A 1 m radius would zoom in past the camera max (~1 px/metre). Zoom-to-this uses
        // that same cap; there is no tighter Zoom-to-this limit.
        float? tooTight = MapZoomTo.ZoomLevelForWorldRadiusM(1, Viewport);
        Assert.That(tooTight, Is.EqualTo((float)Camera.MaxZoomLevel).Within(1e-3f));
    }

    [Test]
    public void ZoomLevel_MoonlessPlanetIsFlooredToTheLocalNeighborhood()
    {
        // 8× Earth's radius is a tight disc view, but it is still inside the 1.5 million km
        // floor that stops small-moon zooms from freezing the map.
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        double fit = MapZoomTo.FitRadiusMetres(earth, new[] { earth });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
        float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(fit, Viewport);
        Assert.That(zoom, Is.Not.Null);
        Assert.That(zoom!.Value, Is.LessThan(200_000f));
        Assert.That(zoom.Value, Is.LessThan((float)Camera.MaxZoomLevel));
    }

    [TestCase(0d)]
    [TestCase(-100d)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void ZoomLevel_RejectsUnusableRadius(double radius)
        => Assert.That(MapZoomTo.ZoomLevelForWorldRadiusM(radius, Viewport), Is.Null);

    [Test]
    public void Body_UsesLargestChildOrbit()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var closeMoon = Body(2, BodyKind.Moon, smaM: 1e8, parentId: 1);
        var farMoon = Body(3, BodyKind.Moon, smaM: 2e9, eccentricity: 0.25, parentId: 1);
        // A ship further out must not change the body's fit.
        var ship = Ship(9, smaM: 8e9, parentId: 1);

        double fit = MapZoomTo.FitRadiusMetres(earth, new[] { earth, closeMoon, farMoon, ship });
        Assert.That(fit, Is.EqualTo(2e9 * (1 + 0.25)).Within(1));
    }

    [Test]
    public void Body_WithoutChildren_UsesAtLeastTheLocalNeighborhood()
    {
        var mars = Body(1, BodyKind.Planet, radiusM: 3_390_000);
        double fit = MapZoomTo.FitRadiusMetres(mars, new[] { mars });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
        Assert.That(fit, Is.GreaterThan(3_390_000d * MapZoomTo.BodyRadiusFactor));
    }

    [Test]
    public void Star_FitsTheSystem()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var mercury = Body(2, BodyKind.Planet, smaM: 5.8e10, parentId: 1);
        var neptune = Body(3, BodyKind.Planet, smaM: 4.5e12, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(sun, new[] { sun, mercury, neptune });
        Assert.That(fit, Is.EqualTo(4.5e12).Within(1));
    }

    [Test]
    public void Star_WithoutPlanets_FallsBackToRadius()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        double fit = MapZoomTo.FitRadiusMetres(sun, new[] { sun });
        Assert.That(fit, Is.EqualTo(696_340_000d * MapZoomTo.BodyRadiusFactor).Within(1));
    }

    [Test]
    public void Ship_UsesLocalNeighborhood_NotItsOrbit()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var ship = Ship(2, smaM: 42_000_000, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(ship, new[] { earth, ship });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Ship_WithoutAClearOrbit_UsesLocalNeighborhood_NotTheParentBody()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var moon = Body(2, BodyKind.Moon, smaM: 3.84e8, parentId: 1);
        var ship = new EntitySnapshot
        {
            Id = 3,
            Kind = BodyKind.Ship,
            Views = new IComponentView[] { new PositionView(new Vec3(0, 0, 0), new Vec3(7e6, 0, 0), 1) }
        };

        double fit = MapZoomTo.FitRadiusMetres(ship, new[] { earth, moon, ship });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Ship_OrbitInsideTheParentBody_UsesLocalNeighborhood()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var ship = Ship(2, smaM: 1_000_000, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(ship, new[] { earth, ship });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Colony_FitsTheParentBody()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var moon = Body(2, BodyKind.Moon, smaM: 3.84e8, parentId: 1);
        var colony = new EntitySnapshot
        {
            Id = 3,
            Kind = BodyKind.Colony,
            Views = new IComponentView[] { new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1) }
        };
        double fit = MapZoomTo.FitRadiusMetres(colony, new[] { earth, moon, colony });
        // Luna's 384,000 km orbit is inside the 1.5 million km floor.
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Sinope_SmallMoonlessMoon_IsFlooredToTheLocalNeighborhood()
    {
        // Sol Sinope: ~17.5 km radius, no moons. 8× radius is a ~140 km frame
        // (~3e8 px/AU) — the zoom Jon hit from the entity list + card icon.
        var jupiter = Body(1, BodyKind.Planet, radiusM: 69_911_000);
        var sinope = Body(2, BodyKind.Moon, radiusM: 17_500, smaM: 2.3939e10, eccentricity: 0.25, parentId: 1);

        double fit = MapZoomTo.FitRadiusMetres(sinope, new[] { jupiter, sinope });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));

        float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(fit, Viewport);
        float? eightTimesZoom = MapZoomTo.ZoomLevelForWorldRadiusM(17_500d * MapZoomTo.BodyRadiusFactor, Viewport);
        Assert.That(zoom, Is.Not.Null);
        Assert.That(eightTimesZoom, Is.Not.Null);
        Assert.That(eightTimesZoom!.Value, Is.GreaterThan(1_000_000f), "8× Sinope is the deep zoom that froze the map");
        Assert.That(zoom!.Value, Is.LessThan(eightTimesZoom.Value));
        Assert.That(zoom.Value, Is.LessThan((float)Camera.MaxZoomLevel));
    }

    [Test]
    public void Colony_OnAnAsteroid_UsesLocalNeighborhood()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var vesta = Body(2, BodyKind.Asteroid, radiusM: 261_385, smaM: 3.532553203265392e11, parentId: 1);
        var colony = new EntitySnapshot
        {
            Id = 3,
            Kind = BodyKind.Colony,
            Views = new IComponentView[] { new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), 2) }
        };
        double fit = MapZoomTo.FitRadiusMetres(colony, new[] { sun, vesta, colony });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void GravitationalAnomaly_UsesLocalNeighborhood_NotEightTimesItsOneMetreRadius()
    {
        // Factory-built anomalies are BodyKind.Unknown with MassVolumeDB of 1 m and no orbit.
        // Framing 8× that radius requests Camera.MaxZoomLevel (~1 px/metre) and freezes the map.
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var anomaly = new EntitySnapshot
        {
            Id = 2,
            Kind = BodyKind.Unknown,
            Views = new IComponentView[]
            {
                new MassVolumeView(1, 1, 1),
                new GravSurveyView(false),
                new PositionView(new Vec3(0, 0, 0), new Vec3(Distance.AuToMt(2), 0, 0), 1)
            }
        };

        double fit = MapZoomTo.FitRadiusMetres(anomaly, new[] { sun, anomaly });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));

        float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(fit, Viewport);
        float? eightMetreZoom = MapZoomTo.ZoomLevelForWorldRadiusM(1d * MapZoomTo.BodyRadiusFactor, Viewport);
        Assert.That(zoom, Is.Not.Null);
        Assert.That(eightMetreZoom, Is.EqualTo((float)Camera.MaxZoomLevel).Within(1e-3f));
        Assert.That(zoom!.Value, Is.LessThan((float)Camera.MaxZoomLevel));
        Assert.That(zoom.Value, Is.GreaterThan((float)Camera.MinZoomLevel));
    }

    [Test]
    public void UnknownPointLikeEntity_WithoutRadiusOrOrbit_UsesLocalNeighborhood()
    {
        var jump = new EntitySnapshot
        {
            Id = 1,
            Kind = BodyKind.Unknown,
            Views = new IComponentView[] { new JumpPointView() }
        };
        Assert.That(MapZoomTo.FitRadiusMetres(jump, new[] { jump }),
            Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Apoapsis_IgnoresHyperbolicOrbits()
    {
        var hyperbolic = new OrbitView(1, 1.2, 0, 1) { SemiMajorAxisM = -2e8 };
        Assert.That(MapZoomTo.ApoapsisM(hyperbolic), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(null), Is.EqualTo(0));
    }


    [Test]
    public void Asteroid_UsesLocalNeighborhood_NotItsOrbitOrTinyRadius()
    {
        // Vesta-like: ~261 km radius, main-belt SMA ~2.36 AU. Framing the orbit zooms too
        // far out for "Zoom to this"; 8× radius is a tight local view of the rock itself
        // but is much smaller than the chosen 1.5 million km neighbourhood.
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var vesta = Body(2, BodyKind.Asteroid, radiusM: 261_385, smaM: 3.532553203265392e11, eccentricity: 0.09, parentId: 1);

        double fit = MapZoomTo.FitRadiusMetres(vesta, new[] { sun, vesta });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
        Assert.That(MapZoomTo.LocalNeighborhoodDiameterM, Is.EqualTo(1_500_000_000d).Within(1));

        float? zoom = MapZoomTo.ZoomLevelForWorldRadiusM(fit, Viewport);
        Assert.That(zoom, Is.Not.Null);
        Assert.That(zoom, Is.GreaterThan((float)Camera.MinZoomLevel));
        Assert.That(zoom, Is.LessThan((float)Camera.MaxZoomLevel));
        // Tighter than framing the belt orbit, looser than 8× the rock's radius.
        float? orbitZoom = MapZoomTo.ZoomLevelForWorldRadiusM(3.532553203265392e11 * (1 + 0.09), Viewport);
        float? tight = MapZoomTo.ZoomLevelForWorldRadiusM(261_385d * MapZoomTo.BodyRadiusFactor, Viewport);
        Assert.That(zoom, Is.GreaterThan(orbitZoom));
        Assert.That(zoom, Is.LessThan(tight));
    }

    [Test]
    public void Comet_UsesLocalNeighborhood()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var comet = Body(2, BodyKind.Comet, radiusM: 10_000, smaM: 4e11, eccentricity: 0.8, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(comet, new[] { sun, comet });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Asteroid_WithoutABoundOrbit_UsesLocalNeighborhood_NotTheParentSystem()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var neptune = Body(3, BodyKind.Planet, smaM: 4.5e12, parentId: 1);
        var rock = new EntitySnapshot
        {
            Id = 2,
            Kind = BodyKind.Asteroid,
            Views = new IComponentView[]
            {
                new MassVolumeView(1, 500, 1),
                new PositionView(new Vec3(0, 0, 0), new Vec3(3e11, 0, 0), 1)
            }
        };

        double fit = MapZoomTo.FitRadiusMetres(rock, new[] { sun, neptune, rock });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Asteroid_HyperbolicOrbit_UsesLocalNeighborhood()
    {
        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var earth = Body(2, BodyKind.Planet, smaM: 1.496e11, parentId: 1);
        var rock = new EntitySnapshot
        {
            Id = 3,
            Kind = BodyKind.Asteroid,
            Views = new IComponentView[]
            {
                new MassVolumeView(1, 500, 1),
                new OrbitView(-2e8 / 1000.0, 1.2, 0, 1) { SemiMajorAxisM = -2e8 }
            }
        };

        double fit = MapZoomTo.FitRadiusMetres(rock, new[] { sun, earth, rock });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void Asteroid_WithNoOrbitParentOrRadius_UsesLocalNeighborhood()
    {
        var rock = new EntitySnapshot { Id = 1, Kind = BodyKind.Asteroid, Views = System.Array.Empty<IComponentView>() };
        Assert.That(MapZoomTo.FitRadiusMetres(rock, new[] { rock }), Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void ParentCycle_DoesNotRecurseForever()
    {
        var a = Body(1, BodyKind.Asteroid, radiusM: 500, smaM: 0, parentId: 2);
        var b = Body(2, BodyKind.Asteroid, radiusM: 500, smaM: 0, parentId: 1);
        // Asteroids no longer walk parents, so a cycle just returns the local neighbourhood.
        Assert.That(MapZoomTo.FitRadiusMetres(a, new[] { a, b }), Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
        Assert.That(MapZoomTo.FitRadiusMetres(b, new[] { a, b }), Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    [TestCase(0d)]
    [TestCase(-100d)]
    public void DegenerateRadius_DoesNotProduceANonFiniteFit(double radius)
    {
        var rock = new EntitySnapshot
        {
            Id = 1,
            Kind = BodyKind.Asteroid,
            Views = new IComponentView[] { new MassVolumeView(1, radius, 1) }
        };
        double fit = MapZoomTo.FitRadiusMetres(rock, new[] { rock });
        Assert.That(MapZoomTo.IsFinitePositive(fit), Is.True);
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
        Assert.That(MapZoomTo.ZoomLevelForWorldRadiusM(fit, Viewport), Is.Not.Null);
    }

    [Test]
    public void DegenerateOrbitElements_AreIgnored()
    {
        Assert.That(MapZoomTo.ApoapsisM(new OrbitView(1, double.NaN, 0, 1) { SemiMajorAxisM = 1e11 }), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(new OrbitView(1, double.PositiveInfinity, 0, 1) { SemiMajorAxisM = 1e11 }), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(new OrbitView(1, 0.1, 0, 1) { SemiMajorAxisM = double.NaN }), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(new OrbitView(1, 0.1, 0, 1) { SemiMajorAxisM = double.PositiveInfinity }), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(new OrbitView(1, -0.5, 0, 1) { SemiMajorAxisM = 1e11 }), Is.EqualTo(0));

        var sun = Body(1, BodyKind.Star, radiusM: 696_340_000);
        var earth = Body(2, BodyKind.Planet, smaM: 1.496e11, parentId: 1);
        var rock = new EntitySnapshot
        {
            Id = 3,
            Kind = BodyKind.Asteroid,
            Views = new IComponentView[]
            {
                new MassVolumeView(1, 500, 1),
                new OrbitView(1, double.NaN, 0, 1) { SemiMajorAxisM = 2e11 }
            }
        };
        double fit = MapZoomTo.FitRadiusMetres(rock, new[] { sun, earth, rock });
        Assert.That(fit, Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    [Test]
    public void SelfParent_DoesNotLoop()
    {
        var rock = Body(1, BodyKind.Asteroid, radiusM: 500, smaM: 0, parentId: 1);
        // Self-parent is ignored; the asteroid still gets the local neighbourhood, not a loop.
        Assert.That(MapZoomTo.FitRadiusMetres(rock, new[] { rock }), Is.EqualTo(MapZoomTo.LocalNeighborhoodRadiusM).Within(1));
    }

    static EntitySnapshot Body(int id, BodyKind kind, double radiusM = 0, double smaM = 0, double eccentricity = 0, int? parentId = null)
    {
        var views = new List<IComponentView>();
        if (radiusM > 0)
            views.Add(new MassVolumeView(1, radiusM, 1));
        if (smaM > 0 || parentId != null)
            views.Add(new OrbitView(smaM / 1000.0, eccentricity, 0, parentId) { SemiMajorAxisM = smaM });
        return new EntitySnapshot { Id = id, Kind = kind, Views = views };
    }

    static EntitySnapshot Ship(int id, double smaM, int? parentId)
        => new()
        {
            Id = id,
            Kind = BodyKind.Ship,
            Views = new IComponentView[]
            {
                new OrbitView(smaM / 1000.0, 0, 0, parentId) { SemiMajorAxisM = smaM }
            }
        };
}
