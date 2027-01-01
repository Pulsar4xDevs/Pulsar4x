using System.Linq;
using NUnit.Framework;
using Pulsar4X.Engine;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    [TestFixture]
    public class MultiplayerFoundingTests
    {
        [Test]
        public void AddHumanFaction_FoundsASecondPlayer_AndItSurvivesSaveAndLoad()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
            var game = created.Game;
            Assert.That(game.AdditionalHumanFactionIds, Is.Empty, "a normal new game has one human");

            var mars = GameSetup.AddHumanFaction(game, "Mars Corp", "MC", 500_000, "species-human", "colony-early-earth", "system-sol", "mars");

            Assert.That(game.IsHumanFaction(created.Faction.Id), Is.True);
            Assert.That(game.IsHumanFaction(mars.Id), Is.True);
            Assert.That(game.LocalHumanFactionId, Is.EqualTo(created.Faction.Id), "the first human stays the local/host faction");
            var info = (mars.TryGetDataBlob<FactionInfoDB>(out var gdb47) ? gdb47 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            Assert.That(info.KnownSystems, Does.Contain(created.System.ID));
            var colonies = created.System.GetAllEntitiesWithDataBlob<Pulsar4X.Colonies.ColonyInfoDB>().Where(c => c.FactionOwnerID == mars.Id).ToList();
            Assert.That(colonies, Has.Count.EqualTo(1));
            Assert.That(game.Factions.Values.Count(f => f.Id == mars.Id), Is.EqualTo(1));

            string json = Game.Save(game);
            var loaded = Game.Load(json);
            Assert.That(loaded.AdditionalHumanFactionIds, Is.EquivalentTo(new[] { mars.Id }));
            Assert.That(loaded.IsHumanFaction(mars.Id), Is.True);
        }

        [Test]
        public void AddHumanFaction_RefusesUnknownIds()
        {
            var created = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 12345);
            Assert.Throws<System.InvalidOperationException>(() => GameSetup.AddHumanFaction(created.Game, "X", "X", 1, "nope", "colony-early-earth", "system-sol", "mars"));
            Assert.Throws<System.InvalidOperationException>(() => GameSetup.AddHumanFaction(created.Game, "X", "X", 1, "species-human", "colony-early-earth", "system-sol", "no-body"));
            Assert.That(created.Game.AdditionalHumanFactionIds, Is.Empty);
        }
    }
}
