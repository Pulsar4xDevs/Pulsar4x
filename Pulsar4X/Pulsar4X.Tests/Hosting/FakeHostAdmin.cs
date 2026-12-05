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
        public void Dispose() { }
    }

    internal sealed class FakeSmView : ISmViewOpener
    {
        public FakeSmView(bool canOpen) { CanOpen = canOpen; }
        public bool CanOpen { get; }
        public string? MissingReason => CanOpen ? null : "fake: cannot open";
        public bool Opened { get; private set; }
        public bool OpenResult { get; set; } = true;
        public Task<bool> OpenAsync(CancellationToken ct = default) { Opened = OpenResult; return Task.FromResult(OpenResult); }
        public void Close() => Opened = false;
    }
}
