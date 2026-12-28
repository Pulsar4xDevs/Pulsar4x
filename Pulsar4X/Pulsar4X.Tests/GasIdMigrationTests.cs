using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Blueprints;
using Pulsar4X.Client;
using Pulsar4X.Client.Host;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;

namespace Pulsar4X.Tests;

/// <summary>
/// Mod data coupling step 8 (docs/plans/mod-data-coupling.md): the misspelt gas ids are fixed in basemod, and a save or
/// a mod that still uses an old id reads it as the new one.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("FastCheck")]
public class GasIdMigrationTests
{
    static ModDataStore Basemod()
    {
        var store = new ModDataStore();
        new ModLoader().LoadModManifest("Data/basemod/modInfo.json", store);
        return store;
    }

    [Test]
    public void Basemod_UsesTheCorrectedIds()
    {
        var gases = Basemod().AtmosphericGas;

        Assert.That(gases.Keys, Is.SupersetOf(GasIdMigration.Renamed.Values));
        Assert.That(gases.Keys, Has.None.AnyOf(GasIdMigration.Renamed.Keys.ToArray()));
        Assert.That(gases["krypton"].ChemicalSymbol, Is.EqualTo("Kr"));
        Assert.That(gases["hydrogen-deuteride"].ChemicalSymbol, Is.EqualTo("HD"));
    }

    [Test]
    public void Basemod_HydrogenSulphideIsH2S_AndIodineIsItsOwnHotTraceGas()
    {
        var gases = Basemod().AtmosphericGas;

        Assert.That(gases["hydrogen-sulphide"].ChemicalSymbol, Is.EqualTo("H2S"));
        Assert.That(gases["hydrogen-sulphide"].Name, Is.EqualTo("Hydrogen sulphide"));
        Assert.That(gases["hydrogen-sulphide"].BoilingPoint, Is.EqualTo(-61.0));
        Assert.That(gases["iodine"].ChemicalSymbol, Is.EqualTo("I2"));
        Assert.That(gases["iodine"].MinTemperature, Is.EqualTo(gases["iodine"].BoilingPoint));
        Assert.That(gases["iodine"].TraceOnly, Is.True);
    }

    [Test]
    public void AModThatEditsAnOldId_EditsTheRenamedGas()
    {
        var store = Basemod();
        int count = store.AtmosphericGas.Count;
        string dir = Path.Combine(Path.GetTempPath(), "gas-id-migration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "modInfo.json"),
                "{ \"ModName\": \"GasFix\", \"Namespace\": \"GasFix\", \"DataFiles\": [ \"gases.json\" ] }");
            File.WriteAllText(Path.Combine(dir, "gases.json"),
                "[ { \"Type\": \"Gas\", \"Payload\": { \"UniqueID\": \"kyrpton\", \"Weight\": 7.0 } } ]");

            new ModLoader().LoadModManifest(Path.Combine(dir, "modInfo.json"), store);
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        Assert.That(store.AtmosphericGas.Count, Is.EqualTo(count), "no second krypton");
        Assert.That(store.AtmosphericGas["krypton"].Weight, Is.EqualTo(7));
        Assert.That(store.AtmosphericGas["krypton"].ChemicalSymbol, Is.EqualTo("Kr"), "the rest of krypton is kept");
    }
}
