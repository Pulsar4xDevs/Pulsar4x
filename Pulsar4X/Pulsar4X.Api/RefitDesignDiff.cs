namespace Pulsar4X.Api;

/// <summary>
/// Compares a ship to a target design by component design id and count.
/// Armor is not part of the comparison.
/// </summary>
public static class RefitDesignDiff
{
    public static RefitDesignDiffResult Compute(
        RefitTargetView target,
        IReadOnlyList<RefitPartView> onShip,
        IReadOnlyList<RefitPartView> cargo)
    {
        var wanted = new Dictionary<string, int>();
        var names = new Dictionary<string, string>();
        var costs = new Dictionary<string, long>();
        foreach (var part in target.Parts)
        {
            if (part.Count <= 0 || string.IsNullOrEmpty(part.DesignId))
                continue;
            wanted.TryGetValue(part.DesignId, out var count);
            wanted[part.DesignId] = count + part.Count;
            names[part.DesignId] = part.Name;
            costs[part.DesignId] = part.Cost;
        }

        var aboard = Group(onShip);
        var stored = Group(cargo);
        var order = new List<string>();
        foreach (var part in target.Parts)
        {
            if (!string.IsNullOrEmpty(part.DesignId) && !order.Contains(part.DesignId))
                order.Add(part.DesignId);
        }
        foreach (var part in onShip)
        {
            if (!string.IsNullOrEmpty(part.DesignId) && !order.Contains(part.DesignId))
                order.Add(part.DesignId);
        }

        var remove = new List<int>();
        var mount = new List<int>();
        var missing = new List<RefitMissingPartView>();
        foreach (var designId in order)
        {
            wanted.TryGetValue(designId, out var need);
            if (!aboard.TryGetValue(designId, out var onBoard))
                onBoard = new List<RefitPartView>();
            if (onBoard.Count > need)
            {
                for (int i = need; i < onBoard.Count; i++)
                    remove.Add(onBoard[i].ComponentId);
            }

            int shortBy = need - onBoard.Count;
            if (shortBy <= 0)
                continue;
            if (!stored.TryGetValue(designId, out var inCargo))
                inCargo = new List<RefitPartView>();
            int take = Math.Min(shortBy, inCargo.Count);
            for (int i = 0; i < take; i++)
                mount.Add(inCargo[i].ComponentId);
            int still = shortBy - take;
            if (still > 0)
            {
                names.TryGetValue(designId, out var name);
                costs.TryGetValue(designId, out var cost);
                missing.Add(new RefitMissingPartView(
                    designId, string.IsNullOrEmpty(name) ? designId : name, still) { Cost = cost });
            }
        }

        return new RefitDesignDiffResult(remove, mount, missing);
    }

    /// <summary>
    /// Batches to queue for a missing part: the missing count less what queued jobs will already make
    /// (<see cref="IndustryView.QueuedOutput"/>), in batches of <paramref name="outputAmount"/> (0 counts as 1),
    /// rounded up. 0 when queued jobs cover it. Same rule as the industry head's refit-part queueing.
    /// </summary>
    public static int BatchesToQueue(int missing, long queuedUnits, int outputAmount)
    {
        long toMake = missing - Math.Max(0, queuedUnits);
        if (toMake <= 0)
            return 0;
        long perBatch = Math.Max(1, outputAmount);
        return (int)Math.Min((toMake + perBatch - 1) / perBatch, ushort.MaxValue);
    }

    static Dictionary<string, List<RefitPartView>> Group(IReadOnlyList<RefitPartView> parts)
    {
        var grouped = new Dictionary<string, List<RefitPartView>>();
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part.DesignId))
                continue;
            if (!grouped.TryGetValue(part.DesignId, out var list))
            {
                list = new List<RefitPartView>();
                grouped[part.DesignId] = list;
            }
            list.Add(part);
        }
        return grouped;
    }
}
