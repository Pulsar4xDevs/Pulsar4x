using System;

namespace Pulsar4X.Client.Hosting;

/// <summary>What to do after asking the server to save and shut down.</summary>
public enum HostStopStep
{
    /// <summary>The server saved and said it is exiting: wait for the process to go.</summary>
    WaitForExit,
    /// <summary>The admin channel did not answer (not connected, dropped, or no reply within the timeout): kill the recorded pid.</summary>
    KillFallback,
    /// <summary>The server answered that the save failed and it is still running. Do not kill (that would lose the game);
    /// tell the host and let them choose "Stop without saving".</summary>
    SaveFailedKeepRunning,
}

/// <summary>How "Stop server" decides, and what it tells the host. Pure.</summary>
public static class HostStopPlan
{
    /// <summary>How long to wait, after the server has saved, for its process to exit before killing it.</summary>
    public static readonly TimeSpan ExitGrace = TimeSpan.FromSeconds(15);

    public static HostStopStep Decide(HostSaveResult shutdown)
        => shutdown.Success ? HostStopStep.WaitForExit
         : shutdown.Unreachable ? HostStopStep.KillFallback
         : HostStopStep.SaveFailedKeepRunning;

    /// <summary>The confirm text for Stop server.</summary>
    public static string Warning(bool adminConnected, string saveFileName)
        => adminConnected
            ? $"Stop the server? It saves the game to {saveFileName} first, then disconnects every player (and you, if joined)."
            : "Stop the server? The admin channel is not connected, so it cannot save: the server will be killed and play since "
              + $"it started (or since its last save) is lost. {saveFileName} is left as it was.";

    /// <summary>What the console says after a stop attempt.</summary>
    public static string Message(HostStopStep step, HostSaveResult shutdown, string saveFileName, bool exited, bool killed)
        => step switch
        {
            HostStopStep.WaitForExit when exited && !killed => $"Server stopped; the game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}.",
            HostStopStep.WaitForExit => $"The game was saved to {System.IO.Path.GetFileName(shutdown.Path ?? saveFileName)}, but the server did not exit by itself" + (killed ? ", so it was stopped." : " and is still running."),
            HostStopStep.KillFallback when exited => "The admin channel did not answer, so the server was killed without saving. Play since its last save is lost.",
            HostStopStep.KillFallback => "The admin channel did not answer and the server could not be killed.",
            _ => $"The server could not save ({shutdown.Reason ?? "unknown reason"}) and is still running. Fix the problem and try again, or use Stop without saving.",
        };
}

/// <summary>Stop server's progress for the console.</summary>
public sealed record HostStopStatus(HostStopPhase Phase, string? Message = null, bool CanForce = false, bool Saved = false)
{
    public static readonly HostStopStatus Idle = new(HostStopPhase.Idle);
    public static readonly HostStopStatus Stopping = new(HostStopPhase.Stopping, "Saving and stopping the server...");
    public static HostStopStatus Failed(string message, bool canForce) => new(HostStopPhase.Failed, message, canForce);
    public static HostStopStatus Stopped(string message, bool saved) => new(HostStopPhase.Stopped, message, false, saved);
    public bool InProgress => Phase == HostStopPhase.Stopping;
}

public enum HostStopPhase { Idle, Stopping, Failed, Stopped }
