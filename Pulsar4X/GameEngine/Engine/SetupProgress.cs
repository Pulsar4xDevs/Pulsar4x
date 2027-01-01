using System;
using System.Threading;

namespace Pulsar4X.Engine;

/// <summary>
/// Hears the main steps of starting or loading a game, for a loading screen. Called on the thread that builds or reads
/// the game, never on the UI thread.
/// </summary>
public interface ISetupProgress
{
    /// <param name="step">A short line for the player, e.g. "Generating systems".</param>
    /// <param name="stepIndex">This step's place in the sequence, from 0.</param>
    /// <param name="stepCount">How many steps the sequence has.</param>
    void Report(string step, int stepIndex, int stepCount);
}

/// <summary>
/// The reporter for the setup running on this thread, if any (item 70). The host attaches one around a new game or a
/// load started from the loading screen; with none attached every <see cref="Report"/> does nothing, so tests, headless
/// runs and the server are unchanged. A reporter that throws is ignored: progress must never fail a setup.
/// </summary>
public static class SetupProgress
{
    // Flows with the execution context, so it stays with the setup that attached it even across awaits, and never
    // reaches another thread's game.
    static readonly AsyncLocal<ISetupProgress?> t_reporter = new();

    /// <summary>The reporter attached on this thread, or null.</summary>
    public static ISetupProgress? Current => t_reporter.Value;

    /// <summary>
    /// Attaches <paramref name="reporter"/> until the returned scope is disposed, which puts back the one attached before.
    /// Null attaches nothing and leaves the current reporter as it is.
    /// </summary>
    public static IDisposable Attach(ISetupProgress? reporter)
    {
        if (reporter == null)
            return NoScope.Instance;
        var previous = t_reporter.Value;
        t_reporter.Value = reporter;
        return new Scope(previous);
    }

    /// <summary>Reports a step to the attached reporter, if any.</summary>
    public static void Report(string step, int stepIndex, int stepCount)
    {
        var reporter = t_reporter.Value;
        if (reporter == null)
            return;
        try
        {
            reporter.Report(step, stepIndex, stepCount);
        }
        catch
        {
            // A broken reporter must not fail game setup.
        }
    }

    sealed class Scope(ISetupProgress? previous) : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            t_reporter.Value = previous;
        }
    }

    sealed class NoScope : IDisposable
    {
        public static readonly NoScope Instance = new();
        public void Dispose() { }
    }
}

/// <summary>The steps of a new game, in the order they are reported. The host reports the first, the engine the rest.</summary>
public static class NewGameSteps
{
    public const int Count = 9;
    public const int LoadingModData = 0;
    public const int CreatingGame = 1;
    public const int LayingOutGalaxy = 2;
    public const int GeneratingSystems = 3;
    public const int CreatingFactions = 4;
    public const int FoundingColonies = 5;
    public const int PlacingOtherFactions = 6;
    public const int FinishingSetup = 7;
    public const int BringingGameUp = 8;

    static readonly string[] Names =
    {
        "Loading mod data",
        "Creating the game",
        "Laying out the galaxy",
        "Generating systems",
        "Creating factions",
        "Founding colonies",
        "Placing other factions and scenario starts",
        "Finishing setup",
        "Bringing the game up",
    };

    public static string Name(int step) => Names[step];

    /// <summary>Reports step <paramref name="step"/> of a new game.</summary>
    public static void Report(int step) => SetupProgress.Report(Names[step], step, Count);
}

/// <summary>The steps of loading a save, in the order they are reported.</summary>
public static class LoadGameSteps
{
    public const int Count = 5;
    public const int ReadingSave = 0;
    public const int RestoringEntities = 1;
    public const int RebuildingGalaxy = 2;
    public const int FinishingLoad = 3;
    public const int BringingGameUp = 4;

    static readonly string[] Names =
    {
        "Reading the save file",
        "Restoring entities",
        "Rebuilding the galaxy",
        "Finishing the load",
        "Bringing the game up",
    };

    public static string Name(int step) => Names[step];

    /// <summary>Reports step <paramref name="step"/> of a load.</summary>
    public static void Report(int step) => SetupProgress.Report(Names[step], step, Count);
}
