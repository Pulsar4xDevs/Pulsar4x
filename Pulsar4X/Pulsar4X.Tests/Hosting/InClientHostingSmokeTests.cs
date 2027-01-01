using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api.Clients;
using Pulsar4X.Api.Net;
using Pulsar4X.Client.Hosting;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>
    /// Starts a real Pulsar4X.Server.Host child on a free high loopback port through <see cref="HostingSession"/>: lobby, tokens,
    /// join with a token, reattach, the admin handoff (getClock, pause/resume, SM threshold, a consent request under no-vote,
    /// the SM log), and Stop through admin Shutdown saving the file, then the kill fallback when the admin channel is not
    /// reachable. Opt-in (it spawns processes): set PULSAR4X_HOST_SMOKE=1 and PULSAR4X_SERVER_HOST to the built server. Only
    /// the pids this test started are ever killed.
    /// </summary>
    [TestFixture]
    public class InClientHostingSmokeTests
    {
        private string _dir = null!;
        private HostingSession? _session;
        private HostedServerRecord? _started;
        private int _npcFactionsInSave;

        [SetUp]
        public void SetUp()
        {
            if (Environment.GetEnvironmentVariable("PULSAR4X_HOST_SMOKE") != "1")
                Assert.Ignore("Set PULSAR4X_HOST_SMOKE=1 (and PULSAR4X_SERVER_HOST) to run the hosting smoke tests.");
            _dir = Path.Combine(Path.GetTempPath(), "p4x-host-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            // Only ever the pid this test started.
            if (_started != null) ServerProcessManager.Stop(_started, out _);
            _session?.Dismiss();
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        private string MakeSave(out SaveHumanFactions factions)
        {
            var game = TestingUtilities.CreateTestUniverse(1, new DateTime(2050, 1, 1));
            var human = game.Factions.Keys.Where(id => id != game.GameMasterFaction.Id).OrderBy(id => id).First();
            var known = (game.Factions[human].TryGetDataBlob<Pulsar4X.Factions.FactionInfoDB>(out var gdb68) ? gdb68 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Factions.FactionInfoDB))).KnownSystems;
            if (!known.Contains(game.Systems[0].ID)) known.Add(game.Systems[0].ID);
            game.LocalHumanFactionId = human;
            // Real factions other than the human one run as NPCs on the server (the GameMaster and the neutral pseudo-faction are not factions to see).
            _npcFactionsInSave = game.Factions.Keys.Count(id => id != game.GameMasterFaction.Id && id != Pulsar4X.Engine.Game.NeutralFactionId && id != human
                && game.Factions[id].HasDataBlob<Pulsar4X.Factions.FactionInfoDB>());
            string save = Path.Combine(_dir, "smoke.sav");
            Pulsar4X.Engine.Game.SaveToFile(game, save);
            // An old timestamp, so a later write is unmistakable.
            File.SetLastWriteTimeUtc(save, DateTime.UtcNow.AddHours(-1));
            factions = SaveHumanFactionsReader.TryRead(save, out var readError)!;
            Assert.That(factions, Is.Not.Null, readError);
            return save;
        }

        private HostConsoleView StartAndWaitRunning(string save, SaveHumanFactions factions, HostSettings settings)
        {
            _session = new HostingSession(Path.Combine(_dir, "Hosting"),
                (h, p) => new RemoteGameServer(h, p).GetLobbyAsync(new CancellationTokenSource(5000).Token));
            string? error = _session.Start(save, Path.GetFullPath("Data"), settings, factions);
            _started = _session.Record;
            Assert.That(error, Is.Null);
            TestContext.Progress.WriteLine($"smoke: started server pid {_started!.Pid} on 127.0.0.1:{settings.Port}; admin file {_started.AdminFile}");

            HostConsoleView? view = null;
            var deadline = DateTime.UtcNow.AddSeconds(180);
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(1000);
                view = _session.BuildView();
                if (view!.Status is HostServerStatus.Running or HostServerStatus.Stopped) break;
            }
            TestContext.Progress.WriteLine("smoke: server log:\n" + string.Join("\n", ServerHostLog.ReadTail(_started.LogPath)
                .Select(l => l.Contains("token ") ? l[..l.IndexOf("token ")] + "token <hidden>" : l)));
            Assert.That(view!.Status, Is.EqualTo(HostServerStatus.Running), string.Join("; ", view.Problems));
            return view;
        }

        private static T Wait<T>(Func<T?> read, Func<T, bool> ok, string what, int ms = 15000) where T : class
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            T? last = null;
            while (sw.ElapsedMilliseconds < ms)
            {
                last = read();
                if (last != null && ok(last)) return last;
                Thread.Sleep(200);
            }
            Assert.Fail($"timed out waiting for {what} (last: {last})");
            return null!;
        }

        [Test]
        public void Hosts_a_save_drives_the_admin_channel_and_shutdown_saves_it()
        {
            string save = MakeSave(out var factions);
            int port = FreePort();
            string mods = Path.GetFullPath("Data");
            var settings = new HostSettings
            {
                Port = port, Bind = "127.0.0.1", AutoJoin = false,
                SmConsent = new SmConsentThreshold(SmConsentThresholdKind.Percent, 60), SmTimeoutSeconds = 45,
                EmptyServerWaitSeconds = 5,
            };
            var view = StartAndWaitRunning(save, factions, settings);
            var record = _started!;
            var human = factions.StartingFactionId;

            // Lobby and tokens, and a token join (as auto-join does).
            Assert.That(view.Slots.Select(s => s.FactionId), Is.EqualTo(new[] { human }));
            var slot = view.Slots.Single();
            Assert.That(slot.Token, Is.Not.Null.And.Length.EqualTo(48));
            Assert.That(slot.IsHostFaction, Is.True);
            Assert.That(HostConsoleModel.PickAutoJoinSlot(view.Slots, record.HostFactionId), Is.EqualTo(slot));
            using (var remote = new RemoteGameServer("127.0.0.1", port))
            {
                var result = remote.Connect(new Pulsar4X.Api.ConnectRequest
                {
                    PlayerName = "Host", FactionId = slot.FactionId, Credential = slot.Token,
                    ModManifestHash = ModManifestHasher.ComputeForModsDirectory(mods),
                });
                Assert.That(result.Success, Is.True, result.FailureReason);
                remote.Disconnect(result.Session);
            }

            // The admin handoff: the file is this server's, the channel connects, and the clock answers.
            var admin = _session!.Admin;
            Assert.That(SpinWait.SpinUntil(() => admin.IsSupported, 60000), Is.True, admin.UnsupportedReason);
            Assert.That(File.Exists(record.AdminFile), Is.True);
            var handoff = AdminChannelClient.ReadHandoff(record.AdminFile)!;
            Assert.That(handoff.ProcessId, Is.EqualTo(record.Pid));
            Assert.That(handoff.GamePort, Is.EqualTo(port));
            Assert.That(handoff.Address, Is.EqualTo("127.0.0.1"));
            Assert.That(File.ReadAllText(record.LogPath), Does.Not.Contain(handoff.Token), "the admin token is never printed");
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(record.AdminFile), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));

            var clock = admin.GetClockAsync().Result;
            Assert.That(clock, Is.Not.Null);
            TestContext.Progress.WriteLine($"smoke: clock running={clock!.Running} time={clock.GameTimeUtc:u} step={clock.Step}");

            // Pause / Resume through the admin channel (host authority).
            Assert.That(admin.ControlClockAsync(new HostClockRequest(HostClockAction.Resume)).Result.Success, Is.True);
            Wait(() => admin.GetClockAsync().Result, c => c.Running, "the clock to run after Resume");
            Assert.That(admin.ControlClockAsync(new HostClockRequest(HostClockAction.Pause)).Result.Success, Is.True);
            var paused = Wait(() => admin.GetClockAsync().Result, c => !c.Running, "the clock to stop after Pause");
            Assert.That(paused.PausedByVote, Is.False);
            var again = admin.GetClockAsync().Result!;
            Assert.That(again.GameTimeUtc, Is.EqualTo(paused.GameTimeUtc).Within(TimeSpan.FromMinutes(5)));

            // The console's own poll picks the clock up (no clock push in the channel).
            var snapshot = Wait(() => _session.AdminSnapshot, s => s.Clock != null && s.SmThreshold != null, "the console's admin poll");
            Assert.That(snapshot.SmThreshold, Is.EqualTo(new SmConsentThreshold(SmConsentThresholdKind.Percent, 60, 45, 5)),
                "--sm-consent 60%, --sm-timeout 45 and --sm-empty-wait 5s reached the server");
            Assert.That(_session.BuildView()!.Clock, Is.Not.Null);
            Assert.That(_session.BuildView()!.TimeControlsEnabled, Is.True);

            // Empty-server path: no non-host player is connected, wait is 5 s. Pending, then ApprovedEmptyServer (do not start a second request).
            var decided = new TaskCompletionSource<SmAccessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnVote(Pulsar4X.Api.SmVoteStatus vote)
            {
                if (HostAdminMapping.ToAccessResult(vote) is { } done) decided.TrySetResult(done);
            }
            admin.SmVoteReceived += OnVote;
            try
            {
                var pending = admin.RequestSmPendingAsync("Reveal").Result;
                TestContext.Progress.WriteLine($"smoke: SM pending outcome={pending.Outcome} vote={pending.Vote?.State} empty={pending.EmptyServer} reason={pending.Reason}");
                Assert.That(pending.Outcome, Is.EqualTo(SmConsentOutcome.Pending).Or.EqualTo(SmConsentOutcome.Approved), pending.Reason);
                SmAccessResult access = pending;
                if (pending.Outcome == SmConsentOutcome.Pending)
                {
                    Assert.That(pending.Vote, Is.Not.Null);
                    Assert.That(pending.Vote!.State, Is.EqualTo(Pulsar4X.Api.SmVoteState.WaitingForPlayers), pending.Vote.State.ToString());
                    if (!decided.Task.Wait(TimeSpan.FromSeconds(20)))
                        Assert.Fail("empty-server wait did not finish in 20 s");
                    access = decided.Task.Result;
                }
                Assert.That(access.Outcome, Is.EqualTo(SmConsentOutcome.Approved), access.Reason);
                Assert.That(access.EmptyServer || pending.EmptyServer || pending.Vote?.State == Pulsar4X.Api.SmVoteState.WaitingForPlayers
                            || access.Vote?.State == Pulsar4X.Api.SmVoteState.ApprovedEmptyServer, Is.True, "granted via the empty-server wait");
            }
            finally { admin.SmVoteReceived -= OnVote; }

            var emptyLog = admin.GetSmLogAsync().Result;
            TestContext.Progress.WriteLine("smoke: empty-server SM log: " + string.Join("; ", emptyLog.Select(l => $"{l.Who}: {l.ActionKind}")));
            Assert.That(emptyLog.Select(l => l.ActionKind), Has.Some.Contains("ApprovedEmptyServer"));
            Assert.That(emptyLog.Select(l => l.Who), Has.Some.EqualTo("Server"));
            Assert.That(admin.EnterSmAsync().Result.Success, Is.True);
            Assert.That(admin.LeaveSmAsync().Result.Success, Is.True);
            var log = admin.GetSmLogAsync().Result;
            TestContext.Progress.WriteLine("smoke: SM log: " + string.Join("; ", log.Select(l => $"{l.Who}: {l.ActionKind}")));
            Assert.That(log.Select(l => l.ActionKind), Has.Some.StartsWith("Requested").And.Some.StartsWith("Entered").And.Some.StartsWith("Left"));
            Assert.That(log.Select(l => l.Who), Is.All.AnyOf("Host", "A player", "Vote", "Server"), "roles only, never names");
            Assert.That(log.Select(l => l.ActionKind), Has.None.Contain(slot.Name), "no player or faction names");

            Assert.That(admin.SetSmConsentThresholdAsync(new SmConsentThreshold(SmConsentThresholdKind.Percent, 0)).Result.Success, Is.False, "0% is refused");

            // An explicit save works too (and is what Stop relies on).
            long sizeBefore = new FileInfo(save).Length;
            DateTime mtimeBefore = File.GetLastWriteTimeUtc(save);
            var saved = admin.SaveAsync(null).Result;
            Assert.That(saved.Success, Is.True, saved.Reason);
            Assert.That(File.GetLastWriteTimeUtc(save), Is.GreaterThan(mtimeBefore), "Save wrote the file");

            // Stop = admin Shutdown: saves over the save, then the server exits and removes its handoff.
            File.SetLastWriteTimeUtc(save, DateTime.UtcNow.AddHours(-1));
            mtimeBefore = File.GetLastWriteTimeUtc(save);
            sizeBefore = new FileInfo(save).Length;
            var stop = _session.StopAsync().Result;
            Assert.That(stop.Phase, Is.EqualTo(HostStopPhase.Stopped), stop.Message);
            Assert.That(stop.Saved, Is.True, stop.Message);
            Assert.That(stop.Message, Does.Contain("smoke.sav"));
            TestContext.Progress.WriteLine($"smoke: save mtime {mtimeBefore:u} -> {File.GetLastWriteTimeUtc(save):u}; size {sizeBefore} -> {new FileInfo(save).Length}; {stop.Message}");
            Assert.That(File.GetLastWriteTimeUtc(save), Is.GreaterThan(mtimeBefore.AddMinutes(30)), "Shutdown saved the file");
            Assert.That(SaveHumanFactionsReader.TryRead(save, out var error)!.StartingFactionId, Is.EqualTo(human), error);
            Assert.That(ServerProcessManager.IsRunning(record), Is.False);
            Assert.That(File.Exists(record.AdminFile), Is.False, "the server removes its handoff on a clean exit");
            Assert.That(_session.Record, Is.Null);
            _started = null;
        }

        private static SmAccessResult Grant(IHostAdminChannel admin, string kind)
        {
            var decided = new TaskCompletionSource<SmAccessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnVote(Pulsar4X.Api.SmVoteStatus vote)
            {
                if (HostAdminMapping.ToAccessResult(vote) is { } done) decided.TrySetResult(done);
            }
            admin.SmVoteReceived += OnVote;
            try
            {
                var pending = admin.RequestSmPendingAsync(kind).Result;
                Assert.That(pending.Outcome, Is.EqualTo(SmConsentOutcome.Pending).Or.EqualTo(SmConsentOutcome.Approved), pending.Reason);
                if (pending.Outcome == SmConsentOutcome.Approved) return pending;
                Assert.That(decided.Task.Wait(TimeSpan.FromSeconds(30)), Is.True, "the empty-server wait did not finish in 30 s");
                return decided.Task.Result;
            }
            finally { admin.SmVoteReceived -= OnVote; }
        }

        /// <summary>
        /// SM snapshots on a real server (contract section 8): Reveal on an empty server gives a galaxy with systems and faction
        /// overviews and holds the clock (Resume is refused with the "held" Reason), an Edit session applies one AdjustFunds that the next
        /// snapshot shows, leaving puts the clock back, and Observe keeps the clock running while the timer pulls two snapshots at
        /// least 2 s apart. The log carries the new kinds and no names.
        /// </summary>
        [Test]
        public void Sm_sessions_pull_snapshots_hold_the_clock_edit_funds_and_observe()
        {
            string save = MakeSave(out var factions);
            int port = FreePort();
            var settings = new HostSettings
            {
                Port = port, Bind = "127.0.0.1", AutoJoin = false,
                SmConsent = new SmConsentThreshold(SmConsentThresholdKind.Percent, 60), SmTimeoutSeconds = 45,
                EmptyServerWaitSeconds = 3,
            };
            StartAndWaitRunning(save, factions, settings);
            var human = factions.StartingFactionId;
            var admin = _session!.Admin;
            Assert.That(SpinWait.SpinUntil(() => admin.IsSupported, 60000), Is.True, admin.UnsupportedReason);

            // The clock runs before SM, so "held" and "restored" mean something.
            Assert.That(admin.ControlClockAsync(new HostClockRequest(HostClockAction.Resume)).Result.Success, Is.True);
            Wait(() => admin.GetClockAsync().Result, c => c.Running, "the clock to run");

            // ----- Reveal -----
            var access = Grant(admin, "Reveal");
            Assert.That(access.Outcome, Is.EqualTo(SmConsentOutcome.Approved), access.Reason);
            Assert.That(admin.EnterSmAsync().Result.Success, Is.True);
            var reveal = new SmViewSession(admin);
            Assert.That(reveal.OpenAsync("Reveal").Result, Is.True, reveal.OpenError ?? reveal.Error);
            var first = reveal.Snapshot!;
            TestContext.Progress.WriteLine($"smoke: Reveal snapshot: {first.Systems} systems, {first.Entities} entities, {first.Factions} factions, {first.CompressedBytes} bytes in {first.ChunkCount} chunk(s)");
            Assert.That(first.Galaxy.KnownSystems.Count, Is.GreaterThan(0), "full visibility: the galaxy has systems");
            Assert.That(first.Systems, Is.GreaterThan(0));
            Assert.That(first.ClockRunning, Is.False, "the snapshot says the clock is held");
            Assert.That(first.Session, Is.EqualTo(Pulsar4X.Api.SmActionKind.Reveal));
            Assert.That(reveal.Model!.Systems, Is.Not.Empty);
            Assert.That(reveal.Model.ToPreview(reveal.Model.Systems[0].SystemId), Is.Not.Null, "the map preview builds from the snapshot");

            var overviews = first.Galaxy.FactionOverviews;
            Assert.That(overviews, Is.Not.Empty, "one overview per real faction");
            Assert.That(first.Factions, Is.EqualTo(overviews.Count));
            Assert.That(overviews.Single(o => o.FactionId == human).IsNpc, Is.False, "the human faction is not an NPC");
            Assert.That(overviews.Count(o => o.IsNpc), Is.EqualTo(_npcFactionsInSave), "NPC factions in the save show as NPCs");
            Assert.That(reveal.Model.FactionPicks.Count(p => p.IsNpc), Is.EqualTo(_npcFactionsInSave));
            TestContext.Progress.WriteLine($"smoke: overviews: {string.Join(", ", reveal.Model.FactionPicks.Select(p => p.Label))}");
            var humanOverview = first.Galaxy.GetFactionOverview(human)!;
            Assert.That(humanOverview.LedgerRows, Is.GreaterThanOrEqualTo(humanOverview.Faction.Transactions.Count));
            Assert.That(humanOverview.Research, Is.Not.Null);
            Assert.That(humanOverview.ComponentDesigns, Is.Not.Null);

            // The clock is held: Resume is refused, with the server's own Reason; the clock stays stopped.
            var refused = admin.ControlClockAsync(new HostClockRequest(HostClockAction.Resume)).Result;
            Assert.That(refused.Success, Is.False);
            Assert.That(refused.Reason, Does.Contain("held"));
            Assert.That(admin.GetClockAsync().Result!.Running, Is.False);
            Assert.That(admin.GetSmSessionAsync().Result, Is.EqualTo(new HostSmSession(SmAccessState.Entered, Pulsar4X.Api.SmActionKind.Reveal)));
            reveal.Close();
            Assert.That(admin.LeaveSmAsync().Result.Success, Is.True);
            Wait(() => admin.GetClockAsync().Result, c => c.Running, "the clock to be restored after leaving Reveal");

            // ----- Edit: one AdjustFunds, seen in the next snapshot -----
            access = Grant(admin, "Edit");
            Assert.That(access.Outcome, Is.EqualTo(SmConsentOutcome.Approved), access.Reason);
            Assert.That(admin.EnterSmAsync().Result.Success, Is.True);
            var edit = new SmViewSession(admin);
            Assert.That(edit.OpenAsync("Edit").Result, Is.True, edit.OpenError ?? edit.Error);
            decimal before = edit.Snapshot!.Galaxy.GetFactionOverview(human)!.Faction.Funds;
            var applied = edit.EditAsync(new SmEditDraft { Kind = Pulsar4X.Api.SmEditKind.AdjustFunds, FactionText = human.ToString(), AmountText = "12345" }).Result;
            TestContext.Progress.WriteLine($"smoke: edit result: {edit.EditMessage}");
            Assert.That(applied.Success, Is.True, applied.Reason);
            Assert.That(edit.EditMessage, Does.StartWith("Applied"));
            decimal after = edit.Snapshot!.Galaxy.GetFactionOverview(human)!.Faction.Funds;
            Assert.That(after - before, Is.EqualTo(12345m), "the clock is held, so only the edit changed the funds");
            Assert.That(edit.SnapshotCount, Is.GreaterThanOrEqualTo(2), "a fresh snapshot after the edit");
            var bad = edit.EditAsync(new SmEditDraft { Kind = Pulsar4X.Api.SmEditKind.AdjustFunds, FactionText = "999999", AmountText = "5" }).Result;
            Assert.That(bad.Success, Is.False, "a faction that does not exist is refused");
            TestContext.Progress.WriteLine($"smoke: refused edit reason: {bad.Reason}");
            edit.Close();
            Assert.That(admin.LeaveSmAsync().Result.Success, Is.True);
            Wait(() => admin.GetClockAsync().Result, c => c.Running, "the clock to be restored after leaving Edit");

            // ----- Observe: the clock keeps running, the timer pulls snapshots at least 2 s apart -----
            access = Grant(admin, "Observe");
            Assert.That(access.Outcome, Is.EqualTo(SmConsentOutcome.Approved), access.Reason);
            Assert.That(admin.EnterSmAsync().Result.Success, Is.True);
            var observe = new SmViewSession(admin);
            Assert.That(observe.OpenAsync("Observe").Result, Is.True, observe.OpenError ?? observe.Error);
            var one = observe.Snapshot!;
            Assert.That(one.ClockRunning, Is.True, "Observe leaves the clock running");
            Assert.That(admin.GetClockAsync().Result!.Running, Is.True);
            Assert.That(observe.Tick(), Is.False, "not due right after a pull");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (observe.SnapshotCount < 2 && sw.Elapsed < TimeSpan.FromSeconds(30)) { observe.Tick(); Thread.Sleep(100); }
            var two = observe.Snapshot!;
            Assert.That(observe.SnapshotCount, Is.GreaterThanOrEqualTo(2), observe.Error);
            Assert.That(two.SnapshotId, Is.Not.EqualTo(one.SnapshotId));
            Assert.That(two.ReceivedUtc - one.ReceivedUtc, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(2)), "never faster than the server's 2 s");
            Assert.That(two.GameTimeUtc, Is.GreaterThanOrEqualTo(one.GameTimeUtc));
            Assert.That(two.ClockRunning, Is.True);
            Assert.That(ReferenceEquals(one.Galaxy, two.Galaxy), Is.False, "a fresh galaxy for each snapshot");
            Assert.That(two.Galaxy.FactionOverviews, Is.Not.Empty);
            TestContext.Progress.WriteLine($"smoke: Observe: {observe.SnapshotCount} snapshots, game time {one.GameTimeUtc:u} -> {two.GameTimeUtc:u}, {(two.ReceivedUtc - one.ReceivedUtc).TotalSeconds:0.0} s apart, {observe.RequestCount} request(s)");
            var observeEdit = observe.EditAsync(new SmEditDraft { FactionText = human.ToString(), AmountText = "1" }).Result;
            Assert.That(observeEdit.Success, Is.False, "Observe is read-only");
            observe.Close();
            Assert.That(admin.LeaveSmAsync().Result.Success, Is.True);
            Assert.That(admin.GetClockAsync().Result!.Running, Is.True, "Observe never touched the clock");

            // ----- The log: the new kinds, roles only -----
            var log = admin.GetSmLogAsync().Result;
            TestContext.Progress.WriteLine("smoke: SM log: " + string.Join("; ", log.Select(l => $"{l.Who}: {l.ActionKind}")));
            Assert.That(log.Select(l => l.ActionKind), Has.Some.EqualTo("Edited AdjustFunds").And.Some.StartsWith("ObserveEntered").And.Some.StartsWith("ObserveLeft"));
            Assert.That(log.Select(l => l.Who), Is.All.AnyOf("Host", "A player", "Vote", "Server"));
            Assert.That(log.Select(l => l.ActionKind), Has.None.Contain("12345"), "no amounts");
        }

        [Test]
        public void Stop_kills_only_the_recorded_pid_when_the_admin_channel_is_unreachable()
        {
            string save = MakeSave(out var factions);
            var previous = HostingSeams.AdminChannelFactory;
            HostingSeams.AdminChannelFactory = _ => new UnsupportedHostAdminChannel();   // as if the handoff never showed up
            try
            {
                StartAndWaitRunning(save, factions, new HostSettings { Port = FreePort(), Bind = "127.0.0.1", AutoJoin = false });
                var record = _started!;
                DateTime mtimeBefore = File.GetLastWriteTimeUtc(save);
                Assert.That(_session!.Admin.IsSupported, Is.False);
                bool windows = OperatingSystem.IsWindows();
                var warning = HostStopPlan.Warning(_session.Admin.IsSupported, "smoke.sav", force: false, windows: windows);
                if (windows)
                    Assert.That(warning, Does.Contain("killed").And.Contain("lost"));
                else
                    Assert.That(warning, Does.Contain("asked to stop").And.Contain("should save").And.Not.Contain("is lost"));

                var stop = _session.StopAsync().Result;
                Assert.That(stop.Phase, Is.EqualTo(HostStopPhase.Stopped), stop.Message);
                Assert.That(stop.Saved, Is.False, "Saved is only set when the admin channel confirmed a Shutdown save");
                Assert.That(ServerProcessManager.IsRunning(record), Is.False);
                if (windows)
                {
                    Assert.That(stop.Message, Does.Contain("without saving"));
                    Assert.That(File.GetLastWriteTimeUtc(save), Is.EqualTo(mtimeBefore), "Windows kills immediately, so nothing was written");
                }
                else
                {
                    // Server.Host on this branch (2faa488f3 and after) saves on SIGTERM (Program.cs PosixSignal.SIGTERM).
                    Assert.That(stop.Message, Does.Contain("asked to stop").And.Not.Contain("is lost"));
                    Assert.That(File.GetLastWriteTimeUtc(save), Is.GreaterThan(mtimeBefore.AddMinutes(30)),
                        "SIGTERM made Server.Host save the game");
                    TestContext.Progress.WriteLine($"smoke: no-admin SIGTERM save mtime {mtimeBefore:u} -> {File.GetLastWriteTimeUtc(save):u}");
                }
                _started = null;
            }
            finally { HostingSeams.AdminChannelFactory = previous; }
        }

        [Test]
        public void Host_with_daily_autosave_writes_autosave1_after_a_day_step()
        {
            string save = MakeSave(out var factions);
            var settings = new HostSettings
            {
                Port = FreePort(), Bind = "127.0.0.1", AutoJoin = false,
                SmConsent = new SmConsentThreshold(SmConsentThresholdKind.None),
                AutosaveEnabled = true, AutosaveIntervalDays = 1, AutosaveCount = 3,
            };
            StartAndWaitRunning(save, factions, settings);
            var admin = _session!.Admin;
            Assert.That(SpinWait.SpinUntil(() => admin.IsSupported, 20000), Is.True, admin.UnsupportedReason);

            var set = admin.ControlClockAsync(new HostClockRequest(HostClockAction.SetStep, TimeSpan.FromDays(1))).Result;
            Assert.That(set.Success, Is.True, set.Reason);
            var step = admin.ControlClockAsync(new HostClockRequest(HostClockAction.StepOnce, TimeSpan.FromDays(1))).Result;
            Assert.That(step.Success, Is.True, step.Reason);

            string auto = Path.Combine(_dir, "smoke.autosave1");
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline && !File.Exists(auto))
                Thread.Sleep(200);
            Assert.That(File.Exists(auto), Is.True, "a 1-day step should write smoke.autosave1 next to the save; log: "
                + string.Join("\n", ServerHostLog.ReadTail(_started!.LogPath)));
        }

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }
}
