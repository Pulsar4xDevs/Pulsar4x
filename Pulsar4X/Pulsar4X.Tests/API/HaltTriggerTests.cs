using System.Linq;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using Pulsar4X.Client;

namespace Pulsar4X.Tests
{
    /// <summary>Time policy step 3: whose halt settings can stop the shared clock. Each faction's own halt setting is its vote.</summary>
    [TestFixture]
    public class HaltTriggerTests : MultiplayerTestBase
    {
        private const string Secret = "Secret detail K3";
        private int _third;

        [SetUp]
        public void ThreeHumans()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _third = FactionFactory.CreateBasicFaction(_game, "Third Party", "TP", 100).Id;
            _game.AdditionalHumanFactionIds.Add(_third);
            Votes(human: false, grey: false, third: false);
        }

        private void Votes(bool human, bool grey, bool third)
        {
            Set(_human, human); Set(_grey, grey); Set(_third, third);
        }

        private void Set(int faction, bool halt)
            => ((FactionEventLog)(_game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var gdb40) ? gdb40 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, halt);

        private void Trigger(HaltTrigger t) => _game.TimePolicy = _game.TimePolicy with { Trigger = t };

        private void Halt(int faction)
            => _game.Events.Publish(Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, Secret, faction));

        private bool Stopped(int faction) => _game.TimePulse.GetPauseReason(faction) != null;

        [Test]
        public void Any_IsTodaysBehaviour_AFactionsOwnHaltStopsTheClock()
        {
            Votes(false, true, false);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.True);
        }

        [Test]
        public void Host_OnlyTheHostsHaltStops_OthersAreOnlyLogged()
        {
            Trigger(HaltTrigger.Host);
            Votes(true, true, true);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.False);
            Assert.That((_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb41) ? gdb41 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog.GetEvents().Any(e => e.EventType == EventType.WarpExited), Is.True, "still in Grey's own log");
            Halt(_human);
            Assert.That(Stopped(_human), Is.True);
        }

        [Test]
        public void Host_IsTheServersHostFaction_NotJustTheFirstHuman()
        {
            Trigger(HaltTrigger.Host);
            Votes(true, true, true);
            ((Pulsar4X.Engine.Api.EngineGameServer)_server).HostFactionId = _grey;
            Halt(_human);
            Assert.That(Stopped(_human), Is.False);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.True);
        }

        [Test]
        public void Majority_NeedsMoreThanHalfOfAllHumans_ConnectedOrNot()
        {
            Trigger(HaltTrigger.Majority);
            // Nobody is connected at all: the votes still count.
            Votes(false, true, false);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.False, "1 of 3");

            Votes(true, true, false);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.True, "2 of 3");
        }

        [Test]
        public void Majority_HasNoOwnerOverride_AndAnEvenSplitIsNotAMajority()
        {
            Trigger(HaltTrigger.Majority);
            Votes(false, true, false);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.False, "the affected faction cannot force it");

            _game.AdditionalHumanFactionIds.Remove(_third);   // two humans: 1 of 2 is not more than half
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.False);
            Votes(true, true, false);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.True);
        }

        [Test]
        public void Majority_WithOneHuman_BehavesAsBefore()
        {
            _game.AdditionalHumanFactionIds.Clear();
            Trigger(HaltTrigger.Majority);
            Set(_human, true);
            Halt(_human);
            Assert.That(Stopped(_human), Is.True);
        }

        [Test]
        public void Majority_CountsPerEventType()
        {
            Trigger(HaltTrigger.Majority);
            Votes(true, true, false);
            ((FactionEventLog)(_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb42) ? gdb42 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.OrdersHalt, true);
            var other = Event.Create(EventType.OrdersHalt, _game.TimePulse.GameGlobalDateTime, Secret, _grey);
            Assert.That(_game.TimePulse.PauseTime(_grey, other), Is.False, "only 1 of 3 halts on OrdersHalt");
        }

        [Test]
        public void ChangingTheTrigger_AppliesToTheNextHalt_AtOnce()
        {
            var host = Join(_human);
            Votes(false, true, false);
            Trigger(HaltTrigger.Majority);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.False);

            var r = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, new TimePolicy { Trigger = HaltTrigger.Any }));
            Assert.That(r.Accepted, Is.True, r.RejectionReason);
            Halt(_grey);
            Assert.That(Stopped(_grey), Is.True);
        }

        [Test]
        public void ThePauseStatus_UnderMajority_GivesOnlyACount_NeverTheEvent()
        {
            Trigger(HaltTrigger.Majority);
            Votes(true, true, false);
            var human = Join(_human);
            var third = Join(_third);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(System.Threading.SpinWait.SpinUntil(() => _game.TimePulse.IsRunning, 5000), Is.True);
            Halt(_grey);
            Assert.That(System.Threading.SpinWait.SpinUntil(() =>
            {
                lock (third.Events) return third.Events.Any(e => e.PauseStatus is { IsPaused: true, VotesFor: not null });
            }, 5000), Is.True);

            PauseStatus st;
            lock (third.Events) st = third.Events.Last(e => e.PauseStatus is { IsPaused: true }).PauseStatus!;
            Assert.That((st.VotesFor, st.VotesOf), Is.EqualTo((2, 3)));
            string wire = WireJson.Serialize(st);
            Assert.That(wire, Does.Not.Contain(Secret));
            Assert.That(wire, Does.Not.Contain("WarpExited"));
            lock (third.Events)
                Assert.That(WireJson.Serialize(third.Events), Does.Not.Contain(Secret), "Third never sees what Grey's event was");

            _game.TimePulse.PauseTime();
            System.Threading.SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 3000);
        }

        [Test]
        public void Anyone_UnderAny_HasNoVoteCount()
        {
            Votes(true, true, true);
            Assert.That(_game.HaltVotes(EventType.WarpExited), Is.EqualTo((3, 3)));
            Assert.That(new PauseStatus(true, new PauseParticipant[0], true, new PauseParticipant[0], new PauseParticipant[0]).VotesFor, Is.Null);
        }

        [Test]
        public void Policy_ValidatesTheTrigger_SurvivesTheWire()
        {
            Assert.That(new TimePolicy { Trigger = (HaltTrigger)9 }.Validate(), Is.Not.Null);
            var cmd = new SetTimePolicyCommand(1, new TimePolicy { Trigger = HaltTrigger.Majority });
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(cmd)), Is.EqualTo(cmd));
        }

        [Test]
        public void Hud_ShowsTheCount_NotTheEvent()
        {
            var st = new PauseStatus(true, new[] { new PauseParticipant(2, "Them") }, true, new PauseParticipant[0],
                new[] { new PauseParticipant(2, "Them") }, null, null, 2, 3);
            Assert.That(TimeControl.MultiplayerPauseText(st, 1), Does.Contain("2 of 3 voted"));
        }

        [Test]
        public void Majority_WithNoHumanFactions_IsTreatedAsAny()
        {
            _game.AdditionalHumanFactionIds.Clear();
            _game.LocalHumanFactionId = -1;
            Trigger(HaltTrigger.Majority);
            Assert.That(_game.HaltVotes(EventType.WarpExited).Of, Is.Zero);
            var e = Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, Secret, _grey);
            Assert.That(_game.PolicyAllowsHalt(_grey, EventType.WarpExited), Is.True, "nobody to vote: it acts as Any");
        }
    }
}
