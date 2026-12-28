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
    [TestFixture]
    public class ChunkScheduleTests
    {
        private static DateTime Utc(int y, int mo, int d, int h = 0, int mi = 0) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

        [Test]
        public void NextAfter_IsTheNextDailyTime_InTheHostsZone()
        {
            var utc = new ChunkSchedule { DailyAt = "00:00", TimeZoneId = "UTC" };
            Assert.That(utc.NextAfter(Utc(2050, 3, 1, 12)), Is.EqualTo(Utc(2050, 3, 2)));
            Assert.That(utc.NextAfter(Utc(2050, 3, 1, 0)), Is.EqualTo(Utc(2050, 3, 2)), "strictly after");
            var nz = new ChunkSchedule { DailyAt = "00:00", TimeZoneId = "Pacific/Auckland" };
            // Auckland is UTC+13 in a southern summer: midnight there is 11:00 UTC the day before.
            Assert.That(nz.NextAfter(Utc(2050, 1, 10, 0)), Is.EqualTo(Utc(2050, 1, 10, 11)));
        }

        [Test]
        public void NextAfter_SurvivesASpringForwardGap()
        {
            // Auckland clocks go forward at 02:00 on the last Sunday of September: 02:30 does not exist that day.
            var s = new ChunkSchedule { DailyAt = "02:30", TimeZoneId = "Pacific/Auckland" };
            var t = Utc(2050, 1, 1);
            for (int i = 0; i < 400; i++)
            {
                var next = s.NextAfter(t);
                Assert.That(next, Is.GreaterThan(t));
                Assert.That(next - t, Is.LessThanOrEqualTo(TimeSpan.FromHours(25)));
                t = next;
            }
        }

        [Test]
        public void NextAfter_AnAmbiguousFallBackTime_UsesTheFirstOccurrence()
        {
            // 01:30 happens twice on 2026-11-01 in Los Angeles (PDT then PST): the first is 08:30Z.
            var s = new ChunkSchedule { DailyAt = "01:30", TimeZoneId = "America/Los_Angeles" };
            Assert.That(s.NextAfter(Utc(2026, 11, 1, 8)), Is.EqualTo(Utc(2026, 11, 1, 8, 30)));
            Assert.That(s.NextAfter(Utc(2026, 11, 1, 8, 30)), Is.EqualTo(Utc(2026, 11, 2, 9, 30)), "the second 01:30 is not a slot");
        }

        [Test]
        public void ASave_WithANullOrUnrunnablePolicy_LoadsWithTheDefaults()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 99).Game;
            foreach (var mutate in new Action<Newtonsoft.Json.Linq.JObject>[]
            {
                o => o["TimePolicy"] = Newtonsoft.Json.Linq.JValue.CreateNull(),
                o => o["TimePolicy"]!["Chunks"] = Newtonsoft.Json.Linq.JObject.FromObject(new { GameTime = "00:00:00", DailyAt = "x", TimeZoneId = "Nowhere" }),
            })
            {
                var o = Newtonsoft.Json.Linq.JObject.Parse(Game.Save(game));
                mutate(o);
                var loaded = Game.Load(o.ToString());
                Assert.That(loaded.TimePolicy, Is.EqualTo(new TimePolicy()));
            }
        }

        [Test]
        public void Validation()
        {
            Assert.That(new ChunkSchedule().Validate(), Is.Null);
            Assert.That(new ChunkSchedule { GameTime = TimeSpan.Zero }.Validate(), Is.Not.Null);
            Assert.That(new ChunkSchedule { DailyAt = "25:00" }.Validate(), Is.Not.Null);
            Assert.That(new ChunkSchedule { DailyAt = "midnight" }.Validate(), Is.Not.Null);
            Assert.That(new ChunkSchedule { TimeZoneId = "Mars/Olympus" }.Validate(), Is.Not.Null);
            Assert.That(new ChunkSchedule { MaxCatchUpChunks = 0 }.Validate(), Is.Not.Null);
            Assert.That(new ChunkSchedule { OnEvent = (ChunkEventBehaviour)9 }.Validate(), Is.Not.Null);
            Assert.That(new TimePolicy { Chunks = new ChunkSchedule { OnEvent = ChunkEventBehaviour.PauseUntilReadyOrTimeout } }.Validate(),
                Is.Not.Null, "pausing on events needs a max pause");
            Assert.That(new TimePolicy { MaxPauseRealMinutes = 5, Chunks = new ChunkSchedule { OnEvent = ChunkEventBehaviour.PauseUntilReadyOrTimeout } }.Validate(), Is.Null);
        }

        [Test]
        public void SurvivesTheWire_AndTheSave()
        {
            var policy = new TimePolicy { Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(10), DailyAt = "06:30", TimeZoneId = "UTC", CatchUp = ChunkCatchUp.Skip, StartEarlyWhenAllLocked = true } };
            var cmd = new SetTimePolicyCommand(1, policy);
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(cmd)), Is.EqualTo(cmd));

            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 99).Game;
            game.TimePolicy = policy;
            game.NextChunkUtc = Utc(2050, 1, 2, 6, 30);
            using var ms = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(Game.Save(game)));
            var loaded = Game.Load(ms);
            Assert.That(loaded.TimePolicy, Is.EqualTo(policy));
            Assert.That(loaded.NextChunkUtc, Is.EqualTo(Utc(2050, 1, 2, 6, 30)));
        }

        [Test]
        public void Hud_Text_And_Countdown_NameWhoIsLocked_NotWhatTheyQueued()
        {
            var now = Utc(2050, 1, 1);
            var chunk = new ChunkStatus(false, now.AddHours(5).AddMinutes(12), TimeSpan.FromDays(30),
                new[] { new PauseParticipant(1, "Me") }, new[] { new PauseParticipant(2, "Them") }, false, 0);
            var st = new PauseStatus(true, new PauseParticipant[0], false, new PauseParticipant[0], new PauseParticipant[0], null, now, null, null, false, null, chunk);
            var left = TimeControl.NextChunkIn(st, now.AddHours(1), now.AddHours(1));   // our clock is an hour off: irrelevant
            Assert.That(left, Is.EqualTo(TimeSpan.FromHours(5) + TimeSpan.FromMinutes(12)));
            Assert.That(TimeControl.ChunkText(chunk, left), Is.EqualTo("next 30 d chunk in 5:12:00 — locked in: Me — not yet: Them"));
            Assert.That(TimeControl.ChunkText(chunk with { Running = true, CatchUpPending = 2 }, null), Does.Contain("running").And.Contain("2 more"));
        }
    }

    /// <summary>Time policy step 5: scheduled chunks as simultaneous turns, on a manual clock.</summary>
    [TestFixture]
    public class ChunkRunTests : MultiplayerTestBase
    {
        private const string Secret = "Secret detail C9";
        private ManualTime _time = null!;
        private Pulsar4X.Engine.Api.EngineGameServer Server => (Pulsar4X.Engine.Api.EngineGameServer)_server;
        private MasterTimePulse Clock => _game.TimePulse;
        private static readonly TimeSpan Chunk = TimeSpan.FromDays(1);

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            ((FactionEventLog)(_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb56) ? gdb56 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).EventLog).SetHaltsOn(EventType.WarpExited, true);
            _time = new ManualTime();   // 2050-06-01 12:00 UTC
            Server.Clock = _time;
            Clock.TickFrequency = TimeSpan.FromMilliseconds(1);
            Clock.Ticklength = TimeSpan.FromHours(2);
        }

        [TearDown]
        public void Stop()
        {
            Clock.RunUntil = null;
            Clock.PauseTime();
            SpinWait.SpinUntil(() => !Clock.IsRunning, 3000);
        }

        private ChunkSchedule Schedule(Func<ChunkSchedule, ChunkSchedule>? tweak = null)
        {
            var s = new ChunkSchedule { GameTime = Chunk, DailyAt = "00:00", TimeZoneId = "UTC" };
            return tweak == null ? s : tweak(s);
        }

        private void UsePolicy(ChunkSchedule? schedule, Func<TimePolicy, TimePolicy>? tweak = null)
        {
            var p = new TimePolicy { Chunks = schedule };
            _game.TimePolicy = tweak == null ? p : tweak(p);
            Server.StartScheduler();
        }

        private static PauseStatus? Last(List<GameEventEnvelope> events)
        {
            lock (events) return events.LastOrDefault(e => e.Type == GameEventType.PauseStatusChanged)?.PauseStatus;
        }

        private static void Until(Func<bool> c, string what)
            => Assert.That(SpinWait.SpinUntil(c, 8000), Is.True, "timed out: " + what);

        private void WaitChunkEnd(List<GameEventEnvelope> events)
            => Until(() => !Clock.IsRunning && Last(events)?.Chunk is { Running: false }, "chunk finished");

        [Test]
        public void ClockIsHeld_UntilTheScheduledTime_ThenRunsExactlyOneChunk_EvenWithNobodyOnline()
        {
            UsePolicy(Schedule());
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(Clock.IsRunning, Is.False);
            var start = Clock.GameGlobalDateTime;

            _time.Advance(TimeSpan.FromHours(11));   // 23:00, not yet
            Assert.That(Clock.IsRunning, Is.False);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start));

            _time.Advance(TimeSpan.FromHours(1.1));  // past midnight; nobody is connected, nobody locked in
            Until(() => Clock.GameGlobalDateTime == start + Chunk && !Clock.IsRunning, "one chunk ran");
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start + Chunk), "exactly the chunk's game time, no overshoot");
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 3, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void LockIn_Unlock_AreShownByName_NeverTheOrders_AndDoNotChangeTheSchedule()
        {
            UsePolicy(Schedule());
            var human = Join(_human); var grey = Join(_grey);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.LockIn));
            var st = Last(grey.Events)!.Chunk!;
            Assert.That(st.Locked.Select(p => p.FactionId), Is.EquivalentTo(new[] { _human }));
            Assert.That(st.NotLocked.Select(p => p.FactionId), Is.EquivalentTo(new[] { _grey }));
            Assert.That(Clock.IsRunning, Is.False, "locking in does not start anything");

            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Unlock));
            Assert.That(Last(grey.Events)!.Chunk!.Locked, Is.Empty);
            Assert.That(WireJson.Serialize(Last(grey.Events)!), Does.Not.Contain("Order"));
        }

        [Test]
        public void ARunningChunk_ClearsLocks_AndCannotBeLockedInto()
        {
            UsePolicy(Schedule());
            var human = Join(_human); var grey = Join(_grey);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.LockIn));
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Until(() => Last(grey.Events)?.Chunk is { Running: true } || Clock.GameGlobalDateTime > new DateTime(2000, 1, 1), "started");
            WaitChunkEnd(human.Events);
            Assert.That(Last(human.Events)!.Chunk!.Locked, Is.Empty, "locks reset when the chunk starts");
        }

        [Test]
        public void EarlyStart_IsOffByDefault_AndWhenOn_RunsOnceEveryoneIsLocked()
        {
            UsePolicy(Schedule());
            var human = Join(_human); var grey = Join(_grey);
            var start = Clock.GameGlobalDateTime;
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.LockIn));
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.LockIn));
            Thread.Sleep(300);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start), "off by default: everyone locked in, still waiting for the schedule");

            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Unlock));
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.Unlock));
            _game.TimePolicy = _game.TimePolicy with { Chunks = Schedule(s => s with { StartEarlyWhenAllLocked = true }) };
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.LockIn));
            Thread.Sleep(200);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start), "one of two");
            var slot = _game.NextChunkUtc;
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.LockIn));
            Until(() => Clock.GameGlobalDateTime == start + Chunk, "ran early");
            Assert.That(_game.NextChunkUtc, Is.GreaterThan(slot), "it used up the next slot");
        }

        [Test]
        public void FreeControls_AreRefused_InChunkMode_ButTheHostCanRunOneNow()
        {
            UsePolicy(Schedule());
            var human = Join(_human); var grey = Join(_grey);
            var start = Clock.GameGlobalDateTime;
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.StepOnce));
            _server.SetTimeControl(grey.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Thread.Sleep(200);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start), "Start, step and a guest's Run now do nothing");
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Until(() => Clock.GameGlobalDateTime == start + Chunk, "host ran a chunk");
        }

        [Test]
        public void CatchUp_RunAll_IsCapped_RunOne_RunsOne_Skip_RunsNone()
        {
            // The host was down for 5 scheduled slots.
            void Down(ChunkCatchUp how, int max)
            {
                _game.TimePolicy = new TimePolicy { Chunks = Schedule(s => s with { CatchUp = how, MaxCatchUpChunks = max }) };
                _game.NextChunkUtc = new DateTime(2050, 5, 27, 0, 0, 0, DateTimeKind.Utc);   // five midnights before "now"
            }

            var start = Clock.GameGlobalDateTime;
            Down(ChunkCatchUp.RunAll, 3);
            Server.StartScheduler();
            Until(() => Clock.GameGlobalDateTime == start + 3 * Chunk && !Clock.IsRunning, "three chunks, the cap");
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)), "rescheduled into the future");
        }

        [Test]
        public void CatchUp_RunOne_AndSkip()
        {
            var start = Clock.GameGlobalDateTime;
            _game.TimePolicy = new TimePolicy { Chunks = Schedule(s => s with { CatchUp = ChunkCatchUp.RunOne }) };
            _game.NextChunkUtc = new DateTime(2050, 5, 27, 0, 0, 0, DateTimeKind.Utc);
            Server.StartScheduler();
            Until(() => Clock.GameGlobalDateTime == start + Chunk && !Clock.IsRunning, "one chunk");
            Thread.Sleep(200);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start + Chunk), "only one");

            _game.TimePolicy = new TimePolicy { Chunks = Schedule(s => s with { CatchUp = ChunkCatchUp.Skip }) };
            _game.NextChunkUtc = new DateTime(2050, 5, 27, 0, 0, 0, DateTimeKind.Utc);
            Server.StartScheduler();
            Thread.Sleep(300);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start + Chunk), "skipped what was missed");
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void Skip_StillRunsAChunkThatIsOnlyAMinuteLate()
        {
            var start = Clock.GameGlobalDateTime;
            _game.TimePolicy = new TimePolicy { Chunks = Schedule(s => s with { CatchUp = ChunkCatchUp.Skip }) };
            _game.NextChunkUtc = _time.GetUtcNow().UtcDateTime.AddMinutes(-1);
            Server.StartScheduler();
            Until(() => Clock.GameGlobalDateTime == start + Chunk && !Clock.IsRunning, "on-time-enough chunk ran");
        }

        [Test]
        public void MidChunkEvent_Ignore_KeepsRunning_NothingLeaks()
        {
            UsePolicy(Schedule(s => s with { GameTime = TimeSpan.FromDays(10) }));
            var human = Join(_human); var grey = Join(_grey);
            Clock.Ticklength = TimeSpan.FromMinutes(20);
            Clock.TickFrequency = TimeSpan.FromMilliseconds(5);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Until(() => Clock.IsRunning, "chunk running");
            _game.Events.Publish(Event.Create(EventType.WarpExited, Clock.GameGlobalDateTime, Secret, _grey));
            Assert.That(Clock.GetPauseReason(_grey), Is.Null, "no halt recorded");
            Assert.That(Clock.IsRunning, Is.True);
            lock (human.Events) Assert.That(WireJson.Serialize(human.Events), Does.Not.Contain(Secret));
            Clock.RunUntil = Clock.GameGlobalDateTime;   // end it now
            WaitChunkEnd(human.Events);
        }

        [Test]
        public void MidChunkEvent_PauseUntilReady_StopsUntilReadyOrTimeout()
        {
            UsePolicy(Schedule(s => s with { GameTime = TimeSpan.FromDays(10), OnEvent = ChunkEventBehaviour.PauseUntilReadyOrTimeout }),
                p => p with { MaxPauseRealMinutes = 5 });
            var human = Join(_human); var grey = Join(_grey);
            Clock.Ticklength = TimeSpan.FromMinutes(20);
            Clock.TickFrequency = TimeSpan.FromMilliseconds(5);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Until(() => Clock.IsRunning, "chunk running");
            _game.Events.Publish(Event.Create(EventType.WarpExited, Clock.GameGlobalDateTime, Secret, _grey));
            Until(() => !Clock.IsRunning && Last(human.Events)?.IsPaused == true && Last(human.Events)?.AutoResumeAtUtc != null, "halted");
            Assert.That(Last(human.Events)!.Chunk!.Running, Is.True, "still inside the chunk");

            _time.Advance(TimeSpan.FromMinutes(6));   // the timeout resumes it
            Until(() => Clock.IsRunning || Clock.RunUntil == null, "resumed after the timeout");
            Clock.RunUntil = Clock.GameGlobalDateTime;
            WaitChunkEnd(human.Events);
        }

        [Test]
        public void MidChunkEvent_Slow_SlowsInsteadOfStopping()
        {
            UsePolicy(Schedule(s => s with { GameTime = TimeSpan.FromDays(10), OnEvent = ChunkEventBehaviour.Slow }),
                p => p with { SlowdownFactor = 0.1, SlowdownRealSeconds = 60 });
            var human = Join(_human); var grey = Join(_grey);
            Clock.Ticklength = TimeSpan.FromMinutes(20);
            Clock.TickFrequency = TimeSpan.FromMilliseconds(5);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Until(() => Clock.IsRunning, "chunk running");
            _game.Events.Publish(Event.Create(EventType.WarpExited, Clock.GameGlobalDateTime, Secret, _grey));
            Assert.That(Clock.SpeedScale, Is.EqualTo(0.1));
            Assert.That(Clock.IsRunning, Is.True);
            Clock.RunUntil = Clock.GameGlobalDateTime;
            WaitChunkEnd(human.Events);
            Assert.That(Clock.SpeedScale, Is.EqualTo(1.0), "a real stop (the chunk's end) ends the slowdown");
        }

        [Test]
        public void ChangingTheSchedule_AppliesAtOnce_AndOnlyTheHostCanDoIt()
        {
            var human = Join(_human); var grey = Join(_grey);
            var denied = _server.SubmitCommand(grey.Session, new SetTimePolicyCommand(_grey, new TimePolicy { Chunks = Schedule() }));
            Assert.That(denied.Accepted, Is.False);
            Assert.That(_game.TimePolicy.Chunks, Is.Null);

            var ok = _server.SubmitCommand(human.Session, new SetTimePolicyCommand(_human, new TimePolicy { Chunks = Schedule() }));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(Last(grey.Events)!.Chunk!.NextChunkUtc, Is.EqualTo(_game.NextChunkUtc));
            Assert.That(Last(grey.Events)!.ServerNowUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime), "clients count down from the server's clock reading");

            _server.SubmitCommand(human.Session, new SetTimePolicyCommand(_human, new TimePolicy()));
            Assert.That(_game.NextChunkUtc, Is.Null);
            Assert.That(Last(grey.Events)!.Chunk, Is.Null);
        }

        [Test]
        public void SwitchingOnChunks_StopsAClockThatWasRunningFreely()
        {
            var human = Join(_human);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            Until(() => Clock.IsRunning, "running freely");
            var ok = _server.SubmitCommand(human.Session, new SetTimePolicyCommand(_human, new TimePolicy { Chunks = Schedule() }));
            Assert.That(ok.Accepted, Is.True);
            Until(() => !Clock.IsRunning, "held");
        }

        [Test]
        public void FreeRunning_IsUnchanged_WithoutChunks()
        {
            var human = Join(_human);
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Start));
            Until(() => Clock.IsRunning, "running");
            _server.SetTimeControl(human.Session, new TimeControlRequest(TimeControlAction.Pause));
            Until(() => !Clock.IsRunning, "paused");
            Assert.That(Last(human.Events)?.Chunk, Is.Null);
        }

        [Test]
        public void CatchUp_AfterALongDowntime_RunsTheCapOnce_AndJumpsToTheFirstFutureSlot()
        {
            // 2050-06-01 12:00Z now; the host was down since 2000.
            var start = Clock.GameGlobalDateTime;
            _game.TimePolicy = new TimePolicy { Chunks = Schedule(s => s with { CatchUp = ChunkCatchUp.RunAll, MaxCatchUpChunks = 3 }) };
            _game.NextChunkUtc = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Server.StartScheduler();
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)), "computed, not walked");
            Until(() => Clock.GameGlobalDateTime == start + 3 * Chunk && !Clock.IsRunning, "three chunks");
            Thread.Sleep(400);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(start + 3 * Chunk), "no second batch when they finish");
            Assert.That(_game.NextChunkUtc, Is.EqualTo(new DateTime(2050, 6, 2, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void AnEventBetweenChunks_NeverArmsAMaxPauseTimer_SoTheHeldClockStaysHeld()
        {
            UsePolicy(Schedule(), p => p with { MaxPauseRealMinutes = 1 });
            var human = Join(_human); var grey = Join(_grey);
            var held = Clock.GameGlobalDateTime;
            _game.Events.Publish(Event.Create(EventType.WarpExited, Clock.GameGlobalDateTime, Secret, _grey));
            _time.Advance(TimeSpan.FromMinutes(5));
            Thread.Sleep(200);
            Assert.That(Clock.IsRunning, Is.False);
            Assert.That(Clock.GameGlobalDateTime, Is.EqualTo(held));
        }
    }
}
