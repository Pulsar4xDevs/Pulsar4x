using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Hosting;

/// <summary>One entry of the SM window's faction picker. NPCs are marked so they stand out from the human factions.</summary>
public sealed record SmFactionPick(int FactionId, string Name, bool IsNpc)
{
    /// <summary>"Terran Union" or "Free Traders (NPC)".</summary>
    public string Label => IsNpc ? Name + " (NPC)" : Name;
}

public sealed record SmLedgerRow(DateTime Date, string Category, string Description, decimal Amount);

public sealed record SmTechRow(string Id, string Name, string Category, int Level, int MaxLevel, int Progress, int Cost, bool Queued, bool Researchable)
{
    /// <summary>"3 / 5" (level) and "120 / 400" (progress to the next level).</summary>
    public string LevelText => Level.ToString(CultureInfo.InvariantCulture) + " / " + MaxLevel.ToString(CultureInfo.InvariantCulture);
    public string ProgressText => Cost > 0
        ? Progress.ToString("N0", CultureInfo.InvariantCulture) + " / " + Cost.ToString("N0", CultureInfo.InvariantCulture)
        : "-";
}

/// <summary>One research lab: where, who, the points it makes and costs per day (ModifiedValue.Value), and its queue by tech name, current one first.</summary>
public sealed record SmLabRow(string Design, string Location, string? Scientist, double PointsPerDay, double CostPerDay, int FundingLevel, IReadOnlyList<string> Queue)
{
    public string Current => Queue.Count > 0 ? Queue[0] : "idle";
}

public sealed record SmShipDesignRow(string Id, string Name, int Version, bool Obsolete, bool Valid, long Mass, int Cost, int Crew, string Parts);

public sealed record SmComponentDesignRow(string Id, string Name, string Template, int Cost, long Mass, int Crew);

/// <summary>
/// What the SM window shows for the faction picked from the snapshot's <see cref="IClientGalaxy.FactionOverviews"/>: funds and
/// ledger, research and labs, designs. <see cref="IClientGalaxy.Faction"/>, <see cref="IClientGalaxy.Research"/> and
/// <see cref="IClientGalaxy.ComponentDesigns"/> are still the GameMaster's own, so nothing here reads them. Pure: the window rebuilds
/// it from each new snapshot (an overview never updates itself).
/// </summary>
public static class SmFactionOverviewModel
{
    /// <summary>The picker's entries: human factions first, then NPCs, each by name then id.</summary>
    public static IReadOnlyList<SmFactionPick> Picks(IClientGalaxy galaxy)
        => Picks(galaxy.FactionOverviews);

    public static IReadOnlyList<SmFactionPick> Picks(IEnumerable<FactionOverview> overviews)
        => overviews
            .Select(o => new SmFactionPick(o.FactionId, string.IsNullOrWhiteSpace(o.Faction.Name) ? $"Faction {o.FactionId}" : o.Faction.Name, o.IsNpc))
            .OrderBy(p => p.IsNpc)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.FactionId)
            .ToList();

    /// <summary>The faction to show after a new snapshot: the one already picked if the snapshot still has it, else the first NPC when
    /// <paramref name="preferNpc"/> (Observe is for watching NPCs), else the first entry. Null for an empty picker.</summary>
    public static int? Choose(IReadOnlyList<SmFactionPick> picks, int? current, bool preferNpc)
    {
        if (picks.Count == 0) return null;
        if (current is { } id && picks.Any(p => p.FactionId == id)) return id;
        if (preferNpc && picks.FirstOrDefault(p => p.IsNpc) is { } npc) return npc.FactionId;
        return picks[0].FactionId;
    }

    /// <summary>"Newest 50 of 1,234 ledger rows" (or "All 12 ledger rows" when nothing was cut). The server keeps only the newest rows.</summary>
    public static string LedgerCaption(FactionOverview o)
    {
        int shown = o.Faction.Transactions.Count;
        int total = Math.Max(o.LedgerRows, shown);
        return shown >= total
            ? $"All {total.ToString("N0", CultureInfo.InvariantCulture)} ledger row(s)"
            : $"Newest {shown.ToString("N0", CultureInfo.InvariantCulture)} of {total.ToString("N0", CultureInfo.InvariantCulture)} ledger rows";
    }

    /// <summary>The count the ledger shows against the total, as the report asks: "50 of 1,234".</summary>
    public static string LedgerCount(FactionOverview o)
        => $"{o.Faction.Transactions.Count.ToString("N0", CultureInfo.InvariantCulture)} of {Math.Max(o.LedgerRows, o.Faction.Transactions.Count).ToString("N0", CultureInfo.InvariantCulture)}";

    public static IReadOnlyList<SmLedgerRow> Ledger(FactionOverview o)
        => o.Faction.Transactions.Select(t => new SmLedgerRow(t.Date, t.Category, t.Description, t.Amount)).ToList();

    /// <summary>"12,500 cr" with the sign.</summary>
    public static string Credits(decimal amount) => amount.ToString("N0", CultureInfo.InvariantCulture) + " cr";

    /// <summary>"4,200 cr/day".</summary>
    public static string PerDay(decimal amount) => amount.ToString("N0", CultureInfo.InvariantCulture) + " cr/day";

    /// <summary>"Funds 1,200,000 cr, running costs 5,000 cr/day, 240 days until broke".</summary>
    public static string FundsLine(FactionOverview o)
    {
        var f = o.Faction;
        string broke = f.DaysUntilBroke switch
        {
            null => "no running costs",
            <= 0 => "nothing left to spend",
            { } d => d.ToString("N0", CultureInfo.InvariantCulture) + " days until broke",
        };
        return $"Funds {Credits(f.Funds)}, running costs {PerDay(f.RunningCostsPerDay)}, {broke}";
    }

    /// <summary>Every tech with its level and progress; with <paramref name="activeOnly"/> only those being researched (some progress, or queued in a lab).</summary>
    public static IReadOnlyList<SmTechRow> Techs(FactionOverview o, bool activeOnly = false)
    {
        if (o.Research == null) return Array.Empty<SmTechRow>();
        var queued = new HashSet<string>(o.Labs.SelectMany(l => l.TechQueue), StringComparer.Ordinal);
        var rows = o.Research.Techs.Select(t => new SmTechRow(t.Id, string.IsNullOrEmpty(t.DisplayName) ? t.Name : t.DisplayName, t.CategoryName,
            t.Level, t.MaxLevel, t.ResearchProgress, t.ResearchCost, queued.Contains(t.Id), t.IsResearchable));
        if (activeOnly) rows = rows.Where(r => r.Queued || r.Progress > 0);
        return rows.OrderByDescending(r => r.Queued).ThenBy(r => r.Category, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The labs with their queue resolved to tech names (current one first); a tech id the snapshot does not know shows as its id.</summary>
    public static IReadOnlyList<SmLabRow> Labs(FactionOverview o)
    {
        var names = (o.Research?.Techs ?? Array.Empty<TechSnapshot>())
            .GroupBy(t => t.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => string.IsNullOrEmpty(g.First().DisplayName) ? g.First().Name : g.First().DisplayName, StringComparer.Ordinal);
        return o.Labs.Select(l => new SmLabRow(l.DesignName, l.LocationName, l.ScientistName,
            l.PointsPerDay.Value, l.CostPerDay.Value, l.FundingLevel,
            l.TechQueue.Select(id => names.TryGetValue(id, out var n) ? n : id).ToList())).ToList();
    }

    /// <summary>Total research points per day and cost per day across the labs (ModifiedValue.Value).</summary>
    public static (double Points, double Cost) LabTotals(FactionOverview o)
        => (o.Labs.Sum(l => l.PointsPerDay.Value), o.Labs.Sum(l => l.CostPerDay.Value));

    public static IReadOnlyList<SmComponentDesignRow> ComponentDesigns(FactionOverview o)
        => (o.ComponentDesigns?.Designs ?? Array.Empty<ComponentDesignSummary>())
            .Select(d => new SmComponentDesignRow(d.Id, d.Name, d.TemplateName, d.CreditCost, d.MassPerUnit, d.CrewRequired))
            .OrderBy(d => d.Template, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The ship designs, with their parts as "2 x Ion Drive, 1 x Bridge".</summary>
    public static IReadOnlyList<SmShipDesignRow> ShipDesigns(FactionOverview o)
        => o.ShipDesigns.Select(d => new SmShipDesignRow(d.Id, d.Name, d.Version, d.IsObsolete, d.IsValid, d.MassPerUnit, d.CreditCost, d.CrewRequired,
            string.Join(", ", d.Parts.Select(p => $"{p.Count} x {p.Name}")))).ToList();
}
