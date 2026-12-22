using System;
using GameEngine.Engine.Orders;
using Pulsar4X.Engine;
using Pulsar4X.Fleets;
using Pulsar4X.Ships;

namespace Pulsar4X.People;

/// <summary>
/// Read/write commander XP and the quality knobs AgentProcessor already stubbed
/// (relay / recheck). Does not change planners or actions.
/// </summary>
public static class CommanderSkills
{
    public static readonly TimeSpan DefaultRelayDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultRecheckInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How often a colony's standing market goal (Offer stock / Run the market) plans again on its own: once a game
    /// day. Player commands and finished actions still wake it at once.
    /// </summary>
    public static readonly TimeSpan ColonyMarketInterval = TimeSpan.FromDays(1);

    /// <summary>The colony's recheck for its active goal: <see cref="ColonyMarketInterval"/> for the market goals,
    /// else <see cref="RecheckInterval(Entity)"/>.</summary>
    public static TimeSpan ColonyRecheckInterval(Entity colony, Goal goal)
        => goal.Type is GoalType.OfferStock or GoalType.RunMarket ? ColonyMarketInterval : RecheckInterval(colony);

    const int DefaultCap = 100;

    public static int Get(CommanderDB db, SkillDomain domain)
        => db.Skills.TryGetValue(domain, out var v) ? v : 0;

    public static void Grant(CommanderDB db, SkillDomain domain, int amount = 1)
    {
        if (amount <= 0)
            return;
        int cap = db.ExperienceCap > 0 ? db.ExperienceCap : DefaultCap;
        int next = Math.Min(cap, Get(db, domain) + amount);
        db.Skills[domain] = next;
        int total = 0;
        foreach (var kv in db.Skills)
            total += kv.Value;
        db.Experience = total;
    }

    /// <summary>
    /// Grants <paramref name="amount"/> in <paramref name="domain"/>, but no more than
    /// <paramref name="dailyCap"/> minus what this commander already received in that domain
    /// on <paramref name="atDateTime"/>'s game day. Returns the points actually granted.
    /// </summary>
    public static int GrantDaily(CommanderDB db, SkillDomain domain, DateTime atDateTime, int amount, int dailyCap)
    {
        if (amount <= 0 || dailyCap <= 0)
            return 0;
        if (db.DailySkillGrantDate.Date != atDateTime.Date)
        {
            db.DailySkillGrantDate = atDateTime.Date;
            db.DailySkillGranted.Clear();
        }
        int already = db.DailySkillGranted.TryGetValue(domain, out var v) ? v : 0;
        int room = dailyCap - already;
        if (room <= 0)
            return 0;
        int grant = Math.Min(amount, room);
        int before = Get(db, domain);
        Grant(db, domain, grant);
        int given = Get(db, domain) - before;
        if (given > 0)
            db.DailySkillGranted[domain] = already + given;
        return given;
    }

    /// <summary>1.0 at skill 0. Each point of skill adds 0.01. A filled cap of 100 stays 2.0.</summary>
    public static float Quality(CommanderDB db, SkillDomain domain)
        => 1f + Get(db, domain) / 100f;

    public static void GrantForCompleted(Entity unit, Goal goal)
    {
        if (goal.Status != GoalStatus.Completed)
            return;
        if (!TryGetCommander(unit, out _, out var db))
            return;
        var domain = SkillDomains.DomainOf(goal.Type, unit.HasDataBlob<FleetDB>());
        if (domain == null)
            return;
        Grant(db, domain.Value);
    }

    public static TimeSpan RelayDelay(Entity unit)
    {
        if (!TryGetCommander(unit, out _, out var db))
            return DefaultRelayDelay;
        float q = Quality(db, SkillDomain.Command);
        return TimeSpan.FromTicks((long)(DefaultRelayDelay.Ticks / q));
    }

    /// <summary>
    /// Kit Survey Speed scaled by Survey quality. No commander → kit rate unchanged.
    /// </summary>
    public static uint SurveyRate(uint kitSpeed, Entity unit)
    {
        if (!TryGetCommander(unit, out _, out var db))
            return Math.Max(1u, kitSpeed);
        float q = Quality(db, SkillDomain.Survey);
        uint rate = (uint)Math.Max(1, Math.Round(kitSpeed * (double)q));
        return rate;
    }

    public static TimeSpan RecheckInterval(Entity unit)
    {
        if (!TryGetCommander(unit, out _, out var db))
            return DefaultRecheckInterval;
        float q = Math.Max(Quality(db, SkillDomain.Command), Quality(db, SkillDomain.Nav));
        return TimeSpan.FromTicks((long)(DefaultRecheckInterval.Ticks * q));
    }

    public static bool TryGetCommander(Entity unit, out Entity commander, out CommanderDB db)
    {
        commander = null!;
        db = null!;
        if (unit.TryGetDataBlob<CommanderDB>(out db))
        {
            commander = unit;
            return true;
        }

        if (unit.TryGetDataBlob<ShipInfoDB>(out var ship) && ship.CommanderID >= 0
            && unit.Manager != null
            && unit.Manager.TryGetEntityById(ship.CommanderID, out commander)
            && commander.TryGetDataBlob(out db))
            return true;

        if (unit.TryGetDataBlob<FleetDB>(out var fleet) && fleet.FlagShipID >= 0
            && unit.Manager != null
            && unit.Manager.TryGetEntityById(fleet.FlagShipID, out var flag)
            && flag.TryGetDataBlob<ShipInfoDB>(out var flagInfo) && flagInfo.CommanderID >= 0
            && unit.Manager.TryGetEntityById(flagInfo.CommanderID, out commander)
            && commander.TryGetDataBlob(out db))
            return true;

        return false;
    }
}

/// <summary>
/// A named skill derived from a domain. The next one is another row.
/// </summary>
public readonly struct CommanderTechnique
{
    public string Name { get; }
    public string Line { get; }
    readonly Func<CommanderDB, bool> _known;

    public CommanderTechnique(string name, string line, Func<CommanderDB, bool> known)
    {
        Name = name;
        Line = line;
        _known = known;
    }

    public bool Known(CommanderDB db) => _known(db);
}

public static class CommanderTechniques
{
    public const float WarpBrakeNavQuality = 1.25f;

    /// <summary>
    /// Industry quality that unlocks Factory split. Same bar as Warp brake (25 skill points, quality 1.25).
    /// A busy industry head at the 10 XP/day cap reaches it in three days.
    /// </summary>
    public const float FactorySplitIndustryQuality = 1.25f;

    /// <summary>
    /// Trade quality that unlocks Price intel. Same bar as Warp brake (25 skill points, quality 1.25).
    /// A busy market head at the 10 XP/day sales cap reaches it in three days.
    /// </summary>
    public const float PriceIntelTradeQuality = 1.25f;

    /// <summary>
    /// Trade quality that unlocks Profit hints. Same bar as Price intel (25 skill points, quality 1.25).
    /// </summary>
    public const float ProfitHintsTradeQuality = 1.25f;

    public static readonly CommanderTechnique WarpBrake = new(
        "Warp brake",
        "Coasts out in a gravity well and warps back to low orbit to shed speed.",
        db => CommanderSkills.Quality(db, SkillDomain.Nav) >= WarpBrakeNavQuality);

    public static readonly CommanderTechnique FactorySplit = new(
        "Factory split",
        "Splits a large factory job across the colony's eligible production lines, weighted by rate and queue load.",
        db => CommanderSkills.Quality(db, SkillDomain.Industry) >= FactorySplitIndustryQuality);

    public static readonly CommanderTechnique PriceIntel = new(
        "Price intel",
        "Compares this colony's listed prices to trade-partner markets on the same body.",
        db => CommanderSkills.Quality(db, SkillDomain.Trade) >= PriceIntelTradeQuality);

    public static readonly CommanderTechnique ProfitHints = new(
        "Profit hints",
        "Ranks goods this colony can make now by expected profit: buyer price on the same body against recipe cost at market prices.",
        db => CommanderSkills.Quality(db, SkillDomain.Trade) >= ProfitHintsTradeQuality);

    public static readonly CommanderTechnique[] All = { WarpBrake, FactorySplit, PriceIntel, ProfitHints };

    /// <summary>
    /// The commander aboard this ship. A fleet commander who is not aboard does not count.
    /// </summary>
    public static bool KnowsWarpBrake(Entity ship)
        => CommanderSkills.TryGetCommander(ship, out _, out var db) && WarpBrake.Known(db);

    /// <summary>The seated industry head on this colony knows Factory split.</summary>
    public static bool KnowsFactorySplit(Entity colony)
        => GameEngine.People.IndustrySeat.TryGetHead(colony, out var head)
            && head.TryGetDataBlob<CommanderDB>(out var db)
            && FactorySplit.Known(db);

    /// <summary>The seated market head on this colony knows Price intel.</summary>
    public static bool KnowsPriceIntel(Entity colony)
        => GameEngine.People.MarketSeat.TryGetHead(colony, out var head)
            && head.TryGetDataBlob<CommanderDB>(out var db)
            && PriceIntel.Known(db);

    /// <summary>The seated market head on this colony knows Profit hints.</summary>
    public static bool KnowsProfitHints(Entity colony)
        => GameEngine.People.MarketSeat.TryGetHead(colony, out var head)
            && head.TryGetDataBlob<CommanderDB>(out var db)
            && ProfitHints.Known(db);
}
