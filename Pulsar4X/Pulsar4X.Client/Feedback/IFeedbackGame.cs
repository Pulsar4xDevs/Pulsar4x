using System;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// The running game, as feedback sees it. The client library has no engine reference (the engine <c>Game</c> lives
/// behind <see cref="IGameLifecycle"/>), so this engine-free seam stands in for it. Use <see cref="FeedbackGame"/>.
/// </summary>
public interface IFeedbackGame
{
    /// <summary>The current game date, if known.</summary>
    DateTime? GameDate { get; }

    /// <summary>The player's faction name, if known.</summary>
    string? Faction { get; }

    /// <summary>
    /// Saves the game to <paramref name="path"/> through the normal save path. Called on a background thread; the
    /// implementation must be safe there (the normal path pauses the clock and waits for the game thread first).
    /// <paramref name="forExit"/> is true for the exit prompt's save (the app is closing).
    /// </summary>
    void SaveTo(string path, bool forExit);
}

/// <summary>
/// The running game for feedback, over the client's <see cref="IGameLifecycle"/> (its normal save path). The normal
/// save pauses the clock and leaves it paused; this adapter puts the run state back: if the clock was running when
/// the report was opened (captured on the UI thread by <see cref="FromUiState"/>), it is started again after the save,
/// whether the save worked or threw. A clock that was paused stays paused.
/// <para>Exit saves (<c>forExit</c>) never restart the clock: the app is closing, so running the simulation again
/// would only spend the shutdown time budget on game ticks, could race the save still being written past the exit
/// deadline, and would change nothing the player sees. If the player cancels the exit, the clock stays paused, which
/// is the safe state to return to from a modal prompt.</para>
/// </summary>
public sealed class FeedbackGame : IFeedbackGame
{
    readonly IGameLifecycle _lifecycle;
    readonly bool _clockWasRunning;
    readonly Action? _resumeClock;

    /// <param name="clockWasRunning">Whether the clock was running (and not about to stop) before the save.</param>
    /// <param name="resumeClock">Starts the clock again; called on the feedback worker thread.</param>
    public FeedbackGame(IGameLifecycle lifecycle, DateTime? gameDate, string? faction,
        bool clockWasRunning = false, Action? resumeClock = null)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        GameDate = gameDate;
        Faction = faction;
        _clockWasRunning = clockWasRunning;
        _resumeClock = resumeClock;
    }

    public DateTime? GameDate { get; }
    public string? Faction { get; }

    /// <summary>True when the clock was running before the save (it is restarted after a non-exit save).</summary>
    public bool ClockWasRunning => _clockWasRunning;

    /// <summary>
    /// <see cref="IGameLifecycle.SaveGame"/> (pause the clock, wait for the game thread, serialize), then, unless
    /// <paramref name="forExit"/>, restart the clock if it was running. The restart also happens when the save throws;
    /// the exception still propagates (the packager records it as the save's omitted reason).
    /// </summary>
    public void SaveTo(string path, bool forExit)
    {
        try
        {
            _lifecycle.SaveGame(path);
        }
        finally
        {
            if (!forExit && _clockWasRunning && _resumeClock != null)
            {
                try { _resumeClock(); }
                catch (Exception ex) { Console.WriteLine($"Feedback: could not restart the clock after the save: {ex.Message}"); }
            }
        }
    }

    /// <summary>
    /// The loaded game from the UI state (call on the UI thread), or null when no game is loaded. See
    /// <see cref="FromClient"/>.
    /// </summary>
    public static FeedbackGame? FromUiState(GlobalUIState? state)
    {
        if (state?.Lifecycle is not { } lifecycle || state.GameClient is not { } client)
            return null;
        return FromClient(lifecycle, client, state.PrimarySystemDateTime);
    }

    /// <summary>
    /// The game over <paramref name="client"/> (call on the UI thread). Date, faction and the clock's run state are
    /// read now, so the background package does not touch UI state. The clock counts as running only if it is running
    /// and has no pending pause.
    /// <para>The restart after the save is a normal Start time-control request sent to the unwrapped client
    /// (<see cref="FeedbackWindowCommands.Unwrap"/>): the bound client is the feedback command guard, which drops time
    /// control while the save submit is in flight, and the restart runs inside that window. The guard exists to stop
    /// player input changing the game under the serializer; the restart is sent only after the save has finished, so
    /// it does not need guarding. The in-process adapter queues the resulting clock update for the UI thread, so the
    /// worker never touches the galaxy.</para>
    /// </summary>
    public static FeedbackGame FromClient(IGameLifecycle lifecycle, IGameClient client, DateTime gameDate)
    {
        var time = client.Galaxy.Time;
        bool running = time is { IsRunning: true, IsStopping: false };
        var raw = FeedbackWindowCommands.Unwrap(client);
        return new FeedbackGame(lifecycle, gameDate == default ? null : gameDate, client.Galaxy.Faction?.Name, running,
            () => raw.SetTimeControlAsync(new TimeControlRequest(TimeControlAction.Start)).GetAwaiter().GetResult());
    }
}
