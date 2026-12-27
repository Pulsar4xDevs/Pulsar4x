using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests.GroundCombat;

/// <summary>Where armies and their ways are on the globe and on the flat map: the sums, without a game.</summary>
[TestFixture]
public class ArmyMapTests
{
    static readonly DateTime _now = new(2050, 1, 1);

    static ArmyTrack Marching(params (double Lat, double Lon)[] route)
    {
        var places = route.Select(r => new GroundPlace(r.Lat, r.Lon)).ToList();
        return new ArmyTrack(new GroundArmyView(1, "Army", 2, "Earth", places[0].LatitudeDeg, places[0].LongitudeDeg, -1, GroundPosture.Attack, "marches",Array.Empty<GroundCountView>(), 1, 1)
        {
            Marching = true, Route = places, GoalLatitudeDeg = places[^1].LatitudeDeg, GoalLongitudeDeg = places[^1].LongitudeDeg, AsOf = _now, ArrivesAt = _now.AddDays(2),
        });
    }

    static List<Vector3> Way(ArmyTrack track, DateTime at)
    {
        var way = new List<Vector3>();
        track.WayFrom(at, way);
        return way;
    }

    [TestCase(0, 0, 0.5, 0.5)]
    [TestCase(90, 0, 0.5, 0)]
    [TestCase(-90, 0, 0.5, 1)]
    [TestCase(45, -90, 0.25, 0.25)]
    [TestCase(0, 190, 10 / 360.0, 0.5)]
    [TestCase(0, -190, 350 / 360.0, 0.5)]
    public void APlace_IsUnfolded_AsTheSurfaceTextureHasIt(double lat, double lon, double u, double v)
    {
        var at = SurfaceLines.Unfold(lat, lon);
        Assert.That(at.U, Is.EqualTo(u).Within(1e-9));
        Assert.That(at.V, Is.EqualTo(v).Within(1e-9));
        if (Math.Abs(lat) < 90)
        {
            var unit = SurfaceLines.Unfold(Marching((lat, lon), (0, 0)).PlaceAt(_now));
            Assert.That((unit.U, unit.V), Is.EqualTo((u, v)).Using<(double U, double V)>((a, b) => Math.Abs(a.U - b.U) < 1e-9 && Math.Abs(a.V - b.V) < 1e-9 ? 0 : 1));
        }
    }

    [Test]
    public void AWayOverTheDateLine_IsCutAtTheEdges_AndGoesOnAtTheOtherSide([Values] bool east)
    {
        var way = Way(east ? Marching((10, 170), (20, -170)) : Marching((20, -170), (10, 170)), _now);
        var pieces = SurfaceLines.Unfold(way);
        Assert.That(pieces, Has.Count.EqualTo(2));
        Assert.That((pieces[0][^1].U, pieces[1][0].U), Is.EqualTo(east ? (1.0, 0.0) : (0.0, 1.0)));
        Assert.That(pieces[0][^1].V, Is.EqualTo(pieces[1][0].V), "at the same height");
        Assert.That(pieces[0][^1].V, Is.InRange(70 / 180.0, 80 / 180.0));
        foreach (var piece in pieces)
            for (int i = 1; i < piece.Count; i++)
                Assert.That(Math.Abs(piece[i].U - piece[i - 1].U), Is.LessThan(0.02), "nothing goes across the map");

        Assert.That(SurfaceLines.Unfold(Way(Marching((10, 20), (20, 40)), _now)), Has.Count.EqualTo(1));
    }

    [Test]
    public void AnArmyGoesAlongItsWay_ByTheClock()
    {
        // A quarter round the equator, and a quarter up to the pole.
        var track = Marching((0, 0), (0, 90), (90, 90));
        Assert.That((track.PlaceAt(_now) - new Vector3(1, 0, 0)).Length(), Is.LessThan(1e-9));
        Assert.That((track.PlaceAt(_now.AddDays(-1)) - new Vector3(1, 0, 0)).Length(), Is.LessThan(1e-9));
        Assert.That((track.PlaceAt(_now.AddDays(1)) - new Vector3(0, 1, 0)).Length(), Is.LessThan(1e-9), "half the way, and round the bend");
        Assert.That((track.PlaceAt(_now.AddDays(9)) - new Vector3(0, 0, 1)).Length(), Is.LessThan(1e-9), "it stops at the goal");
        foreach (double days in new[] { 0, 0.3, 1.0, 1.7 })
        {
            var way = Way(track, _now.AddDays(days));
            Assert.That((way[0] - track.PlaceAt(_now.AddDays(days))).Length(), Is.LessThan(1e-9));
            Assert.That((way[^1] - track.Goal).Length(), Is.LessThan(1e-9));
            double left = 0;
            for (int i = 1; i < way.Count; i++)
            {
                double step = SurfaceLines.Angle(way[i - 1], way[i]);
                Assert.That(step, Is.LessThanOrEqualTo(ArmyTrack.StepRad + 1e-9));
                Assert.That(way[i].Length(), Is.EqualTo(1).Within(1e-9), "it follows the ground");
                left += step;
            }
            Assert.That(left, Is.EqualTo(Math.PI * (1 - days / 2)).Within(1e-9));
        }
    }

    [Test]
    public void ALine_IsCutOffAtTheEdgeOfTheGlobe_AndLeftOutBehindIt()
    {
        // The view frame has Z towards the viewer.
        Vector3 At(double degrees) => new(Math.Sin(degrees * Math.PI / 180), 0, Math.Cos(degrees * Math.PI / 180));
        Assert.That((SurfaceLines.OnNearSide(At(89)), SurfaceLines.OnNearSide(At(91))), Is.EqualTo((true, false)));

        Vector3 a = At(100), b = At(102);
        Assert.That(SurfaceLines.CutAtLimb(ref a, ref b), Is.False);
        (a, b) = (At(80), At(82));
        Assert.That(SurfaceLines.CutAtLimb(ref a, ref b), Is.True);
        Assert.That((a, b), Is.EqualTo((At(80), At(82))), "all of it is seen");
        (a, b) = (At(89), At(91));
        Assert.That(SurfaceLines.CutAtLimb(ref a, ref b), Is.True);
        Assert.That((a, (b - new Vector3(1, 0, 0)).Length()), Is.EqualTo((At(89), 0.0)).Using<(Vector3 P, double D)>((x, y) => x.P == y.P && Math.Abs(x.D - y.D) < 1e-9 ? 0 : 1), "it ends on the edge");
        (a, b) = (At(91), At(89));
        Assert.That(SurfaceLines.CutAtLimb(ref a, ref b), Is.True);
        Assert.That((a - new Vector3(1, 0, 0)).Length(), Is.LessThan(1e-9));
        Assert.That(b, Is.EqualTo(At(89)));
    }

    [Test]
    public void ArmiesAreOnAPlanet_FromTheSizeOnThatColoniesAre()
    {
        Assert.That(ArmyGlobeLayer.Visibility(MapLod.BodySphereMinPx - 1), Is.Zero);
        Assert.That(ArmyGlobeLayer.Visibility(MapLod.BodySphereMinPx), Is.EqualTo(1));
        Assert.That(ArmyGlobeLayer.Visibility(1e6), Is.Zero, "at building scale they are gone");
    }
}
