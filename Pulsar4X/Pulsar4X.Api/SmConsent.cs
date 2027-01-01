namespace Pulsar4X.Api;

/// <summary>How many connected players must agree before the host may enter Space Master (SM) on a hosted game.</summary>
public enum SmConsentMode
{
    /// <summary>No vote. The host's console still asks for its own local confirm.</summary>
    None = 0,
    /// <summary>At least <see cref="SmConsentPolicy.Percent"/> percent of the connected human players (rounded up) must approve.</summary>
    Percent = 1,
    /// <summary>Every connected human player must approve.</summary>
    All = 2,
}

/// <summary>
/// The SM consent threshold. Chosen at setup, saved with the game like <see cref="TimePolicy"/> (the save is authoritative) and
/// changeable only by the host (<see cref="SetSmConsentPolicyCommand"/> or the admin channel). Votes are a live vote of the
/// <b>connected</b> human factions (Space Master sessions and empty slots do not vote). A timeout, or a player who leaves
/// before voting, counts as no. Defaults to <see cref="SmConsentMode.None"/> so a save from before this existed loads unchanged.
/// </summary>
public sealed record SmConsentPolicy
{
    public const int CurrentVersion = 1;
    public const int DefaultTimeoutSeconds = 60, MinTimeoutSeconds = 10, MaxTimeoutSeconds = 600;
    /// <summary>How long an SM request waits for a first non-host player when the server is empty: 1 hour. 0 = no wait.</summary>
    public const int DefaultEmptyServerWaitSeconds = 3600, MaxEmptyServerWaitSeconds = 7 * 24 * 3600;
    /// <summary>The threshold a brand-new game gets (decided 5 Dec 2026): 75% of connected players.</summary>
    public const int NewGamePercent = 75;

    /// <summary>
    /// The policy a game made by fresh setup starts with: 75% of connected players. Only <c>new Game(settings, mods)</c> applies it
    /// (so scenario starts, New Game and Host in the client); a game read from a save starts from <c>new SmConsentPolicy()</c>
    /// (None) and then takes whatever the save stored, so a legacy save with no stored policy keeps None. A save written by a new
    /// game stores its policy, so it round-trips as 75% (or whatever the host changed it to).
    /// </summary>
    public static SmConsentPolicy NewGameDefault() => PercentOf(NewGamePercent);

    public int Version { get; init; } = CurrentVersion;
    public SmConsentMode Mode { get; init; } = SmConsentMode.None;
    /// <summary>1 to 100. Only read when <see cref="Mode"/> is <see cref="SmConsentMode.Percent"/>.</summary>
    public int Percent { get; init; } = 50;
    /// <summary>Real seconds a vote stays open; whoever has not voted by then counts as no.</summary>
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;
    /// <summary>
    /// When a request opens with no non-host player connected (and <see cref="Mode"/> is not None) it does not pass at once:
    /// it waits this many real seconds and passes if still nobody has connected (logged as such). A player who connects during the
    /// wait turns it into the normal vote, whose own <see cref="TimeoutSeconds"/> starts then. Saved with the policy.
    /// </summary>
    public int EmptyServerWaitSeconds { get; init; } = DefaultEmptyServerWaitSeconds;

    public static SmConsentPolicy NoVote() => new();
    public static SmConsentPolicy PercentOf(int percent) => new() { Mode = SmConsentMode.Percent, Percent = percent };
    public static SmConsentPolicy Everyone() => new() { Mode = SmConsentMode.All };

    /// <summary>Parse a threshold as the server's <c>--sm-consent</c> flag takes it: <c>none</c>, <c>all</c>, or <c>N%</c> (or bare N),
    /// 1 to 100. Keeps this policy's timeout. False for anything else.</summary>
    public bool TryWithThreshold(string? text, out SmConsentPolicy policy)
    {
        policy = this;
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t == "none") { policy = this with { Mode = SmConsentMode.None }; return true; }
        if (t == "all") { policy = this with { Mode = SmConsentMode.All }; return true; }
        if (t.EndsWith('%')) t = t[..^1];
        if (int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= 100)
        {
            policy = this with { Mode = SmConsentMode.Percent, Percent = n };
            return true;
        }
        return false;
    }

    /// <summary>Approvals needed out of <paramref name="eligible"/> connected voters (0 when nobody is asked).</summary>
    public int ApprovalsNeeded(int eligible) => Mode switch
    {
        SmConsentMode.All => eligible,
        SmConsentMode.Percent => (eligible * Percent + 99) / 100,
        _ => 0,
    };

    /// <summary>Null when valid; otherwise why not (player-facing).</summary>
    public string? Validate()
    {
        if (Version != CurrentVersion) return $"Unsupported SM consent policy version {Version}.";
        if (!System.Enum.IsDefined(Mode)) return "Unknown SM consent mode.";
        if (Mode == SmConsentMode.Percent && (Percent < 1 || Percent > 100)) return "SM consent percent must be 1 to 100.";
        if (TimeoutSeconds < MinTimeoutSeconds || TimeoutSeconds > MaxTimeoutSeconds)
            return $"SM vote timeout must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} seconds.";
        if (EmptyServerWaitSeconds < 0 || EmptyServerWaitSeconds > MaxEmptyServerWaitSeconds)
            return $"SM empty-server wait must be between 0 and {MaxEmptyServerWaitSeconds} seconds (7 days).";
        return null;
    }

    /// <summary>Parse a duration as the <c>--sm-empty-wait</c> flag takes it: bare seconds (<c>3600</c>) or parts with units
    /// <c>d h m s</c> (<c>1h</c>, <c>30m</c>, <c>1h30m</c>, <c>90s</c>). 0 to 7 days. False for anything else.</summary>
    public static bool TryParseDuration(string? text, out int seconds)
    {
        seconds = 0;
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return false;
        long total = 0;
        if (long.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bare)) total = bare;
        else
        {
            int i = 0;
            while (i < t.Length)
            {
                int start = i;
                while (i < t.Length && char.IsAsciiDigit(t[i])) i++;
                if (i == start || i >= t.Length) return false;
                if (!long.TryParse(t.AsSpan(start, i - start), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)) return false;
                total += t[i++] switch { 'd' => n * 86400, 'h' => n * 3600, 'm' => n * 60, 's' => n, _ => -1_000_000_000L };
                if (total < 0 || total > MaxEmptyServerWaitSeconds) return false;
            }
        }
        if (total < 0 || total > MaxEmptyServerWaitSeconds) return false;
        seconds = (int)total;
        return true;
    }

    /// <summary>Apply the <c>--sm-empty-wait</c> flag's text to this policy. False (and unchanged) when it does not parse.</summary>
    public bool TryWithEmptyWait(string? text, out SmConsentPolicy policy)
    {
        policy = this;
        if (!TryParseDuration(text, out var s)) return false;
        policy = this with { EmptyServerWaitSeconds = s };
        return true;
    }
}

/// <summary>What the host wants Space Master for. Only the kind travels, never what was looked at or changed.</summary>
public enum SmActionKind
{
    /// <summary>See every faction's information (read-only).</summary>
    Reveal = 0,
    /// <summary>Change the game (SM edit tools): the clock is held paused for the whole session; <c>admin.smEdit</c> is allowed.</summary>
    Edit = 1,
    /// <summary>Watch (read-only) while time runs: no pause, snapshots on request (throttled), no edits; clock control stays
    /// available. A testing tool, e.g. to watch what NPC factions do.</summary>
    Observe = 2,
}

/// <summary>The SM edit kinds <c>admin.smEdit</c> supports. The SM log records only this kind, never the target or amount.</summary>
public enum SmEditKind
{
    /// <summary>Add (or with a negative amount remove) credits on a faction's ledger, as one "Space Master adjustment" row.</summary>
    AdjustFunds = 0,
    /// <summary>Add (or with negative units remove) a cargo item (mineral, material, component) at a colony.</summary>
    AddColonyCargo = 1,
}

/// <summary>Who asked. Only a role, never a player or faction name.</summary>
public enum SmRequesterRole
{
    Host = 0,
}

public enum SmVoteState
{
    /// <summary>The vote is running: players connected when it began can answer until <c>ExpiresUtc</c>.</summary>
    Open = 0,
    Approved = 1,
    /// <summary>The threshold can no longer be reached and every eligible player has answered (a player who left before voting counts as a no). Announced only then, or at the timeout (<see cref="TimedOut"/>), never the moment a deciding no arrives.</summary>
    Refused = 2,
    /// <summary>The timeout ran out; everyone who had not voted counted as no.</summary>
    TimedOut = 3,
    /// <summary>The host withdrew the request or its console dropped.</summary>
    Cancelled = 4,
    /// <summary>Not decided: no non-host player is connected, so the request waits (until <c>ExpiresUtc</c>) for the
    /// empty-server timer. Nobody has a prompt yet. A player connecting turns it into <see cref="Open"/> with a fresh deadline.</summary>
    WaitingForPlayers = 5,
    /// <summary>Approved because the empty-server wait ran out with still nobody connected.</summary>
    ApprovedEmptyServer = 6,
}

/// <summary>One recorded vote. Logged without saying who.</summary>
public enum SmVoteChoice
{
    Approve = 0,
    Decline = 1,
    /// <summary>The player left before voting: counts as no.</summary>
    Disconnected = 2,
    /// <summary>The host faction's own player, when connected: counts as yes without a prompt.</summary>
    HostApproves = 3,
}

public enum SmLogKind
{
    Requested = 0,
    Voted = 1,
    Approved = 2,
    Refused = 3,
    TimedOut = 4,
    Cancelled = 5,
    Entered = 6,
    Left = 7,
    PolicyChanged = 8,
    /// <summary>The request opened with no non-host player connected and is waiting for the empty-server timer.</summary>
    WaitingForPlayers = 9,
    /// <summary>A player connected during the wait: the normal vote began (its timeout starts here).</summary>
    VoteStarted = 10,
    /// <summary>Passed because the empty-server wait ran out with nobody connected. No vote took place.</summary>
    ApprovedEmptyServer = 11,
    /// <summary>The console entered an Observe session (read-only, the clock untouched).</summary>
    ObserveEntered = 12,
    /// <summary>The console left an Observe session (or it ended when the console dropped).</summary>
    ObserveLeft = 13,
    /// <summary>An SM edit was applied; <see cref="SmLogEntry.Edit"/> says which kind. No target, amount or name.</summary>
    Edited = 14,
}

/// <summary>
/// One line of the SM action log every player sees. Spoiler-free by construction: an action kind, a requester role,
/// anonymous vote counts and the dates. It never carries a player, faction or entity name, an id, or a location.
/// </summary>
public sealed record SmLogEntry
{
    /// <summary>1, 2, 3 ... in the order the server recorded them.</summary>
    public int Sequence { get; init; }
    public DateTime RealUtc { get; init; }
    public DateTime GameDate { get; init; }
    public SmLogKind Kind { get; init; }
    public SmActionKind Action { get; init; }
    public SmRequesterRole Requester { get; init; }
    /// <summary>No longer set: a <see cref="SmLogKind.Voted"/> line says only that a player voted (older saves are scrubbed
    /// when served). Kept so old saves still load.</summary>
    public SmVoteChoice? Vote { get; init; }
    /// <summary>Counts on outcome lines (and the threshold on VoteStarted). Never on a <see cref="SmLogKind.Voted"/> line.</summary>
    public int? Approvals { get; init; }
    public int? Needed { get; init; }
    public int? Eligible { get; init; }
    /// <summary>Set for <see cref="SmLogKind.Requested"/> and <see cref="SmLogKind.PolicyChanged"/>: the threshold in force.</summary>
    public SmConsentMode? Mode { get; init; }
    public int? Percent { get; init; }
    /// <summary>Set for <see cref="SmLogKind.Edited"/> only: the kind of edit.</summary>
    public SmEditKind? Edit { get; init; }

    /// <summary>Who, as a role label only: "Host", "A player" (an anonymous vote) or "Vote" (an outcome). Never a name.</summary>
    public string Who => Kind switch
    {
        SmLogKind.Voted => Vote == SmVoteChoice.HostApproves ? "Host" : "A player",
        SmLogKind.Approved or SmLogKind.Refused or SmLogKind.TimedOut or SmLogKind.VoteStarted => "Vote",
        SmLogKind.ApprovedEmptyServer or SmLogKind.WaitingForPlayers => "Server",
        _ => Requester.ToString(),
    };

    /// <summary>What kind of action, e.g. "Requested Reveal", "Voted", "TimedOut Reveal", "PolicyChanged Percent 60".</summary>
    public string ActionKind => Kind switch
    {
        SmLogKind.Voted => Vote is { } legacy ? "Voted " + legacy : "Voted",   // the server no longer sets Vote
        SmLogKind.PolicyChanged => "PolicyChanged " + Mode + (Percent is { } p ? " " + p : ""),
        SmLogKind.Edited => "Edited " + Edit,
        SmLogKind.ObserveEntered or SmLogKind.ObserveLeft => Kind.ToString(),
        _ => Kind + " " + Action,
    };
}

/// <summary>
/// The live state of an SM consent vote, pushed to every session as <see cref="GameEventType.SmConsentVote"/>: the prompt
/// while <see cref="State"/> is <see cref="SmVoteState.Open"/>, then the result. Counts only, never who voted which way.
/// While the vote is pending, <see cref="Approvals"/> and <see cref="Declines"/> are 0 for everyone (console included) and
/// <see cref="TalliesHidden"/> is true: show "Eligible − Pending of Eligible have answered". The decided status carries the tallies.
/// <see cref="CanVote"/> and <see cref="YourVote"/> are per receiver.
/// </summary>
public sealed record SmVoteStatus(
    Guid RequestId,
    SmVoteState State,
    SmActionKind AccessKind,
    SmRequesterRole Requester,
    SmConsentMode Mode,
    int Percent,
    int Eligible,
    int Needed,
    int Approvals,
    int Declines,
    int Pending,
    DateTime ExpiresUtc,
    DateTime ServerNowUtc,
    bool CanVote = false,
    SmVoteChoice? YourVote = null,
    int EmptyServerWaitSeconds = 0,
    bool TalliesHidden = false);

/// <summary>Replace the game's <see cref="SmConsentPolicy"/>. Host only; applies to the next vote. <c>TargetEntityId</c> is ignored.</summary>
public sealed record SetSmConsentPolicyCommand(int TargetEntityId, SmConsentPolicy Policy) : GameCommand(TargetEntityId);

/// <summary>A connected human player's answer to the open SM consent request <paramref name="RequestId"/> (the respond op).
/// <c>TargetEntityId</c> is ignored.</summary>
public sealed record SmConsentVoteCommand(int TargetEntityId, Guid RequestId, bool Approve) : GameCommand(TargetEntityId);
