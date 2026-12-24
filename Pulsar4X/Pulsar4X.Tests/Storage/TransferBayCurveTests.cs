using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests;

/// <summary>
/// The Spaceport's rate against delta-v (<see cref="TransferBay"/>, <see cref="CargoStorageDB.RateAt"/>): the rated rate at the rated
/// delta-v, more below it up to what a vehicle holds, less above it down to 1 kg a launch, nothing past that; and bays from before the
/// curve, which stay flat.
/// </summary>
[TestFixture]
public class TransferBayCurveTests
{
    const double Rate = 50, Rated = 9000, Ve = 3615, Payload = 50_000, MaxPayload = 100_000, Dry = 25_000;

    static CargoTransferAtb Port(double rated = Rated) => new(Rate, rated, Ve, Payload, MaxPayload, Dry);

    static CargoStorageDB StoreWith(params TransferBay[] bays)
    {
        var store = new CargoStorageDB("general-storage", 1000);
        store.SetTransferBays(bays.ToList());
        return store;
    }

    [TestCase(1500)]
    [TestCase(9000)]
    [TestCase(18000)]
    public void AtTheRatedDv_GivesTheFullRate(double rated)
        => Assert.That(StoreWith(Port(rated).Bay).RateAt(rated), Is.EqualTo(Rate).Within(1e-6));

    [Test]
    public void BelowTheRatedDv_FollowsTheRocketEquation_CappedAtWhatAVehicleHolds()
    {
        var store = StoreWith(Port().Bay);
        // The propellant that lifts 50 t (and the 25 t vehicle) to 9000 m/s, at 8000 m/s.
        double propellant = (Dry + Payload) * (Math.Exp(Rated / Ve) - 1);
        double payload = propellant / (Math.Exp(8000 / Ve) - 1) - Dry;
        Assert.That(payload, Is.InRange(Payload, MaxPayload));
        Assert.That(store.RateAt(8000), Is.EqualTo(Rate * payload / Payload).Within(1e-6));

        foreach (double dv in new[] { 2000.0, 400, 1, 0 })
            Assert.That(store.RateAt(dv), Is.EqualTo(Rate * MaxPayload / Payload).Within(1e-9), $"capped at {dv} m/s");
    }

    [Test]
    public void AboveTheRatedDv_TapersToOneKgALaunch_ThenNothing()
    {
        var port = Port();
        var store = StoreWith(port.Bay);
        double max = store.TransferRangeDv_mps;
        Assert.That(max, Is.EqualTo(port.TransferRange_ms).And.GreaterThan(Rated + 1000));
        Assert.That(store.RateAt(Rated + 1000), Is.InRange(0.2 * Rate, 0.9 * Rate));
        Assert.That(store.RateAt(max) * Payload / Rate, Is.EqualTo(1).Within(1e-3), "1 kg a launch at the end of its range");
        Assert.That(store.RateAt(max + 1), Is.EqualTo(0));
        Assert.That(store.RateAt(double.PositiveInfinity), Is.EqualTo(0));
    }

    [Test]
    public void TheCurve_NeverRises_AndHasNoSteps()
    {
        var bay = Port().Bay;
        double last = bay.RateAt(0);
        for (double dv = 10; dv <= bay.RangeDv_mps; dv += 10)
        {
            double rate = bay.RateAt(dv);
            Assert.That(rate, Is.LessThanOrEqualTo(last + 1e-9).And.GreaterThan(last - 0.02 * Rate), $"{dv} m/s");
            last = rate;
        }
    }

    [Test]
    public void UnknownDv_GivesTheRatedRate()
        => Assert.That(StoreWith(Port().Bay).RateAt(double.NaN), Is.EqualTo(Rate));

    [Test]
    public void CurvedAndFlatBays_AddUp_TheFlatOneToItsOwnRange()
    {
        var store = StoreWith(Port().Bay, new TransferBay(10, 1500));
        Assert.That(store.TransferRate, Is.EqualTo(Rate + 10));
        Assert.That(store.RateAt(1500), Is.EqualTo(2 * Rate + 10).Within(1e-9));
        Assert.That(store.RateAt(Rated), Is.EqualTo(Rate).Within(1e-6));
    }

    // ---- saves ----

    [Test]
    public void OlderSaves_LoadTheirBaysFlat()
    {
        var store = JsonConvert.DeserializeObject<CargoStorageDB>(
            """{"_transferRate":55.0,"_transferRange":14000.0,"TransferBays":[{"Item1":55.0,"Item2":14000.0}]}""",
            new JsonSerializerSettings { ConstructorHandling = ConstructorHandling.AllowNonPublicDefaultConstructor })!;
        Assert.That(store.TransferBays, Is.EqualTo(new List<TransferBay> { new(55, 14000) }));
        Assert.That(store.RateAt(400), Is.EqualTo(55));
        Assert.That(store.RateAt(14000), Is.EqualTo(55));
        Assert.That(store.RateAt(14001), Is.EqualTo(0));

        var atb = JsonConvert.DeserializeObject<CargoTransferAtb>("""{"TransferRate_kgs":55.0,"TransferRange_ms":14000.0}""")!;
        Assert.That(atb.Bay, Is.EqualTo(new TransferBay(55, 14000)));
    }

    [Test]
    public void ACurvedBay_SurvivesSaveAndLoad()
    {
        var bay = Port().Bay;
        Assert.That(JsonConvert.DeserializeObject<TransferBay>(JsonConvert.SerializeObject(bay)), Is.EqualTo(bay));
        Assert.That(JsonConvert.DeserializeObject<CargoTransferAtb>(JsonConvert.SerializeObject(Port()))!.Bay, Is.EqualTo(bay));
    }

}
