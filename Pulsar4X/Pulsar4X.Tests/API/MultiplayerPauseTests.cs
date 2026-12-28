using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;
using GameEngine.People;
using Pulsar4X.Logistics;

namespace Pulsar4X.Tests
{
    /// <summary>Multiplayer phase 3: several human factions, halt-on-event for each, shared pause status, ready-to-resume.</summary>
    [TestFixture]
    public class MultiplayerPauseTests : MultiplayerTestBase
    {
        private const string Secret = "Secret detail Z9";

        [SetUp]
        public void MakeBothHuman()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            // Both factions halt on WarpExited by default; make it explicit.
            ((FactionEventLog)(_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb34) ? gdb34 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, true);
        }

        [TearDown]
        public void StopClock()
        {
            _game.TimePulse.PauseTime();
            SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 3000);
        }

        private void GreyEventHalt()
            => _game.Events.Publish(Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, Secret, _grey));

        private static PauseStatus? LastStatus(List<GameEventEnvelope> events)
        {
            lock (events) return events.LastOrDefault(e => e.Type == GameEventType.PauseStatusChanged)?.PauseStatus;
        }

        // ---- the human-faction notion ----

        [Test]
        public void EveryHumanFaction_CanHaltTheClock_NpcsStillCannot()
        {
            var npc = FactionFactory.CreateBasicFaction(_game, "Strata Survey", "SS", 100);
            var ev = Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, "x", _grey);
            Assert.That(_game.TimePulse.PauseTime(_human, ev), Is.True);
            Assert.That(_game.TimePulse.PauseTime(_grey, ev), Is.True);
            Assert.That(_game.TimePulse.PauseTime(npc.Id, ev), Is.False);
            Assert.That(_game.IsHumanFaction(_grey) && _game.IsHumanFaction(_human) && !_game.IsHumanFaction(npc.Id), Is.True);
        }

        [Test]
        public void SingleHumanGame_BehavesAsBefore()
        {
            _game.AdditionalHumanFactionIds.Clear();
            Assert.That(_game.IsHumanFaction(_human), Is.True);
            Assert.That(_game.IsHumanFaction(_grey), Is.False);
            Assert.That(FactionSpending.PaysWages(_game, _grey), Is.False);
            Assert.That(FactionSpending.PaysWages(_game, _human), Is.True);

            _game.LocalHumanFactionId = -1;
            Assert.That(_game.HasHumanFaction, Is.False);
            Assert.That(_game.IsHumanFaction(_human), Is.False);
            Assert.That(FactionSpending.PaysWages(_game, _human), Is.False);
            var ev = Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, "x", _human);
            Assert.That(_game.TimePulse.PauseTime(_grey, ev), Is.True, "no human recorded: anyone may halt, as before");
        }

        [Test]
        public void PlayerRules_ApplyToEveryHumanFaction()
        {
            // A colony owned by Grey: an NPC-run colony while Grey is an NPC, a player colony once Grey is human.
            _game.AdditionalHumanFactionIds.Clear();
            _colony.FactionOwnerID = _grey;
            Assert.That(MarketSeat.ManagesMarket(_colony), Is.True);
            Assert.That(StockRules.IsPlayerColony(_colony), Is.False);
            _game.AdditionalHumanFactionIds.Add(_grey);
            Assert.That(MarketSeat.ManagesMarket(_colony), Is.False);
            Assert.That(StockRules.IsPlayerColony(_colony), Is.True);
            Assert.That(FactionSpending.PaysWages(_game, _grey), Is.True);
        }

        // ---- halt, status, ready ----

        [Test]
        public void EventHalt_ForGrey_StopsClock_AndStatusNamesWhoButNotWhy()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            GreyEventHalt();
            Assert.That(_game.TimePulse.GetPauseReason(_grey), Is.Not.Null, "Grey's event halted the shared clock");

            // Anything that publishes status; Ready from Human while Grey still has an event halt on the clock.
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            var forHuman = LastStatus(human.Events)!;
            Assert.That(forHuman.IsPaused && forHuman.ByEvent, Is.True);
            Assert.That(forHuman.PausedBy.Select(p => p.FactionId), Is.EquivalentTo(new[] { _grey }));
            Assert.That(forHuman.Ready.Select(p => p.FactionId), Is.EquivalentTo(new[] { _human }));
            Assert.That(forHuman.WaitingOn.Select(p => p.FactionId), Is.EquivalentTo(new[] { _grey }));

            Assert.That(Wire(human.Events), Does.Not.Contain(Secret), "what Grey's event was never reaches Human");
            Assert.That(Pulsar4X.Api.Net.WireJson.Serialize(forHuman), Does.Not.Contain("WarpExited"), "not even the kind of event");
        }

        [Test]
        public void EventHalt_OwnersFactionSnapshot_StillCarriesItsOwnReason()
        {
            var grey = Join(_grey);
            GreyEventHalt();
            Assert.That(_projector().ProjectFaction(_grey)!.PauseReason!.Message, Is.EqualTo(Secret));
            Assert.That(_projector().ProjectFaction(_human)!.PauseReason, Is.Null);
        }

        private Pulsar4X.Engine.Api.GameProjector _projector() => new(_game);

        [Test]
        public void AllConnectedHumansReady_ResumesTheClock()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            GreyEventHalt();

            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(_game.TimePulse.IsRunning, Is.False, "one of two ready is not enough");
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(_game.TimePulse.IsRunning, Is.True, "everyone connected is ready");
            Assert.That(_game.TimePulse.GetPauseReason(_grey), Is.Null, "resuming clears the reason");
        }

        [Test]
        public void ReadyIsIgnored_WhenThereIsNoEventHalt_SoGuestsCannotStartTheClock()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
        }

        [Test]
        public void HostStart_NeedsNoReadyFromAnyone_GuestStartDoesNothing()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            GreyEventHalt();
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(_game.TimePulse.IsRunning, Is.True);
        }

        [Test]
        public void ThePlayerWhoWasLastWaitedOn_Leaving_ResumesTheClock()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            GreyEventHalt();
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
            _server.Disconnect(grey.Session);
            Assert.That(_game.TimePulse.IsRunning, Is.True);
        }

        [Test]
        public void GuestPause_ShowsAsAManualPause_NamingTheGuest()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(_game.TimePulse.IsRunning, Is.True);
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.Pause));
            Assert.That(SpinWait.SpinUntil(() => LastStatus(human.Events)?.IsPaused == true, 5000), Is.True);
            var st = LastStatus(human.Events)!;
            Assert.That(st.PausedBy.Select(p => p.FactionId), Is.EquivalentTo(new[] { _grey }));
            Assert.That(st.ByEvent, Is.False, "a manual pause does not wait for anyone");
            Assert.That(st.WaitingOn, Is.Empty);
        }

        [Test]
        public void GuestsMayPause_CanBeSwitchedOff_ByTheHost()
        {
            ((Pulsar4X.Engine.Api.EngineGameServer)_server).GuestsMayPause = false;
            var human = Join(_human);
            var grey = Join(_grey);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.Pause));
            Thread.Sleep(300);
            Assert.That(_game.TimePulse.IsRunning, Is.True);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Pause));
            Assert.That(SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 5000), Is.True);
        }

        [Test]
        public void HostFaction_IsSeparateFromHumanFactions()
        {
            var server = (Pulsar4X.Engine.Api.EngineGameServer)_server;
            server.HostFactionId = _grey;   // Grey hosts; Human is still a human faction but a guest on the clock
            var human = Join(_human);
            var grey = Join(_grey);
            var before = _game.TimePulse.Ticklength;
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(13)));
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(before));
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: TimeSpan.FromMinutes(13)));
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(13)));
            Assert.That(_game.IsHumanFaction(_human), Is.True);
        }

        [Test]
        public void PauseStatus_RoundTripsOnTheWire()
        {
            var st = new PauseStatus(true, new[] { new PauseParticipant(1, "A") }, true, Array.Empty<PauseParticipant>(), new[] { new PauseParticipant(2, "B") });
            var env = new GameEventEnvelope(GameEventType.PauseStatusChanged, PauseStatus: st);
            var back = Pulsar4X.Api.Net.WireJson.Deserialize<GameEventEnvelope>(Pulsar4X.Api.Net.WireJson.Serialize(env))!;
            Assert.That(Pulsar4X.Api.Net.WireJson.Serialize(back), Is.EqualTo(Pulsar4X.Api.Net.WireJson.Serialize(env)));
            Assert.That(back.PauseStatus!.WaitingOn.Single().Name, Is.EqualTo("B"));
        }
    }
}
