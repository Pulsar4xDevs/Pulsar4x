using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Factions;

namespace Pulsar4X.Playthrough;

/// <summary>One clock halt the runner stepped past: the pause reason the step left for the player faction.</summary>
public sealed record HaltRecord(DateTime Date, string EventType, string Message, int? EntityId, string? OrderName, int OthersCount);

/// <summary>A processor fault (MasterTimePulse.LastFault). The run stops at the first one.</summary>
public sealed record FaultRecord(DateTime Date, string Process, string SystemName, DateTime SystemTime, string ExceptionText);

/// <summary>The JSON report of one run.</summary>
public sealed class PlaythroughReport
{
    public string StartKind { get; set; } = "";
    public string Start { get; set; } = "";
    public int Seed { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int DaysRequested { get; set; }
    public int DaysStepped { get; set; }
    public bool Completed { get; set; }
    /// <summary>Why the run ended before the target date. Null when it completed.</summary>
    public string? StoppedReason { get; set; }
    public double SetupSeconds { get; set; }
    public double StepSeconds { get; set; }
    public double MsPerDay { get; set; }
    /// <summary>Events added to the player faction's event log during the run.</summary>
    public int EventsLogged { get; set; }
    /// <summary>True when every event type was set to halt the clock (<c>--halt-on-all</c>).</summary>
    public bool HaltOnAll { get; set; }
    /// <summary>False with <c>--background</c>: the home system is not focused and runs at background rates.</summary>
    public bool FocusHome { get; set; } = true;
    /// <summary>The system given foreground priority, as the client's focused system gets.</summary>
    public string? FocusedSystem { get; set; }
    public int HaltCount { get; set; }
    /// <summary>The first <see cref="PlaythroughRunner.MaxHaltsRecorded"/> halts; <see cref="HaltCount"/> counts all.</summary>
    public List<HaltRecord> Halts { get; set; } = new();
    public List<FaultRecord> Faults { get; set; } = new();

    // Script runs (task 2). Empty for a plain --days run except the event summary.
    public string? Script { get; set; }
    /// <summary>Every script step run, in order: commands with accepted/refused and the reason, and directives.</summary>
    public List<StepRecord> Steps { get; set; } = new();
    public int CommandsAccepted { get; set; }
    public int CommandsRefused { get; set; }
    /// <summary>Event types left out of <see cref="Events"/> (still counted in <see cref="EventCounts"/>).</summary>
    public List<string> IgnoredEventTypes { get; set; } = new();
    /// <summary>Player-faction events logged during the run, by type, ignored types included.</summary>
    public SortedDictionary<string, int> EventCounts { get; set; } = new();
    /// <summary>The first <see cref="EventCollector.MaxEventsRecorded"/> events whose type is not ignored.</summary>
    public List<EventRecord> Events { get; set; } = new();
    public int EventsNotRecorded { get; set; }
    public List<SnapshotRecord> Snapshots { get; set; } = new();
    public List<string> Saves { get; set; } = new();
    /// <summary>Jobs at the end of the run that made no progress for the script's stuckDays or more.</summary>
    public List<StuckJobRecord> StuckJobs { get; set; } = new();
}

/// <summary>
/// Steps a game one day at a time on the calling thread (EnforceSingleThread), stepping again past every event
/// pause until each day's target date is reached. Stops at the first processor fault, or when the clock makes no
/// progress. No movement or timing code is changed: it only calls <see cref="MasterTimePulse.TimeStep(DateTime)"/>.
/// </summary>
public static class PlaythroughRunner
{
    public const int MaxHaltsRecorded = 500;

    /// <summary>Steps without progress (no date change and no halt) before the run is stopped.</summary>
    public const int MaxStalledSteps = 3;

    /// <summary>Single-thread stepping and, with HaltOnAll, a halt on every event type.</summary>
    public static void Prepare(Game game, Entity faction, PlaythroughReport report)
    {
        game.Settings.EnforceSingleThread = true;
        // The client focuses the system on screen (EngineGameServer.SetSystemFocus): foreground scheduling. Without a
        // focus the home system runs in background mode, where daily processors (research, industry, mining) run
        // every 10 days with no catch-up, so everything is about 10x slower than in play.
        if (report.FocusHome && report.FocusedSystem == null)
        {
            GameSetup.HumanFaction(game, out var systemId);
            if (game.Systems.FirstOrDefault(s => s.ID == systemId) is { } home)
            {
                home.IncrementExternalObserver(priority: true);
                report.FocusedSystem = systemId;
            }
        }
        if (report.HaltOnAll)
        {
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
            var log = factionInfoDB.EventLog;
            foreach (EventType type in Enum.GetValues(typeof(EventType)))
                log.SetHaltsOn(type, true);
        }
    }

    /// <summary>Steps to <paramref name="target"/>, past every pause. False when a fault or a stalled clock stopped
    /// the run (<see cref="PlaythroughReport.StoppedReason"/> says which).</summary>
    public static bool StepTo(Game game, Entity faction, DateTime target, PlaythroughReport report)
    {
        var pulse = game.TimePulse;
        int stalled = 0;
        while (pulse.GameGlobalDateTime < target)
        {
            var before = pulse.GameGlobalDateTime;
            try
            {
                pulse.TimeStep(target);
            }
            catch (AggregateException)
            {
                // A faulted step: the fault is on LastFault (or recorded from the task), read below.
            }
            pulse.WaitUntilStopped();

            if (pulse.LastFault is { } fault)
            {
                report.Faults.Add(new FaultRecord(pulse.GameGlobalDateTime, fault.Process, fault.SystemName, fault.SystemTime, fault.ExceptionText));
                report.StoppedReason = "fault in " + fault.Process;
                return false;
            }

            var halt = pulse.GetPauseReason(faction.Id);
            if (halt != null)
            {
                report.HaltCount++;
                if (report.Halts.Count < MaxHaltsRecorded)
                    report.Halts.Add(new HaltRecord(halt.Event.StarDate, halt.Event.EventType.ToString(), halt.Event.Message,
                        halt.Event.EntityId, halt.OrderName, halt.OthersCount));
            }

            if (pulse.GameGlobalDateTime > before || halt != null)
                stalled = 0;
            else if (++stalled >= MaxStalledSteps)
            {
                report.StoppedReason = $"the clock made no progress at {pulse.GameGlobalDateTime:u}";
                return false;
            }
        }
        return true;
    }

    /// <summary>A plain run: <paramref name="days"/> one-day steps from now. <paramref name="afterDay"/> runs after each.</summary>
    public static void Run(Game game, Entity faction, int days, PlaythroughReport report, Action? afterDay = null)
    {
        Prepare(game, faction, report);
        var pulse = game.TimePulse;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionFactionInfoDB.EventLog;
        long eventsBefore = log.Trimmed + log.GetEvents().Count;
        report.StartDate = pulse.GameGlobalDateTime;
        report.DaysRequested = days;
        var clock = Stopwatch.StartNew();

        for (int day = 1; day <= days && report.StoppedReason == null; day++)
        {
            if (StepTo(game, faction, report.StartDate.AddDays(day), report))
                report.DaysStepped = day;
            afterDay?.Invoke();
        }

        clock.Stop();
        report.EventsLogged = (int)(log.Trimmed + log.GetEvents().Count - eventsBefore);
        Finish(game, report, clock.Elapsed);
        report.Completed = report.StoppedReason == null && report.DaysStepped == days;
    }

    public static void Finish(Game game, PlaythroughReport report, TimeSpan stepTime)
    {
        report.EndDate = game.TimePulse.GameGlobalDateTime;
        report.StepSeconds = stepTime.TotalSeconds;
        report.MsPerDay = report.DaysStepped > 0 ? stepTime.TotalMilliseconds / report.DaysStepped : 0;
    }
}
