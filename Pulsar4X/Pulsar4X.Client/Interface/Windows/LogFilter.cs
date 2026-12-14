using System;
using System.Collections.Generic;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The filters of a log view (the game log, a ship's Log tab): categories to hide, a text search and, for the game log,
    /// one entity to show. Filters only hide entries; what is left keeps its order. Fold the result with
    /// <see cref="LogRuns.Split"/> afterwards, so a run split only by hidden entries folds into one row.
    /// One instance per view lives for the session.
    /// </summary>
    public sealed class LogFilter
    {
        /// <summary>Every category, in the order the checkboxes show them.</summary>
        public static readonly LogCategory[] Categories =
        {
            LogCategory.Detections,
            LogCategory.PointDefence,
            LogCategory.WeaponsFire,
            LogCategory.Hits,
            LogCategory.Missiles,
            LogCategory.Other,
        };

        public readonly HashSet<LogCategory> Hidden = new();

        /// <summary>Text an entry must contain (any case); empty for none.</summary>
        public string Search = "";

        /// <summary>The only entity name to show (the game log's Entity column); null for all.</summary>
        public string? Entity;

        /// <summary>True when any filter hides something.</summary>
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

        /// <summary>The entries of <paramref name="entries"/> this filter shows, in the same order.</summary>
        public List<T> Apply<T>(IReadOnlyList<T> entries, Func<T, LogCategory> categoryOf, Func<T, string> textOf, Func<T, string?> entityOf)
        {
            var shown = new List<T>(entries.Count);
            foreach (var e in entries)
            {
                if (Shows(categoryOf(e), textOf(e), entityOf(e)))
                    shown.Add(e);
            }
            return shown;
        }

        /// <summary>The game log's filter on its events: the category from <see cref="CategoryOf"/>, the search on type, entity and message.</summary>
        public List<LogEvent> Apply(IReadOnlyList<LogEvent> events)
            => Apply(events, CategoryOf, e => e.EventType + " " + e.EntityName + " " + e.Message, e => e.EntityName);

        /// <summary>A ship's-log filter on its lines: the line's own category, the search on its text. There is no entity filter.</summary>
        public List<ShipLogLine> Apply(IReadOnlyList<ShipLogLine> lines)
            => Apply(lines, l => l.Category, l => l.Text, _ => null);

        /// <summary>
        /// The category of a game-log event. The engine's weapon events share types (TargetHit, TargetMissed,
        /// TargetDestroyed), so point defence and missile impacts are told apart by how their message opens.
        /// </summary>
        public static LogCategory CategoryOf(LogEvent e)
        {
            switch (e.EventType)
            {
                case "ContactGained":
                case "DoomAsteroidDetected":
                    return LogCategory.Detections;
                case "MissileShotDown":
                    return LogCategory.PointDefence;
                case "TargetHit":
                case "TargetMissed":
                case "TargetDestroyed":
                    if (e.Message.StartsWith("Point defence", StringComparison.Ordinal))
                        return LogCategory.PointDefence;
                    if (e.Message.StartsWith("Missile ", StringComparison.Ordinal))
                        return LogCategory.Missiles;
                    // A miss is a shot that did nothing; a hit or a kill is damage.
                    return e.EventType == "TargetMissed" ? LogCategory.WeaponsFire : LogCategory.Hits;
                case "ShipDestroyed":
                case "CrewLosses":
                    return LogCategory.Hits;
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
            LogCategory.Hits => "Hits and damage",
            LogCategory.Missiles => "Missiles",
            _ => "Other",
        };
    }
}
