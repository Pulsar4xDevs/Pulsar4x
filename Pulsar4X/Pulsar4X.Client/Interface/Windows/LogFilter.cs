using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The filters of a log view (the game log, a ship's Log tab): categories to hide, a text search and, for the game log,
    /// one entity to show. Filters only hide entries; what is left keeps its order. Fold the result with
    /// <see cref="LogRuns.Split"/> afterwards, so a run split only by hidden entries folds into one row.
    /// One instance per view; both are kept in <see cref="GameSettings"/>, so the hidden categories and the search survive a
    /// restart. The entity is not saved (an older settings file that has one still loads; it is ignored).
    /// </summary>
    public sealed class LogFilter
    {
        /// <summary>Every category, in the order the checkboxes show them.</summary>
        public static readonly LogCategory[] Categories =
        {
            LogCategory.Detections,
            LogCategory.PointDefence,
            LogCategory.WeaponsFire,
            LogCategory.Incoming,
            LogCategory.Outgoing,
            LogCategory.Other,
        };

        public readonly HashSet<LogCategory> Hidden = new();

        /// <summary>Text an entry must contain (any case); empty for none.</summary>
        public string Search = "";

        /// <summary>The only entity name to show (the game log's Entity column); null for all. Kept only while the client runs.</summary>
        [JsonIgnore]
        public string? Entity;

        /// <summary>True when any filter hides something.</summary>
        [JsonIgnore]
        public bool IsActive => Hidden.Count > 0 || Search.Trim().Length > 0 || Entity != null;

        public void Clear()
        {
            Hidden.Clear();
            Search = "";
            Entity = null;
        }

        public bool Shows(LogCategory category, string text, string? entity)
        {
            if (Hidden.Contains(category))
                return false;
            if (Entity != null && entity != Entity)
                return false;
            string search = Search.Trim();
            return search.Length == 0 || text.Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The entries of <paramref name="entries"/> this filter shows, in the same order. An entry
        /// <paramref name="forceShow"/> picks (the row behind a pause reason) is kept even when the filter would hide it.
        /// </summary>
        public List<T> Apply<T>(IReadOnlyList<T> entries, Func<T, LogCategory> categoryOf, Func<T, string> textOf, Func<T, string?> entityOf,
            Func<T, bool>? forceShow = null)
        {
            var shown = new List<T>(entries.Count);
            foreach (var e in entries)
            {
                if (Shows(categoryOf(e), textOf(e), entityOf(e)) || (forceShow != null && forceShow(e)))
                    shown.Add(e);
            }
            return shown;
        }

        /// <summary>
        /// The game log's filter on its events, as <paramref name="viewerFactionId"/> sees them: the category from
        /// <see cref="CategoryOf"/>, the search on type, entity and message.
        /// </summary>
        public List<LogEvent> Apply(IReadOnlyList<LogEvent> events, int viewerFactionId, Func<LogEvent, bool>? forceShow = null)
            => Apply(events, e => CategoryOf(e, viewerFactionId), TextOf, e => e.EntityName, forceShow);

        /// <summary>True when this filter shows the game-log event <paramref name="e"/>.</summary>
        public bool Shows(LogEvent e, int viewerFactionId) => Shows(CategoryOf(e, viewerFactionId), TextOf(e), e.EntityName);

        static string TextOf(LogEvent e) => e.EventType + " " + e.EntityName + " " + GameLogWindow.DisplayMessage(e);

        /// <summary>A ship's-log filter on its lines: the line's own category, the search on its text. There is no entity filter.</summary>
        public List<ShipLogLine> Apply(IReadOnlyList<ShipLogLine> lines)
            => Apply(lines, l => l.Category, l => l.Text, _ => null);

        /// <summary>
        /// The category of a game-log event, as <paramref name="viewerFactionId"/> sees it. The engine's weapon events share
        /// types (TargetHit, TargetMissed, TargetDestroyed): point defence is told apart by how its message opens; a miss is
        /// Weapons fire, whoever fired. A hit or kill (gun, beam, missile or orbital strike) goes by who owns the target, then
        /// by who fired: Incoming when the viewer owns the target (friendly fire, and a strike whose attacker is unknown,
        /// included), else Outgoing when the viewer fired it, else Incoming (an event with no target owner, from an older
        /// save: the viewer only gets it as the firer or the side shot at).
        /// </summary>
        public static LogCategory CategoryOf(LogEvent e, int viewerFactionId)
        {
            switch (e.EventType)
            {
                case "ContactGained":
                case "TrackedContactAlert":
                case "ContactTrackLost":
                case "DoomAsteroidDetected":
                case "BeingPainted":
                case "SensorScanCompleted":
                    return LogCategory.Detections;
                case "MissileShotDown":
                    return LogCategory.PointDefence;
                case "TargetHit":
                case "TargetMissed":
                case "TargetDestroyed":
                    if (e.Message.StartsWith("Point defence", StringComparison.Ordinal))
                        return LogCategory.PointDefence;
                    if (e.EventType == "TargetMissed")
                        return LogCategory.WeaponsFire;
                    if (e.TargetFactionId == viewerFactionId)
                        return LogCategory.Incoming;
                    return e.FactionId == viewerFactionId ? LogCategory.Outgoing : LogCategory.Incoming;
                case "ShipDestroyed":
                case "CrewLosses":
                    // Our own losses: the engine sends these to the faction that lost the ship or the officer.
                    return LogCategory.Incoming;
                default:
                    return LogCategory.Other;
            }
        }

        /// <summary>The checkbox label of a category.</summary>
        public static string Label(LogCategory category) => category switch
        {
            LogCategory.Detections => "Detections",
            LogCategory.PointDefence => "Point defence",
            LogCategory.WeaponsFire => "Weapons fire",
            LogCategory.Incoming => "Incoming",
            LogCategory.Outgoing => "Outgoing",
            _ => "Other",
        };

        /// <summary>The checkbox tooltip of a category.</summary>
        public static string Tooltip(LogCategory category) => category switch
        {
            LogCategory.Detections => "New contacts and detections.",
            LogCategory.PointDefence => "Our point defence and interceptors against missiles.",
            LogCategory.WeaponsFire => "Shots fired and missed: gun bursts, missile launches, and misses either way.",
            LogCategory.Incoming => "Hits on our ships and colonies, whoever fired: hits, kills and losses.",
            LogCategory.Outgoing => "What our weapons hit on others: gun and missile hits and kills, and missile reports.",
            _ => "Everything that is not combat.",
        };
    }
}
