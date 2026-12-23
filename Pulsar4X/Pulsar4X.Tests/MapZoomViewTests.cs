using System;
using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Tests;

/// <summary>
/// Map-zoom job: the body spin convention shared by the map and the engine (items 8, 9), rings (6), missile model and plume (4),
/// star surfaces (5) and render distances (2).
/// </summary>
[TestFixture]
public class MapZoomViewTests
{
    const double Deg = Math.PI / 180;

    static double Dot((double x, double y, double z) a, (double x, double y, double z) b) => a.x * b.x + a.y * b.y + a.z * b.z;

    [Test]
    public void BodyToSystem_AndBack_RoundTrips_AndThePoleLeansTowardItsAzimuth()
    {
        var (px, py, pz) = BodySpin.Pole(23.4 * Deg, 30 * Deg);
        Assert.That(Math.Acos(pz) / Deg, Is.EqualTo(23.4).Within(1e-9), "tilted by the axial tilt");
        Assert.That(Math.Atan2(py, px) / Deg, Is.EqualTo(30).Within(1e-9), "toward the pole azimuth");
        var rng = new Random(5);
        for (int i = 0; i < 50; i++)
        {
            double x = rng.NextDouble() - 0.5, y = rng.NextDouble() - 0.5, z = rng.NextDouble() - 0.5;
            double spin = rng.NextDouble() * 7, tilt = rng.NextDouble(), az = rng.NextDouble() * 7;
            var w = BodySpin.BodyToSystem(x, y, z, spin, tilt, az);
            var back = BodySpin.SystemToBody(w.x, w.y, w.z, spin, tilt, az);
            Assert.That(back.x, Is.EqualTo(x).Within(1e-12));
            Assert.That(back.y, Is.EqualTo(y).Within(1e-12));
            Assert.That(back.z, Is.EqualTo(z).Within(1e-12));
        }
    }

    [TestCase(0.0)]
    [TestCase(23.4)]
    [TestCase(80.0)]
    public void AtLocalNoon_LongitudeZeroFacesTheStar_AtMidnightAway(double tiltDeg)
    {
        double day = 86400;
        var star = (x: Math.Cos(2.0), y: Math.Sin(2.0), z: 0.0);
        double tilt = tiltDeg * Deg, az = 0.7;
        var noon = new DateTime(2025, 3, 4, 12, 0, 0, DateTimeKind.Utc);
        var site = BodySpin.SiteDirection(0, 0, BodySpin.SpinAt(noon, day, tilt, az, star.x, star.y), tilt, az);
        // At noon the meridian holds the star: the site, pole and star are in one plane, the site on the star's side.
        var pole = BodySpin.Pole(tilt, az);
        var n = (pole.y * star.z - pole.z * star.y, pole.z * star.x - pole.x * star.z, pole.x * star.y - pole.y * star.x);
        Assert.That(Dot(site, n), Is.EqualTo(0).Within(1e-9));
        Assert.That(Dot(site, star), Is.GreaterThan(0));
        var midnight = noon.AddHours(12);
        var away = BodySpin.SiteDirection(0, 0, BodySpin.SpinAt(midnight, day, tilt, az, star.x, star.y), tilt, az);
        Assert.That(Dot(away, star), Is.LessThan(0));
        // Six hours after noon longitude 0 has turned east of the star: its evening (a site 90° west sees noon).
        var evening = noon.AddHours(6);
        double spin = BodySpin.SpinAt(evening, day, tilt, az, star.x, star.y);
        var west = BodySpin.SiteDirection(0, -90, spin, tilt, az);
        Assert.That(Dot(west, star), Is.GreaterThan(Dot(BodySpin.SiteDirection(0, 90, spin, tilt, az), star)));
    }

    /// <summary>Earth in the game's Sol: northern winter around new year, summer in July (map-zoom item 8, seasons).</summary>
    [Test]
    public void Earth_HasNorthernWinterInJanuary_AndSummerInJuly()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 5).Game;
        var earth = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()).First(b => b.GetDefaultName() == "Earth");
        var pole = BodyOrientation.Pole(earth);
        if (!earth.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        double SunUpAtPole(DateTime at)
        {
            var p = orbit.GetPosition(at);
            double l = Math.Sqrt(p.X * p.X + p.Y * p.Y);
            return Vector3.Dot(pole, new Vector3(-p.X / l, -p.Y / l, 0));
        }
        Assert.That(SunUpAtPole(new DateTime(2050, 1, 1)), Is.LessThan(-0.35), "January: the north pole leans away from the Sun");
        Assert.That(SunUpAtPole(new DateTime(2050, 7, 1)), Is.GreaterThan(0.35), "July: toward it");
    }

    /// <summary>A colony's place in the engine follows the body's turn, as the map's marker does (item 9).</summary>
    [Test]
    public void AColonyMovesWithItsBodysSpin_AndItsVelocityIsTheGroundsAboutThePole()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 5).Game;
        var colony = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .First(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.GetDefaultName() == "Earth");
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
        var earth = info.PlanetEntity;
        if (!earth.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double r = massVolumeDB.RadiusInM;
        var now = colony.StarSysDateTime;
        var a = ColonySites.RelativePositionAt(colony, now)!.Value;
        var b = ColonySites.RelativePositionAt(colony, now.AddHours(6))!.Value;
        Assert.That(a.Length(), Is.EqualTo(r).Within(1));
        Assert.That(Math.Acos(Vector3.Dot(a, b) / (r * r)) / Deg, Is.GreaterThan(40), "a quarter day turns it a long way");
        // The map's marker: BodySpin with the projector's pole azimuth and the star's direction.
        var star = BodyOrientation.StarDirection(earth);
        if (!earth.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        double tilt = systemBodyInfoDB.AxialTilt * Deg;
        double az = BodyOrientation.PoleAzimuth(earth);
        if (!earth.TryGetDataBlob<SystemBodyInfoDB>(out var earthSystemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
        double spin = BodySpin.SpinAt(now, earthSystemBodyInfoDB.LengthOfDay.TotalSeconds, tilt, az, star.X, star.Y, star.Z);
        var marker = BodySpin.SiteDirection(info.SiteLatitudeDeg!.Value, info.SiteLongitudeDeg!.Value, spin, tilt, az);
        Assert.That((a / r - new Vector3(marker.x, marker.y, marker.z)).Length(), Is.LessThan(1e-9));
        var (pos, vel) = MoveMath.GetRelativeState(colony);
        Assert.That((pos - a).Length(), Is.LessThan(1e-3));
        Assert.That(Vector3.Dot(vel, BodyOrientation.Pole(earth)), Is.EqualTo(0).Within(1e-6), "the ground moves round the pole");
        Assert.That(vel.Length(), Is.GreaterThan(100).And.LessThan(470));
    }

    [Test]
    public void SaturnsRings_LoadFromTheData_AndGeneratedGiantsSometimesHaveThem()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 5).Game;
        var bodies = game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()).ToList();
        var saturn = (bodies.First(b => b.GetDefaultName() == "Saturn").TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).Rings;
        Assert.That(saturn, Is.Not.Null);
        Assert.That(saturn!.InnerM, Is.EqualTo(74_658_000).Within(1));
        Assert.That(saturn.TexturePath, Does.EndWith("saturn-rings.png"));
        Assert.That(System.IO.File.Exists(saturn.TexturePath), Is.True);
        foreach (var name in new[] { "Jupiter", "Uranus", "Neptune" })
            Assert.That((bodies.First(b => b.GetDefaultName() == name).TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB2) ? systemBodyInfoDB2 : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).Rings?.Bands.Count, Is.GreaterThan(0), name);
        Assert.That((bodies.First(b => b.GetDefaultName() == "Earth").TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB3) ? systemBodyInfoDB3 : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).Rings, Is.Null);

        int ringed = Enumerable.Range(1, 400).Count(seed => BodyRings.Generated(seed, SurfaceStyle.GasGiant, 7e7) != null);
        Assert.That(ringed, Is.InRange(100, 180), "about a third of gas giants");
        Assert.That(Enumerable.Range(1, 50).All(seed => BodyRings.Generated(seed, SurfaceStyle.Rocky, 6e6) == null), "never on rocky bodies");
        var one = Enumerable.Range(1, 400).Select(seed => BodyRings.Generated(seed, SurfaceStyle.GasGiant, 7e7)).First(r => r != null)!;
        Assert.That(one.InnerM, Is.GreaterThan(7e7).And.LessThan(one.OuterM));
        Assert.That(one.OuterM, Is.LessThanOrEqualTo(2.5 * 7e7 + 1));
        Assert.That(one.OpacityProfile(64), Is.EqualTo(one.OpacityProfile(64)), "seeded: the same each time");
    }

    [Test]
    public void RingShadow_FallsOnThePlanetBelowTheRings_AndThePlanetShadowsTheRingsBehindIt()
    {
        var rings = new RingProfile(1.5, 2.5, new float[] { 1, 1, 1, 1 });
        // Star low over the ring plane (normal +Z), from +X and a little above.
        var s = (x: Math.Cos(20 * Deg), y: 0.0, z: Math.Sin(20 * Deg));
        // A point in the southern hemisphere looking toward the star crosses the ring plane under the rings.
        var south = (x: Math.Cos(-20 * Deg), y: 0.0, z: Math.Sin(-20 * Deg));
        Assert.That(RingShadow.Transmission(south.x, south.y, south.z, 0, 0, 1, s.x, s.y, s.z, rings), Is.LessThan(0.5f));
        var north = (x: Math.Cos(40 * Deg), y: 0.0, z: Math.Sin(40 * Deg));
        Assert.That(RingShadow.Transmission(north.x, north.y, north.z, 0, 0, 1, s.x, s.y, s.z, rings), Is.EqualTo(1f));
        Assert.That(RingShadow.PlanetShadow(-2, 0, 0, 1, 0, 0), Is.EqualTo(1f), "behind the planet");
        Assert.That(RingShadow.PlanetShadow(2, 0, 0, 1, 0, 0), Is.EqualTo(0f), "sunward");
        Assert.That(RingShadow.PlanetShadow(-2, 1.5, 0, 1, 0, 0), Is.EqualTo(0f), "beside the shadow");
    }

    [Test]
    public void MissileModel_IsClosedOutward_AndThePlumeGrowsWithThrust()
    {
        var outline = TrueScaleOutline.MissileOutline(4, 0.4);
        var body = MissileModel.Body(outline);
        Assert.That(body.TriangleCount, Is.GreaterThan(100));
        for (int k = 0; k < body.TriangleCount; k++)
        {
            int a = body.Triangles[3 * k];
            double cy = body.Points[3 * a + 1], cz = body.Points[3 * a + 2];
            double ny = body.Normals[3 * k + 1], nz = body.Normals[3 * k + 2], nx = body.Normals[3 * k];
            Assert.That(ny * cy + nz * cz >= -1e-6 || nx < -0.9, Is.True, $"triangle {k} faces outward");
        }
        Assert.That(MissileModel.PlumeLengthM(0.4, 20_000), Is.GreaterThan(MissileModel.PlumeLengthM(0.4, 5_000)));
        Assert.That(MissileModel.PlumeLengthM(0.4, 5_000), Is.EqualTo(MissileModel.PlumeDiameters * 0.4).Within(1e-12));
        var burning = MissileModel.WithPlume(outline, 1.2);
        Assert.That(burning.Parts.Count(MissileModel.IsPlume), Is.GreaterThan(0));
        Assert.That(body.Parts.Count(MissileModel.IsPlume), Is.EqualTo(0));
        double tail = Enumerable.Range(0, burning.Points.Length / 3).Min(i => burning.Points[3 * i]);
        Assert.That(tail, Is.EqualTo(-2 - 1.2).Within(0.05), "the plume reaches its length behind the tail");
    }

    [Test]
    public void StarSurface_IsSeeded_CoolStarsHaveSpots_HotOnesNone()
    {
        Assert.That(StarSurface.SpotCount(0), Is.EqualTo(0));
        Assert.That(StarSurface.SpotCount(6), Is.GreaterThan(StarSurface.SpotCount(4)));
        var a = new byte[64 * 32 * 4];
        var b = new byte[64 * 32 * 4];
        StarSurface.Fill(a, 64, 7, 4, (255, 240, 220));
        StarSurface.Fill(b, 64, 7, 4, (255, 240, 220));
        Assert.That(a, Is.EqualTo(b));
        // Spots: the darkest pixel of a G star is well under the mean; an O star has no such dark patch.
        double Darkest(byte[] p) => Enumerable.Range(0, p.Length / 4).Min(i => (double)p[4 * i + 1]);
        double Mean(byte[] p) => Enumerable.Range(0, p.Length / 4).Average(i => (double)p[4 * i + 1]);
        var big = new byte[512 * 256 * 4];
        StarSurface.Fill(big, 512, 11, 4, (255, 240, 220));
        Assert.That(Darkest(big), Is.LessThan(0.5 * Mean(big)));
        var hot = new byte[256 * 128 * 4];
        StarSurface.Fill(hot, 256, 11, 0, (200, 220, 255));
        Assert.That(Darkest(hot), Is.GreaterThan(0.8 * Mean(hot)));
    }

    [Test]
    public void RenderZoom_IsWhereTheObjectTurns3D()
    {
        double au = Distance.AuToMt(1);
        var bare = new EntitySnapshot { Id = 1, Kind = BodyKind.Planet };
        Assert.That(MapLod.RenderZoom(bare), Is.EqualTo(0), "no size, no 3D look");
        var earth = new EntitySnapshot
        {
            Id = 2, Kind = BodyKind.Planet,
            Views = new IComponentView[]
            {
                new BodyView("Terrestrial", 9.8, 15, TimeSpan.FromHours(24), 23.4, "", 0, true),
                new MassVolumeView(5.97e24, 6.371e6, 5.5),
            },
        };
        double zoom = MapLod.RenderZoom(earth);
        Assert.That(zoom * 6.371e6 / au, Is.EqualTo(MapLod.BodySphereMinPx).Within(1e-9), "the radius is BodySphereMinPx there");
    }

    /// <summary>Item 7: the engine's surface is unchanged; the map's close-up detail only adds octaves on request.</summary>
    [Test]
    public void ExtraOctaves_LeaveTheEnginesSurface_AndAddFineDetail()
    {
        var p = new BodySurfaceParams(4242, SurfaceStyle.Rocky, 6.371e6, 0.3, 15, 1, 70, 0.7, 0, 0.3);
        var surface = new BodySurface(p);
        var (x, y, z) = BodySurface.ToUnit(12.3, 45.6);
        Assert.That(surface.SampleAt(x, y, z, 0), Is.EqualTo(surface.SampleAt(x, y, z)));
        // Two points 300 m apart: the usual surface hardly changes between them, the detailed one does.
        var (x2, y2, z2) = BodySurface.ToUnit(12.3, 45.6 + 0.0027);
        double plain = Math.Abs(surface.SampleAt(x, y, z).HeightM - surface.SampleAt(x2, y2, z2).HeightM);
        double fine = Math.Abs(surface.SampleAt(x, y, z, 8).HeightM - surface.SampleAt(x2, y2, z2, 8).HeightM);
        Assert.That(fine, Is.GreaterThan(plain));
    }

    [Test]
    public void DetailTiles_KeepTheirBoundsForSmallMoves_AndGainOctavesCloserIn()
    {
        var a = BodyDetailTiles.BoundsFor(10, 20, 1.0);
        Assert.That(BodyDetailTiles.BoundsFor(10.05, 20.05, 0.9), Is.EqualTo(a), "a small pan or zoom keeps the tile");
        Assert.That(a.LatMaxDeg - a.LatMinDeg, Is.GreaterThanOrEqualTo(2 * 1.0));
        var (u, v) = a.Uv(10, 20);
        Assert.That(u, Is.InRange(0.0, 1.0));
        Assert.That(v, Is.InRange(0.0, 1.0));
        var close = BodyDetailTiles.BoundsFor(10, 20, 0.01);
        Assert.That(BodyDetailTiles.ExtraOctaves(close), Is.GreaterThan(BodyDetailTiles.ExtraOctaves(a)));
        Assert.That(Pulsar4X.Client.SysBodyIcon.DetailTileWeight(200), Is.EqualTo(0));
        Assert.That(Pulsar4X.Client.SysBodyIcon.DetailTileWeight(1e6), Is.EqualTo(1));
    }
}
