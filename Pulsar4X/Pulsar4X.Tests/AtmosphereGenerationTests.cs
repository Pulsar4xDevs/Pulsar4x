using System.Linq;
using System.Collections.Generic;
using NUnit.Framework;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

/// <summary>
/// Gas selection in system generation: a gas with a MinTemperature (iodine) only goes on a body at least that hot, and a
/// TraceOnly gas is never the primary or secondary gas.
/// </summary>
[TestFixture]
[NonParallelizable]
public class AtmosphereGenerationTests
{
    [Test]
    public void Iodine_IsOnlyATraceGas_OfHotBodies()
    {
        var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
        var iodine = game.StartingGameData.AtmosphericGas["iodine"];
        double minTemperature = iodine.MinTemperature!.Value;
        // Make iodine common, so every body it may go on is likely to get it.
        iodine.Weight = 1000;

        int hotWithIodine = 0;
        int checkedAtmospheres = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var system = game.GalaxyGen.StarSystemFactory.CreateSystem(game, "Iodine " + seed, seed);
            foreach (var body in system.GetAllEntitiesWithDataBlob<AtmosphereDB>())
            {
                if (!body.TryGetDataBlob<AtmosphereDB>(out var atmosphere)) throw new KeyNotFoundException(nameof(AtmosphereDB));
                if (!atmosphere.Exists)
                    continue;
                checkedAtmospheres++;
                if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
                if (!atmosphere.Composition.TryGetValue("iodine", out float amount))
                    continue;

                Assert.That(info.BaseTemperature, Is.GreaterThanOrEqualTo(minTemperature), "iodine on a cold body");
                float total = atmosphere.Composition.Values.Sum();
                Assert.That(amount, Is.LessThanOrEqualTo(0.02f * total / 0.98f + 1e-6f), "iodine as more than a trace");
                hotWithIodine++;
            }
        }

        Assert.That(checkedAtmospheres, Is.GreaterThan(0));
        Assert.That(hotWithIodine, Is.GreaterThan(0), "some hot body gets iodine when it is common");
    }
}
