using System;

namespace Pulsar4X.Weapons
{
    /// <summary>The order automatic fire (point defence mounts, interceptor launchers) takes its targets in.</summary>
    public enum TargetingPriority
    {
        /// <summary>Most urgent first: soonest detonation, else soonest arrival at its target.</summary>
        Threat,
        /// <summary>Heaviest first (a salvo counts all its missiles).</summary>
        Largest,
        Smallest,
        /// <summary>Fastest relative to the shooter first.</summary>
        Fastest,
        Closest,
        Furthest,
    }

    /// <summary>What a <see cref="TargetingPriority"/> compares, for one target.</summary>
    /// <param name="Urgency_s">Seconds until it detonates or arrives; infinity when it does not close.</param>
    /// <param name="Mass_kg">Its mass, every missile of a salvo together.</param>
    /// <param name="Speed_ms">Its speed relative to the shooter.</param>
    /// <param name="Distance_m">Its distance from the shooter.</param>
    public readonly record struct TargetPriorityKey(int EntityId, double Urgency_s, double Mass_kg, double Speed_ms, double Distance_m);

    public static class TargetPriorityRules
    {
        /// <summary>
        /// Orders two targets by <paramref name="priority"/>: its own measure first, then the most urgent, then the lowest
        /// entity id, so the order is always the same for the same targets.
        /// </summary>
        public static int Compare(TargetingPriority priority, TargetPriorityKey a, TargetPriorityKey b)
        {
            int c = priority switch
            {
                TargetingPriority.Largest => b.Mass_kg.CompareTo(a.Mass_kg),
                TargetingPriority.Smallest => a.Mass_kg.CompareTo(b.Mass_kg),
                TargetingPriority.Fastest => b.Speed_ms.CompareTo(a.Speed_ms),
                TargetingPriority.Closest => a.Distance_m.CompareTo(b.Distance_m),
                TargetingPriority.Furthest => b.Distance_m.CompareTo(a.Distance_m),
                _ => 0,
            };
            if (c == 0)
                c = a.Urgency_s.CompareTo(b.Urgency_s);
            return c != 0 ? c : a.EntityId.CompareTo(b.EntityId);
        }
    }
}
