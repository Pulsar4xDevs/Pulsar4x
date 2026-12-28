using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Messaging;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Sensors;

namespace Pulsar4X.Tests;

/// <summary>
/// A faction's sensor contact list (docs/plans/data-retention.md, audit #6 and #8): one contact and one EntityRemoved
/// subscription per entity, and contacts on destroyed entities forgotten after <see cref="DataRetentionSettings.ForgetDestroyedContactDays"/>.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorContactRetentionTests
{
    [Test]
    public void ReacquiredEntity_NewContactReplacesTheOld_OldStopsListening()
    {
        var (game, faction, sol) = BuildEarth();
        var target = Target(sol, "Drifter");
        var now = game.TimePulse.GameGlobalDateTime;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));

        var first = new SensorContact(faction, target, now);
        Assert.That(Subscriptions(game, first), Is.EqualTo(1));
        var second = new SensorContact(faction, target, now.AddDays(1));

        Assert.That(info.SensorContacts[target.Id], Is.SameAs(second));
        Assert.That(info.SensorContacts.Count(kv => kv.Key == target.Id), Is.EqualTo(1));
        Assert.That(Subscriptions(game, first), Is.EqualTo(0), "the replaced contact no longer listens for the entity's removal");
        Assert.That(Subscriptions(game, second), Is.EqualTo(1));
        second.Unsubscribe();
    }

    [Test]
    public void DestroyedEntity_ForgottenAYearAfterLastSeen_LiveEntityKept()
    {
        var (game, faction, sol) = BuildEarth();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var now = game.TimePulse.GameGlobalDateTime;
        var live = Target(sol, "Live");
        var doomed = Target(sol, "Doomed");
        var liveContact = new SensorContact(faction, live, now);
        var doomedContact = new SensorContact(faction, doomed, now);
        doomed.Destroy();
        Assert.That(doomed.IsValid, Is.False);

        int days = DataRetentionSettings.DefaultForgetDestroyedContactDays;
        Assert.That(SensorContactRetention.ForgetDestroyed(info, now.AddDays(days - 1), game.Settings.Retention), Is.EqualTo(0));
        Assert.That(info.SensorContacts.ContainsKey(doomed.Id), Is.True, "kept for a year after it was last seen");
        Assert.That(SensorContactRetention.ForgetDestroyed(info, now.AddDays(days - 1).AddHours(1), game.Settings.Retention), Is.EqualTo(0),
            "once per game day");

        Assert.That(SensorContactRetention.ForgetDestroyed(info, now.AddDays(days), game.Settings.Retention), Is.EqualTo(1));
        Assert.That(info.SensorContacts.ContainsKey(doomed.Id), Is.False);
        Assert.That(Subscriptions(game, doomedContact), Is.EqualTo(0));

        Assert.That(SensorContactRetention.ForgetDestroyed(info, now.AddDays(10 * days), game.Settings.Retention), Is.EqualTo(0));
        Assert.That(info.SensorContacts[live.Id], Is.SameAs(liveContact), "a live entity is never forgotten, seen or not");
        liveContact.Unsubscribe();
    }

    [Test]
    public void ZeroDays_NeverForgets()
    {
        var (game, faction, sol) = BuildEarth();
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var now = game.TimePulse.GameGlobalDateTime;
        var doomed = Target(sol, "Doomed");
        new SensorContact(faction, doomed, now).Unsubscribe();
        doomed.Destroy();

        game.Settings.Retention.ForgetDestroyedContactDays = 0;
        Assert.That(SensorContactRetention.ForgetDestroyed(info, now.AddYears(50), game.Settings.Retention), Is.EqualTo(0));
        Assert.That(info.SensorContacts.ContainsKey(doomed.Id), Is.True);
    }

    [Test]
    public void SaveLoad_OldDestroyedContactsAreForgotten_RecentOnesAndTheSettingKept()
    {
        var (game, faction, sol) = BuildEarth();
        int factionId = faction.Id;
        var now = game.TimePulse.GameGlobalDateTime;
        var live = Target(sol, "Live");
        var longGone = Target(sol, "LongGone");
        var justGone = Target(sol, "JustGone");
        new SensorContact(faction, live, now.AddDays(-800)).Unsubscribe();
        new SensorContact(faction, longGone, now.AddDays(-400)).Unsubscribe();
        new SensorContact(faction, justGone, now.AddDays(-10)).Unsubscribe();
        longGone.Destroy();
        justGone.Destroy();
        game.Settings.Retention.ForgetDestroyedContactDays = 300;
        // As a save from before the rule: nothing forgotten yet.
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        Assert.That(info.SensorContacts.Keys, Is.SupersetOf(new[] { live.Id, longGone.Id, justGone.Id }));

        var loaded = Game.Load(Game.Save(game));

        Assert.That(loaded.Settings.Retention.ForgetDestroyedContactDays, Is.EqualTo(300));
        if (!loaded.Factions[factionId].TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var contacts = factionInfoDB.SensorContacts;
        Assert.That(contacts.ContainsKey(live.Id), Is.True);
        Assert.That(contacts.ContainsKey(justGone.Id), Is.True);
        Assert.That(contacts.ContainsKey(longGone.Id), Is.False, "destroyed and last seen 400 days ago");
    }

    // ---- helpers ----

    /// <summary>EntityRemoved subscriptions held by this contact on <paramref name="game"/>'s message bus.</summary>
    static int Subscriptions(Game game, SensorContact contact)
    {
        var field = typeof(MessagePublisher).GetField("subscribers", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        var all = field!.GetValue(game.Messages)!;
        var tryGet = all.GetType().GetMethod("TryGetValue")!;
        var args = new object?[] { MessageTypes.EntityRemoved, null };
        if (!(bool)tryGet.Invoke(all, args)!)
            return 0;
        int count = 0;
        foreach (var sub in (IEnumerable)args[1]!)
        {
            var handler = (Delegate)sub.GetType().GetField("Item1")!.GetValue(sub)!;
            if (ReferenceEquals(handler.Target, contact))
                count++;
        }
        return count;
    }

    static Entity Target(StarSystem sol, string name)
    {
        var target = Entity.Create();
        sol.AddEntity(target, new List<BaseDataBlob> { new PositionDB(1.0e11, 0, 0), new NameDB(name) });
        return target;
    }

    static (Game game, Entity faction, StarSystem sol) BuildEarth()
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
        return (game, player, sol);
    }
}
