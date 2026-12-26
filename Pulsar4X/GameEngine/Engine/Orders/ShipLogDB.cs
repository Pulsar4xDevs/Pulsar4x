using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Fleets;
using Pulsar4X.Galaxy;
using Pulsar4X.Logistics;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.People.Orders;
using Pulsar4X.Ships;
using Pulsar4X.Colonies;
using Pulsar4X.Technology;

namespace GameEngine.Engine.Orders;

/// <summary>
/// One line in a ship's log. Appended only. Names are written at the decision.
/// </summary>
public class ShipLogEntry
{
    public DateTime At { get; set; }
    public ShipLogKind Kind { get; set; }
    public int OtherEntityId { get; set; } = -1;
    public string Text { get; set; } = "";

    /// <summary>
    /// Written even when it repeats the last line (a colony's industry and market lines), and kept for less
    /// (<see cref="ShipLogRetention.RoutineMaxLines"/>). Not written when false; a line from an older save is not routine.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Routine { get; set; }

    /// <summary>
    /// A hit on this ship: the <see cref="Pulsar4X.Damage.DamageReplayRecord.Sequence"/> of its replay, when one was captured;
    /// -1 when none. The replay store is in memory only, so after a load or once the record is pushed out it may be gone.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    [System.ComponentModel.DefaultValue(-1L)]
    public long ReplaySequence { get; set; } = -1;

    /// <summary>
    /// Lines of one kind the log may fold together when they come one after another (a run of shoot-downs), or null.
    /// See <see cref="ShipCombatLog.ShotDownGroup"/>.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string? Group { get; set; }

    /// <summary>What the line is about, for the log filter: set by <see cref="ShipCombatLog"/>; Other for the rest.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public LogCategory Category { get; set; }
}

/// <summary>
/// The book for one ship, fleet, or colony, oldest line first. Kept to <see cref="DataRetentionSettings.ShipLog"/>:
/// the newest lines, younger than a limit, with routine lines held to a shorter limit (<see cref="ShipLogBook.Trim"/>).
/// </summary>
public class ShipLogDB : BaseDataBlob
{
    public List<ShipLogEntry> Entries { get; set; } = new();

    /// <summary>The day the age limit was last applied. Not saved: after a load it is applied again.</summary>
    [JsonIgnore]
    internal DateTime LastAgeTrimDay;

    /// <summary>
    /// Weapon bursts still being written into one line, by weapon and target (<see cref="ShipCombatLog.NoteFired"/>).
    /// Not saved: after a load the next shot starts a new line.
    /// </summary>
    [JsonIgnore]
    internal Dictionary<string, ShipLogBurst> Bursts = new();

    public override object Clone()
    {
        var copy = new ShipLogDB();
        foreach (var entry in Entries)
        {
            copy.Entries.Add(new ShipLogEntry
            {
                At = entry.At,
                Kind = entry.Kind,
                OtherEntityId = entry.OtherEntityId,
                Text = entry.Text,
                Routine = entry.Routine,
                ReplaySequence = entry.ReplaySequence,
                Group = entry.Group,
                Category = entry.Category,
            });
        }
        return copy;
    }
}

/// <summary>
/// Writes a line when a decision changes. A quiet wake does not come here.
/// The same text as the previous line is not written again.
/// </summary>
static class ShipLogBook
{
    public static void Append(Entity entity, DateTime at, ShipLogKind kind, string text, int otherId = -1, bool allowRepeat = false)
    {
        if (entity == null || string.IsNullOrWhiteSpace(text))
            return;

        var book = BookOf(entity);
        if (!allowRepeat && book.Entries.Count > 0 && book.Entries[^1].Text == text)
            return;

        Add(entity, book, new ShipLogEntry
        {
            At = at,
            Kind = kind,
            OtherEntityId = otherId,
            Text = text,
            Routine = allowRepeat,
        });
    }

    /// <summary>The entity's book, made when it has none.</summary>
    internal static ShipLogDB BookOf(Entity entity)
    {
        if (!entity.TryGetDataBlob<ShipLogDB>(out var book))
        {
            book = new ShipLogDB();
            entity.SetDataBlob(book);
        }
        return book;
    }

    /// <summary>Writes <paramref name="entry"/> as it is, even a repeat of the last line, and trims the book.</summary>
    internal static void Add(Entity entity, ShipLogDB book, ShipLogEntry entry)
    {
        book.Entries.Add(entry);
        Trim(book, entry.At, entity.Manager?.Game?.Settings?.Retention?.ShipLog);
    }

    static readonly ShipLogRetention DefaultLimits = new();

    /// <summary>
    /// Holds the book to <paramref name="limits"/> (the defaults when null): the oldest routine lines past
    /// <see cref="ShipLogRetention.RoutineMaxLines"/> and the oldest other lines past <see cref="ShipLogRetention.MaxLines"/> go;
    /// on the first call of each day, lines older than their age limit go too.
    /// </summary>
    internal static void Trim(ShipLogDB book, DateTime now, ShipLogRetention? limits)
    {
        limits ??= DefaultLimits;
        book.Entries ??= new List<ShipLogEntry>();
        TrimCount(book.Entries, true, limits.RoutineMaxLines);
        TrimCount(book.Entries, false, limits.MaxLines);

        if (book.LastAgeTrimDay == now.Date)
            return;
        book.LastAgeTrimDay = now.Date;
        book.Entries.RemoveAll(e => e == null || TooOld(e, now, e.Routine ? limits.RoutineMaxAgeDays : limits.MaxAgeDays));
    }

    static bool TooOld(ShipLogEntry entry, DateTime now, int maxAgeDays)
        => maxAgeDays > 0 && (now - entry.At).TotalDays > maxAgeDays;

    /// <summary>Removes the oldest lines of one group (routine or not) past <paramref name="max"/>. 0 is no limit.</summary>
    static void TrimCount(List<ShipLogEntry> entries, bool routine, int max)
    {
        if (max <= 0)
            return;
        int count = 0;
        foreach (var entry in entries)
        {
            if (entry != null && entry.Routine == routine)
                count++;
        }
        int over = count - max;
        for (int i = 0; i < entries.Count && over > 0;)
        {
            if (entries[i] != null && entries[i].Routine == routine)
            {
                entries.RemoveAt(i);
                over--;
            }
            else
                i++;
        }
    }

    /// <summary>After a load: every book is held to the game's limits (a save from before kept every line).</summary>
    internal static void AfterLoad(Game game)
    {
        var limits = game.Settings.Retention?.ShipLog;
        var now = game.TimePulse.GameGlobalDateTime;
        foreach (var manager in game.GlobalManagerDictionary.Values)
        {
            foreach (var entity in manager.GetAllEntitiesWithDataBlob<ShipLogDB>())
            {
                if (entity.TryGetDataBlob<ShipLogDB>(out var book))
                    Trim(book, now, limits);
            }
        }
    }

    /// <summary>
    /// The colony's industry head queued a feeder job for another job, e.g.
    /// "Industry (Lee) queued 40 Plastic for Hull Section." Every chained job gets its own line, even a repeat of the last.
    /// </summary>
    public static void NoteIndustryQueued(Entity colony, string headName, long amount, string item, string forItem)
        => Append(colony, colony.StarSysDateTime, ShipLogKind.Own,
            $"Industry ({headName}) queued {amount} {item} for {forItem}.", allowRepeat: true);

    /// <summary>A job was queued on a colony line, by the player or a plan: "Industry: queued 5 Gizmo on Factory."</summary>
    public static void NoteIndustryJob(Entity colony, long amount, string item, string line, bool repeat)
        => Append(colony, colony.StarSysDateTime, ShipLogKind.Action,
            $"Industry: queued {amount} {item} on {line}{IndustryRepeatNote(repeat)}.", allowRepeat: true);

    /// <summary>" (repeating)" for a repeat job; empty for a one-shot job.</summary>
    internal static string IndustryRepeatNote(bool repeat)
        => repeat ? " (repeating)" : "";

    /// <summary>
    /// A job on a colony line was cancelled, moved or edited: "Industry: cancelled Gizmo on Factory." Each is its own
    /// line, even a repeat of the last.
    /// </summary>
    public static void NoteIndustryChange(Entity colony, string what)
        => Append(colony, colony.StarSysDateTime, ShipLogKind.Action, "Industry: " + what + ".", allowRepeat: true);

    /// <summary>The colony's market changed its book on its own: "Market: dropped Iron to free a slot for Steel."</summary>
    public static void NoteMarketChange(Entity colony, string what)
        => Append(colony, colony.StarSysDateTime, ShipLogKind.Action, "Market: " + what + ".", allowRepeat: true);

    /// <summary>A wait shorter than this (one default time step) is not a window worth a line.</summary>
    internal static readonly TimeSpan WindowWaitMinimum = TimeSpan.FromHours(1);

    /// <summary>
    /// A movement order planned its departure for later: "Waiting for manoeuvre window at 2050-01-03 22:58:23".
    /// Called once, where the order fixes its departure (match orbit, moon or planet transfer, low-thrust leg).
    /// The date is the engine's movement format (<see cref="MovePlanner.FormatArrival"/>), as in the order details.
    /// </summary>
    public static void NoteWaitingForWindow(Entity entity, DateTime now, DateTime windowAt)
    {
        if (entity == null || windowAt - now < WindowWaitMinimum)
            return;
        Append(entity, now, ShipLogKind.Action, "Waiting for manoeuvre window at " + MovePlanner.FormatArrival(windowAt));
    }

    public static void NoteOrdered(Entity entity, Goal goal, DateTime at)
        => Append(entity, at, ShipLogKind.Own, "Ordered: " + Phrase(entity, goal) + ".");

    public static void NoteRoute(Entity entity, Goal goal, IReadOnlyList<EntityAction> actions, DateTime at)
    {
        if (entity.HasDataBlob<FleetDB>())
            return;
        // A standing colony job replans on every wake that changes a listing or a job. The
        // order line already named it once. Writing it again each pass alternates with the
        // listing lines, so the "same as the last line" check never catches it.
        if (IsStandingColonyJob(goal))
            return;
        Append(entity, at, ShipLogKind.Own, RouteSentence(entity, goal, actions));
    }

    /// <summary>One action, on a ship or a colony. A fleet does not list these.</summary>
    public static void NoteQueued(EntityAction action)
    {
        if (action?.EntityCommanding == null)
            return;
        var entity = action.EntityCommanding;
        if (entity.HasDataBlob<FleetDB>())
            return;
        // A posting has its own sentence, written when the chair actually changes.
        if (action is AssignAdministratorOrder or UnassignAdministratorOrder
            or AssignScientistOrder or UnassignScientistOrder)
            return;
        // A job order writes its own line when it runs ("Industry: queued 5 Gizmo on Factory."), with the
        // item and line. The generic "Industry: NewJob." read badly beside the head's lines.
        if (action is Pulsar4X.Industry.IndustryOrder2)
            return;
        // A listing is the market book changing, not something the colony did. It is only
        // queued when the numbers moved, which for a producing colony is every few days, and
        // the line has no cargo name at queue time, so every one reads the same.
        if (action is PostMarketListingAction)
            return;
        if (!entity.HasDataBlob<ShipInfoDB>() && !entity.HasDataBlob<ColonyInfoDB>())
            return;

        DateTime at = action.CreatedDate != default
            ? action.CreatedDate
            : entity.StarSysDateTime;
        Append(entity, at, ShipLogKind.Action, ActionText(action));
    }

    /// <summary>
    /// One failed action, on a ship or a colony. A fleet does not list these.
    /// The reason is the one the order already shows.
    /// </summary>
    public static void NoteFailed(EntityAction action)
    {
        if (action?.EntityCommanding == null)
            return;
        var entity = action.EntityCommanding;
        if (entity.HasDataBlob<FleetDB>())
            return;
        if (action is AssignAdministratorOrder or UnassignAdministratorOrder
            or AssignScientistOrder or UnassignScientistOrder)
            return;
        if (!entity.HasDataBlob<ShipInfoDB>() && !entity.HasDataBlob<ColonyInfoDB>())
            return;

        string name = (action.Name ?? "").Trim();
        if (name.Length == 0)
            name = "Action";
        string reason = (action.FailureMessage ?? "").Trim();
        string text = reason.Length == 0 ? name + " failed" : name + " — " + reason;
        DateTime at = entity.Manager != null ? entity.StarSysDateTime : action.CreatedDate;
        Append(entity, at, ShipLogKind.Action, EndSentence(text));
    }

    /// <summary>A commander sat this chair. <paramref name="post"/> is "command", "the post", or "the lab".</summary>
    public static void NoteTookPost(Entity entity, Entity officer, DateTime at, string post)
        => Append(entity, at, ShipLogKind.Own, OfficerLabel(officer) + " took " + post + ".");

    /// <summary>A commander left this chair.</summary>
    public static void NoteLeftPost(Entity entity, Entity officer, DateTime at, string post)
        => Append(entity, at, ShipLogKind.Own, OfficerLabel(officer) + " left " + post + ".");

    /// <summary>
    /// The colony or ship a lab sits on. The lab entity itself has no log tab.
    /// </summary>
    public static Entity? LabBook(Entity lab)
    {
        if (lab == null)
            return null;
        if (lab.HasDataBlob<ColonyInfoDB>() || lab.HasDataBlob<ShipInfoDB>())
            return lab;
        if (lab.TryGetDataBlob<ResearcherDB>(out var research)
            && research.LocationId >= 0
            && lab.Manager != null
            && lab.Manager.TryGetGlobalEntityById(research.LocationId, out var place)
            && (place.HasDataBlob<ColonyInfoDB>() || place.HasDataBlob<ShipInfoDB>()))
            return place;
        return null;
    }

    static string OfficerLabel(Entity officer)
    {
        if (officer == null)
            return "An officer";

        string name = officer.GetName(officer.FactionOwnerID);
        if (name == "Unknown")
            name = "";
        officer.TryGetDataBlob<CommanderDB>(out var commander);
        if (commander != null && !string.IsNullOrWhiteSpace(commander.Name))
            name = commander.Name;
        if (name.Length == 0)
            return "An officer";

        if (commander != null
            && commander.Type == CommanderTypes.Navy
            && officer.Manager?.Game is Game game
            && game.Themes != null
            && game.Themes.TryGetValue(game.Settings.CurrentTheme, out var theme)
            && theme.NavyRanks != null
            && theme.NavyRanks.TryGetValue(commander.Rank, out var title)
            && !string.IsNullOrWhiteSpace(title))
            return title + " " + name;

        return name;
    }

    static bool IsStandingColonyJob(Goal goal)
        => goal.Type is GoalType.OfferStock or GoalType.RunMarket or GoalType.RunIndustry;

    public static void NoteOutcome(Entity entity, Goal goal, DateTime at)
    {
        string result = Outcome(entity, goal);
        Append(entity, at, ShipLogKind.Own, result);

        if (goal.IssuerEntityId < 0 || entity.Manager == null)
            return;
        if (!entity.Manager.TryGetGlobalEntityById(goal.IssuerEntityId, out var parent))
            return;

        string child = entity.GetName(entity.FactionOwnerID);
        Append(parent, at, ShipLogKind.From, "From " + child + " — " + result, entity.Id);
    }

    public static string Phrase(Entity entity, Goal goal)
    {
        string name = goal.Name?.Trim() ?? "";
        bool raw = name.Length == 0 || name == goal.Type.ToString();
        if (!raw)
            return name;

        string target = TargetName(entity, goal.TargetEntityID);
        return goal.Type switch
        {
            GoalType.MoveTo => target.Length > 0 ? "Move to " + target : "Move",
            GoalType.ServeyBodies => target.Length > 0 ? "Survey " + target : "Survey",
            GoalType.ScanAnomalies => target.Length > 0 ? "Survey " + target : "Grav survey",
            GoalType.SurveySystem => "Survey the system",
            GoalType.SurveyStanding => "Survey",
            GoalType.Mine or GoalType.MineAsteroids or GoalType.MineStanding
                => target.Length > 0 ? "Mine " + target : "Mine",
            GoalType.RefuelAt or GoalType.BuyFuel => target.Length > 0 ? "Refuel at " + target : "Refuel",
            GoalType.Colonise => target.Length > 0 ? "Colonise " + target : "Colonise",
            GoalType.Trade => "Trade",
            GoalType.Freighter => "Haul",
            GoalType.Passengers or GoalType.FleetPassengers => "Passengers",
            GoalType.RunIndustry => "Refine",
            GoalType.OfferStock => "Offer stock",
            GoalType.RunMarket => "Run the market",
            GoalType.MoveGoods or GoalType.FleetMoveGoods => "Move goods",
            GoalType.FleetBootstrap => target.Length > 0 ? "Bootstrap " + target : "Bootstrap",
            GoalType.BootstrapColony => target.Length > 0 ? "Bootstrap " + target : "Bootstrap colony",
            _ => name.Length > 0 ? name : goal.Type.ToString(),
        };
    }

    static string RouteSentence(Entity entity, Goal goal, IReadOnlyList<EntityAction> actions)
    {
        int targetId = goal.TargetEntityID >= 0 ? goal.TargetEntityID : FirstMoveTarget(actions);
        string target = TargetName(entity, targetId);
        return goal.Type switch
        {
            GoalType.MoveTo => target.Length > 0 ? "Moving to " + target + "." : "Moving.",
            GoalType.Mine or GoalType.MineAsteroids or GoalType.MineStanding
                => target.Length > 0 ? "Mining " + target + "." : "Mining.",
            GoalType.RefuelAt or GoalType.BuyFuel
                => target.Length > 0 ? "Refuel at " + target + "." : "Refuel.",
            GoalType.ServeyBodies or GoalType.ScanAnomalies or GoalType.SurveySystem or GoalType.SurveyStanding
                => target.Length > 0 ? "Moving to " + target + "." : "Surveying.",
            _ => Phrase(entity, goal) + ".",
        };
    }

    static int FirstMoveTarget(IReadOnlyList<EntityAction> actions)
    {
        if (actions == null)
            return -1;
        foreach (var action in actions)
        {
            if (action is WarpMoveAction warp && warp.TargetEntityGuid >= 0)
                return warp.TargetEntityGuid;
        }
        return -1;
    }

    static string Outcome(Entity entity, Goal goal)
    {
        if (goal.PlayerCancelled)
            return "Cancelled.";

        string target = TargetName(entity, goal.TargetEntityID);
        if (goal.Status == GoalStatus.Failed)
        {
            string lead;
            if (!IsReach(goal.Message))
                lead = "Could not finish.";
            else if (TargetIsAsteroid(entity, goal.TargetEntityID))
                lead = "Could not reach the asteroid.";
            else
                lead = target.Length > 0 ? "Could not reach " + target + "." : "Could not reach the target.";

            string why = PlayerReason(goal.Message);
            if (why.Length == 0)
                return lead;
            // One reason stays on the lead line. Several reasons each take a line.
            return why.Contains('\n') ? lead + "\n" + why : lead + " " + why;
        }

        return goal.Type switch
        {
            GoalType.ServeyBodies when Pulsar4X.GeoSurveys.ServeyBodyPlanner.SaysSkipped(goal)
                => "Survey finished. " + EndSentence(goal.Message),
            GoalType.ServeyBodies or GoalType.SurveySystem or GoalType.SurveyStanding or GoalType.ScanAnomalies
                => target.Length > 0 ? target + " surveyed." : "Surveyed.",
            GoalType.Mine or GoalType.MineAsteroids or GoalType.MineStanding
                => target.Length > 0 ? target + " mined." : "Mined.",
            GoalType.MoveTo => Arrived(target, goal.Message),
            GoalType.RefuelAt or GoalType.BuyFuel
                => target.Length > 0 ? "Refuelled at " + target + "." : "Refuelled.",
            _ => Phrase(entity, goal) + ".",
        };
    }

    static string Arrived(string target, string? message)
    {
        string lead = target.Length > 0 ? "Arrived at " + target + "." : "Arrived.";
        if (string.IsNullOrEmpty(message) || !message.StartsWith("Elliptical orbit"))
            return lead;
        string rest = message.Trim();
        if (!rest.EndsWith('.'))
            rest += ".";
        return lead + " " + rest;
    }

    static readonly string[] InternalReasons =
    {
        "no path",
        "fleet only",
        "ship only",
        "non supported entity",
        "unknown fail",
        "a move action failed",
        "a survey action failed",
        "a mining action failed",
        "a fuel buy failed",
        "a refuel action failed",
        "an action failed",
        "invalid target",
        "not a valid target",
        "we have no subordinates to manage",
        "no subordinates can move",
        "no action queue",
        "no geo-survey capability",
        "no grav-survey capability",
    };

    static bool IsReach(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return false;
        return message.Contains("path", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Target not found", StringComparison.Ordinal)
            || message.Contains("move", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Δv", StringComparison.OrdinalIgnoreCase)
            || message.Contains("warp", StringComparison.OrdinalIgnoreCase)
            || message.Contains("power", StringComparison.OrdinalIgnoreCase)
            || message.Contains("reach", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The player-facing reason, capitalised and ended. An internal planner token is left off.
    /// </summary>
    static string PlayerReason(string? message)
    {
        if (string.IsNullOrWhiteSpace(message) || IsInternal(message))
            return "";
        string text = EndSentence(message.Trim());
        if (text.Length == 0 || IsInternal(text))
            return "";
        if (char.IsLower(text[0]))
            text = char.ToUpperInvariant(text[0]) + text.Substring(1);
        return text;
    }

    static bool IsInternal(string message)
    {
        string text = message.Trim();
        if (text.EndsWith('.'))
            text = text.Substring(0, text.Length - 1).Trim();
        if (text.StartsWith("no planner", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var token in InternalReasons)
        {
            if (text.Equals(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool TargetIsAsteroid(Entity entity, int id)
    {
        if (id < 0 || entity.Manager == null)
            return false;
        if (!entity.Manager.TryGetGlobalEntityById(id, out var body))
            return false;
        return body.TryGetDataBlob<SystemBodyInfoDB>(out var info)
            && info.BodyType == BodyType.Asteroid;
    }

    static string TargetName(Entity entity, int id)
    {
        if (id < 0 || entity.Manager == null)
            return "";
        if (!entity.Manager.TryGetGlobalEntityById(id, out var target))
            return "";
        string name = target.GetName(entity.FactionOwnerID);
        return name == "Unknown" ? "" : name;
    }

    static string ActionText(EntityAction action)
    {
        string name = (action.Name ?? "").Trim();
        if (name.Length == 0)
            name = "Action";

        string detail = (action.Details ?? "").Trim();

        if (name == "Add To Construction Queue" && detail.StartsWith("Install ", StringComparison.Ordinal))
            return EndSentence(detail);
        if (action is LoadGoodsAction or UnloadGoodsAction or MountFromHoldAction or WaitOrder)
            return EndSentence(detail);
        if (detail.Length == 0
            || detail.Equals(name, StringComparison.OrdinalIgnoreCase)
            || detail == "Instant"
            || IsStatus(detail))
            return EndSentence(name);
        return EndSentence(name + " — " + detail);
    }

    static bool IsStatus(string detail)
        => detail.StartsWith("Waiting", StringComparison.Ordinal)
            || detail.StartsWith("Charging", StringComparison.Ordinal)
            || detail.StartsWith("Warping", StringComparison.Ordinal)
            || detail.StartsWith("Arriving", StringComparison.Ordinal)
            || detail.StartsWith("Circularis", StringComparison.Ordinal)
            || detail.EndsWith("%", StringComparison.Ordinal);

    static string EndSentence(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return "";
        return text.EndsWith('.') ? text : text + ".";
    }
}
