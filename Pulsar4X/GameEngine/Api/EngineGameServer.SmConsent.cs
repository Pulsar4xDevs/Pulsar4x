using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Extensions;

namespace Pulsar4X.Engine.Api
{
    // In-client hosting (docs/plans/in-client-hosting.md): the host console's admin authority, the SM consent policy and
    // vote, and the SM action log. The vote follows the halt-vote pattern (ReadyToResume / ResumeIfAllReady): a command
    // per answer, a status record pushed to every session, a server timer on Clock. Unlike max pause, the timeout
    // refuses: nobody who walked away can be counted as a yes.
    public sealed partial class EngineGameServer
    {
        private readonly object _smLock = new();
        private SmVoteRecord? _smVote;          // the open vote, or the last one (kept so a late status read sees the result)
        private SmAccessState _smState = SmAccessState.Off;
        private SmActionKind? _smAction;
        private readonly List<Action<GameEventEnvelope>> _adminSinks = new();

        private sealed class SmVoteRecord
        {
            public Guid Id;
            public SmActionKind Action;
            public SmConsentPolicy Policy = new();
            public HashSet<int> Eligible = new();
            public Dictionary<int, SmVoteChoice> Votes = new();
            public int Needed;
            public DateTime DeadlineUtc;
            public SmVoteState State;
            public ITimer? Timer;
            public bool OutcomeLogged;
            /// <summary>Players other than the host were asked (a prompt was on their screens).</summary>
            public bool Prompted;
            public readonly System.Threading.Tasks.TaskCompletionSource<bool> Decided = new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

            public int Approvals => Votes.Values.Count(v => v is SmVoteChoice.Approve or SmVoteChoice.HostApproves);
            public int Declines => Votes.Values.Count(v => v is SmVoteChoice.Decline or SmVoteChoice.Disconnected);
            public int Pending => Eligible.Count(f => !Votes.ContainsKey(f));
        }

        /// <summary>
        /// After a vote that prompted players ends <see cref="SmVoteState.Refused"/>, <see cref="SmVoteState.TimedOut"/> or
        /// <see cref="SmVoteState.Cancelled"/>, the host may not request SM again for this long (default 2 minutes; zero turns it off).
        /// A cancel while nobody had been prompted (the empty-server wait) and an approval do not start it. Not saved.
        /// </summary>
        public TimeSpan SmRequestCooldown { get; set; } = TimeSpan.FromMinutes(2);
        private DateTime _smCooldownUntil = DateTime.MinValue;

        // ----- admin authority (the host console over the admin channel) -----

        private PlayerSession _adminSession;

        /// <summary>The session the admin channel acts through: host authority for the clock and policies, bound to no player
        /// faction (it rides the GameMaster id but is not an SM session and sees nothing). Created on first use.</summary>
        private PlayerSession AdminSession()
        {
            lock (_smLock)
            {
                if (_adminSession.SessionId == Guid.Empty)
                {
                    _adminSession = new PlayerSession(Guid.NewGuid(), _game.GameMasterFaction.Id);
                    _sessions[_adminSession.SessionId] = new SessionRecord(_adminSession.FactionId, false, IsAdmin: true);
                }
                return _adminSession;
            }
        }

        /// <summary>Clock control with host authority (pause, start, step, speed; what the time policy allows the host).
        /// For the admin channel only: it has no faction session.</summary>
        public void AdminSetTimeControl(TimeControlRequest request)
        {
            if (request is null) return;
            if (SmHoldsClock && request.Action is TimeControlAction.Start or TimeControlAction.StepOnce or TimeControlAction.RunChunkNow) return;   // held by a paused SM session
            SetTimeControl(AdminSession(), request);
        }

        public CommandResult AdminSetTimePolicy(TimePolicy policy)
            => SetTimePolicy(AdminSession(), new SetTimePolicyCommand(0, policy));

        public CommandResult AdminSetSmConsentPolicy(SmConsentPolicy policy)
            => SetSmConsentPolicy(AdminSession(), policy);

        /// <summary>The saved SM consent threshold.</summary>
        public SmConsentPolicy SmConsentPolicy => _game.SmConsentPolicy;

        /// <summary>Spoiler-free status for the console. <paramref name="lobby"/> supplies slot names and claims.</summary>
        public AdminStatus GetAdminStatus(LobbyInfo? lobby)
        {
            int host = _game.EffectiveHostFactionId;
            var slots = (lobby?.Slots ?? Array.Empty<LobbySlot>())
                .Select(s => new AdminSlot(s.FactionId, s.Name, s.Claimed, s.FactionId == host)).ToList();
            var pause = BuildPauseStatus(host);
            SmAccessState state; SmActionKind? action; SmVoteStatus? vote;
            lock (_smLock) { state = _smState; action = _smAction; vote = _smVote == null ? null : BuildSmVoteStatus(_smVote, null); }
            return new AdminStatus(lobby?.GameName ?? _game.Name ?? "Pulsar4X", _game.TimePulse.GameGlobalDateTime, _game.TimePulse.IsRunning,
                _game.TimePolicy, _game.SmConsentPolicy, slots, ConnectedHumanFactions().Count,
                pause.PausedBy.Count > 0 || pause.Slowed || pause.Chunk != null ? pause : null,
                state, action, vote, Clock.GetUtcNow().UtcDateTime, _game.NewEmpires, PendingNewEmpires);
        }

        /// <summary>Admin-channel push feed: SM votes (CanVote false), SM log lines, and policy changes. Dispose to stop.</summary>
        public IDisposable SubscribeAdmin(Action<GameEventEnvelope> sink)
        {
            lock (_smLock) _adminSinks.Add(sink);
            return new AdminSubscription(this, sink);
        }

        private sealed class AdminSubscription : IDisposable
        {
            private readonly EngineGameServer _server; private readonly Action<GameEventEnvelope> _sink;
            public AdminSubscription(EngineGameServer s, Action<GameEventEnvelope> sink) { _server = s; _sink = sink; }
            public void Dispose() { lock (_server._smLock) _server._adminSinks.Remove(_sink); }
        }

        private void SendToAdmins(GameEventEnvelope evt)
        {
            Action<GameEventEnvelope>[] sinks;
            lock (_smLock) sinks = _adminSinks.ToArray();
            foreach (var s in sinks) { try { s(evt); } catch { /* a dead console must not break the game */ } }
        }

        // ----- policy -----

        private CommandResult SetSmConsentPolicy(PlayerSession session, SmConsentPolicy? policy)
        {
            if (!IsHost(session)) return CommandResult.Reject("Only the host can change the SM consent threshold.");
            if (policy is null) return CommandResult.Reject("No policy given.");
            if (policy.Validate() is { } why) return CommandResult.Reject(why);
            _game.SmConsentPolicy = policy;   // an open vote keeps the threshold it started with
            var evt = new GameEventEnvelope(GameEventType.SmConsentPolicyChanged, SmPolicy: policy);
            foreach (var sub in SnapshotSubscriptions()) sub.Send(evt);
            SendToAdmins(evt);
            AppendSmLog(new SmLogEntry { Kind = SmLogKind.PolicyChanged, Mode = policy.Mode, Percent = PercentOrNull(policy) });
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        private static int? PercentOrNull(SmConsentPolicy p) => p.Mode == SmConsentMode.Percent ? p.Percent : null;

        // ----- the vote -----

        /// <summary>
        /// The host asks for SM. Under <see cref="SmConsentMode.None"/> it is approved at once (no prompt, no wait). Otherwise:
        /// if a non-host player is connected, a vote of the human factions connected right now opens (the host faction's own player,
        /// if connected, counts as yes); if nobody but the host is, the request waits for the empty-server timer
        /// (<see cref="SmConsentPolicy.EmptyServerWaitSeconds"/>, 0 = no wait) and a player connecting turns it into the vote.
        /// Fails while a vote is open or SM is already granted. The result's Outcome is Pending while undecided.
        /// </summary>
        public AdminSmRequestResult AdminRequestSm(SmActionKind action)
        {
            if (!Enum.IsDefined(action)) return new AdminSmRequestResult(false, "Unknown SM action.", null);
            var policy = _game.SmConsentPolicy;
            // A host-only host plays no empire: watching (Observe) needs nobody's consent. Reveal and Edit still do.
            if (_game.NewEmpires.HostOnly && action == SmActionKind.Observe) policy = policy with { Mode = SmConsentMode.None };
            SmVoteRecord vote;
            bool waiting;
            lock (_smLock)
            {
                if (_smState == SmAccessState.Voting) return new AdminSmRequestResult(false, "An SM vote is already open.", BuildSmVoteStatus(_smVote!, null));
                if (_smState is SmAccessState.Approved or SmAccessState.Entered) return new AdminSmRequestResult(false, "SM is already granted.", null);
                var left = _smCooldownUntil - Clock.GetUtcNow().UtcDateTime;
                if (left > TimeSpan.Zero)
                {
                    int secs = (int)Math.Ceiling(left.TotalSeconds);
                    return new AdminSmRequestResult(false, $"The players were just asked. You can ask again in {secs} s.", null, RetryAfterSeconds: secs);
                }
                vote = new SmVoteRecord { Id = Guid.NewGuid(), Action = action, Policy = policy, State = SmVoteState.Open };
                waiting = policy.Mode != SmConsentMode.None && policy.EmptyServerWaitSeconds > 0 && NonHostPlayersConnected().Count == 0;
                _smVote = vote;
                _smState = SmAccessState.Voting;
                _smAction = action;
                if (waiting)
                {
                    vote.State = SmVoteState.WaitingForPlayers;
                    vote.DeadlineUtc = Clock.GetUtcNow().UtcDateTime.AddSeconds(policy.EmptyServerWaitSeconds);
                    var wait = vote.DeadlineUtc - Clock.GetUtcNow().UtcDateTime;
                    vote.Timer = Clock.CreateTimer(_ => OnSmEmptyWaitElapsed(vote), null, wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
                }
                else BeginVoting(vote);
            }
            AppendSmLog(new SmLogEntry { Kind = SmLogKind.Requested, Action = action, Mode = policy.Mode, Percent = PercentOrNull(policy),
                Needed = vote.Needed, Eligible = vote.Eligible.Count, Approvals = 0 });
            if (waiting) AppendSmLog(new SmLogEntry { Kind = SmLogKind.WaitingForPlayers, Action = action });
            else FinishBeginVoting(vote);
            BroadcastSmVote(vote);
            SmVoteStatus status; lock (_smLock) status = BuildSmVoteStatus(vote, null);
            return new AdminSmRequestResult(true, null, status, OutcomeOf(status.State));
        }

        // Connected human players other than the host faction's (SM and admin sessions are never counted).
        private HashSet<int> NonHostPlayersConnected()
        {
            var connected = ConnectedHumanFactions();
            if (_game.HasHumanFaction) connected.Remove(_game.EffectiveHostFactionId);
            return connected;
        }

        // Under _smLock. Starts the normal vote now: voters = the human factions connected at this moment, the threshold applies to
        // them, and the vote's timeout starts here. The host faction's own player (if connected) is recorded as yes by
        // FinishBeginVoting, outside the lock.
        private void BeginVoting(SmVoteRecord vote)
        {
            var policy = vote.Policy;
            vote.Timer?.Dispose();
            vote.Timer = null;
            vote.Eligible = policy.Mode == SmConsentMode.None ? new HashSet<int>() : ConnectedHumanFactions();
            vote.Needed = policy.ApprovalsNeeded(vote.Eligible.Count);
            vote.State = SmVoteState.Open;
            vote.DeadlineUtc = Clock.GetUtcNow().UtcDateTime.AddSeconds(policy.TimeoutSeconds);
            vote.Prompted = vote.Eligible.Any(f => !_game.HasHumanFaction || f != _game.EffectiveHostFactionId);
        }

        // Host's own yes, an immediate decision if the counts already settle it, else the timeout timer, then the log line.
        private void FinishBeginVoting(SmVoteRecord vote)
        {
            int host = _game.EffectiveHostFactionId;
            if (_game.HasHumanFaction && vote.Eligible.Contains(host))
                RecordSmVote(vote, host, SmVoteChoice.HostApproves);
            lock (_smLock)
            {
                if (vote.State == SmVoteState.Open)
                {
                    if (Evaluate(vote) is { } outcome) Resolve(vote, outcome);
                    else
                    {
                        var wait = vote.DeadlineUtc - Clock.GetUtcNow().UtcDateTime;
                        vote.Timer = Clock.CreateTimer(_ => OnSmVoteTimeout(vote), null, wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
                    }
                }
            }
            FlushSmResolution(vote);
        }

        // The empty-server timer ran out: still nobody (else the vote would have begun), so it passes, with no vote.
        private void OnSmEmptyWaitElapsed(SmVoteRecord vote)
        {
            lock (_smLock)
            {
                if (vote.State != SmVoteState.WaitingForPlayers || _smVote != vote) return;
                if (NonHostPlayersConnected().Count > 0) { /* a connect raced the timer: let it begin the vote */ return; }
                Resolve(vote, SmVoteState.ApprovedEmptyServer);
            }
            FlushSmResolution(vote);
            BroadcastSmVote(vote);
        }

        // A session just bound to a faction (Connect). During the empty-server wait a non-host human player turns the request
        // into the normal vote; they get the prompt when they subscribe (initial state) and the timeout starts now.
        private void SmOnSessionJoined(int factionId)
        {
            SmVoteRecord? vote;
            lock (_smLock)
            {
                vote = _smVote;
                if (vote == null || vote.State != SmVoteState.WaitingForPlayers) return;
                if (!_game.IsHumanFaction(factionId) || factionId == _game.GameMasterFaction.Id) return;
                if (_game.HasHumanFaction && factionId == _game.EffectiveHostFactionId) return;
                BeginVoting(vote);
            }
            AppendSmLog(new SmLogEntry { Kind = SmLogKind.VoteStarted, Action = vote.Action, Approvals = 0, Needed = vote.Needed, Eligible = vote.Eligible.Count });
            FinishBeginVoting(vote);
            BroadcastSmVote(vote);
        }

        /// <summary><see cref="AdminRequestSm"/>, completing only when the request is decided (the admin op's reply when the
        /// console asked to wait). The wait can be as long as the empty-server wait; nothing here times out.</summary>
        public async System.Threading.Tasks.Task<AdminSmRequestResult> AdminRequestSmAsync(SmActionKind action)
        {
            var started = AdminRequestSm(action);
            if (!started.Success || started.Vote == null) return started with { Outcome = SmAccessOutcome.Failed };
            SmVoteRecord? vote;
            lock (_smLock) vote = _smVote != null && _smVote.Id == started.Vote.RequestId ? _smVote : null;
            if (vote != null) await vote.Decided.Task.ConfigureAwait(false);
            SmVoteStatus final;
            lock (_smLock) final = vote != null ? BuildSmVoteStatus(vote, null) : started.Vote;
            return new AdminSmRequestResult(true, null, final, OutcomeOf(final.State));
        }

        public static SmAccessOutcome OutcomeOf(SmVoteState state) => state switch
        {
            SmVoteState.Approved => SmAccessOutcome.Approved,
            SmVoteState.TimedOut => SmAccessOutcome.TimedOut,
            SmVoteState.Cancelled => SmAccessOutcome.Cancelled,
            SmVoteState.Refused => SmAccessOutcome.Declined,
            SmVoteState.ApprovedEmptyServer => SmAccessOutcome.ApprovedEmptyServer,
            SmVoteState.Open or SmVoteState.WaitingForPlayers => SmAccessOutcome.Pending,
            _ => SmAccessOutcome.Failed,
        };

        /// <summary>The clock as the console sees it: running, date, tick length, and whether an event halt is waiting on Ready.</summary>
        public AdminClock GetAdminClock()
        {
            var tp = _game.TimePulse;
            bool byVote = !tp.IsRunning && tp.PausedFactionIds().Any(_game.IsHumanFaction);
            return new AdminClock(tp.IsRunning, tp.GameGlobalDateTime, tp.Ticklength, byVote);
        }

        /// <summary>Clock control in the console's terms (Resume = the host's Start, which also overrides waiting for Ready).</summary>
        public bool AdminControlClock(AdminClockRequest request)
        {
            if (request is null) return false;
            TimeControlRequest? tc = request.Action switch
            {
                AdminClockAction.Pause => new TimeControlRequest(TimeControlAction.Pause),
                AdminClockAction.Resume => new TimeControlRequest(TimeControlAction.Start),
                AdminClockAction.StepOnce => new TimeControlRequest(TimeControlAction.StepOnce, StepLength: request.Step),
                AdminClockAction.SetStep when request.Step is { } st && st > TimeSpan.Zero && st <= MaxRequestedTickLength
                    => new TimeControlRequest(TimeControlAction.SetTickLength, TickLength: st),
                _ => null,
            };
            if (tc == null) return false;
            AdminSetTimeControl(tc);
            return true;
        }

        /// <summary>The host withdraws an open request (or its console dropped). Logged as Cancelled.</summary>
        public CommandResult AdminCancelSm()
        {
            SmVoteRecord? vote;
            lock (_smLock)
            {
                vote = _smVote;
                if (_smState != SmAccessState.Voting || vote == null || !IsPending(vote.State))
                    return CommandResult.Reject("No SM vote is open.");
                Resolve(vote, SmVoteState.Cancelled);
            }
            FlushSmResolution(vote);
            BroadcastSmVote(vote);
            return CommandResult.Ok(vote.Id.ToString("N"));
        }

        /// <summary>After approval and the console's own local confirm: the console is now in SM. Logged as Entered.</summary>
        public CommandResult AdminEnterSm()
        {
            SmActionKind action;
            lock (_smLock)
            {
                if (_smState == SmAccessState.Entered) return CommandResult.Reject("Already in SM.");
                if (_smState != SmAccessState.Approved || _smAction is not { } a) return CommandResult.Reject("SM has not been approved.");
                _smState = SmAccessState.Entered;
                action = a;
            }
            // Reveal and Edit hold the clock paused for the whole session; Observe leaves it alone.
            if (action == SmActionKind.Observe) AppendSmLog(new SmLogEntry { Kind = SmLogKind.ObserveEntered, Action = action });
            else
            {
                if (!SmHoldClock())
                {
                    lock (_smLock) if (_smState == SmAccessState.Entered) _smState = SmAccessState.Approved;   // still approved: try again or leave
                    return CommandResult.Reject("The game did not stop in time to enter SM; try again.");
                }
                AppendSmLog(new SmLogEntry { Kind = SmLogKind.Entered, Action = action });
            }
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>Leave SM (or give up an approval not yet used). Logged as Left when the console was in SM.</summary>
        public CommandResult AdminLeaveSm()
        {
            SmActionKind? action; bool wasIn;
            lock (_smLock)
            {
                if (_smState is not (SmAccessState.Approved or SmAccessState.Entered)) return CommandResult.Reject("Not in SM.");
                wasIn = _smState == SmAccessState.Entered;
                action = _smAction;
                _smState = SmAccessState.Off;
                _smAction = null;
            }
            SmDropSnapshot();
            SmReleaseClock();   // a paused session puts the clock back as it was; Observe never held it
            if (wasIn) AppendSmLog(new SmLogEntry { Kind = action == SmActionKind.Observe ? SmLogKind.ObserveLeft : SmLogKind.Left, Action = action ?? SmActionKind.Reveal });
            return CommandResult.Ok(Guid.NewGuid().ToString("N"));
        }

        /// <summary>The admin connection went away: an open vote is cancelled and SM ends. The game keeps running.</summary>
        public void AdminConnectionLost()
        {
            AdminCancelSm();
            AdminLeaveSm();
        }

        public IReadOnlyList<SmLogEntry> SmLogEntries()
        {
            lock (_smLock) { ScrubSmLogVotes(); return _game.SmLog.ToList(); }
        }

        private CommandResult SmVote(PlayerSession session, SmConsentVoteCommand cmd)
        {
            if (_sessions.TryGetValue(session.SessionId, out var rec) && (rec.IsSpaceMaster || rec.IsAdmin))
                return CommandResult.Reject("Only players vote on SM.");
            SmVoteRecord? vote;
            lock (_smLock)
            {
                vote = _smVote;
                if (vote == null || vote.Id != cmd.RequestId || vote.State != SmVoteState.Open) return CommandResult.Reject("That SM vote is not open.");
                if (!vote.Eligible.Contains(session.FactionId)) return CommandResult.Reject("Only players connected when the vote opened can vote.");
                if (vote.Votes.ContainsKey(session.FactionId)) return CommandResult.Reject("Already voted.");
            }
            RecordSmVote(vote, session.FactionId, cmd.Approve ? SmVoteChoice.Approve : SmVoteChoice.Decline);
            lock (_smLock) if (vote.State == SmVoteState.Open && Evaluate(vote) is { } outcome) Resolve(vote, outcome);
            FlushSmResolution(vote);
            BroadcastSmVote(vote);
            return CommandResult.Ok(vote.Id.ToString("N"));
        }

        private void RecordSmVote(SmVoteRecord vote, int factionId, SmVoteChoice choice)
        {
            lock (_smLock)
            {
                if (vote.State != SmVoteState.Open || vote.Votes.ContainsKey(factionId)) return;
                vote.Votes[factionId] = choice;
            }
            // "A player voted", nothing more: no choice and no running counts, which with a few players and the timestamps
            // would say who voted no. The tallies appear once, on the outcome line.
            AppendSmLog(new SmLogEntry { Kind = SmLogKind.Voted, Action = vote.Action });
        }

        private static bool IsPending(SmVoteState s) => s is SmVoteState.Open or SmVoteState.WaitingForPlayers;

        // Pass the moment enough said yes. A vote that can no longer pass is NOT refused at once (the instant of a refusal
        // would show who said no): it stays open, tallies hidden, until every eligible player has answered (a dropped player
        // counts as an answered no) or the timeout ends it (TimedOut), whichever comes first. Null = still open.
        private static SmVoteState? Evaluate(SmVoteRecord v)
        {
            if (v.Approvals >= v.Needed) return SmVoteState.Approved;
            if (v.Pending == 0) return SmVoteState.Refused;
            return null;
        }

        // Under _smLock. The log line and the broadcast follow in FlushSmResolution, outside the lock.
        private void Resolve(SmVoteRecord v, SmVoteState outcome)
        {
            v.State = outcome;
            v.Timer?.Dispose();
            v.Timer = null;
            bool granted = outcome is SmVoteState.Approved or SmVoteState.ApprovedEmptyServer;
            _smState = granted ? SmAccessState.Approved : SmAccessState.Off;
            if (!granted) _smAction = null;
        }

        private void FlushSmResolution(SmVoteRecord v)
        {
            lock (_smLock)
            {
                if (IsPending(v.State) || v.OutcomeLogged) return;
                v.OutcomeLogged = true;
                // Players who were prompted and did not grant it are not asked again straight away (a host could otherwise re-prompt
                // endlessly). A cancel counts too once a prompt was shown: request-then-cancel would re-prompt just the same.
                if (v.Prompted && v.State is SmVoteState.Refused or SmVoteState.TimedOut or SmVoteState.Cancelled && SmRequestCooldown > TimeSpan.Zero)
                    _smCooldownUntil = Clock.GetUtcNow().UtcDateTime + SmRequestCooldown;
            }
            v.Decided.TrySetResult(true);
            var kind = v.State switch
            {
                SmVoteState.Approved => SmLogKind.Approved,
                SmVoteState.ApprovedEmptyServer => SmLogKind.ApprovedEmptyServer,
                SmVoteState.TimedOut => SmLogKind.TimedOut,
                SmVoteState.Cancelled => SmLogKind.Cancelled,
                _ => SmLogKind.Refused,
            };
            AppendSmLog(new SmLogEntry { Kind = kind, Action = v.Action, Approvals = v.Approvals, Needed = v.Needed, Eligible = v.Eligible.Count });
        }

        private void OnSmVoteTimeout(SmVoteRecord vote)
        {
            lock (_smLock)
            {
                if (vote.State != SmVoteState.Open || _smVote != vote) return;
                Resolve(vote, SmVoteState.TimedOut);   // whoever has not voted counts as no
            }
            FlushSmResolution(vote);
            BroadcastSmVote(vote);
        }

        // A faction's last session went away mid-vote before it voted: that is a no.
        private void SmOnSessionLeft(int factionId)
        {
            SmVoteRecord? vote;
            lock (_smLock)
            {
                vote = _smVote;
                if (vote == null || vote.State != SmVoteState.Open || !vote.Eligible.Contains(factionId) || vote.Votes.ContainsKey(factionId)) return;
            }
            if (ConnectedHumanFactions().Contains(factionId)) return;   // a reconnect replaced the connection: still here
            RecordSmVote(vote, factionId, SmVoteChoice.Disconnected);
            lock (_smLock) if (vote.State == SmVoteState.Open && Evaluate(vote) is { } outcome) Resolve(vote, outcome);
            FlushSmResolution(vote);
            BroadcastSmVote(vote);
        }

        // Under _smLock (or with the record no longer changing). While the vote is pending nobody, the console included, gets the
        // yes/no tallies (Approvals = Declines = 0, TalliesHidden): only how many have still to answer (Pending). A tally that
        // moves as each player answers says who voted which way. The tallies are filled in once the vote is decided.
        private SmVoteStatus BuildSmVoteStatus(SmVoteRecord v, int? viewerFactionId)
        {
            bool eligible = viewerFactionId is { } f && v.Eligible.Contains(f);
            SmVoteChoice? mine = viewerFactionId is { } g && v.Votes.TryGetValue(g, out var c) ? c : null;
            bool hidden = IsPending(v.State);
            return new SmVoteStatus(v.Id, v.State, v.Action, SmRequesterRole.Host, v.Policy.Mode, v.Policy.Percent,
                v.Eligible.Count, v.Needed, hidden ? 0 : v.Approvals, hidden ? 0 : v.Declines, v.Pending, v.DeadlineUtc, Clock.GetUtcNow().UtcDateTime,
                CanVote: eligible && mine == null && v.State == SmVoteState.Open, YourVote: mine, EmptyServerWaitSeconds: v.Policy.EmptyServerWaitSeconds,
                TalliesHidden: hidden);
        }

        // Saves written before votes were anonymised hold each vote's choice and running counts: drop them. Under _smLock.
        private void ScrubSmLogVotes()
        {
            var log = _game.SmLog;
            for (int i = 0; i < log.Count; i++)
                if (log[i].Kind == SmLogKind.Voted && (log[i].Vote != null || log[i].Approvals != null || log[i].Needed != null || log[i].Eligible != null))
                    log[i] = log[i] with { Vote = null, Approvals = null, Needed = null, Eligible = null };
        }

        private void BroadcastSmVote(SmVoteRecord v)
        {
            if (v.Policy.Mode == SmConsentMode.None) return;   // no vote, no prompt: the log says what happened
            foreach (var sub in SnapshotSubscriptions())
            {
                SmVoteStatus status; lock (_smLock) status = BuildSmVoteStatus(v, sub.FactionId);
                sub.Send(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: status));
            }
            SmVoteStatus forAdmin; lock (_smLock) forAdmin = BuildSmVoteStatus(v, null);
            SendToAdmins(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: forAdmin));
        }

        // ----- the log -----

        private void AppendSmLog(SmLogEntry entry)
        {
            SmLogEntry stamped;
            lock (_smLock)
            {
                ScrubSmLogVotes();
                var log = _game.SmLog;
                int seq = log.Count == 0 ? 1 : log[^1].Sequence + 1;
                stamped = entry with { Sequence = seq, RealUtc = Clock.GetUtcNow().UtcDateTime, GameDate = _game.TimePulse.GameGlobalDateTime,
                    Requester = SmRequesterRole.Host };
                log.Add(stamped);
                if (log.Count > Game.MaxSmLogEntries) log.RemoveRange(0, log.Count - Game.MaxSmLogEntries);
            }
            var evt = new GameEventEnvelope(GameEventType.SmLog, SmLog: new[] { stamped });
            foreach (var sub in SnapshotSubscriptions()) sub.Send(evt);
            SendToAdmins(evt);
        }

        /// <summary>Most recent SM log lines a new subscriber gets as its backlog.</summary>
        public const int SmLogBacklog = 100;

        private void PushInitialSmState(PlayerSession session, Action<GameEventEnvelope> sink)
        {
            sink(new GameEventEnvelope(GameEventType.SmConsentPolicyChanged, SmPolicy: _game.SmConsentPolicy));
            SmLogEntry[] backlog; SmVoteStatus? open = null;
            lock (_smLock)
            {
                ScrubSmLogVotes();
                backlog = _game.SmLog.Skip(Math.Max(0, _game.SmLog.Count - SmLogBacklog)).ToArray();
                if (_smVote is { } v && IsPending(v.State)) open = BuildSmVoteStatus(v, session.FactionId);
            }
            if (backlog.Length > 0) sink(new GameEventEnvelope(GameEventType.SmLog, SmLog: backlog));
            if (open != null) sink(new GameEventEnvelope(GameEventType.SmConsentVote, SmVote: open));
        }

        private void DisposeSmConsent()
        {
            lock (_smLock)
            {
                _smVote?.Timer?.Dispose();
                _adminSinks.Clear();
                if (_smHolding) { _smHolding = false; _game.TimePulse.HoldReason = null; }
            }
        }
    }
}
