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
    public void AnOldSave_WhoseHydrogenSulphideWasIodine_LoadsWithH2S()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        const string scenario = "Pulsar4x.Scenario.WarpTechStart";
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        var game = result!.Value.game;
        var atmosphere = game.Systems.SelectMany(s => s.GetAllDataBlobsOfType<AtmosphereDB>()).First(a => a.Exists);
        atmosphere.Composition["hydrogen-sulphide"] = 0.001f;

        // An old save: iodine's data under "hydrogen-sulphide" and no "iodine".
        foreach (var gases in new[] { game.StartingGameData.AtmosphericGas, game.AtmosphericGases.ToDictionary(g => g.Key, g => g.Value) })
        {
            var gas = gases["hydrogen-sulphide"];
            gas.Name = "Iodine";
            gas.ChemicalSymbol = "I2";
            gas.BoilingPoint = 184.0;
            gas.MeltingPoint = 113.7;
            gas.IsToxicAtPercentage = 0.0001f;
        }
        game.StartingGameData.AtmosphericGas.Remove("iodine");
        game.AtmosphericGases.Remove("iodine");

        var loaded = Game.Load(Game.Save(game));

        foreach (var gas in new[] { loaded.StartingGameData.AtmosphericGas["hydrogen-sulphide"], loaded.AtmosphericGases["hydrogen-sulphide"] })
        {
            Assert.That(gas.ChemicalSymbol, Is.EqualTo("H2S"));
            Assert.That(gas.Name, Is.EqualTo("Hydrogen sulphide"));
            Assert.That(gas.BoilingPoint, Is.EqualTo(-61.0));
        }
        Assert.That(loaded.Systems.SelectMany(s => s.GetAllDataBlobsOfType<AtmosphereDB>()).Count(a => a.Composition.ContainsKey("hydrogen-sulphide")),
            Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public void AnOldSave_LoadsWithTheNewGasIds_InItsDataAndAtmospheres()
    {
        ModsState.RefreshModsList("Data");
        var paths = ModsState.AvailableMods.Where(m => m.Mod.ModName == "Pulsar4x").Select(m => m.Path).ToList();
        const string scenario = "Pulsar4x.Scenario.WarpTechStart";
        var store = GameLifecycle.LoadModStore(paths, ModsState.AvailableMods.Select(m => m.Path), scenario);
        var result = GameLifecycle.CreateGameCore(store, GameLifecycle.BuildQuickstartRequest(paths, GameLifecycle.BuildCatalog(store), 12345678));
        Assert.That(result, Is.Not.Null);
        var game = result!.Value.game;
        var atmosphere = game.Systems.SelectMany(s => s.GetAllDataBlobsOfType<AtmosphereDB>()).First(a => a.Exists);
        atmosphere.Composition["krypton"] = 0.001f;

        // An old save: every "krypton" written as the old misspelling.
        string json = Game.Save(game).Replace("\"krypton\"", "\"kyrpton\"");
        Assert.That(json, Does.Contain("\"kyrpton\""));

        var loaded = Game.Load(json);

        Assert.That(loaded.StartingGameData.AtmosphericGas.Keys, Does.Contain("krypton").And.Not.Contain("kyrpton"));
        Assert.That(loaded.StartingGameData.AtmosphericGas["krypton"].UniqueID, Is.EqualTo("krypton"));
        Assert.That(loaded.AtmosphericGases.Keys, Does.Contain("krypton").And.Not.Contain("kyrpton"));
        var loadedAtmospheres = loaded.Systems.SelectMany(s => s.GetAllDataBlobsOfType<AtmosphereDB>()).ToList();
        Assert.That(loadedAtmospheres.SelectMany(a => a.Composition.Keys), Has.None.EqualTo("kyrpton"));
        Assert.That(loadedAtmospheres.Count(a => a.Composition.ContainsKey("krypton")), Is.GreaterThanOrEqualTo(1));
        Assert.That(loaded.StartingGameData.AtmosphericGas.Keys.ToList(), Is.EqualTo(game.StartingGameData.AtmosphericGas.Keys.ToList()),
            "same gases in the same order, so new systems generate as before");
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
