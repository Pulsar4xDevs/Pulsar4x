using System;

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
    /// </summary>
    void SaveTo(string path);
}

/// <summary>The running game for feedback, over the client's <see cref="IGameLifecycle"/> (its normal save path).</summary>
public sealed class FeedbackGame : IFeedbackGame
{
    readonly IGameLifecycle _lifecycle;

    public FeedbackGame(IGameLifecycle lifecycle, DateTime? gameDate, string? faction)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        GameDate = gameDate;
        Faction = faction;
    }

    public DateTime? GameDate { get; }
    public string? Faction { get; }

    /// <summary>
    /// <see cref="IGameLifecycle.SaveGame"/>: pauses the clock, waits for the game thread to stop, then serializes the
    /// game to the file. The clock stays paused afterwards, as after a normal save.
    /// </summary>
    public void SaveTo(string path) => _lifecycle.SaveGame(path);

    /// <summary>
    /// The loaded game from the UI state (call on the UI thread), or null when no game is loaded. Date and faction are
    /// read now, so the background package does not touch UI state.
    /// </summary>
    public static FeedbackGame? FromUiState(GlobalUIState? state)
    {
        if (state?.Lifecycle is not { } lifecycle || state.GameClient is not { } client)
            return null;
        DateTime date = state.PrimarySystemDateTime;
        return new FeedbackGame(lifecycle, date == default ? null : date, client.Galaxy.Faction?.Name);
    }
}
