using System;

namespace Pulsar4X.Client.Hosting;

/// <summary>What to do after asking the server to save and shut down.</summary>
public enum HostStopStep
{
    /// <summary>The server saved and said it is exiting: wait for the process to go.</summary>
    WaitForExit,
    /// <summary>No admin channel was available. Kill the recorded pid (only if it is still the one we started).</summary>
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
    /// A client-side <see cref="HostSaveResult.TimedOut"/> is not treated as dead: kill only when there was never an
    /// admin channel, or after a successful save when the process does not exit in <see cref="ExitGrace"/> (a hang).
    /// </summary>
    public static HostStopStep Decide(HostSaveResult shutdown, bool processAlive)
    {
        if (shutdown.Success) return HostStopStep.WaitForExit;
        if (shutdown.TimedOut) return processAlive ? HostStopStep.StillSaving : HostStopStep.ProcessGone;
        if (shutdown.ConnectionLost) return processAlive ? HostStopStep.ConnectionLostStillRunning : HostStopStep.ProcessGone;
        if (shutdown.Unreachable) return processAlive ? HostStopStep.KillFallback : HostStopStep.ProcessGone;
        return HostStopStep.SaveFailedKeepRunning;
    }

    /// <summary>The confirm text for Stop server.</summary>
    public static string Warning(bool adminConnected, string saveFileName)
        => adminConnected
            ? $"Stop the server? It saves the game to {saveFileName} first, then disconnects every player (and you, if joined)."
            : "Stop the server? The admin channel is not connected, so it cannot save: the server will be killed and play since "
              + $"it started (or since its last save) is lost. {saveFileName} is left as it was.";

    public static string SavingMessage(string? stage = null)
        => string.IsNullOrEmpty(stage) || stage == "Saving" ? "Saving..." : "Saving (" + stage + ")...";

    /// <summary>What the console says after a stop attempt.</summary>
    public static string Message(HostStopStep step, HostSaveResult shutdown, string saveFileName, bool exited, bool killed)
        => step switch
        {
            HostStopStep.WaitForExit when exited && !killed => $"Server stopped; the game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}.",
            HostStopStep.WaitForExit => $"The game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}, but the server did not exit by itself" + (killed ? ", so it was stopped." : " and is still running."),
            HostStopStep.KillFallback when exited => "The admin channel was not connected, so the server was killed without saving. Play since its last save is lost.",
            HostStopStep.KillFallback => "The admin channel was not connected and the server could not be killed.",
            HostStopStep.StillSaving => "The server has not answered for a while, but it is still running and may still be saving. It was not stopped. Wait, or use Stop without saving.",
            HostStopStep.ConnectionLostStillRunning => "The admin connection was lost, but the server is still running. It was not stopped. Wait, or use Stop without saving.",
            HostStopStep.ProcessGone when shutdown.TimedOut || shutdown.ConnectionLost =>
                "The server exited before a reply arrived. Check the save's time to see whether it was written.",
            HostStopStep.ProcessGone => "The server is no longer running.",
            _ => $"The server could not save ({shutdown.Reason ?? "unknown reason"}) and is still running. Fix the problem and try again, or use Stop without saving.",
        };
}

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
