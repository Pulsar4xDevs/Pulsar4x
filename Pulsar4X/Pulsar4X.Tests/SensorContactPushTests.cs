using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Messaging;
using Pulsar4X.Names;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;

namespace Pulsar4X.Tests;

/// <summary>
/// A contact a <see cref="SensorScan"/> makes mid-game is published to the faction's clients
/// (<see cref="MessageTypes.EntityRevealed"/>, which the game server pushes with the entity's snapshot), as missile
/// contacts are. Before, it went only to the contacts' own change queue, which nothing reads, so the map never got it.
/// </summary>
[TestFixture]
[NonParallelizable]
public class SensorContactPushTests
{
    [Test]
    public void AShipFirstSeenByAScan_IsRevealedToTheFactionsClients()
    {
        var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.WarpTechStart", 12345);
        var game = created.Game;
        game.Settings.EnforceSingleThread = true;
        var player = created.Faction;
        if (!player.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var earth = (info.Colonies.First(c => c.IsValid).TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity;

        // Another faction's ship over Earth, inside the home sensors' reach.
        // The bloc shares ship positions with the player at the start; it stops, so only the sensors can show the ship.
        var stranger = game.Factions.Values.First(f => (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName == "Americas Compact");
        if (!stranger.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        FactionStanceRules.SetGrant(factionInfoDB, player.Id, FactionGrants.Positions, false);
        var design = info.ShipDesigns.Values.First();
        var ship = ShipFactory.CreateShip(design, stranger, earth, "Stranger");
        Assert.That(ship.Manager!.IsEntityVisibleToFaction(ship, player.Id), Is.False, "not seen before the scan");

        var revealed = new List<Message>();
        MessagePublisher.MessageHandler handler = m =>
        {
            revealed.Add(m);
            return Task.CompletedTask;
        };
        game.Messages.Subscribe(MessageTypes.EntityRevealed, handler);
        try
        {
            game.TimePulse.TimeStep(game.TimePulse.GameGlobalDateTime.AddHours(3));
        }
        finally
        {
            game.Messages.Unsubscribe(MessageTypes.EntityRevealed, handler);
        }

        Assert.That(game.TimePulse.LastFault, Is.Null, () => game.TimePulse.LastFault!.ExceptionText);
        Assert.That(ship.Manager.HasSensorContact(player.Id, ship.Id), Is.True, "the home sensors see it");
        Assert.That(revealed.Count(m => m.EntityId == ship.Id && m.FactionId == player.Id), Is.EqualTo(1),
            "one push to the player's clients when the contact is made");
    }
}
