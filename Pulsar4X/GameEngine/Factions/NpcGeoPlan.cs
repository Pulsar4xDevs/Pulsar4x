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
                ResearchStep(game, factionId, info!, colonies);
                BuildStep(game, system, factionId, info!, colonies, now);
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

        // ------------------------------------------------------------------ research

        internal static string? NextTech(FactionInfoDB info, IReadOnlyList<Entity> colonies)
        {
            var bodies = colonies
                .Select(c => c.GetDataBlob<ColonyInfoDB>().PlanetEntity)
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
            if (labs.Any(l => l.GetDataBlob<ResearcherDB>().TechQueue.Contains(id)))
                return;
            var lab = labs.FirstOrDefault(l => !l.GetDataBlob<ResearcherDB>().TechQueue.TryPeek(out _));
            if (lab == null)
                return;
            SeatScientist(lab, factionId);
            game.OrderHandler.HandleOrder(AddTechToQueueOrder.Create(lab, id));
        }

        /// <summary>The faction's labs in every system, in id order.</summary>
        internal static List<Entity> Labs(Game game, int factionId)
            => game.Systems
                .SelectMany(s => s.GetAllEntitiesWithDataBlob<ResearcherDB>())
                .Where(l => l.FactionOwnerID == factionId && l.IsValid)
                .OrderBy(l => l.Id)
                .ToList();

        /// <summary>Seat an unassigned scientist of the faction in an empty lab, as the player would.</summary>
        static void SeatScientist(Entity lab, int factionId)
        {
            var researcher = lab.GetDataBlob<ResearcherDB>();
            if (researcher.ScientistId >= 0 || lab.Manager == null)
                return;
            var free = lab.Manager.GetAllEntitiesWithDataBlob<CommanderDB>()
                .Where(c => c.FactionOwnerID == factionId)
                .Select(c => (Entity: c, Db: c.GetDataBlob<CommanderDB>()))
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
            var body = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
            if (body == null || !body.IsValid)
                return false;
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
                if (design != null && TryQueueBuild(game, info, colony, design))
                    return true;
            }
            return false;
        }

        internal static ComponentDesign? FindStation(FactionInfoDB info, DepositLayer layer)
        {
            foreach (var (_, design) in info.ComponentDesigns.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (design != null && design.TryGetAttribute<GroundSurveyAtb>(out var atb)
                    && atb.Speed > 0
                    && GeoSurveyLevels.TryParseLayer(atb.Layer, out var parsed) && parsed == layer)
                    return design;
            }
            return null;
        }

        static bool TryBuildMine(Game game, StarSystem system, FactionInfoDB info, Entity colony)
        {
            var body = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
            if (body == null || !body.IsValid || !body.TryGetDataBlob<MineralsDB>(out var minerals))
                return false;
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
                    if (design != null && TryQueueBuild(game, info, colony, design))
                        return true;
                }
            }
            return false;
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
                if (design == null || !design.TryGetAttribute<MineResourcesAtbDB>(out var atb))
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
                    FactionSpawner.RequestHold(game, colony, info, resourceId, amount);
                }
            }
            if (shortOfAny)
                return false;

            return game.OrderHandler.HandleOrder(AddToConstructionQueueOrder.CreateAssemble(colony, design));
        }
    }
}
