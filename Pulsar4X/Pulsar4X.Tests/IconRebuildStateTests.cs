using System;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;
using Pulsar4X.Orbital;

namespace Pulsar4X.Tests;

/// <summary>
/// The server re-pushes colonies, their planets and ships every clock advance, and the map rebuilds their icons from the new
/// snapshot. The rebuilt icon must carry on what the old one had drawn: Earth's clouds stay faded in (they vanished and faded
/// back in over 0.4 s every tick), and a ship's shuttles keep their progress run (they jumped once a tick).
/// </summary>
[TestFixture]
public class IconRebuildStateTests
{
    sealed class FixedPosition : IPosition
    {
        public Vector3 AbsolutePosition => Vector3.Zero;
        public Vector3 RelativePosition => Vector3.Zero;
    }

    static EntitySnapshot Body(int id) => new()
    {
        Id = id,
        Kind = BodyKind.Planet,
        Views = new IComponentView[] { new MassVolumeView(5.97e24, 6.371e6, 5.5) },
    };

    [Test]
    public void RebuiltBodyIconKeepsItsCloudFadeIn()
    {
        var old = new SysBodyIcon(Body(3), "sys", new FixedPosition(), 4.26e-5);
        Assert.That(old.CloudsShownAt, Is.EqualTo(-1), "not shown yet");
        old.SetCloudsShownAt(12.5);

        var rebuilt = new SysBodyIcon(Body(3), "sys", new FixedPosition(), 4.26e-5);
        Assert.That(rebuilt.CloudsShownAt, Is.EqualTo(-1), "a fresh icon would fade the clouds in again");
        rebuilt.KeepDrawnStateFrom(old);
        Assert.That(rebuilt.CloudsShownAt, Is.EqualTo(12.5), "the rebuilt icon keeps the clouds faded in");
    }

    static ShipIcon Ship(CargoShuttleView? shuttles, DateTime now)
        => new(new FixedPosition(), null, (200, 200, 200), null, shuttles: shuttles,
            shuttlePartner: shuttles == null ? null : new FixedPosition(), clock: () => now);

    [Test]
    public void RebuiltShipIconCarriesOnItsShuttleRun()
    {
        var t0 = new DateTime(2050, 10, 28, 12, 0, 0);
        var first = new CargoShuttleView(7, 3, 6.371e6, 0.20, 100000, 50, 0, 500);
        var old = Ship(first, t0);
        Assert.That(old.ShuttleRun.Since, Is.EqualTo(t0));

        // A tick later the ship is re-pushed with more progress; the drawn time is between ticks.
        var later = new CargoShuttleView(7, 3, 6.371e6, 0.25, 100000, 50, 0, 500);
        var rebuilt = Ship(later, t0.AddSeconds(1.4));
        Assert.That(rebuilt.ShuttleRun.Since, Is.EqualTo(t0.AddSeconds(1.4)), "a fresh icon would restart the run");
        rebuilt.KeepShuttleRunFrom(old);
        Assert.That(rebuilt.ShuttleRun.Since, Is.EqualTo(t0), "same start time");
        Assert.That(rebuilt.ShuttleRun.View, Is.SameAs(first), "same progress base, so the progress runs on without a jump");
    }

    [Test]
    public void RebuiltShipIconStartsAnewForAnotherTransfer()
    {
        var t0 = new DateTime(2050, 10, 28, 12, 0, 0);
        var old = Ship(new CargoShuttleView(7, 3, 6.371e6, 0.20, 100000, 50, 0, 500), t0);

        var otherPartner = new CargoShuttleView(9, 9, 100, 0.0, 100000, 50, 0, 500);
        var rebuilt = Ship(otherPartner, t0.AddSeconds(1));
        rebuilt.KeepShuttleRunFrom(old);
        Assert.That(rebuilt.ShuttleRun.View, Is.SameAs(otherPartner));
        Assert.That(rebuilt.ShuttleRun.Since, Is.EqualTo(t0.AddSeconds(1)));

        var done = Ship(null, t0.AddSeconds(2));
        done.KeepShuttleRunFrom(old);
        Assert.That(done.ShuttleRun.View, Is.Null, "a finished transfer draws no shuttles");
    }
}
