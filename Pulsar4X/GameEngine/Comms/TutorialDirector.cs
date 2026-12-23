using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Comms;

/// <summary>What a tutorial step is about: the entity its FocusSelected and CameraPinned triggers look for.</summary>
public enum TutorialFocus
{
    None,
    HomeColony,
    /// <summary><see cref="TutorialDirector.TutorialShip"/>, captained or not.</summary>
    TutorialShip,
}

/// <summary>
/// One step of the first-steps tutorial, as data. <see cref="Body"/> may name <c>{colony}</c>, <c>{planet}</c> (the home
/// colony's planet), <c>{moon}</c> (that planet's moon), <c>{item}</c> and <c>{line}</c> (<see cref="TutorialDirector.TutorialItemId"/>
/// and the line that makes it), <c>{facility}</c> and <c>{facility-line}</c> (<see cref="TutorialDirector.TutorialFacilityId"/>
/// and its line), <c>{prefab}</c> and <c>{prefab-line}</c> (<see cref="TutorialDirector.TutorialPrefabId"/> and its line),
/// <c>{yard-line}</c> (the home colony's shipyard line), <c>{make}</c> (<see cref="TutorialDirector.TutorialMakeTarget"/>),
/// <c>{ship}</c> (<see cref="TutorialDirector.TutorialShip"/>) and <c>{faction}</c>; they are filled in when the step is posted.
/// <para><see cref="Targets"/> names the UI the client outlines for this step: levels split by <c>&gt;</c> (what opens the
/// next), alternatives split by <c>|</c> (buttons that lead to the same place). <c>{planet}</c>, <c>{moon}</c>, <c>{colony}</c>
/// and <c>{ship}</c> in it become entity ids, <c>{line}</c>, <c>{facility-line}</c>, <c>{prefab-line}</c> and <c>{yard-line}</c>
/// production line ids and <c>{item}</c>, <c>{facility}</c> and <c>{prefab}</c> design ids (see <see cref="TutorialDirector.TargetsFor"/>).</para>
/// <para><see cref="CaptainedBody"/>, when set, is posted instead of <see cref="Body"/> while the tutorial ship already has a
/// captain (the Warp Tech Start's), so a body written for a captain ashore is not said of a ship with one aboard.</para>
/// </summary>
public sealed record TutorialStep(
    string Id,
    CommsSpeakerRole Speaker,
    string Title,
    string Body,
    TutorialFocus Focus,
    TutorialTrigger Trigger,
    string? ActionHint = null,
    string? Targets = null,
    string? CaptainedBody = null);

/// <summary>
/// The first-steps tutorial: a short run of officer messages, one at a time. Each step finishes on its Next button
/// (<see cref="Advance"/>) or on its trigger (the engine checks its own triggers in <see cref="Check"/>; the client reports
/// the others). A step whose engine trigger is already met is passed over without a message, except the design step, which
/// is passed over only when the build step after it is too; met already, it waits for Next. Skip stops it for good.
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

    /// <summary>
    /// The stock Prefab Warehouse, a crate-able store a new colony needs first. Built on the factory line, carried as cargo
    /// and dropped in a drop pod. The prefabs step names it when the player has no warehouse design of their own.
    /// </summary>
    public const string TutorialPrefabId = "default-design-warehouse-prefab";

    /// <summary>
    /// The template the colony-design step has the player design from: the Prefab Warehouse. Its research cost is 0, so a
    /// new design is buildable at once.
    /// </summary>
    public const string TutorialPrefabTemplateId = "warehouse-facility";

    /// <summary>The cargo store a general cargo hold adds (the <c>general-cargo-hold</c> template's <c>CargoStorageAtb</c>).</summary>
    const string GeneralStore = "general-storage";

    /// <summary>The Make target the warehouse step asks for on <see cref="TutorialItemId"/>: enough Plastic for the sensor, with some to spare.</summary>
    public const long TutorialMakeTarget = 50;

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
            "First, find home. The Navigator on the right of the screen holds every star, planet, colony and ship you know of, "
            + "with a search box at the top. Click {planet} under its star: the map centres on it and its details open beside the Navigator. "
            + "You can also click a name on the map itself.",
            TutorialFocus.HomeColony, TutorialTrigger.FocusSelected,
            "Click {planet} in the Navigator.",
            "selector-section:Celestial Bodies > selector-body:{planet}"),
        new TutorialStep("pin-zoom", CommsSpeakerRole.Administrator,
            "Pin and zoom",
            "Planets move, so the map can follow one for you. At the top of {planet}'s details, "
            + "Zoom to this frames {planet} and keeps the camera on it; Pin keeps the camera on it at the zoom you have. "
            + "The mouse wheel zooms in and out, and dragging the map lets go of the pin.",
            TutorialFocus.HomeColony, TutorialTrigger.CameraPinned,
            "Press Zoom to this or Pin on {planet}'s details.",
            "selector-body:{planet} > card-zoom:{planet} | card-pin:{planet}"),
        new TutorialStep("colony", CommsSpeakerRole.Administrator,
            "Our colony",
            "{colony} is our base: population, stockpiles, mines and factories. Select it to see its figures, "
            + "and the links to everything it runs.",
            TutorialFocus.HomeColony, TutorialTrigger.ColonyWindowOpened,
            "Click {colony} in the Navigator, or under Colonies in {planet}'s details.",
            "selector-colony:{colony} | card-colony:{colony}"),
        new TutorialStep("colony-tour", CommsSpeakerRole.Administrator,
            "The function bar",
            "The bar on the left is where the work is done, one button per job: Production, Mining, Stock, Market, People and the rest. "
            + "Each opens a panel listing every colony and ship at once, so nothing hides inside one colony's window. "
            + "The number keys open them too. Let us start with Production.",
            TutorialFocus.HomeColony, TutorialTrigger.TargetClicked,
            "Press Production on the left-hand bar.",
            "function:Production"),
        new TutorialStep("first-job", CommsSpeakerRole.Administrator,
            "Our first job",
            "Production lists each colony's lines, and each line works through its own queue. Let us build something small: "
            + "a {facility}, a sensor we can mount on {planet}. Press Add job on {colony}'s {facility-line} line, pick the {facility} "
            + "tile, and press Queue at the bottom. It needs some {item}, and we have none.",
            TutorialFocus.HomeColony, TutorialTrigger.JobQueued,
            "Queue a {facility} job on the {facility-line} line.",
            "function:Production > production-new-job:{facility-line} > production-design:{facility} > production-queue:{facility}"),
        new TutorialStep("industry-head", CommsSpeakerRole.Administrator,
            "Appoint an industry head",
            "Look at the {line} line: nothing was queued for the {item} the sensor needs. The {line} could make it, but "
            + "nobody asked; the job just waits. I can mind one queue, not the whole of our industry. An industry head can: "
            + "they queue the parts a job is short of and work the stock targets I will show you. "
            + "Two of our civilians are free. In Production, press Appoint a head on the banner over {colony}'s lines, pick one, and Assign. "
            + "People on the bar lists every post too.",
            TutorialFocus.HomeColony, TutorialTrigger.IndustryHeadSeated,
            "Seat an industry head.",
            "function:Production > production-location:{colony} > industry-seat:{colony} > assign-person | assign-confirm"),
        new TutorialStep("warehouse", CommsSpeakerRole.Administrator,
            "Stock",
            "Stock & Logistics lists what every colony and ship holds. Click {colony} there: beside the table, each good we hold "
            + "or have a rule for gets one slider. The yellow mark on the slider is what we hold now. The slider's handles are "
            + "orders to the heads, so a handle only shows while its head is seated.",
            TutorialFocus.HomeColony, TutorialTrigger.TargetClicked,
            "Open Stock & Logistics and click {colony}.",
            "function:Stock > stock-location:{colony}"),
        new TutorialStep("warehouse-industry", CommsSpeakerRole.Administrator,
            "Keep some {item} in stock",
            "Our industry head works two handles. Make is a production target: while stock and what is queued are below it, "
            + "the head queues jobs to reach it. It never buys; that is the market's work. Recycle, on components and "
            + "installations only, is a ceiling: the head breaks down anything above it into materials. "
            + "Set {item}'s Make to {make}: drag the handle and let go, or double-click it and type {make}. "
            + "The Rule column in the table takes the numbers too. "
            + "The head will keep that much {item} on hand, for the sensor and whatever needs it next.",
            TutorialFocus.HomeColony, TutorialTrigger.MakeTargetSet,
            "Set {item}'s Make handle to {make}.",
            "function:Stock > stock-location:{colony} > warehouse-slider:iron > warehouse-slider:{item}"),
        new TutorialStep("market-head", CommsSpeakerRole.Administrator,
            "Appoint a market head",
            "Trade is the other half. A market head lists our goods on the market, bids for what we are short of and sells "
            + "what we hold too much of. Seat our other free civilian: Market on the bar, click {colony}'s office, press Seat, "
            + "pick them, and Assign.",
            TutorialFocus.HomeColony, TutorialTrigger.MarketHeadSeated,
            "Seat a market head.",
            "function:Market > market-office:{colony} > market-seat:{colony} > assign-person | assign-confirm"),
        new TutorialStep("warehouse-market", CommsSpeakerRole.Administrator,
            "The market head's handles",
            "Back in Stock & Logistics, each slider now has two more handles, for the market head. Buy: while stock is below it, "
            + "the head bids for the good. Sell: the head offers whatever we hold above it; it is a threshold, not a cap on stock. "
            + "Buy what we cannot make and let Make cover what we can. The market slots line shows how many goods the head "
            + "can list at once. That is the colony; now for our ship.",
            TutorialFocus.HomeColony, TutorialTrigger.Acknowledge,
            "Look over the Buy and Sell handles, then press Next.",
            "function:Stock > stock-location:{colony} > warehouse-slider:iron > warehouse-slider:{item}"),
        // Early Tech 1219: Starship I starts with her captain ashore, so the Colony Head walks the player through the survey
        // and seating the captain; the captain takes over from there. Playtest 1223: in a start whose ship has a captain already
        // (Warp Tech), the Colony Head passes on the captain's word instead (CaptainedBody).
        new TutorialStep("ship", CommsSpeakerRole.Administrator,
            "Our ship",
            "This is the {ship}: crewed and fuelled, but her captain is still ashore. With nobody in the chair, nobody aboard "
            + "plans for her; you plot each move yourself and she flies it as given. "
            + "Select her to see her status; Fleets & Orders gives her orders.",
            TutorialFocus.TutorialShip, TutorialTrigger.FocusSelected,
            "Click the {ship} in the Navigator on the right (she sits under the body she orbits), or on the map.",
            "selector-section:Fleets > selector-ship:{ship}",
            CaptainedBody: "This is the {ship}: crewed and fuelled, and her captain is already aboard and sends word: "
            + "\"Give me an order and I will plan the trip, the fuel and the work.\" You can still plot each move yourself. "
            + "Select her to see her status; Fleets & Orders gives her orders."),
        new TutorialStep("survey", CommsSpeakerRole.Administrator,
            "Survey {moon}",
            "Nobody has surveyed {moon} properly yet, and the {ship}'s geo surveyor can. Plot it: "
            + "Fleet & Ship Management in her details, then the Orders tab, then Geo survey ... under Actions, then {moon}. "
            + "{moon} sits under {planet} in the target list; open {planet} with its arrow if it is closed. "
            + "That plots the trip to {moon} and the survey there, one after the other.",
            TutorialFocus.TutorialShip, TutorialTrigger.SurveyOrdered,
            "Plot a geo survey of {moon} for the {ship}.",
            "selector-ship:{ship} > card-fleet:{ship} > fleet-tab:Orders > fleet-plot:GeoSurvey"
            + " > geosurvey-button-node:{planet} > geosurvey-button:{moon}"),
        new TutorialStep("time", CommsSpeakerRole.Administrator,
            "Set the clock running",
            "The plot is in, but nothing moves while the clock is stopped. Use the time controls at the top of the screen "
            + "to start time or step it forward. The trip and the survey take some days; the game pauses itself when "
            + "something needs you, and I will call when {moon}'s survey is in.",
            TutorialFocus.TutorialShip, TutorialTrigger.SurveyFinished,
            "Start the clock and let it run until the survey of {moon} is done."),
        new TutorialStep("captain", CommsSpeakerRole.Administrator,
            "Seat a captain",
            "{moon} is surveyed. Plotting every move by hand will not do for what comes next. "
            + "A captain plans the trips, the fuel and the work for you; you just give the order. "
            + "Our captain is waiting ashore. In Fleets & Orders, press the Captain button beside the {ship}'s name, "
            + "pick the officer, and Assign. The captain will take it from there.",
            TutorialFocus.TutorialShip, TutorialTrigger.CaptainSeated,
            "Seat a captain on the {ship}.",
            "selector-ship:{ship} > card-fleet:{ship} > captain-seat:{ship} > assign-person | assign-confirm"),
        new TutorialStep("design", CommsSpeakerRole.Captain,
            "A ship that can carry",
            "Captain here, and glad to be aboard. {moon} can take a colony, but a new colony gets everything from orbit: "
            + "prefab facilities, colonists, supplies. The {ship} has no cargo hold and no shuttle bay, so she cannot carry "
            + "any of it. Let us design a ship that can. Press Design on the bar, then New ship "
            + "(or open our Starship's design from the list), add a Cargo Hold and a Shuttlebay, and save it under a new name.",
            TutorialFocus.TutorialShip, TutorialTrigger.CargoDesignSaved,
            "Save a ship design with a cargo hold or a shuttle bay.",
            "function:Design > design-new:ship-design > shipdesign-save"),
        new TutorialStep("build", CommsSpeakerRole.Captain,
            "Build it, or refit us",
            "The {yard-line} at {colony} can make that design real, two ways. Build a new ship: Add job on the "
            + "{yard-line} line in Production and pick the design; that starts straight away. Or refit the {ship} to it: the yard only "
            + "reaches ships near {planet}, and we are out at {moon}. Bring us home first (the Orders tab, Move to ..., "
            + "{planet}), then Refit on the {yard-line} line, pick us and the new design, and Queue refit. "
            + "Either works. Keep the clock running; I will report when she is ready.",
            TutorialFocus.TutorialShip, TutorialTrigger.CargoShipReady,
            "Build a ship of the new design, or refit the {ship} to it.",
            "function:Production > production-new-job:{yard-line} | production-refit:{yard-line}"),
        new TutorialStep("colonise", CommsSpeakerRole.Captain,
            "Colonise {moon}",
            "We have a hull that can carry. Now claim {moon}: select it and press Colonize in its details, in the survey tree. "
            + "Our survey says it can take a colony. The colony starts as a claim on the ground: "
            + "no people, no power, no stores. We will fix that next.",
            TutorialFocus.TutorialShip, TutorialTrigger.ColonyFounded,
            "Found a colony on {moon}: Colonize in its details.",
            "selector-section:Celestial Bodies > selector-body:{moon} > card-colonize:{moon}"),
        new TutorialStep("colony-design", CommsSpeakerRole.Captain,
            "Design for {moon}",
            "{moon} needs somewhere to put things before anything else. A Prefab Warehouse is built at {colony} as a crate, "
            + "rides down in drop pods and unpacks on the ground. Let us design one for {moon}: press Design on the bar "
            + "and New component to open the Component Designer, pick the Prefab Warehouse template, set its Storage Volume (bigger holds more, but is more "
            + "crates to carry), name it for {moon}, and Save. A warehouse needs no research, so it can be built at once.",
            TutorialFocus.TutorialShip, TutorialTrigger.ColonyDesignSaved,
            "Save a Prefab Warehouse design of your own.",
            "function:Design > design-new:component-design > componentdesign-template:" + TutorialPrefabTemplateId + " > componentdesign-save"),
        new TutorialStep("prefabs", CommsSpeakerRole.Captain,
            "Prefabs for {moon}",
            "Now build it. Queue the {prefab}: in Production press Add job on the {prefab-line} line, pick the {prefab} tile, and press Queue at the bottom. "
            + "The rest of what {moon} needs is built the same way; I have a list.",
            TutorialFocus.TutorialShip, TutorialTrigger.PrefabQueued,
            "Queue a {prefab} job on the {prefab-line} line.",
            "function:Production > production-new-job:{prefab-line} > production-design:{prefab} > production-queue:{prefab}"),
        // Playtest 1224: what a colony with nobody and nothing on it needs, in the order it needs it. The two that set themselves
        // up are DropPods.SelfDeploys; the office builds nothing without colonists (LocalConstructionProcessor.ColonyRate).
        new TutorialStep("colony-essentials", CommsSpeakerRole.Captain,
            "What {moon} cannot do without",
            "A warehouse keeps nobody alive. Bring these too, about in this order:\n"
            + "1. Prefab Infrastructure: homes and life support for 200 people each, a little power and some storage. It only works inside "
            + "the gravity, pressure and temperature ranges it was designed for, so design one whose ranges cover {moon}.\n"
            + "2. Prefab Construction Office: it puts the other prefabs together. These first two set themselves up where their pods land; "
            + "everything else lands packed and waits for the office.\n"
            + "3. Colonists: the office, the farm and the rest do nothing without people to work them.\n"
            + "4. Prefab Power Generator: for the water, the farm and whatever you build after. Panels give nothing at night, so add a Grid Battery.\n"
            + "5. Water: a Prefab Ice Harvester where there is ice in the ground (a Prefab Water Works needs open water), "
            + "and a Waste Water Treatment Plant to use most of it again.\n"
            + "6. Food: a Prefab Farm, which turns water and power into food. Send food and water with the first colonists to last until both run.\n"
            + "A Prefab Spaceport comes next, to send cargo up again, and a Prefab Refinery and Factory when {moon} should make its own goods.",
            TutorialFocus.TutorialShip, TutorialTrigger.Acknowledge,
            "Press Next. Queue them on the {prefab-line} line as you did the {prefab}."),
        new TutorialStep("refuel", CommsSpeakerRole.Captain,
            "Refuel at {planet}",
            "One more thing before the crates are ready: the trip out and the survey cost us fuel, and we will be flying "
            + "back and forth to {moon}. Order a refuel at {colony}: the Orders tab, Refuel at ..., then {colony}. "
            + "I plot the flight and take on fuel when we arrive.",
            TutorialFocus.TutorialShip, TutorialTrigger.RefuelOrdered,
            "Order the {ship} to refuel at {colony}.",
            "selector-ship:{ship} > card-fleet:{ship} > fleet-tab:Orders > fleet-order:RefuelAt-Ship"
            + " > refuelAt-button-node:{planet} > refuelAt-button:{colony}"),
        // Cargo drop pods 1219: how cargo reaches a new colony with no Spaceport. Outlines the box when Create Transfer is open.
        new TutorialStep("cargo-drop-pods", CommsSpeakerRole.Captain,
            "Cargo for a colony without a Spaceport",
            "When the crates are ready, load them aboard at {colony} and take them to {moon}. A new colony has no Spaceport. "
            + "Prefab facilities and colonists come down in drop pods anyway. For anything else, food, fuel, minerals "
            + "or parts, tick Pack in drop pods in Create Transfer when you load it aboard at {colony}. That uses up Drop Pod Parts, which a Factory makes. From low orbit we drop "
            + "the pods one way down, and they unpack into the new colony's stores. Or drop a Prefab Spaceport there first.",
            TutorialFocus.TutorialShip, TutorialTrigger.Acknowledge,
            "Press Next. Pack in drop pods is in Create Transfer, when loading from a colony onto a ship.",
            "transfer-pack"),
        // Migration labels 1220, passengers and migration goal 1220: colonists reach a new colony through migration, not as
        // freight. Facts from MigrationPlanner.Offers / MigrationBook (no Logistics Office at either end, same system,
        // room = support - people, voluntary movers follow higher wages to open jobs) and PassengerPlan (any passenger store,
        // cross-faction with mutual Trade grants, fare on delivery).
        new TutorialStep("migration", CommsSpeakerRole.Captain,
            "Colonists for {moon}",
            "{moon} will need people, and colonists are not freight to load by hand: they move through migration. "
            + "When a colony's people outgrow what its infrastructure supports, or are unhappy or starving, they sign up to leave, "
            + "and a colony in the same system that pays higher wages and has open jobs and room draws volunteers too. "
            + "{moon} needs no Logistics Office for this, only infrastructure and life support to give it room, and jobs; "
            + "raise its wage level under People, Workforce & welfare, to draw settlers. "
            + "Who is waiting is in Stock & Logistics, under Relocations and hauls, marked [Colonists]. Any ship with Passenger Quarters carries them "
            + "on the Passengers goal, ours or a trading partner's, and the carrier is paid a fare when they land.",
            TutorialFocus.TutorialShip, TutorialTrigger.Acknowledge,
            "Press Next. Migration is under Relocations and hauls in Stock & Logistics.",
            "function:Stock > stock-section:hauls"),
        new TutorialStep("done", CommsSpeakerRole.Administrator,
            "You have the helm",
            "That is the basics. {moon} is ours to build up. Your officers will call in when something needs you: "
            + "a survey find, a threat, a finished project. Old messages stay in the comms inbox.",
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
        // The design step is passed over only with the build step after it (a ship that carries already exists): the build
        // step speaks of "that design", so it must not be the captain's first word. A cargo design saved early does not pass it.
        while (db.TutorialStepIndex < Steps.Count
               && (Steps[db.TutorialStepIndex].Trigger == TutorialTrigger.CargoDesignSaved
                   ? OwnShips(faction).Any(ShipCarriesCargo)
                   : AlreadyDone(faction, Steps[db.TutorialStepIndex])))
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
        if (!faction.TryGetDataBlob<FactionCommsDB>(out var db) || Current(db) is not { } step || db.TutorialStepMetWhenPosted)
            return false;
        bool done = step.Trigger == TutorialTrigger.TimeAdvanced ? now > db.TutorialStepPostedOn : AlreadyDone(faction, step);
        return done && Advance(faction, step.Id, now) == null;
    }

    /// <summary>
    /// True when the step's engine-checked trigger is met. Advance passes over a step that is met before it is posted (in
    /// a start where the ship already has a captain and a hold), so its message never flashes past. False for the triggers
    /// the client reports, for Next, and for <see cref="TutorialTrigger.TimeAdvanced"/>.
    /// </summary>
    static bool AlreadyDone(Entity faction, TutorialStep step)
        => step.Trigger switch
        {
            TutorialTrigger.SurveyOrdered => TutorialShip(faction) is { } ship && HomeMoon(faction) is { } moon
                && (OrderedToSurvey(ship, moon) || PlottedSurvey(ship, moon) || (FleetOf(ship) is { } fleet && OrderedToSurvey(fleet, moon))
                    || Surveyed(faction, moon)),
            TutorialTrigger.SurveyFinished => HomeMoon(faction) is { } surveyed && Surveyed(faction, surveyed),
            TutorialTrigger.CaptainSeated => TutorialShip(faction) is { } seated && HasCaptain(seated),
            TutorialTrigger.ColonyFounded => HomeMoon(faction) is { } site && site.TryGetFactionColonyOnBody(faction.Id, out _),
            TutorialTrigger.RefuelOrdered => HomeColony(faction) is { } home && OwnShips(faction).Any(s => OrderedToRefuel(s, home)),
            TutorialTrigger.CargoDesignSaved => faction.TryGetDataBlob<FactionInfoDB>(out var designs)
                && designs.ShipDesigns.Values.Any(d => !d.IsObsolete && DesignCarriesCargo(d)),
            TutorialTrigger.CargoShipReady => OwnShips(faction).Any(ShipCarriesCargo),
            TutorialTrigger.ColonyDesignSaved => OwnPrefabDesign(faction) != null,
            TutorialTrigger.PrefabQueued => PrefabDesigns(faction).Any(d => DesignJobs(HomeColony(faction), d.UniqueID).Any()),
            TutorialTrigger.JobQueued => DesignJobs(HomeColony(faction), TutorialFacilityId).Any(),
            TutorialTrigger.IndustryHeadSeated => HomeColony(faction) is { } colony && IndustrySeat.HasHead(colony),
            TutorialTrigger.MakeTargetSet => HomeColony(faction) is { } stocked
                && StockRules.Get(stocked, TutorialItemId)?.IndustryMin == TutorialMakeTarget,
            TutorialTrigger.MarketHeadSeated => HomeColony(faction) is { } market && MarketSeat.HasHead(market),
            _ => false,
        };

    /// <summary>
    /// The ship the ship steps are about: the first captained ship that can geo-survey, else any captained ship, else the first
    /// of the faction's ships that can geo-survey with or without a captain (Starship I in Early Tech, whose captain starts ashore).
    /// </summary>
    public static Entity? TutorialShip(Entity faction)
        => CommsSpeakerResolver.CaptainedShip(faction, ship => ship.HasGeoSurveyAbility()) ?? CommsSpeakerResolver.CaptainedShip(faction)
            ?? OwnShips(faction).FirstOrDefault(ship => ship.HasGeoSurveyAbility());

    /// <summary>The home planet's moon (Luna), which the survey step names; null when it has none.</summary>
    public static Entity? HomeMoon(Entity faction)
    {
        var planet = HomeColony(faction) is { } home && home.TryGetDataBlob<ColonyInfoDB>(out var homeInfo) ? homeInfo.PlanetEntity : null;
        if (planet?.Manager == null)
            return null;
        foreach (var body in planet.Manager.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB)) throw new KeyNotFoundException(nameof(SystemBodyInfoDB));
            if (systemBodyInfoDB.BodyType == BodyType.Moon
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

    /// <summary>The home colony's first shipyard line (it builds and refits ships), or null.</summary>
    public static IndustryAbilityDB.ProductionLine? ShipyardLine(Entity faction, out string lineId)
    {
        lineId = "";
        if (HomeColony(faction) is not { } colony || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            return null;
        foreach (var (id, line) in industry.ProductionLines)
        {
            if (IndustryTools.IsShipyardLine(line))
            {
                lineId = id;
                return line;
            }
        }
        return null;
    }

    /// <summary>The faction's buildable, current Prefab Warehouse designs: the stock one and any the player made.</summary>
    static IEnumerable<ComponentDesign> PrefabDesigns(Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            yield break;
        foreach (var design in info.IndustryDesigns.Values)
        {
            if (design is ComponentDesign component && component.TemplateID == TutorialPrefabTemplateId && !component.IsObsolete)
                yield return component;
        }
    }

    /// <summary>The newest Prefab Warehouse design the player made (not the stock one), or null.</summary>
    public static ComponentDesign? OwnPrefabDesign(Entity faction)
        => PrefabDesigns(faction).LastOrDefault(d => d.UniqueID != TutorialPrefabId);

    /// <summary>The Prefab Warehouse the prefabs step asks for: the player's own design, else the stock one.</summary>
    static string PrefabId(Entity faction) => OwnPrefabDesign(faction)?.UniqueID ?? TutorialPrefabId;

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

    // An empty-chair ship's survey is a plotted GeoSurveyOrder on its queue, not a goal.
    static bool PlottedSurvey(Entity ship, Entity body)
        => ship.TryGetDataBlob<ActionQueueDB>(out var queue)
            && queue.ActionList.Any(action => action is GeoSurveyOrder survey && survey.Target == body && action.Status != ActionStatus.Failed);

    // The first survey level is what founding a colony needs (ColonizeAction.CanColonize); the early surveyor stops there.
    static bool Surveyed(Entity faction, Entity body)
        => body.TryGetDataBlob<GeoSurveyableDB>(out var survey) && survey.HasLevel(faction.Id, 1);

    static bool HasCaptain(Entity ship) => ship.TryGetDataBlob<ShipInfoDB>(out var info) && info.CommanderID >= 0;

    static bool OrderedToRefuel(Entity ship, Entity colony)
        => ship.TryGetDataBlob<GoalsDB>(out var goals)
            && goals.GivenGoal is { Type: GoalType.RefuelAt } goal && goal.TargetEntityID == colony.Id;

    /// <summary>A design that can carry goods: a general cargo hold, or a shuttle bay.</summary>
    static bool DesignCarriesCargo(ShipDesign design)
        => design.Components.Any(c => c.count > 0
            && (c.design.HasAttribute<CargoTransferAtb>()
                || (c.design.TryGetAttribute<CargoStorageAtb>(out var store) && store.StoreTypeID == GeneralStore)));

    /// <summary>A ship that can carry goods: a general cargo store, or a shuttle bay. A refit counts once it has finished.</summary>
    static bool ShipCarriesCargo(Entity ship)
        => (ship.TryGetDataBlob<CargoStorageDB>(out var cargo) && cargo.TypeStores.ContainsKey(GeneralStore))
            || (ship.TryGetDataBlob<ComponentInstancesDB>(out var parts)
                && parts.AllComponents.Values.Any(part => part.Design != null && part.Design.HasAttribute<CargoTransferAtb>()));

    /// <summary>The faction's ships in every system, in fleet order first so the starting ship comes first.</summary>
    static IEnumerable<Entity> OwnShips(Entity faction)
    {
        if (faction.Manager?.Game is not { } game)
            yield break;
        foreach (var system in game.Systems)
        {
            foreach (var ship in system.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.IsValid && ship.FactionOwnerID == faction.Id)
                    yield return ship;
            }
        }
    }

    // The fleet the ship is in, when the order went to the fleet.
    static Entity? FleetOf(Entity ship)
    {
        if (ship.Manager == null)
            return null;
        foreach (var fleet in ship.Manager.GetAllEntitiesWithDataBlob<FleetDB>())
        {
            if (!fleet.TryGetDataBlob<FleetDB>(out var fleetDB)) throw new KeyNotFoundException(nameof(FleetDB));
            if (fleetDB.GetChildren().Contains(ship))
                return fleet;
        }
        return null;
    }

    static void PostStep(Entity faction, FactionCommsDB db, DateTime now)
    {
        var step = Steps[db.TutorialStepIndex];
        db.TutorialStepPostedOn = now;
        // Met already (a cargo design saved before the design step): the step waits for Next instead of finishing at once.
        db.TutorialStepMetWhenPosted = AlreadyDone(faction, step);
        string? actionHint = db.TutorialStepMetWhenPosted ? "We have that already. Press Next." : step.ActionHint;

        Entity? colony = HomeColony(faction);
        Entity? ship = TutorialShip(faction);
        Entity? planet = colony != null && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) ? colonyInfo.PlanetEntity : null;
        Entity? focus = step.Focus switch
        {
            TutorialFocus.HomeColony => planet,
            TutorialFocus.TutorialShip => ship,
            _ => null,
        };
        Entity? about = step.Speaker == CommsSpeakerRole.Captain ? ship : colony;

        string body = step.CaptainedBody != null && ship != null && HasCaptain(ship) ? step.CaptainedBody : step.Body;
        FactionComms.Post(faction, step.Speaker, CommsCategory.Tutorial, Fill(step.Title, faction),
            Fill(body, faction), now, about, focus,
            dedupeKey: "tutorial:" + step.Id, tutorialStepId: step.Id,
            actionHint: actionHint == null ? null : Fill(actionHint, faction));
    }

    /// <summary>The running step's <see cref="TutorialStep.Targets"/> with its entity ids filled in, or null when it has none.</summary>
    public static string? TargetsFor(Entity faction, TutorialStep step)
    {
        if (step.Targets == null)
            return null;
        Entity? colony = HomeColony(faction);
        Entity? planet = colony != null && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) ? colonyInfo.PlanetEntity : null;
        Entity? ship = TutorialShip(faction);
        TutorialLine(faction, TutorialItemId, out var lineId);
        TutorialLine(faction, TutorialFacilityId, out var facilityLineId);
        string prefabId = PrefabId(faction);
        TutorialLine(faction, prefabId, out var prefabLineId);
        ShipyardLine(faction, out var yardLineId);
        return step.Targets.Replace("{colony}", (colony?.Id ?? -1).ToString())
            .Replace("{planet}", (planet?.Id ?? -1).ToString())
            .Replace("{moon}", (HomeMoon(faction)?.Id ?? -1).ToString())
            .Replace("{ship}", (ship?.Id ?? -1).ToString())
            .Replace("{facility-line}", facilityLineId)
            .Replace("{prefab-line}", prefabLineId)
            .Replace("{yard-line}", yardLineId)
            .Replace("{line}", lineId)
            .Replace("{facility}", TutorialFacilityId)
            .Replace("{prefab}", prefabId)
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
        Entity? planet = colony != null && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) ? colonyInfo.PlanetEntity : null;
        faction.TryGetDataBlob<FactionInfoDB>(out var info);
        string item = info != null && info.IndustryDesigns.TryGetValue(TutorialItemId, out var design) ? design.Name : "Plastic";
        string facility = info != null && info.IndustryDesigns.TryGetValue(TutorialFacilityId, out var facilityDesign)
            ? facilityDesign.Name : "Passive Sensor S50";
        string prefabId = PrefabId(faction);
        string prefab = info != null && info.IndustryDesigns.TryGetValue(prefabId, out var prefabDesign)
            ? prefabDesign.Name : "Prefab Warehouse";
        return text.Replace("{colony}", colony?.GetName(faction.Id) ?? "our colony")
            .Replace("{planet}", planet?.GetName(faction.Id) ?? "our home world")
            .Replace("{moon}", HomeMoon(faction)?.GetName(faction.Id) ?? "the nearest moon")
            .Replace("{ship}", TutorialShip(faction)?.GetName(faction.Id) ?? "our first ship")
            .Replace("{facility-line}", TutorialLine(faction, TutorialFacilityId, out _)?.Name ?? "factory")
            .Replace("{prefab-line}", TutorialLine(faction, prefabId, out _)?.Name ?? "factory")
            .Replace("{yard-line}", ShipyardLine(faction, out _)?.Name ?? "shipyard")
            .Replace("{line}", TutorialLine(faction, TutorialItemId, out _)?.Name ?? "refinery")
            .Replace("{facility}", facility)
            .Replace("{prefab}", prefab)
            .Replace("{item}", item)
            .Replace("{make}", TutorialMakeTarget.ToString())
            .Replace("{faction}", faction.GetName(faction.Id));
    }
}
