using System;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Industry;

/// <summary>
/// Repeat-job efficiency (industry progression plan v2 item 7). A production line that keeps finishing batches of the same
/// recipe gets faster at it: each finished batch (a job order met, or one round of a repeat job) adds
/// <see cref="StepPerBatch"/> to that recipe's throughput on that line, up to <see cref="Cap"/>. The line remembers one recipe:
/// finishing a batch of another recipe retools it (the count starts again at one), and each daily pass in which the line does no
/// work at all takes one batch off the count. The bonus is more job points per line point at the same energy per job point, so a
/// practised line makes more in a day without drawing more per kilogram.
/// </summary>
public static class RepeatEfficiency
{
    /// <summary>Throughput added per finished batch of the same recipe.</summary>
    public const double StepPerBatch = 0.025;

    /// <summary>The most a line can gain: +25 % (ten batches in a row).</summary>
    public const double Cap = 0.25;

    /// <summary>Batches it takes to reach <see cref="Cap"/>.</summary>
    public const int MaxBatches = 10;

    /// <summary>The line's current bonus on its practised recipe, 0 to <see cref="Cap"/>.</summary>
    public static double Bonus(IndustryAbilityDB.ProductionLine line)
        => line.RepeatItemId == null ? 0 : Math.Min(Cap, StepPerBatch * Math.Max(0, line.RepeatBatches));

    /// <summary>Job points per line point from practice: 1 + <see cref="Bonus"/> on the practised recipe, 1 on any other.</summary>
    public static double Factor(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        => line.RepeatItemId != null && line.RepeatItemId == design.UniqueID ? 1 + Bonus(line) : 1;

    /// <summary>A batch of <paramref name="itemId"/> finished on the line: one more in a row, or retooled to it.</summary>
    internal static void BatchDone(IndustryAbilityDB.ProductionLine line, string itemId)
    {
        if (line.RepeatItemId != itemId)
        {
            line.RepeatItemId = itemId;
            line.RepeatBatches = 0;
        }
        line.RepeatBatches = Math.Min(MaxBatches, line.RepeatBatches + 1);
    }

    /// <summary>A daily pass with no work on the line: one batch of practice lost; at none the line forgets its recipe.</summary>
    internal static void Idle(IndustryAbilityDB.ProductionLine line)
    {
        if (line.RepeatItemId == null)
            return;
        line.RepeatBatches = Math.Max(0, line.RepeatBatches - 1);
        if (line.RepeatBatches == 0)
            line.RepeatItemId = null;
    }
}
