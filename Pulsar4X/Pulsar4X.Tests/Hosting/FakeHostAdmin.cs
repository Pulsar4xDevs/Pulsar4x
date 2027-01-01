using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Client.Hosting;
using SmLogEntry = Pulsar4X.Client.Hosting.SmLogEntry;

namespace Pulsar4X.Tests.Hosting
{
    /// <summary>A scriptable <see cref="IHostAdminChannel"/> that records what it was asked.</summary>
    internal sealed class FakeHostAdmin : IHostAdminChannel
    {
        public bool IsSupported { get; set; } = true;
        public string UnsupportedReason => "fake: not connected";
        public HostSaveResult ShutdownResult { get; set; } = new(true, "/s.sav", null);
        public SmAccessResult SmResult { get; set; } = new(SmConsentOutcome.Approved);
        public HostAdminResult EnterResult { get; set; } = HostAdminResult.Ok();
        public List<string> Calls { get; } = new();
        public TaskCompletionSource<SmAccessResult>? PendingVote { get; set; }

        public Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default) => Task.FromResult<HostClockStatus?>(null);
        public Task<HostAdminResult> ControlClockAsync(HostClockRequest request, CancellationToken ct = default)
        { Calls.Add("clock " + request.Action); return Task.FromResult(HostAdminResult.Ok()); }
        public Task<HostSaveResult> SaveAsync(string? path, CancellationToken ct = default, Action<string>? onProgress = null)
        { Calls.Add("save"); onProgress?.Invoke("Saving"); return Task.FromResult(new HostSaveResult(true, path, null)); }
        public Task<HostSaveResult> ShutdownAsync(CancellationToken ct = default, Action<string>? onProgress = null)
        { Calls.Add("shutdown"); onProgress?.Invoke("Saving"); return Task.FromResult(ShutdownResult); }
        public Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default) => Task.FromResult<SmConsentThreshold?>(null);
        public Task<HostAdminResult> SetSmConsentThresholdAsync(SmConsentThreshold threshold, CancellationToken ct = default)
        { Calls.Add("setSm " + threshold.Kind); return Task.FromResult(HostAdminResult.Ok()); }
        public event Action<SmVoteStatus>? SmVoteReceived;
        public void RaiseVote(SmVoteStatus vote) => SmVoteReceived?.Invoke(vote);
        public Task<SmAccessResult> RequestSmPendingAsync(string accessKind, CancellationToken ct = default)
        { Calls.Add("request " + accessKind); return PendingVote?.Task ?? Task.FromResult(SmResult); }
        public Task<SmAccessResult> RequestSmAccessAsync(string accessKind, CancellationToken ct = default)
            => RequestSmPendingAsync(accessKind, ct);
        public Task<HostAdminResult> CancelSmRequestAsync(CancellationToken ct = default)
        { Calls.Add("cancel"); PendingVote?.TrySetResult(new SmAccessResult(SmConsentOutcome.Cancelled)); return Task.FromResult(HostAdminResult.Ok()); }
        public Task<HostAdminResult> EnterSmAsync(CancellationToken ct = default) { Calls.Add("enter"); return Task.FromResult(EnterResult); }
        public Task<HostAdminResult> LeaveSmAsync(CancellationToken ct = default) { Calls.Add("leave"); return Task.FromResult(HostAdminResult.Ok()); }
        public Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SmLogEntry>>(Array.Empty<SmLogEntry>());

        public HostSmSession? Session { get; set; }
        public Task<HostSmSession?> GetSmSessionAsync(CancellationToken ct = default) => Task.FromResult(Session);

        /// <summary>What <see cref="GetSmSnapshotAsync"/> hands out, in order; the last one repeats. Empty: a failure.</summary>
        public Queue<HostSmSnapshotResult> Snapshots { get; } = new();
        public HostSmSnapshotResult? LastSnapshot { get; set; }
        public TaskCompletionSource<HostSmSnapshotResult>? SnapshotGate { get; set; }
        public int SnapshotCalls;
        public int SnapshotsInFlight;
        public int MaxSnapshotsInFlight;
        public async Task<HostSmSnapshotResult> GetSmSnapshotAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref SnapshotCalls);
            int now = Interlocked.Increment(ref SnapshotsInFlight);
            int seen; while ((seen = MaxSnapshotsInFlight) < now && Interlocked.CompareExchange(ref MaxSnapshotsInFlight, now, seen) != seen) { }
            try
            {
                lock (Calls) Calls.Add("snapshot");
                if (SnapshotGate is { } gate) return await gate.Task.ConfigureAwait(false);
                lock (Snapshots)
                {
                    if (Snapshots.Count > 0) LastSnapshot = Snapshots.Dequeue();
                    return LastSnapshot ?? HostSmSnapshotResult.Fail("No snapshot.");
                }
            }
            finally { Interlocked.Decrement(ref SnapshotsInFlight); }
        }

        public List<Pulsar4X.Api.Net.AdminSmEdit> Edits { get; } = new();
        public HostSmEditResult EditResult { get; set; } = new(true, null, 1);
        public Task<HostSmEditResult> SmEditAsync(Pulsar4X.Api.Net.AdminSmEdit edit, CancellationToken ct = default)
        { Calls.Add("edit " + edit.Kind); Edits.Add(edit); return Task.FromResult(EditResult); }

        public TimePolicy? Policy { get; set; }
        public Task<TimePolicy?> GetTimePolicyAsync(CancellationToken ct = default) => Task.FromResult(Policy);
        public Task<HostAdminResult> SetTimePolicyAsync(TimePolicy policy, CancellationToken ct = default)
        { Calls.Add("setTimePolicy"); Policy = policy; return Task.FromResult(HostAdminResult.Ok()); }

        public Pulsar4X.Api.Net.AdminWebStatus? Web { get; set; }
        public List<Pulsar4X.Api.Net.AdminWebControlRequest> WebRequests { get; } = new();
        public Task<Pulsar4X.Api.Net.AdminWebStatus?> GetWebStatusAsync(CancellationToken ct = default) => Task.FromResult(Web);
        public Task<HostAdminResult> ControlWebAsync(Pulsar4X.Api.Net.AdminWebControlRequest request, CancellationToken ct = default)
        { Calls.Add("web " + request.Action); WebRequests.Add(request); return Task.FromResult(HostAdminResult.Ok()); }
        public Task<Pulsar4X.Api.Net.AdminJoinTicketResult> GetJoinTicketAsync(int factionId, CancellationToken ct = default)
        { Calls.Add("ticket " + factionId); return Task.FromResult(new Pulsar4X.Api.Net.AdminJoinTicketResult(true, null, "ticket:FAKE", DateTime.UtcNow.AddMinutes(15))); }
        public Task<Pulsar4X.Api.Net.AdminNewcomerResult> AddNewcomerAsync(string name, CancellationToken ct = default)
        { Calls.Add("newcomer " + name); return Task.FromResult(new Pulsar4X.Api.Net.AdminNewcomerResult(true, null, 42)); }

        public void Dispose() { }
    }

    internal sealed class FakeSmView : ISmViewOpener
    {
        public FakeSmView(bool canOpen) { CanOpen = canOpen; }
        public bool CanOpen { get; set; }
        public string? MissingReason => CanOpen ? null : "fake: cannot open";
        public bool Opened { get; private set; }
        public bool OpenResult { get; set; } = true;
        public string? OpenError => OpenResult ? null : "fake: the view could not open";
        public string? OpenedKind { get; private set; }
        public Task<bool> OpenAsync(string accessKind, CancellationToken ct = default) { Opened = OpenResult; OpenedKind = accessKind; return Task.FromResult(OpenResult); }
        public void Close() => Opened = false;
    }
}
