using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Names;
using Pulsar4X.People;

namespace Pulsar4X.Tests;

/// <summary>
/// Ship, fleet and colony log books held to <see cref="DataRetentionSettings.ShipLog"/>
/// (docs/plans/data-retention.md, audit #4): bounded growth, the newest lines kept as they were, saves and old saves.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ShipLogRetentionTests
{
    [SetUp]
    public void SetUp() => EventManager.Instance.Clear();

    [TearDown]
    public void TearDown() => EventManager.Instance.Clear();

    [Test]
    public void BusyColony_ThousandDays_CountsBounded_NewestLinesKept()
    {
        var game = BuildEarth();
        var colony = Colony(game);
        var day0 = new DateTime(2100, 1, 1);
        var all = new List<(DateTime At, string Text, bool Routine)>();

        for (int d = 0; d < 1000; d++)
        {
            var at = day0.AddDays(d);
            for (int k = 0; k < 3; k++)
            {
                // As NoteMarketChange writes it, at the test's clock.
                ShipLogBook.Append(colony, at, ShipLogKind.Action, "Market: dropped Iron.", allowRepeat: true);
                all.Add((at, "Market: dropped Iron.", true));
            }
            ShipLogBook.Append(colony, at, ShipLogKind.Own, $"Order {d}.");
            all.Add((at, $"Order {d}.", false));

            var book = Book(colony);
            Assert.That(book.Entries.Count(e => e.Routine), Is.LessThanOrEqualTo(ShipLogRetention.DefaultRoutineMaxLines));
            Assert.That(book.Entries.Count(e => !e.Routine), Is.LessThanOrEqualTo(ShipLogRetention.DefaultMaxLines));
        }

        var entries = Book(colony).Entries;
        var routine = all.Where(l => l.Routine).TakeLast(ShipLogRetention.DefaultRoutineMaxLines).ToList();
        var orders = all.Where(l => !l.Routine).TakeLast(ShipLogRetention.DefaultMaxLines).ToList();
        Assert.That(entries.Where(e => e.Routine).Select(e => e.Text), Is.EqualTo(routine.Select(l => l.Text)));
        Assert.That(entries.Where(e => !e.Routine).Select(e => e.Text), Is.EqualTo(orders.Select(l => l.Text)),
            "the newest 500 order lines, as an unlimited log would end");
        Assert.That(entries[^1].Text, Is.EqualTo("Order 999."), "the last line (read by the refuel stop) is unchanged");
        for (int i = 1; i < entries.Count; i++)
            Assert.That(entries[i].At, Is.GreaterThanOrEqualTo(entries[i - 1].At), "still oldest first");
    }

    [Test]
    public void SparseShip_LinesOlderThanTwoYearsGo()
    {
        var game = BuildEarth();
        var ship = Colony(game);
        var day0 = new DateTime(2100, 1, 1);
        for (int d = 0; d < 3000; d += 10)
            ShipLogBook.Append(ship, day0.AddDays(d), ShipLogKind.Own, $"Line {d}.");

        var last = day0.AddDays(2990);
        var entries = Book(ship).Entries;
        Assert.That(entries.Count, Is.LessThan(ShipLogRetention.DefaultMaxLines), "the age limit binds, not the count");
        Assert.That(entries.All(e => (last - e.At).TotalDays <= ShipLogRetention.DefaultMaxAgeDays), Is.True);
        Assert.That(entries[0].At, Is.EqualTo(last.AddDays(-730)));
        Assert.That(entries[^1].Text, Is.EqualTo("Line 2990."));
    }

    [Test]
    public void ZeroLimits_KeepEverything()
    {
        var game = BuildEarth();
        game.Settings.Retention.ShipLog = new ShipLogRetention { MaxLines = 0, MaxAgeDays = 0, RoutineMaxLines = 0, RoutineMaxAgeDays = 0 };
        var colony = Colony(game);
        var day0 = new DateTime(2100, 1, 1);
        for (int d = 0; d < 1200; d++)
            ShipLogBook.Append(colony, day0.AddDays(d * 3), ShipLogKind.Own, $"Line {d}.");
        Assert.That(Book(colony).Entries, Has.Count.EqualTo(1200));
    }

    [Test]
    public void SaveLoad_KeepsLinesAndRoutineFlag()
    {
        var game = BuildEarth();
        var colony = Colony(game);
        int colonyId = colony.Id;
        var now = game.TimePulse.GameGlobalDateTime;
        for (int d = 0; d < 300; d++)
        {
            ShipLogBook.NoteIndustryChange(colony, "cancelled Gizmo on Factory");
            ShipLogBook.Append(colony, now, ShipLogKind.Own, $"Order {d}.");
        }
        var before = Book(colony).Entries.Select(e => (e.At, e.Kind, e.Text, e.Routine)).ToList();
        Assert.That(before.Count(e => e.Routine), Is.EqualTo(ShipLogRetention.DefaultRoutineMaxLines));

        var loaded = Load(Game.Save(game));

        var after = Book(EntityById(loaded, colonyId)).Entries.Select(e => (e.At, e.Kind, e.Text, e.Routine)).ToList();
        Assert.That(after, Is.EqualTo(before));
    }

    [Test]
    public void OldSave_EveryLineKept_NoFlagsNoSettings_TrimmedOnLoad()
    {
        var game = BuildEarth();
        game.Settings.Retention.ShipLog = new ShipLogRetention { MaxLines = 0, MaxAgeDays = 0, RoutineMaxLines = 0, RoutineMaxAgeDays = 0 };
        var colony = Colony(game);
        int colonyId = colony.Id;
        var now = game.TimePulse.GameGlobalDateTime;
        for (int d = 0; d < 900; d++)
        {
            ShipLogBook.NoteMarketChange(colony, "dropped Iron");
            ShipLogBook.Append(colony, now, ShipLogKind.Own, $"Order {d}.");
        }
        var saved = Book(colony).Entries.Select(e => e.Text).ToList();
        Assert.That(saved, Has.Count.EqualTo(1800));

        // As an older build wrote it: no Routine flags, no retention settings.
        var root = JObject.Parse(Game.Save(game));
        foreach (var entry in root.Descendants().OfType<JObject>().Where(o => o["Routine"] != null && o["Text"] != null).ToList())
            entry.Remove("Routine");
        var settingsJson = root.Descendants().OfType<JObject>().Single(o => o["Retention"] is JObject && o["MasterSeed"] != null);
        settingsJson.Remove("Retention");

        var loaded = Load(root.ToString(Newtonsoft.Json.Formatting.None));

        Assert.That(loaded.Settings.Retention.ShipLog.MaxLines, Is.EqualTo(ShipLogRetention.DefaultMaxLines));
        var entries = Book(EntityById(loaded, colonyId)).Entries;
        Assert.That(entries.Any(e => e.Routine), Is.False, "an old line is not routine");
        Assert.That(entries.Select(e => e.Text), Is.EqualTo(saved.TakeLast(ShipLogRetention.DefaultMaxLines)),
            "the newest 500 lines, as they were");
    }

    // ---- helpers ----

    static ShipLogDB Book(Entity entity)
    {
        Assert.That(entity.TryGetDataBlob<ShipLogDB>(out var book), Is.True);
        return book!;
    }

    static Entity Colony(Game game)
    {
        var colony = game.Systems.Single(s => s.ID == "system-sol").GetAllEntitiesWithDataBlob<ColonyInfoDB>().First();
        if (colony.TryGetDataBlob<ShipLogDB>(out var book))
            book.Entries.Clear();
        return colony;
    }

    static Game Load(string json)
    {
        EntityIDGenerator.NextId = 0;
        Game.EntityIDCounter = 0;
        return Game.Load(json);
    }

    static Entity EntityById(Game game, int id)
    {
        Assert.That(game.Systems.Single(s => s.ID == "system-sol").TryGetEntityById(id, out var entity), Is.True);
        return entity!;
    }

    static Game BuildEarth()
    {
        var modLoader = new ModLoader();
        var store = new ModDataStore();
        modLoader.LoadModManifest("Data/basemod/modInfo.json", store);
        modLoader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);

        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false }, store);
        game.Settings.EnforceSingleThread = true;
        StarSystemFactory.LoadFromBlueprint(game, store.Systems["system-sol"]);

        var player = FactionFactory.CreateBasicFaction(game, "United Earth Corp", "UEC", 0);
        player.FactionOwnerID = player.Id;
        game.LocalHumanFactionId = player.Id;

        var sol = game.Systems.Single(s => s.ID == "system-sol");
        var species = SpeciesFactory.CreateFromBlueprint(sol, store.Species["species-human"]);
        species.FactionOwnerID = player.Id;

        var earth = NameLookup.GetFirstEntityWithName(sol, "Earth");
        ColonyFactory.CreateFromBlueprint(game, player, species, sol, earth, store.Colonies["colony-earth"]);
        return game;
    }
}
