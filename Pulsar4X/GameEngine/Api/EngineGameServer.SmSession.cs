using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;
using Pulsar4X.Colonies;
using Pulsar4X.Factions;
using Pulsar4X.Storage;

namespace Pulsar4X.Engine.Api
{
    // The SM session itself, once consent is given (EngineGameServer.SmConsent.cs): Reveal and Edit hold the clock paused for
    // the whole session and restore it on leave; Observe leaves the clock alone. The console sees the game through pulled,
    // full-visibility snapshots (the GameMaster's initial-state push, gzip, chunked) and changes it with admin.smEdit.
    public sealed partial class EngineGameServer
    {
        internal const string SmClockHold = "Space Master session";

        /// <summary>While the clock runs (Observe), at most one snapshot per this interval. Paused sessions are limited only to
        /// one build at a time.</summary>
        public TimeSpan SmSnapshotMinInterval { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>Largest slice of the compressed snapshot per <see cref="AdminOp.SmSnapshotChunk"/> reply (default 512 KB,
        /// well under every frame limit). Settable for tests.</summary>
        public int SmSnapshotChunkBytes { get; set; } = 512 * 1024;

        /// <summary>How many of the newest ledger rows of each faction an SM snapshot carries (the whole ledger of a long game is large).</summary>
        public int SmOverviewLedgerRows { get; set; } = 50;

        /// <summary>How long entering Reveal/Edit waits for the step in progress to stop before it refuses (the console's
        /// request times out at 10 s, so this stays below that). Settable for tests.</summary>
        public TimeSpan SmHoldStopTimeout { get; set; } = TimeSpan.FromSeconds(5);

        private bool _smClockWasRunning;
        private bool _smChunkWasRunning;
        private TimeSpan _smClockTick;
        private volatile bool _smHolding;

        private sealed class SmSnapshotBlob
        {
            public Guid Id;
            public byte[] Bytes = Array.Empty<byte>();
            public AdminSmSnapshotInfo Info = new(false);
        }

        private readonly object _smSnapLock = new();
        private SmSnapshotBlob? _smSnapshot;
        private bool _smSnapInFlight;
        private DateTimeOffset _smLastSnap = DateTimeOffset.MinValue;
        private readonly List<TaskCompletionSource<bool>> _smSnapWaiters = new();

        /// <summary>True while a paused SM session (Reveal or Edit) holds the clock.</summary>
        public bool SmHoldsClock { get { lock (_smLock) return _smHolding; } }

        // On entering Reveal/Edit: remember the clock, hold it, stop it, and wait (bounded) for the step in progress to finish, so
        // the snapshot and edits see a still game. The stop goes straight to the clock: under a chunk policy a player's Pause is
        // ignored, but SM halts a running chunk mid-way like an event stop does (the chunk keeps its end and resumes on leave).
        // False when the clock did not stop within SmHoldStopTimeout: the hold is undone and the caller refuses.
        private bool SmHoldClock()
        {
            var tp = _game.TimePulse;
            lock (_smLock)
            {
                _smClockWasRunning = tp.IsRunning;
                _smChunkWasRunning = _chunkRunning;
                _smClockTick = tp.Ticklength;
                _smHolding = true;
            }
            tp.HoldReason = SmClockHold;
            if (tp.IsRunning) tp.PauseTime();
            if (!tp.WaitUntilStopped(SmHoldStopTimeout) || tp.IsRunning)
            {
                // Refused. The stop was already asked for and the step is still winding down, so a Start now would be a no-op
                // and the clock would end up stopped: lift the hold now, and restart a clock that was running once it has stopped.
                bool wasRunning, chunkWasRunning;
                lock (_smLock) { wasRunning = _smClockWasRunning; chunkWasRunning = _smChunkWasRunning; _smClockWasRunning = false; _smChunkWasRunning = _chunkRunning; }
                SmReleaseClock();
                if (wasRunning)
                    _ = Task.Run(() =>
                    {
                        tp.WaitUntilStopped();
                        if (!SmHoldsClock && !tp.IsRunning && (_game.TimePolicy.Chunks == null || chunkWasRunning))
                            AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Start));
                    });
                return false;
            }
            BroadcastTimeChanged();
            return true;
        }

        // On leaving (or the console dropping): put the clock back as it was, running or paused, at the same tick length.
        private void SmReleaseClock()
        {
            bool wasRunning, chunkWasRunning; TimeSpan tick;
            lock (_smLock)
            {
                if (!_smHolding) return;
                _smHolding = false;
                wasRunning = _smClockWasRunning;
                chunkWasRunning = _smChunkWasRunning;
                tick = _smClockTick;
            }
            var tp = _game.TimePulse;
            tp.HoldReason = null;
            if (tick > TimeSpan.Zero) tp.Ticklength = tick;
            // A chunk that came due during the hold could not start its clock; it runs now.
            bool chunkBeganDuringHold = _game.TimePolicy.Chunks != null && _chunkRunning && !chunkWasRunning;
            if (wasRunning || chunkBeganDuringHold) AdminSetTimeControl(new TimeControlRequest(TimeControlAction.Start));
            else BroadcastTimeChanged();
        }

        private void SmDropSnapshot()
        {
            lock (_smSnapLock) _smSnapshot = null;
        }

        /// <summary>The kind of SM session the console is in, or null when it is not in one.</summary>
        public SmActionKind? SmSessionKind
        {
            get { lock (_smLock) return _smState == SmAccessState.Entered ? _smAction : null; }
        }

        /// <summary>admin.smSnapshot: build a fresh full-visibility snapshot (in SM only), throttled. While the clock runs it is
        /// built on the engine thread between steps, like the server's other pushes.</summary>
        public async Task<AdminSmSnapshotInfo> AdminSmSnapshotAsync()
        {
            var kind = SmSessionKind;
            if (kind == null) return new AdminSmSnapshotInfo(false, "Not in an SM session.");
            var now = Clock.GetUtcNow();
            lock (_smSnapLock)
            {
                if (_smSnapInFlight) return new AdminSmSnapshotInfo(false, "A snapshot is already being built.", RetryAfterMs: 250);
                if (_game.TimePulse.IsRunning && now - _smLastSnap < SmSnapshotMinInterval)
                {
                    int wait = (int)Math.Ceiling((SmSnapshotMinInterval - (now - _smLastSnap)).TotalMilliseconds);
                    return new AdminSmSnapshotInfo(false, "Too soon: snapshots are throttled while the clock runs.", RetryAfterMs: Math.Max(1, wait));
                }
                _smSnapInFlight = true;
            }
            try
            {
                if (_game.TimePulse.IsRunning)
                {
                    // Hand the build to the engine thread (the next global date change, or the stop), so it never races a step.
                    var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_smSnapLock) _smSnapWaiters.Add(waiter);
                    if (!_game.TimePulse.IsRunning) ServiceSmSnapshotWaiters();   // it stopped in between: nobody else will
                    var done = await Task.WhenAny(waiter.Task, Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
                    if (done != waiter.Task)
                    {
                        lock (_smSnapLock) _smSnapWaiters.Remove(waiter);
                        return new AdminSmSnapshotInfo(false, "The engine did not reach a step boundary in time.", RetryAfterMs: 1000);
                    }
                }
                else
                {
                    BuildSmSnapshot();
                }
                lock (_smSnapLock)
                {
                    _smLastSnap = Clock.GetUtcNow();
                    return _smSnapshot?.Info ?? new AdminSmSnapshotInfo(false, "The snapshot could not be built.");
                }
            }
            finally
            {
                lock (_smSnapLock) _smSnapInFlight = false;
            }
        }

        // Engine thread (date change / stop): build one snapshot for whoever is waiting.
        private void ServiceSmSnapshotWaiters()
        {
            TaskCompletionSource<bool>[] waiters;
            lock (_smSnapLock)
            {
                if (_smSnapWaiters.Count == 0) return;
                waiters = _smSnapWaiters.ToArray();
                _smSnapWaiters.Clear();
            }
            try { BuildSmSnapshot(); }
            finally { foreach (var w in waiters) w.TrySetResult(true); }
        }

        private void BuildSmSnapshot()
        {
            var kind = SmSessionKind;
            if (kind == null) return;
            var gm = _game.GameMasterFaction.Id;
            var events = new List<GameEventEnvelope>();
            // The initial-state push a local SM (GameMaster) session gets on subscribe, with each owned entity's owner views.
            var projector = new GameProjector(_game) { OwnerViewsForGameMaster = true };
            PushInitialState(new PlayerSession(Guid.Empty, gm), events.Add, projector);
            // Every faction's funds, research and designs, for watching the NPC AIs. Snapshots only: no live session gets this.
            var overviews = projector.ProjectFactionOverviews(SmOverviewLedgerRows);
            events.Add(new GameEventEnvelope(GameEventType.SmFactionOverviews, FactionOverviews: overviews));

            byte[] raw = JsonSerializer.SerializeToUtf8Bytes(events, WireJson.Options);
            byte[] packed;
            using (var ms = new MemoryStream(raw.Length / 6 + 1024))
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(raw, 0, raw.Length);
                packed = ms.ToArray();
            }
            var systems = events.Where(e => e.Type == GameEventType.SystemRevealed && e.System != null).Select(e => e.System!).ToList();
            var id = Guid.NewGuid();
            int chunk = Math.Max(1024, SmSnapshotChunkBytes);
            var info = new AdminSmSnapshotInfo(true, null, id, kind, _game.TimePulse.GameGlobalDateTime, _game.TimePulse.IsRunning,
                AdminSmSnapshotInfo.GzipJsonEnvelopes, raw.LongLength, packed.LongLength, chunk,
                (packed.Length + chunk - 1) / chunk, Convert.ToHexString(SHA256.HashData(packed)),
                systems.Count, systems.Sum(s => s.Entities?.Count ?? 0), Factions: overviews.Count);
            lock (_smSnapLock) _smSnapshot = new SmSnapshotBlob { Id = id, Bytes = packed, Info = info };
        }

        /// <summary>admin.smSnapshotChunk: one slice of the newest snapshot.</summary>
        public AdminSmSnapshotChunk AdminSmSnapshotChunk(AdminSmSnapshotChunkRequest request)
        {
            if (SmSessionKind == null) return new AdminSmSnapshotChunk(false, "Not in an SM session.", request.SnapshotId, request.Index, null);
            SmSnapshotBlob? blob;
            lock (_smSnapLock) blob = _smSnapshot;
            if (blob == null || blob.Id != request.SnapshotId)
                return new AdminSmSnapshotChunk(false, "That snapshot is gone (a newer one replaced it); request a new one.", request.SnapshotId, request.Index, null);
            if (request.Index < 0 || request.Index >= blob.Info.ChunkCount)
                return new AdminSmSnapshotChunk(false, "No such chunk.", request.SnapshotId, request.Index, null);
            int size = blob.Info.ChunkBytes;
            int start = request.Index * size;
            int len = Math.Min(size, blob.Bytes.Length - start);
            return new AdminSmSnapshotChunk(true, null, blob.Id, request.Index, blob.Bytes.AsSpan(start, len).ToArray());
        }

        /// <summary>admin.smEdit: only in an Edit session, with the clock held. Logged by kind only.</summary>
        public AdminSmEditResult AdminSmEdit(AdminSmEdit? edit)
        {
            if (edit == null || !Enum.IsDefined(edit.Kind)) return new AdminSmEditResult(false, "Malformed SM edit.");
            var kind = SmSessionKind;
            if (kind == null) return new AdminSmEditResult(false, "Not in an SM session.");
            if (kind != SmActionKind.Edit) return new AdminSmEditResult(false, $"Edits need an Edit session (this one is {kind}).");
            if (!SmHoldsClock || _game.TimePulse.IsRunning) return new AdminSmEditResult(false, "The clock must be held for edits.");

            // An edit may publish or take ids through the static paths: on this (the admin channel's) thread they work for this game.
            AdminSmEditResult result;
            using (_game.EnterScope())
                result = edit.Kind switch
                {
                    SmEditKind.AdjustFunds => EditAdjustFunds(edit),
                    SmEditKind.AddColonyCargo => EditAddColonyCargo(edit),
                    _ => new AdminSmEditResult(false, "Unsupported SM edit."),
                };
            if (result.Success) AppendSmLog(new SmLogEntry { Kind = SmLogKind.Edited, Action = SmActionKind.Edit, Edit = edit.Kind });
            return result;
        }

        private AdminSmEditResult EditAdjustFunds(AdminSmEdit edit)
        {
            if (edit.FactionId is not { } fid || !_game.Factions.TryGetValue(fid, out var faction) || fid == _game.GameMasterFaction.Id
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return new AdminSmEditResult(false, "No such faction.");
            if (edit.Amount == 0) return new AdminSmEditResult(false, "Amount must not be zero.");
            info.Money.AddTransaction(_game.TimePulse.GameGlobalDateTime, TransactionCategory.SpaceMaster, "Space Master adjustment", edit.Amount);
            return new AdminSmEditResult(true, null, edit.Amount);
        }

        private AdminSmEditResult EditAddColonyCargo(AdminSmEdit edit)
        {
            if (edit.EntityId is not { } eid || !_game.GlobalManager.TryGetGlobalEntityById(eid, out var colony) || !colony.HasDataBlob<ColonyInfoDB>()
                || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return new AdminSmEditResult(false, "No such colony.");
            if (edit.Amount == 0 || edit.Amount != decimal.Truncate(edit.Amount) || Math.Abs(edit.Amount) > long.MaxValue / 2)
                return new AdminSmEditResult(false, "Amount must be a non-zero whole number of units.");
            if (string.IsNullOrEmpty(edit.CargoId)
                || !_game.Factions.TryGetValue(colony.FactionOwnerID, out var owner)
                || !owner.TryGetDataBlob<FactionInfoDB>(out var info)
                || (info.Data.CargoGoods.GetAny(edit.CargoId) ?? info.Data.LockedCargoGoods.GetAny(edit.CargoId)) is not { } item)   // SM may add not-yet-researched goods
                return new AdminSmEditResult(false, "Unknown cargo item for this colony's owner.");
            long units = (long)edit.Amount;
            long moved = units > 0 ? storage.AddCargoByUnit(item, units) : -storage.RemoveCargoByUnit(item, -units);
            if (moved == 0) return new AdminSmEditResult(false, units > 0 ? "The colony cannot store that." : "The colony has none of that.");
            return new AdminSmEditResult(true, null, moved);
        }
    }
}
