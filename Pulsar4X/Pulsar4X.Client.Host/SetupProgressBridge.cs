using System;
using Pulsar4X.Client;
using Pulsar4X.Engine;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Item 70: while a loading-screen worker builds or reads a game, passes the engine's setup steps on to the screen's
/// <see cref="LoadingProgress"/>. With no loading screen on this thread (tests, headless runs, dev autotests that start a
/// game directly) it attaches nothing.
/// </summary>
internal static class SetupProgressBridge
{
    /// <summary>Attaches the bridge for the current loading-screen job, if there is one, until the scope is disposed.</summary>
    public static IDisposable Begin()
    {
        var progress = LoadingProgress.Current;
        return SetupProgress.Attach(progress == null ? null : new Forward(progress));
    }

    /// <summary>Reports one of the host's own steps (loading mod data) when a reporter is attached.</summary>
    public static void ReportNewGame(int step)
    {
        if (SetupProgress.Current != null)
            NewGameSteps.Report(step);
    }

    sealed class Forward(LoadingProgress progress) : ISetupProgress
    {
        public void Report(string step, int stepIndex, int stepCount) => progress.Report(step, stepIndex, stepCount);
    }
}
