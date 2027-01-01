using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>
/// <see cref="IHostAdminChannel"/> over <see cref="AdminChannelClient"/>. Reads the server's handoff file (the path in the
/// <see cref="HostedServerRecord"/>), checks it is this server's (pid), connects to 127.0.0.1 with the per-run token and
/// keeps the connection up: it retries every second until it connects and again if the connection drops. The token stays
/// in memory only for the hello. <see cref="IsSupported"/> is true while connected.
/// </summary>
public sealed class AdminChannelHostChannel : IHostAdminChannel
{
    private readonly HostedServerRecord _record;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private AdminChannelClient? _client;
    private string _reason = "Waiting for the server's admin channel...";
    private SmConsentPolicy? _lastPolicy;

    public AdminChannelHostChannel(HostedServerRecord record)
    {
        _record = record;
        _ = Task.Run(ConnectLoop);
    }

    public bool IsSupported { get { lock (_gate) return _client != null; } }
    public string UnsupportedReason { get { lock (_gate) return _reason; } }

    private AdminChannelClient? Client { get { lock (_gate) return _client; } }

    private async Task ConnectLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            if (Client == null)
            {
                try { await TryConnectAsync().ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException)
                {
                    SetReason("The admin channel refused or dropped the connection: " + e.Message);
                }
                if (!ServerProcessManager.IsRunning(_record))
                    SetReason("The server process has exited.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task TryConnectAsync()
    {
        var handoff = AdminChannelClient.ReadHandoff(_record.AdminFile);
        if (handoff == null) { SetReason("Waiting for the server's admin channel (no handoff file yet)..."); return; }
        if (!HostAdminMapping.HandoffMatches(handoff, _record)) { SetReason("The admin handoff file is from another server run."); return; }

        var client = await AdminChannelClient.ConnectAsync(handoff.Port, handoff.Token, _cts.Token).ConfigureAwait(false);
        client.ConnectionLost += () => Dropped(client);
        client.EventReceived += OnEvent;
        // Pushed SmConsentVote / SmLog events (needed for a long empty-server wait). Other ops keep working.
        _ = client.SubscribeAsync();
        lock (_gate)
        {
            if (_cts.IsCancellationRequested) { client.Dispose(); return; }
            _client = client;
            _reason = "";
        }
    }

    public event Action<SmVoteStatus>? SmVoteReceived;

    private void OnEvent(GameEventEnvelope e)
    {
        if (e.Type == GameEventType.SmConsentVote && e.SmVote != null)
            SmVoteReceived?.Invoke(e.SmVote);
    }

    private void Dropped(AdminChannelClient client)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_client, client)) return;
            _client = null;
            _reason = "The admin connection dropped; reconnecting...";
        }
        client.Dispose();
    }

    private void SetReason(string reason) { lock (_gate) if (_client == null) _reason = reason; }

    private async Task<T?> Run<T>(Func<AdminChannelClient, Task<T?>> call) where T : class
    {
        var c = Client;
        if (c == null) return null;
        try { return await call(c).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { return null; }
    }

    public async Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default)
        => await Run(c => c.GetClockAsync()).ConfigureAwait(false) is { } clock ? HostAdminMapping.ToClock(clock) : null;

    public async Task<HostAdminResult> ControlClockAsync(HostClockRequest request, CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported
            : HostAdminMapping.ToResult(await Run(c => c.ControlClockAsync(HostAdminMapping.ToRequest(request))).ConfigureAwait(false));

    public async Task<HostSaveResult> SaveAsync(string? path, CancellationToken ct = default, Action<string>? onProgress = null)
        => Client == null ? HostSaveResult.NotReachable(UnsupportedReason)
            : HostAdminMapping.ToSave(await Run(c => c.SaveAsync(path, onProgress: Progress(onProgress))).ConfigureAwait(false));

    public async Task<HostSaveResult> ShutdownAsync(CancellationToken ct = default, Action<string>? onProgress = null)
        => Client == null ? HostSaveResult.NotReachable(UnsupportedReason)
            : HostAdminMapping.ToSave(await Run(c => c.ShutdownAsync(onProgress: Progress(onProgress))).ConfigureAwait(false));

    private static Action<AdminProgress>? Progress(Action<string>? onProgress)
        => onProgress == null ? null : p => onProgress(p.Stage);

    public async Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default)
    {
        var p = await Run(c => c.GetSmPolicyAsync()).ConfigureAwait(false);
        if (p == null) return null;
        _lastPolicy = p;
        return HostAdminMapping.ToThreshold(p);
    }

    public async Task<HostAdminResult> SetSmConsentThresholdAsync(SmConsentThreshold threshold, CancellationToken ct = default)
    {
        if (Client == null) return HostAdminResult.Unsupported;
        var policy = HostAdminMapping.ToPolicy(threshold, _lastPolicy);
        if (policy.Validate() is { } bad) return HostAdminResult.Fail(bad);
        return HostAdminMapping.ToResult(await Run(c => c.SetSmPolicyAsync(policy)).ConfigureAwait(false));
    }

    public async Task<SmAccessResult> RequestSmPendingAsync(string accessKind, CancellationToken ct = default)
    {
        if (Client == null) return new SmAccessResult(SmConsentOutcome.NeedsServerSupport, UnsupportedReason);
        if (!Enum.TryParse<SmActionKind>(accessKind, ignoreCase: true, out var kind))
            return new SmAccessResult(SmConsentOutcome.Failed, $"Unknown SM access kind \"{accessKind}\".");
        return HostAdminMapping.ToAccessResult(await Run(c => c.RequestSmPendingAsync(kind)).ConfigureAwait(false));
    }

    /// <summary>Starts the request with <see cref="RequestSmPendingAsync"/> and waits for a matching pushed vote to finish
    /// (WaitingForPlayers → Open → a final state). Does not use the blocking <c>RequestSmAsync</c>.</summary>
    public async Task<SmAccessResult> RequestSmAccessAsync(string accessKind, CancellationToken ct = default)
    {
        var started = await RequestSmPendingAsync(accessKind, ct).ConfigureAwait(false);
        if (started.Outcome != SmConsentOutcome.Pending) return started;
        if (HostAdminMapping.ToAccessResult(started.Vote) is { } already) return already;
        var id = started.Vote?.RequestId;
        if (id == null) return new SmAccessResult(SmConsentOutcome.Failed, started.Reason ?? "The server did not return a request id.");

        var tcs = new TaskCompletionSource<SmAccessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnVote(SmVoteStatus vote)
        {
            if (vote.RequestId != id) return;
            if (HostAdminMapping.ToAccessResult(vote) is { } done) tcs.TrySetResult(done);
        }
        SmVoteReceived += OnVote;
        try
        {
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new SmAccessResult(SmConsentOutcome.Cancelled, "The request was cancelled.");
        }
        finally { SmVoteReceived -= OnVote; }
    }

    public async Task<HostAdminResult> CancelSmRequestAsync(CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported : HostAdminMapping.ToResult(await Run(c => c.CancelSmAsync()).ConfigureAwait(false));

    public async Task<HostAdminResult> EnterSmAsync(CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported : HostAdminMapping.ToResult(await Run(c => c.EnterSmAsync()).ConfigureAwait(false));

    public async Task<HostAdminResult> LeaveSmAsync(CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported : HostAdminMapping.ToResult(await Run(c => c.LeaveSmAsync()).ConfigureAwait(false));

    public async Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default)
        => HostAdminMapping.ToLog(await Run(c => c.GetSmLogAsync()).ConfigureAwait(false));

    public async Task<TimePolicy?> GetTimePolicyAsync(CancellationToken ct = default)
        => (await Run(c => c.GetStatusAsync()).ConfigureAwait(false))?.TimePolicy;

    public async Task<HostAdminResult> SetTimePolicyAsync(TimePolicy policy, CancellationToken ct = default)
    {
        if (Client == null) return HostAdminResult.Unsupported;
        if (policy.Validate() is { } bad) return HostAdminResult.Fail(bad);
        return HostAdminMapping.ToResult(await Run(c => c.SetTimePolicyAsync(policy)).ConfigureAwait(false));
    }

    public Task<AdminWebStatus?> GetWebStatusAsync(CancellationToken ct = default) => Run(c => c.GetWebStatusAsync());

    public async Task<HostNewEmpires?> GetNewEmpiresAsync(CancellationToken ct = default)
        => await Run(c => c.GetStatusAsync()).ConfigureAwait(false) is { NewEmpires: { } policy } status
            ? new HostNewEmpires(policy, status.PendingEmpires ?? Array.Empty<PendingNewEmpire>())
            : null;

    public async Task<HostAdminResult> PlaceNewEmpireAsync(string requestId, string? systemId, CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported : HostAdminMapping.ToResult(await Run(c => c.PlaceNewEmpireAsync(requestId, systemId)).ConfigureAwait(false));

    public async Task<HostAdminResult> ControlWebAsync(AdminWebControlRequest request, CancellationToken ct = default)
        => Client == null ? HostAdminResult.Unsupported : HostAdminMapping.ToResult(await Run(c => c.ControlWebAsync(request)).ConfigureAwait(false));

    public async Task<AdminJoinTicketResult> GetJoinTicketAsync(int factionId, CancellationToken ct = default)
        => Client == null ? new AdminJoinTicketResult(false, UnsupportedReason)
            : await Run(c => c.GetJoinTicketAsync(factionId)).ConfigureAwait(false) ?? new AdminJoinTicketResult(false, "The server did not answer.");

    public async Task<AdminNewcomerResult> AddNewcomerAsync(string name, CancellationToken ct = default)
        => Client == null ? new AdminNewcomerResult(false, UnsupportedReason, null)
            : await Run(c => c.AddNewcomerAsync(name)).ConfigureAwait(false) ?? new AdminNewcomerResult(false, "The server did not answer.", null);

    public async Task<HostSmSession?> GetSmSessionAsync(CancellationToken ct = default)
        => HostAdminMapping.ToSession(await Run(c => c.GetStatusAsync()).ConfigureAwait(false));

    public async Task<HostSmSnapshotResult> GetSmSnapshotAsync(CancellationToken ct = default)
    {
        if (Client == null) return HostSmSnapshotResult.Unsupported;
        var snapshot = await Run<AdminSmSnapshot>(async c => await c.GetSmSnapshotAsync().ConfigureAwait(false)).ConfigureAwait(false);
        if (snapshot == null) return HostSmSnapshotResult.Fail("The server did not answer.");
        try { return HostAdminMapping.ToSnapshotResult(snapshot, DateTime.UtcNow); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            return HostSmSnapshotResult.Fail("The snapshot could not be read: " + e.Message);
        }
    }

    public async Task<HostSmEditResult> SmEditAsync(AdminSmEdit edit, CancellationToken ct = default)
        => Client == null ? HostSmEditResult.Unsupported
            : HostAdminMapping.ToEditResult(await Run(c => c.SmEditAsync(edit)).ConfigureAwait(false));

    public void Dispose()
    {
        _cts.Cancel();
        AdminChannelClient? c;
        lock (_gate) { c = _client; _client = null; }
        c?.Dispose();
    }
}
