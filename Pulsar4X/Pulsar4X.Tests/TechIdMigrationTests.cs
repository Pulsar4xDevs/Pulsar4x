using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Modding;
using Pulsar4X.Technology;

namespace Pulsar4X.Tests;

/// <summary>
/// The renamed tech ids: the data ships only the new ones, and no unlock list names a tech that does not exist.
/// </summary>
[TestFixture]
[Category("FastCheck")]
public class TechIdMigrationTests
{
    static readonly string[] OldIds =
    {
        "tech-jumpoint-stabilization", "tech-jumpoint-stabilization-size-reduction", "tech-jumpoint-stabilization-time-reduction",
    };

    static (Game game, Entity faction, ModDataStore store) NewGame()
    {
        var loader = new ModLoader();
        var store = new ModDataStore();
        loader.LoadModManifest("Data/basemod/modInfo.json", store);
        loader.LoadScenario("Data/scenarios/warp-tech-start/scenarioInfo.json", store);
        var game = new Game(new NewGameSettings { MaxSystems = 1, CreatePlayerFaction = false, MasterSeed = 4242 }, store);
        game.Settings.EnforceSingleThread = true;
        return (game, FactionFactory.CreateFaction(game, "Tech Typos"), store);
    }

    [Test]
    public void TheShippedTechIds_AreSpelledRight_AndTheOldOnesAreGone()
    {
        var (_, _, store) = NewGame();
        foreach (var oldId in OldIds)
            Assert.That(store.Techs.ContainsKey(oldId), Is.False, oldId);
        foreach (var newId in TechIdMigration.Renamed.Values)
            Assert.That(store.Techs.ContainsKey(newId), Is.True, newId);
        Assert.That(store.Techs.Keys.Where(id => id.Contains("jumpoint")), Is.Empty);
        Assert.That(store.Techs.Values.Select(t => t.Name), Has.None.Contain("Efficency"));
        // No unlock list names a tech that does not exist.
        foreach (var tech in store.Techs.Values)
            foreach (var id in tech.Unlocks.Values.SelectMany(l => l))
                if (id.StartsWith("tech-"))
                    Assert.That(store.Techs.ContainsKey(id), Is.True, $"{tech.UniqueID} unlocks {id}");
    }
}
