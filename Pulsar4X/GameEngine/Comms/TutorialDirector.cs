using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Comms;

/// <summary>What a tutorial step is about: the entity its FocusSelected and CameraPinned triggers look for.</summary>
public enum TutorialFocus
{
    None,
    HomeColony,
    CaptainedShip,
}

/// <summary>
/// One step of the first-steps tutorial, as data. <see cref="Body"/> may name <c>{colony}</c>, <c>{planet}</c> (the home
/// colony's planet), <c>{ship}</c> and <c>{faction}</c>; they are filled in when the step is posted.
/// <para><see cref="Targets"/> names the UI the client outlines for this step: levels split by <c>&gt;</c> (what opens the
/// next), alternatives split by <c>|</c> (buttons that lead to the same place). <c>{planet}</c>, <c>{colony}</c> and
/// <c>{ship}</c> in it become entity ids (see <see cref="TutorialDirector.TargetsFor"/>).</para>
/// </summary>
public sealed record TutorialStep(
    string Id,
    CommsSpeakerRole Speaker,
    string Title,
    string Body,
    TutorialFocus Focus,
    TutorialTrigger Trigger,
    string? ActionHint = null,
    string? Targets = null);

/// <summary>
/// The first-steps tutorial: a short run of officer messages, one at a time. Each step finishes on its Next button
/// (<see cref="Advance"/>) or on its trigger (the engine checks <see cref="TutorialTrigger.TimeAdvanced"/> in
/// <see cref="Check"/>; the client reports the others). Skip stops it for good.
/// </summary>
public static class TutorialDirector
{
    public static readonly IReadOnlyList<TutorialStep> Steps = new[]
    {
        new TutorialStep("welcome", CommsSpeakerRole.Administrator,
            "Welcome, Director",
            "Welcome aboard. I run {colony} for {faction}, and I will brief you as we go. "
            + "Everything here waits on your word: our people, our yards and our ships. "
            + "I will keep these notes short. You can skip them at any time.",
            TutorialFocus.None, TutorialTrigger.Acknowledge,
            "Press Next when you are ready."),
        new TutorialStep("find-home", CommsSpeakerRole.Administrator,
            "Find {planet}",
            "First, find home. The list on the right of the screen holds every star, planet, colony and fleet you know of. "
            + "Click {planet} under Celestial Bodies: the map centres on it and its card opens at the bottom of the screen. "
            + "You can also click a name on the map itself.",
            TutorialFocus.HomeColony, TutorialTrigger.FocusSelected,
            "Click {planet} in the Celestial Bodies list.",
            "selector-section:Celestial Bodies > selector-body:{planet}"),
        new TutorialStep("pin-zoom", CommsSpeakerRole.Administrator,
            "Pin and zoom",
            "Planets move, so the map can follow one for you. At the top right of {planet}'s card, "
            + "Zoom to this frames {planet} and keeps the camera on it; Pin keeps the camera on it at the zoom you have. "
            + "The mouse wheel zooms in and out, and dragging the map lets go of the pin.",
            TutorialFocus.HomeColony, TutorialTrigger.CameraPinned,
            "Press Zoom to this or Pin on {planet}'s card.",
            "selector-body:{planet} > card-zoom:{planet} | card-pin:{planet}"),
        new TutorialStep("colony", CommsSpeakerRole.Administrator,
            "Our colony and its industry",
            "{colony} is our base: population, stockpiles, mines and factories. "
            + "The Colony Management window lists what we hold, what we make and what the industry queue is building.",
            TutorialFocus.HomeColony, TutorialTrigger.ColonyWindowOpened,
            "Open Colony Management: the toolbar, {planet}'s card and {colony} in the Colonies list all lead there.",
            "toolbar:colony | card-colony:{colony} | selector-colony:{colony}"),
        new TutorialStep("colony-tour", CommsSpeakerRole.Administrator,
            "Colony Management",
            "This is where I work. Summary has our people, power and stockpile. Production has the factory, refinery "
            + "and shipyard lines and their job queues. Warehouse sets how much of each good we keep, Market what we trade, "
            + "and Staffing who runs what. Let us start with Production.",
            TutorialFocus.HomeColony, TutorialTrigger.TargetClicked,
            "Open the Production tab.",
            "toolbar:colony | card-colony:{colony} | selector-colony:{colony} > colony-tab:Production"),
        new TutorialStep("ship", CommsSpeakerRole.Captain,
            "Reporting for duty",
            "This is the {ship}. We are crewed, fuelled and waiting for orders. "
            + "Select us to see our status card; the Fleet window gives us orders.",
            TutorialFocus.CaptainedShip, TutorialTrigger.FocusSelected,
            "Click the {ship} under Fleets in the list on the right, or on the map.",
            "selector-section:Fleets > selector-ship:{ship}"),
        new TutorialStep("time", CommsSpeakerRole.Administrator,
            "Set the clock running",
            "Nothing moves while the clock is stopped. Use the time controls at the top of the screen "
            + "to start time or step it forward. The game pauses itself when something needs you.",
            TutorialFocus.None, TutorialTrigger.TimeAdvanced,
            "Start the clock, or step it once."),
        new TutorialStep("done", CommsSpeakerRole.Administrator,
            "You have the helm",
            "That is the basics. Your officers will call in when something needs you: a survey find, a threat, "
            + "a finished project. Old messages stay in the comms inbox.",
            TutorialFocus.None, TutorialTrigger.Acknowledge),
    };

    /// <summary>The running step, or null when the tutorial is not running.</summary>
    public static TutorialStep? Current(FactionCommsDB db)
        => db.TutorialState == TutorialState.Running && db.TutorialStepIndex < Steps.Count ? Steps[db.TutorialStepIndex] : null;

    /// <summary>Start the tutorial and post the first step. Null when started, else the reason.</summary>
    public static string? Start(Entity faction, DateTime now)
    {
        var db = FactionComms.Of(faction);
        if (db.TutorialState != TutorialState.NotStarted)
            return $"The tutorial is already {db.TutorialState}.";
        db.TutorialState = TutorialState.Running;
        db.TutorialStepIndex = 0;
        PostStep(faction, db, now);
        return null;
    }

    /// <summary>
    /// Finish step <paramref name="stepId"/> and post the next, or complete the tutorial after the last.
    /// Refused when that step is not the running one, so a repeated click does not skip a step. Null when done, else the reason.
    /// </summary>
    public static string? Advance(Entity faction, string stepId, DateTime now)
    {
        var db = FactionComms.Of(faction);
        var step = Current(db);
        if (step == null)
            return "The tutorial is not running.";
        if (step.Id != stepId)
            return $"Tutorial step '{stepId}' is not the current step ('{step.Id}').";

        foreach (var message in db.Messages)
        {
            if (message.TutorialStepId == step.Id)
            {
                message.Read = true;
                message.Dismissed = true;
            }
        }

        db.TutorialStepIndex++;
        if (db.TutorialStepIndex >= Steps.Count)
        {
            db.TutorialState = TutorialState.Completed;
            return null;
        }
        PostStep(faction, db, now);
        return null;
    }

    /// <summary>Stop the tutorial for good and put away its messages. Null when done, else the reason.</summary>
    public static string? Skip(Entity faction)
    {
        var db = FactionComms.Of(faction);
        if (db.TutorialState is TutorialState.Completed or TutorialState.Skipped)
            return $"The tutorial is already {db.TutorialState}.";
        db.TutorialState = TutorialState.Skipped;
        foreach (var message in db.Messages)
        {
            if (message.Category == CommsCategory.Tutorial)
            {
                message.Read = true;
                message.Dismissed = true;
            }
        }
        return null;
    }

    /// <summary>
    /// Finish the running step when its engine-side trigger has happened (the clock has passed the time it was posted).
    /// True when a step was finished.
    /// </summary>
    public static bool Check(Entity faction, DateTime now)
    {
        if (!faction.TryGetDataBlob<FactionCommsDB>(out var db) || Current(db) is not { } step)
            return false;
        if (step.Trigger != TutorialTrigger.TimeAdvanced || now <= db.TutorialStepPostedOn)
            return false;
        return Advance(faction, step.Id, now) == null;
    }

    static void PostStep(Entity faction, FactionCommsDB db, DateTime now)
    {
        var step = Steps[db.TutorialStepIndex];
        db.TutorialStepPostedOn = now;

        Entity? colony = HomeColony(faction);
        Entity? ship = CommsSpeakerResolver.CaptainedShip(faction);
        Entity? planet = colony?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        Entity? focus = step.Focus switch
        {
            TutorialFocus.HomeColony => planet,
            TutorialFocus.CaptainedShip => ship,
            _ => null,
        };
        Entity? about = step.Speaker == CommsSpeakerRole.Captain ? ship : colony;

        FactionComms.Post(faction, step.Speaker, CommsCategory.Tutorial, Fill(step.Title, faction, colony, planet, ship),
            Fill(step.Body, faction, colony, planet, ship), now, about, focus,
            dedupeKey: "tutorial:" + step.Id, tutorialStepId: step.Id,
            actionHint: step.ActionHint == null ? null : Fill(step.ActionHint, faction, colony, planet, ship));
    }

    /// <summary>The running step's <see cref="TutorialStep.Targets"/> with its entity ids filled in, or null when it has none.</summary>
    public static string? TargetsFor(Entity faction, TutorialStep step)
    {
        if (step.Targets == null)
            return null;
        Entity? colony = HomeColony(faction);
        Entity? planet = colony?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        Entity? ship = CommsSpeakerResolver.CaptainedShip(faction);
        return step.Targets.Replace("{colony}", (colony?.Id ?? -1).ToString())
            .Replace("{planet}", (planet?.Id ?? -1).ToString())
            .Replace("{ship}", (ship?.Id ?? -1).ToString());
    }

    static Entity? HomeColony(Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;
        foreach (var colony in info.Colonies)
        {
            if (colony.IsValid)
                return colony;
        }
        return null;
    }

    static string Fill(string text, Entity faction, Entity? colony, Entity? planet, Entity? ship)
        => text.Replace("{colony}", colony?.GetName(faction.Id) ?? "our colony")
            .Replace("{planet}", planet?.GetName(faction.Id) ?? "our home world")
            .Replace("{ship}", ship?.GetName(faction.Id) ?? "our first ship")
            .Replace("{faction}", faction.GetName(faction.Id));
}
