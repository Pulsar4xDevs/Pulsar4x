using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;

namespace Pulsar4X.Factions.Ai
{
    /// <summary>
    /// Economy (proposal 5.5): keep Concrete made where there is a refinery, and put up one building at a time on each colony
    /// from a role list (infrastructure when the colony is near its cap, a farm for a colony that eats from stock, a lab while
    /// the money allows, a sector specialist or an orbital facility (<see cref="SpecialistPlan"/>), then <see cref="NpcGeoPlan"/>'s
    /// survey stations and layer mines). Q13: a building is queued only with
    /// every material in the warehouse; until then the brain raises a Make target for what the colony can make and a market
    /// buy for the rest, and waits. A wait longer than the profile's <see cref="FactionAiProfile.BuildAbandonDays"/> is given up.
    /// </summary>
    internal sealed class EconomyPlanner : IFactionGoalPlanner
    {
        public FactionGoalType Goal => FactionGoalType.Economy;

        internal const string ConcreteId = "space-crete";

        /// <summary>There is always more to build.</summary>
        public double Urgency(FactionAiContext ctx) => 1;

        public double Readiness(FactionAiContext ctx)
        {
            // Buys for a building that is queued or given up are withdrawn whatever the money and the food say.
            if (ctx.Db.Builds.Any(b => b.Releasing))
                return FactionAiSettings.CanFinish;
            if (ctx.SurviveActive || ctx.Situation.RunwayWithoutLabs < ctx.Profile.BuildRunwayMonths)
                return FactionAiSettings.NothingYet;
            var idle = ctx.Situation.Colonies.Select(c => c.Colony).Where(SiteIdle).ToList();
            if (idle.Count == 0)
                return FactionAiSettings.InTheWay;
            bool materialsIn = ctx.Db.Builds.Any(b => idle.FirstOrDefault(c => c.Id == b.ColonyId) is { } colony
                && ctx.Info.ComponentDesigns.TryGetValue(b.DesignId, out var design) && Shortfall(ctx, colony, design).Count == 0);
            return materialsIn ? FactionAiSettings.CanFinish : FactionAiSettings.CanStart;
        }

        /// <summary>The colony has a construction site with nothing queued, and no prefab is being made for it.</summary>
        static bool SiteIdle(Entity colony)
        {
            if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site) || site.PointsPerDay <= 0 || site.BuildQueue.Count > 0)
                return false;
            return !colony.TryGetDataBlob<IndustryAbilityDB>(out var industry)
                || !industry.ProductionLines.Values.Any(l => l.Jobs.Any(j => j.InstallOn != null));
        }

        /// <summary>A crate of this prefab is in the warehouse, so putting it up needs no materials and no line.</summary>
        static bool HasCrate(Entity colony, ComponentDesign design)
            => LocalConstructionJob.IsCrate(design) && FacilityUpgrade.FreeCrate(colony, design) != null;

        public void Plan(FactionAiContext ctx)
        {
            // A building queued or given up withdraws its buys even while Survive holds or the money is short.
            foreach (var intent in ctx.Db.Builds.Where(b => b.Releasing).OrderBy(b => b.ColonyId).ToList())
            {
                var colony = ctx.Situation.Colonies.Select(c => c.Colony).FirstOrDefault(c => c.Id == intent.ColonyId);
                if (colony == null)
                    ctx.Db.Builds.Remove(intent);
                else
                    Release(ctx, colony, intent);
            }

            if (ctx.SurviveActive)
            {
                ctx.Note("wait", "survive first: no building this pass");
                return;
            }
            if (ctx.Situation.RunwayWithoutLabs < ctx.Profile.BuildRunwayMonths)
            {
                ctx.Note("wait", $"runway {ctx.Situation.RunwayWithoutLabs:0.#} months, building needs {ctx.Profile.BuildRunwayMonths:0.#}");
                return;
            }

            foreach (var intent in ctx.Db.Builds.Where(b => !b.Releasing).OrderBy(b => b.ColonyId).ToList())
                Continue(ctx, intent);

            foreach (var cs in ctx.Situation.Colonies)
            {
                KeepMade(ctx, cs.Colony, ConcreteId, FactionAiSettings.ConcreteMake);
                // Only a zero-G line makes the optics, so only a colony with one, or with optics in store, makes its labs' instruments.
                if (ctx.Situation.Labs.Count > 0 && (FactionAiTools.CanMake(ctx.Info, cs.Colony, Pulsar4X.Technology.LabInstruments.OpticsId)
                    || FactionAiTools.Stock(ctx.Info, cs.Colony, Pulsar4X.Technology.LabInstruments.OpticsId) > 0))
                    KeepMade(ctx, cs.Colony, Pulsar4X.Technology.LabInstruments.Id, FactionAiSettings.InstrumentsMakePerLab * ctx.Situation.Labs.Count);
            }

            foreach (var (station, lineId, recipe, batches) in SpecialistPlan.StationWork(ctx).ToList())
                ctx.Issue(station, new QueueIndustryJobCommand(station.Id, lineId, recipe.UniqueID, batches, false, false),
                    $"zero-G work for an idle line: {recipe.Name}", key: "zero-g:" + station.Id + ":" + lineId);

            int started = 0;
            foreach (var cs in ctx.Situation.Colonies)
            {
                if (started >= ctx.Profile.BuildsPerPass || ctx.CommandsLeft <= 0)
                    break;
                if (ctx.Db.Builds.Any(b => b.ColonyId == cs.Colony.Id))
                    continue;
                if (!SiteIdle(cs.Colony))
                    continue;
                var choice = Choose(ctx, cs);
                if (choice == null)
                    continue;
                var (design, why) = choice.Value;
                if (Start(ctx, cs.Colony, design, why))
                    started++;
            }
        }

        // ------------------------------------------------------------------ choosing

        (ComponentDesign Design, string Why)? Choose(FactionAiContext ctx, ColonySituation cs)
        {
            var info = ctx.Info;
            var colony = cs.Colony;
            var options = new List<(ComponentDesign Design, string Why)>();

            if (cs.MaxPopulation > 0 && cs.People >= FactionAiSettings.InfrastructureFullShare * cs.MaxPopulation
                && Infrastructure(info) is { } infra)
                options.Add((infra, $"population {cs.People:N0} of {cs.MaxPopulation:N0}: more infrastructure"));

            // On Earth the Water Works keep the farms watered, so a short pantry there gets a farm whatever the water stock.
            double supplyDays = FactionMemory.FoodWaterDays(ctx, colony);
            // Farms stop at the colony's food cap. Where they feed the colony, a store near that cap is full however few days it holds.
            double foodDays = supplyDays;
            if (cs.FoodPerDay > 0 && ColonyNeeds.FarmPoints(colony) >= cs.FoodPerDay)
                foodDays = Math.Min(supplyDays, ColonyNeeds.FoodCap(colony) / cs.FoodPerDay * FactionAiSettings.FoodCapShare);
            if (cs.FoodDays < foodDays && (cs.Habitable || cs.WaterDays >= supplyDays))
            {
                // A Hydroponics Hall grows half as much again as a farm its size; the farm is there for a colony that cannot run one.
                if (FactionAiTools.DesignOfTemplate(info, "hydroponics") is { } hall)
                    options.Add((hall, $"{cs.FoodDays:0} days of food: a hydroponics hall"));
                if (FactionAiTools.DesignOfTemplate(info, "farm-site") is { } farm)
                    options.Add((farm, $"{cs.FoodDays:0} days of food: another farm"));
            }

            // Prospect: no yard can build the belt miner yet, so a shipyard comes before another lab.
            if (ctx.Profile.Has(FactionGoalType.Prospect) && ProspectPlanner.NeedsYard(ctx)
                && FactionAiTools.DesignOfTemplate(info, "shipyard") is { } yard)
                options.Add((yard, "a shipyard to build a belt miner"));

            if (ctx.Profile.Has(FactionGoalType.Research) && ctx.Situation.Labs.Count < ctx.Profile.MaxLabs
                && ctx.Situation.RunwayWithLabs >= ctx.Profile.LabRunwayMonths * 2
                && FactionAiTools.DesignOfTemplate(info, "research-lab") is { } lab)
                options.Add((lab, $"{ctx.Situation.Labs.Count} of {ctx.Profile.MaxLabs} labs and the money for another"));

            options.AddRange(SpecialistPlan.Specialised(info, colony));
            // Orbital facilities are the dear end of the list: twice the runway of an ordinary building, as for another lab.
            if (ctx.Situation.RunwayWithLabs >= ctx.Profile.BuildRunwayMonths * 2)
                options.AddRange(SpecialistPlan.Orbital(ctx, colony));

            foreach (var station in NpcGeoPlan.StationCandidates(ctx.Game, ctx.Faction.Id, info, colony))
                options.Add((station, "a survey station for a layer not yet surveyed"));
            if (colony.Manager is StarSystem system)
            {
                foreach (var mine in NpcGeoPlan.MineCandidates(system, info, colony))
                    options.Add((mine, "a layer mine for a good the system is short of"));
            }

            // What needs a material we could not get here lately goes last. The rest keep their order.
            foreach (var (design, why) in options.OrderBy(o => FactionMemory.Starved(ctx, colony, o.Design)))
            {
                if (ctx.Db.CoolingDown(Key(colony, design), ctx.Now))
                    continue;
                if (FactionAiTools.BuildRefusal(design, colony) is { } refusal)
                {
                    ctx.Note("skip", $"{design.Name}: {refusal}", colony.Id);
                    continue;
                }
                if (!LocalConstructionJob.IsSiteOnly(design) && !HasCrate(colony, design) && FactionAiTools.LineFor(colony, design) == null)
                    continue;
                return (design, why);
            }
            return null;
        }

        static ComponentDesign? Infrastructure(FactionInfoDB info)
            => FactionAiTools.DesignOfTemplate(info, "infrastructure-site") ?? FactionAiTools.DesignOfTemplate(info, "infrastructure");

        static string Key(Entity colony, ComponentDesign design) => "build:" + colony.Id + ":" + design.UniqueID;

        // ------------------------------------------------------------------ building

        /// <summary>Queue the building now if every material is in, otherwise record the wait and raise the buys and Make targets.</summary>
        bool Start(FactionAiContext ctx, Entity colony, ComponentDesign design, string why)
        {
            var shortfall = Shortfall(ctx, colony, design);
            if (shortfall.Count == 0)
                return Queue(ctx, colony, design, why);

            var intent = new FactionAiBuildIntent { ColonyId = colony.Id, DesignId = design.UniqueID, Since = ctx.Now };
            ctx.Db.Builds.Add(intent);
            ctx.Note("wait for materials", $"{design.Name} ({why}): short {Describe(shortfall)}", colony.Id);
            RaiseSupply(ctx, colony, intent, design);
            return true;
        }

        void Continue(FactionAiContext ctx, FactionAiBuildIntent intent)
        {
            var colony = ctx.Situation.Colonies.Select(c => c.Colony).FirstOrDefault(c => c.Id == intent.ColonyId);
            if (colony == null || !ctx.Info.ComponentDesigns.TryGetValue(intent.DesignId, out var design))
            {
                ctx.Db.Builds.Remove(intent);
                return;
            }
            var shortfall = Shortfall(ctx, colony, design);
            if (shortfall.Count == 0)
            {
                if (Queue(ctx, colony, design, "materials are in"))
                    Release(ctx, colony, intent);
                return;
            }
            if ((ctx.Now - intent.Since).TotalDays > ctx.Profile.BuildAbandonDays)
            {
                ctx.Note("give up", $"{design.Name}: still short {Describe(shortfall)} after {(ctx.Now - intent.Since).TotalDays:0} days", colony.Id);
                ctx.Db.CoolDown(Key(colony, design), ctx.Now, ctx.Profile.BuildAbandonDays);
                foreach (string material in shortfall.Keys)
                    ctx.Db.Remember(MemoryKind.BuildStarved, ctx.Now, colony.Id, text: material);
                Release(ctx, colony, intent);
                return;
            }
            RaiseSupply(ctx, colony, intent, design);
        }

        bool Queue(FactionAiContext ctx, Entity colony, ComponentDesign design, string why)
        {
            CommandResult? result;
            if (LocalConstructionJob.IsSiteOnly(design))
                result = ctx.Issue(colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID), $"build {design.Name}: {why}",
                    key: Key(colony, design));
            else if (HasCrate(colony, design))
                result = ctx.Issue(colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID), $"install the stored {design.Name}: {why}",
                    key: Key(colony, design));
            else if (FactionAiTools.LineFor(colony, design) is not { } line)
                return false;
            else if (LocalConstructionJob.IsCrate(design) && ColonyAutomation.RunsIndustry(colony))
                // The player's installation queue: the industry head has the crate made on the best line and mounts it.
                result = ctx.Issue(colony, new AddToConstructionQueueCommand(colony.Id, design.UniqueID), $"make and install {design.Name}: {why}",
                    key: Key(colony, design));
            else
                result = ctx.Issue(colony, new QueueIndustryJobCommand(colony.Id, line, design.UniqueID, 1, false, AutoInstall: true),
                    $"make and install {design.Name}: {why}", key: Key(colony, design));
            return result?.Accepted == true;
        }

        /// <summary>Resource → units still missing for one more <paramref name="design"/>, after what queued site jobs need.</summary>
        static Dictionary<string, long> Shortfall(FactionAiContext ctx, Entity colony, ComponentDesign design)
        {
            var shortfall = new Dictionary<string, long>(StringComparer.Ordinal);
            if (HasCrate(colony, design))
                return shortfall;
            var queued = FactionAiTools.SiteNeeds(colony);
            foreach (var (id, amount) in FactionAiTools.BuildNeeds(ctx.Info, colony, design))
            {
                if (amount <= 0)
                    continue;
                long have = FactionAiTools.Stock(ctx.Info, colony, id) - queued.GetValueOrDefault(id);
                if (have < amount)
                    shortfall[id] = amount - Math.Max(0, have);
            }
            return shortfall;
        }

        /// <summary>
        /// For each missing material: a Make target when the colony can make it (Concrete at a refinery), otherwise a market buy
        /// (the warehouse market minimum and the player's opening bid). Each raise is one player command; the old value is kept
        /// on the intent to put back.
        /// </summary>
        static void RaiseSupply(FactionAiContext ctx, Entity colony, FactionAiBuildIntent intent, ComponentDesign design)
        {
            var queued = FactionAiTools.SiteNeeds(colony);
            foreach (var (id, amount) in FactionAiTools.BuildNeeds(ctx.Info, colony, design))
            {
                if (ctx.CommandsLeft <= 0)
                    return;
                long need = amount + queued.GetValueOrDefault(id);
                if (FactionAiTools.Stock(ctx.Info, colony, id) >= need)
                    continue;
                var rule = StockRules.Get(colony, id);
                if (FactionAiTools.CanMake(ctx.Info, colony, id))
                {
                    if ((rule?.Min ?? 0) >= need)
                        continue;
                    if (!intent.RaisedMake.ContainsKey(id))
                        intent.RaisedMake[id] = rule?.Min;
                    ctx.Issue(colony, new SetStockRangeCommand(colony.Id, id, rule?.MarketMin, need, MaxOrNull(rule?.IndustryMax, need), rule?.Max),
                        $"make {need:N0} {id} for {design.Name}", key: "make:" + colony.Id + ":" + id + ":" + need);
                }
                else
                {
                    if ((rule?.MarketMin ?? 0) >= need)
                        continue;
                    if (!intent.RaisedMarketMin.ContainsKey(id))
                        intent.RaisedMarketMin[id] = rule?.MarketMin;
                    var accepted = ctx.Issue(colony, new SetStockRangeCommand(colony.Id, id, need, rule?.Min, rule?.IndustryMax, MaxOrNull(rule?.Max, need)),
                        $"buy {need:N0} {id} for {design.Name}", key: "buy:" + colony.Id + ":" + id + ":" + need);
                    if (accepted?.Accepted == true)
                        Bid(ctx, colony, intent, id, need);
                }
            }
        }

        /// <summary>Upper bounds may not sit under the new lower bound; null stays null.</summary>
        static long? MaxOrNull(long? current, long floor) => current is long c && c < floor ? floor : current;

        /// <summary>The bid the player's market UI opens with (<see cref="StockRules.OpeningBid"/>), on the market policy row.</summary>
        static void Bid(FactionAiContext ctx, Entity colony, FactionAiBuildIntent intent, string cargoId, long units)
        {
            decimal bid = StockRules.OpeningBid(ctx.Game, colony, ctx.Info, cargoId);
            decimal ask = EnergyPricing.SeedAsk(ctx.Game, ctx.Info, cargoId);
            long min = units, max = units;
            MarketPolicyRow? row = null;
            if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(cargoId, out row))
            {
                min = Math.Max(row.Min, units);
                max = Math.Max(row.Max, min);
                if (row.Ask > 0)
                    ask = row.Ask;
                if (row.Bid >= bid)
                    return;
            }
            if (bid <= 0)
                return;
            var result = ctx.Issue(colony, new SetMarketPolicyCommand(colony.Id, cargoId, min, max, AutoProduce: false, Ask: ask, Bid: bid),
                $"bid {bid:0.##} for {units:N0} {cargoId}", key: "bid:" + colony.Id + ":" + cargoId + ":" + units);
            if (result?.Accepted == true && !intent.RaisedBid.ContainsKey(cargoId))
                intent.RaisedBid[cargoId] = row?.Copy();
        }

        /// <summary>
        /// Put back the market minimums and the bids the brain raised for this building (a raised Concrete Make stays: Concrete is
        /// always wanted). A bid row the brain added goes; one it raised gets its old row back.
        /// </summary>
        static void Release(FactionAiContext ctx, Entity colony, FactionAiBuildIntent intent)
        {
            intent.Releasing = true;
            foreach (var (id, previous) in intent.RaisedBid.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
            {
                CommandResult? result;
                if (previous == null)
                    result = ctx.Issue(colony, new ClearMarketPolicyCommand(colony.Id, id),
                        $"withdraw the bid for {id}", key: "unbid:" + colony.Id + ":" + id + ":" + ctx.Now.Ticks);
                else
                    result = ctx.Issue(colony, new SetMarketPolicyCommand(colony.Id, id, previous.Min, previous.Max, previous.AutoProduce, previous.Ask, previous.Bid),
                        $"put back the {id} bid", key: "unbid:" + colony.Id + ":" + id + ":" + ctx.Now.Ticks);
                if (result != null)
                    intent.RaisedBid.Remove(id);
            }
            foreach (var (id, previous) in intent.RaisedMarketMin.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
            {
                var rule = StockRules.Get(colony, id);
                if (rule == null || ctx.Issue(colony, new SetStockRangeCommand(colony.Id, id, previous, rule.Min, rule.IndustryMax, rule.Max),
                        $"release the buy of {id}", key: "release:" + colony.Id + ":" + id + ":" + ctx.Now.Ticks) != null)
                    intent.RaisedMarketMin.Remove(id);
            }
            // Out of commands this pass: the rest is put back next pass.
            if (intent.RaisedBid.Count == 0 && intent.RaisedMarketMin.Count == 0)
                ctx.Db.Builds.Remove(intent);
        }

        /// <summary>
        /// A standing Make target on a colony with a line for the good and an industry head: Concrete at a refinery, from regolith and
        /// water, and the labs' instruments.
        /// </summary>
        static void KeepMade(FactionAiContext ctx, Entity colony, string cargoId, long units)
        {
            if (!FactionAiTools.CanMake(ctx.Info, colony, cargoId))
                return;
            var rule = StockRules.Get(colony, cargoId);
            if ((rule?.Min ?? 0) >= units)
                return;
            ctx.Issue(colony, new SetStockRangeCommand(colony.Id, cargoId, rule?.MarketMin, units,
                    MaxOrNull(rule?.IndustryMax, units), rule?.Max),
                $"keep {units:N0} {ctx.Info.IndustryDesigns[cargoId].Name} made here", key: "keep:" + cargoId + ":" + colony.Id);
        }

        static string Describe(Dictionary<string, long> shortfall)
            => string.Join(", ", shortfall.Select(kv => $"{kv.Key} {kv.Value:N0}"));
    }
}
