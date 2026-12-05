using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pulsar4X.Client.Hosting;

// Client-side seams for the server work in progress (Progex): the host's private loopback admin channel (clock
// control when the host plays a faction that does not hold the clock; save; stop) and SM consent (threshold saved
// with the game, approve/decline prompt with a 60 s timeout where timeout or a dropped player counts as no, and an SM
// action log that says who did what kind of action, never names of places or things). Until those land the console
// uses the Unsupported* implementations and shows "needs server support". See docs/plans/in-client-hosting.md.

/// <summary>The hosted game's clock as the admin channel reports it. No game content beyond the clock.</summary>
public sealed record HostClockStatus(bool Running, DateTime GameTimeUtc, TimeSpan Step, bool PausedByVote);

public enum HostClockAction { Pause, Resume, StepOnce, SetStep }

/// <summary>A clock request; <see cref="Step"/> is used by <see cref="HostClockAction.SetStep"/>.</summary>
public sealed record HostClockRequest(HostClockAction Action, TimeSpan? Step = null);

/// <summary>How many players must approve SM access (saved with the game).</summary>
public enum SmConsentThresholdKind { None, Percent, All }

public sealed record SmConsentThreshold(SmConsentThresholdKind Kind, int Percent = 0);

public enum SmConsentOutcome { Approved, Declined, TimedOut, NeedsServerSupport }

/// <summary>An SM action log line: who (player name) and what kind of action, nothing else.</summary>
public sealed record SmLogEntry(DateTime Utc, string Who, string ActionKind);

/// <summary>A pending request shown to every other player.</summary>
public sealed record SmConsentPrompt(string RequestId, string Requester, string AccessKind, DateTime ExpiresUtc);

/// <summary>The host's admin connection to its own server (loopback only, separate from any faction session).</summary>
public interface IHostAdminChannel : IDisposable
{
    /// <summary>False until the server offers the admin channel; every call below then fails softly.</summary>
    bool IsSupported { get; }

    /// <summary>Player-facing reason when <see cref="IsSupported"/> is false.</summary>
    string UnsupportedReason { get; }

    Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default);
    Task<bool> ControlClockAsync(HostClockRequest request, CancellationToken ct = default);

    /// <summary>Ask the server to write its game to <paramref name="path"/> (null: over the save it was started from).</summary>
    Task<bool> SaveAsync(string? path, CancellationToken ct = default);

    /// <summary>Ask the server to save and exit cleanly. False when not supported (the client then kills its pid).</summary>
    Task<bool> ShutdownAsync(CancellationToken ct = default);

    Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default);

    /// <summary>Ask the other players for SM ("Reveal") access; resolves on the vote's outcome.</summary>
    Task<SmConsentOutcome> RequestSmAccessAsync(string accessKind, CancellationToken ct = default);

    Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default);
}

/// <summary>A player's side of SM consent: prompts to answer, and the shared SM log.</summary>
public interface ISmConsentClient
{
    bool IsSupported { get; }
    event Action<SmConsentPrompt>? PromptReceived;
    event Action<SmLogEntry>? LogEntryReceived;
    Task<bool> RespondAsync(string requestId, bool approve, CancellationToken ct = default);
}

/// <summary>Used until the server has the admin channel.</summary>
public sealed class UnsupportedHostAdminChannel : IHostAdminChannel
{
    public const string Reason = "Needs server support: the host admin channel is not in the server yet.";
    public bool IsSupported => false;
    public string UnsupportedReason => Reason;
    public Task<HostClockStatus?> GetClockAsync(CancellationToken ct = default) => Task.FromResult<HostClockStatus?>(null);
    public Task<bool> ControlClockAsync(HostClockRequest request, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> SaveAsync(string? path, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> ShutdownAsync(CancellationToken ct = default) => Task.FromResult(false);
    public Task<SmConsentThreshold?> GetSmConsentThresholdAsync(CancellationToken ct = default) => Task.FromResult<SmConsentThreshold?>(null);
    public Task<SmConsentOutcome> RequestSmAccessAsync(string accessKind, CancellationToken ct = default) => Task.FromResult(SmConsentOutcome.NeedsServerSupport);
    public Task<IReadOnlyList<SmLogEntry>> GetSmLogAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SmLogEntry>>(Array.Empty<SmLogEntry>());
    public void Dispose() { }
}

/// <summary>Used until the server sends SM consent prompts and log events.</summary>
public sealed class UnsupportedSmConsentClient : ISmConsentClient
{
    public bool IsSupported => false;
    public event Action<SmConsentPrompt>? PromptReceived { add { } remove { } }
    public event Action<SmLogEntry>? LogEntryReceived { add { } remove { } }
    public Task<bool> RespondAsync(string requestId, bool approve, CancellationToken ct = default) => Task.FromResult(false);
}

/// <summary>Where the client gets its admin channel. Replace <see cref="AdminChannelFactory"/> once the server has
/// one (it is given the running server's record: port, tokens file, pid).</summary>
public static class HostingSeams
{
    public static Func<HostedServerRecord, IHostAdminChannel> AdminChannelFactory { get; set; } = _ => new UnsupportedHostAdminChannel();
    public static Func<ISmConsentClient> SmConsentFactory { get; set; } = () => new UnsupportedSmConsentClient();

    public const string RevealNeedsSupport =
        "Needs server support: Reveal (SM view) waits for the players' consent vote, which the server does not offer yet.";
    public const string SaveNeedsSupport =
        "Needs server support: the server cannot save yet, so stopping it loses play since it started.";
}
