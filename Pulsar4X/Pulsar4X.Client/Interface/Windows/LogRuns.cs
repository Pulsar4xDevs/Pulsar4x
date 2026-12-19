using System;
using System.Collections.Generic;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Folds a log into rows for display: a run of two or more entries in a row with the same group (shoot-downs, new
    /// contacts) becomes one collapsible row; every other entry is a row of its own. Entries keep their order: only
    /// neighbours are folded, and any other entry between two of a group starts a new run.
    /// </summary>
    public static class LogRuns
    {
        /// <summary>Entries <see cref="Start"/> to <see cref="Start"/> + <see cref="Count"/> - 1; <see cref="Group"/> is null for a single, unfolded entry.</summary>
        public readonly record struct Run(int Start, int Count, string? Group);

        /// <summary>The runs of <paramref name="entries"/> (already in time order), in order. <paramref name="groupOf"/> gives an entry's group, or null.</summary>
        public static List<Run> Split<T>(IReadOnlyList<T> entries, Func<T, string?> groupOf)
        {
            var runs = new List<Run>();
            int i = 0;
            while (i < entries.Count)
            {
                string? group = groupOf(entries[i]);
                int end = i + 1;
                if (group != null)
                {
                    while (end < entries.Count && groupOf(entries[end]) == group)
                        end++;
                }
                if (end - i >= 2)
                    runs.Add(new Run(i, end - i, group));
                else
                    runs.Add(new Run(i, 1, null));
                i = end;
            }
            return runs;
        }
    }
}
