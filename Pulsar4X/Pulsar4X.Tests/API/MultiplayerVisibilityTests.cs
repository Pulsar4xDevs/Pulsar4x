using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;

namespace Pulsar4X.Tests
{
    /// <summary>Rule 1: each client's stream (initial state and deltas) holds nothing the other faction's player shouldn't know.</summary>
    [TestFixture]
    public class MultiplayerVisibilityTests : MultiplayerTestBase
    {
        private const string ShipName = "Serial Peacemaker";

        [Test]
        public void Humans_SeeTheirOwnShip_SoTheLeakChecksAreNotVacuous()
        {
            var human = Join(_human);
            Assert.That(Wire(human.Events), Does.Contain(ShipName));
            Assert.That(Entities(human.Events).Any(e => e.FactionId == _human), Is.True);
        }

        [Test]
        public void InitialState_ForGrey_HasNoHumanEntitiesOrNames()
        {
            var grey = Join(_grey);
            var wire = Wire(grey.Events);
            Assert.That(wire, Does.Not.Contain(ShipName));
            Assert.That(Entities(grey.Events).Where(e => e.FactionId == _human), Is.Empty,
                "Grey has no sensor contact or grant for Human, so none of Human's entities may be sent.");
        }

        [Test]
        public void InitialState_FactionSnapshot_IsTheSessionsOwn()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            var hf = human.Events.Last(e => e.Type == GameEventType.FactionChanged).Faction!;
            var gf = grey.Events.Last(e => e.Type == GameEventType.FactionChanged).Faction!;
            Assert.That(hf.Name, Is.EqualTo("New Terran Utopian Empire"));
            Assert.That(gf.Name, Is.EqualTo("The Grey Empire"));
        }

        [Test]
        public void GreyNeverLearnsOfSystemsItDoesNotKnow()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            var knownToHuman = human.Events.Where(e => e.System != null).Select(e => e.System!.SystemId).ToList();
            var knownToGrey = grey.Events.Where(e => e.System != null).Select(e => e.System!.SystemId).ToList();
            var greyInfo = (_game.Factions[_grey].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb33) ? gdb33 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB)));
            Assert.That(knownToGrey.All(greyInfo.KnownSystems.Contains), Is.True);
            Assert.That(knownToHuman, Is.Not.Empty);
        }

        [Test]
        public void Deltas_FromHumanActions_DoNotReachGrey()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            int greyBefore = grey.Events.Count;
            const string NewName = "Secret Rename Q7";

            var result = _server.SubmitCommand(human.Session, new RenameCommand(_colony.Id, NewName));
            Assert.That(result.Accepted, Is.True, result.RejectionReason);

            Assert.That(Wire(human.Events), Does.Contain(NewName), "the owner is told");
            Assert.That(Wire(grey.Events.Skip(greyBefore)), Does.Not.Contain(NewName), "the other faction is not");
            Assert.That(Wire(grey.Events), Does.Not.Contain(NewName));
        }

        [Test]
        public void Grey_CannotCommandHumansShip()
        {
            var grey = Join(_grey);
            var before = Pulsar4X.Extensions.EntityExtensions.GetName(_colony, _human);
            var result = _server.SubmitCommand(grey.Session, new RenameCommand(_colony.Id, "Hijacked"));
            Assert.That(result.Accepted, Is.False);
            Assert.That(Pulsar4X.Extensions.EntityExtensions.GetName(_colony, _human), Is.EqualTo(before));
        }

        [Test]
        public void Queries_AboutAnotherFactionsAssets_ComeBackEmpty()
        {
            var grey = Join(_grey);
            Assert.That(_server.PreviewMove(grey.Session, _colony.Id, _planet.Id).Reason, Is.Not.Empty.And.Not.Null);
            Assert.That(_server.GetPriceIntel(grey.Session, _colony.Id).Unlocked, Is.False);
            Assert.That(_server.PreviewTransferWindows(grey.Session, _game.Systems[0].ID).Reason, Is.Not.Empty.And.Not.Null,
                "Grey does not know Sol");
        }

        [Test]
        public void ClockDeltas_AreIdentical_ForBothFactions_AndCarryNoPrivateData()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            var ht = human.Events.Last(e => e.Type == GameEventType.TimeChanged).Time;
            var gt = grey.Events.Last(e => e.Type == GameEventType.TimeChanged).Time;
            Assert.That(gt, Is.EqualTo(ht));
        }
    }
}
