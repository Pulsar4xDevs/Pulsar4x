using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Events;
using Pulsar4X.Factions;

namespace Pulsar4X.Tests
{
    /// <summary>A clock tests move by hand: its timers fire when <see cref="Advance"/> passes them.</summary>
    internal sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2050, 6, 1, 12, 0, 0, TimeSpan.Zero);
        private readonly List<ManualTimer> _timers = new();
        public override DateTimeOffset GetUtcNow() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now.Ticks;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new ManualTimer(callback, state, _now + dueTime);
            lock (_timers) _timers.Add(t);
            return t;
        }
        public void Advance(TimeSpan by)
        {
            _now += by;
            ManualTimer[] due;
            lock (_timers) due = _timers.Where(t => !t.Disposed && !t.Fired && t.At <= _now).ToArray();
            foreach (var t in due) t.Fire();
        }
        public int ActiveTimers { get { lock (_timers) return _timers.Count(t => !t.Disposed && !t.Fired); } }

        private sealed class ManualTimer : ITimer
        {
            private readonly TimerCallback _cb; private readonly object? _state;
            public DateTimeOffset At { get; }
            public bool Disposed { get; private set; }
            public bool Fired { get; private set; }
            public ManualTimer(TimerCallback cb, object? state, DateTimeOffset at) { _cb = cb; _state = state; At = at; }
            public void Fire() { Fired = true; _cb(_state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
        }
    }

    [TestFixture]
    public class MaxPauseTests : MultiplayerTestBase
    {
        private const string Secret = "Secret detail Q7";
        private ManualTime _time = null!;
        private EngineGameServer Server => (EngineGameServer)_server;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            ((FactionEventLog)(_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb27) ? gdb27 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, true);
            _time = new ManualTime();
            Server.Clock = _time;
            _game.TimePolicy = new TimePolicy { MaxPauseRealMinutes = 10 };
        }

        [TearDown]
        public void StopClock()
        {
            _game.TimePulse.PauseTime();
            SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 3000);
        }

        private static PauseStatus? Last(List<GameEventEnvelope> events)
        {
            lock (events) return events.LastOrDefault(e => e.Type == GameEventType.PauseStatusChanged)?.PauseStatus;
        }

        private static void Until(Func<bool> c, string what)
            => Assert.That(SpinWait.SpinUntil(c, 5000), Is.True, "timed out: " + what);

        private void RunThen(PlayerSession host, Action stop)
        {
            _server.SetTimeControl(host, new TimeControlRequest(TimeControlAction.Start));
            Until(() => _game.TimePulse.IsRunning, "clock running");
            stop();
        }

        private void GreyEventHalt()
            => _game.Events.Publish(Event.Create(EventType.WarpExited, _game.TimePulse.GameGlobalDateTime, Secret, _grey));

        private void StoppedByGreyEvent(PlayerSession host, List<GameEventEnvelope> hostEvents)
        {
            RunThen(host, GreyEventHalt);
            Until(() => !_game.TimePulse.IsRunning && Last(hostEvents)?.IsPaused == true, "stopped and reported");
        }

        [Test]
        public void EventHalt_AutoResumes_AfterTheLimit_AndClientsGetTheTimestamps()
        {
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);

            var st = Last(host.Events)!;
            Assert.That(st.AutoResumeAtUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddMinutes(10)));
            Assert.That(st.ServerNowUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime));
            Assert.That(Last(guest.Events)!.AutoResumeAtUtc, Is.EqualTo(st.AutoResumeAtUtc), "everyone gets the same deadline");

            _time.Advance(TimeSpan.FromMinutes(9.9));
            Assert.That(_game.TimePulse.IsRunning, Is.False, "not yet");
            _time.Advance(TimeSpan.FromMinutes(0.2));
            Assert.That(_game.TimePulse.IsRunning, Is.True, "limit reached: resumed without anyone being ready");
            Assert.That(_game.TimePulse.GetPauseReason(_grey), Is.Null);
            Assert.That(_time.ActiveTimers, Is.Zero);
        }

        [Test]
        public void HostManualPause_IsExempt()
        {
            var host = Join(_human); var guest = Join(_grey);
            RunThen(host.Session, () => _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Pause)));
            Until(() => !_game.TimePulse.IsRunning && Last(guest.Events)?.IsPaused == true, "paused");
            Assert.That(Last(guest.Events)!.AutoResumeAtUtc, Is.Null);
            _time.Advance(TimeSpan.FromHours(5));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
        }

        [Test]
        public void GuestManualPause_Counts()
        {
            var host = Join(_human); var guest = Join(_grey);
            RunThen(host.Session, () => _server.SetTimeControl(guest.Session, new TimeControlRequest(TimeControlAction.Pause)));
            Until(() => !_game.TimePulse.IsRunning && Last(host.Events)?.IsPaused == true, "paused");
            Assert.That(Last(host.Events)!.AutoResumeAtUtc, Is.Not.Null);
            _time.Advance(TimeSpan.FromMinutes(11));
            Assert.That(_game.TimePulse.IsRunning, Is.True);
        }

        [Test]
        public void ReadyCanResumeSooner_AndTheTimerIsGone()
        {
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);
            _time.Advance(TimeSpan.FromMinutes(3));
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            _server.SetTimeControl(guest.Session, new TimeControlRequest(TimeControlAction.ReadyToResume));
            Assert.That(_game.TimePulse.IsRunning, Is.True);
            Assert.That(_time.ActiveTimers, Is.Zero, "no stale countdown left to fire into a later pause");

            // A later host pause must not be resumed by the old countdown.
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Pause));
            Until(() => !_game.TimePulse.IsRunning, "host pause");
            _time.Advance(TimeSpan.FromMinutes(30));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
        }

        [Test]
        public void EachNewStop_StartsTheCountdownAgain()
        {
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);
            _time.Advance(TimeSpan.FromMinutes(6));
            _server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Start));   // host override
            Until(() => _game.TimePulse.IsRunning, "running");
            var firstDeadline = Last(host.Events)!.AutoResumeAtUtc;

            _time.Advance(TimeSpan.FromMinutes(1));
            GreyEventHalt();
            Until(() => !_game.TimePulse.IsRunning && Last(host.Events)?.AutoResumeAtUtc != firstDeadline && Last(host.Events)?.IsPaused == true, "second stop");
            Assert.That(Last(host.Events)!.AutoResumeAtUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddMinutes(10)));
            _time.Advance(TimeSpan.FromMinutes(9));
            Assert.That(_game.TimePulse.IsRunning, Is.False, "the first stop's deadline must not apply");
            _time.Advance(TimeSpan.FromMinutes(2));
            Assert.That(_game.TimePulse.IsRunning, Is.True);
        }

        [Test]
        public void NoLimit_MeansNoCountdown()
        {
            _game.TimePolicy = new TimePolicy();
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);
            Assert.That(Last(host.Events)!.AutoResumeAtUtc, Is.Null);
            _time.Advance(TimeSpan.FromDays(2));
            Assert.That(_game.TimePulse.IsRunning, Is.False);
        }

        [Test]
        public void ChangingTheLimit_WhilePaused_AppliesAtOnce()
        {
            _game.TimePolicy = new TimePolicy();
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);

            var set = _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, new TimePolicy { MaxPauseRealMinutes = 5 }));
            Assert.That(set.Accepted, Is.True, set.RejectionReason);
            Assert.That(Last(guest.Events)!.AutoResumeAtUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddMinutes(5)), "countdown starts from the change");

            _server.SubmitCommand(host.Session, new SetTimePolicyCommand(_human, new TimePolicy()));
            Assert.That(Last(guest.Events)!.AutoResumeAtUtc, Is.Null);
            _time.Advance(TimeSpan.FromMinutes(30));
            Assert.That(_game.TimePulse.IsRunning, Is.False, "limit removed, no auto-resume");
        }

        [Test]
        public void TheStatus_NeverSaysWhatTheEventWas()
        {
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);
            string wire = Pulsar4X.Api.Net.WireJson.Serialize(Last(host.Events)!);
            Assert.That(wire, Does.Not.Contain(Secret));
            Assert.That(wire, Does.Not.Contain("WarpExited"));
        }

        [Test]
        public void AFurtherEventHaltWhileAlreadyStopped_RestartsTheCountdown()
        {
            var host = Join(_human); var guest = Join(_grey);
            StoppedByGreyEvent(host.Session, host.Events);
            var first = Last(host.Events)!.AutoResumeAtUtc;

            _time.Advance(TimeSpan.FromMinutes(6));
            GreyEventHalt();   // another event while still stopped
            var second = Last(host.Events)!.AutoResumeAtUtc;
            Assert.That(second, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddMinutes(10)));
            Assert.That(second, Is.GreaterThan(first));

            _time.Advance(TimeSpan.FromMinutes(5));   // 11 minutes after the first stop: it would have resumed
            Assert.That(_game.TimePulse.IsRunning, Is.False, "the new stop restarted the limit");
            _time.Advance(TimeSpan.FromMinutes(6));
            Until(() => _game.TimePulse.IsRunning, "resumed 10 minutes after the second halt");
        }
    }
}
