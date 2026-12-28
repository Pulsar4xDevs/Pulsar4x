using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    /// <summary>The persistent clock: game time follows real time, no player stops it, and a returning player is told what they missed.</summary>
    [TestFixture]
    public class PersistentClockTests : MultiplayerTestBase
    {
        private const double Rate = 60;
        private ManualTime _time = null!;
        private DateTime _start;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _game.TimePulse.TickFrequency = TimeSpan.FromMilliseconds(5);
            _server.Clock = _time = new ManualTime();
            _start = _game.TimePulse.GameGlobalDateTime;
        }

        [TearDown]
        public void StopClock()
        {
            _game.TimePulse.PauseTime();
            Assert.That(_game.TimePulse.WaitUntilStopped(TimeSpan.FromSeconds(5)), Is.True);
        }

        private DateTime Now => _game.TimePulse.GameGlobalDateTime;

        private void Persist(double? rate = Rate)
            => Assert.That(_server.AdminSetTimePolicy(_game.TimePolicy with { RealtimeRate = rate }).Accepted, Is.True);

        private void Reaches(DateTime date) => Assert.That(() => Now, Is.EqualTo(date).After(5000, 5));

        /// <summary>Lets real time pass in steps the clock does not have to cut short.</summary>
        private void Pass(int realSeconds)
        {
            for (int s = 0; s < realSeconds; s += 5)
            {
                var due = Now.AddSeconds(5 * Rate);
                _time.Advance(TimeSpan.FromSeconds(5));
                Reaches(due);
            }
        }

        private void Log(int faction, EventType type, string message) => _game.Events.Publish(Event.Create(type, Now, message, faction));

        private FactionInfoDB Info(int faction)
            => _game.Factions[faction].TryGetDataBlob<FactionInfoDB>(out var info) ? info : throw new KeyNotFoundException();

        [Test]
        public void Game_time_follows_real_time_at_the_rate_and_nobody_need_be_connected()
        {
            Persist();
            Assert.That(_game.TimePulse.IsRunning, Is.True);
            _time.Advance(TimeSpan.FromSeconds(4));
            Reaches(_start.AddSeconds(240));
            Thread.Sleep(50);
            Assert.That(Now, Is.EqualTo(_start.AddSeconds(240)), "many ticks, and no real time: no game time");
        }

        [Test]
        public void Fractions_of_a_game_second_are_not_lost()
        {
            Persist(1.5);
            for (int s = 1; s <= 7; s++)
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                Thread.Sleep(30);
            }
            Assert.That(Now, Is.InRange(_start.AddSeconds(9), _start.AddSeconds(10)), "7 real seconds are 10.5 game seconds; up to 1 real second may still be owed");
        }

        [Test]
        public void A_long_hold_up_is_not_made_up_all_at_once()
        {
            Persist();
            _time.Advance(TimeSpan.FromHours(3));
            Reaches(_start.AddSeconds(MasterTimePulse.MaxRealtimeStep.TotalSeconds * Rate));
        }

        [Test]
        public void No_player_can_stop_or_change_it_not_even_the_hosts_faction()
        {
            Persist();
            var (host, _, hostSub) = Join(_human);
            var (guest, _, guestSub) = Join(_grey);
            using var a = hostSub;
            using var b = guestSub;
            var length = _game.TimePulse.Ticklength;
            foreach (var session in new[] { host, guest })
            {
                foreach (var action in Enum.GetValues<TimeControlAction>())
                    _server.SetTimeControl(session, new TimeControlRequest(action, TickLength: TimeSpan.FromDays(9), TickFrequency: TimeSpan.FromDays(9), StepLength: TimeSpan.FromDays(9)));
                Assert.That(_server.SubmitCommand(session, new SetTimePolicyCommand(0, new TimePolicy())).Accepted, Is.False);
            }
            Assert.That(_game.TimePulse.IsRunning && !_game.TimePulse.IsStopping, Is.True);
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(length));
            _time.Advance(TimeSpan.FromSeconds(2));
            Reaches(_start.AddSeconds(120));

            Assert.That(_server.Connect(new ConnectRequest { PlayerName = "t", FactionId = _human }).ControlsClock, Is.False);
            Assert.That(_server.SubmitCommand(host, new SetTimePolicyCommand(0, _game.TimePolicy with { MaxPauseRealMinutes = 5 })).Accepted, Is.True,
                "the rest of the policy is still the host's");
        }

        [Test]
        public void A_players_event_does_not_stop_it()
        {
            foreach (int id in new[] { _human, _grey })
                ((FactionEventLog)Info(id).EventLog).SetHaltsOn(EventType.WarpExited, true);
            Persist();
            Log(_human, EventType.WarpExited, "Arrived");
            Log(_grey, EventType.WarpExited, "Arrived");
            Assert.That(_game.TimePulse.IsStopping, Is.False);
            _time.Advance(TimeSpan.FromSeconds(2));
            Reaches(_start.AddSeconds(120));
            Assert.That(_game.TimePulse.PausedFactionIds(), Is.Empty);
        }

        [Test]
        public void The_operator_can_stop_it_and_the_stop_is_not_made_up()
        {
            Persist();
            _server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Pause));
            Assert.That(_game.TimePulse.WaitUntilStopped(TimeSpan.FromSeconds(5)), Is.True);
            _time.Advance(TimeSpan.FromSeconds(8));
            _server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Start));
            _time.Advance(TimeSpan.FromSeconds(1));
            Reaches(_start.AddSeconds(60));

            Persist(null);
            Assert.That(_game.TimePulse.WaitUntilStopped(TimeSpan.FromSeconds(5)), Is.True, "switched off, the ordinary clock waits for the host");
            var at = Now;
            _server.SetTimeControl(Join(_human).Session, new TimeControlRequest(TimeControlAction.StepOnce));
            Assert.That(Now, Is.GreaterThan(at));
        }

        [TestCase(0.5)]
        [TestCase(0)]
        [TestCase(-60)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(1e9)]
        public void A_senseless_rate_is_refused(double rate)
            => Assert.That(_server.AdminSetTimePolicy(new TimePolicy { RealtimeRate = rate }).Accepted, Is.False);

        [Test]
        public void It_does_not_go_with_chunks()
            => Assert.That(new TimePolicy { RealtimeRate = Rate, Chunks = new ChunkSchedule() }.Validate(), Is.Not.Null);

        // ---- What a returning player missed ----

        private CatchUpSummary? JoinAndCatchUp(int faction, out List<GameEventEnvelope> events)
        {
            var joined = Join(faction);
            joined.Sub.Dispose();
            _server.Disconnect(joined.Session);
            events = joined.Events;
            return joined.Events.SingleOrDefault(e => e.Type == GameEventType.CaughtUp)?.CatchUp;
        }

        [Test]
        public void A_returning_player_is_told_what_happened_to_them_and_only_to_them()
        {
            Persist();
            var (session, events, sub) = Join(_grey);
            Assert.That(events.Any(e => e.Type == GameEventType.CaughtUp), Is.False, "never played before: nothing to catch up on");
            Log(_grey, EventType.WarpExited, "Seen while playing");
            Pass(120);   // so that event is past the margin
            var left = Now;
            sub.Dispose();
            _server.Disconnect(session);

            Pass(100);
            Log(_grey, EventType.ResearchCompleted, "Ours");
            Log(_grey, EventType.ResearchCompleted, "Ours too");
            Log(_human, EventType.ContactGained, "Serial secret");
            Pass(20);

            var missed = JoinAndCatchUp(_grey, out var seen)!;
            Assert.That(missed.To, Is.EqualTo(Now));
            Assert.That(missed.From, Is.EqualTo(left - EngineGameServer.CatchUpMargin * Rate));
            Assert.That(missed.EventCounts, Is.EquivalentTo(new Dictionary<string, int> { [nameof(EventType.ResearchCompleted)] = 2 }));
            Assert.That(Wire(seen), Does.Not.Contain("Serial secret"));
        }

        [Test]
        public void A_reload_is_not_an_absence()
        {
            Persist();
            var (session, _, sub) = Join(_grey);
            Pass(20);
            sub.Dispose();
            _server.Disconnect(session);
            Pass(20);
            Assert.That(JoinAndCatchUp(_grey, out _), Is.Null);
        }

        [Test]
        public void When_a_player_was_last_seen_survives_a_save_and_the_clock_goes_on_from_there()
        {
            Persist();
            var (session, _, sub) = Join(_grey);
            Pass(20);
            var left = Now;
            sub.Dispose();
            _server.Disconnect(session);
            StopClock();

            var loaded = Game.Load(Game.Save(_game));
            Assert.That(loaded.LastPlayed[_grey], Is.EqualTo(left));
            Assert.That(loaded.TimePolicy.RealtimeRate, Is.EqualTo(Rate));
            Assert.That(loaded.TimePulse.IsRunning, Is.False, "until its server says so");

            using var server = new EngineGameServer(loaded) { Clock = _time };
            server.StartScheduler();
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(() => loaded.TimePulse.GameGlobalDateTime, Is.EqualTo(left.AddSeconds(Rate)).After(5000, 5));
            loaded.TimePulse.PauseTime();
            loaded.TimePulse.WaitUntilStopped();
        }

        [Test]
        public void An_ordinary_game_has_no_catch_up_and_keeps_its_controls()
        {
            _server.SetTimeControl(Join(_human).Session, new TimeControlRequest(TimeControlAction.StepOnce, StepLength: TimeSpan.FromDays(2)));
            Assert.That(Now, Is.EqualTo(_start.AddDays(2)));
            Assert.That(JoinAndCatchUp(_human, out _), Is.Null);
        }
    }
}
