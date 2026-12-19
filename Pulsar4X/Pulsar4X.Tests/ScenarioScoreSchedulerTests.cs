using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Pulsar4X.Api;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>
/// Backlog 23 (docs/plans/assets-valuation.md), valuation v2: the scenario creator's background rescore.
/// Edits are debounced, one score runs at a time, a result for a draft that has changed since is dropped,
/// the previous score stays (greyed by the window) while computing, and nothing starts while not allowed.
/// The runner is a fake: each started score is a task the test finishes by hand.
/// </summary>
[TestFixture]
public class ScenarioScoreSchedulerTests
{
    readonly List<(string Draft, TaskCompletionSource<ScenarioScoreResult> Done)> _started = new();
    ScenarioScoreScheduler _scheduler = null!;

    static ScenarioScoreResult Valued(decimal bank) => new(
        new AssetsValuationView(new(bank, bank), AssetsValue.Zero, AssetsValue.Zero, AssetsValue.Zero,
            AssetsValue.Zero, AssetsValue.Zero, new(bank, bank), 0), null);

    [SetUp]
    public void SetUp()
    {
        _started.Clear();
        string? preparing = null;
        _scheduler = new ScenarioScoreScheduler(_ =>
        {
            var done = new TaskCompletionSource<ScenarioScoreResult>();
            _started.Add((preparing!, done));
            return done.Task;
        });
        _observe = (now, draft, allowed) => _scheduler.Observe(now, draft, allowed, () =>
        {
            preparing = draft;
            return () => throw new InvalidOperationException("the fake runner never runs the work");
        });
    }

    Action<double, string, bool> _observe = null!;

    void Observe(double now, string draft, bool allowed = true) => _observe(now, draft, allowed);

    [Test]
    public void OpeningADraft_ScoresItAtOnce_InTheBackground()
    {
        _scheduler.Reset(0);
        Assert.That(_scheduler.IsComputing, Is.True);

        Observe(0, "A");
        Assert.That(_started.Count, Is.EqualTo(1), "no debounce on open");
        Assert.That(_started[0].Draft, Is.EqualTo("A"));
        Assert.That(_scheduler.Score, Is.Null);

        _started[0].Done.SetResult(Valued(1));
        Observe(0.1, "A");
        Assert.That(_scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(1m));
        Assert.That(_scheduler.IsComputing, Is.False);

        Observe(50, "A");
        Assert.That(_started.Count, Is.EqualTo(1), "an unchanged draft is not scored again");
    }

    [Test]
    public void Edits_AreDebounced_AndTheLastDraftIsScored()
    {
        _scheduler.Reset(0);
        Observe(0, "A");
        _started[0].Done.SetResult(Valued(1));
        Observe(0.1, "A");

        Observe(1.0, "AB");
        Observe(1.5, "ABC");
        Observe(2.4, "ABC");
        Assert.That(_started.Count, Is.EqualTo(1), "still typing: within the debounce of the last edit");
        Assert.That(_scheduler.IsComputing, Is.True);
        Assert.That(_scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(1m), "the previous score stays while computing");

        Observe(1.5 + ScenarioScoreScheduler.DebounceSeconds, "ABC");
        Assert.That(_started.Count, Is.EqualTo(2));
        Assert.That(_started[1].Draft, Is.EqualTo("ABC"));
    }

    [Test]
    public void AResultForAChangedDraft_IsDropped_AndOnlyOneScoreRunsAtATime()
    {
        _scheduler.Reset(0);
        Observe(0, "A");

        Observe(0.5, "AB");
        Observe(5, "AB");
        Assert.That(_started.Count, Is.EqualTo(1), "a second score does not start while one runs");

        _started[0].Done.SetResult(Valued(1));
        Observe(5.1, "AB");
        Assert.That(_scheduler.Score, Is.Null, "the score of the old draft is dropped");
        Assert.That(_started.Count, Is.EqualTo(2), "the changed draft is scored next");
        Assert.That(_started[1].Draft, Is.EqualTo("AB"));

        _started[1].Done.SetResult(Valued(2));
        Observe(5.2, "AB");
        Assert.That(_scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(2m));
        Assert.That(_scheduler.IsComputing, Is.False);
    }

    [Test]
    public void ScoreNow_RescoresAnUnchangedDraft_WithoutTheDebounce()
    {
        _scheduler.Reset(0);
        Observe(0, "A");
        _started[0].Done.SetResult(Valued(1));
        Observe(0.1, "A");

        _scheduler.ScoreNow(10);
        Observe(10, "A");
        Assert.That(_started.Count, Is.EqualTo(2));
        Assert.That(_scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(1m));
    }

    [Test]
    public void NotAllowed_StartsNothing_ButARunningScoreStillLands()
    {
        _scheduler.Reset(0);
        Observe(0, "A");

        Observe(0.5, "A", allowed: false);
        _started[0].Done.SetResult(Valued(1));
        Observe(0.6, "A", allowed: false);
        Assert.That(_scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(1m));

        Observe(1, "AB", allowed: false);
        Observe(10, "AB", allowed: false);
        _scheduler.ScoreNow(10);
        Observe(10, "AB", allowed: false);
        Assert.That(_started.Count, Is.EqualTo(1), "a game is loaded: no build starts");

        Observe(11, "AB");
        Assert.That(_started.Count, Is.EqualTo(2), "allowed again: the change is scored");
    }

    [Test]
    public void AFailedRun_ShowsTheFallback_AndReopeningClearsTheOldScore()
    {
        _scheduler.Reset(0);
        Observe(0, "A");
        _started[0].Done.SetException(new InvalidOperationException("boom"));
        Observe(0.1, "A");
        Assert.That(_scheduler.Score!.Valuation, Is.Null);
        Assert.That(_scheduler.Score!.Error, Is.EqualTo(ScenarioScore.Fallback + ": boom"));

        _scheduler.Reset(1);
        Assert.That(_scheduler.Score, Is.Null);
        Observe(1, "B");
        Assert.That(_started.Count, Is.EqualTo(2));
        Assert.That(_started[1].Draft, Is.EqualTo("B"));
    }

    [Test]
    public void TheDefaultRunner_RunsTheWorkOffTheCallingThread()
    {
        var scheduler = new ScenarioScoreScheduler();
        int callingThread = Environment.CurrentManagedThreadId;
        int workThread = callingThread;
        var gate = new System.Threading.ManualResetEventSlim();
        scheduler.Reset(0);
        scheduler.Observe(0, "A", true, () => () =>
        {
            workThread = Environment.CurrentManagedThreadId;
            gate.Wait(TimeSpan.FromSeconds(10));
            return Valued(3);
        });
        Assert.That(scheduler.Score, Is.Null, "Observe returned while the work is still blocked");
        gate.Set();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (scheduler.Score == null && DateTime.UtcNow < deadline)
        {
            System.Threading.Thread.Sleep(10);
            scheduler.Observe(0, "A", true, () => () => Valued(4));
        }
        Assert.That(scheduler.Score!.Valuation!.Bank.Build, Is.EqualTo(3m));
        Assert.That(workThread, Is.Not.EqualTo(callingThread));
    }
}
