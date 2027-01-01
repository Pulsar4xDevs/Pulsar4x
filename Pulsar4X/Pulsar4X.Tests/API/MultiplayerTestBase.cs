using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Galaxy;
using Pulsar4X.Colonies;
using Pulsar4X.People;

namespace Pulsar4X.Tests
{
    /// <summary>Two player factions in one Sol game: Human (colony on Earth + a ship) and Grey (nothing yet).</summary>
    public abstract class MultiplayerTestBase
    {
        private protected Entity _colony = null!, _planet = null!;
        private protected Game _game = null!;
        private protected EngineGameServer _server = null!;
        private protected int _human, _grey;

        [SetUp]
        public void SetUpMultiplayer()
        {
            _game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            _game.Settings.EnforceSingleThread = true;
            var players = _game.Factions.Keys.Where(id => id != _game.GameMasterFaction.Id).OrderBy(id => id).ToList();
            (_human, _grey) = (players[0], players[1]);

            // Human gets a colony (its secret to keep); Grey has nothing and knows no systems.
            var human = _game.Factions[_human];
            var species = SpeciesFactory.CreateSpeciesHuman(human, _game.GlobalManager);
            _planet = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<Pulsar4X.Names.NameDB>());
            _colony = Pulsar4X.Colonies.ColonyFactory.CreateColony(human, species, _planet, initialPopulation: 9_000_000);
            (_colony.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb44) ? gdb44 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).SetName(_human, "Serial Peacemaker");
            var known = (human.TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb45) ? gdb45 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).KnownSystems;
            if (!known.Contains(_game.Systems[0].ID)) known.Add(_game.Systems[0].ID);
            _server = new EngineGameServer(_game);
        }

        [TearDown]
        public void TearDownMultiplayer() => _server.Dispose();

        private protected (PlayerSession Session, List<GameEventEnvelope> Events, IDisposable Sub) Join(int factionId)
        {
            var result = _server.Connect(new ConnectRequest { PlayerName = "t", FactionId = factionId });
            Assert.That(result.Success, Is.True, result.FailureReason);
            var events = new List<GameEventEnvelope>();
            var sub = _server.Subscribe(result.Session, e => { lock (events) events.Add(e); });
            return (result.Session, events, sub);
        }

        // Every entity snapshot the stream carried, wherever it travelled (system reveals and entity deltas).
        private protected static IEnumerable<EntitySnapshot> Entities(IEnumerable<GameEventEnvelope> events)
            => events.SelectMany(e => (e.System?.Entities ?? Array.Empty<EntitySnapshot>())
                .Concat(e.Entity != null ? new[] { e.Entity } : Array.Empty<EntitySnapshot>()));

        private protected static string Wire(IEnumerable<GameEventEnvelope> events)
            => string.Concat(events.Select(WireJson.Serialize));
    }
}
