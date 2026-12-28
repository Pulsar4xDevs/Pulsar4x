using System;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Rendering;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// Drop pods at building scale on a pinned colony: past <see cref="PlanetaryTraffic.MaxBodyRadiusPx"/> they are still drawn
/// (<see cref="PlanetaryTraffic.DropPodVisibility"/>), their descent shrunk onto the colony's pad (<see cref="DropPodDescent.OnPad"/>),
/// as the Spaceport ferries fly from it. Planet-scale drawing is unchanged. No GUI.
/// </summary>
[TestFixture]
public class DropPodOnPadTests
{
    const double EarthRadiusM = 6.371e6;
    static readonly Vector3 Ship = new(1.2, 0, 0.05);
    static readonly Vector3 Site = Unit(new Vector3(0.3, 0.5, 0.81));
    // The pad 80 m east of the site centre and 6 m up, in radii.
    static readonly Vector3 Pad = Site * (1 + 6 / EarthRadiusM) + Unit(Vector3.Cross(new Vector3(0, 0, 1), Site)) * (80 / EarthRadiusM);

    static Vector3 Unit(Vector3 v) => v * (1.0 / v.Length());

    static double Metres(Vector3 a, Vector3 b) => (a - b).Length() * EarthRadiusM;

    [Test]
    public void BuildingScale_OnAPinnedColony_PodsStayVisible_ElsewhereAsBefore()
    {
        double building = 1000 * PlanetaryTraffic.MaxBodyRadiusPx;
        Assert.That(PlanetaryTraffic.DropPodVisibility(building, colonyPinned: true), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.DropPodVisibility(PlanetaryTraffic.MaxBodyRadiusPx, colonyPinned: true), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.DropPodVisibility(building, colonyPinned: false), Is.EqualTo(0), "not pinned: hidden as before");
        foreach (double px in new[] { 5.0, 30, PlanetaryTraffic.FullBodyRadiusPx, 1000, PlanetaryTraffic.HandOverBodyRadiusPx })
            Assert.That(PlanetaryTraffic.DropPodVisibility(px, colonyPinned: true), Is.EqualTo(PlanetaryTraffic.Visibility(px)),
                $"planet scale unchanged at {px} px");
    }

    [Test]
    public void PadShare_IsZeroAtPlanetScale_AndWholeAtBuildingScale()
    {
        Assert.That(PlanetaryTraffic.DropPodPadShare(double.NaN), Is.EqualTo(0));
        Assert.That(PlanetaryTraffic.DropPodPadShare(1000), Is.EqualTo(0));
        Assert.That(PlanetaryTraffic.DropPodPadShare(PlanetaryTraffic.HandOverBodyRadiusPx), Is.EqualTo(0));
        double mid = PlanetaryTraffic.DropPodPadShare(1.5 * PlanetaryTraffic.HandOverBodyRadiusPx);
        Assert.That(mid, Is.GreaterThan(0).And.LessThan(1));
        Assert.That(PlanetaryTraffic.DropPodPadShare(PlanetaryTraffic.MaxBodyRadiusPx), Is.EqualTo(1));
        Assert.That(PlanetaryTraffic.DropPodPadShare(1e9), Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnPad_TheChuteOrBurnStartsAFewHundredMetresUp_AndThePodLandsOnThePad(bool atmosphere)
    {
        double from = atmosphere ? DropPodDescent.ChuteShare : DropPodDescent.RetroShare;
        var high = DropPodDescent.OnPad(DropPodDescent.At(from, Ship, Site, atmosphere).At, Site, Pad, EarthRadiusM, 1);
        Assert.That(Metres(high, Pad), Is.InRange(0.5 * DropPodDescent.PadChuteM, 1.2 * DropPodDescent.PadChuteM));

        var down = DropPodDescent.OnPad(DropPodDescent.At(DropPodDescent.TouchdownShare, Ship, Site, atmosphere).At, Site, Pad, EarthRadiusM, 1);
        Assert.That(Metres(down, Pad), Is.LessThan(0.01), "touches down on the pad");

        // Seen from above the pad, it comes straight down onto it over the last stretch.
        for (double f = from; f < DropPodDescent.TouchdownShare; f += 0.01)
        {
            var p = DropPodDescent.OnPad(DropPodDescent.At(f, Ship, Site, atmosphere).At, Site, Pad, EarthRadiusM, 1);
            double up = Vector3.Dot(p - Pad, Site) * EarthRadiusM;
            Assert.That(up, Is.GreaterThan(-0.01), $"above the pad at {f}");
            Assert.That(Metres(p, Pad + Site * (up / EarthRadiusM)), Is.LessThan(1), $"over the pad at {f}");
        }
    }

    [Test]
    public void OnPad_ShareZero_LeavesThePlanetScaleDescent()
    {
        var at = DropPodDescent.At(0.5, Ship, Site, true).At;
        Assert.That(DropPodDescent.OnPad(at, Site, Pad, EarthRadiusM, 0), Is.EqualTo(at));
    }

    [Test]
    public void OnPad_ADropsPodsLandAFewMetresApart_RoundThePad()
    {
        var spots = Enumerable.Range(1, 12)
            .Select(i => DropPodDescent.OnPad(PlanetaryTraffic.Scatter(Site, i, DropPodDescent.PadScatterShare), Site, Pad, EarthRadiusM, 1))
            .ToList();
        Assert.That(spots.Max(s => Metres(s, Pad)), Is.LessThanOrEqualTo(DropPodDescent.PadScatterM + 0.01));
        Assert.That(spots.Min(s => Metres(s, Pad)), Is.GreaterThan(1), "not all on one spot");
    }
}
