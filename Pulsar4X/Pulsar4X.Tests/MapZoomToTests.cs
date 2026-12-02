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

        // A tiny radius would zoom in past the maximum.
        float? tooTight = MapZoomTo.ZoomLevelForWorldRadiusM(1, Viewport);
        Assert.That(tooTight, Is.EqualTo((float)Camera.MaxZoomLevel).Within(1e-3f));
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
        var farMoon = Body(3, BodyKind.Moon, smaM: 4e8, eccentricity: 0.25, parentId: 1);
        // A ship further out must not change the body's fit.
        var ship = Ship(9, smaM: 8e8, parentId: 1);

        double fit = MapZoomTo.FitRadiusMetres(earth, new[] { earth, closeMoon, farMoon, ship });
        Assert.That(fit, Is.EqualTo(4e8 * (1 + 0.25)).Within(1));
    }

    [Test]
    public void Body_WithoutChildren_UsesAFewTimesItsRadius()
    {
        var mars = Body(1, BodyKind.Planet, radiusM: 3_390_000);
        double fit = MapZoomTo.FitRadiusMetres(mars, new[] { mars });
        Assert.That(fit, Is.EqualTo(3_390_000d * MapZoomTo.BodyRadiusFactor).Within(1));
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
    public void Ship_FitsItsOwnOrbit()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        var ship = Ship(2, smaM: 42_000_000, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(ship, new[] { earth, ship });
        Assert.That(fit, Is.EqualTo(42_000_000).Within(1));
    }

    [Test]
    public void Ship_WithoutAClearOrbit_FitsTheParentBody()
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
        Assert.That(fit, Is.EqualTo(3.84e8).Within(1));
    }

    [Test]
    public void Ship_OrbitInsideTheParentBody_FallsBackToParentFit()
    {
        var earth = Body(1, BodyKind.Planet, radiusM: 6_371_000);
        // SMA well inside Earth's radius would frame empty interior space.
        var ship = Ship(2, smaM: 1_000_000, parentId: 1);
        double fit = MapZoomTo.FitRadiusMetres(ship, new[] { earth, ship });
        Assert.That(fit, Is.EqualTo(6_371_000d * MapZoomTo.BodyRadiusFactor).Within(1));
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
        Assert.That(fit, Is.EqualTo(3.84e8).Within(1));
    }

    [Test]
    public void Apoapsis_IgnoresHyperbolicOrbits()
    {
        var hyperbolic = new OrbitView(1, 1.2, 0, 1) { SemiMajorAxisM = -2e8 };
        Assert.That(MapZoomTo.ApoapsisM(hyperbolic), Is.EqualTo(0));
        Assert.That(MapZoomTo.ApoapsisM(null), Is.EqualTo(0));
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
