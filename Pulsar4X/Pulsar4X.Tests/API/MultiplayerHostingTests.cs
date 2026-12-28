using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Extensions;

namespace Pulsar4X.Tests
{
    /// <summary>SM consent: the threshold, the live vote of connected players, timeout and drop as no, and the log.</summary>
    [TestFixture]
    public class SmConsentVoteTests : MultiplayerTestBase
    {
        private ManualTime _time = null!;
        private EngineGameServer Server => _server;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;            // the host faction
            _game.AdditionalHumanFactionIds.Add(_grey);
            _time = new ManualTime();
            Server.Clock = _time;
        }

        private static SmVoteStatus LastVote(List<GameEventEnvelope> events)
        {
            lock (events) return events.Last(e => e.Type == GameEventType.SmConsentVote).SmVote!;
        }

        private static List<SmLogEntry> Log(List<GameEventEnvelope> events)
        {
            lock (events) return events.Where(e => e.Type == GameEventType.SmLog).SelectMany(e => e.SmLog!).ToList();
        }

        [Test]
        public void None_ApprovesAtOnce_WithNoPrompt_AndLogsIt()
        {
            _game.SmConsentPolicy = SmConsentPolicy.NoVote();
            var guest = Join(_grey);
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Success, Is.True, r.Reason);
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.Approved));
            Assert.That(guest.Events.Any(e => e.Type == GameEventType.SmConsentVote), Is.False, "no vote, no prompt");
            Assert.That(Log(guest.Events).Select(l => l.Kind), Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.Approved }));
            Assert.That(Server.AdminEnterSm().Accepted, Is.True);
            Assert.That(Server.AdminLeaveSm().Accepted, Is.True);
            Assert.That(Log(guest.Events).Select(l => l.Kind).TakeLast(2), Is.EqualTo(new[] { SmLogKind.Entered, SmLogKind.Left }));
        }

        [Test]
        public async Task RequestAsync_ResolvesWithTheOutcome()
        {
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            var pending = Server.AdminRequestSmAsync(SmActionKind.Reveal);
            Assert.That(pending.IsCompleted, Is.False, "waits for the vote");
            _time.Advance(TimeSpan.FromSeconds(61));
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.TimedOut));
        }

        [Test]
        public void All_PromptsEachConnectedPlayer_HostCountsAsYes_ThenApprovesOnTheLastYes()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();

            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.Open));
            var prompt = LastVote(guest.Events);
            Assert.That(prompt.CanVote, Is.True);
            Assert.That(prompt.AccessKind, Is.EqualTo(SmActionKind.Reveal));
            Assert.That(prompt.Requester, Is.EqualTo(SmRequesterRole.Host));
            Assert.That(prompt.ExpiresUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(60)));
            Assert.That((prompt.Eligible, prompt.Needed, prompt.Pending), Is.EqualTo((2, 2, 1)), "the host counts yes; one still to answer");
            Assert.That((prompt.Approvals, prompt.Declines, prompt.TalliesHidden), Is.EqualTo((0, 0, true)), "no tallies while it is open");
            Assert.That(LastVote(host.Events).YourVote, Is.EqualTo(SmVoteChoice.HostApproves));

            var ok = _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, prompt.RequestId, true));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Approved));
            Assert.That(LastVote(guest.Events).CanVote, Is.False);
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Approved));
        }

        [Test]
        public void All_OneDecline_Refuses()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Edit);
            var id = LastVote(guest.Events).RequestId;
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Refused));
            Assert.That(Server.AdminEnterSm().Accepted, Is.False, "a refused request grants nothing");
        }

        [TestCase(50, SmVoteState.Approved)]    // 1 of 2 needed: the host's own yes is enough
        [TestCase(51, SmVoteState.Open)]        // ceil(1.02) = 2 needed: waits for the guest
        [TestCase(100, SmVoteState.Open)]
        public void Percent_RoundsUp_OverConnectedPlayers(int percent, SmVoteState expected)
        {
            Join(_human);
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(percent);
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Vote!.State, Is.EqualTo(expected));
            Assert.That(r.Vote.Needed, Is.EqualTo(percent <= 50 ? 1 : 2));
        }

        [Test]
        public void Percent_CountsOnlyConnectedPlayers()
        {
            // Grey is a human faction but nobody is connected for it: it does not vote. (No empty-server wait: see the wait tests.)
            Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(100) with { EmptyServerWaitSeconds = 0 };
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That((r.Vote!.Eligible, r.Vote.State), Is.EqualTo((1, SmVoteState.Approved)));
        }

        [Test]
        public void Timeout_CountsAsNo()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { TimeoutSeconds = 60 };
            Server.AdminRequestSm(SmActionKind.Reveal);
            _time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Open));
            _time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.TimedOut));
            Assert.That(Log(guest.Events).Last().Kind, Is.EqualTo(SmLogKind.TimedOut));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Off));
            var late = _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, true));
            Assert.That(late.Accepted, Is.False);
        }

        [Test]
        public void PlayerWhoDropsBeforeVoting_CountsAsNo()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Refused));
            Assert.That((LastVote(host.Events).Declines, LastVote(host.Events).TalliesHidden), Is.EqualTo((1, false)), "the drop is the decline in the decided tally");
            Assert.That(Log(host.Events).Count(l => l.Kind == SmLogKind.Voted), Is.EqualTo(2), "the host's yes and the drop, each just 'a player voted'");
            Assert.That(Log(host.Events).Where(l => l.Kind == SmLogKind.Voted).All(l => l.Vote == null && l.Approvals == null), Is.True);
        }

        [Test]
        public void YesThenDrop_StaysYes_AndTheVoteCanStillPass()
        {
            var third = Pulsar4X.Factions.FactionFactory.CreateFaction(_game, "Third Empire").Id;
            _game.AdditionalHumanFactionIds.Add(third);
            var host = Join(_human);
            var guest = Join(_grey);
            var other = Join(third);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            var id = LastVote(host.Events).RequestId;
            Assert.That(LastVote(host.Events).Needed, Is.EqualTo(3), "everyone: the host and both guests");
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.True);
            int votedLines = Log(host.Events).Count(l => l.Kind == SmLogKind.Voted);
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);
            var afterDrop = LastVote(host.Events);
            Assert.That(afterDrop.State, Is.EqualTo(SmVoteState.Open), "the yes stands: the drop is not a no");
            Assert.That(afterDrop.Pending, Is.EqualTo(1), "only the third player still to answer");
            Assert.That(Log(host.Events).Count(l => l.Kind == SmLogKind.Voted), Is.EqualTo(votedLines), "a voted player's drop is not logged again");
            Assert.That(_server.SubmitCommand(other.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.True);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Approved));
        }

        // Three players (host, guest, third), everyone must agree, so the first "no" dooms the vote.
        private ((PlayerSession Session, List<GameEventEnvelope> Events, IDisposable Sub) Host, (PlayerSession Session, List<GameEventEnvelope> Events, IDisposable Sub) Guest, (PlayerSession Session, List<GameEventEnvelope> Events, IDisposable Sub) Third) ThreePlayersAllMustAgree()
        {
            var third = Pulsar4X.Factions.FactionFactory.CreateFaction(_game, "Third Empire").Id;
            _game.AdditionalHumanFactionIds.Add(third);
            var host = Join(_human);
            var guest = Join(_grey);
            var other = Join(third);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { TimeoutSeconds = 60 };
            Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(LastVote(host.Events).Pending, Is.EqualTo(2));
            return (host, guest, other);
        }

        [Test]
        public void ADoomedVote_StaysPending_AfterADecline_UntilEveryoneHasAnswered()
        {
            var (host, guest, other) = ThreePlayersAllMustAgree();
            var id = LastVote(host.Events).RequestId;
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false)).Accepted, Is.True);
            foreach (var status in new[] { LastVote(host.Events), LastVote(guest.Events), LastVote(other.Events), Server.GetAdminStatus(null).SmVote! })
            {
                Assert.That(status.State, Is.EqualTo(SmVoteState.Open), "it can no longer pass, but nobody is told yet");
                Assert.That((status.Approvals, status.Declines, status.Pending, status.TalliesHidden), Is.EqualTo((0, 0, 1, true)));
            }
            Assert.That(Log(host.Events).Any(l => l.Kind is SmLogKind.Refused or SmLogKind.TimedOut), Is.False);
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Voting));

            // the last player answers (yes: the outcome is the same, the vote failed): refused at that moment
            Assert.That(_server.SubmitCommand(other.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.True);
            var decided = LastVote(host.Events);
            Assert.That(decided.State, Is.EqualTo(SmVoteState.Refused));
            Assert.That((decided.Approvals, decided.Declines, decided.Pending, decided.TalliesHidden), Is.EqualTo((2, 1, 0, false)), "the tallies appear once it is decided");
            Assert.That(Log(host.Events).Last().Kind, Is.EqualTo(SmLogKind.Refused));
        }

        [Test]
        public void ADoomedVote_WithAPlayerNeverAnswering_EndsAtTheTimeout_NotBefore()
        {
            var (host, guest, _) = ThreePlayersAllMustAgree();
            var id = LastVote(host.Events).RequestId;
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false));
            _time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Open));
            _time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.TimedOut));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Off));
        }

        [Test]
        public void DropBeforeVoting_CountsAsAnAnsweredNo_ButTheVoteWaitsForTheOthers()
        {
            var (host, guest, other) = ThreePlayersAllMustAgree();
            var id = LastVote(host.Events).RequestId;
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);   // no time passes
            var after = LastVote(host.Events);
            Assert.That(after.State, Is.EqualTo(SmVoteState.Open), "doomed, but the third player has not answered");
            Assert.That((after.Pending, after.TalliesHidden), Is.EqualTo((1, true)), "the drop is an answer");
            Assert.That(_server.SubmitCommand(other.Session, new SmConsentVoteCommand(0, id, false)).Accepted, Is.True);
            var decided = LastVote(host.Events);
            Assert.That(decided.State, Is.EqualTo(SmVoteState.Refused), "all have now answered");
            Assert.That((decided.Approvals, decided.Declines), Is.EqualTo((1, 2)), "the drop is counted as the decline");
        }

        [Test]
        public void AnApproval_StillResolvesTheMomentTheThresholdIsReached_WithPlayersUnanswered()
        {
            var third = Pulsar4X.Factions.FactionFactory.CreateFaction(_game, "Third Empire").Id;
            _game.AdditionalHumanFactionIds.Add(third);
            var host = Join(_human);
            var guest = Join(_grey);
            Join(third);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(60) with { TimeoutSeconds = 60 };   // 2 of 3: host + one
            Server.AdminRequestSm(SmActionKind.Reveal);
            var id = LastVote(host.Events).RequestId;
            Assert.That(LastVote(host.Events).Pending, Is.EqualTo(2));
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.True);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Approved), "the third player is not waited for");
            Assert.That(LastVote(host.Events).Pending, Is.EqualTo(1));
        }

        [Test]
        public void Votes_AreLoggedAsAPlayerVotedOnly_AndTalliesStayHiddenFromEveryoneUntilDecided()
        {
            var third = Pulsar4X.Factions.FactionFactory.CreateFaction(_game, "Third Empire").Id;
            _game.AdditionalHumanFactionIds.Add(third);
            var host = Join(_human);
            var guest = Join(_grey);
            var other = Join(third);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(60) with { EmptyServerWaitSeconds = 0 };   // 2 of 3
            Server.AdminRequestSm(SmActionKind.Edit);
            var id = LastVote(guest.Events).RequestId;
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false)).Accepted, Is.True);
            foreach (var status in new[] { LastVote(host.Events), LastVote(guest.Events), LastVote(other.Events), Server.GetAdminStatus(null).SmVote! })
            {
                Assert.That(status.State, Is.EqualTo(SmVoteState.Open));
                Assert.That((status.Approvals, status.Declines, status.TalliesHidden, status.Pending), Is.EqualTo((0, 0, true, 1)), "nobody, the console included, sees which way it is going");
            }
            Assert.That(LastVote(guest.Events).YourVote, Is.EqualTo(SmVoteChoice.Decline), "a voter still sees their own answer");
            Assert.That(LastVote(other.Events).YourVote, Is.Null);
            var voted = Log(other.Events).Where(l => l.Kind == SmLogKind.Voted).ToList();
            Assert.That(voted, Has.Count.EqualTo(2));
            Assert.That(voted.All(l => l.Vote == null && l.Approvals == null && l.Needed == null && l.Eligible == null), Is.True, "no choice, no running counts");
            Assert.That(voted.Select(l => (l.Who, l.ActionKind)).Distinct(), Is.EqualTo(new[] { ("A player", "Voted") }));
            Assert.That(Server.SmLogEntries().Where(l => l.Kind == SmLogKind.Voted).All(l => l.Vote == null), Is.True, "the console's log too");

            Assert.That(_server.SubmitCommand(other.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.True);
            var decided = LastVote(other.Events);
            Assert.That(decided.State, Is.EqualTo(SmVoteState.Approved));
            Assert.That((decided.Approvals, decided.Declines, decided.TalliesHidden), Is.EqualTo((2, 1, false)), "the tallies come with the outcome");
            var outcome = Log(other.Events).Last();
            Assert.That((outcome.Kind, outcome.Approvals, outcome.Needed, outcome.Eligible), Is.EqualTo((SmLogKind.Approved, (int?)2, (int?)2, (int?)3)));
        }

        [Test]
        public void ALegacyLogWithVoteChoices_IsServedWithout_Them()
        {
            _game.SmLog.Add(new SmLogEntry { Sequence = 1, Kind = SmLogKind.Voted, Action = SmActionKind.Reveal, Vote = SmVoteChoice.Decline, Approvals = 1, Needed = 2, Eligible = 3 });
            _game.SmLog.Add(new SmLogEntry { Sequence = 2, Kind = SmLogKind.Refused, Action = SmActionKind.Reveal, Approvals = 1, Needed = 2, Eligible = 3 });
            var served = Server.SmLogEntries();
            Assert.That((served[0].Vote, served[0].Approvals, served[0].Needed, served[0].Eligible), Is.EqualTo(((SmVoteChoice?)null, (int?)null, (int?)null, (int?)null)));
            Assert.That(served[1].Approvals, Is.EqualTo(1), "outcome lines keep their tallies");
            var joined = Join(_human);
            Assert.That(Log(joined.Events).Single(l => l.Kind == SmLogKind.Voted).Vote, Is.Null, "nor in a new player's backlog");
            Assert.That(_game.SmLog[0].Vote, Is.Null, "and the next save no longer holds it");
        }

        [Test]
        public void AfterARefusalOrTimeout_TheHostWaitsOutTheCooldown_BeforeAskingAgain()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { TimeoutSeconds = 60 };
            Assert.That(Server.SmRequestCooldown, Is.EqualTo(TimeSpan.FromMinutes(2)), "the default");
            Server.AdminRequestSm(SmActionKind.Reveal);
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, false));
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Refused));

            var again = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That((again.Success, again.Outcome, again.RetryAfterSeconds), Is.EqualTo((false, SmAccessOutcome.Failed, (int?)120)));
            Assert.That(again.Reason, Does.Contain("120"));
            _time.Advance(TimeSpan.FromSeconds(119));
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).RetryAfterSeconds, Is.EqualTo(1));
            _time.Advance(TimeSpan.FromSeconds(1));
            var asked = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That((asked.Success, asked.Vote!.State), Is.EqualTo((true, SmVoteState.Open)), "allowed again after 2 minutes");

            _time.Advance(TimeSpan.FromSeconds(61));                       // this one times out: the cooldown starts again
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.TimedOut));
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).RetryAfterSeconds, Is.EqualTo(120));

            Server.SmRequestCooldown = TimeSpan.Zero;                      // configurable in code; zero turns it off for the next outcome
            _time.Advance(TimeSpan.FromMinutes(2));
            Server.AdminRequestSm(SmActionKind.Reveal);
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, false));
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Success, Is.True, "no cooldown when it is zero");
        }

        [Test]
        public void ACancelCounts_OnceAPromptWasShown_ButNotDuringTheEmptyServerWait()
        {
            var host = Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { EmptyServerWaitSeconds = 3600 };
            Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.WaitingForPlayers));
            Assert.That(Server.AdminCancelSm().Accepted, Is.True);
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Success, Is.True, "nobody had been asked: no cooldown");
            Server.AdminCancelSm();

            var guest = Join(_grey);
            Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Open));
            Server.AdminCancelSm();                                        // request-then-cancel would re-prompt just the same
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).RetryAfterSeconds, Is.EqualTo(120));
            Server.AdminConnectionLost();
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Success, Is.False, "the console reconnecting does not reset it");
        }

        [Test]
        public void YesThenDrop_AtTheTimeout_StillCountsTheYes()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(50) with { TimeoutSeconds = 60 };   // 1 of 2 eligible
            Server.AdminRequestSm(SmActionKind.Reveal);
            var id = LastVote(host.Events).RequestId;
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, true));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Approved));
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Approved), "a drop after the result changes nothing");
        }

        [Test]
        public void Votes_OnlyFromEligiblePlayers_Once()
        {
            Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            var id = LastVote(guest.Events).RequestId;
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, Guid.NewGuid(), true)).Accepted, Is.False, "wrong request id");
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Success, Is.False, "one vote at a time");
            var late = _server.Connect(new ConnectRequest { FactionId = _grey });   // a second session for grey
            Assert.That(_server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, id, false)).Accepted, Is.True);
            Assert.That(_server.SubmitCommand(late.Session, new SmConsentVoteCommand(0, id, true)).Accepted, Is.False, "already voted");
        }

        [Test]
        public void AdminConsoleDrop_CancelsTheVote()
        {
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            Server.AdminConnectionLost();
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Cancelled));
        }

        [Test]
        public void Log_IsSeenByEveryPlayer_AndNamesNoOneAndNowhere()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, LastVote(guest.Events).RequestId, true));
            Server.AdminEnterSm();
            Server.AdminLeaveSm();
            Server.AdminSetSmConsentPolicy(SmConsentPolicy.PercentOf(60));

            var hostLog = Log(host.Events);
            Assert.That(Log(guest.Events), Is.EqualTo(hostLog));
            Assert.That(hostLog.Select(l => l.Kind), Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.Voted, SmLogKind.Voted, SmLogKind.Approved,
                SmLogKind.Entered, SmLogKind.Left, SmLogKind.PolicyChanged }));
            Assert.That(hostLog.Select(l => l.Sequence), Is.Ordered.Ascending);
            Assert.That(hostLog.Select(l => l.Who).Distinct(), Is.SubsetOf(new[] { "Host", "A player", "Vote" }));

            // Nothing but kinds, roles and counts: no faction, player, colony, body or system names or ids.
            string json = WireJson.Serialize(hostLog) + Newtonsoft.Json.JsonConvert.SerializeObject(_game.SmLog);
            var secrets = new[] { _game.Factions[_human].GetName(_human), _game.Factions[_grey].GetName(_grey), "Serial Peacemaker",
                _planet.GetName(_human), _game.Systems[0].ID, _game.Systems[0].NameDB.DefaultName };
            foreach (var s in secrets.Where(s => !string.IsNullOrEmpty(s)))
                Assert.That(json, Does.Not.Contain(s), s);
            var props = typeof(SmLogEntry).GetProperties().Select(p => p.Name).OrderBy(n => n);
            // Edit (an SmEditKind, set on Edited entries) carries only the kind of edit: see SmSessionTests.AdjustFunds_Applies_AndTheLogCarriesTheKindOnly.
            Assert.That(props, Is.EqualTo(new[] { "Action", "ActionKind", "Approvals", "Edit", "Eligible", "GameDate", "Kind", "Mode", "Needed",
                "Percent", "RealUtc", "Requester", "Sequence", "Vote", "Who" }), "a new field on the log must be checked for spoilers");
        }

        [Test]
        public void NewSubscriber_GetsPolicy_LogBacklog_AndTheOpenPrompt()
        {
            Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { EmptyServerWaitSeconds = 0 };
            Server.AdminRequestSm(SmActionKind.Reveal);   // only the host is connected, no wait: approved
            Server.AdminLeaveSm();
            Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);   // now open, waiting on grey
            var late = Join(_grey);
            Assert.That(late.Events.First(e => e.Type == GameEventType.SmConsentPolicyChanged).SmPolicy!.Mode, Is.EqualTo(SmConsentMode.All));
            Assert.That(Log(late.Events).Count, Is.GreaterThanOrEqualTo(4));
            Assert.That(LastVote(late.Events).State, Is.EqualTo(SmVoteState.Open));
        }

        [Test]
        public void Policy_HostOnly_ValidatedAndBroadcast()
        {
            var host = Join(_human);
            var guest = Join(_grey);
            Assert.That(_server.SubmitCommand(guest.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.Everyone())).Accepted, Is.False);
            Assert.That(_server.SubmitCommand(host.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(0))).Accepted, Is.False);
            Assert.That(_server.SubmitCommand(host.Session, new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(75))).Accepted, Is.True);
            Assert.That(_game.SmConsentPolicy, Is.EqualTo(SmConsentPolicy.PercentOf(75)));
            lock (guest.Events)
                Assert.That(guest.Events.Last(e => e.Type == GameEventType.SmConsentPolicyChanged).SmPolicy, Is.EqualTo(SmConsentPolicy.PercentOf(75)));
        }

        // ----- new game default, empty-server wait -----

        [Test]
        public void NewGame_Defaults75Percent_AndSavesIt_ButALegacySaveKeepsNone()
        {
            Assert.That(SmConsentPolicy.NewGameDefault(), Is.EqualTo(SmConsentPolicy.PercentOf(75)));
            Assert.That(_game.SmConsentPolicy, Is.EqualTo(SmConsentPolicy.PercentOf(75)), "a game from fresh setup");
            var fresh = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            Assert.That(fresh.SmConsentPolicy.Mode, Is.EqualTo(SmConsentMode.Percent));
            Assert.That(fresh.SmConsentPolicy.Percent, Is.EqualTo(75));
            Assert.That(fresh.SmConsentPolicy.EmptyServerWaitSeconds, Is.EqualTo(3600));
            Assert.That(fresh.SmConsentPolicy.TimeoutSeconds, Is.EqualTo(60));

            string json = Game.Save(fresh);
            using (var ms = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
                Assert.That(Game.Load(ms).SmConsentPolicy, Is.EqualTo(fresh.SmConsentPolicy), "the new game stores its policy");

            var tree = Newtonsoft.Json.Linq.JObject.Parse(json);
            Assert.That(tree.Remove("SmConsentPolicy"), Is.True);   // a save from before the setting existed
            using var old = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(tree.ToString(Newtonsoft.Json.Formatting.None)));
            Assert.That(Game.Load(old).SmConsentPolicy.Mode, Is.EqualTo(SmConsentMode.None));
            Assert.That(new Game().SmConsentPolicy.Mode, Is.EqualTo(SmConsentMode.None));
        }

        [Test]
        public void EmptyServer_RequestWaits_ThenPassesOnTheTimer_AndLogsADistinctOutcome()
        {
            var host = Join(_human);                       // only the host faction is connected
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(75) with { EmptyServerWaitSeconds = 3600 };
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(r.Success, Is.True, r.Reason);
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.Pending));
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.WaitingForPlayers));
            Assert.That(r.Vote.ExpiresUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddHours(1)));
            Assert.That((r.Vote.Eligible, r.Vote.CanVote, r.Vote.EmptyServerWaitSeconds), Is.EqualTo((0, false, 3600)));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Voting));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.WaitingForPlayers), "the host's own player is told");

            _time.Advance(TimeSpan.FromSeconds(3599));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.WaitingForPlayers));
            Assert.That(Server.AdminEnterSm().Accepted, Is.False, "not granted yet");
            _time.Advance(TimeSpan.FromSeconds(2));

            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.ApprovedEmptyServer));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Approved));
            var log = Log(host.Events);
            Assert.That(log.Select(l => l.Kind), Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.WaitingForPlayers, SmLogKind.ApprovedEmptyServer }));
            Assert.That(log.Last().Who, Is.EqualTo("Server"));
            Assert.That(log.Last().ActionKind, Is.EqualTo("ApprovedEmptyServer Reveal"));
            Assert.That(WireJson.Serialize(log), Does.Not.Contain(_game.Factions[_human].GetName(_human)));
            Assert.That(Server.AdminEnterSm().Accepted, Is.True);
        }

        [Test]
        public async Task EmptyServer_AsyncOutcome_IsApprovedEmptyServer_AndNoOneNeedsAClockToWaitForIt()
        {
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { EmptyServerWaitSeconds = 1800 };
            var pending = Server.AdminRequestSmAsync(SmActionKind.Edit);   // nobody connected at all
            Assert.That(pending.IsCompleted, Is.False);
            _time.Advance(TimeSpan.FromMinutes(31));
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.ApprovedEmptyServer));
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.ApprovedEmptyServer));
        }

        [Test]
        public void ConnectDuringTheWait_SwitchesToTheNormalVote_WithAFreshTimeout()
        {
            var host = Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.PercentOf(75) with { EmptyServerWaitSeconds = 3600, TimeoutSeconds = 60 };
            Server.AdminRequestSm(SmActionKind.Reveal);
            _time.Advance(TimeSpan.FromMinutes(30));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.WaitingForPlayers));

            var guest = Join(_grey);                       // someone connects mid-wait
            var prompt = LastVote(guest.Events);
            Assert.That(prompt.State, Is.EqualTo(SmVoteState.Open));
            Assert.That(prompt.CanVote, Is.True, "the newcomer gets the normal prompt");
            Assert.That(prompt.ExpiresUtc, Is.EqualTo(_time.GetUtcNow().UtcDateTime.AddSeconds(60)), "the timeout starts when the vote begins");
            Assert.That((prompt.Eligible, prompt.Needed, prompt.Pending, prompt.Approvals), Is.EqualTo((2, 2, 1, 0)), "75% of 2 connected, the host counts yes (tallies hidden while open)");
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Open));

            _time.Advance(TimeSpan.FromMinutes(40));       // past the old empty-wait deadline: that timer is gone
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.TimedOut), "the 60 s vote timeout, not the hour, decided it");
            var kinds = Log(host.Events).Select(l => l.Kind).ToList();
            Assert.That(kinds, Is.EqualTo(new[] { SmLogKind.Requested, SmLogKind.WaitingForPlayers, SmLogKind.VoteStarted, SmLogKind.Voted, SmLogKind.TimedOut }));
        }

        [Test]
        public void ConnectDuringTheWait_ThenYes_Approves_AndTheHostConnectingDoesNotSwitch()
        {
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { EmptyServerWaitSeconds = 3600 };
            Server.AdminRequestSm(SmActionKind.Reveal);    // nobody at all
            var host = Join(_human);                       // the host's own player joining is not "someone else"
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.WaitingForPlayers));
            var guest = Join(_grey);
            var prompt = LastVote(guest.Events);
            Assert.That(prompt.State, Is.EqualTo(SmVoteState.Open));
            var ok = _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, prompt.RequestId, true));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            Assert.That(LastVote(guest.Events).State, Is.EqualTo(SmVoteState.Approved));
        }

        [Test]
        public void ConnectDuringTheWait_ThenDrop_CountsAsNo()
        {
            var host = Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            var guest = Join(_grey);
            guest.Sub.Dispose();
            _server.Disconnect(guest.Session);
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Refused));
        }

        [Test]
        public void ZeroWait_PassesAtOnce_AndNoneNeverWaits()
        {
            _game.SmConsentPolicy = SmConsentPolicy.Everyone() with { EmptyServerWaitSeconds = 0 };
            Join(_human);
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Server.AdminLeaveSm();
            _game.SmConsentPolicy = SmConsentPolicy.NoVote();   // wait 3600 stored, but no consent is needed at all
            var r = Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That((r.Outcome, r.Vote!.State), Is.EqualTo((SmAccessOutcome.Approved, SmVoteState.Approved)));
        }

        [Test]
        public void Cancel_EndsTheWait_AndItsTimerDoesNothingLater()
        {
            var host = Join(_human);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            Server.AdminRequestSm(SmActionKind.Reveal);
            Assert.That(Server.AdminCancelSm().Accepted, Is.True);
            _time.Advance(TimeSpan.FromHours(2));
            Assert.That(LastVote(host.Events).State, Is.EqualTo(SmVoteState.Cancelled));
            Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Off));
        }

        [Test]
        public void Policy_WithTheWait_RoundTripsOnTheWire_AndValidates()
        {
            var p = SmConsentPolicy.PercentOf(60) with { EmptyServerWaitSeconds = 5400 };
            Assert.That(WireJson.Deserialize<SmConsentPolicy>(WireJson.Serialize(p)), Is.EqualTo(p));
            var set = new SetSmConsentPolicyCommand(0, p);
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(set)), Is.EqualTo(set));
            var evt = new GameEventEnvelope(GameEventType.SmConsentPolicyChanged, SmPolicy: p);
            Assert.That(WireJson.Deserialize<GameEventEnvelope>(WireJson.Serialize(evt))!.SmPolicy, Is.EqualTo(p));
            Assert.That(new SmConsentPolicy().EmptyServerWaitSeconds, Is.EqualTo(3600));
            Assert.That(p.Validate(), Is.Null);
            Assert.That((p with { EmptyServerWaitSeconds = -1 }).Validate(), Is.Not.Null);
            Assert.That((p with { EmptyServerWaitSeconds = SmConsentPolicy.MaxEmptyServerWaitSeconds + 1 }).Validate(), Is.Not.Null);
            var host = Join(_human);
            Assert.That(_server.SubmitCommand(host.Session, new SetSmConsentPolicyCommand(0, p)).Accepted, Is.True);
            Assert.That(_game.SmConsentPolicy.EmptyServerWaitSeconds, Is.EqualTo(5400));
        }

        [TestCase("3600", 3600)] [TestCase("0", 0)] [TestCase("1h", 3600)] [TestCase("30m", 1800)] [TestCase("90s", 90)]
        [TestCase("1h30m", 5400)] [TestCase("2H", 7200)] [TestCase("1d", 86400)] [TestCase(" 45m ", 2700)] [TestCase("7d", 604800)]
        public void EmptyWaitFlag_Parses(string text, int seconds)
        {
            Assert.That(SmConsentPolicy.TryParseDuration(text, out var s), Is.True);
            Assert.That(s, Is.EqualTo(seconds));
            Assert.That(new SmConsentPolicy().TryWithEmptyWait(text, out var p), Is.True);
            Assert.That(p.EmptyServerWaitSeconds, Is.EqualTo(seconds));
        }

        [TestCase("")] [TestCase("h")] [TestCase("1x")] [TestCase("-5")] [TestCase("1.5h")] [TestCase("8d")] [TestCase("one hour")] [TestCase("1h30")] [TestCase("99999999999999999999s")]
        public void EmptyWaitFlag_RejectsNonsense(string text)
        {
            Assert.That(SmConsentPolicy.TryParseDuration(text, out _), Is.False);
            Assert.That(new SmConsentPolicy().TryWithEmptyWait(text, out var p), Is.False);
            Assert.That(p.EmptyServerWaitSeconds, Is.EqualTo(3600), "unchanged");
        }

        [TestCase("none", SmConsentMode.None, 50)]
        [TestCase("ALL", SmConsentMode.All, 50)]
        [TestCase("60%", SmConsentMode.Percent, 60)]
        [TestCase("25", SmConsentMode.Percent, 25)]
        public void ThresholdFlag_Parses(string text, SmConsentMode mode, int percent)
        {
            Assert.That(new SmConsentPolicy().TryWithThreshold(text, out var p), Is.True);
            Assert.That((p.Mode, p.Percent), Is.EqualTo((mode, percent)));
        }

        [TestCase("0%")] [TestCase("101")] [TestCase("half")] [TestCase("-5")]
        public void ThresholdFlag_RejectsNonsense(string text) => Assert.That(new SmConsentPolicy().TryWithThreshold(text, out _), Is.False);
    }

    [TestFixture]
    public class SmConsentSaveTests
    {
        private static Game Reload(string json)
        {
            using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
            return Game.Load(ms);
        }

        [Test]
        public void PolicyAndLog_AreSavedWithTheGame_AndAnOldSaveGetsTheDefault()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            game.SmConsentPolicy = SmConsentPolicy.PercentOf(60) with { TimeoutSeconds = 90, EmptyServerWaitSeconds = 1800 };
            game.SmLog.Add(new SmLogEntry { Sequence = 1, Kind = SmLogKind.Requested, Action = SmActionKind.Reveal, Mode = SmConsentMode.Percent, Percent = 60 });
            string json = Game.Save(game);
            var back = Reload(json);
            Assert.That(back.SmConsentPolicy, Is.EqualTo(game.SmConsentPolicy));
            Assert.That(back.SmConsentPolicy.EmptyServerWaitSeconds, Is.EqualTo(1800));
            Assert.That(back.SmLog, Is.EqualTo(game.SmLog));

            var tree = Newtonsoft.Json.Linq.JObject.Parse(json);
            Assert.That(tree.Remove("SmConsentPolicy"), Is.True);
            Assert.That(tree.Remove("SmLog"), Is.True);
            var old = Reload(tree.ToString(Newtonsoft.Json.Formatting.None));
            Assert.That(old.SmConsentPolicy, Is.EqualTo(new SmConsentPolicy()));
            Assert.That(old.SmConsentPolicy.Mode, Is.EqualTo(SmConsentMode.None));
            Assert.That(old.SmLog, Is.Empty);
        }

        [Test]
        public void Commands_Events_AndAdminBodies_SurviveTheWire()
        {
            var set = new SetSmConsentPolicyCommand(0, SmConsentPolicy.PercentOf(40));
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(set)), Is.EqualTo(set));
            var vote = new SmConsentVoteCommand(0, Guid.NewGuid(), false);
            Assert.That(WireJson.Deserialize<GameCommand>(WireJson.Serialize<GameCommand>(vote)), Is.EqualTo(vote));
            var status = new SmVoteStatus(Guid.NewGuid(), SmVoteState.Open, SmActionKind.Reveal, SmRequesterRole.Host, SmConsentMode.All, 50,
                2, 2, 1, 0, 1, new DateTime(2050, 1, 1, 0, 1, 0, DateTimeKind.Utc), new DateTime(2050, 1, 1, 0, 0, 0, DateTimeKind.Utc), true);
            var evt = new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: status);
            Assert.That(WireJson.Deserialize<GameEventEnvelope>(WireJson.Serialize(evt))!.SmVote, Is.EqualTo(status));
            var clock = new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(5));
            Assert.That(WireJson.Deserialize<AdminClockRequest>(WireJson.Serialize(clock)), Is.EqualTo(clock));
        }
    }

    [TestFixture]
    public class HostedGameSaverTests : MultiplayerTestBase
    {
        private string _dir = null!;
        [SetUp] public void Dir() { _dir = Path.Combine(Path.GetTempPath(), "p4x-saver-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(_dir); }
        [TearDown] public void Clean() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        [Test]
        public void Save_WritesALoadableFile_ToTheDefaultOrAGivenPath()
        {
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            var r = saver.Save();
            Assert.That(r.Success, Is.True, r.Error);
            Assert.That(File.Exists(saver.DefaultPath), Is.True);
            var r2 = saver.Save("other.sav");
            Assert.That(r2.Path, Is.EqualTo(Path.Combine(_dir, "other.sav")));
            var back = Game.LoadFromFile(r2.Path!);
            Assert.That(back.TimePulse.GameGlobalDateTime, Is.EqualTo(_game.TimePulse.GameGlobalDateTime));
        }

        [Test]
        public void Save_WithNoPath_Fails_WithoutThrowing()
        {
            var r = new HostedGameSaver(_game, null).Save();
            Assert.That(r.Success, Is.False);
            Assert.That(r.Error, Is.Not.Null);
        }

        [Test]
        public void Save_StopsARunningClockFirst_AndResumesIt()
        {
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            _game.TimePulse.Ticklength = TimeSpan.FromMinutes(10);
            _game.TimePulse.StartTime();
            try
            {
                var r = saver.Save();
                Assert.That(r.Success, Is.True, r.Error);
                Assert.That(_game.TimePulse.IsRunning, Is.True, "resumed after the save");
                var r2 = saver.Save(resume: false);   // the stop path
                Assert.That(r2.Success, Is.True, r2.Error);
                Assert.That(_game.TimePulse.IsRunning, Is.False);
            }
            finally
            {
                _game.TimePulse.PauseTime();
                SpinWait.SpinUntil(() => !_game.TimePulse.IsRunning, 10000);
            }
        }
    }

    /// <summary>The console's view of a slow save or shutdown, and of the SM request result: timeout is not null, the server acks at once,
    /// heartbeats keep a long save alive, and Outcome (not Success) is what to read.</summary>
    [TestFixture]
    public class AdminChannelLongOpTests : MultiplayerTestBase
    {
        private const string Token = "0123456789abcdef0123456789abcdef";
        private readonly ManualResetEventSlim _release = new(false);
        private AdminControlHost _admin = null!;

        [SetUp]
        public void SetUpAdmin()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _server.HostFactionId = _human;
            _release.Reset();
            _admin = new AdminControlHost(_server, null, 0, token: Token)
            {
                ProgressInterval = TimeSpan.FromMilliseconds(100),
                SaveHandler = p => { _release.Wait(TimeSpan.FromSeconds(20)); return new HostedGameSaver.Result(true, "x.sav", null); },
                ShutdownHandler = () => { _release.Wait(TimeSpan.FromSeconds(20)); return new HostedGameSaver.Result(true, "x.sav", null); },
            };
            _admin.Start();
        }

        [TearDown]
        public void TearDownAdmin() { _release.Set(); _admin.Dispose(); }

        [Test]
        public async Task SlowSave_TimesOutAsADistinctResult_NotNull_AndTheChannelStaysUsable()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var heard = 0;
            // 100 ms heartbeats but only a 50 ms window: the progress frame cannot keep it alive here.
            var r = await c.SaveAsync(timeout: TimeSpan.FromMilliseconds(40), onProgress: _ => Interlocked.Increment(ref heard));
            Assert.That(r, Is.Not.Null);
            Assert.That((r!.Success, r.TimedOut, r.ConnectionLost), Is.EqualTo((false, true, false)));
            Assert.That(r.Reason, Is.Not.Empty);
            var status = await c.GetStatusAsync();
            Assert.That(status, Is.Not.Null, "a save in progress does not block the channel");
            _release.Set();
        }

        [Test]
        public async Task Save_AcksAtOnce_AndHeartbeatsKeepALongSaveAlive()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var stages = new List<AdminProgress>();
            // Window 600 ms; the save takes 1.5 s: only the heartbeats keep it from timing out.
            var pending = c.SaveAsync(timeout: TimeSpan.FromMilliseconds(600), onProgress: p => { lock (stages) stages.Add(p); });
            Assert.That(SpinWait.SpinUntil(() => { lock (stages) return stages.Count > 0; }, TimeSpan.FromSeconds(3)), Is.True, "the saving ack");
            Assert.That(stages[0].Stage, Is.EqualTo("Saving"));
            Assert.That(stages[0].Op, Is.EqualTo(AdminOp.Save));
            await Task.Delay(1500);
            Assert.That(pending.IsCompleted, Is.False);
            _release.Set();
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That((r!.Success, r.TimedOut), Is.EqualTo((true, false)));
            lock (stages) Assert.That(stages.Count, Is.GreaterThan(2), "heartbeats arrived while it saved");
        }

        [Test]
        public async Task Shutdown_AcksSaving_AndUsesTheLongDefaultTimeout()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            Assert.That(AdminChannelClient.SaveTimeout, Is.GreaterThanOrEqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(AdminChannelClient.SaveTimeout, Is.GreaterThan(c.RequestTimeout));
            var acks = new List<AdminProgress>();
            var pending = c.ShutdownAsync(onProgress: p => { lock (acks) acks.Add(p); });
            Assert.That(SpinWait.SpinUntil(() => { lock (acks) return acks.Count > 0; }, TimeSpan.FromSeconds(3)), Is.True);
            Assert.That(acks[0].Op, Is.EqualTo(AdminOp.Shutdown));
            _release.Set();
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(r!.Success, Is.True, r.Reason);
        }

        [Test]
        public async Task ConnectionEndingMidSave_IsConnectionLost_NotATimeout()
        {
            var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var pending = c.SaveAsync();
            await Task.Delay(300);
            _admin.Dispose();
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That((r!.Success, r.TimedOut, r.ConnectionLost), Is.EqualTo((false, false, true)));
            var next = await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.Pause));
            Assert.That((next!.Success, next.ConnectionLost), Is.EqualTo((false, true)));
            c.Dispose();
        }

        [Test]
        public async Task CallAsync_TellsATimeoutFromALostConnection_AndLegacyRequestAsyncStillReturnsNull()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var ok = await c.CallAsync<AdminStatus>(AdminOp.Status, null);
            Assert.That((ok.Status, ok.Value), Is.EqualTo((AdminCallStatus.Ok, ok.Value)));
            Assert.That(ok.Value, Is.Not.Null);
            var slow = await c.CallAsync<AdminSaveResult>(AdminOp.Save, new AdminSaveRequest(null), TimeSpan.FromMilliseconds(40));
            Assert.That((slow.Status, slow.Value), Is.EqualTo((AdminCallStatus.TimedOut, (AdminSaveResult?)null)));
            Assert.That(await c.RequestAsync<AdminSaveResult>(AdminOp.Save, new AdminSaveRequest(null), TimeSpan.FromMilliseconds(40)), Is.Null);
            _release.Set();
        }

        [Test]
        public async Task SmRequestResult_SuccessFalse_IsAlwaysOutcomeFailed_WithAReason_AndSuccessTrueIsNotApproval()
        {
            var guest = Join(_grey);
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            _server.SmRequestCooldown = TimeSpan.Zero;   // this test re-asks straight after declines; the cooldown has its own tests

            var started = (await c.RequestSmPendingAsync(SmActionKind.Reveal))!;
            Assert.That((started.Success, started.Outcome), Is.EqualTo((true, SmAccessOutcome.Pending)));

            var second = (await c.RequestSmPendingAsync(SmActionKind.Reveal))!;     // one vote at a time
            Assert.That((second.Success, second.Outcome), Is.EqualTo((false, SmAccessOutcome.Failed)));
            Assert.That(second.Reason, Is.Not.Empty);
            Assert.That(second.Vote, Is.Not.Null, "the open vote rides along");

            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, started.Vote!.RequestId, false));   // first request declined

            // A client-side cap that expires is its own result, and says nothing about the vote:
            var capped = (await c.RequestSmAsync(SmActionKind.Reveal, wait: TimeSpan.FromMilliseconds(300)))!;
            Assert.That((capped.Success, capped.Outcome, capped.TimedOut), Is.EqualTo((false, SmAccessOutcome.Failed, true)));
            _server.AdminCancelSm();

            // A decided request is Success=true with a non-approval outcome:
            var waiting = c.RequestSmAsync(SmActionKind.Reveal);
            Assert.That(SpinWait.SpinUntil(() => { lock (guest.Events) return guest.Events.Count(e => e.Type == GameEventType.SmConsentVote && e.SmVote!.State == SmVoteState.Open) >= 3; },
                TimeSpan.FromSeconds(5)), Is.True);
            Guid third; lock (guest.Events) third = guest.Events.Last(e => e.Type == GameEventType.SmConsentVote).SmVote!.RequestId;
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, third, false));
            var declined = (await waiting.WaitAsync(TimeSpan.FromSeconds(5)))!;
            Assert.That((declined.Success, declined.Outcome), Is.EqualTo((true, SmAccessOutcome.Declined)));

            _game.SmConsentPolicy = SmConsentPolicy.NoVote();
            var approved = (await c.RequestSmAsync(SmActionKind.Reveal))!;
            Assert.That((approved.Success, approved.Outcome), Is.EqualTo((true, SmAccessOutcome.Approved)));
            var again = (await c.RequestSmAsync(SmActionKind.Reveal))!;               // already granted
            Assert.That((again.Success, again.Outcome), Is.EqualTo((false, SmAccessOutcome.Failed)));
            Assert.That(again.Reason, Is.Not.Empty);
            Assert.That((await c.RequestSmAsync((SmActionKind)99))!.Outcome, Is.EqualTo(SmAccessOutcome.Failed));
        }
    }


    /// <summary>The admin channel over real loopback TCP, beside a real faction port.</summary>
    [TestFixture]
    public class AdminChannelTests : MultiplayerTestBase
    {
        private const string Token = "0123456789abcdef0123456789abcdef";
        private FactionTokenStore _tokens = null!;
        private NetworkGameHost _host = null!;
        private AdminControlHost _admin = null!;
        private string _dir = null!;
        private int _saves;

        [SetUp]
        public void SetUpHosts()
        {
            _dir = Path.Combine(Path.GetTempPath(), "p4x-admin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _tokens = new FactionTokenStore(Path.Combine(_dir, "tokens.json"));
            _tokens.GetOrCreate(_human);
            _tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _server.HostFactionId = _human;
            _host = new NetworkGameHost(_game, _server, _tokens, IPAddress.Loopback, 0);
            _host.Start();
            var saver = new HostedGameSaver(_game, Path.Combine(_dir, "game.sav"));
            _saves = 0;
            _admin = new AdminControlHost(_server, _host.GetLobby, 0, token: Token)
            {
                SaveHandler = p => { Interlocked.Increment(ref _saves); return saver.Save(p); },
                ShutdownHandler = () => saver.Save(resume: false),
            };
            _admin.Start();
        }

        [TearDown]
        public void TearDownHosts()
        {
            _admin.Dispose();
            _host.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        [Test]
        public void BindsLoopbackOnly()
        {
            Assert.Throws<ArgumentException>(() => new AdminControlHost(_server, address: IPAddress.Any));
            Assert.Throws<ArgumentException>(() => new AdminControlHost(_server, address: IPAddress.Parse("192.168.1.10")));
            Assert.That(_admin.Address, Is.EqualTo(IPAddress.Loopback));
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Loopback, 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.IPv6Loopback, 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 1)), Is.True);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("192.168.1.5"), 1)), Is.False);
            Assert.That(AdminControlHost.IsAllowedRemote(new IPEndPoint(IPAddress.Parse("10.0.0.7"), 1)), Is.False);
            Assert.That(AdminControlHost.IsAllowedRemote(null), Is.False);
        }

        [Test]
        public void MintedToken_IsLongAndRandomPerRun()
        {
            using var a = new AdminControlHost(_server);
            using var b = new AdminControlHost(_server);
            Assert.That(a.Token, Has.Length.EqualTo(64));
            Assert.That(a.Token, Is.Not.EqualTo(b.Token));
        }

        [Test]
        public void WrongToken_IsRefused_AndTheConnectionClosed()
        {
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => AdminChannelClient.ConnectAsync(_admin.Port, "not-the-token"));

            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new AdminHello("nope"), WireJson.Options) }).Wait();
            var reply = WireFraming.ReadAsync(s, 1 << 20).Result;
            Assert.That(WireJson.Deserialize<AdminResult>(reply!.Body!.Value)!.Success, Is.False);
            Assert.That(ReadUntilClosed(s), Is.True, "closed after the refusal");
        }

        [TestCase("")]
        [TestCase("0")]
        [TestCase("0123456789abcdef")]                       // the first half
        [TestCase("0123456789abcdef0123456789abcde")]        // all but the last character
        [TestCase("0123456789abcdef0123456789abcdef0")]      // one too many
        [TestCase("0123456789ABCDEF0123456789ABCDEF")]       // case matters
        public void EmptyPartialOrNearlyRightTokens_AreRefused(string presented)
        {
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => AdminChannelClient.ConnectAsync(_admin.Port, presented));
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new AdminHello(presented), WireJson.Options) }).Wait();
            var reply = WireFraming.ReadAsync(s, 1 << 20).Result;
            Assert.That(WireJson.Deserialize<AdminResult>(reply!.Body!.Value)!.Success, Is.False);
            Assert.That(ReadUntilClosed(s), Is.True);
        }

        [Test]
        public void AHelloWithNoToken_IsRefused()
        {
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new { }, WireJson.Options) }).Wait();
            var reply = WireFraming.ReadAsync(s, 1 << 20).Result;
            if (reply != null) Assert.That(WireJson.Deserialize<AdminResult>(reply.Body!.Value)!.Success, Is.False);
            Assert.That(ReadUntilClosed(s), Is.True);
        }

        [Test]
        public void AnyOpBeforeHello_ClosesWithoutAnAnswer()
        {
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _admin.Port);
            var s = tcp.GetStream();
            WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Status, Id = 1 }).Wait();
            Assert.That(ReadUntilClosed(s), Is.True);
        }

        [Test]
        public void FactionToken_IsNotAnAdminToken()
            => Assert.ThrowsAsync<UnauthorizedAccessException>(() => AdminChannelClient.ConnectAsync(_admin.Port, _tokens.GetOrCreate(_human)));

        [Test]
        public async Task AdminOps_OnTheGamePort_DoNothing()
        {
            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, _host.Port);
            var s = tcp.GetStream();
            await WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Hello, Id = 1, Body = JsonSerializer.SerializeToElement(new AdminHello(Token), WireJson.Options) });
            await WireFraming.WriteAsync(s, new WireFrame { Op = AdminOp.Clock, Id = 2, Body = JsonSerializer.SerializeToElement(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(9)), WireJson.Options) });
            await Task.Delay(300);
            Assert.That(_game.TimePulse.Ticklength, Is.Not.EqualTo(TimeSpan.FromDays(9)));
        }

        [Test]
        public async Task RightToken_DrivesTheClock_AndPolicies_WithHostAuthority()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var status = await c.GetStatusAsync();
            Assert.That(status, Is.Not.Null);
            Assert.That(status!.Slots.Select(sl => sl.FactionId), Is.EquivalentTo(new[] { _human, _grey }));
            Assert.That(status.Slots.Single(sl => sl.IsHostFaction).FactionId, Is.EqualTo(_human));

            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromDays(2))))!.Success, Is.True);
            Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromDays(2)));
            var clock = await c.GetClockAsync();
            Assert.That((clock!.Running, clock.Step), Is.EqualTo((false, TimeSpan.FromDays(2))));
            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.Zero)))!.Success, Is.False);

            Assert.That((await c.SetSmPolicyAsync(SmConsentPolicy.PercentOf(70)))!.Success, Is.True);
            Assert.That((await c.GetSmPolicyAsync())!, Is.EqualTo(SmConsentPolicy.PercentOf(70)));
            Assert.That((await c.SetSmPolicyAsync(SmConsentPolicy.PercentOf(170)))!.Success, Is.False);
            Assert.That((await c.SetTimePolicyAsync(new TimePolicy { GuestsMayPause = false }))!.Success, Is.True);
            Assert.That(_game.TimePolicy.GuestsMayPause, Is.False);
        }

        [Test]
        public async Task Save_WritesTheGame()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var r = await c.SaveAsync();
            Assert.That(r!.Success, Is.True, r.Reason);
            Assert.That(File.Exists(Path.Combine(_dir, "game.sav")), Is.True);
            var shut = await c.ShutdownAsync();
            Assert.That(shut!.Success, Is.True, shut.Reason);
        }

        [Test]
        public async Task SmRequest_OverTheChannel_AnswersWithTheOutcome_AndThePlayerSeesThePrompt()
        {
            var player = new MultiplayerAdapter("127.0.0.1", _host.Port);
            var joined = await player.ConnectAsync(new ConnectRequest { FactionId = _grey, Credential = _tokens.GetOrCreate(_grey) });
            Assert.That(joined.Success, Is.True, joined.FailureReason);
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var pushed = new List<GameEventEnvelope>();
            c.EventReceived += e => { lock (pushed) pushed.Add(e); };
            await c.SubscribeAsync();
            await c.SetSmPolicyAsync(SmConsentPolicy.Everyone());

            var pending = c.RequestSmAsync(SmActionKind.Reveal);
            Pump(player, () => player.Galaxy.SmVote is { State: SmVoteState.Open });
            var prompt = player.Galaxy.SmVote!;
            Assert.That(prompt.CanVote, Is.True);
            var ok = await player.SubmitCommandAsync(new SmConsentVoteCommand(0, prompt.RequestId, true));
            Assert.That(ok.Accepted, Is.True, ok.RejectionReason);
            var r = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(r!.Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Pump(player, () => player.Galaxy.SmLog.Any(l => l.Kind == SmLogKind.Approved));
            Assert.That((await c.EnterSmAsync())!.Success, Is.True);
            var log = (await c.GetSmLogAsync())!.Entries;
            Assert.That(log.Last().Kind, Is.EqualTo(SmLogKind.Entered));
            lock (pushed) Assert.That(pushed.Any(e => e.Type == GameEventType.SmLog), Is.True);
            await player.DisconnectAsync();
        }

        [Test]
        public async Task EmptyWait_OverTheChannel_PendingReplyAtOnce_ThenTheOutcomeAsAnEvent_AndThePolicyCarriesTheWait()
        {
            using var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            var pushed = new List<GameEventEnvelope>();
            c.EventReceived += e => { lock (pushed) pushed.Add(e); };
            await c.SubscribeAsync();
            Assert.That((await c.SetSmPolicyAsync(SmConsentPolicy.PercentOf(75) with { EmptyServerWaitSeconds = 7200 }))!.Success, Is.True);
            Assert.That((await c.GetSmPolicyAsync())!.EmptyServerWaitSeconds, Is.EqualTo(7200));
            var clock = new ManualTime();
            _server.Clock = clock;

            var r = await c.RequestSmPendingAsync(SmActionKind.Reveal);   // nobody but the (unconnected) host: waits
            Assert.That(r!.Success, Is.True, r.Reason);
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.Pending));
            Assert.That(r.Vote!.State, Is.EqualTo(SmVoteState.WaitingForPlayers));
            var st = await c.GetStatusAsync();
            Assert.That((st!.SmState, st.SmVote!.State), Is.EqualTo((SmAccessState.Voting, SmVoteState.WaitingForPlayers)));

            // The blocking form on the same connection stays usable for other ops while it waits.
            Assert.That((await c.CancelSmAsync())!.Success, Is.True);
            var waiting = c.RequestSmAsync(SmActionKind.Reveal);
            Assert.That(await c.GetClockAsync(), Is.Not.Null);
            Assert.That(waiting.IsCompleted, Is.False);
            clock.Advance(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1));
            var done = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(done!.Outcome, Is.EqualTo(SmAccessOutcome.ApprovedEmptyServer));
            SpinWait.SpinUntil(() => { lock (pushed) return pushed.Any(e => e.SmVote is { State: SmVoteState.ApprovedEmptyServer }); }, 5000);
            lock (pushed) Assert.That(pushed.Any(e => e.SmVote is { State: SmVoteState.ApprovedEmptyServer }), Is.True);
        }

        [Test]
        public async Task ConsoleDrop_LeavesTheGameRunning_AndTheSameTokenReconnects()
        {
            var c = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            await c.SetSmPolicyAsync(SmConsentPolicy.Everyone());
            var res = _server.Connect(new ConnectRequest { FactionId = _grey, Credential = _tokens.GetOrCreate(_grey) });
            Assert.That(res.Success, Is.True, res.FailureReason);
            var guest = (Events: new List<GameEventEnvelope>(), Session: res.Session);
            using var sub = _server.Subscribe(res.Session, e => { lock (guest.Events) guest.Events.Add(e); });
            var pending = c.RequestSmAsync(SmActionKind.Reveal);
            SpinWait.SpinUntil(() => _server.GetAdminStatus(null).SmState == SmAccessState.Voting, 5000);
            c.Dispose();   // the console crashes
            Assert.That(SpinWait.SpinUntil(() => _server.GetAdminStatus(null).SmState == SmAccessState.Off, 5000), Is.True, "vote cancelled");
            SmVoteState Seen() { lock (guest.Events) return guest.Events.Last(e => e.Type == GameEventType.SmConsentVote).SmVote!.State; }
            SpinWait.SpinUntil(() => Seen() == SmVoteState.Cancelled, 5000);   // the broadcast follows the state change
            Assert.That(Seen(), Is.EqualTo(SmVoteState.Cancelled));

            using var again = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            Assert.That(await again.GetStatusAsync(), Is.Not.Null);
            // A second console replaces the first without cancelling anything of its own.
            using var third = await AdminChannelClient.ConnectAsync(_admin.Port, Token);
            Assert.That(await third.GetClockAsync(), Is.Not.Null);
        }

        private static void Pump(MultiplayerAdapter c, Func<bool> until, int ms = 5000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { c.Update(); if (until()) return; Thread.Sleep(20); }
            Assert.Fail("timed out waiting for the server");
        }

        private static bool ReadUntilClosed(NetworkStream s)
        {
            s.ReadTimeout = 5000;
            var buf = new byte[256];
            try { while (true) if (s.Read(buf, 0, buf.Length) == 0) return true; }
            catch (IOException) { return true; }   // reset also counts as closed (a timeout would also land here: check the time)
        }
    }

    /// <summary>The faction port's bind default, and a server that outlives the host's own player connection.</summary>
    [TestFixture]
    public class HostingResilienceTests : MultiplayerTestBase
    {
        [Test]
        public void DefaultBind_IsEveryInterface()
        {
            Assert.That(NetworkGameHost.DefaultBindAddress, Is.EqualTo("0.0.0.0"));
            Assert.That(IPAddress.Parse(NetworkGameHost.DefaultBindAddress), Is.EqualTo(IPAddress.Any));
            Assert.That(NetworkGameHost.DefaultPort, Is.EqualTo(4200));
            // Checked as a constant only: a test must not open a port on every interface of the machine it runs on.
        }

        [Test]
        public async Task PlayerNames_AreCleanedOfControlCharacters_BeforeAnyoneSeesThem()
        {
            var tokens = new FactionTokenStore();
            var tok = tokens.GetOrCreate(_grey);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Loopback, 0);
            host.Start();
            using var player = new RemoteGameServer("127.0.0.1", host.Port);
            Assert.That(player.Connect(new ConnectRequest { FactionId = _grey, Credential = tok, PlayerName = "Alice\u0007\nInjected\u202E" }).Success, Is.True);
            using var stranger = new RemoteGameServer("127.0.0.1", host.Port);
            var lobby = await stranger.GetLobbyAsync();
            Assert.That(lobby!.Slots.Single(s => s.FactionId == _grey).PlayerName, Is.EqualTo("Alice Injected"), "the unauthenticated lobby shows the cleaned name");
        }

        [TestCase(null, null)]
        [TestCase("", null)]
        [TestCase("   ", null)]
        [TestCase("\u0007\u001b[31m", "[31m")]
        [TestCase("  Bob \t\r\n  Smith ", "Bob Smith")]
        [TestCase("Zoë 星", "Zoë 星")]
        [TestCase("evil\u202Egnp.exe", "evilgnp.exe")]
        [TestCase("zero\u200Bwidth\uFEFF", "zerowidth")]
        public void CleanPlayerName_StripsControlAndFormatCharacters(string? raw, string? expected)
            => Assert.That(NetworkGameHost.CleanPlayerName(raw), Is.EqualTo(expected));

        [Test]
        public void CleanPlayerName_CapsTheLength_WithoutSplittingASurrogatePair()
        {
            Assert.That(NetworkGameHost.CleanPlayerName(new string('a', 40)), Has.Length.EqualTo(NetworkGameHost.MaxPlayerNameLength));
            var name = new string('a', 31) + "\U0001F600tail";   // the emoji straddles the cap
            Assert.That(NetworkGameHost.CleanPlayerName(name), Is.EqualTo(new string('a', 31)));
        }

        [Test]
        public async Task HostPlayerCrash_GameAndOthersCarryOn_AndTheHostRejoins()
        {
            string file = Path.Combine(Path.GetTempPath(), "p4x-tokens-" + Guid.NewGuid().ToString("N") + ".json");
            var tokens = new FactionTokenStore(file);
            tokens.GetOrCreate(_human); tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Loopback, 0);
            host.Start();
            using var admin = new AdminControlHost(_server, host.GetLobby);
            admin.Start();
            try
            {
                var hostPlayer = new MultiplayerAdapter("127.0.0.1", host.Port);
                Assert.That((await hostPlayer.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) })).Success, Is.True);
                var guest = new MultiplayerAdapter("127.0.0.1", host.Port);
                Assert.That((await guest.ConnectAsync(new ConnectRequest { PlayerName = "  Guest Gail ", FactionId = _grey, Credential = tokens.GetOrCreate(_grey) })).Success, Is.True);

                Assert.That(host.GetLobby().Slots.Single(s => s.FactionId == _grey).PlayerName, Is.EqualTo("Guest Gail"));
                hostPlayer.Remote.Dispose();   // the host client crashes: the socket just goes
                Assert.That(SpinWait.SpinUntil(() => !host.GetLobby().Slots.Single(s => s.FactionId == _human).Claimed, 5000), Is.True);

                Assert.That(guest.Remote.GetDesignDataSnapshot(guest.Session), Is.Not.Null, "the guest is still served");
                using (var console = await AdminChannelClient.ConnectAsync(admin.Port, admin.Token))
                    Assert.That((await console.ControlClockAsync(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromHours(6))))!.Success, Is.True);
                Assert.That(_game.TimePulse.Ticklength, Is.EqualTo(TimeSpan.FromHours(6)));

                var back = new MultiplayerAdapter("127.0.0.1", host.Port);
                var r = await back.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) });
                Assert.That(r.Success, Is.True, r.FailureReason);
                await back.DisconnectAsync();
                await guest.DisconnectAsync();
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }
    }

    /// <summary>
    /// A client that drops right after connecting must not stall the others. Found when a host player's socket was disposed while
    /// the guest was still subscribing: the first subscribers after a game starts raced to register the same message type
    /// (a duplicate-key exception that killed the guest's read loop without closing it), so the guest was never answered and the
    /// slot stayed claimed. Needs a fresh publisher each round, so it runs alone.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ConnectionRaceTests : MultiplayerTestBase
    {
        [Test]
        public void ConcurrentFirstSubscribers_BothRegister_AndNeitherThrows()
        {
            const int threads = 8;
            for (int round = 0; round < 200; round++)
            {
                var publisher = new Pulsar4X.Messaging.MessagePublisher();   // a fresh bus, as a new game has
                var hits = new int[threads];
                using var gate = new Barrier(threads);
                Exception? failure = null;
                var workers = Enumerable.Range(0, threads).Select(i => new Thread(() =>
                {
                    Pulsar4X.Messaging.MessagePublisher.MessageHandler h = _ => { Interlocked.Increment(ref hits[i]); return Task.CompletedTask; };
                    try { gate.SignalAndWait(); publisher.Subscribe(Pulsar4X.Messaging.MessageTypes.EntityAdded, h); }
                    catch (Exception e) { failure = e; }
                })).ToList();
                workers.ForEach(t => t.Start());
                workers.ForEach(t => t.Join());
                Assert.That(failure, Is.Null, $"round {round}: {failure}");
                publisher.Publish(Pulsar4X.Messaging.Message.Create(Pulsar4X.Messaging.MessageTypes.EntityAdded)).Wait();
                Assert.That(hits, Is.All.EqualTo(1), $"round {round}: every handler is registered");
            }
        }

        [Test]
        public void AThrowingHandler_DoesNotStopTheLaterOnes_AndTheFaultIsStillReported()
        {
            var publisher = new Pulsar4X.Messaging.MessagePublisher();
            int later = 0, filtered = 0;
            var type = Pulsar4X.Messaging.MessageTypes.FleetReorganized;
            publisher.Subscribe(type, _ => throw new InvalidOperationException("boom"));                        // throws before returning a task
            publisher.Subscribe(type, _ => Task.FromException(new InvalidOperationException("async boom")));
            publisher.Subscribe(type, _ => Task.CompletedTask, _ => throw new InvalidOperationException("filter boom"));
            publisher.Subscribe(type, _ => { Interlocked.Increment(ref later); return Task.CompletedTask; });
            publisher.Subscribe(type, _ => { Interlocked.Increment(ref filtered); return Task.CompletedTask; }, _ => false);
            var task = publisher.Publish(Pulsar4X.Messaging.Message.Create(type));
            Assert.That(later, Is.EqualTo(1), "the handler after the throwing ones still ran");
            Assert.That(filtered, Is.Zero);
            Assert.That(task.IsFaulted, Is.True, "the engine still hears about the faults");
            Assert.That(task.Exception!.InnerExceptions.Select(e => e.Message), Is.EquivalentTo(new[] { "boom", "async boom", "filter boom" }));

            // A handler that unsubscribes itself mid-delivery changes the next delivery, not this one.
            publisher.Clear();
            int first = 0, second = 0;
            Pulsar4X.Messaging.MessagePublisher.MessageHandler h2 = _ => { second++; return Task.CompletedTask; };
            publisher.Subscribe(type, _ => { first++; publisher.Unsubscribe(type, h2); return Task.CompletedTask; });
            publisher.Subscribe(type, h2);
            publisher.Publish(Pulsar4X.Messaging.Message.Create(type)).Wait();
            publisher.Publish(Pulsar4X.Messaging.Message.Create(type)).Wait();
            Assert.That((first, second), Is.EqualTo((2, 1)));
            publisher.Clear();
        }

        [Test]
        public async Task HostPlayerDropsAtOnce_TheGuestStillGetsItsAnswers_AndTheSlotFrees()
        {
            var tokens = new FactionTokenStore();
            tokens.GetOrCreate(_human); tokens.GetOrCreate(_grey);
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Loopback, 0);
            host.Start();
            for (int round = 0; round < 8; round++)
            {
                _game.Messages.Clear();
                var hostPlayer = new MultiplayerAdapter("127.0.0.1", host.Port);
                var guest = new MultiplayerAdapter("127.0.0.1", host.Port);
                var connects = await Task.WhenAll(
                    hostPlayer.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) }),
                    guest.ConnectAsync(new ConnectRequest { FactionId = _grey, Credential = tokens.GetOrCreate(_grey) }));
                Assert.That(connects.All(c => c.Success), Is.True);
                hostPlayer.Remote.Dispose();   // the host client crashes while the guest is still subscribing
                Assert.That(SpinWait.SpinUntil(() => !host.GetLobby().Slots.Single(s => s.FactionId == _human).Claimed, 5000), Is.True,
                    $"round {round}: the host's slot frees");
                guest.Remote.RequestTimeout = TimeSpan.FromSeconds(3);
                Assert.That(guest.Remote.GetDesignDataSnapshot(guest.Session), Is.Not.Null, $"round {round}: the guest is still served");
                await guest.DisconnectAsync();
                Assert.That(SpinWait.SpinUntil(() => !host.GetLobby().Slots.Single(s => s.FactionId == _grey).Claimed, 5000), Is.True);
            }
        }

        [Test]
        public async Task AFaultHandlingOneFrame_ClosesThatConnection_NotJustItsReadLoop()
        {
            var tokens = new FactionTokenStore();
            tokens.GetOrCreate(_human); tokens.GetOrCreate(_grey);
            using var host = new NetworkGameHost(_game, _server, tokens, IPAddress.Loopback, 0);
            host.Start();
            var good = _server.FactionBindingAuthorizer!;
            _server.FactionBindingAuthorizer = (_, _) => throw new InvalidOperationException("boom");
            var victim = new MultiplayerAdapter("127.0.0.1", host.Port);
            var sw = Stopwatch.StartNew();
            var lost = new TaskCompletionSource<bool>();
            victim.Remote.ConnectionLost += () => lost.TrySetResult(true);
            await victim.ConnectAsync(new ConnectRequest { FactionId = _human, Credential = tokens.GetOrCreate(_human) });
            Assert.That(await Task.WhenAny(lost.Task, Task.Delay(3000)), Is.SameAs(lost.Task), "the server closes the faulted connection at once");
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
            _server.FactionBindingAuthorizer = good;   // and the server carries on for everyone else
            var next = new MultiplayerAdapter("127.0.0.1", host.Port);
            Assert.That((await next.ConnectAsync(new ConnectRequest { FactionId = _grey, Credential = tokens.GetOrCreate(_grey) })).Success, Is.True);
            await next.DisconnectAsync();
        }
    }

    /// <summary>Tokens and the admin secret never reach logs or messages.</summary>
    [TestFixture]
    public class TokenHygieneTests
    {
        [Test]
        public void Mask_ShowsFourCharactersAndStars_Only()
        {
            Assert.That(FactionTokenStore.Mask("0123456789abcdef0123456789abcdef"), Is.EqualTo("0123***"));
            Assert.That(FactionTokenStore.Mask("short"), Is.EqualTo("***"));
            Assert.That(FactionTokenStore.Mask(null), Is.EqualTo("***"));
        }

        [Test]
        public void TheTokensFile_IsOwnerOnly_AndLeavesNoTempFileBehind()
        {
            var dir = Path.Combine(Path.GetTempPath(), "p4x-tokens-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, "tokens.json");
                var store = new FactionTokenStore(path);
                var a = store.GetOrCreate(1);
                var b = store.GetOrCreate(2);
                if (!OperatingSystem.IsWindows())
                    Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.That(Directory.GetFiles(dir).Select(Path.GetFileName), Is.EqualTo(new[] { "tokens.json" }), "the temp file was moved, not left");
                var reloaded = new FactionTokenStore(path);
                Assert.That((reloaded.Validate(1, a), reloaded.Validate(2, b)), Is.EqualTo((true, true)));
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        [Test]
        public void RecordsThatHoldASecret_DoNotPrintIt()
        {
            const string secret = "s3cr3t-token-value-0123456789";
            var text = string.Join("|", new ConnectRequest { Credential = secret, FactionId = 3 }.ToString(), new AdminHello(secret).ToString(),
                new AdminHandoff(1, "127.0.0.1", 5, secret, 9, 4200).ToString());
            Assert.That(text, Does.Not.Contain(secret));
            Assert.That(text, Does.Contain("FactionId = 3"));
            Assert.That(new ConnectRequest { Credential = secret }, Is.EqualTo(new ConnectRequest { Credential = secret }), "equality is unchanged");
        }
    }

    /// <summary>
    /// The real Pulsar4X.Server.Host process: stopping it saves (SIGTERM, admin Shutdown), the admin handoff file, and the
    /// chunk scheduler started from the save's own policy. Opt-in (it spawns processes): PULSAR4X_HOST_SMOKE=1 and
    /// PULSAR4X_SERVER_HOST=&lt;path to Pulsar4X.Server.Host.dll or apphost&gt;.
    /// </summary>
    [TestFixture]
    public class ServerHostStopSavesTests
    {
        private string _dir = null!;
        private Process? _proc;

        [SetUp]
        public void Setup()
        {
            if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1" || Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST") is not { Length: > 0 })
                Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to run the server process tests.");
            _dir = Path.Combine(Path.GetTempPath(), "p4x-stop-save-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (_proc is { HasExited: false }) _proc.Kill(); } catch (InvalidOperationException) { }
            _proc?.Dispose();
            try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private string WriteSave(TimePolicy? policy = null)
        {
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            var human = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).First();
            var known = (game.Factions[human].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb28) ? gdb28 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).KnownSystems;
            if (!known.Contains(game.Systems[0].ID)) known.Add(game.Systems[0].ID);
            game.LocalHumanFactionId = human;
            if (policy != null) game.TimePolicy = policy;
            string save = Path.Combine(_dir, "game.sav");
            Game.SaveToFile(game, save);
            return save;
        }

        private AdminHandoff Start(string save, params string[] extra)
        {
            string exe = Environment.GetEnvironmentVariable("PULSAR4X_SERVER_HOST")!;
            var psi = new ProcessStartInfo(exe.EndsWith(".dll") ? "dotnet" : exe) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = _dir };
            if (exe.EndsWith(".dll")) psi.ArgumentList.Add(exe);
            foreach (var a in new[] { "--save", save, "--mods", Path.GetFullPath("Data"), "--port", "0", "--bind", "127.0.0.1",
                         "--tokens", Path.Combine(_dir, "tokens.json"), "--admin-file", Path.Combine(_dir, "admin.json") }.Concat(extra))
                psi.ArgumentList.Add(a);
            _proc = Process.Start(psi)!;
            _output = new System.Text.StringBuilder();
            _proc.OutputDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.ErrorDataReceived += (_, e) => { lock (_output) _output.AppendLine(e.Data); };
            _proc.BeginOutputReadLine(); _proc.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            AdminHandoff? h = null;
            while (sw.Elapsed < TimeSpan.FromSeconds(120) && (h = AdminChannelClient.ReadHandoff(Path.Combine(_dir, "admin.json"))) == null && !_proc.HasExited) Thread.Sleep(200);
            Assert.That(h, Is.Not.Null, "no admin handoff file; output:\n" + Output());
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(Path.Combine(_dir, "admin.json")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            return h!;
        }

        private System.Text.StringBuilder _output = new();
        private string Output() { lock (_output) return _output.ToString(); }

        private static async Task StepADay(AdminChannelClient c)
        {
            Assert.That((await c.ControlClockAsync(new AdminClockRequest(AdminClockAction.StepOnce, TimeSpan.FromDays(1))))!.Success, Is.True);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(60))
            {
                var clk = await c.GetClockAsync();
                if (clk is { Running: false } && clk.GameTimeUtc >= new DateTime(2050, 1, 2)) return;
                await Task.Delay(200);
            }
            Assert.Fail("the step did not finish");
        }

        [Test]
        public async Task Sigterm_SavesThePlay_ThenExits()
        {
            if (OperatingSystem.IsWindows()) Assert.Ignore("SIGTERM is Unix only.");
            var save = WriteSave();
            var h = Start(save);
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token)) await StepADay(c);
            Process.Start("kill", $"-TERM {_proc!.Id}")!.WaitForExit();
            Assert.That(_proc.WaitForExit(60_000), Is.True, Output());
            Assert.That(_proc.ExitCode, Is.EqualTo(0), Output());
            Assert.That(Game.LoadFromFile(save).TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(new DateTime(2050, 1, 2)), Output());
            Assert.That(File.Exists(Path.Combine(_dir, "admin.json")), Is.False, "handoff removed on exit");
            Assert.That(Output(), Does.Not.Contain(h.Token), "the admin token is never printed");
        }

        [Test]
        public async Task AdminShutdown_SavesThePlay_ThenExits()
        {
            var save = WriteSave();
            var h = Start(save);
            using (var c = await AdminChannelClient.ConnectAsync(h.Port, h.Token))
            {
                await StepADay(c);
                var r = await c.ShutdownAsync();
                Assert.That(r!.Success, Is.True, r.Reason);
            }
            Assert.That(_proc!.WaitForExit(60_000), Is.True, Output());
            Assert.That(Game.LoadFromFile(save).TimePulse.GameGlobalDateTime, Is.GreaterThanOrEqualTo(new DateTime(2050, 1, 2)));
        }

        [Test]
        public async Task ServerOutput_ContainsNoFactionToken_AndNoAdminToken_ButStillListsTheSlots()
        {
            var save = WriteSave();
            var h = Start(save);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(30) && !Output().Contains("listening on")) await Task.Delay(100);
            var tokens = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, "tokens.json"))).RootElement
                .EnumerateObject().Select(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString()! : p.Value.ToString()).ToList();
            Assert.That(tokens, Is.Not.Empty);
            var output = Output();
            foreach (var t in tokens.Where(t => t.Length >= 16)) Assert.That(output, Does.Not.Contain(t), "a faction token in the server output");
            Assert.That(output, Does.Not.Contain(h.Token), "the admin token in the server output");
            Assert.That(output, Does.Match(@"slot faction \d+: token \w{4}\*\*\*"), "the slot line keeps its shape, masked");
            Assert.That(Pulsar4X.Client.Hosting.ServerHostLog.TryParseSlot(output.Split('\n').First(l => l.StartsWith("slot faction")), out _), Is.True, "the client still reads the slot id");
        }

        [Test]
        public void ChunkScheduler_StartsFromTheSavesOwnPolicy()
        {
            var save = WriteSave(new TimePolicy { Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(7), DailyAt = "03:00" } });
            Start(save);   // no --chunk-* flags
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(30) && !Output().Contains("next chunk:")) Thread.Sleep(200);
            Assert.That(Output(), Does.Contain("scheduled chunks: 7 game days daily at 03:00"));
            Assert.That(Output(), Does.Contain("next chunk:"));
        }
    }
}
