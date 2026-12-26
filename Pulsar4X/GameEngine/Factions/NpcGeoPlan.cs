using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Names;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Logistics;
using Pulsar4X.Engine.Api;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.Industry.Orders;
using Pulsar4X.Storage;
using Pulsar4X.People;
using Pulsar4X.Technology;

namespace Pulsar4X.Factions
{
    /// <summary>
    /// Geo survey phase 6: the monthly NPC decisions about survey and deep mining. Run for each system from
    /// <see cref="FactionSpawner.TickSystem"/>, once a month.
    ///
    /// An NPC here is a faction that auto-hires (the Earth blocs, Luna, Ceres, chartered companies) and is not the local
    /// human. Each month, per faction, it takes at most one research step and at most one build step:
    ///
    ///  - Research: the survey techs (crust, then mantle and seabed where one of its colonies has that layer) and the
    ///    mining techs for layers it mines. Research uses the player's systems and rules: the NPC queues the tech on an
    ///    idle lab of its own (<see cref="AddTechToQueueOrder"/>), seats a free scientist there if it has one
    ///    (<see cref="AssignScientistOrder"/>), and <see cref="ResearchProcessor"/> does the points, the daily lab cost
    ///    and the level-up. A faction with no idle lab researches nothing that month.
    ///  - Build: a survey station for a layer its colony's body has but it has not surveyed, or a mantle/seabed mine for
    ///    a mineral in demand in the system that the faction can already read. Built the player's way: the colony's
    ///    construction site assembles it (<see cref="AddToConstructionQueueOrder.CreateAssemble(Entity, ComponentDesign)"/>)
    ///    from materials in its warehouse over construction days. Short materials get a buy-and-hold row and the job
    ///    is queued once they are in. It builds only from designs it already holds (no runtime designing), only where
    ///    <see cref="GeoSurveyLevels.InstallRefusal"/> allows, and only with the crew and power to run it. With no such
    ///    design, or no construction site, it does nothing.
    /// </summary>
    internal static class NpcGeoPlan
    {
        internal const int MaxMinesPerLayerPerColony = 4;

        public static void TickSystem(Game game, StarSystem system, DateTime now)
        {
            var byFaction = new SortedDictionary<int, List<Entity>>();
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (!IsNpc(game, colony.FactionOwnerID, out _))
                    continue;
                if (!byFaction.TryGetValue(colony.FactionOwnerID, out var list))
                    byFaction[colony.FactionOwnerID] = list = new List<Entity>();
                list.Add(colony);
            }

            foreach (var (factionId, colonies) in byFaction)
            {
                IsNpc(game, factionId, out var info);
                colonies.Sort((a, b) => a.Id.CompareTo(b.Id));
                // A faction with a brain (docs/plans/ai-faction-goals-proposal.md 5.5): its Research and Economy goals use
                // NextTech, StationCandidates and MineCandidates as tools, through player commands. Only the holds are settled here.
                if (Pulsar4X.Factions.Ai.FactionAi.HasBrain(game, factionId))
                {
                    SettleConstructionHolds(game, colonies);
                    continue;
                }
                StaffLabs(game, factionId);
                ResearchStep(game, factionId, info!, colonies);
                ClearHoldTouches(colonies);
                BuildStep(game, system, factionId, info!, colonies, now);
                SettleConstructionHolds(game, colonies);
            }
        }

        internal static bool IsNpc(Game game, int factionId, out FactionInfoDB? info)
        {
            info = null;
            if (factionId == game.LocalHumanFactionId)
                return false;
            if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out info))
                return false;
            return info.AutoHires;
        }

        /// <summary>
        /// Daily pass: raise a still-short buy to the listed (or seed) ask through the player's market command,
        /// and clear a construction hold once the job no longer needs it. RequestHold opens the bid at
        /// <see cref="StockRules.OpeningBid"/> (the player's rule); this re-opens it if the best ask has since risen.
        /// </summary>
        internal static void TickHolds(Game game, StarSystem system)
        {
            if (game == null || system == null)
                return;
            var colonies = new List<Entity>();
            foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                if (!IsNpc(game, colony.FactionOwnerID, out _))
                    continue;
                colonies.Add(colony);
            }
            if (colonies.Count == 0)
                return;
            SettleConstructionHolds(game, colonies);
            EscalateWarehouseBuys(game, colonies);
        }

        /// <summary>The colony's own daily market pass: raise still-short buys, then the market can fill them this pass.</summary>
        internal static void TickHoldsForColony(Game game, Entity colony)
        {
            if (game == null || colony == null || !IsNpc(game, colony.FactionOwnerID, out _))
                return;
            SettleConstructionHolds(game, new[] { colony });
            EscalateWarehouseBuys(game, new[] { colony });
        }

        static bool IsCharteredCompany(Game game, int factionId)
            => game.NpcCompanies?.Spawned != null && game.NpcCompanies.Spawned.Any(c => c.FactionId == factionId);

        static void ClearHoldTouches(IReadOnlyList<Entity> colonies)
        {
            foreach (var colony in colonies)
            {
                if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site))
                    continue;
                foreach (var hold in site.MaterialHolds.Values)
                    hold.Touched = false;
            }
        }

        // ------------------------------------------------------------------ research

        internal static string? NextTech(FactionInfoDB info, IReadOnlyList<Entity> colonies)
        {
            var bodies = colonies
                .Select(c => (c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity)
                .Where(b => b != null && b.IsValid)
                .ToList();

            bool Open(string id) => info.Data.Techs.TryGetValue(id, out var t) && t.Level < t.MaxLevel;

            // Crust survey first: it is the gateway to the layer stations.
            if (Open(GeoSurveyLevels.CrustSurveyTechId) && bodies.Count > 0)
                return GeoSurveyLevels.CrustSurveyTechId;

            foreach (var layer in MiningHelper.Layers.Where(l => l != DepositLayer.Crust))
            {
                string survey = GeoSurveyLevels.SurveyTechId(layer);
                if (Open(survey) && info.Data.Techs[survey].Level == 0
                    && bodies.Any(b => GeoSurveyLevels.CanSurveyLayer(b, layer)))
                    return survey;
            }

            // Mining techs for layers the faction mines.
            foreach (var layer in MiningHelper.Layers)
            {
                string mining = MiningHelper.MiningTechId(layer);
                if (Open(mining) && colonies.Any(c => Mines(c, layer)))
                    return mining;
            }
            return null;
        }

        static bool Mines(Entity colony, DepositLayer layer)
            => colony.TryGetDataBlob<MiningDB>(out var db) && db.BaseRate(layer).Values.Any(v => v > 0);

        static void ResearchStep(Game game, int factionId, FactionInfoDB info, IReadOnlyList<Entity> colonies)
        {
            string? id = NextTech(info, colonies);
            if (id == null || AddTechToQueueOrder.QueueRefusal(info.Data, id) != null || !info.Data.IsResearchable(id))
                return;
            var labs = Labs(game, factionId);
            // Already being researched somewhere (this or another system's planner queued it): wait for it.
            // Staffing ran first this pass, so an empty chair is retried even while the tech stays queued.
            if (labs.Any(l => (l.TryGetDataBlob<ResearcherDB>(out var researcherDB) ? researcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue.Contains(id)))
                return;
            var lab = labs.FirstOrDefault(l => !(l.TryGetDataBlob<ResearcherDB>(out var lResearcherDB) ? lResearcherDB : throw new KeyNotFoundException(nameof(ResearcherDB))).TechQueue.TryPeek(out _));
            if (lab == null)
                return;
            game.OrderHandler.HandleOrder(AddTechToQueueOrder.Create(lab, id));
        }

        /// <summary>
        /// For every lab of the faction with no commander in the chair: seat a free scientist, or hire a lab
        /// technician from the colony's candidate pool through <see cref="HireCandidateCommand"/> (the player's
        /// recruitment path). The housed start-game Scientist team is not a lab chair.
        /// </summary>
        internal static void StaffLabs(Game game, int factionId)
        {
            if (!game.Factions.TryGetValue(factionId, out var faction))
                return;
            foreach (var lab in Labs(game, factionId))
            {
                if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (researcher.ScientistId >= 0)
                    continue;
                SeatScientist(game, lab, factionId);
                if (!lab.TryGetDataBlob<ResearcherDB>(out var labResearcherDB)) throw new KeyNotFoundException(nameof(ResearcherDB));
                if (labResearcherDB.ScientistId >= 0)
                    continue;
                if (lab.Manager == null || !lab.Manager.TryGetEntityById(researcher.LocationId, out var colony)
                    || !colony.HasDataBlob<ColonyInfoDB>()
                    || !colony.TryGetDataBlob<CandidatePoolDB>(out var pool)
                    || pool.Candidates.Count == 0)
                    continue;
                int candidateId = pool.Candidates[0].Id;
                new CommandTranslator(game).Translate(faction, colony,
                    new HireCandidateCommand(colony.Id, candidateId, Pulsar4X.Api.HireRole.LabTechnician));
            }
        }

        /// <summary>The faction's labs in every system, in id order.</summary>
        internal static List<Entity> Labs(Game game, int factionId)
            => game.Systems
                .SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>())
                .Where(l => l.FactionOwnerID == factionId && l.IsValid)
                .OrderBy(l => l.Id)
                .ToList();

        /// <summary>Seat an unassigned scientist of the faction in an empty lab, as the player would.</summary>
        static void SeatScientist(Game game, Entity lab, int factionId)
        {
            if (!lab.TryGetDataBlob<ResearcherDB>(out var researcher)) throw new KeyNotFoundException(nameof(ResearcherDB));
            if (researcher.ScientistId >= 0 || lab.Manager == null)
                return;
            var free = game.Systems
                .SelectMany(sys => sys.GetAllEntitiesWithDataBlob<CommanderDB>())
                .Where(c => c.FactionOwnerID == factionId)
                .Select(c => (Entity: c, Db: c.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))))
                .Where(c => c.Db.Type == DataStructures.CommanderTypes.Scientist && c.Db.AssignedTo < 0)
                .OrderBy(c => c.Entity.Id)
                .Select(c => c.Entity)
                .FirstOrDefault();
            if (free != null)
                lab.Manager.Game.OrderHandler.HandleOrder(AssignScientistOrder.Create(lab, free.Id));
        }

        // ------------------------------------------------------------------ building

        static void BuildStep(Game game, StarSystem system, int factionId, FactionInfoDB info, IReadOnlyList<Entity> colonies, DateTime now)
        {
            foreach (var colony in colonies)
            {
                if (TryBuildStation(game, factionId, info, colony) || TryBuildMine(game, system, info, colony))
                    return;
            }
        }

        static bool LayerTechOpen(FactionInfoDB info, DepositLayer layer)
            => info.Data.Techs.TryGetValue(GeoSurveyLevels.SurveyTechId(layer), out var t) && t.Level >= 1;

        static bool TryBuildStation(Game game, int factionId, FactionInfoDB info, Entity colony)
        {
            foreach (var design in StationCandidates(game, factionId, info, colony))
            {
                if (TryQueueBuild(game, info, colony, design))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The survey stations this colony could use, layer by layer: a layer its body has, the faction's survey tech for it,
        /// not yet surveyed by the faction, and no station for it already. The brain's Economy goal reads this list.
        /// </summary>
        internal static IEnumerable<ComponentDesign> StationCandidates(Game game, int factionId, FactionInfoDB info, Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyColonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var body = colonyColonyInfoDB.PlanetEntity;
            if (body == null || !body.IsValid)
                yield break;
            // A body with no survey record yet (Earth, a scenario colony) gets one when its first station runs.
            body.TryGetDataBlob<GeoSurveyableDB>(out var geo);
            body.TryGetDataBlob<MineralsDB>(out var bodyMinerals);
            colony.TryGetDataBlob<GroundSurveyAbilityDB>(out var ability);

            foreach (var layer in MiningHelper.Layers)
            {
                if (!LayerTechOpen(info, layer) || !GeoSurveyLevels.CanSurveyLayer(body, layer))
                    continue;
                bool needs = geo != null
                    ? GeoSurveyLevels.LayerNeedsSurvey(geo, factionId, layer, game)
                    : layer != DepositLayer.Crust && !GeoSurveyLevels.LayerKnownTo(bodyMinerals, layer, info.FactionMask);
                if (!needs)
                    continue;
                if (ability != null && ability.SpeedFor(layer) > 0)
                    continue;
                var design = FindStation(info, layer);
                if (design != null)
                    yield return design;
            }
        }

        internal static ComponentDesign? FindStation(FactionInfoDB info, DepositLayer layer)
        {
            foreach (var (_, design) in info.ComponentDesigns.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (design != null && LocalConstructionJob.ResearchRefusal(info, design) == null && design.TryGetAttribute<GroundSurveyAtb>(out var atb)
                    && atb.Speed > 0
                    && GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) && parsed == layer)
                    return design;
            }
            return null;
        }

        static bool TryBuildMine(Game game, StarSystem system, FactionInfoDB info, Entity colony)
        {
            foreach (var design in MineCandidates(system, info, colony))
            {
                if (TryQueueBuild(game, info, colony, design))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Mantle and seabed mines this colony could add, biggest unmet system demand first: a layer the faction has surveyed,
        /// a deposit it can read, fewer than <see cref="MaxMinesPerLayerPerColony"/> mines there. The brain's Economy goal reads this list.
        /// </summary>
        internal static IEnumerable<ComponentDesign> MineCandidates(StarSystem system, FactionInfoDB info, Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var body = colonyInfoDB.PlanetEntity;
            if (body == null || !body.IsValid || !body.TryGetDataBlob<MineralsDB>(out var minerals))
                yield break;
            foreach (var layer in MiningHelper.Layers.Where(l => l != DepositLayer.Crust))
            {
                if (!LayerTechOpen(info, layer) || !GeoSurveyLevels.CanSurveyLayer(body, layer))
                    continue;
                if (CountMines(colony, layer) >= MaxMinesPerLayerPerColony)
                    continue;

                // Minerals the faction can read on this layer and that the system wants, biggest unmet need first.
                var wanted = new List<(string Id, double Unmet)>();
                foreach (var (mineralId, deposit) in minerals.For(layer))
                {
                    if (!MiningHelper.LayerIsKnown(deposit, info.FactionMask) || (deposit.Amount.For(info.FactionMask) ?? 0) <= 0)
                        continue;
                    string? cargoId = CargoIdOf(info, mineralId);
                    if (cargoId == null)
                        continue;
                    double unmet = FactionSpawner.UnmetQuantityPerDay(system, cargoId);
                    if (unmet > 0 && !HasMineFor(colony, layer, cargoId))
                        wanted.Add((cargoId, unmet));
                }
                foreach (var (cargoId, _) in wanted.OrderByDescending(w => w.Unmet).ThenBy(w => w.Id, StringComparer.Ordinal))
                {
                    var design = FindMine(info, cargoId, layer);
                    if (design != null)
                        yield return design;
                }
            }
        }

        static string? CargoIdOf(FactionInfoDB info, int mineralId)
        {
            foreach (var mineral in info.Data.CargoGoods.GetMineralsList())
                if (mineral.ID == mineralId)
                    return mineral.UniqueID;
            return null;
        }

        internal static ComponentDesign? FindMine(FactionInfoDB info, string cargoId, DepositLayer layer)
        {
            foreach (var (_, design) in info.ComponentDesigns.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (design == null || LocalConstructionJob.ResearchRefusal(info, design) != null || !design.TryGetAttribute<MineResourcesAtbDB>(out var atb))
                    continue;
                if (GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) && parsed == layer
                    && FactionSpawner.MainMineral(atb) == cargoId)
                    return design;
            }
            return null;
        }

        static bool HasMineFor(Entity colony, DepositLayer layer, string cargoId)
        {
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return false;
            foreach (var (design, amount) in instances.DesignsAndComponentCount)
            {
                if (amount <= 0 || !design.TryGetAttribute<MineResourcesAtbDB>(out var atb))
                    continue;
                if (!GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) || parsed != layer)
                    continue;
                if (FactionSpawner.MainMineral(atb) == cargoId
                    || (atb.ResourcesPerEconTick != null && atb.ResourcesPerEconTick.ContainsKey(cargoId)))
                    return true;
            }
            return false;
        }

        static int CountMines(Entity colony, DepositLayer layer)
        {
            int count = 0;
            if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
                return 0;
            foreach (var (design, amount) in instances.DesignsAndComponentCount)
            {
                if (design.TryGetAttribute<MineResourcesAtbDB>(out var atb)
                    && GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) && parsed == layer)
                    count += amount;
            }
            return count;
        }

        /// <summary>
        /// Queue one unit on the colony's own construction site, as the player's Construction tab does. True when a
        /// job for this design is queued now or already waiting (this month's build step is used either way).
        /// False, with nothing queued, when it cannot be built here: refused for the body, no construction site,
        /// short of crew or power to run it, or short of materials (a buy-and-hold row is asked for those).
        /// </summary>
        internal static bool TryQueueBuild(Game game, FactionInfoDB info, Entity colony, ComponentDesign design)
        {
            if (GeoSurveyLevels.InstallRefusal(design, colony) != null)
                return false;
            if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site) || site.PointsPerDay <= 0)
                return false;
            if (site.BuildQueue.Any(j => j.Design?.UniqueID == design.UniqueID))
                return true;
            if (design.CrewReq > 0 && Workforce.Civilians(colony) < design.CrewReq)
                return false;
            if (design.TryGetAttribute<PowerConsumerAtb>(out var power) && power.Draw_kW > 0
                && colony.TryGetDataBlob<ColonyPowerDB>(out var grid) && grid.Balance_kW < power.Draw_kW)
                return false;

            // A queued assemble that is short of an input waits at the head and holds up the whole site, so the
            // NPC only queues with every material in its warehouse and asks the market for the rest.
            bool shortOfAny = false;
            colony.TryGetDataBlob<CargoStorageDB>(out var storage);
            foreach (var (resourceId, amount) in design.ResourceCosts ?? new Dictionary<string, long>())
            {
                if (amount <= 0)
                    continue;
                long held = storage != null && LocalConstructionProcessor.TryResolve(info, resourceId, out var cargoable)
                    ? storage.GetUnitsStored(cargoable, false)
                    : 0;
                if (held < amount)
                {
                    shortOfAny = true;
                    RecordConstructionHold(game, info, colony, site, resourceId, amount);
                }
            }
            if (shortOfAny)
                return false;

            return game.OrderHandler.HandleOrder(AddToConstructionQueueOrder.CreateAssemble(colony, design));
        }

        static void RecordConstructionHold(Game game, FactionInfoDB info, Entity colony, LocalConstructionDB site, string resourceId, long amount)
        {
            var existingRule = StockRules.Get(colony, resourceId);
            if (!site.MaterialHolds.TryGetValue(resourceId, out var hold))
            {
                hold = new ConstructionMaterialHold { PreviousMarketMin = existingRule?.MarketMin };
                site.MaterialHolds[resourceId] = hold;
            }
            hold.Units = Math.Max(hold.Units, amount);
            hold.Touched = true;
            FactionSpawner.RequestHold(game, colony, info, resourceId, amount);
            hold.AppliedMarketMin = StockRules.Get(colony, resourceId)?.MarketMin;
        }

        /// <summary>
        /// After the month's build step: raise the bid (the player's SetMarketPolicyCommand) on a still-short
        /// construction hold, or restore the previous stock range when the site no longer needs the input.
        /// </summary>
        internal static void SettleConstructionHolds(Game game, IReadOnlyList<Entity> colonies)
        {
            foreach (var colony in colonies)
            {
                if (!colony.TryGetDataBlob<LocalConstructionDB>(out var site) || site.MaterialHolds.Count == 0)
                    continue;
                if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                    || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;

                var needed = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var job in site.BuildQueue)
                {
                    if (job.ResourcesRemaining == null)
                        continue;
                    foreach (var (id, remaining) in job.ResourcesRemaining)
                    {
                        if (remaining > 0)
                            needed[id] = needed.GetValueOrDefault(id) + remaining;
                    }
                }

                colony.TryGetDataBlob<CargoStorageDB>(out var storage);
                foreach (var (id, hold) in site.MaterialHolds.ToList())
                {
                    long queueNeed = needed.GetValueOrDefault(id);
                    long stock = 0;
                    if (storage != null && LocalConstructionProcessor.TryResolve(info, id, out var cargoable))
                        stock = storage.GetUnitsStored(cargoable, false);
                    if (queueNeed > 0)
                        hold.SeenInQueue = true;

                    // Keep the hold while a queued job still needs the input, or while this month's build
                    // step asked for it and that job has not yet been queued. If we're short, raise the bid
                    // the way a player would (SetMarketPolicy to the listed or seed ask).
                    if (queueNeed > 0 || (hold.Touched && !hold.SeenInQueue))
                    {
                        if (stock < Math.Max(queueNeed, hold.Units))
                            EscalateHoldBid(game, colony, info, id, hold.Units);
                        continue;
                    }
                    ReleaseConstructionHold(game, colony, site, id, hold);
                }
            }
        }

        static long PolicyMax(MarketPolicyRow? row, long min)
            => Math.Max(row?.Max ?? 0, min); // SetMarketPolicyCommand refuses Max < Min; 0 means unset.

        /// <summary>
        /// A warehouse MarketMin that is still short (recipe inputs from SeedInputBuys, or any other player-style
        /// hold): raise the bid to the listed or seed ask. The player has no further auto-escalation beyond that.
        /// </summary>
        static void EscalateWarehouseBuys(Game game, IReadOnlyList<Entity> colonies)
        {
            foreach (var colony in colonies)
            {
                // Only chartered companies: bloc demand rows use BidFactor/Premium, and SetMarketPolicyCommand
                // replaces the whole row. Leave Luna Concord and Ceres Depot alone.
                if (!IsCharteredCompany(game, colony.FactionOwnerID))
                    continue;
                if (!colony.TryGetDataBlob<ColonyStockRulesDB>(out var rules) || rules.Rules.Count == 0)
                    continue;
                if (!game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                    || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                    continue;
                foreach (var rule in rules.Rules.Values)
                {
                    if (rule.MarketMin is not long min || min <= 0)
                        continue;
                    if (!info.Data.CargoGoods.Contains(rule.CargoId))
                        continue;
                    var cargo = info.Data.CargoGoods.GetAny(rule.CargoId);
                    if (cargo == null)
                        continue;
                    if (MarketBook.Stock(colony, cargo) >= min)
                        continue;
                    EscalateHoldBid(game, colony, info, rule.CargoId, min);
                }
            }
        }

        static void EscalateHoldBid(Game game, Entity colony, FactionInfoDB info, string cargoId, long units)
        {
            if (!colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy))
            {
                policy = new ColonyMarketPolicyDB();
                colony.SetDataBlob(policy);
            }
            // Same first step as the player's market pass: an auto-priced row opened at StockRules.OpeningBid.
            // A charter policy row may already exist with Bid 0 (not AutoPriced); seed the player's bid
            // through SetMarketPolicyCommand in that case.
            if (!policy.Rows.TryGetValue(cargoId, out var row) || row.Bid <= 0)
            {
                StockRules.AddSellRows(colony, policy);
                if (policy.Rows.TryGetValue(cargoId, out row) && row.Bid > 0)
                    return;
                decimal seedAsk = EnergyPricing.SeedAsk(game, info, cargoId);
                decimal seedBid = StockRules.OpeningBid(game, colony, info, cargoId);
                if (seedBid <= 0)
                    return;
                long min = Math.Max(row?.Min ?? 0, units);
                FactionSpawner.Issue(game, colony, new SetMarketPolicyCommand(
                    colony.Id, cargoId, min, PolicyMax(row, min), AutoProduce: row?.AutoProduce ?? false,
                    Ask: (row != null && row.Ask > 0) ? row.Ask : seedAsk, Bid: seedBid));
                return;
            }
            decimal ask = row.Ask > 0 ? row.Ask : EnergyPricing.SeedAsk(game, info, cargoId);
            // The prices move: re-open at the best available ask now (same rule as the player's opening bid).
            decimal target = StockRules.OpeningBid(game, colony, info, cargoId);
            if (target <= 0 || row.Bid >= target)
                return; // already at the best ask; the player has no further auto-escalation.
            long policyMin = Math.Max(row.Min, units);
            FactionSpawner.Issue(game, colony, new SetMarketPolicyCommand(
                colony.Id, cargoId, policyMin, PolicyMax(row, policyMin), AutoProduce: row.AutoProduce,
                Ask: ask > 0 ? ask : target, Bid: target));
        }


        static void ReleaseConstructionHold(Game game, Entity colony, LocalConstructionDB site, string cargoId, ConstructionMaterialHold hold)
        {
            var existing = StockRules.Get(colony, cargoId);
            if (existing != null && existing.MarketMin == hold.AppliedMarketMin)
            {
                FactionSpawner.Issue(game, colony, new SetStockRangeCommand(
                    colony.Id, cargoId, hold.PreviousMarketMin, existing.Min, existing.IndustryMax, existing.Max));
            }
            site.MaterialHolds.Remove(cargoId);
        }
    }
}
