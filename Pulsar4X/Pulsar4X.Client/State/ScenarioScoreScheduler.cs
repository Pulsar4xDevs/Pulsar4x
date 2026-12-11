using System;
using System.Threading.Tasks;

namespace Pulsar4X.Client;

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md): when the scenario creator rescores its start, without ImGui.
/// The window calls <see cref="Observe"/> every frame with the draft as text; a change starts the debounce,
/// and once the draft has been still for <see cref="DebounceSeconds"/> one score runs off the UI thread. At most
/// one score runs at a time (building a game touches process-wide engine state). A result for a draft that has
/// changed since it started is dropped. <see cref="Score"/> keeps the last result meanwhile, which the window
/// shows greyed while <see cref="IsComputing"/>.
/// </summary>
public sealed class ScenarioScoreScheduler
{
    /// <summary>How long the draft must be still before it is scored.</summary>
    public const double DebounceSeconds = 1.0;

    readonly Func<Func<ScenarioScoreResult>, Task<ScenarioScoreResult>> _run;

    string? _lastDraft;
    /// <summary>Counts changes to the draft; a score is for the generation it started at.</summary>
    int _generation;
    int _scoredGeneration = -1;
    double _dueAt;
    Task<ScenarioScoreResult>? _running;
    int _runningGeneration;

    /// <param name="run">Starts a score; <see cref="Task.Run(Func{TResult})"/> when null. Tests pass their own.</param>
    public ScenarioScoreScheduler(Func<Func<ScenarioScoreResult>, Task<ScenarioScoreResult>>? run = null)
    {
        _run = run ?? (work => Task.Run(work));
    }

    /// <summary>The last score kept; null before the first one finishes.</summary>
    public ScenarioScoreResult? Score { get; private set; }

    /// <summary>True while a score runs or the draft has changed since <see cref="Score"/> was taken.</summary>
    public bool IsComputing => _running != null || _scoredGeneration != _generation;

    /// <summary>A new draft was opened: the old score is cleared, and the new draft is scored on the next
    /// <see cref="Observe"/> without waiting for the debounce.</summary>
    public void Reset(double now)
    {
        Score = null;
        _lastDraft = null;
        _generation++;
        _dueAt = now;
    }

    /// <summary>The manual "Score the start": score the draft as it is on the next <see cref="Observe"/>,
    /// without the debounce, even when it has not changed.</summary>
    public void ScoreNow(double now)
    {
        _generation++;
        _dueAt = now;
    }

    /// <summary>
    /// Called every frame. <paramref name="draft"/> is the draft as text, to see changes. When the draft is
    /// due and no score runs, <paramref name="prepare"/> is called here (on the caller's thread, so it can copy
    /// the draft safely) and the work it returns runs through the runner. With <paramref name="allowed"/> false
    /// nothing new starts; a running score still finishes.
    /// </summary>
    public void Observe(double now, string draft, bool allowed, Func<Func<ScenarioScoreResult>> prepare)
    {
        if (_lastDraft != null && _lastDraft != draft)
        {
            _generation++;
            _dueAt = now + DebounceSeconds;
        }
        _lastDraft = draft;

        if (_running != null)
        {
            if (!_running.IsCompleted)
                return;
            var result = _running.IsCompletedSuccessfully
                ? _running.Result
                : new ScenarioScoreResult(null, ScenarioScore.Fallback + ": " + (_running.Exception?.GetBaseException().Message ?? "cancelled"));
            if (_runningGeneration == _generation)
            {
                Score = result;
                _scoredGeneration = _runningGeneration;
            }
            _running = null;
        }

        if (!allowed || _scoredGeneration == _generation || now < _dueAt)
            return;
        _runningGeneration = _generation;
        _running = _run(prepare());
    }
}
