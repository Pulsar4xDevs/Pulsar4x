using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Api;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;
using Pulsar4X.Technology;

namespace Pulsar4X.Playthrough;

/// <summary>One script step as run. <see cref="Accepted"/> is null for directives.</summary>
public sealed record StepRecord(int Index, string Verb, DateTime Date, string Step, string? Command, bool? Accepted, string? Detail);

public sealed record EventRecord(DateTime Date, string Type, string Message, int? EntityId);

/// <summary><c>Missing</c> is the inputs the job is short of (the UI's missing-inputs list); <c>WaitReason</c> is only set by refit and recycle jobs.</summary>
public sealed record SnapshotJob(string Line, string Name, string Status, int Done, int Ordered, long PointsLeft, string WaitReason, string Missing);
/// <summary>
/// <c>Stock</c>: units stored of each item that has a warehouse stock rule. <c>NextIndustryPass</c>: when the
/// system's industry processor next runs; a "Queued" job has not been worked yet and is picked up then.
/// </summary>
public sealed record SnapshotColony(int Id, string Name, long Population, List<SnapshotJob> Jobs, Dictionary<string, long> Stock, DateTime? NextIndustryPass)
{
    /// <summary>The colony's own market listings (relocations left out), by cargo id.</summary>
    public List<string> Listings { get; init; } = new();
}
public sealed record SnapshotShip(int Id, string Name, string At, List<string> Orders);
/// <summary><c>Efficiency</c> is the power x staffing x needs factor on the lab's points; <c>Head</c> is "progress/cost" of the first tech.</summary>
public sealed record SnapshotLab(int Id, int LocationId, List<string> Queue, int PointsPerDay, double Efficiency, string Head);
public sealed record SnapshotRecord(string Name, DateTime Date, decimal Funds, List<SnapshotColony> Colonies, List<SnapshotShip> Ships, List<SnapshotLab> Labs);

public sealed record StuckJobRecord(int ColonyId, string Colony, string Line, string Job, string Status, string WaitReason, string Missing, DateTime Since, int Days);

/// <summary>Reads the faction event log once a day from where it last stopped: counts by type, keeps non-ignored events.</summary>
public sealed class EventCollector
{
    public const int MaxEventsRecorded = 2000;
    readonly IEventLog _log;
    readonly HashSet<string> _ignored;
    readonly PlaythroughReport _report;
    long _next;

    public EventCollector(Entity faction, IEnumerable<string> ignored, PlaythroughReport report)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        _log = factionInfoDB.EventLog;
        _ignored = new HashSet<string>(ignored, StringComparer.OrdinalIgnoreCase);
        _report = report;
        _next = _log.Trimmed + _log.GetEvents().Count;
        report.IgnoredEventTypes = _ignored.OrderBy(t => t, StringComparer.Ordinal).ToList();
    }

    /// <summary>The event types read by this call.</summary>
    public HashSet<string> Collect()
    {
        var seen = new HashSet<string>();
        var events = _log.GetEvents();
        int count = events.Count;
        // _next counts every event ever logged, so a retention trim (Trimmed) does not move it.
        long trimmed = _log.Trimmed;
        int first = (int)Math.Clamp(_next - trimmed, 0, count);
        for (int i = first; i < count; i++)
        {
            var e = events[i];
            string type = e.EventType.ToString();
            seen.Add(type);
            _report.EventCounts[type] = _report.EventCounts.TryGetValue(type, out var n) ? n + 1 : 1;
            if (_ignored.Contains(type))
                continue;
            if (_report.Events.Count < MaxEventsRecorded)
                _report.Events.Add(new EventRecord(e.StarDate, type, e.Message, e.EntityId));
            else
                _report.EventsNotRecorded++;
        }
        _next = trimmed + count;
        return seen;
    }
}

/// <summary>Watches every job on the faction's colonies once a day; a job whose progress has not changed is stuck
/// once that lasts <c>stuckDays</c>. Jobs waiting their turn behind another job on the line are not stuck.</summary>
public sealed class StuckJobTracker
{
    readonly Dictionary<string, (string Signature, DateTime Since)> _seen = new();
    readonly int _stuckDays;

    public StuckJobTracker(int stuckDays) => _stuckDays = stuckDays;

    public void Observe(Game game, Entity faction)
    {
        var now = game.TimePulse.GameGlobalDateTime;
        var live = new HashSet<string>();
        foreach (var (_, _, _, job) in Jobs(game, faction))
        {
            live.Add(job.JobID);
            string sig = $"{job.NumberCompleted}|{job.ProductionPointsLeft}|{job.Status}|{job.WaitReason}";
            if (!_seen.TryGetValue(job.JobID, out var old) || old.Signature != sig)
                _seen[job.JobID] = (sig, now);
        }
        foreach (var gone in _seen.Keys.Where(k => !live.Contains(k)).ToList())
            _seen.Remove(gone);
    }

    public List<StuckJobRecord> Stuck(Game game, Entity faction)
    {
        var projector = new GameProjector(game);
        var missingByColony = new Dictionary<int, Dictionary<string, string>>();
        var now = game.TimePulse.GameGlobalDateTime;
        var list = new List<StuckJobRecord>();
        foreach (var (colony, lineName, isHead, job) in Jobs(game, faction))
        {
            if (!_seen.TryGetValue(job.JobID, out var seen))
                continue;
            int days = (int)(now - seen.Since).TotalDays;
            bool blocked = isHead || job.Status == IndustryJobStatus.MissingResources || !string.IsNullOrEmpty(job.WaitReason);
            if (days >= _stuckDays && blocked)
                list.Add(new StuckJobRecord(colony.Id, ScriptRunner.NameOf(colony, faction), lineName, job.ItemName(), job.Status.ToString(), job.WaitReason,
                    (missingByColony.TryGetValue(colony.Id, out var m) ? m : missingByColony[colony.Id] = ScriptRunner.MissingInputs(projector, colony, faction))
                        .GetValueOrDefault(job.JobID, ""), seen.Since, days));
        }
        return list;
    }

    internal static IEnumerable<(Entity Colony, string Line, bool IsHead, IndustryJob Job)> Jobs(Game game, Entity faction)
    {
        foreach (var colony in ScriptRunner.Colonies(game, faction))
        {
            if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                continue;
            foreach (var line in industry.ProductionLines.Values)
            {
                var jobs = line.Jobs.ToList();
                for (int i = 0; i < jobs.Count; i++)
                    yield return (colony, line.Name, i == 0, jobs[i]);
            }
        }
    }
}

static class JobNames
{
    public static string ItemName(this IndustryJob job) => string.IsNullOrEmpty(job.Name) ? job.ItemGuid : job.Name;
}

/// <summary>
/// Runs a <see cref="PlaythroughScript"/>: each command verb becomes an existing Api command handed to the engine's
/// <see cref="CommandTranslator"/> (as the client's server does), each directive steps, snapshots or saves.
/// A name that matches nothing (or several things) stops the run; a refused command is recorded and the run goes on.
/// </summary>
public sealed class ScriptRunner
{
    /// <summary>Event types left out of the report's event list by default: about 95% of a year's log.
    /// The script's <c>ignoreEvents</c> or <c>--ignore-events</c> replaces this list.</summary>
    public static readonly IReadOnlyList<string> DefaultIgnoredEvents = new[]
    {
        "MarketTradeSettled", "BudgetDay", "GlobalDateChange",
    };

    readonly Game _game;
    readonly Entity _faction;
    readonly PlaythroughReport _report;
    readonly PlaythroughScript _script;
    readonly CommandTranslator _translator;
    readonly GameProjector _projector;
    readonly NameResolver _names;
    readonly EventCollector _events;
    readonly StuckJobTracker _stuck;
    /// <summary>Relative snapshot/save paths resolve here (the report's directory).</summary>
    readonly string _outDir;

    public ScriptRunner(Game game, Entity faction, PlaythroughScript script, PlaythroughReport report, string outDir, IEnumerable<string>? ignoreEvents = null)
    {
        _game = game;
        _faction = faction;
        _script = script;
        _report = report;
        _outDir = outDir;
        _translator = new CommandTranslator(game);
        _projector = new GameProjector(game);
        _names = new NameResolver(game, faction);
        _events = new EventCollector(faction, ignoreEvents ?? script.IgnoreEvents ?? DefaultIgnoredEvents, report);
        _stuck = new StuckJobTracker(script.StuckDays);
    }

    public NameResolver Names => _names;

    public static bool IsUntilCondition(string? until)
        => until == "jobs-idle" || (until != null && until.StartsWith("event:", StringComparison.Ordinal) && IsEventType(until[6..]));

    public static bool IsEventType(string name) => Enum.TryParse<EventType>(name, true, out _) && !int.TryParse(name, out _);

    /// <summary>Runs every step. <see cref="PlaythroughReport.Completed"/> is true when all ran and the clock never stopped.</summary>
    public void Run()
    {
        PlaythroughRunner.Prepare(_game, _faction, _report);
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var log = factionInfoDB.EventLog;
        long eventsBefore = log.Trimmed + log.GetEvents().Count;
        _report.StartDate = _game.TimePulse.GameGlobalDateTime;
        _report.DaysRequested = _script.TotalDays;
        _stuck.Observe(_game, _faction);
        var clock = Stopwatch.StartNew();

        foreach (var step in _script.Steps)
        {
            try
            {
                RunStep(step);
            }
            catch (ScriptLookupException e) when (_script.ContinueOnLookupError)
            {
                _report.CommandsRefused++;
                Record(step, null, false, "lookup: " + e.Message);
            }
            catch (ScriptLookupException e)
            {
                Stop(step, e.Message);
            }
            catch (Exception e) when (e is ScriptFormatException or JsonException or ArgumentException or InvalidCastException or FormatException)
            {
                Stop(step, e.Message);
            }
            if (_report.StoppedReason != null)
                break;
        }

        clock.Stop();
        _events.Collect();
        _report.EventsLogged = (int)(log.Trimmed + log.GetEvents().Count - eventsBefore);
        _report.StuckJobs = _stuck.Stuck(_game, _faction);
        PlaythroughRunner.Finish(_game, _report, clock.Elapsed);
        _report.Completed = _report.StoppedReason == null;
    }

    void Stop(ScriptStep step, string reason)
    {
        _report.StoppedReason = $"step {step.Index} ({step.Verb}): {reason}";
        Record(step, null, null, reason);
    }

    void Record(ScriptStep step, string? command, bool? accepted, string? detail)
        => _report.Steps.Add(new StepRecord(step.Index, step.Verb, _game.TimePulse.GameGlobalDateTime, step.ToString(), command, accepted, detail));

    public void RunStep(ScriptStep step)
    {
        switch (step.Verb)
        {
            case "days": Days(step); return;
            case "snapshot": Snapshot(step); return;
            case "save": Save(step); return;
        }

        var (commanded, command) = BuildCommand(step);
        CommandResult result;
        try
        {
            result = _translator.Translate(_faction, commanded, command);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = CommandResult.Reject("translator threw " + e.GetType().Name + ": " + e.Message);
        }
        if (result.Accepted)
            _report.CommandsAccepted++;
        else
            _report.CommandsRefused++;
        Record(step, JsonConvert.SerializeObject(command, Formatting.None).Insert(0, command.GetType().Name + " "), result.Accepted, result.RejectionReason);
        // An accepted order is queued; it runs on the next step, so the log for it shows up then.
    }

    /// <summary>Maps a command verb to an Api command and the entity it is sent to.</summary>
    public (Entity Commanded, GameCommand Command) BuildCommand(ScriptStep step)
    {
        var a = step.Arg as JObject;
        switch (step.Verb)
        {
            case "research":
            {
                string tech = _names.Tech(a != null ? a["tech"] : step.Arg);
                var lab = Lab(a?["lab"]);
                return (lab, new AddTechToQueueCommand(lab.Id, tech));
            }
            case "build":
            {
                var colony = _names.Colony(a!["colony"]);
                var design = _names.Design(a["design"]);
                string line = Line(colony, a["line"], l => IndustryTools.LineAccepts(l, design), design.IndustryTypeID, design.Name);
                return (colony, new QueueIndustryJobCommand(colony.Id, line, design.UniqueID,
                    a["qty"]?.Value<int>() ?? 1, a["repeat"]?.Value<bool>() ?? false, a["autoInstall"]?.Value<bool>() ?? true));
            }
            case "refit":
                return Refit(a!);
            case "move":
            {
                var ship = _names.Ship(a!["ship"]);
                var body = _names.Body(a["to"]);
                // The client sends GoTo for an empty chair (no captain) and MoveTo for a captained ship.
                if (!ship.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB)) throw new KeyNotFoundException(nameof(ShipInfoDB));
                bool captained = shipInfoDB.CommanderID >= 0;
                GameCommand cmd = captained ? new MoveToBodyCommand(ship.Id, body.Id) : new GoToBodyCommand(ship.Id, body.Id);
                return (ship, cmd);
            }
            case "survey":
            {
                var ship = _names.Ship(a!["ship"]);
                var body = _names.Body(a["body"]);
                return (ship, new GeoSurveyCommand(ship.Id, body.Id));
            }
            case "seatHead":
            {
                var colony = _names.Colony(a!["colony"]);
                var who = a["commander"];
                Entity person = who?.Type == JTokenType.String && who.Value<string>() == "first-available"
                    ? FirstAvailableHead(colony)
                    : _names.Commander(who);
                return (colony, new SeatIndustryHeadCommand(colony.Id, person.Id));
            }
            case "marketHead":
            {
                var colony = _names.Colony(a!["colony"]);
                var who = a["commander"];
                Entity person = who?.Type == JTokenType.String && who.Value<string>() == "first-available"
                    ? FirstAvailable(colony, "market head", (c, p) => MarketSeat.SeatRefusal(c, p, p.Id))
                    : _names.Commander(who);
                return (colony, new SeatMarketHeadCommand(colony.Id, person.Id));
            }
            case "stockRule":
            {
                var colony = _names.Colony(a!["colony"]);
                return (colony, new SetStockRuleCommand(colony.Id, _names.Item(a["item"]), a["min"]?.Value<long?>(), a["max"]?.Value<long?>()));
            }
            case "marketMin":
            {
                var colony = _names.Colony(a!["colony"]);
                string item = _names.Item(a["item"]);
                // The warehouse sends all four bounds, as the client's range slider does: the rule's other three stay.
                var rule = Pulsar4X.Logistics.StockRules.Get(colony, item);
                return (colony, new SetStockRangeCommand(colony.Id, item, a["units"]!.Value<long>(), rule?.Min, rule?.IndustryMax, rule?.Max));
            }
            case "hire":
            {
                var colony = _names.Colony(a!["colony"]);
                var role = Enum.Parse<Pulsar4X.Api.HireRole>(a["role"]?.Value<string>() ?? "Administrator", true);
                int post = a["post"] is JToken postToken ? _names.Colony(postToken).Id : -1;
                return (colony, new HireCandidateCommand(colony.Id, _names.Candidate(colony, a["candidate"]), role, post));
            }
            case "colonise":
            {
                var body = _names.Body(a != null ? a["body"] : step.Arg);
                return (_faction, new CreateColonyCommand(_faction.Id, body.Id));
            }
            case "raw":
                return Raw(step);
        }
        throw new ScriptFormatException("not a command verb");
    }

    (Entity, GameCommand) Refit(JObject a)
    {
        var colony = _names.Colony(a["colony"]);
        var ship = _names.Ship(a["ship"]);
        var view = _projector.ProjectEntity(colony, _faction.Id).GetView<IndustryView>()
            ?? throw new ScriptLookupException($"{NameOf(colony, _faction)} has no industry.", Array.Empty<string>());
        var lines = view.ProductionLines.Where(l => l.RefitShips.Any(s => s.EntityId == ship.Id)).ToList();
        if (a["line"] is JToken lineToken)
        {
            string lineName = lineToken.Value<string>()!;
            lines = new() { NameResolver.Match("shipyard line", lineName, view.ProductionLines.Select(l => (l.Name, l, $"{l.Name} ({l.Id})"))) };
        }
        if (lines.Count == 0)
            throw new ScriptLookupException($"No shipyard line at {NameOf(colony, _faction)} has {NameOf(ship, _faction)} in transfer range.",
                view.ProductionLines.Where(l => l.RefitShips.Count > 0).Select(l => $"{l.Name}: " + string.Join("/", l.RefitShips.Select(s => s.Name))).ToList());
        var line = lines[0];
        var shipView = line.RefitShips.FirstOrDefault(s => s.EntityId == ship.Id)
            ?? throw new ScriptLookupException($"{NameOf(ship, _faction)} is not in transfer range of {line.Name}.", line.RefitShips.Select(s => $"{s.Name} (#{s.EntityId})").ToList());
        string targetText = a["toDesign"]?.Value<string>() ?? throw new ScriptFormatException("refit needs 'toDesign'");
        var target = line.RefitTargets.FirstOrDefault(t => t.DesignId == targetText)
            ?? NameResolver.Match("refit target design", targetText, line.RefitTargets.Select(t => (t.Name, t, $"{t.Name} ({t.DesignId})")));
        var diff = RefitDesignDiff.Compute(target, shipView.Parts, line.RefitCargo);
        var missing = diff.Missing.SelectMany(m => Enumerable.Repeat(m.DesignId, Math.Max(0, m.Count))).ToList();
        return (colony, new QueueShipRefitCommand(colony.Id, line.Id, ship.Id, diff.RemoveInstanceIds, diff.MountInstanceIds,
            target.DesignId, missing.Count > 0 ? missing : null));
    }

    (Entity, GameCommand) Raw(ScriptStep step)
    {
        string typeName = step.Arg.Value<string>()!;
        var types = typeof(GameCommand).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(GameCommand).IsAssignableFrom(t)).ToList();
        var type = types.FirstOrDefault(t => t.Name == typeName)
            ?? types.FirstOrDefault(t => t.Name == typeName + "Command")
            ?? throw new ScriptLookupException($"No Api command type '{typeName}'.",
                types.Select(t => t.Name).Where(n => n.StartsWith(typeName[..Math.Min(4, typeName.Length)], StringComparison.OrdinalIgnoreCase)).OrderBy(n => n).ToList());
        var args = (step.Extra("args") as JObject)?.DeepClone() as JObject ?? new JObject();
        if (args["TargetEntityId"] == null)
            args["TargetEntityId"] = _faction.Id;
        var command = (GameCommand?)args.ToObject(type) ?? throw new ScriptFormatException($"could not read args as {type.Name}");
        if (!_game.GlobalManager.TryGetGlobalEntityById(command.TargetEntityId, out var commanded))
            throw new ScriptLookupException($"No entity with id {command.TargetEntityId}.", Array.Empty<string>());
        return (commanded, command);
    }

    /// <summary>The line named by <paramref name="lineToken"/>, else the accepting line with the best rate for the type.</summary>
    string Line(Entity colony, JToken? lineToken, Func<IndustryAbilityDB.ProductionLine, bool> accepts, string industryType, string designName)
    {
        if (!colony.TryGetDataBlob<IndustryAbilityDB>(out var industry))
            throw new ScriptLookupException($"{NameOf(colony, _faction)} has no industry.", Array.Empty<string>());
        var candidates = industry.ProductionLines.Where(kv => accepts(kv.Value)).ToList();
        if (lineToken != null)
        {
            string name = lineToken.Value<string>()!;
            if (industry.ProductionLines.ContainsKey(name))
                return name;
            return NameResolver.Match("production line", name, industry.ProductionLines.Select(kv => (kv.Value.Name, kv.Key, $"{kv.Value.Name} ({kv.Key})")));
        }
        if (candidates.Count == 0)
            throw new ScriptLookupException($"No production line at {NameOf(colony, _faction)} accepts {designName}.",
                industry.ProductionLines.Values.Select(l => l.Name).ToList());
        return candidates
            .OrderByDescending(kv => kv.Value.IndustryTypeRates.TryGetValue(industryType, out var r) ? r : 0)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .First().Key;
    }

    /// <summary>A lab of the faction: the one named by <paramref name="labToken"/> (a lab id, or a colony whose labs
    /// to use), else the lab with the shortest queue.</summary>
    Entity Lab(JToken? labToken)
    {
        var labs = AllWith<ResearcherDB>().Where(e => e.FactionOwnerID == _faction.Id).ToList();
        if (labToken?.Type == JTokenType.Integer && labs.FirstOrDefault(l => l.Id == labToken.Value<int>()) is { } byId)
            return byId;
        if (labToken != null)
        {
            var colony = _names.Colony(labToken);
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var planetId = colonyInfoDB.PlanetEntity.Id;
            labs = labs.Where(l => (l.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).LocationId is var loc && (loc == colony.Id || loc == planetId)).ToList();
        }
        if (labs.Count == 0)
            throw new ScriptLookupException("The faction has no research lab" + (labToken != null ? " there." : "."), Array.Empty<string>());
        return labs.OrderBy(l => (l.TryGetDataBlob<ResearcherDB>(out var lResearcherDB) ? lResearcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue.Count).ThenBy(l => l.Id).First();
    }

    /// <summary>The first faction person (by id) the seat would take: <see cref="IndustrySeat.SeatRefusal"/> is null.</summary>
    Entity FirstAvailable(Entity colony, string seat, Func<Entity, Entity, string?> refusal)
    {
        var people = AllWith<CommanderDB>().Where(p => p.FactionOwnerID == _faction.Id).OrderBy(p => p.Id).ToList();
        foreach (var person in people)
            if (refusal(colony, person) == null)
                return person;
        throw new ScriptLookupException($"Nobody can be seated as {seat} of {NameOf(colony, _faction)}.",
            people.Take(10).Select(p => $"{(p.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Name} (#{p.Id}): {refusal(colony, p)}").ToList());
    }

    Entity FirstAvailableHead(Entity colony)
    {
        var people = AllWith<CommanderDB>().Where(p => p.FactionOwnerID == _faction.Id).OrderBy(p => p.Id).ToList();
        foreach (var person in people)
            if (IndustrySeat.SeatRefusal(colony, person, person.Id) == null)
                return person;
        throw new ScriptLookupException($"Nobody can be seated as industry head of {NameOf(colony, _faction)}.",
            people.Take(10).Select(p => $"{(p.TryGetDataBlob<CommanderDB>(out var pCommanderDB) ? pCommanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Name} (#{p.Id}): {IndustrySeat.SeatRefusal(colony, p, p.Id)}").ToList());
    }

    void Days(ScriptStep step)
    {
        int days = step.Arg.Value<int>();
        string? until = step.Extra("until")?.Value<string>();
        string? waitEvent = until != null && until.StartsWith("event:", StringComparison.Ordinal) ? until[6..] : null;
        var start = _game.TimePulse.GameGlobalDateTime;
        int ran = 0;
        string? met = null;
        for (int day = 1; day <= days; day++)
        {
            if (!PlaythroughRunner.StepTo(_game, _faction, start.AddDays(day), _report))
                break;
            ran = day;
            _report.DaysStepped++;
            var seen = _events.Collect();
            _stuck.Observe(_game, _faction);
            if (until == "jobs-idle" && JobsIdle())
                met = "jobs idle";
            else if (waitEvent != null && seen.Contains(waitEvent, StringComparer.OrdinalIgnoreCase))
                met = "event " + waitEvent;
            if (met != null)
                break;
        }
        Record(step, null, null, $"stepped {ran}/{days} days" + (met != null ? $", until met: {met}" : until != null ? $", until not met: {until}" : ""));
    }

    bool JobsIdle() => !StuckJobTracker.Jobs(_game, _faction).Any();

    void Snapshot(ScriptStep step)
    {
        var snap = TakeSnapshot(step.Arg.Value<string>()!);
        _report.Snapshots.Add(snap);
        Record(step, null, null, $"{snap.Colonies.Count} colonies, {snap.Ships.Count} ships, {snap.Colonies.Sum(c => c.Jobs.Count)} jobs");
    }

    public SnapshotRecord TakeSnapshot(string name)
    {
        var colonies = Colonies(_game, _faction).OrderBy(c => c.Id).Select(c =>
        {
            var jobs = new List<SnapshotJob>();
            var missing = MissingInputs(_projector, c, _faction);
            if (c.TryGetDataBlob<IndustryAbilityDB>(out var industry))
                foreach (var line in industry.ProductionLines.Values)
                    foreach (var job in line.Jobs.ToList())
                        jobs.Add(new SnapshotJob(line.Name, job.ItemName(), job.Status.ToString(), job.NumberCompleted, job.NumberOrdered, job.ProductionPointsLeft, job.WaitReason, missing.GetValueOrDefault(job.JobID, "")));
            if (!c.TryGetDataBlob<ColonyInfoDB>(out var cColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            long pop = cColonyInfoDB.Population.Values.Sum();
            var stock = new Dictionary<string, long>();
            if (c.TryGetDataBlob<Pulsar4X.Logistics.ColonyStockRulesDB>(out var rules) && c.TryGetDataBlob<Pulsar4X.Storage.CargoStorageDB>(out var store))
                foreach (var id in rules.Rules.Keys)
                    if (Pulsar4X.Logistics.StockRules.Item(c, id) is { } item)
                        stock[id] = Pulsar4X.Storage.CargoMath.GetUnitsStoredByDesign(store, item, false);
            DateTime? nextPass = c.Manager != null
                && c.Manager.ManagerSubpulses.HotLoopProcessorsNextRun.TryGetValue(typeof(IndustryAbilityDB), out var at) ? at : null;
            var listings = c.TryGetDataBlob<Pulsar4X.Logistics.LogiBaseDB>(out var office)
                ? office.Listings.Where(p => !p.Value.Relocation).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList()
                : new List<string>();
            return new SnapshotColony(c.Id, NameOf(c, _faction), pop, jobs, stock, nextPass) { Listings = listings };
        }).ToList();
        var ships = AllWith<ShipInfoDB>().Where(s => s.FactionOwnerID == _faction.Id).OrderBy(s => s.Id)
            .Select(s => new SnapshotShip(s.Id, NameOf(s, _faction), s.GetSOIParentEntity() is { } at ? NameOf(at, _faction) : "",
                s.TryGetDataBlob<ActionQueueDB>(out var q) ? q.ActionList.ToArray().Select(o => o.Name).ToList() : new List<string>()))
            .ToList();
        var labs = AllWith<ResearcherDB>().Where(l => l.FactionOwnerID == _faction.Id).OrderBy(l => l.Id)
            .Select(l =>
            {
                if (!l.TryGetDataBlob<ResearcherDB>(out var r)) throw new KeyNotFoundException(nameof(ResearcherDB));
                var queue = r.TechQueue.ToList().ToList();
                string head = queue.Count > 0 && (_faction.TryGetDataBlob<FactionInfoDB>(out var factionFactionInfoDB) ? factionFactionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB))).Data.Techs.TryGetValue(queue[0], out var t) ? $"{t.ResearchProgress}/{t.ResearchCost}" : "";
                return new SnapshotLab(l.Id, r.LocationId, queue, (int)r.PointsPerDay.GetValue(), ResearchProcessor.ResearchPowerEfficiency(l, r), head);
            })
            .ToList();
        if (!_faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        decimal funds = factionInfoDB.Money.GetCurrentFunds();
        return new SnapshotRecord(name, _game.TimePulse.GameGlobalDateTime, funds, colonies, ships, labs);
    }

    void Save(ScriptStep step)
    {
        string path = step.Arg.Value<string>()!;
        if (!Path.IsPathRooted(path))
            path = Path.Combine(_outDir, path);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        Game.SaveToFile(_game, path);
        _report.Saves.Add(path);
        Record(step, null, null, "saved " + path);
    }

    IEnumerable<Entity> AllWith<T>() where T : Pulsar4X.Datablobs.BaseDataBlob
        => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<T>()).GroupBy(e => e.Id).Select(g => g.First());

    public static IEnumerable<Entity> Colonies(Game game, Entity faction)
        => game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            .Where(c => c.FactionOwnerID == faction.Id).GroupBy(e => e.Id).Select(g => g.First());

    /// <summary>Job id to "Name short N (have M), …" from the projected industry view, as the production pane shows it.</summary>
    internal static Dictionary<string, string> MissingInputs(GameProjector projector, Entity colony, Entity faction)
    {
        var view = projector.ProjectEntity(colony, faction.Id).GetView<IndustryView>();
        var result = new Dictionary<string, string>();
        if (view == null)
            return result;
        foreach (var job in view.ProductionLines.SelectMany(l => l.Jobs))
            if (job.MissingInputs.Count > 0)
                result[job.JobId] = string.Join(", ", job.MissingInputs.Select(m => $"{m.Name} short {m.Short} (have {m.InStock})"));
        return result;
    }

    internal static string NameOf(Entity entity, Entity faction)
        => entity.TryGetDataBlob<NameDB>(out var name) ? name.GetName(faction.Id) : "#" + entity.Id;
}
