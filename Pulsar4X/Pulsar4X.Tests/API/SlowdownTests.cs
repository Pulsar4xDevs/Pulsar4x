using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    /// <summary>Time policy step 4: an allowed halt slows the clock instead of stopping it.</summary>
    [TestFixture]
    public class SlowdownTests : MultiplayerTestBase
    {
        private const string Secret = "Secret detail S5";
        private ManualTime _time = null!;
        private int _third;
        private Pulsar4X.Engine.Api.EngineGameServer Server => (Pulsar4X.Engine.Api.EngineGameServer)_server;
        private MasterTimePulse Clock => _game.TimePulse;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            ((FactionEventLog)(_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb29) ? gdb29 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, true);
            _time = new ManualTime();
            Server.Clock = _time;
            Policy(new TimePolicy { Response = HaltResponse.Slowdown, SlowdownFactor = 0.1, SlowdownRealSeconds = 60 });
        }

        [TearDown]
        public void Stop()
        {
            Clock.PauseTime();
            SpinWait.SpinUntil(() => !Clock.IsRunning, 3000);
        }

        private void Policy(TimePolicy p) => _game.TimePolicy = p;

        private static PauseStatus? Last(List<GameEventEnvelope> events)
        {
            lock (events) return events.LastOrDefault(e => e.Type == GameEventType.PauseStatusChanged)?.PauseStatus;
        }

        private static void Until(Func<bool> c, string what)
            => Assert.That(SpinWait.SpinUntil(c, 5000), Is.True, "timed out: " + what);

        private void Run(PlayerSession host)
        {
            _server.SetTimeControl(host, new TimeControlRequest(TimeControlAction.Start));
            Until(() => Clock.IsRunning, "running");
        }

        private void GreyHalt()
            => _game.Events.Publish(Event.Create(EventType.WarpExited, Clock.GameGlobalDateTime, Secret, _grey));

        [Test]
        public void AllowedHalt_SlowsTheClock_ItDoesNotStop_AndTheWindowRestoresSpeed()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();

            Assert.That(Clock.IsRunning, Is.True, "slowed, not stopped");
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            Assert.That(Clock.Ticklength, Is.EqualTo(TimeSpan.FromSeconds(3600)), "the player's tick length is untouched");
            var st = Last(host.Events)!;
            Assert.That(st.Slowed && !st.IsPaused, Is.True);
            Assert.That(st.PausedBy.Select(p => p.FactionId), Is.EquivalentTo(new[] { _grey }));
            Assert.That(st.SlowedUntilUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(60)));
            Assert.That(st.ServerNowUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime));

            _time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            _time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
            Assert.That(Clock.IsRunning, Is.True);
            Assert.That(Clock.GetPauseReason(_grey), Is.Null, "the halt is over");
            Assert.That(Last(host.Events)!.Slowed, Is.False);
            Assert.That(_time.ActiveTimers, Is.Zero);
        }

        [Test]
        public void EveryoneReady_EndsItEarly()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1), "one of two is not enough");
            Assert.That(Last(guest.Events)!.Ready.Select(p => p.FactionId), Is.EquivalentTo(new[] { _human }));
            _server.SetTimeControl(guest.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
            Assert.That(_time.ActiveTimers, Is.Zero);
        }

        [Test]
        public void HostStart_EndsIt_ButAGuestsStartDoesNot()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();
            _server.SetTimeControl(guest.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
        }

        [Test]
        public void HostManualPause_StillReallyPauses_AndRestoresSpeed()
        {
            Policy(_game.TimePolicy with { MaxPauseRealMinutes = 5 });
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Pause));
            Until(() => !Clock.IsRunning, "really paused");
            Until(() => Clock.SpeedScale == 1.0, "speed restored on the stop");
            _time.Advance(TimeSpan.FromMinutes(30));
            Assert.That(Clock.IsRunning, Is.False, "no auto-resume for a host pause");
        }

        [Test]
        public void GuestManualPause_IsAlsoARealPause()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            _server.SetTimeControl(guest.Session, new TimeControlRequest(TimeControlAction.Pause));
            Until(() => !Clock.IsRunning, "paused");
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
        }

        [Test]
        public void ADisallowedHalt_UnderTheTrigger_DoesNotSlow()
        {
            _third = FactionFactory.CreateBasicFaction(_game, "Third", "T3", 100).Id;
            _game.AdditionalHumanFactionIds.Add(_third);
            ((FactionEventLog)(_game.Factions[_third].TryGetDataBlob<FactionInfoDB>(out var gdb30) ? gdb30 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, false);
            ((FactionEventLog)(_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb31) ? gdb31 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, false);
            Policy(_game.TimePolicy with { Trigger = HaltTrigger.Majority });
            var host = Join(_human);
            Run(host.Session);
            GreyHalt();   // 1 of 3
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
            Assert.That(Last(host.Events)?.Slowed ?? false, Is.False);
        }

        [Test]
        public void AFurtherHalt_ExtendsOnlyWithinTheMaxPauseCap_AndResetsReady()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();
            var first = Last(host.Events)!.SlowedUntilUtc;

            // No max pause set: a second halt does not extend the window.
            _time.Advance(TimeSpan.FromSeconds(30));
            GreyHalt();
            Assert.That(Last(host.Events)!.SlowedUntilUtc, Is.EqualTo(first));

            // With a max pause of 2 minutes it extends (30+60=90s from now, inside the 120s cap), and Ready resets.
            Policy(_game.TimePolicy with { MaxPauseRealMinutes = 2 });
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(Last(host.Events)!.Ready, Is.Not.Empty);
            GreyHalt();
            Assert.That(Last(host.Events)!.SlowedUntilUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(60)));
            Assert.That(Last(host.Events)!.Ready, Is.Empty);

            // Later, the cap (120 s after the start) bounds it.
            _time.Advance(TimeSpan.FromSeconds(50));
            GreyHalt();
            Assert.That(Last(host.Events)!.SlowedUntilUtc, Is.EqualTo(_game.TimePolicy.MaxPauseRealMinutes!.Value == 2
                ? first!.Value.AddSeconds(-60).AddMinutes(2) : first));
        }

        [Test]
        public void SwitchingBackToPause_EndsASlowdownAtOnce()
        {
            var host = Join(_human);
            Run(host.Session);
            GreyHalt();
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            var r = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, new TimePolicy()));
            Assert.That(r.Accepted, Is.True, r.RejectionReason);
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
        }

        [Test]
        public void DefaultResponse_IsStillAPause()
        {
            Policy(new TimePolicy());
            var host = Join(_human);
            Run(host.Session);
            GreyHalt();
            Until(() => !Clock.IsRunning, "paused as before");
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
        }

        [Test]
        public void TheSlowedStatus_NeverSaysWhatTheEventWas()
        {
            var host = Join(_human); var third = Join(_grey);
            Run(host.Session);
            GreyHalt();
            string wire = WireJson.Serialize(Last(host.Events)!);
            Assert.That(wire, Does.Not.Contain(Secret));
            Assert.That(wire, Does.Not.Contain("WarpExited"));
            lock (host.Events) Assert.That(WireJson.Serialize(host.Events), Does.Not.Contain(Secret));
        }

        [Test]
        public void Policy_Validates_SurvivesTheWire()
        {
            Assert.That(new TimePolicy { SlowdownFactor = 0 }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { SlowdownFactor = 1 }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { SlowdownFactor = double.NaN }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { SlowdownRealSeconds = 1 }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { Response = (HaltResponse)7 }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { Response = HaltResponse.Slowdown }.Validate(), Is.Null);
            var cmd = new SetTimePolicyCommand(1, new TimePolicy { Response = HaltResponse.Slowdown, SlowdownFactor = 0.2, SlowdownRealSeconds = 90 });
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(cmd)), Is.EqualTo(cmd));
        }

        [Test]
        public void Hud_ShowsSlowed_WithACountdown_AndOffersReady()
        {
            var now = new DateTime(2050, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var st = new PauseStatus(false, new[] { new PauseParticipant(2, "Them") }, true, new PauseParticipant[0],
                new[] { new PauseParticipant(1, "Me"), new PauseParticipant(2, "Them") }, null, now, null, null, true, now.AddSeconds(90));
            var left = TimeControl.AutoResumeIn(st, now, now);
            Assert.That(left, Is.EqualTo(TimeSpan.FromSeconds(90)));
            Assert.That(TimeControl.MultiplayerPauseText(st, 1, left), Does.StartWith("slowed").And.Contain("back to full speed in 1:30"));
            Assert.That(TimeControl.CanMarkReady(st, 1), Is.True);
            Assert.That(TimeControl.MultiplayerPauseText(PauseStatus.Running, 1), Is.Null);
        }

        [Test]
        public void ChangingTheWindowMidSlowdown_RestartsItFromTheChange()
        {
            var host = Join(_human); var guest = Join(_grey);
            Run(host.Session);
            GreyHalt();
            _time.Advance(TimeSpan.FromSeconds(30));
            var change = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, _game.TimePolicy with { SlowdownRealSeconds = 120 }));
            Assert.That(change.Accepted, Is.True, change.RejectionReason);
            Assert.That(Last(host.Events)!.SlowedUntilUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(120)));

            _time.Advance(TimeSpan.FromSeconds(100));   // past the old end (60 s) and short of the new
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            _time.Advance(TimeSpan.FromSeconds(21));
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0));
            Assert.That(_time.ActiveTimers, Is.Zero);
        }
    }
}
