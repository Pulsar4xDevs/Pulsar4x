using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;
using ApiSmLogEntry = Pulsar4X.Api.SmLogEntry;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>The console's SM session logic (contract sections 8 and 9): kinds, the clock rules, snapshot pacing and
    /// RetryAfterMs, edits, the faction overview picker, and the prompt/log text. All pure or over <see cref="FakeHostAdmin"/>.</summary>
    [TestFixture]
    public class InClientHostingSmSessionTests
    {
        private static readonly DateTime T0 = new(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc);

        // ----- kinds and clock rules -----

        [Test]
        public void There_are_three_kinds_and_observe_is_two()
        {
            Assert.That(SmSessionRules.Kinds.Select(k => k.Kind), Is.EqualTo(new[] { SmActionKind.Reveal, SmActionKind.Edit, SmActionKind.Observe }));
            Assert.That((int)SmActionKind.Observe, Is.EqualTo(2));
            Assert.That(SmSessionRules.Kinds.Select(k => k.Label), Is.EqualTo(new[] { "Reveal", "Edit", "Observe" }));
            Assert.That(SmSessionRules.TryParse("observe", out var k) && k == SmActionKind.Observe, Is.True);
            Assert.That(SmSessionRules.TryParse("Nope", out _), Is.False);
            Assert.That(SmSessionRules.TryParse("7", out _), Is.False, "a number that is not a kind");
        }

        [TestCase(SmActionKind.Reveal, true, false, false)]
        [TestCase(SmActionKind.Edit, true, true, false)]
        [TestCase(SmActionKind.Observe, false, false, true)]
        public void Kinds_hold_the_clock_edit_and_refresh_as_the_contract_says(SmActionKind kind, bool holds, bool edits, bool timer)
        {
            Assert.That(SmSessionRules.HoldsClock(kind), Is.EqualTo(holds));
            Assert.That(SmSessionRules.AllowsEdits(kind), Is.EqualTo(edits));
            Assert.That(SmSessionRules.RefreshesOnTimer(kind), Is.EqualTo(timer));
        }

        [TestCase(SmActionKind.Reveal)]
        [TestCase(SmActionKind.Edit)]
        public void Reveal_and_edit_show_the_paused_banner_and_turn_off_resume_and_step(SmActionKind kind)
        {
            var ui = SmSessionRules.ClockUi(null, kind);
            Assert.That(ui.Held, Is.True);
            Assert.That((ui.ResumeEnabled, ui.StepEnabled), Is.EqualTo((false, false)));
            Assert.That((ui.PauseEnabled, ui.SetStepEnabled), Is.EqualTo((true, true)), "the server still allows Pause and SetStep");
            Assert.That(ui.Banner, Does.Contain("paused for SM").And.Contain(kind.ToString()));
            Assert.That(ui.ResumeReason, Does.Contain("held"));
        }

        [Test]
        public void Observe_keeps_the_clock_controls_on()
        {
            var ui = SmSessionRules.ClockUi(null, SmActionKind.Observe);
            Assert.That(ui.Held, Is.False);
            Assert.That((ui.ResumeEnabled, ui.StepEnabled, ui.PauseEnabled, ui.SetStepEnabled), Is.EqualTo((true, true, true, true)));
            Assert.That(ui.Banner, Does.Contain("keeps running"));
        }

        [Test]
        public void The_servers_status_alone_is_enough_after_a_console_restart()
        {
            Assert.That(SmSessionRules.ClockUi(null, null), Is.EqualTo(SmClockUi.Normal));
            var entered = new HostSmSession(SmAccessState.Entered, SmActionKind.Edit);
            Assert.That(SmSessionRules.ClockUi(entered, null).Held, Is.True);
            Assert.That(SmSessionRules.ClockUi(new HostSmSession(SmAccessState.Voting, SmActionKind.Edit), null), Is.EqualTo(SmClockUi.Normal), "a vote is not a session");
            Assert.That(SmSessionRules.ClockUi(new HostSmSession(SmAccessState.Entered, SmActionKind.Observe), null).Held, Is.False);
            Assert.That(SmSessionRules.ClockUi(entered, SmActionKind.Observe).Held, Is.False, "what this console entered wins over a lagging poll");
        }

        [Test]
        public void Console_view_carries_the_clock_rules_and_keeps_pause_available()
        {
            var record = new HostedServerRecord { Pid = 1, Port = 4200, HostFactionId = 3, StartedUtc = T0.AddSeconds(-5) };
            var lobby = new LobbyInfo("Game", new[] { new LobbySlot(3, "Terran", false) });
            var tokens = new Dictionary<int, string> { [3] = "tok" };
            var view = HostConsoleModel.Build(record, true, lobby, T0, tokens, Array.Empty<IPAddress>(), null, new FakeHostAdmin(), T0,
                HostAdminSnapshot.Empty, new FakeSmView(true), enteredLocally: SmActionKind.Reveal);
            Assert.That(view.SmClock!.Held, Is.True);
            Assert.That(view.TimeControlsEnabled, Is.True, "Pause and Set step still work, so the clock row stays on");
            var observing = HostConsoleModel.Build(record, true, lobby, T0, tokens, Array.Empty<IPAddress>(), null, new FakeHostAdmin(), T0,
                HostAdminSnapshot.Empty, new FakeSmView(true), enteredLocally: SmActionKind.Observe);
            Assert.That(observing.SmClock!.Held, Is.False);
        }

        [Test]
        public void A_held_refusal_reason_reaches_the_console_unchanged()
        {
            const string held = "The clock is held while the console is in a Reveal or Edit SM session; leave SM to resume.";
            var result = HostAdminMapping.ToResult(new AdminResult(false, held));
            Assert.That((result.Success, result.Reason), Is.EqualTo((false, held)));
        }

        [Test]
        public void A_request_is_blocked_while_a_vote_is_open_or_a_session_is_on()
        {
            Assert.That(SmSessionRules.BlockedByServerState(new HostSmSession(SmAccessState.Voting, SmActionKind.Reveal)), Does.Contain("vote is already open"));
            Assert.That(SmSessionRules.BlockedByServerState(new HostSmSession(SmAccessState.Entered, SmActionKind.Edit)), Does.Contain("already in an SM session"));
            Assert.That(SmSessionRules.BlockedByServerState(new HostSmSession(SmAccessState.Off, null)), Is.Null);
            Assert.That(SmSessionRules.BlockedByServerState(null), Is.Null);
            var flow = new SmRevealFlow(new FakeHostAdmin(), new FakeSmView(true));
            Assert.That(flow.DisabledReason(true, new HostSmSession(SmAccessState.Voting, SmActionKind.Reveal)), Does.Contain("vote is already open"));
            var admin = new FakeHostAdmin();
            var blocked = new SmRevealFlow(admin, new FakeSmView(true));
            Assert.That(blocked.RequestAsync(true, 60, T0, "Observe", new HostSmSession(SmAccessState.Voting, SmActionKind.Reveal)).Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(admin.Calls, Is.Empty, "no second request while the server's vote is open (a restarted console reads the status first)");
        }

        // ----- snapshot pacing -----

        [Test]
        public void Pacing_allows_one_request_at_a_time_and_never_faster_than_two_seconds()
        {
            var pacing = new SmSnapshotPacing();
            Assert.That(pacing.IsDue(T0), Is.True);
            Assert.That(pacing.TryBegin(T0), Is.True);
            Assert.That(pacing.TryBegin(T0.AddSeconds(5)), Is.False, "never two in flight");
            Assert.That(pacing.IsDue(T0.AddSeconds(5)), Is.False);
            pacing.Complete(T0.AddSeconds(1), success: true);
            Assert.That(pacing.IsDue(T0.AddSeconds(2.9)), Is.False);
            Assert.That(pacing.IsDue(T0.AddSeconds(3)), Is.True);

            pacing.Interval = TimeSpan.FromMilliseconds(500);
            Assert.That(pacing.Interval, Is.EqualTo(TimeSpan.FromSeconds(2)), "the interval never drops below the server's 2 s");
            pacing.Interval = TimeSpan.FromSeconds(10);
            Assert.That(pacing.Interval, Is.EqualTo(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public void Pacing_honours_retry_after_exactly()
        {
            var pacing = new SmSnapshotPacing();
            Assert.That(pacing.TryBegin(T0), Is.True);
            pacing.Complete(T0, success: false, retryAfterMs: 750);
            Assert.That(pacing.IsDue(T0.AddMilliseconds(749)), Is.False);
            Assert.That(pacing.IsDue(T0.AddMilliseconds(750)), Is.True, "the server's own wait, not the 2 s interval");
            Assert.That(pacing.TryBegin(T0.AddMilliseconds(100), honourInterval: false), Is.False, "a hand refresh waits for RetryAfterMs too");
            Assert.That(pacing.TryBegin(T0.AddMilliseconds(750), honourInterval: false), Is.True);
            pacing.Complete(T0.AddMilliseconds(750), success: false, retryAfterMs: 5000);
            Assert.That(pacing.IsDue(T0.AddMilliseconds(5749)), Is.False);
            Assert.That(pacing.IsDue(T0.AddMilliseconds(5750)), Is.True);
        }

        [Test]
        public void A_failure_without_retry_after_waits_one_interval_and_a_hand_refresh_skips_it()
        {
            var pacing = new SmSnapshotPacing();
            pacing.TryBegin(T0);
            pacing.Complete(T0, success: false);
            Assert.That(pacing.IsDue(T0.AddSeconds(1)), Is.False, "a broken server is not hammered");
            Assert.That(pacing.TryBegin(T0.AddSeconds(1), honourInterval: false), Is.True, "paused sessions refresh by hand at once");
        }

        // ----- edit validation -----

        [Test]
        public void Funds_edit_builds_with_a_signed_amount()
        {
            var draft = new SmEditDraft { Kind = SmEditKind.AdjustFunds, FactionText = " 7 ", AmountText = "-2,500.50" };
            var edit = draft.TryBuild(out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(edit, Is.EqualTo(new AdminSmEdit(SmEditKind.AdjustFunds, 7, null, null, -2500.50m)));
        }

        [Test]
        public void Cargo_edit_builds_with_colony_cargo_and_whole_units()
        {
            var draft = new SmEditDraft { Kind = SmEditKind.AddColonyCargo, ColonyText = "42", CargoId = " iron-ore ", AmountText = "-10" };
            var edit = draft.TryBuild(out _);
            Assert.That(edit, Is.EqualTo(new AdminSmEdit(SmEditKind.AddColonyCargo, null, 42, "iron-ore", -10m)));
        }

        [TestCase(SmEditKind.AdjustFunds, "", "", "", "100", "faction")]
        [TestCase(SmEditKind.AdjustFunds, "0", "", "", "100", "faction")]
        [TestCase(SmEditKind.AdjustFunds, "abc", "", "", "100", "faction")]
        [TestCase(SmEditKind.AdjustFunds, "5", "", "", "", "Enter an amount")]
        [TestCase(SmEditKind.AdjustFunds, "5", "", "", "0", "must not be zero")]
        [TestCase(SmEditKind.AdjustFunds, "5", "", "", "twelve", "not a number")]
        [TestCase(SmEditKind.AdjustFunds, "5", "", "", "1e30", "not a number")]
        [TestCase(SmEditKind.AdjustFunds, "5", "", "", "99999999999999", "too large")]
        [TestCase(SmEditKind.AddColonyCargo, "", "", "iron", "5", "colony")]
        [TestCase(SmEditKind.AddColonyCargo, "3", "", "", "5", "cargo id")]
        [TestCase(SmEditKind.AddColonyCargo, "3", "", "   ", "5", "cargo id")]
        [TestCase(SmEditKind.AddColonyCargo, "3", "", "iron", "2.5", "whole units")]
        public void A_bad_edit_is_refused_before_a_round_trip(SmEditKind kind, string faction, string colony, string cargo, string amount, string problem)
        {
            if (kind == SmEditKind.AddColonyCargo) { colony = faction; faction = ""; }
            var draft = new SmEditDraft { Kind = kind, FactionText = faction, ColonyText = colony, CargoId = cargo, AmountText = amount };
            Assert.That(draft.TryBuild(out var errors), Is.Null);
            Assert.That(string.Join(" | ", errors), Does.Contain(problem));
        }

        [Test]
        public void An_edit_result_says_applied_or_the_servers_reason()
        {
            Assert.That(SmEditDraft.Describe(SmEditKind.AdjustFunds, new HostSmEditResult(true, null, 2500m)), Is.EqualTo("Applied: 2,500 credits."));
            Assert.That(SmEditDraft.Describe(SmEditKind.AddColonyCargo, new HostSmEditResult(true, null, 4m)), Does.Contain("Applied: 4 unit(s)"));
            Assert.That(SmEditDraft.Describe(SmEditKind.AddColonyCargo, HostSmEditResult.Fail("The colony cannot store that.")), Is.EqualTo("The colony cannot store that."));
            var timedOut = HostAdminMapping.ToEditResult(new AdminSmEditResult(false, "No reply from the server in time.", TimedOut: true));
            Assert.That((timedOut.Success, timedOut.TimedOut, timedOut.Reason), Is.EqualTo((false, true, "No reply from the server in time.")));
            var lost = HostAdminMapping.ToEditResult(new AdminSmEditResult(false, null, ConnectionLost: true));
            Assert.That((lost.ConnectionLost, lost.Reason), Is.EqualTo((true, "The admin connection was lost.")));
        }

        // ----- snapshots and the session -----

        private static EntitySnapshot Entity(int id, BodyKind kind, string name, int factionId = 0, params IComponentView[] views)
            => new() { Id = id, FactionId = factionId, Kind = kind, Views = new IComponentView[] { new NameView(name) }.Concat(views).ToList() };

        private static FactionOverview Overview(int id, string name, bool npc, int funds = 1000, int ledgerRows = 0, int shown = 0, params string[] queue)
        {
            var txs = Enumerable.Range(0, shown).Select(i => new LedgerEntrySnapshot(T0.AddDays(-i), "Trade", "row " + i, i)).ToList();
            var faction = new FactionSnapshot(name, name.Trim().Length >= 2 ? name.Trim()[..2] : "XX", funds, txs) { RunningCostsPerDay = 100, DaysUntilBroke = funds / 100.0 };
            var techs = new[]
            {
                new TechSnapshot("t-ion", "ion", "Ion Drive", "Ion", "", "c1", "Propulsion", 2, 5, 400, 120, true),
                new TechSnapshot("t-lab", "lab", "Lab Science", "Lab", "", "c2", "Science", 1, 3, 100, 0, true),
                new TechSnapshot("t-idle", "idle", "Idle Tech", "Idle", "", "c2", "Science", 0, 3, 100, 0, false),
            };
            var labs = new[]
            {
                new ResearcherView("Basic Lab", "Lab", "", 5, "Earth HQ", null, "Dr. Who", new ModifiedValue(30, 30, Array.Empty<ValueModifier>()),
                    new ModifiedValue(12.5, 10, Array.Empty<ValueModifier>()), 100, queue),
            };
            return new FactionOverview(id, faction)
            {
                IsNpc = npc, LedgerRows = ledgerRows, Research = new ResearchSnapshot { Techs = techs }, Labs = labs,
                ComponentDesigns = new ComponentDesignsSnapshot { Designs = new[] { new ComponentDesignSummary("d1", "Ion 1", "tpl", "Engine") { CreditCost = 50, MassPerUnit = 900 } } },
                ShipDesigns = new[]
                {
                    new ShipDesignSummary("s1", "Scout", 2, false, true, 12000, 700, 4)
                        { Parts = new[] { new RefitTargetPartView("d1", "Ion 1", 2), new RefitTargetPartView("d2", "Bridge", 1) } },
                },
            };
        }

        /// <summary>A realistic snapshot result: built from envelopes through the Api's own decode path (AdminSmSnapshot.ToGalaxy).</summary>
        private static HostSmSnapshotResult MakeSnapshot(DateTime? when = null, bool clockRunning = false, params FactionOverview[] overviews)
        {
            if (overviews.Length == 0)
                overviews = new[] { Overview(2, "Terran Union", false, 5000, 1234, 50), Overview(9, "Free Traders", true, 800, 3, 3, "t-ion", "t-lab") };
            var star = Entity(100, BodyKind.Star, "Sol", 0, new StarView("G", 2, "G", "V", 5800, 1, 0, 0, 0) { }, new MassVolumeView(2e30, 7e8, 1.4), new PositionView(new Vec3(0, 0, 0), new Vec3(0, 0, 0), null));
            var colony = Entity(300, BodyKind.Colony, "Earth Colony", 2,
                new ColonyView(7_000_000, 200),
                new CargoStorageView(1, 1, 1) { Stores = new[] { new CargoTypeStoreView("bulk", "Bulk", 10, 5) { Items = new[] { Cargo("iron-ore", "Iron Ore", 40) } } } });
            var ship = Entity(400, BodyKind.Ship, "Scout 1", 9);
            var jump = Entity(500, BodyKind.Unknown, "Jump A", 0, new JumpPointView());
            var events = new List<GameEventEnvelope>
            {
                new(GameEventType.TimeChanged, Time: new TimeState(when ?? T0, clockRunning, false, TimeSpan.FromHours(1), TimeSpan.FromMilliseconds(100))),
                new(GameEventType.StancesChanged, Stances: new[] { new FactionStanceRow(2, "Terran Union", FactionStance.Friendly), new FactionStanceRow(9, "Free Traders", FactionStance.Neutral) }),
                new(GameEventType.SystemRevealed, SystemId: "sol", System: new SystemSnapshot { SystemId = "sol", Name = "Sol", DateTime = when ?? T0, Entities = new[] { star, colony, ship, jump } }),
                new(GameEventType.SmFactionOverviews, FactionOverviews: overviews),
            };
            var info = new AdminSmSnapshotInfo(true, SnapshotId: Guid.NewGuid(), Session: SmActionKind.Reveal, GameTimeUtc: when ?? T0, ClockRunning: clockRunning,
                Systems: 1, Entities: 4, ChunkCount: 1, CompressedBytes: 2048, Factions: overviews.Length);
            return HostAdminMapping.ToSnapshotResult(new AdminSmSnapshot(info, events, null), when ?? T0);
        }

        private static CargoItemView Cargo(string id, string name, long units)
            => new(1, name, "Mineral", "", units, 0, 1, 1, 1, 1, 0, false) { CargoId = id };

        [Test]
        public void A_snapshot_maps_to_a_fresh_galaxy_with_its_header()
        {
            var a = MakeSnapshot();
            var b = MakeSnapshot();
            Assert.That(a.Success, Is.True, a.Reason);
            Assert.That(a.Snapshot!.Factions, Is.EqualTo(2));
            Assert.That((a.Snapshot.Systems, a.Snapshot.Entities, a.Snapshot.ChunkCount), Is.EqualTo((1, 4, 1)));
            Assert.That(a.Snapshot.Galaxy.KnownSystems.Select(s => s.Name), Is.EqualTo(new[] { "Sol" }));
            Assert.That(a.Snapshot.Galaxy.FactionOverviews, Has.Count.EqualTo(2));
            Assert.That(ReferenceEquals(a.Snapshot.Galaxy, b.Snapshot!.Galaxy), Is.False, "a fresh galaxy for each snapshot");
        }

        [Test]
        public void A_throttled_or_failed_snapshot_keeps_the_servers_reason_and_retry_after()
        {
            var info = new AdminSmSnapshotInfo(false, "Too soon: snapshots are throttled while the clock runs.", RetryAfterMs: 1200);
            var result = HostAdminMapping.ToSnapshotResult(new AdminSmSnapshot(info, Array.Empty<GameEventEnvelope>(), info.Reason), T0);
            Assert.That((result.Success, result.RetryAfterMs, result.Snapshot), Is.EqualTo((false, 1200, (HostSmSnapshot?)null)));
            Assert.That(result.Reason, Does.StartWith("Too soon"));
            Assert.That(HostAdminMapping.ToSnapshotResult(null, T0).Success, Is.False);
            var ended = HostSmSnapshotResult.Fail("Not in an SM session.");
            Assert.That(ended.SessionEnded, Is.True);
            Assert.That(HostSmSnapshotResult.Fail("Too soon").SessionEnded, Is.False);
        }

        private static (SmViewSession Session, FakeHostAdmin Admin, Func<DateTime> Clock, Action<TimeSpan> Advance) NewSession()
        {
            var admin = new FakeHostAdmin();
            var now = T0;
            var session = new SmViewSession(admin, () => now);
            return (session, admin, () => now, d => now += d);
        }

        [Test]
        public void Opening_pulls_the_first_snapshot_and_builds_the_model()
        {
            var (session, admin, _, _) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            Assert.That(session.OpenAsync("Reveal").Result, Is.True, session.Error);
            Assert.That(session.IsOpen && session.Kind == SmActionKind.Reveal, Is.True);
            Assert.That(session.SnapshotCount, Is.EqualTo(1));
            Assert.That(session.Model!.Systems.Select(s => (s.Name, s.Stars, s.Colonies, s.Ships, s.JumpPoints)), Is.EqualTo(new[] { ("Sol", 1, 1, 1, 1) }));
            Assert.That(session.Model.Colonies.Single().Cargo.Single().CargoId, Is.EqualTo("iron-ore"));
            session.Close();
            Assert.That((session.IsOpen, session.Snapshot, session.Model), Is.EqualTo((false, (HostSmSnapshot?)null, (SmSnapshotModel?)null)), "closing drops the galaxy");
        }

        [Test]
        public void Opening_fails_with_the_reason_and_stays_closed()
        {
            var (session, admin, _, _) = NewSession();
            admin.Snapshots.Enqueue(HostSmSnapshotResult.Fail("Not in an SM session."));
            Assert.That(session.OpenAsync("Reveal").Result, Is.False);
            Assert.That(session.OpenError, Does.Contain("Not in an SM session"));
            Assert.That(session.IsOpen, Is.False);
            Assert.That(session.OpenAsync("Bogus").Result, Is.False);
            Assert.That(session.OpenError, Does.Contain("Unknown SM kind"));
        }

        [Test]
        public void Opening_retries_a_throttled_first_snapshot_after_the_servers_wait()
        {
            var admin = new FakeHostAdmin();
            var session = new SmViewSession(admin, () => DateTime.UtcNow);   // the wait is real time here
            admin.Snapshots.Enqueue(new HostSmSnapshotResult(false, "A snapshot is already being built.", RetryAfterMs: 50));
            admin.Snapshots.Enqueue(MakeSnapshot());
            Assert.That(session.OpenAsync("Observe").Result, Is.True, session.Error);
            Assert.That((admin.SnapshotCalls, session.SnapshotCount), Is.EqualTo((2, 1)));
        }

        [Test]
        public void Observe_refreshes_on_the_timer_never_overlapping_and_never_under_two_seconds()
        {
            var (session, admin, clock, advance) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            Assert.That(session.OpenAsync("Observe").Result, Is.True);
            Assert.That(session.Tick(), Is.False, "just pulled: not due");
            advance(TimeSpan.FromSeconds(1.9));
            Assert.That(session.Tick(), Is.False);
            advance(TimeSpan.FromSeconds(0.1));
            admin.SnapshotGate = new TaskCompletionSource<HostSmSnapshotResult>();
            Assert.That(session.Tick(), Is.True, "due at 2 s");
            Assert.That(SpinWait.SpinUntil(() => admin.SnapshotCalls == 2, 2000), Is.True);
            advance(TimeSpan.FromSeconds(30));
            Assert.That(session.Tick(), Is.False, "never a second request while one is in flight");
            Assert.That(session.RefreshAsync().Result, Is.Null, "a hand refresh does not overlap either");
            Assert.That(admin.MaxSnapshotsInFlight, Is.EqualTo(1));
            admin.SnapshotGate.SetResult(MakeSnapshot(T0.AddHours(1)));
            Assert.That(SpinWait.SpinUntil(() => session.SnapshotCount == 2, 2000), Is.True);
            Assert.That(session.Snapshot!.GameTimeUtc, Is.EqualTo(T0.AddHours(1)));
            Assert.That(session.Tick(), Is.False, "the interval restarts after each pull");
            session.AutoRefresh = false;
            advance(TimeSpan.FromMinutes(1));
            Assert.That(session.Tick(), Is.False, "the host can turn the timer off");
            Assert.That(clock(), Is.GreaterThan(T0));
        }

        [Test]
        public void Observe_waits_the_retry_after_the_server_asked_for()
        {
            var (session, admin, _, advance) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync("Observe").Wait();
            advance(TimeSpan.FromSeconds(2));
            admin.Snapshots.Enqueue(new HostSmSnapshotResult(false, "Too soon: snapshots are throttled while the clock runs.", RetryAfterMs: 1500));
            Assert.That(session.Tick(), Is.True);
            Assert.That(SpinWait.SpinUntil(() => !session.Busy && session.RequestCount == 2, 2000), Is.True);
            Assert.That(session.Error, Does.StartWith("Too soon"));
            advance(TimeSpan.FromMilliseconds(1400));
            Assert.That(session.Tick(), Is.False, "RetryAfterMs not over yet");
            advance(TimeSpan.FromMilliseconds(100));
            admin.Snapshots.Enqueue(MakeSnapshot(T0.AddHours(2)));
            Assert.That(session.Tick(), Is.True, "exactly when it said");
            Assert.That(SpinWait.SpinUntil(() => session.SnapshotCount == 2, 2000), Is.True);
            Assert.That(session.Error, Is.Null, "a good snapshot clears the error");
        }

        [Test]
        public void Reveal_and_edit_never_refresh_on_a_timer_but_refresh_by_hand_at_once()
        {
            var (session, admin, _, advance) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync("Reveal").Wait();
            advance(TimeSpan.FromMinutes(10));
            Assert.That(session.Tick(), Is.False, "paused: nothing changes, so nothing to poll");
            var before = session.Version;
            admin.Snapshots.Enqueue(MakeSnapshot(T0.AddMinutes(1)));
            Assert.That(session.RefreshAsync().Result!.Success, Is.True);
            Assert.That(session.Version, Is.GreaterThan(before));
            Assert.That(session.RefreshAsync().Result!.Success, Is.True, "no interval while the clock is held");
        }

        [Test]
        public void An_edit_applies_then_pulls_a_fresh_snapshot()
        {
            var (session, admin, _, _) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync("Edit").Wait();
            Assert.That(session.CanEdit, Is.True);
            var firstGalaxy = session.Snapshot!.Galaxy;
            admin.EditResult = new HostSmEditResult(true, null, 2500m);
            admin.Snapshots.Enqueue(MakeSnapshot(T0, overviews: new[] { Overview(2, "Terran Union", false, 7500, 1235, 50), Overview(9, "Free Traders", true, 800, 3, 3) }));
            var result = session.EditAsync(new SmEditDraft { Kind = SmEditKind.AdjustFunds, FactionText = "2", AmountText = "2500" }).Result;
            Assert.That(result.Success, Is.True);
            Assert.That(admin.Edits.Single(), Is.EqualTo(new AdminSmEdit(SmEditKind.AdjustFunds, 2, null, null, 2500m)));
            Assert.That(session.EditMessage, Is.EqualTo("Applied: 2,500 credits."));
            Assert.That(session.EditSucceeded, Is.True);
            Assert.That(admin.SnapshotCalls, Is.EqualTo(2), "a fresh snapshot after the edit");
            Assert.That(ReferenceEquals(session.Snapshot!.Galaxy, firstGalaxy), Is.False);
            Assert.That(session.Snapshot.Galaxy.GetFactionOverview(2)!.Faction.Funds, Is.EqualTo(7500m), "the next snapshot shows the change");
        }

        [Test]
        public void A_failed_edit_shows_the_reason_and_does_not_refresh()
        {
            var (session, admin, _, _) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync("Edit").Wait();
            admin.EditResult = HostSmEditResult.Fail("No such faction.");
            var result = session.EditAsync(new SmEditDraft { Kind = SmEditKind.AdjustFunds, FactionText = "99", AmountText = "5" }).Result;
            Assert.That(result.Success, Is.False);
            Assert.That(session.EditMessage, Is.EqualTo("No such faction."));
            Assert.That(session.EditSucceeded, Is.False);
            Assert.That(admin.SnapshotCalls, Is.EqualTo(1));

            var invalid = session.EditAsync(new SmEditDraft { Kind = SmEditKind.AdjustFunds, FactionText = "", AmountText = "5" }).Result;
            Assert.That(invalid.Success, Is.False);
            Assert.That(admin.Edits, Has.Count.EqualTo(1), "an invalid draft never reaches the server");
        }

        [TestCase("Reveal")]
        [TestCase("Observe")]
        public void Edits_are_refused_outside_an_edit_session(string kind)
        {
            var (session, admin, _, _) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync(kind).Wait();
            Assert.That(session.CanEdit, Is.False);
            var result = session.EditAsync(new SmEditDraft { FactionText = "2", AmountText = "5" }).Result;
            Assert.That(result.Success, Is.False);
            Assert.That(result.Reason, Does.Contain("Edit session"));
            Assert.That(admin.Edits, Is.Empty);
        }

        [Test]
        public void The_session_ending_on_the_server_stops_the_timer_and_is_reported()
        {
            var (session, admin, _, advance) = NewSession();
            admin.Snapshots.Enqueue(MakeSnapshot());
            session.OpenAsync("Observe").Wait();
            advance(TimeSpan.FromSeconds(2));
            admin.Snapshots.Enqueue(HostSmSnapshotResult.Fail("Not in an SM session."));
            Assert.That(session.Tick(), Is.True);
            Assert.That(SpinWait.SpinUntil(() => session.EndedReason != null, 2000), Is.True);
            Assert.That(session.EndedReason, Does.Contain("ended the SM session"));
            advance(TimeSpan.FromMinutes(1));
            Assert.That(session.Tick(), Is.False);
            Assert.That(session.CanEdit, Is.False);
        }

        // ----- flow: kinds, order, ending -----

        [TestCase("Reveal", "paused")]
        [TestCase("Edit", "paused")]
        [TestCase("Observe", "keeps running")]
        public void The_flow_requests_the_kind_enters_first_then_opens_that_kind(string kind, string text)
        {
            var admin = new FakeHostAdmin();
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            Assert.That(flow.RequestAsync(true, 60, T0, kind).Result, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            Assert.That(flow.ConfirmAsync().Result, Is.True);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request " + kind, "enter" }));
            Assert.That((view.OpenedKind, flow.EnteredKind), Is.EqualTo((kind, Enum.Parse<SmActionKind>(kind))));
            Assert.That(flow.Message, Does.Contain(text));
            flow.LeaveAsync().Wait();
            Assert.That(admin.Calls.Last(), Is.EqualTo("leave"));
        }

        [Test]
        public void The_flow_refuses_an_unknown_kind_without_asking_the_server()
        {
            var admin = new FakeHostAdmin();
            var flow = new SmRevealFlow(admin, new FakeSmView(true));
            Assert.That(flow.RequestAsync(true, 60, T0, "Teleport").Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Does.Contain("Unknown SM kind"));
            Assert.That(admin.Calls, Is.Empty);
        }

        [Test]
        public void An_ended_session_closes_the_view_without_calling_leave()
        {
            var admin = new FakeHostAdmin();
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            flow.RequestAsync(true, 60, T0, "Edit").Wait();
            flow.ConfirmAsync().Wait();
            flow.MarkEnded("The server no longer has an SM session open.");
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(view.Opened, Is.False);
            Assert.That(admin.Calls, Does.Not.Contain("leave"));
            Assert.That(flow.Message, Does.Contain("no longer has"));
        }

        // ----- faction overviews: picker and tables -----

        [Test]
        public void The_picker_lists_humans_first_then_npcs_marked_and_keeps_the_choice()
        {
            var overviews = new[] { Overview(9, "Free Traders", true), Overview(2, "Terran Union", false), Overview(4, "Alpha Co", true) };
            var picks = SmFactionOverviewModel.Picks(overviews);
            Assert.That(picks.Select(p => p.Label), Is.EqualTo(new[] { "Terran Union", "Alpha Co (NPC)", "Free Traders (NPC)" }));
            Assert.That(picks.Select(p => p.IsNpc), Is.EqualTo(new[] { false, true, true }));
            Assert.That(SmFactionOverviewModel.Choose(picks, 9, preferNpc: false), Is.EqualTo(9), "the faction already picked stays picked across snapshots");
            Assert.That(SmFactionOverviewModel.Choose(picks, 77, preferNpc: false), Is.EqualTo(2), "gone from the snapshot: the first entry");
            Assert.That(SmFactionOverviewModel.Choose(picks, null, preferNpc: true), Is.EqualTo(4), "Observe starts on an NPC");
            Assert.That(SmFactionOverviewModel.Choose(SmFactionOverviewModel.Picks(new[] { Overview(2, "Terran Union", false) }), null, preferNpc: true), Is.EqualTo(2), "no NPC: the first");
            Assert.That(SmFactionOverviewModel.Choose(Array.Empty<SmFactionPick>(), 1, true), Is.Null);
            Assert.That(SmFactionOverviewModel.Picks(new[] { Overview(5, " ", false) }).Single().Label, Is.EqualTo("Faction 5"));
        }

        [Test]
        public void Funds_show_the_numbers_and_the_ledger_count_as_n_of_total()
        {
            var o = Overview(2, "Terran Union", false, funds: 5000, ledgerRows: 1234, shown: 50);
            Assert.That(SmFactionOverviewModel.LedgerCount(o), Is.EqualTo("50 of 1,234"));
            Assert.That(SmFactionOverviewModel.LedgerCaption(o), Is.EqualTo("Newest 50 of 1,234 ledger rows"));
            Assert.That(SmFactionOverviewModel.Ledger(o), Has.Count.EqualTo(50));
            Assert.That(SmFactionOverviewModel.FundsLine(o), Is.EqualTo("Funds 5,000 cr, running costs 100 cr/day, 50 days until broke"));
            var small = Overview(9, "Free Traders", true, funds: 800, ledgerRows: 3, shown: 3);
            Assert.That(SmFactionOverviewModel.LedgerCaption(small), Is.EqualTo("All 3 ledger row(s)"));
            var free = new FactionOverview(1, new FactionSnapshot("X", "X", 10, Array.Empty<LedgerEntrySnapshot>()));
            Assert.That(SmFactionOverviewModel.FundsLine(free), Does.Contain("no running costs"));
            var broke = new FactionOverview(1, new FactionSnapshot("X", "X", 0, Array.Empty<LedgerEntrySnapshot>()) { RunningCostsPerDay = 5, DaysUntilBroke = 0 });
            Assert.That(SmFactionOverviewModel.FundsLine(broke), Does.Contain("nothing left to spend"));
        }

        [Test]
        public void Research_resolves_queue_names_and_reads_modified_values()
        {
            var o = Overview(9, "Free Traders", true, queue: new[] { "t-ion", "t-lab", "t-gone" });
            var lab = SmFactionOverviewModel.Labs(o).Single();
            Assert.That(lab.Queue, Is.EqualTo(new[] { "Ion Drive", "Lab Science", "t-gone" }), "tech ids resolve to names; an unknown id shows as itself");
            Assert.That(lab.Current, Is.EqualTo("Ion Drive"));
            Assert.That((lab.PointsPerDay, lab.CostPerDay), Is.EqualTo((12.5, 30.0)), "ModifiedValue.Value, not the base value");
            Assert.That(SmFactionOverviewModel.LabTotals(o), Is.EqualTo((12.5, 30.0)));

            var all = SmFactionOverviewModel.Techs(o);
            Assert.That(all.Select(t => t.Name), Is.EqualTo(new[] { "Ion Drive", "Lab Science", "Idle Tech" }), "queued techs first");
            var ion = all[0];
            Assert.That((ion.LevelText, ion.ProgressText, ion.Queued), Is.EqualTo(("2 / 5", "120 / 400", true)));
            Assert.That(SmFactionOverviewModel.Techs(o, activeOnly: true).Select(t => t.Id), Is.EquivalentTo(new[] { "t-ion", "t-lab" }));
            Assert.That(SmFactionOverviewModel.Labs(Overview(2, "Terran Union", false)).Single().Current, Is.EqualTo("idle"));
        }

        [Test]
        public void Designs_list_components_and_ship_designs_with_their_parts()
        {
            var o = Overview(2, "Terran Union", false);
            var ship = SmFactionOverviewModel.ShipDesigns(o).Single();
            Assert.That((ship.Name, ship.Version, ship.Valid, ship.Obsolete, ship.Mass, ship.Cost, ship.Crew), Is.EqualTo(("Scout", 2, true, false, 12000L, 700, 4)));
            Assert.That(ship.Parts, Is.EqualTo("2 x Ion 1, 1 x Bridge"));
            var component = SmFactionOverviewModel.ComponentDesigns(o).Single();
            Assert.That((component.Name, component.Template, component.Cost, component.Mass), Is.EqualTo(("Ion 1", "Engine", 50, 900L)));
            Assert.That(SmFactionOverviewModel.ComponentDesigns(new FactionOverview(1, new FactionSnapshot("X", "X", 0, Array.Empty<LedgerEntrySnapshot>()))), Is.Empty);
        }

        [Test]
        public void The_snapshot_model_marks_npcs_and_names_factions_from_the_overviews()
        {
            var snap = MakeSnapshot().Snapshot!;
            var model = SmSnapshotModel.Build(snap.Galaxy);
            Assert.That(model.FactionPicks.Select(p => (p.FactionId, p.IsNpc)), Is.EqualTo(new[] { (2, false), (9, true) }));
            Assert.That(model.Factions.Select(f => f.Label), Is.EqualTo(new[] { "Terran Union", "Free Traders (NPC)" }));
            Assert.That(model.Overview(9)!.IsNpc, Is.True);
            Assert.That(model.Overview(123), Is.Null);
            Assert.That(model.Factions.Single(f => f.FactionId == 2).Colonies, Is.EqualTo(1));
            Assert.That(model.Factions.Single(f => f.FactionId == 9).Ships, Is.EqualTo(1));
        }

        [Test]
        public void The_map_preview_has_stars_bodies_and_jump_points_but_no_colonies_or_ships()
        {
            var model = SmSnapshotModel.Build(MakeSnapshot().Snapshot!.Galaxy);
            var preview = model.ToPreview("sol")!;
            Assert.That(preview.Name, Is.EqualTo("Sol"));
            Assert.That(preview.Map.Select(e => e.Name), Is.EquivalentTo(new[] { "Sol", "Jump A" }));
            Assert.That(preview.Map.Single(e => e.IsJumpPoint).Name, Is.EqualTo("Jump A"));
            Assert.That(preview.Stars.Single().Name, Is.EqualTo("Sol"));
            Assert.That(model.ToPreview("nowhere"), Is.Null);
        }

        // ----- prompt and log text -----

        [Test]
        public void The_player_prompt_names_the_kind_and_what_it_means()
        {
            SmVoteStatus Vote(SmActionKind kind) => new(Guid.NewGuid(), SmVoteState.Open, kind, SmRequesterRole.Host, SmConsentMode.Percent, 75, 3, 2, 0, 0, 3, T0.AddSeconds(60), T0, CanVote: true);
            var timer = new SmVoteTimer();
            var observe = SmPromptModel.Prompt(Vote(SmActionKind.Observe), timer, T0)!;
            Assert.That(observe.Title, Does.Contain("Observe"));
            Assert.That(observe.Detail, Does.Contain("keeps running").And.Contain("read-only").And.Contain("A yes stays yes"));
            var reveal = SmPromptModel.Prompt(Vote(SmActionKind.Reveal), timer, T0)!;
            Assert.That(reveal.Title, Does.Contain("Reveal"));
            Assert.That(reveal.Detail, Does.Contain("paused"));
            var edit = SmPromptModel.Prompt(Vote(SmActionKind.Edit), timer, T0)!;
            Assert.That(edit.Title, Does.Contain("Edit"));
            Assert.That(edit.Detail, Does.Contain("change the game").And.Contain("paused"));
            Assert.That(SmPromptModel.Result(Vote(SmActionKind.Observe) with { State = SmVoteState.Approved, Approvals = 2 }), Does.Contain("Observe"));
            var prompt = HostAdminMapping.ToPrompt(Vote(SmActionKind.Observe));
            Assert.That(prompt!.AccessKind, Is.EqualTo("Observe"));
        }

        [TestCase(SmLogKind.ObserveEntered, null, "Host", "ObserveEntered")]
        [TestCase(SmLogKind.ObserveLeft, null, "Host", "ObserveLeft")]
        [TestCase(SmLogKind.Edited, SmEditKind.AdjustFunds, "Host", "Edited AdjustFunds")]
        [TestCase(SmLogKind.Edited, SmEditKind.AddColonyCargo, "Host", "Edited AddColonyCargo")]
        public void New_log_kinds_show_who_and_what_kind_only(SmLogKind kind, SmEditKind? edit, string who, string action)
        {
            var api = new ApiSmLogEntry { Sequence = 1, RealUtc = T0, GameDate = T0, Kind = kind, Action = SmActionKind.Observe, Requester = SmRequesterRole.Host, Edit = edit };
            var entry = HostAdminMapping.ToLogEntry(api);
            Assert.That((entry.Who, entry.ActionKind), Is.EqualTo((who, action)));
            Assert.That(typeof(Pulsar4X.Client.Hosting.SmLogEntry).GetProperties().Select(p => p.Name), Is.EquivalentTo(new[] { "Utc", "Who", "ActionKind" }),
                "the client's log line has no name, id, amount or place to show");
            Assert.That(Enum.GetValues<SmLogKind>().Select(k => (int)k), Does.Contain(12).And.Contain(13).And.Contain(14));
        }

        [Test]
        public void A_masked_token_log_line_gives_only_the_slot_id_and_tokens_come_from_the_tokens_file()
        {
            var lines = new[] { "slot faction 46: token abcd***", "listening on 127.0.0.1:4200. Ctrl+C to stop.", "admin channel on 127.0.0.1:5000 (port and token abcd***)" };
            Assert.That(ServerHostLog.TryParseSlot(lines[0], out int id), Is.True);
            Assert.That(id, Is.EqualTo(46));
            var summary = ServerHostLog.Summarize(lines);
            Assert.That(summary.Slots, Is.EqualTo(new[] { 46 }));
            Assert.That(summary.ListeningPort, Is.EqualTo(4200));
            Assert.That(typeof(ServerHostLogSummary).GetProperties().Select(p => p.Name), Has.None.Contain("Token"), "the log summary has no token to read");
            Assert.That(typeof(ServerHostLog).GetMethods().Select(m => m.Name), Has.None.Contain("Token"));
        }
    }
}
