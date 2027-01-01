using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Api.Net;

namespace Pulsar4X.Client.Hosting;

/// <summary>What the console's clock row looks like during an SM session. Pause and Set step stay available in every session
/// (the server allows them); Resume and Step once are refused while the clock is held (Reveal and Edit).</summary>
public sealed record SmClockUi(
    bool Held,
    bool ResumeEnabled,
    bool StepEnabled,
    bool PauseEnabled,
    bool SetStepEnabled,
    string? Banner,
    string? ResumeReason)
{
    public static readonly SmClockUi Normal = new(false, true, true, true, true, null, null);
}

/// <summary>
/// The three SM session kinds and what each one does to the server (contract section 8). Pure: no I/O.
/// Reveal and Edit hold the clock paused for the whole session; Edit alone allows edits; Observe only watches, the game keeps
/// running, and the clock controls stay as they are.
/// </summary>
public static class SmSessionRules
{
    /// <summary>The choices in the console, in order: the wire value (<see cref="SmActionKind"/> name) and what to call it.</summary>
    public static readonly (SmActionKind Kind, string Label, string Summary)[] Kinds =
    {
        (SmActionKind.Reveal, "Reveal", "See every faction's information (read-only). The game is paused while you look."),
        (SmActionKind.Edit, "Edit", "Change the game with SM tools. The game is paused for the whole session."),
        (SmActionKind.Observe, "Observe", "Watch the game (read-only) while it keeps running, e.g. to see what the NPC factions do."),
    };

    public static string Label(SmActionKind kind) => kind switch
    {
        SmActionKind.Reveal => "Reveal",
        SmActionKind.Edit => "Edit",
        SmActionKind.Observe => "Observe",
        _ => kind.ToString(),
    };

    public static string Summary(SmActionKind kind)
    {
        foreach (var k in Kinds) if (k.Kind == kind) return k.Summary;
        return kind.ToString();
    }

    /// <summary>The wire name the seam takes (<c>RequestSmPendingAsync("Observe")</c>); null when it is not one of the three.</summary>
    public static bool TryParse(string? name, out SmActionKind kind)
    {
        kind = SmActionKind.Reveal;
        return Enum.TryParse(name, ignoreCase: true, out kind) && Enum.IsDefined(kind);
    }

    /// <summary>Reveal and Edit pause the server and hold the clock; Observe leaves it alone.</summary>
    public static bool HoldsClock(SmActionKind kind) => kind is SmActionKind.Reveal or SmActionKind.Edit;

    /// <summary>Only an Edit session may send <c>admin.smEdit</c>.</summary>
    public static bool AllowsEdits(SmActionKind kind) => kind == SmActionKind.Edit;

    /// <summary>Observe refreshes on a timer; the other kinds are paused, so the host refreshes by hand (and after each edit).</summary>
    public static bool RefreshesOnTimer(SmActionKind kind) => kind == SmActionKind.Observe;

    /// <summary>The clock controls for the session the console is in (null: no session). <paramref name="serverSession"/> is what
    /// admin.status says and <paramref name="localSession"/> what this console entered: either one is enough to treat the clock as held
    /// (a status poll can lag the console by up to a second, and a status poll after a console restart sees a session this run did not start).</summary>
    public static SmClockUi ClockUi(HostSmSession? serverSession, SmActionKind? localSession)
    {
        SmActionKind? kind = localSession ?? (serverSession is { State: SmAccessState.Entered } ? serverSession.Action : null);
        if (kind is not { } k) return SmClockUi.Normal;
        if (!HoldsClock(k))
            return new SmClockUi(false, true, true, true, true, "Observing: the game keeps running. The clock controls work as normal.", null);
        const string why = "The clock is held while you are in a Reveal or Edit SM session. Leave SM to resume.";
        return new SmClockUi(true, false, false, true, true,
            $"Game paused for SM ({Label(k)}). Resume and Step are off until you leave SM.", why);
    }

    /// <summary>Why a request for SM cannot start now (a vote is open or the console is already in a session), or null.</summary>
    public static string? BlockedByServerState(HostSmSession? session) => session?.State switch
    {
        SmAccessState.Voting => "An SM vote is already open. Wait for it to end, or cancel it.",
        SmAccessState.Entered => "The console is already in an SM session. Leave it first.",
        _ => null,
    };

    /// <summary>Whether the server's session state shows a session that this console no longer has (it ended, e.g. the server restarted).</summary>
    public static bool ServerSessionEnded(HostSmSession? session, bool locallyEntered)
        => locallyEntered && session is { State: not SmAccessState.Entered };
}
