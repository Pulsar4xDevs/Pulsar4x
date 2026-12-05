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

    public int Version { get; init; } = CurrentVersion;
    public SmConsentMode Mode { get; init; } = SmConsentMode.None;
    /// <summary>1 to 100. Only read when <see cref="Mode"/> is <see cref="SmConsentMode.Percent"/>.</summary>
    public int Percent { get; init; } = 50;
    /// <summary>Real seconds a vote stays open; whoever has not voted by then counts as no.</summary>
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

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
        return null;
    }
}

/// <summary>What the host wants Space Master for. Only the kind travels, never what was looked at or changed.</summary>
public enum SmActionKind
{
    /// <summary>See every faction's information (read-only).</summary>
    Reveal = 0,
    /// <summary>Change the game (SM edit tools).</summary>
    Edit = 1,
}

/// <summary>Who asked. Only a role, never a player or faction name.</summary>
public enum SmRequesterRole
{
    Host = 0,
}

public enum SmVoteState
{
    Open = 0,
    Approved = 1,
    /// <summary>Someone declined (or left before voting) so the threshold can no longer be reached.</summary>
    Refused = 2,
    /// <summary>The timeout ran out; everyone who had not voted counted as no.</summary>
    TimedOut = 3,
    /// <summary>The host withdrew the request or its console dropped.</summary>
    Cancelled = 4,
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
    /// <summary>Set for <see cref="SmLogKind.Voted"/> only.</summary>
    public SmVoteChoice? Vote { get; init; }
    /// <summary>Counts at the time of the entry (vote entries and outcomes).</summary>
    public int? Approvals { get; init; }
    public int? Needed { get; init; }
    public int? Eligible { get; init; }
    /// <summary>Set for <see cref="SmLogKind.Requested"/> and <see cref="SmLogKind.PolicyChanged"/>: the threshold in force.</summary>
    public SmConsentMode? Mode { get; init; }
    public int? Percent { get; init; }

    /// <summary>Who, as a role label only: "Host", "A player" (an anonymous vote) or "Vote" (an outcome). Never a name.</summary>
    public string Who => Kind switch
    {
        SmLogKind.Voted => Vote == SmVoteChoice.HostApproves ? "Host" : "A player",
        SmLogKind.Approved or SmLogKind.Refused or SmLogKind.TimedOut => "Vote",
        _ => Requester.ToString(),
    };

    /// <summary>What kind of action, e.g. "Requested Reveal", "Voted Decline", "TimedOut Reveal", "PolicyChanged Percent 60".</summary>
    public string ActionKind => Kind switch
    {
        SmLogKind.Voted => "Voted " + Vote,
        SmLogKind.PolicyChanged => "PolicyChanged " + Mode + (Percent is { } p ? " " + p : ""),
        _ => Kind + " " + Action,
    };
}

/// <summary>
/// The live state of an SM consent vote, pushed to every session as <see cref="GameEventType.SmConsentVote"/>: the prompt
/// while <see cref="State"/> is <see cref="SmVoteState.Open"/>, then the result. Counts only, never who voted which way.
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
    SmVoteChoice? YourVote = null);

/// <summary>Replace the game's <see cref="SmConsentPolicy"/>. Host only; applies to the next vote. <c>TargetEntityId</c> is ignored.</summary>
public sealed record SetSmConsentPolicyCommand(int TargetEntityId, SmConsentPolicy Policy) : GameCommand(TargetEntityId);

/// <summary>A connected human player's answer to the open SM consent request <paramref name="RequestId"/> (the respond op).
/// <c>TargetEntityId</c> is ignored.</summary>
public sealed record SmConsentVoteCommand(int TargetEntityId, Guid RequestId, bool Approve) : GameCommand(TargetEntityId);
