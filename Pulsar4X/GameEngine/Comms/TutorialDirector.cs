using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;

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
/// colony's planet), <c>{moon}</c> (that planet's moon), <c>{item}</c> and <c>{line}</c> (<see cref="TutorialDirector.TutorialItemId"/>
/// and the line that makes it), <c>{facility}</c> and <c>{facility-line}</c> (<see cref="TutorialDirector.TutorialFacilityId"/>
/// and its line), <c>{make}</c> (<see cref="TutorialDirector.TutorialMakeTarget"/>), <c>{ship}</c>
/// (<see cref="TutorialDirector.TutorialShip"/>) and <c>{faction}</c>; they are filled in when the step is posted.
/// <para><see cref="Targets"/> names the UI the client outlines for this step: levels split by <c>&gt;</c> (what opens the
/// next), alternatives split by <c>|</c> (buttons that lead to the same place). <c>{planet}</c>, <c>{moon}</c>, <c>{colony}</c>
/// and <c>{ship}</c> in it become entity ids, <c>{line}</c> and <c>{facility-line}</c> production line ids and <c>{item}</c>
/// and <c>{facility}</c> design ids (see <see cref="TutorialDirector.TargetsFor"/>).</para>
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
    /// <summary>
    /// The refinery item the factory and warehouse steps are about: Plastic, made on the refinery line from hydrocarbons.
    /// It is cheap (5 points a batch), Earth starts with plenty of hydrocarbons and no plastic, and many early designs need it.
    /// </summary>
    public const string TutorialItemId = "plastic";

    /// <summary>
    /// The facility the first job builds: the Passive Sensor S50, a small planet-mountable sensor (90 points on the
    /// factory line). It needs 18 Plastic, which Earth does not have, so with no industry head its job waits on an input
    /// that nobody queues on the refinery.
    /// </summary>
    public const string TutorialFacilityId = "default-design-passive-sensor-s50";

    /// <summary>The Make target the warehouse step asks for on <see cref="TutorialItemId"/>: enough Plastic for the sensor, with some to spare.</summary>
    public const long TutorialMakeTarget = 50;

    // Every way to open Colony Management on the home colony: the toolbar, the planet's card, the Colonies list.
    const string OpenColony = "toolbar:colony | card-colony:{colony} | selector-colony:{colony}";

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
            OpenColony + " > colony-tab:Production"),
        new TutorialStep("first-job", CommsSpeakerRole.Administrator,
            "Our first job",
            "Each line in Production works through its own queue. Let us build something small: a {facility}, a sensor we "
            + "can mount on {planet}. On the {facility-line} line press + New Job, choose {facility}, and queue it. "
            + "It needs some {item}, and we have none.",
            TutorialFocus.HomeColony, TutorialTrigger.JobQueued,
            "Queue a {facility} job on the {facility-line} line.",
            OpenColony + " > colony-tab:Production > production-new-job:{facility-line} > production-design-combo"
            + " > production-design:{facility} > production-queue:{facility}"),
        new TutorialStep("industry-head", CommsSpeakerRole.Administrator,
            "Appoint an industry head",
            "Look at the {line} line: nothing was queued for the {item} the sensor needs. The {line} could make it, but "
            + "nobody asked; the job just waits. I can mind one queue, not the whole of our industry. An industry head can: "
            + "they queue the parts a job is short of and work the warehouse targets I will show you. "
            + "Two of our civilians are free. Press Seat beside Industry head, pick one, and Assign.",
            TutorialFocus.HomeColony, TutorialTrigger.IndustryHeadSeated,
            "Seat an industry head.",
            OpenColony + " > colony-tab:Production | colony-tab:Staffing > industry-seat:{colony} > assign-person | assign-confirm"),
        new TutorialStep("warehouse", CommsSpeakerRole.Administrator,
            "The warehouse",
            "The Warehouse tab has a row for each good we hold or have a rule for: stock, what is queued, and one slider. "
            + "The yellow mark on the slider is what we hold now. The slider's handles are orders to the heads, "
            + "so a handle only shows while its head is seated.",
            TutorialFocus.HomeColony, TutorialTrigger.TargetClicked,
            "Open the Warehouse tab.",
            OpenColony + " > colony-tab:Warehouse"),
        new TutorialStep("warehouse-industry", CommsSpeakerRole.Administrator,
            "Keep some {item} in stock",
            "Our industry head works two handles. Make is a production target: while stock and what is queued are below it, "
            + "the head queues jobs to reach it. It never buys; that is the market's work. Recycle, on components and "
            + "installations only, is a ceiling: the head breaks down anything above it into materials. "
            + "Set {item}'s Make to {make}: drag the handle and let go, or double-click it and type {make}. "
            + "The head will keep that much {item} on hand, for the sensor and whatever needs it next.",
            TutorialFocus.HomeColony, TutorialTrigger.MakeTargetSet,
            "Set {item}'s Make handle to {make}.",
            OpenColony + " > colony-tab:Warehouse > warehouse-slider:iron > warehouse-slider:{item}"),
        new TutorialStep("market-head", CommsSpeakerRole.Administrator,
            "Appoint a market head",
            "Trade is the other half. A market head lists our goods on the market, bids for what we are short of and sells "
            + "what we hold too much of. Seat our other free civilian: Seat on the Market tab (or under Market on Staffing), "
            + "pick them, and Assign.",
            TutorialFocus.HomeColony, TutorialTrigger.MarketHeadSeated,
            "Seat a market head.",
            OpenColony + " > colony-tab:Market | colony-tab:Staffing > market-seat:{colony} > assign-person | assign-confirm"),
        new TutorialStep("warehouse-market", CommsSpeakerRole.Administrator,
            "The market head's handles",
            "Back on the Warehouse tab, each slider now has two more handles, for the market head. Buy: while stock is below it, "
            + "the head bids for the good. Sell: the head offers whatever we hold above it; it is a threshold, not a cap on stock. "
            + "Buy what we cannot make and let Make cover what we can. The market slots line shows how many goods the head "
            + "can list at once. That is the colony; your captain is waiting.",
            TutorialFocus.HomeColony, TutorialTrigger.Acknowledge,
            "Look over the Buy and Sell handles, then press Next.",
            OpenColony + " > colony-tab:Warehouse > warehouse-slider:iron > warehouse-slider:{item}"),
        new TutorialStep("ship", CommsSpeakerRole.Captain,
            "Reporting for duty",
            "This is the {ship}. We are crewed, fuelled and waiting for orders. "
            + "Select us to see our status card; the Fleet window gives us orders.",
            TutorialFocus.CaptainedShip, TutorialTrigger.FocusSelected,
            "Click the {ship} under Fleets in the list on the right, or on the map.",
            "selector-section:Fleets > selector-ship:{ship}"),
        new TutorialStep("survey", CommsSpeakerRole.Captain,
            "Survey {moon}",
            "Nobody has surveyed {moon} properly yet, and our geo surveyor can. Give us the order: "
            + "Fleet & Ship Management on our card, then the Orders tab, then Geo Survey under This ship, "
            + "then {moon}. {moon} sits under {planet} in the list; open {planet} with its arrow if it is closed. "
            + "I plan the trip myself once the order is in.",
            TutorialFocus.CaptainedShip, TutorialTrigger.SurveyOrdered,
            "Order the {ship} to geo-survey {moon}.",
            "selector-ship:{ship} > card-fleet:{ship} > fleet-tab:Orders > fleet-order:GeoSurvey-Ship"
            + " > geosurvey-button-node:{planet} > geosurvey-button:{moon}"),
        // Cargo drop pods 1219: how cargo reaches a new colony with no Spaceport. Outlines the box when Create Transfer is open.
        new TutorialStep("cargo-drop-pods", CommsSpeakerRole.Captain,
            "Cargo for a colony without a Spaceport",
            "One thing for later. A new colony has no Spaceport, and our shuttles cannot land cargo through the air of a world "
            + "like Mars. Prefab facilities and colonists come down in drop pods anyway. For anything else, food, fuel, minerals "
            + "or parts, tick Pack in drop pods in Create Transfer when you load it aboard at {colony}. From low orbit we drop "
            + "the pods one way down, and they unpack into the new colony's stores. Or drop a Prefab Spaceport there first.",
            TutorialFocus.CaptainedShip, TutorialTrigger.Acknowledge,
            "Press Next. Pack in drop pods is in Create Transfer, when loading from a colony onto a ship.",
            "transfer-pack"),
        new TutorialStep("time", CommsSpeakerRole.Captain,
            "Set the clock running",
            "We are ready, but nothing moves while the clock is stopped. Use the time controls at the top of the screen "
            + "to start time or step it forward. The game pauses itself when something needs you.",
            TutorialFocus.CaptainedShip, TutorialTrigger.TimeAdvanced,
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
        bool done = step.Trigger switch
        {
            TutorialTrigger.TimeAdvanced => now > db.TutorialStepPostedOn,
            TutorialTrigger.SurveyOrdered => TutorialShip(faction) is { } ship && HomeMoon(faction) is { } moon
                && (OrderedToSurvey(ship, moon) || (FleetOf(ship) is { } fleet && OrderedToSurvey(fleet, moon))),
            TutorialTrigger.JobQueued => DesignJobs(HomeColony(faction), TutorialFacilityId).Any(),
            TutorialTrigger.IndustryHeadSeated => HomeColony(faction) is { } colony && IndustrySeat.HasHead(colony),
            TutorialTrigger.MakeTargetSet => HomeColony(faction) is { } stocked
                && StockRules.Get(stocked, TutorialItemId)?.IndustryMin == TutorialMakeTarget,
            
            TutorialTrigger.MarketHeadSeated => HomeColony(faction) is { } market && MarketSeat.HasHead(market),
            _ => false,
        };
        return done && Advance(faction, step.Id, now) == null;
    }

    /// <summary>The ship the ship steps are about: the first captained ship that can geo-survey (Starship I in Early Tech), else any captained ship.</summary>
    public static Entity? TutorialShip(Entity faction)
        => CommsSpeakerResolver.CaptainedShip(faction, ship => ship.HasGeoSurveyAbility()) ?? CommsSpeakerResolver.CaptainedShip(faction);

    /// <summary>The home planet's moon (Luna), which the survey step names; null when it has none.</summary>
    public static Entity? HomeMoon(Entity faction)
    {
        var planet = HomeColony(faction)?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        if (planet?.Manager == null)
            return null;
        foreach (var body in planet.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
        {
            if (body.GetDataBlob<SystemBodyInfoDB>().BodyType == BodyType.Moon
                && body.TryGetDataBlob<PositionDB>(out var position) && position.Parent == planet)
                return body;
        }
        return null;
    }

    /// <summary>
    /// The home colony's production line that makes <paramref name="designId"/>, or null: the refinery for
    /// <see cref="TutorialItemId"/>, the factory for <see cref="TutorialFacilityId"/>.
    /// </summary>
    public static IndustryAbilityDB.ProductionLine? TutorialLine(Entity faction, string designId, out string lineId)
    {
        lineId = "";
        if (HomeColony(faction) is not { } colony || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || !faction.TryGetDataBlob<FactionInfoDB>(out var info) || !info.IndustryDesigns.TryGetValue(designId, out var design))
            return null;
        foreach (var (id, line) in industry.ProductionLines)
        {
            if (IndustryTools.LineAccepts(line, design))
            {
                lineId = id;
                return line;
            }
        }
        return null;
    }

    static IEnumerable<IndustryJob> DesignJobs(Entity? colony, string designId)
    {
        if (colony == null || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            yield break;
        foreach (var line in industry.ProductionLines.Values)
        {
            foreach (var job in line.Jobs)
            {
                if (job.ItemGuid == designId)
                    yield return job;
            }
        }
    }

    static bool OrderedToSurvey(Entity unit, Entity body)
        => unit.TryGetDataBlob<GoalsDB>(out var goals)
            && goals.GivenGoal is { Type: GoalType.ServeyBodies } goal && goal.TargetEntityID == body.Id;

    // The fleet the ship is in, when the order went to the fleet.
    static Entity? FleetOf(Entity ship)
    {
        if (ship.Manager == null)
            return null;
        foreach (var fleet in ship.Manager.GetAllEntitiesWithDataBlob<FleetDB>())
        {
            if (fleet.GetDataBlob<FleetDB>().GetChildren().Contains(ship))
                return fleet;
        }
        return null;
    }

    static void PostStep(Entity faction, FactionCommsDB db, DateTime now)
    {
        var step = Steps[db.TutorialStepIndex];
        db.TutorialStepPostedOn = now;

        Entity? colony = HomeColony(faction);
        Entity? ship = TutorialShip(faction);
        Entity? planet = colony?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        Entity? focus = step.Focus switch
        {
            TutorialFocus.HomeColony => planet,
            TutorialFocus.CaptainedShip => ship,
            _ => null,
        };
        Entity? about = step.Speaker == CommsSpeakerRole.Captain ? ship : colony;

        FactionComms.Post(faction, step.Speaker, CommsCategory.Tutorial, Fill(step.Title, faction),
            Fill(step.Body, faction), now, about, focus,
            dedupeKey: "tutorial:" + step.Id, tutorialStepId: step.Id,
            actionHint: step.ActionHint == null ? null : Fill(step.ActionHint, faction));
    }

    /// <summary>The running step's <see cref="TutorialStep.Targets"/> with its entity ids filled in, or null when it has none.</summary>
    public static string? TargetsFor(Entity faction, TutorialStep step)
    {
        if (step.Targets == null)
            return null;
        Entity? colony = HomeColony(faction);
        Entity? planet = colony?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        Entity? ship = TutorialShip(faction);
        TutorialLine(faction, TutorialItemId, out var lineId);
        TutorialLine(faction, TutorialFacilityId, out var facilityLineId);
        return step.Targets.Replace("{colony}", (colony?.Id ?? -1).ToString())
            .Replace("{planet}", (planet?.Id ?? -1).ToString())
            .Replace("{moon}", (HomeMoon(faction)?.Id ?? -1).ToString())
            .Replace("{ship}", (ship?.Id ?? -1).ToString())
            .Replace("{facility-line}", facilityLineId)
            .Replace("{line}", lineId)
            .Replace("{facility}", TutorialFacilityId)
            .Replace("{item}", TutorialItemId);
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

    static string Fill(string text, Entity faction)
    {
        Entity? colony = HomeColony(faction);
        Entity? planet = colony?.GetDataBlob<ColonyInfoDB>().PlanetEntity;
        faction.TryGetDataBlob<FactionInfoDB>(out var info);
        string item = info != null && info.IndustryDesigns.TryGetValue(TutorialItemId, out var design) ? design.Name : "Plastic";
        string facility = info != null && info.IndustryDesigns.TryGetValue(TutorialFacilityId, out var facilityDesign)
            ? facilityDesign.Name : "Passive Sensor S50";
        return text.Replace("{colony}", colony?.GetName(faction.Id) ?? "our colony")
            .Replace("{planet}", planet?.GetName(faction.Id) ?? "our home world")
            .Replace("{moon}", HomeMoon(faction)?.GetName(faction.Id) ?? "the nearest moon")
            .Replace("{ship}", TutorialShip(faction)?.GetName(faction.Id) ?? "our first ship")
            .Replace("{facility-line}", TutorialLine(faction, TutorialFacilityId, out _)?.Name ?? "factory")
            .Replace("{line}", TutorialLine(faction, TutorialItemId, out _)?.Name ?? "refinery")
            .Replace("{facility}", facility)
            .Replace("{item}", item)
            .Replace("{make}", TutorialMakeTarget.ToString())
            .Replace("{faction}", faction.GetName(faction.Id));
    }
}
