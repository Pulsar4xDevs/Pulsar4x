using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using GameEngine.Engine.Orders;
using Pulsar4X.Interfaces;
using Pulsar4X.Logistics;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// Regolith sifting (docs/plans/regolith-byproduct.md §3; Jon's answers 7 and 8, 9 Dec 2026). A refining recipe with a
/// <see cref="Pulsar4X.Blueprints.ProcessedMaterialBlueprint.SiftReturnFraction"/> runs on the refinery line like any
/// recipe (its own input, points and energy from materials.json), but a finished batch adds nothing of itself. Instead
/// that fraction of its input mass comes back as the minerals of the colony body's crust, shared by each deposit's
/// amount x accessibility. Like a recycle job's returns it is several outputs from one job; unlike mining it does not
/// touch the deposits. Inputs, water and spice are never returned, and only crust deposits the faction knows count.
/// </summary>
public static class Sifting
{
    /// <summary>Why a sifting job waits on a body with no crust minerals to return.</summary>
    public const string NoDeposits = "Nothing in this crust to sift for.";

    /// <summary>True for a sifting recipe.</summary>
    public static bool IsSifting(IConstructableDesign? design)
        => design is ProcessedMaterial { SiftReturnFraction: > 0 };

    /// <summary>
    /// Kilograms one batch returns, by mineral id: floor(input x fraction) in all, shared by amount x accessibility of the
    /// colony body's crust deposits. Each share is rounded down, then the kilograms left go one each to the largest
    /// remainders (ties to the lower id), so the total is exact and no share is a kilogram off. Deterministic.
    /// Empty when there is nothing to return.
    /// </summary>
    public static Dictionary<string, long> Returns(Entity colony, ProcessedMaterial recipe)
    {
        var returns = new Dictionary<string, long>();
        if (!IsSifting(recipe) || recipe.ResourceCosts == null)
            return returns;
        long total = (long)Math.Floor(recipe.ResourceCosts.Values.Sum() * recipe.SiftReturnFraction!.Value + 1e-9);
        var weights = Weights(colony, recipe);
        double sum = weights.Values.Sum();
        if (total <= 0 || sum <= 0)
            return returns;

        var shares = new List<(string Id, long Kg, double Remainder)>();
        long given = 0;
        foreach (var (id, weight) in weights)
        {
            double exact = total * weight / sum;
            long kg = (long)Math.Floor(exact);
            shares.Add((id, kg, exact - kg));
            given += kg;
        }
        // The remainders sum to less than the number of shares, so each gets at most one more kilogram.
        long left = total - given;
        foreach (var (id, kg, _) in shares.OrderByDescending(s => s.Remainder).ThenBy(s => s.Id, StringComparer.Ordinal))
        {
            long back = kg;
            if (left > 0)
            {
                back++;
                left--;
            }
            if (back > 0)
                returns[id] = back;
        }
        return returns;
    }

    /// <summary>True when a batch on this colony would return something; a job that would not waits and takes no input.</summary>
    public static bool CanSift(Entity colony, ProcessedMaterial recipe) => Returns(colony, recipe).Count > 0;

    /// <summary>
    /// Puts one finished batch's returns into the store. What does not fit is lost, like a by-product a full store cannot
    /// take (regolith answer 9): no error and no log line.
    /// </summary>
    internal static void AddReturns(Entity colony, CargoStorageDB storage, ProcessedMaterial recipe)
    {
        var info = Info(colony);
        if (info == null)
            return;
        foreach (var (id, kg) in Returns(colony, recipe))
        {
            if (info.Data.CargoGoods.GetAny(id) is { } mineral)
                storage.AddCargoByUnit(mineral, kg);
        }
    }

    /// <summary>True when one of the faction's sifting recipes takes this good, so it may have a warehouse IndustryMax.</summary>
    public static bool Sifts(Entity colony, string cargoId)
        => Info(colony) is { } info
           && info.IndustryDesigns.Values.Any(d => IsSifting(d) && d.ResourceCosts.ContainsKey(cargoId));

    /// <summary>
    /// Regolith answer 10 (C3, Jon 9 Dec 2026): the refinery sifts what is above the warehouse IndustryMax on its own.
    /// For each sifting recipe (one input, in ordinal order) whose input has an IndustryMax rule: the surplus is the stock
    /// less the IndustryMax less what the colony's sifting jobs (the player's too) still need, in whole batches. It goes
    /// onto the warehouse's own open sifting job if there is one, else a new one on the fastest refining line, tagged
    /// with the rule (clearing the rule cancels it while not started). Nothing is queued when the colony has no line
    /// for it, or no crust minerals to sift for, or the market goes first on the surplus (as for recycling). The refinery
    /// "cannot take" the rest when it is slow (busy, no power, no staff): the job waits on its line, the stock grows, and
    /// only once the store is full is the new regolith thrown away by the mines (answer 9). No industry head is needed.
    /// Returns the number of new jobs.
    /// </summary>
    public static int QueueAboveIndustryMax(Entity colony)
    {
        if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var db) || db.Rules.Count == 0
            || !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || !colony.TryGetDataBlob<CargoStorageDB>(out var storage)
            || Info(colony) is not { } info)
            return 0;
        int queued = 0;
        var recipes = info.IndustryDesigns.Values.OfType<ProcessedMaterial>().Where(IsSifting)
            .OrderBy(r => r.UniqueID, StringComparer.Ordinal).ToList();
        foreach (var recipe in recipes)
        {
            if (recipe.ResourceCosts.Count != 1)
                continue; // a sifting recipe takes one good
            var (inputId, batch) = recipe.ResourceCosts.First();
            if (batch <= 0 || StockRules.Get(colony, inputId) is not { IndustryMax: long max } rule
                || info.Data.CargoGoods.GetAny(inputId) is not { } input)
                continue;

            long pending = 0;
            IndustryJob? own = null;
            foreach (var line in industry.ProductionLines.Values)
            {
                foreach (var job in line.Jobs)
                {
                    if (job.ItemGuid != recipe.UniqueID)
                        continue;
                    pending += IndustryTools.RemainingResourceDemand(job).GetValueOrDefault(inputId);
                    if (job.StockRuleCargoId == inputId && job.NumberCompleted < job.NumberOrdered)
                        own ??= job;
                }
            }
            long batches = (storage.GetUnitsStored(input, false) - pending - max) / batch;
            if (batches < 1)
                continue;
            if (StockRules.MarketSellsFirst(colony, rule))
            {
                rule.SellSince ??= colony.StarSysDateTime;
                continue;
            }
            if (!CanSift(colony, recipe))
                continue;
            if (own != null)
            {
                own.NumberOrdered = (ushort)Math.Min(own.NumberOrdered + batches, ushort.MaxValue);
                continue;
            }
            var lineId = IndustryTools.FastestLineId(industry, recipe.IndustryTypeID);
            if (lineId == null)
                continue;
            var newJob = new IndustryJob(recipe) { StockRuleCargoId = inputId };
            newJob.InitialiseJob((ushort)Math.Min(batches, ushort.MaxValue), false);
            IndustryTools.AddJob(industry, lineId, newJob);
            ShipLogBook.NoteIndustryChange(colony, $"queued {newJob.Name} x{newJob.NumberOrdered}: {input.Name} above its warehouse industry max");
            queued++;
        }
        return queued;
    }

    /// <summary>
    /// Amount x accessibility of each crust deposit on the colony's body, by mineral id in ordinal order: only minerals the
    /// faction has unlocked and deposits it knows, with something left. The recipe's inputs, water and spice are left out.
    /// </summary>
    static SortedDictionary<string, double> Weights(Entity colony, ProcessedMaterial recipe)
    {
        var weights = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var info = Info(colony);
        if (info == null || !colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo) || colonyInfo.PlanetEntity == null
            || !colonyInfo.PlanetEntity.TryGetDataBlob<MineralsDB>(out var minerals))
            return weights;
        foreach (var (id, deposit) in minerals.Minerals)
        {
            if (!info.Data.CargoGoods.IsMineral(id) || !MiningHelper.LayerIsKnown(deposit, info.FactionMask))
                continue;
            var mineral = info.Data.CargoGoods.GetMineral(id);
            if (recipe.ResourceCosts.ContainsKey(mineral.UniqueID)
                || mineral.UniqueID == Pulsar4X.Colonies.ColonyNeeds.Good(colony, Pulsar4X.Colonies.ColonyNeeds.WaterId) || mineral.UniqueID == Spice.MineralId)
                continue;
            double weight = deposit.Amount.Actual * Math.Max(0, deposit.Accessibility);
            if (weight > 0)
                weights[mineral.UniqueID] = weight;
        }
        return weights;
    }

    static FactionInfoDB? Info(Entity colony)
        => colony.Manager?.Game is { } game && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
            && faction.TryGetDataBlob<FactionInfoDB>(out var info) ? info : null;
}
