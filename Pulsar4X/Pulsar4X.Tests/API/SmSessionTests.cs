using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Tests
{
    /// <summary>The SM session after consent: Reveal/Edit hold the clock and restore it, Observe leaves it running, pulled
    /// full-visibility snapshots (chunked, throttled), and admin.smEdit (Edit only, logged by kind).</summary>
    [TestFixture]
    public class SmSessionTests : MultiplayerTestBase
    {
        private ManualTime _time = null!;
        private EngineGameServer Server => _server;
        private MasterTimePulse Tp => _game.TimePulse;

        [SetUp]
        public void Setup()
        {
            _game.LocalHumanFactionId = _human;
            _game.AdditionalHumanFactionIds.Add(_grey);
            _server.HostFactionId = _human;
            _time = new ManualTime();
            Server.Clock = _time;
            _game.SmConsentPolicy = SmConsentPolicy.NoVote();
            Tp.Ticklength = TimeSpan.FromMinutes(10);
        }

        [TearDown]
        public void StopClock()
        {
            Tp.HoldReason = null;
            Tp.PauseTime();
            Tp.WaitUntilStopped();
        }

        private void Enter(SmActionKind kind)
        {
            var r = Server.AdminRequestSm(kind);
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.Approved), r.Reason);
            Assert.That(Server.AdminEnterSm().Accepted, Is.True);
        }

        private void StartClock()
        {
            Server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Start));
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True, "the clock started");
        }

        private AdminSmSnapshot Fetch()
        {
            var info = Server.AdminSmSnapshotAsync().GetAwaiter().GetResult();
            if (!info.Success) return new AdminSmSnapshot(info, Array.Empty<GameEventEnvelope>(), info.Reason);
            using var ms = new MemoryStream();
            for (int i = 0; i < info.ChunkCount; i++)
            {
                var c = Server.AdminSmSnapshotChunk(new AdminSmSnapshotChunkRequest(info.SnapshotId, i));
                Assert.That(c.Success, Is.True, c.Reason);
                ms.Write(c.Data!);
            }
            return new AdminSmSnapshot(info, AdminSmSnapshot.Decode(ms.ToArray()), null);
        }

        private static IEnumerable<EntitySnapshot> AllEntities(AdminSmSnapshot s)
            => s.Events.Where(e => e.Type == GameEventType.SystemRevealed).SelectMany(e => e.System!.Entities);

        private static List<SmLogEntry> Log(EngineGameServer server) => server.SmLogEntries().ToList();

        // ----- the clock -----

        [Test]
        public void EnterEdit_PausesAndHolds_LeaveRestoresARunningClock_AtItsStep()
        {
            StartClock();
            Enter(SmActionKind.Edit);
            Assert.That(Tp.IsRunning, Is.False, "entering SM pauses the game");
            Assert.That(Server.SmHoldsClock, Is.True);

            Tp.StartTime();                                                                   // nothing starts it while held
            Server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Start));
            Server.AdminSetTimeControl(new TimeControlRequest(TimeControlAction.StepOnce));
            Assert.That(Tp.IsRunning, Is.False);
            Assert.That(Server.AdminControlClock(new AdminClockRequest(AdminClockAction.SetStep, TimeSpan.FromHours(3))), Is.True);

            Assert.That(Server.AdminLeaveSm().Accepted, Is.True);
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True, "leaving restores a running clock");
            Assert.That(Tp.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(10)), "at the step it had");
            Assert.That(Server.SmHoldsClock, Is.False);
        }

        [Test]
        public void EnterReveal_OnAPausedClock_LeaveKeepsItPaused()
        {
            Assert.That(Tp.IsRunning, Is.False);
            Enter(SmActionKind.Reveal);
            Assert.That(Server.SmHoldsClock, Is.True);
            Server.AdminLeaveSm();
            Thread.Sleep(100);
            Assert.That(Tp.IsRunning, Is.False, "it was paused, so it stays paused");
            Assert.That(Tp.HoldReason, Is.Null);
            Assert.That(Tp.Ticklength, Is.EqualTo(TimeSpan.FromMinutes(10)));
        }

        [Test]
        public void ConsoleDisconnect_EndsTheSession_AndRestoresTheClock()
        {
            StartClock();
            Enter(SmActionKind.Edit);
            Assert.That(Tp.IsRunning, Is.False);
            Server.AdminConnectionLost();
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(Server.SmSessionKind, Is.Null);
            Assert.That(Log(Server).Last().Kind, Is.EqualTo(SmLogKind.Left));
        }

        [Test]
        public void EnterReveal_UnderAChunkPolicy_StopsTheRunningChunk_AnsweringPromptly_AndLeaveResumesIt()
        {
            Tp.TickFrequency = TimeSpan.FromMilliseconds(20);
            Tp.Ticklength = TimeSpan.FromHours(1);
            _game.TimePolicy = new TimePolicy { Chunks = new ChunkSchedule { GameTime = TimeSpan.FromDays(3650), DailyAt = "00:00", TimeZoneId = "UTC" } };
            Server.StartScheduler();
            var host = Join(_human);
            Server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.RunChunkNow));
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, 5000), Is.True, "the chunk runs");
            var chunkEnd = Tp.RunUntil;
            Assert.That(Server.AdminRequestSm(SmActionKind.Reveal).Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            var enter = Task.Run(() => Server.AdminEnterSm());
            Assert.That(enter.Wait(3000), Is.True, "Enter answers promptly instead of waiting out the chunk");
            Assert.That(enter.Result.Accepted, Is.True, enter.Result.RejectionReason);
            Assert.That(Tp.IsRunning, Is.False, "a player's Pause is ignored under chunks, but SM stops the chunk");
            var frozen = Tp.GameGlobalDateTime;
            Thread.Sleep(150);
            Assert.That(Tp.GameGlobalDateTime, Is.EqualTo(frozen), "nothing advances while held");
            Assert.That(Tp.RunUntil, Is.EqualTo(chunkEnd), "the chunk keeps its end");
            Server.SetTimeControl(host.Session, new TimeControlRequest(TimeControlAction.Start));
            Assert.That(Tp.IsRunning, Is.False, "and nobody can restart it during SM");

            Assert.That(Server.AdminLeaveSm().Accepted, Is.True);
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, 5000), Is.True, "leaving resumes the chunk where it stopped");
            Assert.That(Tp.RunUntil, Is.EqualTo(chunkEnd));
            Tp.RunUntil = null;
        }

        [Test]
        public void EnterEdit_RefusesAndStaysApproved_WhenTheClockDoesNotStopInTime()
        {
            // A step that will not finish: a zero wait cannot see it stop. Enter refuses, keeps the approval and leaves the clock alone.
            StartClock();
            Server.SmHoldStopTimeout = TimeSpan.Zero;
            Enter_Approve(SmActionKind.Edit);
            bool sawRefusal = false;
            for (int i = 0; i < 20 && !sawRefusal; i++)
            {
                var r = Server.AdminEnterSm();
                if (r.Accepted) { Server.AdminLeaveSm(); Enter_Approve(SmActionKind.Edit); StartClock(); continue; }   // it happened to be between steps
                sawRefusal = true;
                Assert.That(r.RejectionReason, Does.Contain("did not stop in time"));
                Assert.That(Server.GetAdminStatus(null).SmState, Is.EqualTo(SmAccessState.Approved), "still approved: try again or leave");
                Assert.That(Server.SmHoldsClock, Is.False);
                Assert.That(Tp.HoldReason, Is.Null);
                Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, 2000), Is.True, "the clock goes back to running");
            }
            Assert.That(sawRefusal, Is.True);
            Server.SmHoldStopTimeout = TimeSpan.FromSeconds(5);
            Assert.That(Server.AdminEnterSm().Accepted, Is.True, "with time to stop, the same approval enters");
            Assert.That(Tp.IsRunning, Is.False);
        }

        private void Enter_Approve(SmActionKind kind)
        {
            var r = Server.AdminRequestSm(kind);
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.Approved), r.Reason);
        }

        [Test]
        public void LiveProjections_NeverUseOwnerViews_EvenForTheGameMaster()
        {
            int gm = _game.GameMasterFaction.Id;
            var live = new GameProjector(_game).ProjectEntity(_colony, gm);
            var sm = new GameProjector(_game) { OwnerViewsForGameMaster = true }.ProjectEntity(_colony, gm);
            Assert.That(live.Views.OfType<CargoStorageView>().Any(), Is.False, "a live GameMaster session sees what it always did");
            Assert.That(sm.Views.OfType<CargoStorageView>().Any(), Is.True, "only the SM snapshot projector shows the owner's views");
            var player = new GameProjector(_game) { OwnerViewsForGameMaster = true }.ProjectEntity(_colony, _grey);
            Assert.That(player.Views.OfType<CargoStorageView>().Any(), Is.False, "and never for another player");
        }

        // ----- snapshots -----

        [Test]
        public void Snapshot_IsFullVisibility_AndOnlyInSm()
        {
            Assert.That(Server.AdminSmSnapshotAsync().Result.Success, Is.False, "no SM session, no snapshot");
            Enter(SmActionKind.Reveal);
            var snap = Fetch();
            Assert.That(snap.Success, Is.True, snap.Reason);
            var systems = snap.Events.Where(e => e.Type == GameEventType.SystemRevealed).Select(e => e.SystemId).ToHashSet();
            Assert.That(systems, Is.EquivalentTo(_game.Systems.Select(s => s.ID).Distinct()), "every system");
            var colony = AllEntities(snap).Single(e => e.Id == _colony.Id);
            Assert.That(colony.Views.OfType<CargoStorageView>().Any(), Is.True, "owner-only internals are in it");
            Assert.That(colony.Views.OfType<ColonyView>().Any(), Is.True);
            Assert.That(snap.Info!.Entities, Is.EqualTo(AllEntities(snap).Count()));
            Assert.That(snap.Info.Session, Is.EqualTo(SmActionKind.Reveal));

            // A player who knows nothing sees none of it; the SM sees what the owner sees.
            var grey = Join(_grey);
            lock (grey.Events)
                Assert.That(grey.Events.Where(e => e.Type == GameEventType.SystemRevealed).SelectMany(e => e.System!.Entities).Any(e => e.Id == _colony.Id), Is.False);

            var galaxy = snap.ToGalaxy();
            Assert.That(galaxy.KnownSystems.Count, Is.EqualTo(_game.Systems.Select(s => s.ID).Distinct().Count()), "replays into a normal client galaxy");
        }

        [Test]
        public void Snapshot_OnDemand_RefreshesAfterAnEdit()
        {
            Enter(SmActionKind.Edit);
            var before = Fetch();
            var storage = (_colony.TryGetDataBlob<CargoStorageDB>(out var gdb57) ? gdb57 : throw new System.Collections.Generic.KeyNotFoundException(nameof(CargoStorageDB)));
            var data = (_game.Factions[_human].TryGetDataBlob<FactionInfoDB>(out var gdb58) ? gdb58 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).Data;
            var all = data.CargoGoods.GetAll().Values.Concat(data.LockedCargoGoods.GetAll().Values).ToList();
            var mineral = all.FirstOrDefault(c => c.UniqueID == "iron") ?? all.First();
            if (!storage.TypeStores.ContainsKey(mineral.CargoTypeID)) storage.TypeStores.Add(mineral.CargoTypeID, new TypeStore(1e12));   // a warehouse
            var edit = Server.AdminSmEdit(new AdminSmEdit(SmEditKind.AddColonyCargo, EntityId: _colony.Id, CargoId: mineral.UniqueID, Amount: 5000));
            Assert.That(edit.Success, Is.True, edit.Reason);
            Assert.That(edit.Applied, Is.GreaterThan(0));
            var after = Fetch();
            Assert.That(after.Info!.SnapshotId, Is.Not.EqualTo(before.Info!.SnapshotId));
            double Mass(AdminSmSnapshot s) => AllEntities(s).Single(e => e.Id == _colony.Id).Views.OfType<CargoStorageView>().Single().TotalStoredMassKg;
            Assert.That(Mass(after), Is.GreaterThan(Mass(before)), "the fresh snapshot shows the edit");
            var stale = Server.AdminSmSnapshotChunk(new AdminSmSnapshotChunkRequest(before.Info.SnapshotId, 0));
            Assert.That(stale.Success, Is.False, "only the newest snapshot is served");
        }

        [Test]
        public void Snapshot_CarriesEveryFactionsFundsResearchAndDesigns_ViaTheGalaxy()
        {
            var greyInfo = (_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb59) ? gdb59 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            for (int i = 0; i < 7; i++)
                greyInfo.Money.AddTransaction(_game.TimePulse.GameGlobalDateTime.AddDays(i), TransactionCategory.SpaceMaster, "row " + i, 10 + i);
            Server.SmOverviewLedgerRows = 3;
            Enter(SmActionKind.Observe);
            var snap = Fetch();
            Assert.That(snap.Success, Is.True, snap.Reason);

            var galaxy = snap.ToGalaxy();
            var ids = galaxy.FactionOverviews.Select(o => o.FactionId).ToList();
            Assert.That(ids, Is.EquivalentTo(new[] { _human, _grey }), "each real faction, not the GameMaster or the neutral one");
            Assert.That(snap.Info!.Factions, Is.EqualTo(2));
            foreach (var o in galaxy.FactionOverviews)
            {
                var info = (_game.Factions[o.FactionId].TryGetDataBlob<FactionInfoDB>(out var gdb60) ? gdb60 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
                Assert.That(o.Faction.Funds, Is.EqualTo(info.Money.GetCurrentFunds()), "funds");
                Assert.That(o.Research, Is.Not.Null);
                Assert.That(o.Research!.Techs.Count, Is.EqualTo(info.Data.Techs.Count), "every tech with its progress");
                Assert.That(o.ComponentDesigns, Is.Not.Null);
                Assert.That(o.ComponentDesigns!.Designs.Count, Is.EqualTo(info.ComponentDesigns.Count), "every held component design");
                Assert.That(o.ShipDesigns.Count, Is.EqualTo(info.ShipDesigns.Count), "every held ship design");
            }
            var grey = galaxy.GetFactionOverview(_grey)!;
            Assert.That(grey.Faction.Transactions.Count, Is.EqualTo(3), "only the newest ledger rows, newest first");
            Assert.That(grey.Faction.Transactions.Select(t => t.Description), Is.EqualTo(new[] { "row 6", "row 5", "row 4" }));
            Assert.That(grey.LedgerRows, Is.GreaterThanOrEqualTo(7), "and it says how many there are");
            Assert.That(galaxy.GetFactionOverview(-12345), Is.Null);
        }

        [Test]
        public void NormalPlayerSessions_NeverGetAnotherFactionsOverview()
        {
            var human = Join(_human);
            var grey = Join(_grey);
            Enter(SmActionKind.Observe);   // an SM session is under way while they play
            Fetch();
            foreach (var p in new[] { human, grey })
                lock (p.Events)
                {
                    Assert.That(p.Events.Any(e => e.Type == GameEventType.SmFactionOverviews || e.FactionOverviews != null), Is.False);
                    Assert.That(p.Events.Where(e => e.Faction != null).Count(), Is.GreaterThan(0));
                }
            var hf = human.Events.Last(e => e.Type == GameEventType.FactionChanged).Faction!;
            var gf = grey.Events.Last(e => e.Type == GameEventType.FactionChanged).Faction!;
            Assert.That(hf.Name, Is.Not.EqualTo(gf.Name));
            List<GameEventEnvelope> copy;
            lock (human.Events) copy = human.Events.ToList();
            var liveGalaxy = new AdminSmSnapshot(null, copy, null).ToGalaxy();
            Assert.That(liveGalaxy.FactionOverviews, Is.Empty, "a live galaxy has none");
            Assert.That(liveGalaxy.GetFactionOverview(_grey), Is.Null);
        }

        // ----- edits -----

        [Test]
        public void Edits_AreRejectedOutsideSm_AndInRevealAndObserve()
        {
            var edit = new AdminSmEdit(SmEditKind.AdjustFunds, FactionId: _grey, Amount: 1000);
            Assert.That(Server.AdminSmEdit(edit).Success, Is.False, "not in SM");
            Server.AdminRequestSm(SmActionKind.Edit);
            Assert.That(Server.AdminSmEdit(edit).Success, Is.False, "approved but not entered");
            Server.AdminLeaveSm();
            Enter(SmActionKind.Reveal);
            Assert.That(Server.AdminSmEdit(edit).Success, Is.False, "Reveal is read-only");
            Server.AdminLeaveSm();
            Enter(SmActionKind.Observe);
            var r = Server.AdminSmEdit(edit);
            Assert.That(r.Success, Is.False, "Observe is read-only");
            Assert.That(r.Reason, Does.Contain("Edit session"));
            Assert.That(Log(Server).Any(l => l.Kind == SmLogKind.Edited), Is.False);
        }

        [Test]
        public void AdjustFunds_Applies_AndTheLogCarriesTheKindOnly()
        {
            var info = (_game.Factions[_grey].TryGetDataBlob<FactionInfoDB>(out var gdb61) ? gdb61 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
            var before = info.Money.GetCurrentFunds();
            Enter(SmActionKind.Edit);
            var r = Server.AdminSmEdit(new AdminSmEdit(SmEditKind.AdjustFunds, FactionId: _grey, Amount: 12345));
            Assert.That(r.Success, Is.True, r.Reason);
            Assert.That(info.Money.GetCurrentFunds(), Is.EqualTo(before + 12345));
            Assert.That(Server.AdminSmEdit(new AdminSmEdit(SmEditKind.AdjustFunds, FactionId: _game.GameMasterFaction.Id, Amount: 1)).Success, Is.False);
            Assert.That(Server.AdminSmEdit(new AdminSmEdit(SmEditKind.AddColonyCargo, EntityId: _colony.Id, CargoId: "no-such-thing", Amount: 1)).Success, Is.False);

            var entry = Log(Server).Single(l => l.Kind == SmLogKind.Edited);
            Assert.That(entry.Edit, Is.EqualTo(SmEditKind.AdjustFunds));
            Assert.That(entry.ActionKind, Is.EqualTo("Edited AdjustFunds"));
            Assert.That(entry.Who, Is.EqualTo("Host"));
            var wire = WireJson.Serialize(entry);
            foreach (var secret in new[] { _grey.ToString(), "12345", (_game.Factions[_grey].TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb62) ? gdb62 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).GetName(_grey) })
                Assert.That(wire, Does.Not.Contain(secret));
            Assert.That(entry.FactionlessFields(), Is.True);
        }

        [Test]
        public void ClockResume_IsRejectedOverTheChannel_DuringAPausedSession()
        {
            using var admin = new AdminControlHost(_server, null, 0, token: "0123456789abcdef0123456789abcdef");
            admin.Start();
            using var c = AdminChannelClient.ConnectAsync(admin.Port, "0123456789abcdef0123456789abcdef").GetAwaiter().GetResult();
            Enter(SmActionKind.Edit);
            var resume = c.ControlClockAsync(new AdminClockRequest(AdminClockAction.Resume)).GetAwaiter().GetResult()!;
            Assert.That(resume.Success, Is.False);
            Assert.That(resume.Reason, Does.Contain("held"));
            var step = c.ControlClockAsync(new AdminClockRequest(AdminClockAction.StepOnce)).GetAwaiter().GetResult()!;
            Assert.That(step.Success, Is.False);
            var time = c.TimeControlAsync(new TimeControlRequest(TimeControlAction.Start)).GetAwaiter().GetResult()!;
            Assert.That(time.Success, Is.False);
            Assert.That(c.ControlClockAsync(new AdminClockRequest(AdminClockAction.Pause)).GetAwaiter().GetResult()!.Success, Is.True, "pause is fine");
            Assert.That(Tp.IsRunning, Is.False);
        }

        [Test]
        public void SaveDuringAnEditSession_IsAllowed_AndKeepsTheClockHeld()
        {
            StartClock();
            Enter(SmActionKind.Edit);
            var dir = Path.Combine(Path.GetTempPath(), "p4x-smsave-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var r = new HostedGameSaver(_game, Path.Combine(dir, "g.sav")).Save();
                Assert.That(r.Success, Is.True, r.Error);
                Thread.Sleep(100);
                Assert.That(Tp.IsRunning, Is.False, "the save does not resume a held clock");
                Assert.That(Server.SmHoldsClock, Is.True);
                Assert.That(File.ReadAllText(r.Path!), Does.Not.Contain(EngineGameServer.SmClockHold), "the hold is not saved");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
            Server.AdminLeaveSm();
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
        }

        // ----- Observe -----

        [Test]
        public void Observe_DoesNotPause_LogsItsOwnKinds_AndLeavingChangesNothing()
        {
            StartClock();
            Enter(SmActionKind.Observe);
            Thread.Sleep(50);
            Assert.That(Tp.IsRunning, Is.True, "Observe leaves the game running");
            Assert.That(Server.SmHoldsClock, Is.False);
            Assert.That(Server.AdminControlClock(new AdminClockRequest(AdminClockAction.Pause)), Is.True, "clock control works in Observe");
            Assert.That(SpinWait.SpinUntil(() => !Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(Server.AdminControlClock(new AdminClockRequest(AdminClockAction.Resume)), Is.True);
            Assert.That(SpinWait.SpinUntil(() => Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
            Server.AdminLeaveSm();
            Thread.Sleep(50);
            Assert.That(Tp.IsRunning, Is.True, "leaving Observe changes nothing");
            var kinds = Log(Server).Select(l => l.Kind).ToList();
            Assert.That(kinds, Does.Contain(SmLogKind.ObserveEntered));
            Assert.That(kinds.Last(), Is.EqualTo(SmLogKind.ObserveLeft));
            Assert.That(kinds, Does.Not.Contain(SmLogKind.Entered));
            Assert.That(Log(Server).Single(l => l.Kind == SmLogKind.ObserveEntered).ActionKind, Is.EqualTo("ObserveEntered"));
        }

        [Test]
        public void Observe_DisconnectEndsIt_WithNoClockChange()
        {
            Enter(SmActionKind.Observe);
            Server.AdminConnectionLost();
            Assert.That(Tp.IsRunning, Is.False, "it was paused and stays paused");
            Assert.That(Server.SmSessionKind, Is.Null);
            Assert.That(Log(Server).Last().Kind, Is.EqualTo(SmLogKind.ObserveLeft));
        }

        [Test]
        public void Observe_NeedsConsent()
        {
            var guest = Join(_grey);
            _game.SmConsentPolicy = SmConsentPolicy.Everyone();
            var r = Server.AdminRequestSm(SmActionKind.Observe);
            Assert.That(r.Outcome, Is.EqualTo(SmAccessOutcome.Pending));
            Assert.That(r.Vote!.AccessKind, Is.EqualTo(SmActionKind.Observe), "the prompt says what kind of session");
            Assert.That(Server.AdminEnterSm().Accepted, Is.False, "no entering before consent");
            Assert.That(Server.AdminSmSnapshotAsync().Result.Success, Is.False);
            _server.SubmitCommand(guest.Session, new SmConsentVoteCommand(0, r.Vote.RequestId, true));
            Assert.That(Server.AdminEnterSm().Accepted, Is.True);
            Assert.That(Server.SmSessionKind, Is.EqualTo(SmActionKind.Observe));
        }

        [Test]
        public void Observe_SnapshotsWhileRunning_AreBuiltBetweenSteps_AndThrottled()
        {
            StartClock();
            Enter(SmActionKind.Observe);
            var first = Fetch();
            Assert.That(first.Success, Is.True, first.Reason);
            Assert.That(first.Info!.ClockRunning, Is.True);
            Assert.That(Tp.IsRunning, Is.True, "a snapshot does not stop the game");
            Assert.That(AllEntities(first).Any(e => e.Id == _colony.Id), Is.True);

            var again = Server.AdminSmSnapshotAsync().Result;
            Assert.That(again.Success, Is.False, "throttled while the clock runs");
            Assert.That(again.RetryAfterMs, Is.InRange(1, 2000));
            _time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(Fetch().Success, Is.True, "fine again after the interval");

            Server.AdminControlClock(new AdminClockRequest(AdminClockAction.Pause));
            Assert.That(SpinWait.SpinUntil(() => !Tp.IsRunning, TimeSpan.FromSeconds(5)), Is.True);
            Thread.Sleep(50);
            Assert.That(Fetch().Success, Is.True, "no interval while paused");
            Assert.That(Fetch().Success, Is.True);
        }

        // ----- size -----

        [Test]
        public async Task LargeSnapshot_TransfersInChunks_OverTheChannel()
        {
            // A bigger galaxy than the fixture's one system, and small chunks so the transfer spans many frames.
            var big = TestingUtilities.CreateTestUniverse(8, new DateTime(2050, 1, 1));
            big.Settings.EnforceSingleThread = true;
            big.SmConsentPolicy = SmConsentPolicy.NoVote();
            using var server = new EngineGameServer(big) { SmSnapshotChunkBytes = 16 * 1024 };
            using var admin = new AdminControlHost(server, null, 0, token: "0123456789abcdef0123456789abcdef");
            admin.Start();
            using var c = await AdminChannelClient.ConnectAsync(admin.Port, "0123456789abcdef0123456789abcdef");
            Assert.That((await c.RequestSmAsync(SmActionKind.Reveal))!.Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Assert.That((await c.EnterSmAsync())!.Success, Is.True);
            int chunks = 0;
            var sw = Stopwatch.StartNew();
            var snap = await c.GetSmSnapshotAsync((i, n) => chunks = n);
            sw.Stop();
            Assert.That(snap.Success, Is.True, snap.Reason);
            TestContext.Progress.WriteLine($"SM snapshot: {snap.Info!.Systems} systems, {snap.Info!.Entities} entities, raw {snap.Info.RawBytes / 1024} KB, gzip {snap.Info.CompressedBytes / 1024} KB, {snap.Info.ChunkCount} chunks, {sw.ElapsedMilliseconds} ms");
            Assert.That(snap.Info.ChunkCount, Is.GreaterThan(1));
            Assert.That(chunks, Is.EqualTo(snap.Info.ChunkCount));
            int distinct = big.Systems.Select(s => s.ID).Distinct().Count();   // the test universe lists each system twice
            Assert.That(snap.Info.Systems, Is.EqualTo(distinct));
            Assert.That(snap.Info.RawBytes, Is.GreaterThan(snap.Info.CompressedBytes));
            Assert.That(snap.ToGalaxy().KnownSystems.Count, Is.EqualTo(distinct));
            Assert.That((await c.LeaveSmAsync())!.Success, Is.True);
        }
    }


    /// <summary>A real game (the EarlyTech scenario, with its NPC factions): the snapshot transfers at the default chunk size.</summary>
    [TestFixture]
    [NonParallelizable]
    public class SmSnapshotScenarioTests
    {
        [Test]
        public async Task RealisticGame_SnapshotTransfers_AndShowsTheNpcFactionsInternals()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            game.Settings.EnforceSingleThread = true;
            game.SmConsentPolicy = SmConsentPolicy.NoVote();
            using var server = new EngineGameServer(game);
            using var admin = new AdminControlHost(server, null, 0, token: "0123456789abcdef0123456789abcdef");
            admin.Start();
            using var c = await AdminChannelClient.ConnectAsync(admin.Port, "0123456789abcdef0123456789abcdef");
            Assert.That((await c.RequestSmAsync(SmActionKind.Reveal))!.Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Assert.That((await c.EnterSmAsync())!.Success, Is.True);
            var sw = Stopwatch.StartNew();
            var snap = await c.GetSmSnapshotAsync();
            sw.Stop();
            Assert.That(snap.Success, Is.True, snap.Reason);
            TestContext.Progress.WriteLine($"EarlyTech SM snapshot: {snap.Info!.Systems} systems, {snap.Info.Entities} entities, raw {snap.Info.RawBytes / 1024} KB, gzip {snap.Info.CompressedBytes / 1024} KB, {snap.Info.ChunkCount} chunk(s), {sw.ElapsedMilliseconds} ms");
            Assert.That(snap.Info.Systems, Is.EqualTo(game.Systems.Select(s => s.ID).Distinct().Count()));
            var owners = snap.Events.Where(e => e.Type == GameEventType.SystemRevealed).SelectMany(e => e.System!.Entities)
                .Where(e => e.Views.OfType<CargoStorageView>().Any()).Select(e => e.FactionId).Distinct().ToList();
            Assert.That(owners.Count, Is.GreaterThanOrEqualTo(1), "owner-only internals of the factions' colonies and ships");
            Assert.That(snap.ToGalaxy().KnownSystems.Count, Is.EqualTo(snap.Info.Systems));
            Assert.That((await c.LeaveSmAsync())!.Success, Is.True);
        }
    }

    /// <summary>EarlyTech (NPC factions with their own research and catalog designs): what the overview shows, what it costs, and that taking snapshots changes nothing.</summary>
    [TestFixture]
    [NonParallelizable]
    public class SmFactionOverviewScenarioTests
    {
        private static async Task<AdminSmSnapshot> Snapshot(Pulsar4X.Engine.Game game)
        {
            game.Settings.EnforceSingleThread = true;
            game.SmConsentPolicy = SmConsentPolicy.NoVote();
            using var server = new EngineGameServer(game);
            using var admin = new AdminControlHost(server, null, 0, token: "0123456789abcdef0123456789abcdef");
            admin.Start();
            using var c = await AdminChannelClient.ConnectAsync(admin.Port, "0123456789abcdef0123456789abcdef");
            Assert.That((await c.RequestSmAsync(SmActionKind.Observe))!.Outcome, Is.EqualTo(SmAccessOutcome.Approved));
            Assert.That((await c.EnterSmAsync())!.Success, Is.True);
            var snap = await c.GetSmSnapshotAsync();
            Assert.That(snap.Success, Is.True, snap.Reason);
            Assert.That((await c.LeaveSmAsync())!.Success, Is.True);
            return snap;
        }

        [Test]
        public async Task NpcFactions_ShowFundsResearchLabsAndDesigns_AndTheSizeIsReported()
        {
            var game = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            // Give an NPC lab work, as its AI does once it has a reason to research, so the queue and progress have something to show.
            var npcId = game.Factions.Keys.First(id => !game.IsHumanFaction(id) && id != game.GameMasterFaction.Id && id != Pulsar4X.Engine.Game.NeutralFactionId
                && game.Systems.Any(sys => sys.GetAllEntitiesWithDataBlob<Pulsar4X.Technology.ResearcherDB>().Any(l => l.FactionOwnerID == id)));
            var npcData = (game.Factions[npcId].TryGetDataBlob<FactionInfoDB>(out var gdb63) ? gdb63 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB))).Data;
            var tech = npcData.Techs.Values.First(t => npcData.IsResearchable(t.UniqueID));
            tech.ResearchProgress = 7;
            (game.Systems.SelectMany(sys => sys.GetAllEntitiesWithDataBlob<Pulsar4X.Technology.ResearcherDB>()).First(l => l.FactionOwnerID == npcId).TryGetDataBlob<Pulsar4X.Technology.ResearcherDB>(out var gdb64) ? gdb64 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Technology.ResearcherDB))).TechQueue.Enqueue(tech.UniqueID);
            var snap = await Snapshot(game);
            var galaxy = snap.ToGalaxy();
            var watchedNpc = galaxy.GetFactionOverview(npcId)!;
            Assert.That(watchedNpc.Labs.Any(l => l.TechQueue.Contains(tech.UniqueID)), Is.True, "the lab's queue");
            Assert.That(watchedNpc.Labs.Any(l => l.PointsPerDay.Value > 0), Is.True, "and its output");
            Assert.That(watchedNpc.Research!.Techs.Single(t => t.Id == tech.UniqueID).ResearchProgress, Is.EqualTo(7), "and the progress");
            var npcs = galaxy.FactionOverviews.Where(o => o.IsNpc).ToList();
            Assert.That(npcs, Is.Not.Empty, "an NPC faction is in the snapshot");
            Assert.That(galaxy.FactionOverviews.Any(o => !o.IsNpc), Is.True, "and the player's faction");
            Assert.That(galaxy.FactionOverviews.Select(o => o.FactionId), Is.Unique);
            foreach (var o in galaxy.FactionOverviews)
            {
                var info = (game.Factions[o.FactionId].TryGetDataBlob<FactionInfoDB>(out var gdb65) ? gdb65 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
                Assert.That(o.Faction.Funds, Is.EqualTo(info.Money.GetCurrentFunds()), o.Faction.Name);
                Assert.That(o.Faction.Transactions.Count, Is.LessThanOrEqualTo(50));
                Assert.That(o.Research!.Techs.Count, Is.EqualTo(info.Data.Techs.Count), o.Faction.Name);
                Assert.That(o.ComponentDesigns!.Designs.Count, Is.EqualTo(info.ComponentDesigns.Count), o.Faction.Name);
                Assert.That(o.ShipDesigns.Count, Is.EqualTo(info.ShipDesigns.Count), o.Faction.Name);
            }
            var labs = npcs.Sum(o => o.Labs.Count);
            var queued = npcs.Sum(o => o.Labs.Count(l => l.TechQueue.Count > 0));
            var withProgress = npcs.Sum(o => o.Research!.Techs.Count(t => t.ResearchProgress > 0));
            TestContext.Progress.WriteLine($"EarlyTech overviews: {galaxy.FactionOverviews.Count} factions ({npcs.Count} NPC), NPC labs {labs} ({queued} with a queue), "
                + $"NPC techs with progress {withProgress}, NPC component designs {npcs.Sum(o => o.ComponentDesigns!.Designs.Count)}, NPC ship designs {npcs.Sum(o => o.ShipDesigns.Count)}");
            var ov = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(snap.Events.Single(e => e.Type == GameEventType.SmFactionOverviews), WireJson.Options);
            using var packed = new MemoryStream();
            using (var gz = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Fastest, true)) gz.Write(ov, 0, ov.Length);
            TestContext.Progress.WriteLine($"EarlyTech overviews alone: raw {ov.Length / 1024} KB, gzip {packed.Length / 1024} KB");
            TestContext.Progress.WriteLine($"EarlyTech SM snapshot with overviews: raw {snap.Info!.RawBytes / 1024} KB, gzip {snap.Info.CompressedBytes / 1024} KB, {snap.Info.ChunkCount} chunk(s)");
            Assert.That(npcs.Sum(o => o.ComponentDesigns!.Designs.Count), Is.GreaterThan(0), "NPC component designs, catalog designs included");
            Assert.That(snap.Info.Factions, Is.EqualTo(galaxy.FactionOverviews.Count));
        }

        [Test]
        public async Task TakingSnapshots_ChangesNothing_TheGameRunsOnTheSame()
        {
            const int days = 20;
            static string Fingerprint(Pulsar4X.Engine.Game g) => string.Join("\n", g.Factions.Values.Where(f => f.HasDataBlob<FactionInfoDB>()).Select(f =>
            {
                var i = (f.TryGetDataBlob<FactionInfoDB>(out var gdb66) ? gdb66 : throw new System.Collections.Generic.KeyNotFoundException(nameof(FactionInfoDB)));
                return $"{(f.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var gdb67) ? gdb67 : throw new System.Collections.Generic.KeyNotFoundException(nameof(Pulsar4X.Names.NameDB))).DefaultName} funds={i.Money.GetCurrentFunds()} rows={i.Money.GetAllTransactions().Count} " +
                       $"tech={string.Join(",", i.Data.Techs.Values.OrderBy(t => t.UniqueID, StringComparer.Ordinal).Select(t => t.UniqueID + ":" + t.Level + "/" + t.ResearchProgress))} " +
                       $"cdesigns={i.ComponentDesigns.Count} sdesigns={i.ShipDesigns.Count}";
            }).OrderBy(x => x, StringComparer.Ordinal)) + $"\ndate={g.TimePulse.GameGlobalDateTime:O}";
            static void Run(Pulsar4X.Engine.Game g)
            {
                g.Settings.EnforceSingleThread = true;
                var target = g.TimePulse.GameGlobalDateTime.AddDays(days);
                for (int step = 0; step < 50 * days && g.TimePulse.GameGlobalDateTime < target; step++)
                {
                    g.TimePulse.TimeStep(target);
                    Assert.That(g.TimePulse.LastFault, Is.Null, () => g.TimePulse.LastFault!.Report);
                }
            }

            var watched = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            await Snapshot(watched);
            Run(watched);
            var later = (await Snapshot(watched)).ToGalaxy();
            var npcs = later.FactionOverviews.Where(o => o.IsNpc).ToList();
            TestContext.Progress.WriteLine($"EarlyTech after {days} days: NPC labs with a queue {npcs.Sum(o => o.Labs.Count(l => l.TechQueue.Count > 0))}, techs with progress {npcs.Sum(o => o.Research!.Techs.Count(t => t.ResearchProgress > 0))}, ledger rows {npcs.Sum(o => o.Faction.Transactions.Count)}");
            var withSnapshots = Fingerprint(watched);

            var control = GameSetup.NewFromScenario("Data", "Pulsar4x.Scenario.EarlyTech", 4242).Game;
            Run(control);
            Assert.That(withSnapshots, Is.EqualTo(Fingerprint(control)));
        }
    }

    internal static class SmLogEntryTestExtensions
    {
        // The log record has no field that could hold a faction, entity, place or amount.
        public static bool FactionlessFields(this SmLogEntry e)
            => typeof(SmLogEntry).GetProperties().All(p => p.Name is not ("FactionId" or "EntityId" or "CargoId" or "Amount" or "Name" or "SystemId"));
    }
}
