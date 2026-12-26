using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Fleets;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// The ship entity card reads ShipView, Fleets & Orders reads ShipSnapshot. Both must name the seated captain, even when
/// the captain's entity is not in the ship's own system manager (people are not moved between systems with their ship).
/// </summary>
[TestFixture]
public class ShipCardCaptainTests : ApiTestBase
{
    static string Name(Entity e) => e.TryGetDataBlob<NameDB>(out var n) ? n.DefaultName : "";

    static IEnumerable<ShipSnapshot> Flatten(FleetSnapshot f) => f.Ships.Concat(f.SubFleets.SelectMany(Flatten));

    static void RemoveTagged(Game game)
    {
        foreach (var m in game.GlobalManagerDictionary.Values)
            m.RemoveTaggedEntitys();
    }

    [Test]
    public void ShipCard_ShowsTheCaptain_WhenTheCaptainIsInAnotherManager()
    {
        var session = Connect();
        int factionId = session.FactionId;
        var captain = CommanderFactory.Create(_game.Systems[0], factionId,
            new CommanderDB("Test Captain", 6, CommanderTypes.Navy));
        var ship = Entity.Create(factionId);
        _game.Systems[0].AddEntity(ship, new List<BaseDataBlob> { new ShipInfoDB { CommanderID = captain.Id }, new NameDB("ISS Test", factionId, "ISS Test") });
        if (!_game.Factions[factionId].TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
        fleetDB.AddChild(ship);

        void Check(string when)
        {
            var view = _projector.ProjectEntity(ship, factionId).Views.OfType<ShipView>().Single();
            var (fleets, unattached) = _projector.ProjectFleetHierarchy(factionId);
            var snap = fleets.SelectMany(Flatten).Concat(unattached).Single(s => s.Id == ship.Id);
            Assert.That(snap.CommanderId, Is.EqualTo(captain.Id), when + ": fleet list knows the captain");
            Assert.That(snap.CommanderName, Is.EqualTo("Test Captain"), when + ": fleet list names the captain");
            Assert.That(view.CommanderId, Is.EqualTo(captain.Id), when + ": ship card knows the captain");
            Assert.That(view.CommanderName, Is.EqualTo("Test Captain"), when + ": ship card names the captain");
        }

        Check("captain in the ship's system");

        // Captain left behind in the global manager (as after the ship changes system without its people).
        _game.GlobalManager.Transfer(captain);
        RemoveTagged(_game);
        Assert.That(captain.Manager, Is.SameAs(_game.GlobalManager));
        Assert.That(_game.Systems[0].TryGetEntityById(captain.Id, out _), Is.False, "captain no longer in the ship's system");
        Check("captain in the global manager");

        // Captain in another star system.
        if (_game.Systems.Count > 1)
        {
            _game.Systems[1].Transfer(captain);
            RemoveTagged(_game);
            Check("captain in another star system");
        }

        // Empty chair: both say no captain.
        ship.TryGetDataBlob<ShipInfoDB>(out var info);
        info!.CommanderID = -1;
        var empty = _projector.ProjectEntity(ship, factionId).Views.OfType<ShipView>().Single();
        Assert.That(empty.CommanderId, Is.Null);
        Assert.That(empty.CommanderName, Is.Null);
    }

    [Test]
    public void LoadedThrumbroodSave_ShipCardsNameEveryExpeditionCaptain()
    {
        string? path = Environment.GetEnvironmentVariable("ADA_THRUMBROOD_SAVE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            Assert.Ignore("Set ADA_THRUMBROOD_SAVE to a copy of ThrumbroodDiscovery.sav");
        var game = Game.LoadFromFile(path!);
        var projector = new GameProjector(game);
        var fleet = game.GlobalManagerDictionary.Values.SelectMany(m => m.GetAllEntitiesWithDataBlob<FleetDB>())
            .Single(f => Name(f) == ThrumbroodExpeditionOfficers.FleetName);
        int factionId = fleet.FactionOwnerID;
        var ships = FleetChildDuty.Descendants(fleet).Where(s => s.HasDataBlob<ShipInfoDB>()).ToList();
        Assert.That(ships, Has.Count.EqualTo(5));

        void CheckAll(string when)
        {
            var (fleets, unattached) = projector.ProjectFleetHierarchy(factionId);
            var snaps = fleets.SelectMany(Flatten).Concat(unattached).ToList();
            foreach (var s in ships)
            {
                s.TryGetDataBlob<ShipInfoDB>(out var info);
                Assert.That(info!.CommanderID, Is.GreaterThanOrEqualTo(0), Name(s) + " has a captain");
                Assert.That(s.Manager!.TryGetGlobalEntityById(info.CommanderID, out var captain), Is.True);
                string captainName = captain.GetName(factionId);
                var view = projector.ProjectEntity(s, factionId).Views.OfType<ShipView>().Single();
                var snap = snaps.Single(x => x.Id == s.Id);
                TestContext.Out.WriteLine($"{when}: {Name(s)} card='{view.CommanderName}' ({view.CommanderId}) fleet='{snap.CommanderName}' ({snap.CommanderId})");
                Assert.That(snap.CommanderName, Is.EqualTo(captainName), when + ": fleet list " + Name(s));
                Assert.That(view.CommanderId, Is.EqualTo(info.CommanderID), when + ": card id " + Name(s));
                Assert.That(view.CommanderName, Is.EqualTo(captainName), when + ": card name " + Name(s));
            }
        }

        CheckAll("as loaded");

        // Put every expedition captain in the global manager, as when the ship and its people end up in different managers.
        foreach (var s in ships)
        {
            s.TryGetDataBlob<ShipInfoDB>(out var info);
            if (s.Manager!.TryGetGlobalEntityById(info!.CommanderID, out var captain))
                game.GlobalManager.Transfer(captain);
        }
        RemoveTagged(game);
        CheckAll("captains in the global manager");
    }
}
