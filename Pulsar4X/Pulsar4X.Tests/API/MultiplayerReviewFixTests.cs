using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.People;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests
{
    /// <summary>Regressions for the phase 1-3 review (TessaBot): binding, removal leaks, preview oracle, command oracle.</summary>
    [TestFixture]
    public class MultiplayerReviewFixTests : MultiplayerTestBase
    {
        [Test]
        public void Connect_WithAuthorizer_RefusesNoFactionId_NeverPicksOne()
        {
            _server.FactionBindingAuthorizer = (_, _) => true;
            Assert.That(_server.Connect(new ConnectRequest()).Success, Is.False);
            Assert.That(_server.Connect(new ConnectRequest { Credential = "anything" }).Success, Is.False);
            Assert.That(_server.Connect(new ConnectRequest { FactionId = _human }).Success, Is.True);
        }

        [Test]
        public void EntityRemoved_ReachesOnlyTheFactionThatWasToldAboutIt()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            Assert.That(Entities(human.Events).Any(e => e.Id == _colony.Id), Is.True, "human knows its colony");
            int before = grey.Events.Count;

            _colony.Destroy();

            Assert.That(human.Events.Any(e => e.Type == GameEventType.EntityRemoved && e.EntityId == _colony.Id), Is.True);
            Assert.That(grey.Events.Skip(before).Any(e => e.EntityId == _colony.Id), Is.False,
                "Grey never saw the colony, so it must not hear that it was removed.");
            Assert.That(Wire(grey.Events.Skip(before)), Does.Not.Contain(_colony.Id.ToString() + ","));
        }

        private Pulsar4X.Engine.Entity GreyColonyOnAnotherBody()
        {
            var grey = _game.Factions[_grey];
            var species = SpeciesFactory.CreateSpeciesHuman(grey, _game.GlobalManager);
            var other = _game.Systems[0].GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .First(b => b.Id != _planet.Id && b.HasDataBlob<MassVolumeDB>() && b.HasDataBlob<Pulsar4X.Names.NameDB>());
            return ColonyFactory.CreateColony(grey, species, other, initialPopulation: 1_000_000);
        }

        [Test]
        public void PreviewMove_ToAnUnseenTarget_SaysNotFound_LikeAMissingOne()
        {
            var human = Join(_human);
            var hidden = GreyColonyOnAnotherBody();
            Assume.That(hidden.Manager!.IsEntityVisibleToFaction(hidden, _human), Is.False);

            var unseen = _server.PreviewMove(human.Session, _colony.Id, hidden.Id);
            var missing = _server.PreviewMove(human.Session, _colony.Id, 999_999);
            Assert.That(unseen.Reason, Is.EqualTo("target not found"));
            Assert.That(unseen, Is.EqualTo(missing));
        }

        [Test]
        public void SubmitCommand_UnknownAndForeignEntity_GiveTheSameAnswer()
        {
            var human = Join(_human);
            var hidden = GreyColonyOnAnotherBody();
            var cmd = (GameCommand)new RenameCommand(hidden.Id, "x");
            var foreign = _server.SubmitCommand(human.Session, cmd);
            var missing = _server.SubmitCommand(human.Session, new RenameCommand(999_999, "x"));
            Assert.That(foreign.Accepted, Is.False);
            Assert.That(missing.RejectionReason, Is.EqualTo(foreign.RejectionReason));
        }
    }
}
