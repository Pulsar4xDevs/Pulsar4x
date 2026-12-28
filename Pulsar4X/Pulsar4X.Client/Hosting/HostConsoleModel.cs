using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

public enum HostServerStatus
{
    /// <summary>The process is up but has not answered a lobby request yet (loading the save).</summary>
    Starting,
    /// <summary>Answering lobby requests.</summary>
    Running,
    /// <summary>The process is up but has stopped answering for a while.</summary>
    NotResponding,
    /// <summary>The process has exited.</summary>
    Stopped,
}

/// <summary>One player slot as the console lists it: lobby name, claimed or free, and its token (if the tokens file has it).
/// <see cref="InBrowser"/>: claimed, and a browser of the browser UI asked to play it (else the player is on a desktop client).</summary>
public sealed record HostConsoleSlot(int FactionId, string Name, bool Claimed, string? Token, bool IsHostFaction, string? PlayerName = null,
    bool InBrowser = false);

/// <summary>Everything the host console draws. Built only from process state, the lobby (slot names and claimed
/// flags) and the tokens file, so it can never show anything about the game itself.</summary>
public sealed record HostConsoleView(
    HostServerStatus Status,
    string StatusText,
    string? GameName,
    IReadOnlyList<HostConsoleSlot> Slots,
    int ConnectedPlayers,
    IReadOnlyList<HostAddressLine> Addresses,
    IReadOnlyList<string> Problems,
    bool CanJoin,
    bool CanStop,
    bool TimeControlsEnabled,
    string? TimeControlsReason,
    bool RevealEnabled,
    string? RevealReason,
    HostClockStatus? Clock = null,
    SmConsentThreshold? SmThreshold = null,
    IReadOnlyList<SmLogEntry>? SmLog = null,
    SmClockUi? SmClock = null,
    HostSmSession? SmSession = null,
    Pulsar4X.Api.TimePolicy? TimePolicy = null,
    HostWebView? Web = null);

/// <summary>Turns the console's inputs into a <see cref="HostConsoleView"/>. Pure.</summary>
public static class HostConsoleModel
{
    /// <summary>How long a fresh server may take to answer before it counts as "not responding" (loading a big save).</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(90);

    public static HostConsoleView Build(
        HostedServerRecord record,
        bool processAlive,
        LobbyInfo? lobby,
        DateTime? lastLobbyUtc,
        IReadOnlyDictionary<int, string> tokens,
        IReadOnlyList<System.Net.IPAddress> lan,
        ServerHostLogSummary? log,
        IHostAdminChannel admin,
        DateTime nowUtc,
        HostAdminSnapshot? snapshot = null,
        ISmViewOpener? smView = null,
        Pulsar4X.Api.SmActionKind? enteredLocally = null)
    {
        smView ??= new UnavailableSmViewOpener();
        snapshot ??= HostAdminSnapshot.Empty;
        HostServerStatus status;
        if (!processAlive) status = HostServerStatus.Stopped;
        else if (lobby != null) status = HostServerStatus.Running;
        else if (lastLobbyUtc == null && nowUtc - record.StartedUtc < StartGrace) status = HostServerStatus.Starting;
        else status = HostServerStatus.NotResponding;

        string statusText = status switch
        {
            HostServerStatus.Starting => "Starting: loading the save...",
            HostServerStatus.Running => "Running",
            HostServerStatus.NotResponding => "Not responding (the process is still running)",
            _ => "Stopped",
        };

        var slots = new List<HostConsoleSlot>();
        if (lobby != null)
        {
            foreach (var s in lobby.Slots.OrderBy(s => s.FactionId))
                slots.Add(new HostConsoleSlot(s.FactionId, HostDisplayText.Safe(s.Name), s.Claimed, tokens.TryGetValue(s.FactionId, out var t) ? t : null,
                    s.FactionId == record.HostFactionId, string.IsNullOrEmpty(s.PlayerName) ? s.PlayerName : HostDisplayText.Safe(s.PlayerName)));
        }
        else
        {
            // Not reachable: fall back to the slots the server printed (or the tokens file), without names.
            IEnumerable<int> ids = log is { Slots.Count: > 0 } ? log.Slots : tokens.Keys;
            foreach (var id in ids.Distinct().OrderBy(i => i))
                slots.Add(new HostConsoleSlot(id, $"Faction {id}", false, tokens.TryGetValue(id, out var t) ? t : null, id == record.HostFactionId));
        }

        var web = admin.IsSupported && snapshot.Web is { } webStatus ? HostWebUrls.ToView(webStatus, lan) : null;
        if (web != null)
        {
            var inBrowser = web.Browsers.Where(b => b.FactionId != null).Select(b => b.FactionId!.Value).ToHashSet();
            for (int i = 0; i < slots.Count; i++)
                if (slots[i].Claimed && inBrowser.Contains(slots[i].FactionId)) slots[i] = slots[i] with { InBrowser = true };
        }

        var problems = new List<string>();
        if (log != null && status != HostServerStatus.Running) problems.AddRange(log.Problems);
        // Exited before it ever answered: say so even when the log has nothing recognisable in it.
        if (status == HostServerStatus.Stopped && lastLobbyUtc == null && nowUtc - record.StartedUtc < StartGrace && problems.Count == 0)
            problems.Add("The server stopped before it finished starting." + (string.IsNullOrEmpty(record.LogPath) ? "" : $" Its log is at {record.LogPath}."));

        return new HostConsoleView(
            status,
            statusText,
            lobby?.GameName,
            slots,
            slots.Count(s => s.Claimed),
            HostAddresses.Describe(record.Bind, record.Port, lan),
            problems,
            CanJoin: status == HostServerStatus.Running && slots.Any(s => s.Token != null),
            CanStop: processAlive,
            TimeControlsEnabled: status == HostServerStatus.Running && admin.IsSupported,
            TimeControlsReason: admin.IsSupported ? null : admin.UnsupportedReason,
            // SM needs the admin channel for the vote AND a way to show the snapshots.
            RevealEnabled: status == HostServerStatus.Running && admin.IsSupported && smView.CanOpen,
            RevealReason: !smView.CanOpen ? smView.MissingReason : admin.IsSupported ? null : admin.UnsupportedReason,
            Clock: admin.IsSupported && !snapshot.ClockIsStale(nowUtc) ? snapshot.Clock : null,
            SmThreshold: snapshot.SmThreshold,
            SmLog: snapshot.SmLog,
            SmClock: SmSessionRules.ClockUi(admin.IsSupported ? snapshot.SmSession : null, enteredLocally),
            SmSession: admin.IsSupported ? snapshot.SmSession : null,
            TimePolicy: admin.IsSupported ? snapshot.TimePolicy : null,
            Web: web);
    }

    /// <summary>The slot auto-join takes: the host's starting faction when it is a slot with a token, else the lowest
    /// slot with a token when the starting faction is not known. Null when that slot is not offered or has no token yet.
    /// A claimed slot is still taken: joining with its token replaces the old connection (the host reconnecting).</summary>
    public static HostConsoleSlot? PickAutoJoinSlot(IReadOnlyList<HostConsoleSlot> slots, int? hostFactionId)
    {
        var withToken = slots.Where(s => s.Token != null).OrderBy(s => s.FactionId).ToList();
        if (hostFactionId is { } id)
            // Known starting faction: that slot or nothing (never someone else's slot).
            return withToken.FirstOrDefault(s => s.FactionId == id);
        return withToken.FirstOrDefault();
    }
}
