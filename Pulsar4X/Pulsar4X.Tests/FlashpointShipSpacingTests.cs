using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The Sol Flashpoint task forces start spread out: every pair of ships is at least 100 m apart on the system map
/// (which draws the X/Y plane only, so out-of-plane Z offsets look stacked) at t = 0 and after the first second.
/// </summary>
[TestFixture]
[NonParallelizable]
public class FlashpointShipSpacingTests
{
    const string Unn = "Pulsar4x.Scenario.ExpanseFlashpoint";
    const string Mcrn = "Pulsar4x.Scenario.ExpanseFlashpoint.MCRN";
    const string Opa = "Pulsar4x.Scenario.ExpanseFlashpoint.OPA";

    const double MinSeparation_m = 100;

    static Vector3 MapPosition(Entity ship)
    {
        if (!ship.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var p = positionDB.AbsolutePosition;
        return new Vector3(p.X, p.Y, 0);
    }

    static (double Distance, string A, string B, double Distance3D) ClosestPair(List<Entity> ships)
    {
        double best = double.MaxValue, best3D = 0;
        string a = "", b = "";
        for (int i = 0; i < ships.Count; i++)
        for (int j = i + 1; j < ships.Count; j++)
        {
            double d = (MapPosition(ships[i]) - MapPosition(ships[j])).Length();
            if (d < best)
            {
                best = d;
                if (!ships[i].TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
                if (!ships[j].TryGetDataBlob<PositionDB>(out var positionDB2)) throw new KeyNotFoundException(nameof(PositionDB));
                best3D = (positionDB.AbsolutePosition - positionDB2.AbsolutePosition).Length();
                if (!ships[i].TryGetDataBlob<NameDB>(out var nameDB)) throw new KeyNotFoundException(nameof(NameDB));
                a = nameDB.DefaultName;
                if (!ships[j].TryGetDataBlob<NameDB>(out var nameDB2)) throw new KeyNotFoundException(nameof(NameDB));
                b = nameDB2.DefaultName;
            }
        }
        return (best, a, b, best3D);
    }

    [TestCase(Unn)]
    [TestCase(Mcrn)]
    [TestCase(Opa)]
    [Timeout(600_000)]
    public void Ships_StartAtLeast100mApartOnTheMap_AtZeroAndOneSecond(string scenario)
    {
        var created = GameSetup.NewFromScenario("Data", scenario, 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        created.System.IncrementExternalObserver(true);
        var system = created.System;
        var ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.HasDataBlob<OrbitDB>()).ToList();
        Assert.That(ships.Count, Is.GreaterThanOrEqualTo(10), "task forces plus home fleets");

        var t0 = ClosestPair(ships);
        TestContext.Out.WriteLine($"{scenario} t=0: {ships.Count} ships, closest pair {t0.A} / {t0.B}: {t0.Distance:F1} m on the map ({t0.Distance3D:F1} m in 3D)");
        var start = game.TimePulse.GameGlobalDateTime;
        game.TimePulse.TimeStep(start.AddSeconds(1));
        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
        ships = system.GetAllEntitiesWithDataBlob<ShipInfoDB>().Where(s => s.HasDataBlob<OrbitDB>()).ToList();
        var t1 = ClosestPair(ships);
        TestContext.Out.WriteLine($"{scenario} t=1s: closest pair {t1.A} / {t1.B}: {t1.Distance:F1} m on the map ({t1.Distance3D:F1} m in 3D)");

        Assert.That(t0.Distance, Is.GreaterThanOrEqualTo(MinSeparation_m), $"t = 0: {t0.A} and {t0.B} are {t0.Distance:F1} m apart on the map");
        Assert.That(t1.Distance, Is.GreaterThanOrEqualTo(MinSeparation_m), $"t = 1 s: {t1.A} and {t1.B} are {t1.Distance:F1} m apart on the map");
    }
}
