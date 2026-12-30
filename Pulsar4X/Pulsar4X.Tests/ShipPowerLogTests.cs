using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Energy;

namespace Pulsar4X.Tests;

/// <summary>What a ship keeps of its recent power for the Power window's graphs (<see cref="ShipPowerLog"/>).</summary>
[TestFixture]
public class ShipPowerLogTests
{
    static readonly DateTime Start = new(2050, 1, 1);

    static ShipPowerFlow Engines(double kW) => new(0, 0, kW, 0, 0, 0, kW, 0, 0);

    static double Energy(IEnumerable<ShipPowerSample> log) => log.Sum(s => s.Flow.Engines * (s.To - s.From).TotalHours);

    [Test]
    public void ASteadyShip_IsOneStretch()
    {
        var log = new List<ShipPowerSample>();
        for (int hour = 0; hour < 100; hour++)
            ShipPowerLog.Add(log, Start.AddHours(hour), Start.AddHours(hour + 1), Engines(10));
        Assert.That(log, Is.EqualTo(new[] { new ShipPowerSample(Start, Start.AddHours(100), Engines(10)) }));
    }

    [Test]
    public void ChangesWithinAnHour_AreOne_AndKeepTheirEnergy()
    {
        var log = new List<ShipPowerSample>();
        ShipPowerLog.Add(log, Start, Start.AddHours(5), Engines(10));
        for (int minute = 0; minute < 120; minute++)
            ShipPowerLog.Add(log, Start.AddHours(5).AddMinutes(minute), Start.AddHours(5).AddMinutes(minute + 1), Engines(minute % 2 == 0 ? 100 : 0));
        Assert.That(log, Has.Count.EqualTo(3));
        Assert.That(Energy(log), Is.EqualTo(5 * 10 + 2 * 50).Within(0.1));
    }

    [Test]
    public void OnTheStartsShips_WhatIsMadeIsWhatIsUsedOrStored()
    {
        var (game, faction, _) = LaunchPanelTests.Start();
        var start = game.TimePulse.GameGlobalDateTime;
        game.TimePulse.TimeStep(start + TimeSpan.FromDays(2));
        int checkedShips = 0;
        foreach (var ship in game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<Pulsar4X.Ships.ShipInfoDB>()).Where(s => s.FactionOwnerID == faction.Id))
        {
            if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var db) || !ShipPowerLog.CanRun(db))
                continue;
            checkedShips++;
            Assert.That(ShipPowerLog.UpTo(ship, db, ship.StarSysDateTime)[^1].To, Is.EqualTo(ship.StarSysDateTime), "up to now, though nothing changed");
            // Now, and with the batteries drained: what is left of the plant's power goes into them.
            foreach (bool drained in new[] { false, true })
            {
                if (drained)
                    db.EnergyStored[db.EnergyType.UniqueID] = 0;
                var flow = ShipPowerLog.Flow(ship, db, 0);
                double charging = drained ? EnergyGenProcessor.StoreRates(db).chargeIn : 0;
                Assert.That(flow.Solar + flow.Isotopes + flow.Reactor + flow.Cells + flow.Batteries,
                    Is.EqualTo(flow.LifeSupport + flow.Engines + flow.Sensors + flow.OtherLoads + charging).Within(0.01), $"ship {ship.Id}, drained {drained}");
            }
        }
        Assert.That(checkedShips, Is.GreaterThan(0));
    }

    [Test]
    public void OldStretchesGo_AndThereAreNeverTooMany()
    {
        var log = new List<ShipPowerSample>();
        for (int hour = 0; hour < 1000; hour++)
            ShipPowerLog.Add(log, Start.AddHours(hour), Start.AddHours(hour + 1), Engines(hour % 2 == 0 ? 10 : 20));
        Assert.That(log, Has.Count.LessThanOrEqualTo(120));
        Assert.That(log[^1].To, Is.EqualTo(Start.AddHours(1000)));

        ShipPowerLog.Add(log, Start.AddHours(1000), Start.AddHours(2000), Engines(5));
        Assert.That(log, Has.Count.EqualTo(1), "what ended over ten days ago is gone");
    }
}
