using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Comms;

/// <summary>Where a faction is with one tutorial lesson (<see cref="TutorialLessonRecord"/>).</summary>
public enum TutorialLessonState
{
    /// <summary>Asked for, and waiting for the first-steps tutorial (or another lesson) to end.</summary>
    Waiting,
    /// <summary>Its message is up and its targets are outlined.</summary>
    Running,
    /// <summary>The player did what it asks.</summary>
    Done,
    Skipped,
    /// <summary>What it was about went away while it ran (the colony was lost, the warning cleared); put away without a word.</summary>
    Ended,
}

/// <summary>One lesson's state on a faction, saved with its comms.</summary>
public class TutorialLessonRecord
{
    [JsonProperty] public TutorialLessonState State { get; internal set; }
    /// <summary>The entity the lesson is about (a colony), or -1.</summary>
    [JsonProperty] public int EntityId { get; internal set; } = -1;
    /// <summary>The lesson's comms message once posted, or -1.</summary>
    [JsonProperty] public int MessageId { get; internal set; } = -1;

    public TutorialLessonRecord Copy() => new() { State = State, EntityId = EntityId, MessageId = MessageId };
}

/// <summary>
/// One one-off lesson. <see cref="Title"/>, <see cref="Body"/>, <see cref="ActionHint"/> and <see cref="Targets"/> may name
/// <c>{colony}</c>: the name of the entity it is about, and in <see cref="Targets"/> its id. <see cref="Applies"/> says
/// whether it still makes sense for that entity (the faction, the entity).
/// </summary>
public sealed record TutorialLesson(
    string Id,
    CommsSpeakerRole Speaker,
    string Title,
    string Body,
    string ActionHint,
    string Targets,
    Func<Entity, Entity, bool> Applies);

/// <summary>
/// Short one-off lessons that something in play starts, apart from the fixed first-steps tutorial (<see cref="TutorialDirector"/>),
/// whose step index they leave alone. Each is shown once per game, as one Tutorial briefing from the officer it names, with
/// UI targets the client outlines (<see cref="CommsSnapshot.LessonTargets"/>); reaching the last target finishes it
/// (<see cref="FinishTutorialLessonCommand"/>), and it can be skipped (<see cref="SkipTutorialLessonCommand"/>).
/// <para>A lesson asked for while the first-steps tutorial runs, or while another lesson runs, waits and is shown once that
/// ends (<see cref="Check"/>, run with the tutorial's own check). A waiting lesson whose reason has gone (the warning cleared,
/// the colony was lost) moves to another of the faction's colonies where it applies, else it is forgotten so the next time
/// asks again: it was never seen. A running one whose reason has gone is put away without a word and never comes back.</para>
/// </summary>
public static class TutorialLessons
{
    static readonly object _gate = new();

    /// <summary>
    /// The first fluid tanks storage warning (<see cref="ColonyStorageWarning"/>): each tank holds one fluid, and the
    /// "Fluid tanks" list in Stock &amp; Logistics shows which. The list is folded by default; opening it finishes the lesson.
    /// </summary>
    public static readonly TutorialLesson FluidTanks = new(
        TutorialLessonIds.FluidTanks,
        CommsSpeakerRole.Administrator,
        "Fluid tanks hold one fluid each",
        "Each fluid tank holds one fluid at a time, so one fluid can run out of room while the tanks as a whole still have space. "
        + "The \"Fluid tanks\" list on {colony}'s warehouse in Stock & Logistics shows what each tank holds and lets you set what it stores.",
        "Open Stock & Logistics on {colony} and open the \"Fluid tanks\" list.",
        "function:Stock > stock-location:{colony} > fluid-tanks:{colony}",
        FluidWarningUp);

    public static readonly IReadOnlyList<TutorialLesson> All = new[] { FluidTanks };

    public static TutorialLesson? Find(string id) => All.FirstOrDefault(l => l.Id == id);

    /// <summary>True while the colony is the faction's and its fluid tanks warning is up.</summary>
    static bool FluidWarningUp(Entity faction, Entity colony)
        => colony.IsValid && colony.FactionOwnerID == faction.Id
            && colony.TryGetDataBlob<ColonyStorageWarningDB>(out var warnings)
            && warnings.Stores.TryGetValue(Storage.FluidTanks.StoreTypeId, out var state) && state.Level > 0;

    /// <summary>
    /// Something in play calls for <paramref name="lesson"/> about <paramref name="about"/>. The first time only: it is shown now,
    /// or once the first-steps tutorial ends. Later calls do nothing.
    /// </summary>
    public static void Request(Entity faction, TutorialLesson lesson, Entity about, DateTime now)
    {
        lock (_gate)
        {
            var db = FactionComms.Of(faction);
            if (db.Lessons.ContainsKey(lesson.Id))
                return;
            var record = new TutorialLessonRecord { State = TutorialLessonState.Waiting, EntityId = about.Id };
            db.Lessons[lesson.Id] = record;
            TryShow(faction, db, lesson, record, now);
        }
    }

    /// <summary>
    /// A save made before this lesson existed, or one whose fluid tanks warning was already up when it was saved, has no
    /// lesson record. If one of the player's colonies has a fluid tanks warning up, ask for the lesson now.
    /// </summary>
    static bool AskForFluidLessonAlreadyUp(Entity faction)
    {
        if (faction.Manager?.Game is not { } game || game.LocalHumanFactionId != faction.Id)
            return false;
        if (faction.TryGetDataBlob<FactionCommsDB>(out var existing) && existing.Lessons.ContainsKey(FluidTanks.Id))
            return false;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return false;
        var colony = info.Colonies.FirstOrDefault(c => FluidWarningUp(faction, c));
        if (colony == null)
            return false;
        Request(faction, FluidTanks, colony, game.TimePulse.GameGlobalDateTime);
        return faction.TryGetDataBlob<FactionCommsDB>(out var db) && db.Lessons.ContainsKey(FluidTanks.Id);
    }

    /// <summary>The running lesson and its record, or null.</summary>
    public static (TutorialLesson Lesson, TutorialLessonRecord Record)? Running(FactionCommsDB db)
    {
        lock (_gate)
            return RunningLocked(db);
    }

    static (TutorialLesson Lesson, TutorialLessonRecord Record)? RunningLocked(FactionCommsDB db)
    {
        foreach (var (id, record) in db.Lessons)
        {
            if (record.State == TutorialLessonState.Running && Find(id) is { } lesson)
                return (lesson, record);
        }
        return null;
    }

    /// <summary>The running lesson's targets with <c>{colony}</c> filled in.</summary>
    public static string TargetsFor(TutorialLesson lesson, TutorialLessonRecord record)
        => lesson.Targets.Replace("{colony}", record.EntityId.ToString());

    /// <summary>
    /// Show a waiting lesson once nothing else runs, and put away a running one whose reason has gone. True when the
    /// faction's comms changed.
    /// </summary>
    public static bool Check(Entity faction, DateTime now)
    {
        lock (_gate)
        {
            bool changed = AskForFluidLessonAlreadyUp(faction);
            if (!faction.TryGetDataBlob<FactionCommsDB>(out var db) || db.Lessons.Count == 0)
                return changed;
            // The first steps started while a lesson was up (a lesson shown before they began): the lesson waits again.
            if (db.TutorialState == TutorialState.Running)
            {
                foreach (var record in db.Lessons.Values.Where(r => r.State == TutorialLessonState.Running))
                {
                    PutAway(faction, record);
                    record.State = TutorialLessonState.Waiting;
                    record.MessageId = -1;
                    changed = true;
                }
            }
            foreach (var (id, record) in db.Lessons.ToList())
            {
                if (Find(id) is not { } lesson)
                    continue;
                if (record.State == TutorialLessonState.Running && !(Entity(faction, record.EntityId) is { } about && lesson.Applies(faction, about)))
                {
                    record.State = TutorialLessonState.Ended;
                    PutAway(faction, record);
                    changed = true;
                }
                else if (record.State == TutorialLessonState.Waiting)
                    changed |= TryShow(faction, db, lesson, record, now);
            }
            return changed;
        }
    }

    /// <summary>The player did what the running lesson asks. Null when done, else the reason.</summary>
    public static string? Finish(Entity faction, string lessonId)
    {
        lock (_gate)
        {
            var db = FactionComms.Of(faction);
            if (!db.Lessons.TryGetValue(lessonId, out var record) || record.State != TutorialLessonState.Running)
                return $"Tutorial lesson '{lessonId}' is not running.";
            record.State = TutorialLessonState.Done;
            PutAway(faction, record);
            return null;
        }
    }

    /// <summary>Stop a running or waiting lesson for good. Null when done, else the reason.</summary>
    public static string? Skip(Entity faction, string lessonId)
    {
        lock (_gate)
        {
            var db = FactionComms.Of(faction);
            if (!db.Lessons.TryGetValue(lessonId, out var record) || record.State is not (TutorialLessonState.Running or TutorialLessonState.Waiting))
                return $"Tutorial lesson '{lessonId}' is not running.";
            record.State = TutorialLessonState.Skipped;
            PutAway(faction, record);
            return null;
        }
    }

    static bool TryShow(Entity faction, FactionCommsDB db, TutorialLesson lesson, TutorialLessonRecord record, DateTime now)
    {
        if (db.TutorialState == TutorialState.Running || RunningLocked(db) != null)
            return false;
        var about = Entity(faction, record.EntityId);
        if (about == null || !lesson.Applies(faction, about))
        {
            // Never seen: another colony where it applies takes it, else it waits for the next time it is asked for.
            about = faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info.Colonies.FirstOrDefault(c => lesson.Applies(faction, c)) : null;
            if (about == null)
            {
                db.Lessons.Remove(lesson.Id);
                return false;
            }
            record.EntityId = about.Id;
        }

        var message = FactionComms.Post(faction, lesson.Speaker, CommsCategory.Tutorial, Fill(lesson.Title, faction, about),
            Fill(lesson.Body, faction, about), now, about, about, dedupeKey: lesson.Id, tutorialStepId: lesson.Id,
            actionHint: Fill(lesson.ActionHint, faction, about));
        // Posting with the lesson's dedupe key returns an earlier briefing of it (put away when it stepped aside for the
        // first steps, or in an old save); bring that one back rather than leaving the lesson without a briefing.
        message.Dismissed = false;
        record.State = TutorialLessonState.Running;
        record.MessageId = message.Id;
        return true;
    }

    static string Fill(string text, Entity faction, Entity about) => text.Replace("{colony}", about.GetName(faction.Id));

    static Entity? Entity(Entity faction, int id)
        => id >= 0 && faction.Manager?.Game is { } game && game.GlobalManager.TryGetGlobalEntityById(id, out var entity) && entity.IsValid ? entity : null;

    static void PutAway(Entity faction, TutorialLessonRecord record)
    {
        if (record.MessageId >= 0)
            FactionComms.Dismiss(faction, record.MessageId);
    }
}
