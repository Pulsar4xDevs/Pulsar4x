using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Turns the move planner's "Mode: reason" lines into one sentence for an order result. Planner logic is
    /// untouched; this only rewords what it hands back (e.g. "Can't reach Mars: no warp drive.").
    /// </summary>
    public static class MoveRefusalText
    {
        static readonly string[] Modes = { "AlreadyThere", "NewtonianTransfer", "Warp" };

        public static string Readable(string? raw, string? targetName)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "Order refused.";
            var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var parsed = new List<(string Mode, string Reason)>();
            foreach (var line in lines)
            {
                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0 || !Modes.Contains(line[..colon]))
                    return raw; // not a planner dump: leave it as it is
                parsed.Add((line[..colon], line[(colon + 2)..]));
            }

            // "Not there yet" is not what stops the trip, and a Newtonian reason ending in "; warp" means it
            // hands this trip to warp, so the warp reason is the one that blocks.
            var blocking = parsed
                .Where(p => p.Mode != "AlreadyThere")
                .Where(p => !(p.Mode == "NewtonianTransfer" && p.Reason.EndsWith("; warp", StringComparison.Ordinal)))
                .Select(p => p.Reason)
                .Distinct()
                .ToList();
            if (blocking.Count == 0)
                blocking = parsed.Select(p => p.Reason).Distinct().ToList();

            string where = string.IsNullOrWhiteSpace(targetName) ? "the destination" : targetName;
            return $"Can't reach {where}: {string.Join("; ", blocking)}.";
        }
    }
}
