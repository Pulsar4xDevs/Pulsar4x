using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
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

/// <summary>Where a faction is with one tutorial step (<see cref="TutorialDirector.StatusOf"/>).</summary>
public enum TutorialStepStatus
{
    /// <summary>Still to come.</summary>
    Pending,
    /// <summary>Still to come, and its engine trigger is met already.</summary>
    Met,
    /// <summary>The running step.</summary>
    Active,
    Done,
    /// <summary>Behind the running step, and never posted.</summary>
    PassedOver,
    /// <summary>The tutorial was skipped, or completed, before this step.</summary>
    Skipped,
}

/// <summary>
/// One step of the first-steps tutorial, as data (<see cref="TutorialStepFile"/>). <see cref="Body"/> may name <c>{colony}</c>, <c>{planet}</c> (the home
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
    [property: JsonProperty(Required = Required.Always)] string Id,
    [property: JsonProperty(Required = Required.Always)] CommsSpeakerRole Speaker,
    [property: JsonProperty(Required = Required.Always)] string Title,
    [property: JsonProperty(Required = Required.Always)] string Body,
    [property: JsonProperty(Required = Required.Always)] TutorialFocus Focus,
    [property: JsonProperty(Required = Required.Always)] TutorialTrigger Trigger,
    string? ActionHint = null,
    string? Targets = null,
    string? CaptainedBody = null);

/// <summary>
/// The first-steps tutorial: a short run of officer messages, one at a time. Each step finishes on its Next button
/// (<see cref="Advance"/>) or on its trigger (the engine checks its own triggers in <see cref="Check"/>; the client reports
/// the others). A step whose engine trigger is already met is passed over without a message, except the design step, which
/// is passed over only when the build step after it is too; met already, it waits for Next. Skip stops it for good.
/// <para>What some steps rest on. Early Tech 1219: Starship I starts with her captain ashore, so the Colony Head walks the
/// player through the survey and seating the captain, who takes over from there; a start whose ship has a captain already
/// (Warp Tech) gets the "ship" step's CaptainedBody. "colony-essentials" (playtest 1224) lists what an empty colony needs in the order it
/// needs it: the two that set themselves up are DropPods.SelfDeploys, and the office builds nothing without colonists
/// (LocalConstructionProcessor.ColonyRate). "migration" (1220) takes its facts from MigrationPlanner.Offers, MigrationBook and
/// PassengerPlan.</para>
/// </summary>
public static class TutorialDirector
{
    /// <summary>
    /// The refinery item the factory and warehouse steps are about: Plastic, made on the refinery line from hydrocarbons.
    /// It is cheap (5 points a batch), Earth starts with plenty of hydrocarbons and no plastic, and many early designs need it.
    /// </summary>
    public const string TutorialItemId = "plastic";

    /// <summary>
    /// The facility the first job builds: the stock small passive sensor, a small planet-mountable sensor (90 points on the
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

    // Held while the steps or a faction's place in them change: the clock's thread checks triggers while a dev tool edits.
    static readonly object _gate = new();
    static volatile IReadOnlyList<TutorialStep>? _steps;

    /// <summary>
    /// The steps in play order, from <c>basemod/tutorial.json</c> (<see cref="TutorialStepFile.FindPath()"/>), read on first use.
    /// The steps built into the engine stand in when there is no file or it is broken (<see cref="LoadProblem"/>).
    /// </summary>
    public static IReadOnlyList<TutorialStep> Steps
    {
        get
        {
            if (_steps is { } steps)
                return steps;
            lock (_gate)
            {
                if (_steps == null && ReloadSteps() is { } problem)
                {
                    LoadProblem = problem;
                    Console.WriteLine("Tutorial: using the built-in steps. " + problem);
                    _steps = TutorialStepFile.BuiltIn();
                }
                return _steps!;
            }
        }
    }

    /// <summary>Why <see cref="Steps"/> fell back to the built-in ones, or null when they came from a file.</summary>
    public static string? LoadProblem { get; private set; }

    /// <summary>
    /// Read the steps again from <paramref name="path"/> (the file this run uses when null) and run them, in
    /// <paramref name="game"/> too when it is given. Null when done, else the reason, and the steps stay as they were.
    /// </summary>
    public static string? ReloadSteps(string? path = null, Game? game = null)
    {
        path ??= TutorialStepFile.FindPath();
        if (path == null)
            return $"No {TutorialStepFile.FileName} was found.";
        if (TutorialStepFile.Load(path, out var problem) is not { } steps)
            return $"{path}: {problem}";
        if (ApplySteps(steps, game) is { } refusal)
            return refusal;
        LoadProblem = null;
        return null;
    }

    /// <summary>Write <paramref name="steps"/> to <paramref name="path"/>. Null when written, else the reason. What runs does not change.</summary>
    public static string? SaveSteps(string path, IReadOnlyList<TutorialStep> steps) => TutorialStepFile.Save(path, steps);

    /// <summary>
    /// Run <paramref name="steps"/> from now on. Each faction of <paramref name="game"/> in the middle of the tutorial stays on
    /// the step it is on, wherever that went, and its message shows the new text; when that step is gone, the one now in its
    /// place is posted. Null when done, else what is wrong with the list, and nothing changes.
    /// </summary>
    public static string? ApplySteps(IReadOnlyList<TutorialStep> steps, Game? game = null)
    {
        var problems = TutorialStepFile.Validate(steps);
        if (problems.Count > 0)
            return string.Join("\n", problems);
        lock (_gate)
        {
            var before = _steps;
            _steps = steps.ToArray();
            if (game == null || before == null)
                return null;
            foreach (var faction in game.Factions.Values.ToList())
            {
                if (faction.TryGetDataBlob<FactionCommsDB>(out var db) && db.TutorialState == TutorialState.Running
                    && db.TutorialStepIndex < before.Count)
                    MoveToNewSteps(faction, db, before, game.TimePulse.GameGlobalDateTime);
            }
        }
        return null;
    }

    static void MoveToNewSteps(Entity faction, FactionCommsDB db, IReadOnlyList<TutorialStep> before, DateTime now)
    {
        var was = before[db.TutorialStepIndex];
        int index = IndexOf(was.Id);
        if (index >= 0 && Steps[index] == was)
        {
            db.TutorialStepIndex = index;
            return;
        }

        var shown = db.Messages.FirstOrDefault(m => m.TutorialStepId == was.Id);
        // Its place holds a step that was not there before: the same step under a new id.
        if (index < 0 && db.TutorialStepIndex < Steps.Count && before.All(s => s.Id != Steps[db.TutorialStepIndex].Id))
            index = db.TutorialStepIndex;
        if (index >= 0 && shown != null)
        {
            // The message keeps its id, so the client shows the new text without opening it as a new message.
            db.TutorialStepIndex = index;
            db.Messages = db.Messages.Where(m => m != shown).ToList();
            var message = PostStep(faction, db, shown.PostedOn);
            message.Id = shown.Id;
            message.Read = shown.Read;
            db.Messages = db.Messages.OrderBy(m => m.Id).ToList();
            return;
        }

        PutAwayMessages(db);
        if (index >= 0)
            db.TutorialStepIndex = index;
        if (db.TutorialStepIndex >= Steps.Count)
            db.TutorialState = TutorialState.Completed;
        else
            PostStep(faction, db, now);
    }

    /// <summary>
    /// Dev tools: run the tutorial from step <paramref name="stepId"/>, whatever state it is in (the first step restarts it).
    /// The step is posted even when its trigger is met already. Null when done, else the reason.
    /// </summary>
    public static string? JumpTo(Entity faction, string stepId, DateTime now)
    {
        lock (_gate)
        {
            int index = IndexOf(stepId);
            if (index < 0)
                return $"There is no tutorial step '{stepId}'.";
            var db = FactionComms.Of(faction);
            // From here on it has not happened yet.
            var ahead = Steps.Skip(index).Select(s => s.Id).ToHashSet();
            db.Messages = db.Messages.Where(m => m.TutorialStepId == null || !ahead.Contains(m.TutorialStepId)).ToList();
            PutAwayMessages(db);
            db.TutorialState = TutorialState.Running;
            db.TutorialStepIndex = index;
            PostStep(faction, db, now);
            return null;
        }
    }

    static int IndexOf(string stepId)
    {
        for (int i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].Id == stepId)
                return i;
        }
        return -1;
    }

    static void PutAwayMessages(FactionCommsDB db)
    {
        foreach (var message in db.Messages)
        {
            if (message.Category == CommsCategory.Tutorial)
            {
                message.Read = true;
                message.Dismissed = true;
            }
        }
    }

    /// <summary>Dev tools: where the faction is with step <paramref name="index"/> of <see cref="Steps"/>.</summary>
    public static TutorialStepStatus StatusOf(Entity faction, int index)
    {
        var step = Steps[index];
        faction.TryGetDataBlob<FactionCommsDB>(out var db);
        var state = db?.TutorialState ?? TutorialState.NotStarted;
        if (state != TutorialState.NotStarted && index < db!.TutorialStepIndex)
            return db.Messages.Any(m => m.TutorialStepId == step.Id) ? TutorialStepStatus.Done : TutorialStepStatus.PassedOver;
        if (state is TutorialState.Skipped or TutorialState.Completed)
            return TutorialStepStatus.Skipped;
        if (state == TutorialState.Running && index == db!.TutorialStepIndex)
            return TutorialStepStatus.Active;
        return AlreadyDone(faction, step) ? TutorialStepStatus.Met : TutorialStepStatus.Pending;
    }

    /// <summary>The running step, or null when the tutorial is not running.</summary>
    public static TutorialStep? Current(FactionCommsDB db)
    {
        // Read once: a dev tool may swap the list meanwhile.
        var steps = Steps;
        int index = db.TutorialStepIndex;
        return db.TutorialState == TutorialState.Running && index < steps.Count ? steps[index] : null;
    }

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
        lock (_gate)
            return AdvanceStep(faction, stepId, now);
    }

    static string? AdvanceStep(Entity faction, string stepId, DateTime now)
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
        while (db.TutorialStepIndex < Steps.Count && IsPassedOver(faction, Steps[db.TutorialStepIndex]))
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
        PutAwayMessages(db);
        return null;
    }

    /// <summary>
    /// Finish the running step when its engine-side trigger has happened (the clock has passed the time it was posted).
    /// True when a step was finished.
    /// </summary>
    public static bool Check(Entity faction, DateTime now)
    {
        lock (_gate)
        {
            if (!faction.TryGetDataBlob<FactionCommsDB>(out var db) || Current(db) is not { } step || db.TutorialStepMetWhenPosted)
                return false;
            bool done = step.Trigger == TutorialTrigger.TimeAdvanced ? now > db.TutorialStepPostedOn : AlreadyDone(faction, step);
            return done && AdvanceStep(faction, step.Id, now) == null;
        }
    }

    /// <summary>
    /// True when <see cref="Advance"/> would pass over the step now, without a message: its engine trigger is met. A
    /// <see cref="TutorialTrigger.CargoDesignSaved"/> step (the design step) is passed over only with the build step after it
    /// (a ship that carries already exists): the build step speaks of "that design", so it must not be the captain's first
    /// word. A cargo design saved early does not pass it.
    /// </summary>
    public static bool IsPassedOver(Entity faction, TutorialStep step)
        => step.Trigger == TutorialTrigger.CargoDesignSaved ? OwnShips(faction).Any(ShipCarriesCargo) : AlreadyDone(faction, step);

    /// <summary>
    /// True when the step's engine-checked trigger is met. Advance passes over a step that is met before it is posted (in
    /// a start where the ship already has a captain and a hold), so its message never flashes past. False for the triggers
    /// the client reports, for Next, and for <see cref="TutorialTrigger.TimeAdvanced"/>.
    /// </summary>
    public static bool AlreadyDone(Entity faction, TutorialStep step)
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

    static CommsMessage PostStep(Entity faction, FactionCommsDB db, DateTime now)
    {
        var step = Steps[db.TutorialStepIndex];
        // Posted before (a dev tool jumped back or moved the step): the old message must not stand in for this one.
        if (db.Messages.Any(m => m.TutorialStepId == step.Id))
            db.Messages = db.Messages.Where(m => m.TutorialStepId != step.Id).ToList();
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
        return FactionComms.Post(faction, step.Speaker, CommsCategory.Tutorial, Fill(step.Title, faction),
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

    /// <summary>A step's title, body or hint with its placeholders filled in for the faction.</summary>
    public static string Fill(string text, Entity faction)
    {
        Entity? colony = HomeColony(faction);
        Entity? planet = colony != null && colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) ? colonyInfo.PlanetEntity : null;
        faction.TryGetDataBlob<FactionInfoDB>(out var info);
        string item = info != null && info.IndustryDesigns.TryGetValue(TutorialItemId, out var design) ? design.Name : "Plastic";
        string facility = info != null && info.IndustryDesigns.TryGetValue(TutorialFacilityId, out var facilityDesign)
            ? facilityDesign.Name : "Passive Sensor 5.5 m² 379 nm I";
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
