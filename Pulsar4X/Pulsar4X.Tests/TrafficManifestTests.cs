using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Tests;

/// <summary>The cargo manifest shown while the camera follows a shuttle or drop pod (<see cref="TrafficManifest"/>).</summary>
[TestFixture]
public class TrafficManifestTests
{
    static CargoShuttleView View(params CargoManifestLine[] lines)
        => new(20, 30, 6.4e6, 0.25, 40_000, 10, 0, 0) { Manifest = lines };

    static readonly CargoManifestLine Steel = new("Steel", 1200, 36_000, true), Water = new("Water", 4, 4_000, false);

    [Test]
    public void AFerryLoadingTheShip_NamesTheGoods_AndIsEmptyGoingDown()
    {
        var up = TrafficManifest.OfShuttle(View(Steel), true, 0.2, "Luna Courier I", "Earth HQ");
        Assert.That(up.Route, Is.EqualTo("Earth HQ -> Luna Courier I"));
        Assert.That(up.Status, Is.EqualTo("Climbing to the ship, loaded"));
        Assert.That(up.Goods, Has.Count.EqualTo(1));
        Assert.That(up.Goods[0], Does.StartWith("Steel").And.Contain($"{1200:N0}").And.Contain(Stringify.Mass(36_000, "0.#")));
        Assert.That(up.Total, Does.StartWith("25%"));

        Assert.That(TrafficManifest.OfShuttle(View(Steel), true, 0.5, "S", "C").Status, Does.StartWith("Docked"));
        Assert.That(TrafficManifest.OfShuttle(View(Steel), true, 0.8, "S", "C").Status, Does.Contain("empty"));
    }

    // The card's last line read "03776432440f 409.8 T moved": ImGui took "25% of" for a printf octal. It is shown through PlainText now.
    [Test]
    public void TheTotal_IsPlainWords_WithNoRawId()
    {
        var total = TrafficManifest.OfShuttle(View(Steel) with { TotalKg = 409_800 }, true, 0.2, "S", "C").Total;
        Assert.That(total, Does.Match(@"^25% of [\d.,]+ [A-Za-z]+ moved$"));
        Assert.That(PlainText.Escape(total), Is.EqualTo(total.Replace("%", "%%")), "nothing left in it for a format call to fill in");
    }

    [Test]
    public void AShipUnloading_RunsTheOtherWay()
    {
        var ferry = TrafficManifest.OfShuttle(View(Water), true, 0.2, "S", "C");
        Assert.That(ferry.Route, Is.EqualTo("S -> C"));
        Assert.That(ferry.Status, Does.Contain("empty"), "a ferry goes up empty to fetch it");
        Assert.That(TrafficManifest.OfShuttle(View(Water), false, 0.2, "S", "C").Status, Is.EqualTo("Flying down, loaded"), "the ship's own takes it down");
        Assert.That(TrafficManifest.OfShuttle(View(Water), false, 0.8, "S", "C").Status, Does.Contain("empty"));
    }

    [Test]
    public void BothWaysAtOnce_SaysWhichGoesWhere()
    {
        var both = TrafficManifest.OfShuttle(View(Steel, Water), true, 0.8, "S", "C");
        Assert.That(both.Route, Is.EqualTo("C <-> S"));
        Assert.That(both.Status, Does.Contain("loaded"));
        Assert.That(both.Goods[0], Does.EndWith("to ship"));
        Assert.That(both.Goods[1], Does.EndWith("from ship"));
    }

    [Test]
    public void ALongManifest_IsCutShort_AndNoGoodsSaysSo()
    {
        var many = new CargoManifestLine[10];
        Array.Fill(many, Steel);
        var goods = TrafficManifest.OfShuttle(View(many), true, 0.2, "S", "C").Goods;
        Assert.That(goods, Has.Count.EqualTo(TrafficManifest.MaxGoods));
        Assert.That(goods[^1], Is.EqualTo("and 5 more"));
        Assert.That(TrafficManifest.OfShuttle(View(), true, 0.2, "S", "C").Goods[0], Is.EqualTo("No cargo listed"));
    }

    [Test]
    public void ADropPod_IsLoaded_AndOneWay()
    {
        var stream = new DropPodStreamView(20, 30, 6.4e6, true, 12, 12, default, 60, 600, true) { Manifest = new[] { Water } };
        var falling = TrafficManifest.OfDrop(stream, 0.4, "S", "C");
        Assert.That(falling.Route, Is.EqualTo("S -> C"));
        Assert.That(falling.Status, Is.EqualTo("Descending, loaded"));
        Assert.That(falling.Total, Is.EqualTo("12 pods"));
        Assert.That(TrafficManifest.OfDrop(stream, 0.98, "S", "C").Status, Does.StartWith("Landed"));
    }
}
