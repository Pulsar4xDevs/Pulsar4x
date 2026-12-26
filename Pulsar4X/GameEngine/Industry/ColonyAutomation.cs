using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Interfaces;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Industry;

/// <summary>
/// Administrator automation tiers (industry progression plan v3), one per level of <see cref="TechId"/>. They widen what the
/// people already seated do with the industry head's existing work (feeding jobs, warehouse Makes, refit parts, recycling);
/// they write no bids and start no building.
/// 1: with the industry seat empty, the administrator in the city-hall chair does the head's work.
/// 2: a job queued that way goes to the line that makes it fastest, a specialist's sector rate and practice included.
/// 3: and the work already queued on each line counts too, so it goes where it will finish first.
/// </summary>
public static class ColonyAutomation
{
    public const string TechId = "tech-colony-automation";
    public const int DeputyTier = 1;
    public const int SectorTier = 2;
    public const int LoadTier = 3;

    /// <summary>The colony's faction's level of the tech, 0 to 3.</summary>
    public static int Tier(Entity? colony)
        => Info(colony) is { } info && info.Data.Techs.TryGetValue(TechId, out var tech) ? tech.Level : 0;

    /// <summary>True when someone does the industry head's work: the head, or from tier 1 the seated administrator.</summary>
    public static bool RunsIndustry(Entity colony)
        => IndustrySeat.HasHead(colony) || (Tier(colony) >= DeputyTier && Administrator(colony) != null);

    /// <summary>The person in the colony's city-hall chair, or null.</summary>
    public static CommanderDB? Administrator(Entity colony)
    {
        if (!colony.TryGetDataBlob<AdminSpaceDB>(out var chairs) || colony.Manager == null)
            return null;
        foreach (var seat in chairs.CommanderSeats)
        {
            if (seat.SeatType >= AdminLevel.Colony && seat.CommanderID >= 0
                && colony.Manager.TryGetGlobalEntityById(seat.CommanderID, out var person)
                && person.IsValid && person.FactionOwnerID == colony.FactionOwnerID
                && person.TryGetDataBlob<CommanderDB>(out var commander))
                return commander;
        }
        return null;
    }

    /// <summary>
    /// The line a job goes to when nobody picked one by hand: the tiers' line (<see cref="BestLineId"/>), else the plain fastest
    /// one. Null when no line makes it. Shared by the jobs an industry head or administrator queues and the one-click
    /// "make this input" button, so both land on the same line.
    /// </summary>
    internal static string? LineFor(IndustryAbilityDB industry, IndustryJob job)
        => BestLineId(industry, job) ?? IndustryTools.FastestLineId(industry, job.TypeID, job.ZeroG);

    /// <summary>
    /// The line an automated job goes to: null below tier 2 (the caller takes <see cref="IndustryTools.FastestLineId"/>) or when
    /// no line makes it.
    /// </summary>
    internal static string? BestLineId(IndustryAbilityDB industry, IndustryJob job)
    {
        int tier = Tier(industry.OwningEntity);
        // Nobody drags an NPC's jobs to the right line by hand, so one that has put up a specialist uses it as at tier 2.
        if (tier < SectorTier && IsNpc(industry.OwningEntity) && industry.ProductionLines.Values.Any(l => l.Sector != null))
            tier = SectorTier;
        if (tier < SectorTier || Info(industry.OwningEntity) is not { } info
            || !info.IndustryDesigns.TryGetValue(job.ItemGuid, out var design))
            return null;
        string? best = null;
        double bestDays = double.PositiveInfinity;
        foreach (var (lineId, _) in IndustryTools.EligibleLines(industry, job.TypeID, job.ZeroG))
        {
            var line = industry.ProductionLines[lineId];
            double days = IndustryTools.RemainingIndustryPoints(job) / Rate(line, design);
            if (tier >= LoadTier)
                days += line.Jobs.Sum(queued => info.IndustryDesigns.TryGetValue(queued.ItemGuid ?? "", out var other) && Rate(line, other) > 0
                    ? IndustryTools.RemainingIndustryPoints(queued) / Rate(line, other) : 0);
            if (days < bestDays)
                (best, bestDays) = (lineId, days);
        }
        return best;
    }

    /// <summary>Job points a day the line gives the design.</summary>
    internal static double Rate(IndustryAbilityDB.ProductionLine line, IConstructableDesign design)
        => line.IndustryTypeRates.GetValueOrDefault(design.IndustryTypeID)
           * Sectors.PointFactor(line, design) * RepeatEfficiency.Factor(line, design);

    static bool IsNpc(Entity? colony)
        => colony?.Manager?.Game is { LocalHumanFactionId: >= 0 } && !Pulsar4X.Logistics.StockRules.IsPlayerColony(colony);

    static FactionInfoDB? Info(Entity? colony)
        => colony is { IsValid: true, Manager: not null } && colony.Manager.Game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
           && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
}
