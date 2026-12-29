using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;
using ApiSmLogEntry = Pulsar4X.Api.SmLogEntry;
using SmLogEntry = Pulsar4X.Client.Hosting.SmLogEntry;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>The wiring of the host console and the players' SM prompt to the server's admin channel and SM consent
    /// (contract: /workspace/pulsar4x-team/notes/mp-hosting-contract-20261205.md). Pure pieces only; the real channel is in
    /// <see cref="InClientHostingSmokeTests"/>.</summary>
    [TestFixture]
    public class InClientHostingWiringTests
    {
        private static readonly DateTime T0 = new(2026, 12, 5, 3, 0, 0, DateTimeKind.Utc);

        // ----- admin file path -----

        [Test]
        public void Admin_file_is_recorded_or_derived_from_the_tokens_file()
        {
            var record = new HostedServerRecord { Pid = 1, Port = 4200, TokensPath = "/h/save.tokens.json" };
            Assert.That(record.AdminFile, Is.EqualTo("/h/save.tokens.admin.json"));
            Assert.That((record with { AdminFilePath = "/x/a.json" }).AdminFile, Is.EqualTo("/x/a.json"));
            Assert.That(HostedServerRecord.DefaultAdminFile("/h/t.json"), Is.EqualTo("/h/t.admin.json"));
        }

        [Test]
        public void Old_records_without_an_admin_file_still_load_and_new_ones_round_trip()
        {
            string dir = Path.Combine(Path.GetTempPath(), "p4x-wire-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new HostedServerRecordStore(Path.Combine(dir, "running-server.json"));
                File.WriteAllText(store.Path, "{\"Pid\":42,\"Port\":4200,\"Bind\":\"0.0.0.0\",\"SavePath\":\"/s.sav\",\"TokensPath\":\"/h/s.tokens.json\","
                    + "\"PlayerName\":\"Jon\",\"AutoJoin\":true,\"StartedUtc\":\"2026-12-05T03:00:00Z\"}");
                var old = store.Load();
                Assert.That(old, Is.Not.Null);
                Assert.That(old!.AdminFilePath, Is.Null);
                Assert.That(old.AdminFile, Is.EqualTo("/h/s.tokens.admin.json"));

                var fresh = old with { AdminFilePath = "/h/custom.admin.json" };
                store.Save(fresh);
                Assert.That(store.Load()!.AdminFile, Is.EqualTo("/h/custom.admin.json"));
                Assert.That(File.ReadAllText(store.Path), Does.Not.Contain("\"AdminFile\""), "the derived property is not stored");
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        // ----- command line -----

        private static HostLaunch Launch(HostSettings s, string? admin = null)
            => new("/saves/a.sav", "/mods", "/h/a.tokens.json", "/h/server.log", s, admin);

        [TestCase(SmConsentThresholdKind.None, 0, "none")]
        [TestCase(SmConsentThresholdKind.All, 0, "all")]
        [TestCase(SmConsentThresholdKind.Percent, 60, "60%")]
        public void Sm_consent_flag_formats_the_way_the_server_parses_it(SmConsentThresholdKind kind, int percent, string expected)
        {
            var threshold = new SmConsentThreshold(kind, percent);
            Assert.That(HostSettings.FormatSmConsent(threshold), Is.EqualTo(expected));
            var args = ServerHostCommand.BuildArguments(Launch(new HostSettings { SmConsent = threshold, SmTimeoutSeconds = 90 }));
            int i = args.ToList().IndexOf("--sm-consent");
            Assert.That(args[i + 1], Is.EqualTo(expected));
            Assert.That(args[args.ToList().IndexOf("--sm-timeout") + 1], Is.EqualTo("90"));
            // The server's own parser accepts what we send.
            Assert.That(new SmConsentPolicy().TryWithThreshold(expected, out var policy), Is.True);
            Assert.That((int)policy.Mode, Is.EqualTo((int)kind));
        }

        [Test]
        [TestCase(0, "0")]
        [TestCase(5, "5s")]
        [TestCase(30 * 60, "30m")]
        [TestCase(3600, "1h")]
        [TestCase(3600 + 30 * 60, "1h30m")]
        [TestCase(90, "1m30s")]
        [TestCase(86400, "1d")]
        [TestCase(7 * 86400, "7d")]
        public void Empty_wait_formats_as_the_server_parses_it(int seconds, string expected)
        {
            Assert.That(HostSettings.FormatEmptyWait(seconds), Is.EqualTo(expected));
            Assert.That(HostSettings.TryParseEmptyWait(expected, out int back), Is.True);
            Assert.That(back, Is.EqualTo(seconds));
            Assert.That(new SmConsentPolicy().TryWithEmptyWait(expected, out var policy), Is.True);
            Assert.That(policy.EmptyServerWaitSeconds, Is.EqualTo(seconds));
            if (seconds == 90)
            {
                Assert.That(HostSettings.TryParseEmptyWait("90s", out int alt), Is.True);
                Assert.That(alt, Is.EqualTo(90));
            }
        }

        [Test]
        public void Empty_wait_flag_is_passed_and_rejected_when_not_a_duration()
        {
            var args = ServerHostCommand.BuildArguments(Launch(new HostSettings { EmptyServerWaitSeconds = 5 })).ToList();
            Assert.That(args[args.IndexOf("--sm-empty-wait") + 1], Is.EqualTo("5s"));
            var draft = new HostSettingsDraft { EmptyServerWaitText = "nope" };
            Assert.That(draft.TryBuild(null, out var errors), Is.Null);
            Assert.That(errors, Has.Some.Contains("empty-server"));
            Assert.That(HostSettings.TryParseEmptyWait("", out _), Is.False);
            Assert.That(HostSettings.DescribeEmptyWait(0), Is.EqualTo("no wait"));
            Assert.That(HostSettings.DescribeEmptyWait(3600), Is.EqualTo("1 hour"));
        }

                public void Keeping_the_saves_policy_leaves_out_consent_timeout_and_empty_wait_but_always_passes_the_admin_file()
        {
            var args = ServerHostCommand.BuildArguments(Launch(new HostSettings { SmConsent = null, SmTimeoutSeconds = null, EmptyServerWaitSeconds = null }, admin: "/h/custom.admin.json")).ToList();
            Assert.That(args, Does.Not.Contain("--sm-consent"));
            Assert.That(args, Does.Not.Contain("--sm-timeout"));
            Assert.That(args, Does.Not.Contain("--sm-empty-wait"));
            Assert.That(args[args.IndexOf("--admin-file") + 1], Is.EqualTo("/h/custom.admin.json"));
        }

        [Test]
        public void Sm_settings_are_validated()
        {
            Assert.That(new HostSettings { SmConsent = new(SmConsentThresholdKind.Percent, 0) }.Validate(), Has.Some.Contains("1 and 100"));
            Assert.That(new HostSettings { SmConsent = new(SmConsentThresholdKind.Percent, 101) }.Validate(), Has.Some.Contains("1 and 100"));
            Assert.That(new HostSettings { SmConsent = new(SmConsentThresholdKind.Percent, 100) }.Validate(), Is.Empty);
            Assert.That(new HostSettings { SmConsent = new(SmConsentThresholdKind.Percent, 1) }.Validate(), Is.Empty);
            Assert.That(new HostSettings { SmTimeoutSeconds = 9 }.Validate(), Has.Some.Contains("timeout"));
            Assert.That(new HostSettings { SmTimeoutSeconds = 601 }.Validate(), Has.Some.Contains("timeout"));
            Assert.That(new HostSettings { SmTimeoutSeconds = 600 }.Validate(), Is.Empty);
            Assert.That(new HostSettings { SmTimeoutSeconds = null }.Validate(), Is.Empty, "omitted timeout is the server default");
            Assert.That(new HostSettings().SmTimeoutSeconds, Is.EqualTo(60));
            Assert.That(new HostSettings().EmptyServerWaitSeconds, Is.EqualTo(3600));
            Assert.That(new HostSettings().SmConsent!.Percent, Is.EqualTo(75));
            Assert.That(new HostSettings { EmptyServerWaitSeconds = -1 }.Validate(), Has.Some.Contains("empty-server"));
            Assert.That(new HostSettings { EmptyServerWaitSeconds = 7 * 24 * 3600 + 1 }.Validate(), Has.Some.Contains("empty-server"));
            Assert.That(new HostSettings { EmptyServerWaitSeconds = 0 }.Validate(), Is.Empty);
            Assert.That(new HostSettings { EmptyServerWaitSeconds = 7 * 24 * 3600 }.Validate(), Is.Empty);
        }

        [Test]
        public void Draft_maps_each_choice_and_reports_a_bad_percent()
        {
            var draft = new HostSettingsDraft { SmChoice = SmConsentChoice.Percent, SmPercent = 75, SmTimeoutSeconds = 30 };
            var built = draft.TryBuild(null, out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(built!.SmConsent!.Kind, Is.EqualTo(SmConsentThresholdKind.Percent));
            Assert.That(built.SmConsent.Percent, Is.EqualTo(75));
            Assert.That(built.SmTimeoutSeconds, Is.EqualTo(30));
            Assert.That(built.EmptyServerWaitSeconds, Is.EqualTo(3600));

            draft.SmPercent = 0;
            Assert.That(draft.TryBuild(null, out errors), Is.Null);
            Assert.That(errors, Has.Some.Contains("1 and 100"));

            draft.SmChoice = SmConsentChoice.All;
            Assert.That(draft.TryBuild(null, out _)!.SmConsent!.Kind, Is.EqualTo(SmConsentThresholdKind.All));
            draft.SmChoice = SmConsentChoice.FromSave;
            var kept = draft.TryBuild(null, out _)!;
            Assert.That(kept.SmConsent, Is.Null);
            Assert.That(kept.SmTimeoutSeconds, Is.Null);
            Assert.That(kept.EmptyServerWaitSeconds, Is.Null);

            var fresh = new HostSettingsDraft();
            Assert.That(fresh.SmChoice, Is.EqualTo(SmConsentChoice.Percent));
            Assert.That(fresh.SmPercent, Is.EqualTo(75));
            Assert.That(fresh.EmptyServerWaitText, Is.EqualTo("1h"));
            Assert.That(fresh.TryBuild(null, out _)!.SmConsent, Is.EqualTo(new SmConsentThreshold(SmConsentThresholdKind.Percent, 75)));
        }

        // ----- mapping onto the server's types -----

        [Test]
        public void Clock_and_request_map_one_to_one()
        {
            var clock = HostAdminMapping.ToClock(new AdminClock(true, T0, TimeSpan.FromHours(6), true));
            Assert.That(clock, Is.EqualTo(new HostClockStatus(true, T0, TimeSpan.FromHours(6), true)));
            foreach (HostClockAction a in Enum.GetValues<HostClockAction>())
                Assert.That(HostAdminMapping.ToRequest(new HostClockRequest(a, TimeSpan.FromDays(1))).Action.ToString(), Is.EqualTo(a.ToString()));
            Assert.That(HostAdminMapping.ToRequest(new HostClockRequest(HostClockAction.SetStep, TimeSpan.FromHours(1))).Step, Is.EqualTo(TimeSpan.FromHours(1)));
        }

        [Test]
        public void Threshold_and_policy_round_trip_in_both_directions()
        {
            foreach (var policy in new[] { SmConsentPolicy.NoVote(), SmConsentPolicy.Everyone(), SmConsentPolicy.PercentOf(60) with { TimeoutSeconds = 45 } })
            {
                var t = HostAdminMapping.ToThreshold(policy);
                Assert.That(t.Kind.ToString(), Is.EqualTo(policy.Mode.ToString()));
                Assert.That(t.TimeoutSeconds, Is.EqualTo(policy.TimeoutSeconds));
                var back = HostAdminMapping.ToPolicy(t, policy);
                Assert.That(back.Mode, Is.EqualTo(policy.Mode));
                Assert.That(back.TimeoutSeconds, Is.EqualTo(policy.TimeoutSeconds));
                Assert.That(back.Validate(), Is.Null);
                if (policy.Mode == SmConsentMode.Percent) Assert.That(back.Percent, Is.EqualTo(60));
            }
            Assert.That(HostAdminMapping.ToPolicy(new SmConsentThreshold(SmConsentThresholdKind.Percent, 101)).Validate(), Is.Not.Null);
            Assert.That(new SmConsentThreshold(SmConsentThresholdKind.Percent, 60).Describe(), Does.Contain("60%"));
        }

        [Test]
        public void Outcomes_map_and_unanswered_requests_fail_softly()
        {
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.Approved), Is.EqualTo(SmConsentOutcome.Approved));
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.ApprovedEmptyServer), Is.EqualTo(SmConsentOutcome.Approved), "granted");
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.Declined), Is.EqualTo(SmConsentOutcome.Declined));
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.TimedOut), Is.EqualTo(SmConsentOutcome.TimedOut));
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.Cancelled), Is.EqualTo(SmConsentOutcome.Cancelled));
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.Pending), Is.EqualTo(SmConsentOutcome.Pending));
            Assert.That(HostAdminMapping.ToOutcome(SmAccessOutcome.Failed), Is.EqualTo(SmConsentOutcome.Failed));
            Assert.That(HostAdminMapping.ToAccessResult((AdminSmRequestResult?)null).Outcome, Is.EqualTo(SmConsentOutcome.Failed));
            Assert.That(HostAdminMapping.ToAccessResult((SmVoteStatus?)null), Is.Null);
            var already = HostAdminMapping.ToAccessResult(new AdminSmRequestResult(false, "An SM vote is already open.", null, SmAccessOutcome.Failed));
            Assert.That(already.Outcome, Is.EqualTo(SmConsentOutcome.Failed), "Failed is not a decline");
            Assert.That(already.Reason, Does.Contain("already open"));
            var empty = HostAdminMapping.ToAccessResult(new AdminSmRequestResult(true, null, null, SmAccessOutcome.ApprovedEmptyServer));
            Assert.That((empty.Outcome, empty.EmptyServer), Is.EqualTo((SmConsentOutcome.Approved, true)));
            var cooled = HostAdminMapping.ToAccessResult(new AdminSmRequestResult(false,
                "The players were just asked. You can ask again in 120 s.", null, SmAccessOutcome.Failed, RetryAfterSeconds: 120));
            Assert.That((cooled.Outcome, cooled.RetryAfterSeconds, cooled.Reason),
                Is.EqualTo((SmConsentOutcome.Failed, 120, "The players were just asked. You can ask again in 120 s.")));
            Assert.That(HostAdminMapping.ToResult(null).Success, Is.False);
            Assert.That(HostAdminMapping.ToResult(new AdminResult(true)).Success, Is.True);
            // Getters may still be null; result methods return TimedOut / ConnectionLost instead.
            Assert.That(HostAdminMapping.ToSave(null).Unreachable, Is.True, "a leftover null (getter) is unreachable");
            var timedOut = HostAdminMapping.ToSave(new AdminSaveResult(false, null, "still saving", TimedOut: true));
            Assert.That(timedOut.TimedOut, Is.True);
            Assert.That(timedOut.Unreachable, Is.False, "a timeout is not a dead channel");
            var lost = HostAdminMapping.ToSave(new AdminSaveResult(false, null, "dropped", ConnectionLost: true));
            Assert.That((lost.ConnectionLost, lost.Unreachable, lost.TimedOut), Is.EqualTo((true, true, false)));
            var failed = HostAdminMapping.ToSave(new AdminSaveResult(false, null, "disk full"));
            Assert.That((failed.Success, failed.Unreachable, failed.TimedOut, failed.Reason), Is.EqualTo((false, false, false, "disk full")));
        }

        [Test]
        public void Log_entries_show_who_and_action_kind_only()
        {
            var entry = new ApiSmLogEntry { Sequence = 3, RealUtc = T0, Kind = SmLogKind.Voted, Action = SmActionKind.Reveal, Vote = SmVoteChoice.Decline };
            Assert.That(entry.ActionKind, Is.EqualTo("Voted Decline"), "a legacy ActionKind may still carry the choice");
            var mapped = HostAdminMapping.ToLogEntry(entry);
            Assert.That(mapped, Is.EqualTo(new SmLogEntry(T0, "A player", "Voted")),
                "the player-visible log is always the plain 'Voted' form, with no choice");
            Assert.That(mapped.Who + " " + mapped.ActionKind, Is.EqualTo("A player Voted"));
            var fresh = HostAdminMapping.ToLogEntry(new ApiSmLogEntry { Sequence = 4, RealUtc = T0, Kind = SmLogKind.Voted, Action = SmActionKind.Reveal });
            Assert.That((fresh.Who, fresh.ActionKind), Is.EqualTo(("A player", "Voted")));
            var approve = HostAdminMapping.ToLogEntry(new ApiSmLogEntry { Sequence = 5, RealUtc = T0, Kind = SmLogKind.Voted, Action = SmActionKind.Reveal, Vote = SmVoteChoice.Approve });
            Assert.That((approve.Who, approve.ActionKind), Is.EqualTo(("A player", "Voted")), "Approve is also stripped");
            var requested = HostAdminMapping.ToLogEntry(new ApiSmLogEntry { Kind = SmLogKind.Requested, Action = SmActionKind.Reveal, RealUtc = T0 });
            Assert.That((requested.Who, requested.ActionKind), Is.EqualTo(("Host", "Requested Reveal")));
            // The seam type has nowhere to put a name or a place.
            Assert.That(typeof(SmLogEntry).GetProperties().Select(p => p.Name), Is.EquivalentTo(new[] { "Utc", "Who", "ActionKind" }));
            Assert.That(HostAdminMapping.ToLog(null), Is.Empty);
            Assert.That(HostAdminMapping.ToLog(new AdminSmLog(new[] { entry })), Has.Count.EqualTo(1));
            Assert.That(HostAdminMapping.ToLog(new AdminSmLog(new[] { entry })).Single().ActionKind, Is.EqualTo("Voted"));
        }

        [Test]
        public void Handoff_must_be_this_servers_and_this_version()
        {
            var record = new HostedServerRecord { Pid = 4242, Port = 4200 };
            var good = new AdminHandoff(1, "127.0.0.1", 40211, "tok", 4242, 4200);
            Assert.That(HostAdminMapping.HandoffMatches(good, record), Is.True);
            Assert.That(HostAdminMapping.HandoffMatches(good with { ProcessId = 1 }, record), Is.False, "stale file from another run");
            Assert.That(HostAdminMapping.HandoffMatches(good with { Version = 2 }, record), Is.False);
            Assert.That(HostAdminMapping.HandoffMatches(good with { Token = "" }, record), Is.False);
            Assert.That(HostAdminMapping.HandoffMatches(good with { Port = 0 }, record), Is.False);
            Assert.That(HostAdminMapping.HandoffMatches(good with { Address = "10.0.0.5" }, record), Is.False, "loopback only");
            Assert.That(HostAdminMapping.HandoffMatches(null, record), Is.False);
        }

        [Test]
        public void Channel_without_a_handoff_file_is_not_supported_and_says_why()
        {
            string dir = Path.Combine(Path.GetTempPath(), "p4x-wire-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                // Stand-in for a still-running server: this testhost pid plus the start time a real Start() records.
                // The test does not spawn Server.Host. Without ProcessStartUtc, IsSameProcess does not treat testhost
                // as ours, and the channel would report "The server process has exited." instead of the handoff reasons.
                var (alive, start) = ServerProcessManager.Probe(Environment.ProcessId);
                Assert.That(alive, Is.True);
                Assert.That(start, Is.Not.Null);
                var record = new HostedServerRecord
                {
                    Pid = Environment.ProcessId,
                    ProcessStartUtc = start,
                    Port = 4200,
                    TokensPath = Path.Combine(dir, "t.json"),
                };
                using var channel = new AdminChannelHostChannel(record);
                Assert.That(SpinWait.SpinUntil(() => channel.UnsupportedReason.Contains("handoff"), 5000), Is.True, channel.UnsupportedReason);
                Assert.That(channel.IsSupported, Is.False);
                Assert.That(channel.ShutdownAsync().Result.Unreachable, Is.True);
                Assert.That(channel.ControlClockAsync(new HostClockRequest(HostClockAction.Pause)).Result.Success, Is.False);

                // A handoff from another process is refused, not trusted.
                File.WriteAllText(record.AdminFile, JsonSerializer.Serialize(new AdminHandoff(1, "127.0.0.1", 1, "tok", Environment.ProcessId + 1, 4200)));
                Assert.That(SpinWait.SpinUntil(() => channel.UnsupportedReason.Contains("another server run"), 5000), Is.True, channel.UnsupportedReason);
                Assert.That(channel.IsSupported, Is.False);
            }
            finally { Directory.Delete(dir, recursive: true); }
        }

        // ----- stop server -----

        [Test]
        public void Stop_uses_shutdown_and_kills_only_when_there_is_no_admin_channel_or_the_process_hangs_after_a_save()
        {
            Assert.That(HostStopPlan.Decide(new HostSaveResult(true, "/s.sav", null), processAlive: true), Is.EqualTo(HostStopStep.WaitForExit));
            Assert.That(HostStopPlan.Decide(HostSaveResult.NotReachable("no admin"), processAlive: true), Is.EqualTo(HostStopStep.KillFallback));
            Assert.That(HostStopPlan.Decide(HostSaveResult.NotReachable("no admin"), processAlive: false), Is.EqualTo(HostStopStep.ProcessGone));
            Assert.That(HostStopPlan.Decide(new HostSaveResult(false, null, "disk full"), processAlive: true), Is.EqualTo(HostStopStep.SaveFailedKeepRunning),
                "a failed save must not be followed by a kill");
            Assert.That(HostStopPlan.Decide(HostSaveResult.TimedOutResult("still saving"), processAlive: true), Is.EqualTo(HostStopStep.StillSaving),
                "a timeout is not dead");
            Assert.That(HostStopPlan.Decide(HostSaveResult.TimedOutResult("still saving"), processAlive: false), Is.EqualTo(HostStopStep.ProcessGone));
            Assert.That(HostStopPlan.Decide(HostSaveResult.ConnectionLostResult("dropped"), processAlive: true), Is.EqualTo(HostStopStep.ConnectionLostStillRunning));
            Assert.That(HostStopPlan.Decide(HostSaveResult.ConnectionLostResult("dropped"), processAlive: false), Is.EqualTo(HostStopStep.ProcessGone));
        }

        [Test]
        public void Stop_text_matches_what_will_happen()
        {
            Assert.That(HostStopPlan.Warning(true, "a.sav"), Does.Contain("saves the game to a.sav first"));
            var unixWarning = HostStopPlan.Warning(false, "a.sav", force: false, windows: false);
            Assert.That(unixWarning, Does.Contain("asked to stop").And.Contain("should save"));
            Assert.That(unixWarning, Does.Not.Contain("is lost"), "play-is-lost is not the Unix no-admin Stop");
            var windowsWarning = HostStopPlan.Warning(false, "a.sav", force: false, windows: true);
            Assert.That(windowsWarning, Does.Contain("killed").And.Contain("lost"), "Windows has no SIGTERM-save path");
            var forceWarning = HostStopPlan.Warning(true, "a.sav", force: true, windows: false);
            Assert.That(forceWarning, Does.Contain("without saving").And.Contain("lost"));

            var saved = new HostSaveResult(true, "/saves/a.sav", null);
            Assert.That(HostStopPlan.Message(HostStopStep.WaitForExit, saved, "a.sav", exited: true, killed: false), Does.Contain("saved to a.sav"));
            Assert.That(HostStopPlan.Message(HostStopStep.WaitForExit, saved, "a.sav", exited: true, killed: true), Does.Contain("did not exit by itself"));
            var unreachable = HostSaveResult.NotReachable("x");
            Assert.That(HostStopPlan.Message(HostStopStep.KillFallback, unreachable, "a.sav", exited: true, killed: false),
                Does.Contain("asked to stop and has exited").And.Not.Contain("lost"));
            Assert.That(HostStopPlan.Message(HostStopStep.KillFallback, unreachable, "a.sav", exited: true, killed: true, windows: false),
                Does.Contain("did not exit in time").And.Contain("may be lost"));
            Assert.That(HostStopPlan.Message(HostStopStep.KillFallback, unreachable, "a.sav", exited: true, killed: true, windows: true),
                Does.Contain("killed without saving").And.Contain("is lost"));
            var failed = HostStopPlan.Message(HostStopStep.SaveFailedKeepRunning, new HostSaveResult(false, null, "disk full"), "a.sav", false, false);
            Assert.That(failed, Does.Contain("disk full").And.Contain("still running").And.Contain("Stop without saving"));
            Assert.That(HostStopPlan.Message(HostStopStep.StillSaving, HostSaveResult.TimedOutResult("x"), "a.sav", false, false),
                Does.Contain("may still be saving").And.Contain("was not stopped"));
            Assert.That(HostStopPlan.Message(HostStopStep.ConnectionLostStillRunning, HostSaveResult.ConnectionLostResult("x"), "a.sav", false, false),
                Does.Contain("still running").And.Contain("was not stopped"));
            Assert.That(HostStopPlan.SavingMessage(), Is.EqualTo("Saving..."));
            Assert.That(HostStopStatus.Saving().InProgress, Is.True);
            Assert.That(HostStopStatus.Stopping.InProgress, Is.True);
            Assert.That(HostStopStatus.Failed("x", true).CanForce, Is.True);
        }


        [Test]
        public void No_admin_stop_is_term_then_wait_then_kill_only_on_timeout_or_force()
        {
            Assert.That(HostStopSignals.Plan(force: false, windows: false),
                Is.EqualTo(new[] { HostStopSignalAction.Term, HostStopSignalAction.WaitGrace, HostStopSignalAction.Kill }));
            Assert.That(HostStopSignals.Plan(force: true, windows: false), Is.EqualTo(new[] { HostStopSignalAction.Kill }));
            Assert.That(HostStopSignals.Plan(force: false, windows: true), Is.EqualTo(new[] { HostStopSignalAction.Kill }));
            Assert.That(HostStopSignals.Plan(force: true, windows: true), Is.EqualTo(new[] { HostStopSignalAction.Kill }));
        }

        [Test]
        public void Unix_fallback_sends_term_waits_and_skips_kill_when_the_process_exits()
        {
            var signals = new List<int>();
            bool ours = true;
            var now = new DateTime(2026, 12, 5, 4, 0, 0, DateTimeKind.Utc);
            var result = HostStopSignals.Run(
                HostStopSignals.Plan(force: false, windows: false),
                () => ours,
                sig => { signals.Add(sig); if (sig == HostStopSignals.SigTerm) ours = false; return true; },
                () => now,
                slice => now += slice);
            Assert.That(signals, Is.EqualTo(new[] { HostStopSignals.SigTerm }), "no Kill once TERM has taken the process down");
            Assert.That((result.Exited, result.Killed, result.Error), Is.EqualTo((true, false, (string?)null)));
        }

        [Test]
        public void Unix_fallback_kills_only_after_the_grace_if_term_is_not_enough()
        {
            var signals = new List<int>();
            var waits = new List<TimeSpan>();
            var now = new DateTime(2026, 12, 5, 4, 0, 0, DateTimeKind.Utc);
            var start = now;
            var result = HostStopSignals.Run(
                HostStopSignals.Plan(force: false, windows: false),
                () => true,
                sig => { signals.Add(sig); return true; },
                () => now,
                slice => { waits.Add(slice); now += slice; });
            Assert.That(signals, Is.EqualTo(new[] { HostStopSignals.SigTerm, HostStopSignals.SigKill }));
            Assert.That(now - start, Is.EqualTo(HostStopPlan.ExitGrace), "Kill only once the grace has passed");
            Assert.That(waits, Is.Not.Empty);
            Assert.That((result.Exited, result.Killed), Is.EqualTo((false, true)), "the hook left the process 'running'; Kill was still sent");
        }

        [Test]
        public void Force_and_windows_kill_immediately_and_never_send_term()
        {
            foreach (var plan in new[] { HostStopSignals.Plan(true, false), HostStopSignals.Plan(false, true) })
            {
                var signals = new List<int>();
                bool ours = true;
                var result = HostStopSignals.Run(plan, () => ours, sig => { signals.Add(sig); ours = false; return true; },
                    () => DateTime.UtcNow, _ => Assert.Fail("no wait on a Kill-only plan"));
                Assert.That(signals, Is.EqualTo(new[] { HostStopSignals.SigKill }));
                Assert.That(result.Killed, Is.True);
            }
        }

        [Test]
        public void A_reused_pid_is_never_signalled()
        {
            var signals = new List<int>();
            var result = HostStopSignals.Run(
                HostStopSignals.Plan(force: false, windows: false),
                () => false,
                sig => { signals.Add(sig); return true; },
                () => DateTime.UtcNow,
                _ => Assert.Fail("no wait when the pid is not ours"));
            Assert.That(signals, Is.Empty);
            Assert.That((result.Exited, result.Killed), Is.EqualTo((true, false)));
        }

        [Test]
        public void Lobby_names_are_shown_without_control_characters()
        {
            Assert.That(HostDisplayText.Safe("Alice\u0007\nInjected"), Is.EqualTo("AliceInjected"));
            Assert.That(HostDisplayText.Safe("Tab\there"), Is.EqualTo("Tabhere"));
            Assert.That(HostDisplayText.Safe("Café"), Is.EqualTo("Café"), "letters and marks stay");
            Assert.That(HostDisplayText.Safe("Alice\u202EInjected"), Is.EqualTo("AliceInjected"), "bidi overrides are stripped");
            Assert.That(HostDisplayText.Safe("Zero\u200Bwidth\u200E"), Is.EqualTo("Zerowidth"), "zero-width marks and LTR marks are stripped");
            Assert.That(HostDisplayText.Safe(""), Is.EqualTo(""));
            Assert.That(HostDisplayText.Safe(null), Is.EqualTo(""));
            Assert.That(HostDisplayText.Safe("plain"), Is.EqualTo("plain"));
            var record = new HostedServerRecord { Pid = 1, Port = 4200, HostFactionId = 3, StartedUtc = T0 };
            var lobby = new Pulsar4X.Api.Net.LobbyInfo("G", new[]
            {
                new Pulsar4X.Api.Net.LobbySlot(3, "Blue\nEmpire", true, "Alice\u0007\nInjected"),
            });
            var view = HostConsoleModel.Build(record, true, lobby, T0, new Dictionary<int, string> { [3] = "t" },
                Array.Empty<System.Net.IPAddress>(), null, new FakeHostAdmin(), T0);
            Assert.That(view.Slots.Single().Name, Is.EqualTo("BlueEmpire"));
            Assert.That(view.Slots.Single().PlayerName, Is.EqualTo("AliceInjected"));
        }

        // ----- clock -----

        [Test]
        public void Clock_snapshot_goes_stale_and_steps_pick_the_nearest_option()
        {
            var snap = new HostAdminSnapshot(new HostClockStatus(true, T0, TimeSpan.FromHours(1), false), null, Array.Empty<SmLogEntry>(), T0);
            Assert.That(snap.ClockIsStale(T0.AddSeconds(3)), Is.False);
            Assert.That(snap.ClockIsStale(T0.AddSeconds(30)), Is.True);
            Assert.That(HostAdminSnapshot.Empty.ClockIsStale(T0), Is.True);
            Assert.That(HostClockSteps.Nearest(TimeSpan.FromHours(1)), Is.EqualTo(2));
            Assert.That(HostClockSteps.Nearest(TimeSpan.FromDays(4)), Is.EqualTo(5));
            Assert.That(HostClockSteps.Describe(TimeSpan.FromDays(2)), Is.EqualTo("2 day(s)"));
            Assert.That(HostClockSteps.Describe(TimeSpan.FromMinutes(5)), Is.EqualTo("5 minute(s)"));
        }

        [Test]
        public void Console_view_carries_fresh_clock_threshold_log_and_player_names()
        {
            var record = new HostedServerRecord { Pid = 1, Port = 4200, Bind = "0.0.0.0", HostFactionId = 3, StartedUtc = T0.AddMinutes(-1) };
            var lobby = new LobbyInfo("G", new[] { new LobbySlot(3, "Blue", true, "Jon"), new LobbySlot(5, "Red", false) });
            var log = new[] { new SmLogEntry(T0, "Host", "Requested Reveal") };
            var snap = new HostAdminSnapshot(new HostClockStatus(false, T0, TimeSpan.FromHours(1), false),
                new SmConsentThreshold(SmConsentThresholdKind.All), log, T0);
            var view = HostConsoleModel.Build(record, true, lobby, T0, new Dictionary<int, string> { [3] = "t" }, Array.Empty<IPAddress>(), null,
                new FakeHostAdmin(), T0.AddSeconds(2), snap);
            Assert.That(view.Clock!.Running, Is.False);
            Assert.That(view.SmThreshold!.Kind, Is.EqualTo(SmConsentThresholdKind.All));
            Assert.That(view.SmLog, Is.EqualTo(log));
            Assert.That(view.Slots[0].PlayerName, Is.EqualTo("Jon"));
            Assert.That(view.Slots[1].PlayerName, Is.Null);

            var stale = HostConsoleModel.Build(record, true, lobby, T0, new Dictionary<int, string>(), Array.Empty<IPAddress>(), null, new FakeHostAdmin(), T0.AddMinutes(5), snap);
            Assert.That(stale.Clock, Is.Null, "an old reading is not shown as live");
        }

        // ----- Reveal: consent, then confirm, then open -----

        [Test]
        public void Reveal_is_disabled_with_the_exact_reason_when_the_client_has_no_sm_view()
        {
            var admin = new FakeHostAdmin();
            var flow = new SmRevealFlow(admin, new UnavailableSmViewOpener());
            var why = flow.DisabledReason(serverRunning: true)!;
            Assert.That(why, Is.EqualTo(UnavailableSmViewOpener.Missing));
            Assert.That(why, Does.Contain("no SM view"));
            var stage = flow.RequestAsync(true, 60, T0).Result;
            Assert.That(stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(admin.Calls, Is.Empty, "players are not asked for consent to something that cannot be shown");
        }

        [Test]
        public void Reveal_asks_then_confirms_then_opens_only_when_approved()
        {
            var admin = new FakeHostAdmin();
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            Assert.That(flow.DisabledReason(true), Is.Null);
            Assert.That(flow.DisabledReason(false), Does.Contain("not running"));

            Assert.That(flow.RequestAsync(true, 60, T0).Result, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            Assert.That(view.Opened, Is.False, "approved is not yet confirmed: nothing is opened");
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal" }));

            Assert.That(flow.ConfirmAsync().Result, Is.True);
            Assert.That(view.Opened, Is.True);
            Assert.That(view.OpenedKind, Is.EqualTo("Reveal"));
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Entered));
            Assert.That(flow.EnteredKind, Is.EqualTo(SmActionKind.Reveal));
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal", "enter" }), "enter first, then the view pulls its snapshot");

            flow.LeaveAsync().Wait();
            Assert.That(view.Opened, Is.False);
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(admin.Calls.Last(), Is.EqualTo("leave"));
        }

        [TestCase(SmConsentOutcome.Declined, "declined")]
        [TestCase(SmConsentOutcome.TimedOut, "timed out")]
        [TestCase(SmConsentOutcome.Cancelled, "cancelled")]
        public void Reveal_stays_closed_unless_approved(SmConsentOutcome outcome, string text)
        {
            var admin = new FakeHostAdmin { SmResult = new SmAccessResult(outcome) };
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            Assert.That(flow.RequestAsync(true, 60, T0).Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Does.Contain(text));
            Assert.That(flow.ConfirmAsync().Result, Is.False, "no confirm without approval");
            Assert.That(view.Opened, Is.False);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal" }));
        }

        [Test]
        public void Reveal_leaves_again_at_once_when_the_view_cannot_open()
        {
            // Snapshots only work once the server has the session, so the console enters first and opens second. If the view
            // cannot open, it must leave again: the server must not be left holding the clock for a view that never showed.
            var admin = new FakeHostAdmin();
            var view = new FakeSmView(true) { OpenResult = false };
            var flow = new SmRevealFlow(admin, view);
            flow.RequestAsync(true, 60, T0).Wait();
            Assert.That(flow.ConfirmAsync().Result, Is.False);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal", "enter", "leave" }));
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Does.Contain("could not open"));
            Assert.That(view.Opened, Is.False);

            // And when the server refuses the entry, nothing is opened and there is nothing to leave.
            var admin2 = new FakeHostAdmin { EnterResult = HostAdminResult.Fail("No SM access granted.") };
            var view2 = new FakeSmView(true);
            var flow2 = new SmRevealFlow(admin2, view2);
            flow2.RequestAsync(true, 60, T0).Wait();
            Assert.That(flow2.ConfirmAsync().Result, Is.False);
            Assert.That(view2.Opened, Is.False);
            Assert.That(view2.OpenedKind, Is.Null, "the view is never asked to open without an entered session");
            Assert.That(admin2.Calls, Does.Not.Contain("leave"));
            Assert.That(flow2.Message, Does.Contain("No SM access"));
        }

        [Test]
        public void Confirm_does_not_enter_when_the_view_can_no_longer_open()
        {
            // Request is allowed while the opener can open; if it then cannot, Confirm must stop before EnterSm
            // (DisabledReason used to mask this guard). A vote that already passed must not leave the server holding the clock.
            var admin = new FakeHostAdmin();
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            Assert.That(flow.RequestAsync(true, 60, T0).Result, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            view.CanOpen = false;
            Assert.That(flow.ConfirmAsync().Result, Is.False);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal" }), "Enter is not called when CanOpen is now false");
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Is.EqualTo("fake: cannot open"));
            Assert.That(view.Opened, Is.False);
        }

        [Test]
        public void Reveal_request_can_be_cancelled_while_the_vote_is_open()
        {
            var admin = new FakeHostAdmin { PendingVote = new TaskCompletionSource<SmAccessResult>() };
            var flow = new SmRevealFlow(admin, new FakeSmView(true));
            var request = flow.RequestAsync(true, 60, T0);
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Requesting));
            Assert.That(flow.VoteEndsUtc, Is.EqualTo(T0.AddSeconds(60)));
            Assert.That(flow.DisabledReason(true), Does.Contain("in progress"));
            flow.CancelAsync().Wait();
            Assert.That(request.Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal", "cancel" }));
        }

        [Test]
        public void Reveal_follows_the_empty_server_wait_then_approves()
        {
            var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var waiting = new SmVoteStatus(id, SmVoteState.WaitingForPlayers, SmActionKind.Reveal, SmRequesterRole.Host,
                SmConsentMode.Percent, 75, 0, 0, 0, 0, 0, T0.AddSeconds(5), T0);
            var admin = new FakeHostAdmin { SmResult = new SmAccessResult(SmConsentOutcome.Pending, Vote: waiting) };
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            var request = flow.RequestAsync(true, 60, T0);
            Assert.That(SpinWait.SpinUntil(() => flow.Stage == SmRevealStage.WaitingForPlayers, 2000), Is.True, flow.Stage + " " + flow.Message);
            Assert.That(flow.Message, Does.Contain("Waiting for players").And.Contain("passes if nobody connects"));
            Assert.That(view.Opened, Is.False);

            admin.RaiseVote(waiting with { State = SmVoteState.ApprovedEmptyServer, ServerNowUtc = T0.AddSeconds(5) });
            Assert.That(request.Result, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            Assert.That(flow.Message, Does.Contain("nobody connected"));
            Assert.That(view.Opened, Is.False, "still needs the host's confirm");
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal" }));
        }

                public void Reveal_needs_a_connected_admin_channel()
        {
            var flow = new SmRevealFlow(new FakeHostAdmin { IsSupported = false }, new FakeSmView(true));
            Assert.That(flow.DisabledReason(true), Does.Contain("admin channel is not connected"));
        }

        // ----- the players' prompt -----

        private static SmVoteStatus Vote(SmVoteState state = SmVoteState.Open, bool canVote = true, SmVoteChoice? yours = null, int expiresIn = 60,
            int approvals = -1, int declines = 0, int pending = 2, bool? talliesHidden = null)
        {
            bool pendingState = state is SmVoteState.Open or SmVoteState.WaitingForPlayers;
            return new(Guid.Parse("11111111-2222-3333-4444-555555555555"), state, SmActionKind.Reveal, SmRequesterRole.Host,
                SmConsentMode.Percent, 60, Eligible: 3, Needed: 2,
                Approvals: approvals >= 0 ? approvals : (pendingState ? 0 : 1),
                Declines: declines,
                Pending: pendingState ? pending : 0,
                ExpiresUtc: T0.AddSeconds(expiresIn), ServerNowUtc: T0, CanVote: canVote, YourVote: yours,
                TalliesHidden: talliesHidden ?? pendingState);
        }

        [Test]
        public void Prompt_counts_down_on_the_servers_clock_not_the_local_one()
        {
            var timer = new SmVoteTimer();
            var vote = Vote();
            var localNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);   // a wrong local clock
            timer.Observe(vote, localNow);
            Assert.That(SmPromptModel.Prompt(vote, timer, localNow)!.SecondsLeft, Is.EqualTo(60).Within(0.01));
            Assert.That(SmPromptModel.Prompt(vote, timer, localNow.AddSeconds(45))!.SecondsLeft, Is.EqualTo(15).Within(0.01));
            Assert.That(SmPromptModel.Prompt(vote, timer, localNow.AddSeconds(500))!.SecondsLeft, Is.EqualTo(0));

            // A fresh vote re-anchors the countdown.
            var next = vote with { RequestId = Guid.NewGuid(), ServerNowUtc = T0.AddMinutes(5), ExpiresUtc = T0.AddMinutes(5).AddSeconds(30) };
            timer.Observe(next, localNow.AddSeconds(500));
            Assert.That(SmPromptModel.Prompt(next, timer, localNow.AddSeconds(510))!.SecondsLeft, Is.EqualTo(20).Within(0.01));
        }

        [Test]
        public void Prompt_shows_only_to_players_who_can_still_answer()
        {
            var timer = new SmVoteTimer();
            timer.Observe(Vote(), T0);
            var prompt = SmPromptModel.Prompt(Vote(), timer, T0)!;
            Assert.That(prompt.CanAnswer, Is.True);
            Assert.That(prompt.TalliesHidden, Is.True);
            Assert.That((prompt.Approvals, prompt.Needed, prompt.Eligible, prompt.Pending, prompt.AnsweredCount), Is.EqualTo((0, 2, 3, 2, 1)),
                "while pending, Approvals and Declines are 0; N of M is Eligible minus Pending");
            Assert.That(prompt.TallyLine, Is.EqualTo("1 of 3 have answered"));
            Assert.That(prompt.Title, Does.Contain("host").And.Contain("Reveal"));
            Assert.That(prompt.Detail, Does.Contain("without your name"));
            Assert.That(SmPromptModel.Prompt(Vote(canVote: false), timer, T0), Is.Null, "an SM or empty session is never asked");
            var yours = SmPromptModel.Prompt(Vote(yours: SmVoteChoice.Approve), timer, T0)!;
            Assert.That(yours.CanAnswer, Is.False);
            Assert.That(yours.YourVoteLine, Does.Contain("You approved"));
            Assert.That(yours.TallyLine, Is.EqualTo("1 of 3 have answered"), "the player still sees only the answered count, not yes/no tallies");
            Assert.That(SmPromptModel.Prompt(Vote(), timer, T0, locallyAnswered: true)!.Answered, Is.True);
            Assert.That(SmPromptModel.Prompt(Vote(SmVoteState.Approved), timer, T0), Is.Null);
            Assert.That(SmPromptModel.Prompt(null, timer, T0), Is.Null);
        }

        [Test]
        public void Results_and_policy_lines_carry_counts_only()
        {
            Assert.That(SmPromptModel.Result(Vote()), Is.Null);
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.Approved)), Does.Contain("approved").And.Contain("1 of 2"));
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.Refused) with { Declines = 2 }), Does.Contain("refused").And.Contain("2 declined"));
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.TimedOut)), Does.Contain("no answer").And.Contain("a yes stays yes"));
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.Refused) with { Declines = 2 }), Does.Contain("leaving before voting"));
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.ApprovedEmptyServer)), Does.Contain("nobody connected"));
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.WaitingForPlayers)), Is.Null, "not a final state");
            Assert.That(SmPromptModel.Result(Vote(SmVoteState.Cancelled)), Does.Contain("cancelled"));
            Assert.That(SmPromptModel.PolicyLine(SmConsentPolicy.PercentOf(60)), Does.Contain("60%").And.Contain("60 s").And.Contain("1 hour"));
            Assert.That(SmPromptModel.PolicyLine(SmConsentPolicy.NoVote()), Does.Contain("no vote"));
            Assert.That(SmPromptModel.Detail(SmActionKind.Reveal), Does.Contain("A yes stays yes").And.Contain("leaving before voting"));
            var waiting = Vote(SmVoteState.WaitingForPlayers, canVote: false);
            var timer = new SmVoteTimer();
            timer.Observe(waiting, T0);
            Assert.That(SmPromptModel.WaitingLine(waiting, T0, timer), Does.Contain("Waiting for players until").And.Contain("passes if nobody connects"));
            Assert.That(SmPromptModel.Prompt(waiting, timer, T0), Is.Null, "WaitingForPlayers is not a prompt");
        }

        [Test]
        public void Prompt_mapping_matches_the_contract()
        {
            var p = HostAdminMapping.ToPrompt(Vote())!;
            Assert.That(p.RequestId, Is.EqualTo("11111111222233334444555555555555"));
            Assert.That((p.Requester, p.AccessKind), Is.EqualTo(("Host", "Reveal")));
            Assert.That(p.ExpiresUtc, Is.EqualTo(T0.AddSeconds(60)));
            Assert.That(Guid.TryParse(p.RequestId, out _), Is.True, "the id round-trips through RespondAsync");
            Assert.That(HostAdminMapping.ToPrompt(Vote(canVote: false)), Is.Null);
            Assert.That(HostAdminMapping.ToPrompt(Vote(SmVoteState.TimedOut)), Is.Null);
            Assert.That(HostAdminMapping.ToPrompt(null), Is.Null);
        }

        [Test]
        public void Game_client_consent_turns_events_into_prompts_and_log_lines_and_answers_with_a_vote_command()
        {
            var client = new FakeGameClient();
            using var consent = new GameClientSmConsent(client);
            var prompts = new List<SmConsentPrompt>();
            var logs = new List<SmLogEntry>();
            consent.PromptReceived += prompts.Add;
            consent.LogEntryReceived += logs.Add;

            client.Raise(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: Vote()));
            client.Raise(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: Vote(SmVoteState.Approved)));   // a result is not a prompt
            client.Raise(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: Vote(canVote: false)));
            client.Raise(new GameEventEnvelope(GameEventType.SmLog, SmLog: new[]
            {
                new ApiSmLogEntry { Sequence = 1, RealUtc = T0, Kind = SmLogKind.Requested, Action = SmActionKind.Reveal },
                new ApiSmLogEntry { Sequence = 2, RealUtc = T0, Kind = SmLogKind.Voted, Vote = SmVoteChoice.Approve },
            }));
            client.Raise(new GameEventEnvelope(GameEventType.TimeChanged));
            Assert.That(prompts, Has.Count.EqualTo(1));
            Assert.That(logs.Select(l => (l.Who, l.ActionKind)), Is.EqualTo(new[] { ("Host", "Requested Reveal"), ("A player", "Voted") }),
                "A player Voted, with no choice, even when the envelope carried Vote = Approve");

            Assert.That(consent.RespondAsync(prompts[0].RequestId, approve: false).Result, Is.True);
            var sent = (SmConsentVoteCommand)client.Submitted.Single();
            Assert.That((sent.RequestId, sent.Approve, sent.TargetEntityId), Is.EqualTo((Vote().RequestId, false, 0)));
            Assert.That(consent.RespondAsync("not a guid", true).Result, Is.False);

            consent.Dispose();
            client.Raise(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: Vote()));
            Assert.That(prompts, Has.Count.EqualTo(1), "disposed: no more events");
        }


        [Test]
        public void A_pending_vote_shows_how_many_have_answered_not_the_tallies()
        {
            var hidden = Vote(pending: 1, talliesHidden: true); // 3 eligible, 1 pending => 2 have answered
            Assert.That(hidden.Approvals, Is.EqualTo(0));
            Assert.That(SmPromptModel.AnsweredLine(hidden), Is.EqualTo("2 of 3 have answered"));
            var timer = new SmVoteTimer();
            timer.Observe(hidden, T0);
            var prompt = SmPromptModel.Prompt(hidden, timer, T0)!;
            Assert.That(prompt.TallyLine, Is.EqualTo("2 of 3 have answered"));
            Assert.That(prompt.TalliesHidden, Is.True);
            // The decided status carries the real tallies, including a refusal's decline count.
            var decided = hidden with { State = SmVoteState.Approved, TalliesHidden = false, Approvals = 2, Declines = 1, Pending = 0 };
            Assert.That(SmPromptModel.Result(decided), Does.Contain("approved").And.Contain("2 of 2"));
            Assert.That(SmPromptModel.Prompt(decided, timer, T0), Is.Null, "a decided vote is not a prompt");
        }

        [Test]
        public void The_console_flow_carries_the_answered_count_while_the_vote_is_open()
        {
            var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
            var open = Vote();
            var admin = new FakeHostAdmin { SmResult = new SmAccessResult(SmConsentOutcome.Pending, Vote: open) };
            var flow = new SmRevealFlow(admin, new FakeSmView(true));
            var request = flow.RequestAsync(true, 60, T0);
            Assert.That(SpinWait.SpinUntil(() => flow.Stage == SmRevealStage.Requesting && flow.CurrentVote != null, 2000), Is.True, flow.Message);
            Assert.That(SmPromptModel.AnsweredLine(flow.CurrentVote!), Is.EqualTo("1 of 3 have answered"));
            admin.RaiseVote(open with { Pending = 0, ServerNowUtc = T0.AddSeconds(5), TalliesHidden = true });
            Assert.That(SmPromptModel.AnsweredLine(flow.CurrentVote!), Is.EqualTo("3 of 3 have answered"));
            admin.RaiseVote(open with { State = SmVoteState.Approved, Approvals = 2, Pending = 0, TalliesHidden = false, ServerNowUtc = T0.AddSeconds(10) });
            Assert.That(request.Result, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            Assert.That(flow.CurrentVote!.TalliesHidden, Is.False);
            Assert.That(SmPromptModel.Result(flow.CurrentVote), Does.Contain("2 of 2"));
        }

        [Test]
        public void A_cooldown_refusal_shows_the_reason_and_a_live_countdown_and_blocks_a_new_request()
        {
            const string reason = "The players were just asked. You can ask again in 90 s.";
            var admin = new FakeHostAdmin
            {
                SmResult = new SmAccessResult(SmConsentOutcome.Failed, reason, RetryAfterSeconds: 90),
            };
            var flow = new SmRevealFlow(admin, new FakeSmView(true));
            Assert.That(flow.RequestAsync(true, 60, T0, "Reveal").Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Is.EqualTo(reason));
            Assert.That(flow.RetryAtUtc, Is.EqualTo(T0.AddSeconds(90)));
            Assert.That(flow.CooldownSecondsLeft(T0), Is.EqualTo(90));
            Assert.That(flow.CooldownSecondsLeft(T0.AddSeconds(30)), Is.EqualTo(60), "the countdown is live");
            Assert.That(flow.DisabledReason(true, nowUtc: T0.AddSeconds(30)), Is.EqualTo(SmRevealFlow.CooldownMessage(60)));
            Assert.That(flow.DisabledReason(true, nowUtc: T0.AddSeconds(90)), Is.Null, "buttons come back when it elapses");
            Assert.That(flow.RequestAsync(true, 60, T0.AddSeconds(10), "Edit").Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal" }), "a second request is not sent during the cooldown");
        }

        [Test]
        public void A_prompted_refusal_or_timeout_starts_the_two_minute_cooldown_but_an_empty_wait_cancel_does_not()
        {
            var admin = new FakeHostAdmin { SmResult = new SmAccessResult(SmConsentOutcome.Declined) };
            var flow = new SmRevealFlow(admin, new FakeSmView(true));
            Assert.That(flow.RequestAsync(true, 60, T0, "Reveal").Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow.Message, Does.Contain("declined"));
            Assert.That(flow.CooldownSecondsLeft(T0), Is.EqualTo(120));
            Assert.That(flow.DisabledReason(true, nowUtc: T0), Does.Contain("You can ask again in 120 s"));

            var waiting = new SmVoteStatus(Guid.NewGuid(), SmVoteState.WaitingForPlayers, SmActionKind.Reveal, SmRequesterRole.Host,
                SmConsentMode.Percent, 75, 0, 0, 0, 0, 0, T0.AddSeconds(30), T0);
            var waitAdmin = new FakeHostAdmin { SmResult = new SmAccessResult(SmConsentOutcome.Pending, Vote: waiting) };
            var waitFlow = new SmRevealFlow(waitAdmin, new FakeSmView(true));
            var request = waitFlow.RequestAsync(true, 60, T0);
            Assert.That(SpinWait.SpinUntil(() => waitFlow.Stage == SmRevealStage.WaitingForPlayers, 2000), Is.True);
            waitFlow.CancelAsync().Wait();
            Assert.That(request.Result, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(waitFlow.RetryAtUtc, Is.Null, "nobody was asked during the empty-server wait");
            Assert.That(waitFlow.DisabledReason(true, nowUtc: T0), Is.Null);
        }

        [Test]
        public void Enter_timeout_keeps_the_approval_so_the_host_can_retry_without_a_new_vote()
        {
            var admin = new FakeHostAdmin { EnterResult = HostAdminResult.Fail(SmRevealFlow.EnterDidNotStopInTime) };
            var view = new FakeSmView(true);
            var flow = new SmRevealFlow(admin, view);
            flow.RequestAsync(true, 60, T0, "Reveal").Wait();
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.AwaitingConfirm));
            Assert.That(flow.ConfirmAsync().Result, Is.False);
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.AwaitingConfirm), "approval stays; no new vote");
            Assert.That(flow.EnterRetryable, Is.True);
            Assert.That(flow.Message, Is.EqualTo(SmRevealFlow.EnterDidNotStopInTime));
            Assert.That(view.Opened, Is.False);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal", "enter" }));

            admin.EnterResult = HostAdminResult.Ok();
            Assert.That(flow.ConfirmAsync().Result, Is.True);
            Assert.That(flow.Stage, Is.EqualTo(SmRevealStage.Entered));
            Assert.That(flow.EnterRetryable, Is.False);
            Assert.That(admin.Calls, Is.EqualTo(new[] { "request Reveal", "enter", "enter" }), "Retry is a second Enter, not a new request");

            // A different Enter refusal is not retryable: say exactly what happened and go back to Idle.
            var other = new FakeHostAdmin { EnterResult = HostAdminResult.Fail("No SM access granted.") };
            var flow2 = new SmRevealFlow(other, new FakeSmView(true));
            flow2.RequestAsync(true, 60, T0, "Reveal").Wait();
            Assert.That(flow2.ConfirmAsync().Result, Is.False);
            Assert.That(flow2.Stage, Is.EqualTo(SmRevealStage.Idle));
            Assert.That(flow2.EnterRetryable, Is.False);
            Assert.That(flow2.Message, Is.EqualTo("No SM access granted."));
        }

        private sealed class FakeGameClient : IGameClient
        {
            public List<GameCommand> Submitted { get; } = new();
            public PlayerSession Session => default;
            public bool IsConnected => true;
            public IClientGalaxy Galaxy => throw new NotSupportedException();
            public event Action<GameEventEnvelope>? EventReceived;
            public void Raise(GameEventEnvelope e) => EventReceived?.Invoke(e);
            public Task<ConnectResult> ConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task<CommandResult> SubmitCommandAsync(GameCommand command, CancellationToken cancellationToken = default)
            { Submitted.Add(command); return Task.FromResult(CommandResult.Ok("c1")); }
            public TripPreview PreviewMove(int shipId, int bodyId, MoveOrderOptions? options = null) => throw new NotSupportedException();
            public GoodAppraisal AppraiseGood(int colonyId, string cargoId, long quantity = 1) => throw new NotSupportedException();
            public PriceIntelView GetPriceIntel(int colonyId) => throw new NotSupportedException();
            public ProfitHintsView GetProfitHints(int colonyId) => throw new NotSupportedException();
            public ShipMapModel? GetShipModel(int shipId) => null;
            public TransferWindowTable PreviewTransferWindows(string systemId, int? originBodyId = null) => throw new NotSupportedException();
            public DeltaVMapView PreviewDeltaVMap(string systemId) => throw new NotSupportedException();
            public GoodInfoView? GetGoodInfo(string goodId, int? placeId) => throw new NotSupportedException();
            public GroundForcesView GetGroundForces() => throw new NotSupportedException();
            public GroundMarchForecast PreviewMarch(int armyId, int colonyId) => throw new NotSupportedException();
            public GroundDesignStats PreviewGroundDesign(GroundDesignSpec design) => throw new NotSupportedException();
            public GroundKitStats PreviewGroundKit(GroundKitSpec kit) => throw new NotSupportedException();
            public GroundClashView GetGroundClash(int battleId, int clash) => throw new NotSupportedException();
            public GroundInteriorView GetGroundInterior(int colonyId) => throw new NotSupportedException();
            public GroundHitView ReplayGroundHit(int battleId, int clash, int hitEvent) => throw new NotSupportedException();
            public Task SetTimeControlAsync(TimeControlRequest request, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task SetSystemFocusAsync(string? systemId, CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void Update() { }
        }
    }
}
