using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Hosting;

/// <summary>What to do after asking the server to save and shut down.</summary>
public enum HostStopStep
{
    /// <summary>The server saved and said it is exiting: wait for the process to go.</summary>
    WaitForExit,
    /// <summary>No admin channel was available. On Unix: SIGTERM the recorded pid (Server.Host saves on SIGTERM), wait
    /// <see cref="HostStopPlan.ExitGrace"/>, and SIGKILL only if it is still that process. On Windows, or on Force: kill
    /// immediately (Windows has no SIGTERM-save path).</summary>
    KillFallback,
    /// <summary>The server answered that the save failed and it is still running. Do not kill (that would lose the game);
    /// tell the host and let them choose "Stop without saving".</summary>
    SaveFailedKeepRunning,
    /// <summary>The save window timed out with no progress, but the process is still running. It may still be saving:
    /// do not kill it.</summary>
    StillSaving,
    /// <summary>The admin connection dropped, but the process is still running. Do not kill it.</summary>
    ConnectionLostStillRunning,
    /// <summary>The process has already exited (after a timeout or a lost connection). Nothing to kill.</summary>
    ProcessGone,
}

/// <summary>How "Stop server" decides, and what it tells the host. Pure.</summary>
public static class HostStopPlan
{
    /// <summary>How long to wait, after the server has saved, for its process to exit before killing it.</summary>
    public static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Choose the next step from the Shutdown result and whether the recorded process is still alive.
    /// A client-side <see cref="HostSaveResult.TimedOut"/> is not treated as dead: the fallback is only when there was
    /// never an admin channel, or after a successful save when the process does not exit in <see cref="ExitGrace"/> (a hang).
    /// The no-admin fallback is SIGTERM-then-wait on Unix (see <see cref="SignalPlan"/>), not an immediate kill.
    /// </summary>
    public static HostStopStep Decide(HostSaveResult shutdown, bool processAlive)
    {
        if (shutdown.Success) return HostStopStep.WaitForExit;
        if (shutdown.TimedOut) return processAlive ? HostStopStep.StillSaving : HostStopStep.ProcessGone;
        if (shutdown.ConnectionLost) return processAlive ? HostStopStep.ConnectionLostStillRunning : HostStopStep.ProcessGone;
        if (shutdown.Unreachable) return processAlive ? HostStopStep.KillFallback : HostStopStep.ProcessGone;
        return HostStopStep.SaveFailedKeepRunning;
    }

    /// <summary>
    /// The confirm text for Stop server. "Play is lost" is only for an explicit Force ("Stop without saving") or for Windows
    /// when there is no admin channel (Windows has no SIGTERM-save path, so the process is killed immediately).
    /// </summary>
    public static string Warning(bool adminConnected, string saveFileName, bool force = false, bool windows = false)
    {
        if (force)
            return "Stop without saving? The server will be killed and play since it started (or since its last save) is lost. "
                + $"{saveFileName} is left as it was.";
        if (adminConnected)
            return $"Stop the server? It saves the game to {saveFileName} first, then disconnects every player (and you, if joined).";
        if (windows)
            return "Stop the server? The admin channel is not connected, so it cannot be asked to save: the server will be killed and play since "
                + $"it started (or since its last save) is lost. {saveFileName} is left as it was. On Windows a hosted server is stopped this way when there is no admin channel.";
        return "Stop the server? The admin channel is not connected, so the server will be asked to stop and should save on the way out. "
            + $"If it does not exit in {ExitGrace.TotalSeconds:0} s, it will be killed and play since its last save may be lost.";
    }

    public static string SavingMessage(string? stage = null)
        => string.IsNullOrEmpty(stage) || stage == "Saving" ? "Saving..." : "Saving (" + stage + ")...";

    /// <summary>What the console says after a stop attempt.</summary>
    public static string Message(HostStopStep step, HostSaveResult shutdown, string saveFileName, bool exited, bool killed, bool windows = false)
        => step switch
        {
            HostStopStep.WaitForExit when exited && !killed => $"Server stopped; the game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}.",
            HostStopStep.WaitForExit => $"The game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}, but the server did not exit by itself" + (killed ? ", so it was stopped." : " and is still running."),
            HostStopStep.KillFallback when exited && !killed =>
                "The admin channel was not connected. The server was asked to stop and has exited; check the save's time to see whether it was written.",
            HostStopStep.KillFallback when exited && windows =>
                "The admin channel was not connected, so the server was killed without saving. Play since its last save is lost.",
            HostStopStep.KillFallback when exited =>
                "The admin channel was not connected. The server was asked to stop but did not exit in time, so it was killed. Play since its last save may be lost.",
            HostStopStep.KillFallback => "The admin channel was not connected and the server could not be stopped.",
            HostStopStep.StillSaving => "The server has not answered for a while, but it is still running and may still be saving. It was not stopped. Wait, or use Stop without saving.",
            HostStopStep.ConnectionLostStillRunning => "The admin connection was lost, but the server is still running. It was not stopped. Wait, or use Stop without saving.",
            HostStopStep.ProcessGone when shutdown.TimedOut || shutdown.ConnectionLost =>
                "The server exited before a reply arrived. Check the save's time to see whether it was written.",
            HostStopStep.ProcessGone => "The server is no longer running.",
            _ => $"The server could not save ({shutdown.Reason ?? "unknown reason"}) and is still running. Fix the problem and try again, or use Stop without saving.",
        };
}

/// <summary>One step of the no-admin (or Force) process stop: SIGTERM, wait, or SIGKILL / Process.Kill.</summary>
public enum HostStopSignalAction
{
    /// <summary>Send SIGTERM to the recorded pid (Unix only; Server.Host saves on SIGTERM).</summary>
    Term,
    /// <summary>Wait up to <see cref="HostStopPlan.ExitGrace"/> for that same process to exit.</summary>
    WaitGrace,
    /// <summary>SIGKILL / Process.Kill the recorded pid, only if it is still the one we started.</summary>
    Kill,
}

/// <summary>What "Stop server" does to the process when there is no admin channel, or on Force. Pure.</summary>
public static class HostStopSignals
{
    /// <summary>Unix SIGTERM. libc signal number.</summary>
    public const int SigTerm = 15;
    /// <summary>Unix SIGKILL. libc signal number. Process.Kill on Unix sends this.</summary>
    public const int SigKill = 9;

    /// <summary>
    /// The actions, in order. Force and Windows are Kill only (play since the last save is lost). Otherwise on Unix:
    /// SIGTERM, wait <see cref="HostStopPlan.ExitGrace"/>, and Kill only if that process is still running.
    /// </summary>
    public static IReadOnlyList<HostStopSignalAction> Plan(bool force, bool windows)
        => force || windows
            ? new[] { HostStopSignalAction.Kill }
            : new[] { HostStopSignalAction.Term, HostStopSignalAction.WaitGrace, HostStopSignalAction.Kill };

    /// <summary>Run <paramref name="plan"/> against the hooks. Each action re-checks <paramref name="isOurs"/> first, so a
    /// reused pid is never signalled. Kill is skipped when the process has already gone (after TERM or during the wait).
    /// <paramref name="nowUtc"/> and <paramref name="wait"/> are for tests; production passes the real clock and a delay.</summary>
    public static HostStopSignalResult Run(
        IReadOnlyList<HostStopSignalAction> plan,
        Func<bool> isOurs,
        Func<int, bool> signal,
        Func<DateTime> nowUtc,
        Action<TimeSpan> wait,
        TimeSpan? grace = null)
    {
        bool killed = false;
        grace ??= HostStopPlan.ExitGrace;
        foreach (var action in plan)
        {
            if (!isOurs()) return new HostStopSignalResult(true, killed, null);
            switch (action)
            {
                case HostStopSignalAction.Term:
                    if (!signal(SigTerm)) return new HostStopSignalResult(false, false, "Could not ask the server to stop.");
                    break;
                case HostStopSignalAction.WaitGrace:
                    var deadline = nowUtc() + grace.Value;
                    while (isOurs() && nowUtc() < deadline) wait(TimeSpan.FromMilliseconds(200));
                    break;
                case HostStopSignalAction.Kill:
                    killed = true;
                    if (!signal(SigKill)) return new HostStopSignalResult(false, true, "Could not stop the server.");
                    break;
            }
        }
        return new HostStopSignalResult(!isOurs(), killed, null);
    }
}

/// <summary><see cref="Exited"/> when the process is gone; <see cref="Killed"/> when a Kill was sent (not when TERM was enough).</summary>
public sealed record HostStopSignalResult(bool Exited, bool Killed, string? Error);

/// <summary>Stop server's progress for the console.</summary>
public sealed record HostStopStatus(HostStopPhase Phase, string? Message = null, bool CanForce = false, bool Saved = false)
{
    public static readonly HostStopStatus Idle = new(HostStopPhase.Idle);
    public static readonly HostStopStatus Stopping = new(HostStopPhase.Stopping, "Saving...");
    public static HostStopStatus Saving(string? stage = null) => new(HostStopPhase.Stopping, HostStopPlan.SavingMessage(stage));
    public static HostStopStatus Failed(string message, bool canForce) => new(HostStopPhase.Failed, message, canForce);
    public static HostStopStatus Stopped(string message, bool saved) => new(HostStopPhase.Stopped, message, false, saved);
    public bool InProgress => Phase == HostStopPhase.Stopping;
}

public enum HostStopPhase { Idle, Stopping, Failed, Stopped }
