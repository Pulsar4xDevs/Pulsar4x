using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Api;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// Recomputes a colony's <see cref="ColonyPowerDB"/> from its installations, population
    /// and body, following the InfrastructureProcessor pattern. Runs when installations change
    /// (ReCalcProcessor) and once a day (<see cref="ColonyPowerHotloopProcessor"/>), so population
    /// and the sun's distance stay current. The daily pass also burns fuel, charges and draws
    /// the grid batteries, and enforces tiers.
    /// </summary>
    public static class ColonyPowerProcessor
    {
        /// <summary>
        /// Life support per person on a garden world (colony cost 0), kW: the survival share of household power
        /// (refrigeration, water, minimum heating, cooling and lighting). The game's
        /// <see cref="GameSettings.ColonyGardenLifeSupport_kWPerPerson"/> overrides it.
        /// </summary>
        public const double LifeSupportBase_kWPerColonist = GameSettings.DefaultColonyGardenLifeSupport_kWPerPerson;

        /// <summary>
        /// Base life support per person on a sealed world (colony cost above 0), kW, before the hostility term
        /// (<see cref="GameSettings.ColonySealedLifeSupport_kWPerPerson"/>).
        /// </summary>
        public const double LifeSupportSealed_kWPerColonist = GameSettings.DefaultColonySealedLifeSupport_kWPerPerson;

        /// <summary>
        /// Extra life support per colonist per point of the species' colony cost on this body
        /// (0 on a garden world, capped at 3), kW, times the life-support tech factor. Colony cost is what
        /// sets how much infrastructure a person needs (PopulationProcessor: max pop = support / colony cost).
        /// </summary>
        public const double LifeSupportHostile_kWPerColonistPerCost = GameSettings.DefaultColonyHostileLifeSupport_kWPerPersonPerCost;

        /// <summary>
        /// The share of a day the sun is up in the colony band, about a half: the day average of a sun-tracking solar farm
        /// over its full output. Colonies work out their own day and night (<see cref="ColonySunlight"/>); this is the
        /// estimate for a body with no colony yet (the designer's preview).
        /// </summary>
        public const double SolarDayFraction = 0.5;

        /// <summary>Oxygen partial pressure a combustion plant needs from the air, atm.</summary>
        public const double MinOxygen_atm = 0.1;

        public const string LifeSupportLineId = "life-support";

        public const double SecondsPerDay = 86400;

        public const string NoOxygenNote = "No oxygen in the atmosphere";

        public const string OutOfFuelNote = "Out of fuel";

        /// <summary>
        /// Days of full-load fuel scenario colonies are seeded with. The market no longer holds this much back:
        /// see <see cref="FuelReserveBurnDays"/>.
        /// </summary>
        public const double FuelReserveDays = 730;

        /// <summary>
        /// Days of the fuel the plants actually burnt in the last daily pass that a colony keeps for them: the
        /// market holds it back from sale and bids for the shortfall. Sized on real burn, not nameplate, so a
        /// colony whose plants are far bigger than its load sells its surplus instead of hoarding years of fuel.
        /// </summary>
        public const double FuelReserveBurnDays = 90;

        /// <summary>
        /// Floor under the fuel reserve, in days of the burn the plants would have at the colony's current demand
        /// (never more than their full-load burn). Keeps a starter buffer for new or idle plants, and a bid for
        /// fuel when the plants ran dry and burnt nothing.
        /// </summary>
        public const double FuelReserveFloorDays = 14;

        /// <summary>
        /// Share of its installed load a production line (factory, refinery, shipyard) draws with nothing to
        /// build: lights, HVAC, controls, machine tools kept warm. Power balance pass, 5 Dec 2026 (second
        /// version): a line's Power Draw is its installed load, which a busy line draws in full, and idle it
        /// draws this fifth of it, the same share as an idle lab (<see cref="ResearchIdleShare"/>). It was 10 %
        /// of a much smaller figure. How much work the line can do in a day is a separate number, the process
        /// capacity (<see cref="PowerConsumerAtb.ProcessCapacity_kW"/>), which caps its daily energy
        /// (IndustryTools.LineEnergyBudget_kWh), so a bigger installed load does not change throughput.
        /// </summary>
        public const double IndustryIdleShare = 0.2;

        /// <summary>
        /// A working lab's draw multiplier at a funding level (power balance, 5 Dec 2026): about half the
        /// lab (building services, compute, instruments) does not scale with the money spent, the other
        /// half (staff, bench equipment, sample handling) scales with the research points the funding buys
        /// (<see cref="Pulsar4X.Technology.ResearchProcessor.GetFundingPointModifier"/>, 1 to 5), so
        /// 1, 1.5, 2, 2.5 and 3 times the nameplate. Funding 0 and idle labs use 1: the idle share applies.
        /// </summary>
        public static double LabFundingDrawFactor(byte fundingLevel)
            => fundingLevel == 0 ? 1 : 0.5 + 0.5 * Pulsar4X.Technology.ResearchProcessor.GetFundingPointModifier(fundingLevel);

        /// <summary>
        /// Share of its nameplate a research lab draws with no project (empty tech queue or no
        /// funding). 20 %, the same idle share as a factory or other production line
        /// (<see cref="IndustryIdleShare"/>).
        /// </summary>
        public const double ResearchIdleShare = 0.2;

        /// <summary>
        /// Share of its nameplate a mine draws with nothing it can mine and store: no deposit of any
        /// mineral it extracts left on the body, or no room in the colony's stores for any of them.
        /// Dewatering, ventilation and site lighting stay on. 20 %, the same idle share as a lab or a
        /// production line (power balance, 5 Dec 2026).
        /// </summary>
        public const double MiningIdleShare = 0.2;

        /// <summary>Share of its nameplate a construction office draws with an empty queue: 20 %, the same
        /// idle share as a lab or a production line (power balance, 5 Dec 2026).</summary>
        public const double ConstructionIdleShare = 0.2;

        /// <summary>
        /// Share of its nameplate a survey station draws with nothing left to survey on
        /// this body, or when the body cannot take that layer (no mantle, no ocean).
        /// </summary>
        public const double SurveyIdleShare = 0.1;

        public const string ScrappingLineId = "scrapping";

        /// <summary>
        /// Refreshes demand when a facility's idle/working state (mines, labs, construction offices)
        /// differs from what the last <see cref="Recalc"/> used, e.g. after the stores filled up or
        /// a deposit ran out. Cheap when nothing flipped: no recalc.
        /// </summary>
        public static void RefreshIfIdleStateChanged(Entity? colonyEntity)
        {
            if (colonyEntity == null || !colonyEntity.IsValid || colonyEntity.Manager == null
                || !colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                return;
            if (IdleStateKey(colonyEntity) != power.IdleStateKey)
                Recalc(colonyEntity);
        }

        /// <summary>
        /// Instant refresh for a lab's project or funding change: the lab's colony
        /// (<see cref="Pulsar4X.Technology.ResearcherDB.LocationId"/>) is recalculated.
        /// </summary>
        public static void RefreshLab(Entity? labEntity, bool onlyIfIdleStateChanged = false)
        {
            if (labEntity?.Manager == null
                || !labEntity.TryGetDataBlob<Pulsar4X.Technology.ResearcherDB>(out var researcher)
                || !labEntity.Manager.TryGetEntityById(researcher.LocationId, out var colony))
                return;
            if (onlyIfIdleStateChanged)
                RefreshIfIdleStateChanged(colony);
            else
                RefreshDemand(colony);
        }

        /// <summary>
        /// Idle share of one facility, or null when it is working (or has no idle state).
        /// Production lines are handled by <see cref="ProductionDraw_kW"/>.
        /// </summary>
        internal static double? IdleShare(Entity colonyEntity, ComponentDesign design, ComponentInstance facility)
        {
            if (design.TryGetAttribute<Pulsar4X.Technology.ResearchPointsAtbDB>(out _))
                return LabWorking(colonyEntity, facility) ? null : ResearchIdleShare;
            if (design.TryGetAttribute<Pulsar4X.Industry.MineResourcesAtbDB>(out var mine))
            {
                if (!MineWorking(colonyEntity, mine))
                    return MiningIdleShare;
                return Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity)
                    ? PausedShare(MiningIdleShare, Pulsar4X.Logistics.PassiveStock.MineRunning(colonyEntity, mine)) : null;
            }
            if (design.TryGetAttribute<AtmosphereProcessorAtb>(out _))
                return Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity)
                    ? PausedShare(IndustryIdleShare, Pulsar4X.Logistics.PassiveStock.AirRunning(colonyEntity)) : null;
            if (design.TryGetAttribute<WaterPlantAtb>(out var water) && water.Kind == WaterPlantKind.Ice)
                return Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity)
                    ? PausedShare(IndustryIdleShare, Pulsar4X.Logistics.PassiveStock.IceRunning(colonyEntity)) : null;
            if (design.TryGetAttribute<Pulsar4X.Industry.ConstructionAtb>(out var construction))
                return ConstructionWorking(colonyEntity, construction) ? null : ConstructionIdleShare;
            if (design.TryGetAttribute<Pulsar4X.GeoSurveys.GroundSurveyAtb>(out var survey))
                return SurveyWorking(colonyEntity, survey) ? null : SurveyIdleShare;
            return null;
        }

        /// <summary>
        /// Draw share of a passive producer with <paramref name="running"/> of its outputs below their Make: the idle share when
        /// all are paused, in proportion between that and full when some are, null when none is.
        /// </summary>
        static double? PausedShare(double idle, double running)
            => running >= 1 ? null : idle + (1 - idle) * Math.Max(0, running);

        /// <summary>A lab works while its tech queue has a project and it is funded.</summary>
        internal static bool LabWorking(Entity colonyEntity, ComponentInstance lab)
        {
            if (colonyEntity.Manager == null
                || !colonyEntity.Manager.TryGetEntityById(lab.SpawnedEntityId, out var labEntity)
                || !labEntity.TryGetDataBlob<Pulsar4X.Technology.ResearcherDB>(out var researcher))
                return false;
            return researcher.TechQueue.Count > 0 && researcher.FundingLevel > 0;
        }

        /// <summary>
        /// A mine works while at least one mineral it extracts is still in the body's deposits and
        /// the colony has room to store it.
        /// </summary>
        internal static bool MineWorking(Entity colonyEntity, Pulsar4X.Industry.MineResourcesAtbDB mine)
        {
            if (mine.ResourcesPerEconTick == null
                || !colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var info)
                || info.PlanetEntity == null
                || !info.PlanetEntity.TryGetDataBlob<Pulsar4X.Industry.MineralsDB>(out var minerals)
                || !colonyEntity.TryGetDataBlob<CargoStorageDB>(out var storage)
                || colonyEntity.Manager?.Game == null
                || !colonyEntity.Manager.Game.Factions.TryGetValue(colonyEntity.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return false;
            foreach (var (mineralId, rate) in mine.ResourcesPerEconTick)
            {
                if (rate <= 0 || factionInfo.Data.CargoGoods.GetAny(mineralId) is not Pulsar4X.Industry.Mineral mineral)
                    continue;
                if (!minerals.Minerals.TryGetValue(mineral.ID, out var deposit)
                    || deposit.Amount.Actual <= 0 || deposit.Accessibility <= 0)
                    continue;
                if (!storage.TypeStores.ContainsKey(mineral.CargoTypeID) || storage.GetFreeUnitSpace(mineral) <= 0)
                    continue;
                return true;
            }
            return false;
        }

        /// <summary>A construction office works while the queue its points feed has a job.</summary>
        internal static bool ConstructionWorking(Entity colonyEntity, Pulsar4X.Industry.ConstructionAtb construction)
        {
            if (!colonyEntity.TryGetDataBlob<Pulsar4X.Industry.LocalConstructionDB>(out var queue))
                return false;
            bool installs = construction.ConstructionPoints.TryGetValue("installation", out int i) && i != 0;
            // Refits are jobs on the shipyard line now, so they never keep a construction office "working".
            return installs && queue.BuildQueue.Count > 0;
        }

        /// <summary>Every idle-capable facility's working (1) or idle (0) state, per enabled instance.</summary>
        internal static string IdleStateKey(Entity colonyEntity)
        {
            if (!colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB))
                return "";
            var sb = new System.Text.StringBuilder();
            foreach (var (design, _) in instancesDB.DesignsAndComponentCount)
            {
                if (!design.TryGetAttribute<PowerConsumerAtb>(out var consumer) || !(consumer.Draw_kW > 0))
                    continue;
                bool any = false;
                foreach (var c in instancesDB.GetComponentsBySpecificDesign(design.UniqueID))
                {
                    if (!c.IsEnabled)
                        continue;
                    var share = IdleShare(colonyEntity, design, c);
                    if (!any)
                    {
                        if (share == null && !IdleCapable(design)
                            && !(Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity)
                                 && (design.HasAttribute<AtmosphereProcessorAtb>() || design.TryGetAttribute<WaterPlantAtb>(out var plant) && plant.Kind == WaterPlantKind.Ice)))
                            break;
                        sb.Append(design.UniqueID).Append(':');
                        any = true;
                    }
                    if (share is double part && Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colonyEntity))
                        sb.Append(part.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append(',');
                    else
                        sb.Append(share == null ? '1' : '0');
                }
                if (any)
                    sb.Append(';');
            }
            return sb.ToString();
        }

        /// <summary>
        /// A survey station works while its layer still has unpaid work on this colony's
        /// body and the body can have that layer.
        /// </summary>
        internal static bool SurveyWorking(Entity colonyEntity, Pulsar4X.GeoSurveys.GroundSurveyAtb survey)
        {
            if (colonyEntity == null
                || !Pulsar4X.GeoSurveys.GeoSurveyLevels.TryParseLayer(survey.Layer, out var layer)
                || !colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var info)
                || info.PlanetEntity == null)
                return false;
            var body = info.PlanetEntity;
            if (!Pulsar4X.GeoSurveys.GeoSurveyLevels.CanSurveyLayer(body, layer))
                return false;
            var geo = body.TryGetDataBlob<Pulsar4X.GeoSurveys.GeoSurveyableDB>(out var existing)
                ? existing
                : null;
            // A body with no survey record still has crust/mantle/seabed work to do
            // (Earth); don't attach a record just to test idle state.
            if (geo == null)
                return Pulsar4X.GeoSurveys.GeoSurveyLevels.CanSurveyLayer(body, layer);
            return Pulsar4X.GeoSurveys.GeoSurveyLevels.LayerNeedsSurvey(geo, colonyEntity.FactionOwnerID, layer, colonyEntity.Manager?.Game);
        }

        static bool IdleCapable(ComponentDesign design)
            => design.TryGetAttribute<Pulsar4X.Technology.ResearchPointsAtbDB>(out _)
            || design.TryGetAttribute<Pulsar4X.Industry.MineResourcesAtbDB>(out _)
            || design.TryGetAttribute<Pulsar4X.Industry.ConstructionAtb>(out _)
            || design.TryGetAttribute<Pulsar4X.GeoSurveys.GroundSurveyAtb>(out _);

        /// <summary>
        /// Instant demand refresh, for a change to what the colony is building (an industry job
        /// queued, cancelled, edited, reordered or finished; an installation job queued, removed,
        /// reordered or finished). Runs <see cref="Recalc"/>, which only rebuilds the demand lines
        /// and the capacity-based satisfaction it already sets between daily passes: no fuel is
        /// burnt, no history is recorded and no event is raised, so the daily <see cref="RunDay"/>
        /// is unchanged. Does nothing for an entity with no grid (ships, colonies without a
        /// <see cref="ColonyPowerDB"/>), so it never creates one.
        /// </summary>
        public static void RefreshDemand(Entity? colonyEntity)
        {
            // A station's lines are loads on its own plant.
            if (colonyEntity is { IsValid: true } && Pulsar4X.Ships.Stations.IsStation(colonyEntity))
                LaserEngagement.EngagementChanged(colonyEntity);
            if (colonyEntity == null || !colonyEntity.IsValid || colonyEntity.Manager == null || !colonyEntity.HasDataBlob<ColonyPowerDB>())
                return;
            Recalc(colonyEntity);
        }

        /// <summary>
        /// What <see cref="ProductionDraw_kW"/> reads from the production lines: each line's head job
        /// of each industry type, with its build energy. Two equal keys give the same draw, so a daily
        /// industry pass only refreshes demand when the key changed.
        /// </summary>
        internal static string ProductionDrawKey(Pulsar4X.Industry.IndustryAbilityDB industry)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var (lineId, line) in industry.ProductionLines)
            {
                sb.Append(lineId).Append(':');
                foreach (var (type, _) in line.IndustryTypeRates)
                {
                    var job = HeadJob(line, type);
                    sb.Append(type).Append('=').Append(job == null ? "-" : job.JobID + "@" + job.EnergyPerPoint.ToString("R")).Append(',');
                }
                sb.Append(';');
            }
            return sb.ToString();
        }

        static Pulsar4X.Industry.IndustryJob? HeadJob(Pulsar4X.Industry.IndustryAbilityDB.ProductionLine line, string type)
            => line.Jobs.FirstOrDefault(j => j.TypeID == type
                && j.NumberCompleted < j.NumberOrdered
                && j.Status != Pulsar4X.DataStructures.IndustryJobStatus.MissingResources);

        public static void Recalc(Entity colonyEntity)
        {
            if (colonyEntity == null
                || colonyEntity.Manager == null
                || !colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfo)
                || !colonyEntity.TryGetDataBlob<ComponentInstancesDB>(out var instancesDB))
                return;

            if (!colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
            {
                power = new ColonyPowerDB();
                colonyEntity.SetDataBlob(power);
            }

            var consumers = new List<ColonyPowerConsumer>();
            var plants = new List<ColonyPowerPlant>();
            var demandByTier = new Dictionary<PowerTier, double>();
            var fuelAtFull = new Dictionary<string, double>();
            double generation = 0;
            double storeMax = 0;
            double maxCharge = 0, maxDischarge = 0, chargeLoss = 0;

            Entity body = colonyInfo.PlanetEntity;
            double atmosphereFactor = SolarAtmosphereFactor(body);
            // The coming day's sun at the colony: solar farms show their average over it.
            var sun = ColonySunlight.At(colonyEntity, body, colonyEntity.StarSysDateTime, SecondsPerDay);
            double solarPeak = 0;
            bool hasOxygen = HasAtmosphericOxygen(body);

            colonyEntity.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industry);
            double infraEfficiency = Pulsar4X.Industry.InfrastructureProcessor.GetEfficiency(colonyEntity);
            double energyFactor = EnergyTech.IndustrialEnergyFactor(colonyEntity);
            power.GridEfficiency = EnergyTech.GridEfficiency(colonyEntity);

            foreach (var (design, _) in instancesDB.DesignsAndComponentCount.ToList())
            {
                var enabled = instancesDB.GetComponentsBySpecificDesign(design.UniqueID).Where(c => c.IsEnabled).ToList();
                int count = enabled.Count;
                if (count == 0)
                    continue;
                // Sum of health (1 per undamaged instance). Damaged facilities draw and
                // generate in proportion to their health.
                double health = enabled.Sum(c => Math.Clamp((double)c.HealthPercent, 0, 1));

                if (design.TryGetAttribute<PowerConsumerAtb>(out var consumer) && consumer.Draw_kW > 0)
                {
                    // A lab's nameplate is what it would draw working at its current funding.
                    double nameplate = enabled.Sum(c => consumer.Draw_kW * Math.Clamp((double)c.HealthPercent, 0, 1)
                        * (design.TryGetAttribute<Pulsar4X.Technology.ResearchPointsAtbDB>(out _)
                            ? LabFundingFactor(colonyEntity, design, c) : 1));
                    double draw = enabled.Sum(c => FacilityDraw_kW(colonyEntity, industry, design, c, consumer.Draw_kW, infraEfficiency, energyFactor));
                    consumers.Add(new ColonyPowerConsumer(design.UniqueID, design.Name, consumer.Tier, count, draw, nameplate));
                    Add(demandByTier, consumer.Tier, draw);
                }

                if (design.TryGetAttribute<PowerPlantAtb>(out var plant))
                {
                    double nameplate = plant.Output_kW * count;
                    double output = plant.Output_kW * health;
                    double kgPerKJ = plant.Efficiency > 0 && plant.LHV_MJperKg > 0
                        ? 1 / (plant.Efficiency * plant.LHV_MJperKg * 1000)
                        : 0;
                    string? note = null;
                    if (plant.NeedsAtmosphericOxygen && !hasOxygen)
                    {
                        output = 0;
                        note = NoOxygenNote;
                    }
                    else if (kgPerKJ > 0 && FuelAvailable_kg(colonyEntity, power, plant.FuelId) <= 0)
                    {
                        output = 0;
                        note = OutOfFuelNote;
                    }
                    double fuelPerDay = output * kgPerKJ * SecondsPerDay;
                    if (fuelPerDay > 0)
                        Add(fuelAtFull, plant.FuelId, fuelPerDay);
                    generation += output;
                    plants.Add(new ColonyPowerPlant(design.UniqueID, design.Name, ColonyPowerPlantKind.Fuel, count,
                        output, nameplate, plant.FuelId, fuelPerDay, 0, note, kgPerKJ));
                }

                if (design.TryGetAttribute<EnergySolarGenerationAtb>(out var panel))
                {
                    // Full output with the sun up; the line shows the average over the coming day.
                    double one = SolarPanelOutput(colonyEntity, body, panel) * atmosphereFactor;
                    double peak = one * health;
                    double output = peak * sun.SunlitShare;
                    solarPeak += peak;
                    generation += output;
                    plants.Add(new ColonyPowerPlant(design.UniqueID, design.Name, ColonyPowerPlantKind.Solar, count,
                        output, one * count, null, 0, 0, null));
                }

                if (design.TryGetAttribute<EnergyStoreAtb>(out var battery) && battery.EnergyTypeID == power.EnergyTypeID)
                {
                    double store = battery.MaxStore * health;
                    storeMax += store;
                    // An unrated battery (a design from before battery rates) can fill or empty
                    // within a second: no practical limit and no loss.
                    maxCharge += battery.IsRated ? battery.MaxCharge_kW * health : store;
                    maxDischarge += battery.IsRated ? battery.MaxDischarge_kW * health : store;
                    chargeLoss += store * (1 - battery.ChargeEfficiency);
                    plants.Add(new ColonyPowerPlant(design.UniqueID, design.Name, ColonyPowerPlantKind.Battery, count,
                        0, 0, null, 0, store, null));
                }
            }

            double scrapping = Scrapping_kW(colonyEntity);
            if (scrapping > 0)
            {
                consumers.Add(new ColonyPowerConsumer(ScrappingLineId, "Scrapping", PowerTier.Industry, 1, scrapping, scrapping));
                Add(demandByTier, PowerTier.Industry, scrapping);
            }

            var (lifeSupport, colonists) = LifeSupport(colonyEntity, colonyInfo);
            if (lifeSupport > 0)
            {
                consumers.Insert(0, new ColonyPowerConsumer(LifeSupportLineId, "Life support", PowerTier.LifeSupport, 1, lifeSupport));
                Add(demandByTier, PowerTier.LifeSupport, lifeSupport);
            }

            // A fuel plant's average output over the last daily pass survives a recalc (which rebuilds the lines).
            var lastActual = new Dictionary<string, double>();
            foreach (var old in power.Plants)
                if (old.Kind == ColonyPowerPlantKind.Fuel && old.ActualOutput_kW is double actual)
                    lastActual[old.DesignId] = actual;
            for (int i = 0; i < plants.Count; i++)
                if (plants[i].Kind == ColonyPowerPlantKind.Fuel && lastActual.TryGetValue(plants[i].DesignId, out var kept))
                    plants[i] = plants[i] with { ActualOutput_kW = kept };

            power.Consumers = consumers
                .OrderBy(c => (int)c.Tier)
                .ThenByDescending(c => c.Draw_kW)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .ToList();
            power.Plants = plants;
            power.DemandByTier = demandByTier;
            power.FuelAtFull_kgPerDay = fuelAtFull;
            power.Generation_kW = generation;
            power.SolarPeak_kW = solarPeak;
            power.SunUp = sun.UpNow;
            power.SunlitShare = sun.SunlitShare;
            power.NextSunChange = sun.NextChange;
            power.StoreMax_kJ = storeMax;
            power.MaxCharge_kW = maxCharge;
            power.MaxDischarge_kW = maxDischarge;
            power.ChargeEfficiency = storeMax > 0 ? Math.Clamp(1 - chargeLoss / storeMax, 0.01, 1) : 1;
            // Batteries taken out or damaged lose the charge they can no longer hold.
            power.Stored_kJ = double.IsFinite(power.Stored_kJ) ? Math.Clamp(power.Stored_kJ, 0, storeMax) : 0;
            power.LifeSupport_kW = lifeSupport;
            power.LifeSupportColonists = colonists;
            power.Demand_kW = demandByTier.Values.Sum();
            // Between daily passes, satisfaction follows what the plants can give now, plus what the
            // batteries can give on average over a day, down the colony's priority order.
            power.TierSatisfaction = Dispatch(PriorityOrder(power), power.Delivered_kW, BatterySupply_kW(power, SecondsPerDay),
                ChargeWant_kW(power, SecondsPerDay), demandByTier).Shares;
            power.IdleStateKey = IdleStateKey(colonyEntity);
            power.LastRecalc = colonyEntity.StarSysDateTime;
        }

        /// <summary>
        /// One facility's draw, kW: a production line's from <see cref="ProductionDraw_kW"/>; a lab,
        /// mine or construction office its nameplate working and <see cref="IdleShare"/> of it idle;
        /// anything else its nameplate. Damaged facilities draw in proportion to their health. A farm line draws nothing while
        /// the colony's farms are paused (<see cref="ColonyNeeds.FarmsPaused"/>).
        /// </summary>
        internal static double FacilityDraw_kW(Entity colonyEntity, Pulsar4X.Industry.IndustryAbilityDB? industry,
            ComponentDesign design, ComponentInstance facility, double nameplatePerUnit_kW, double infraEfficiency, double energyFactor)
        {
            if (industry != null && industry.ProductionLines.TryGetValue(facility.UniqueID, out var line))
            {
                // Paused farms (a line that only farms) take nothing from the plants or the batteries.
                string agriculture = ColonyNeeds.Agriculture(colonyEntity);
                if (line.IndustryTypeRates.Count > 0 && line.IndustryTypeRates.Keys.All(type => type == agriculture)
                    && ColonyNeeds.FarmsPaused(colonyEntity))
                    return 0;
                return ProductionDraw_kW(industry, facility, nameplatePerUnit_kW, infraEfficiency, energyFactor);
            }
            double nameplate = nameplatePerUnit_kW * Math.Clamp((double)facility.HealthPercent, 0, 1);
            if (IdleShare(colonyEntity, design, facility) is double share)
                return nameplate * share;
            return nameplate * LabFundingFactor(colonyEntity, design, facility);
        }

        /// <summary>
        /// A lab's funding multiplier on its working draw (<see cref="LabFundingDrawFactor"/>);
        /// 1 for any other facility. Only called for a facility that is working.
        /// </summary>
        internal static double LabFundingFactor(Entity colonyEntity, ComponentDesign design, ComponentInstance facility)
        {
            if (!design.TryGetAttribute<Pulsar4X.Technology.ResearchPointsAtbDB>(out _)
                || colonyEntity.Manager == null
                || !colonyEntity.Manager.TryGetEntityById(facility.SpawnedEntityId, out var labEntity)
                || !labEntity.TryGetDataBlob<Pulsar4X.Technology.ResearcherDB>(out var researcher))
                return 1;
            return LabFundingDrawFactor(researcher.FundingLevel);
        }

        /// <summary>
        /// One production line's draw, kW: <see cref="IndustryIdleShare"/> of its installed load (the template's
        /// Power Draw x health) with no job running, and the whole load once any industry type has a job running.
        /// Industrial Energy Efficiency (<paramref name="energyFactor"/>, 1 at no tech, 0.8 at level 4) takes its
        /// share off the working part. How much work the line does is a separate matter, capped by its process capacity
        /// (<see cref="PowerConsumerAtb.ProcessCapacity_kW"/>, IndustryTools.LineEnergyBudget_kWh), so a heavy
        /// installed load does not change throughput. <paramref name="infraEfficiency"/> is unused here (it scaled the
        /// jobs' energy when the draw followed it) and kept for the callers' signature.
        /// </summary>
        internal static double ProductionDraw_kW(Pulsar4X.Industry.IndustryAbilityDB industry, ComponentInstance facility,
            double nameplatePerUnit_kW, double infraEfficiency, double energyFactor = 1)
        {
            double installed = nameplatePerUnit_kW * Math.Clamp((double)facility.HealthPercent, 0, 1);
            if (!industry.ProductionLines.TryGetValue(facility.UniqueID, out var line))
                return installed;
            bool busy = line.IndustryTypeRates.Keys.Any(type => HeadJob(line, type) is { EnergyPerPoint: > 0 });
            return busy
                ? installed * (IndustryIdleShare + (1 - IndustryIdleShare) * Math.Clamp(energyFactor, 0, 1))
                : installed * IndustryIdleShare;
        }

        /// <summary>
        /// Draw of the facility upgrades that scrap a site-built facility, kW: each queued job's
        /// <see cref="Pulsar4X.Industry.LocalConstructionJob.ScrapEnergy"/> spread over its points,
        /// for the points the colony will spend on it today.
        /// </summary>
        internal static double Scrapping_kW(Entity colonyEntity)
        {
            if (!colonyEntity.TryGetDataBlob<Pulsar4X.Industry.LocalConstructionDB>(out var construction))
                return 0;
            long pointsLeft = construction.PointsPerDay;
            double kWh = 0;
            foreach (var job in construction.BuildQueue)
            {
                if (pointsLeft <= 0)
                    break;
                long needed = Math.Max(0, job.PointCost - job.PointsAccumulated);
                long spend = Math.Min(pointsLeft, needed);
                pointsLeft -= spend;
                if (job.ScrapEnergy > 0 && job.PointCost > 0)
                    kWh += job.ScrapEnergy * spend / job.PointCost;
            }
            return kWh / 24;
        }

        /// <summary>
        /// The daily pass: recalc, then run the plants for one day against the demand.
        /// Solar is used first, then the grid batteries cover the shortfall of the tiers below
        /// <see cref="PowerPriority.BatteryDischarge"/> in the colony's priority order, and fuel plants share only what is
        /// still short at one load factor. Tiers a player put above Battery discharge get grid power only, so fuel plants
        /// may run for them before the batteries discharge. Fuel is never burnt to charge the batteries: they charge
        /// from spare solar only.
        /// Each fuel plant burns E / (η × LHV) from the colony stockpile; a fuel that runs
        /// short gives only what its stock covers and its plants stop. Spare delivered power
        /// charges the grid batteries (up to their rate, less the charge loss) and a shortfall
        /// draws them down first (the default priority order; <see cref="ColonyPowerDB.PriorityOrder"/>
        /// can move the tiers and both battery entries). Tier satisfaction is set from what was actually delivered plus
        /// the batteries' share, and events are raised for a new shortage and for a fuel that ran out.
        /// <para>A colony with solar farms runs the pass day and night apart (<see cref="ColonySunlight"/>): the window from
        /// now for <paramref name="seconds"/> is cut at each sunrise and sunset, the farms give their full output by day and
        /// nothing by night, and each segment is dispatched in turn with the batteries carrying their charge from one to the
        /// next. So a night is covered only as far as the batteries hold, however long the pass. The pass's figures (fuel
        /// burnt, battery rates, tier satisfaction) are the time-weighted sums and means of its segments.</para>
        /// </summary>
        public static void RunDay(Entity colonyEntity, double seconds = SecondsPerDay)
        {
            Recalc(colonyEntity);
            if (!colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                return;

            double demandGen = power.GridEfficiency > 0 ? power.Demand_kW / power.GridEfficiency : 0;
            double eta = power.ChargeEfficiency > 0 ? power.ChargeEfficiency : 1;
            var segments = power.SolarPeak_kW > 0 && seconds > 0
                ? ColonySunlight.At(colonyEntity, (colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity, colonyEntity.StarSysDateTime, seconds).Segments
                : new[] { new ColonySunlight.Segment(seconds, 0) };

            // Fuel plants grouped by fuel. A group whose stock cannot cover its share is
            // capped at what the stock gives, and the others pick up the slack.
            var groups = power.Plants
                .Where(p => p.Kind == ColonyPowerPlantKind.Fuel && p.Output_kW > 0)
                .GroupBy(p => p.FuelId ?? "")
                .Select(g => new FuelGroup(g.Key, g.ToList(), FuelAvailable_kg(colonyEntity, power, g.Key)))
                .ToList();
            // A fuel that is back in stock can warn again next time it runs out.
            power.FuelOut.RemoveWhere(id => FuelAvailable_kg(colonyEntity, power, id) > 0);

            var order = PriorityOrder(power);
            double generatedSum = 0, deliveredSum = 0, chargeSum = 0, dischargeSum = 0;
            var shareSum = new Dictionary<PowerTier, double>();
            Dictionary<PowerTier, double>? lastShares = null;
            foreach (var segment in segments)
            {
                double dt = segment.Seconds;
                // The batteries ask for what they can take in the segment: their charge rate, or less when the
                // room left fills sooner. Charging comes after the demand: plants run for it only with
                // capacity to spare, and it is not part of Demand_kW.
                double chargeWant = ChargeWant_kW(power, dt);
                double wantGen = demandGen + (power.GridEfficiency > 0 ? chargeWant / power.GridEfficiency : 0);
                double solar = power.SolarPeak_kW * segment.Sun;
                // Fuel plants make up only what solar and, for the tiers below Battery discharge, the batteries
                // cannot cover. The battery charge request is not part of it, so fuel is never burnt to charge.
                double fuelNeed = FuelNeedDelivered_kW(order, solar * power.GridEfficiency, BatterySupply_kW(power, dt), power.DemandByTier);
                double remaining = power.GridEfficiency > 0 ? fuelNeed / power.GridEfficiency : 0;

                var free = new List<FuelGroup>(groups);
                foreach (var g in groups)
                    g.Output_kW = 0;
                double fixedOutput = 0;
                double load = 0;
                while (true)
                {
                    double freeCap = free.Sum(g => g.Capacity_kW);
                    load = freeCap > 0 ? Math.Min(1, Math.Max(0, remaining - fixedOutput) / freeCap) : 0;
                    var shortGroups = free.Where(g => g.KgPerKJ > 0 && g.Capacity_kW * load * g.KgPerKJ * dt > g.Stock_kg).ToList();
                    if (shortGroups.Count == 0)
                        break;
                    foreach (var g in shortGroups)
                    {
                        g.Short = true;
                        g.Output_kW = dt > 0 ? g.Stock_kg / (g.KgPerKJ * dt) : 0;
                        fixedOutput += g.Output_kW;
                        free.Remove(g);
                    }
                }
                foreach (var g in free)
                    g.Output_kW = g.Capacity_kW * load;

                double fuelOutput = 0;
                foreach (var g in groups)
                {
                    fuelOutput += g.Output_kW;
                    g.OutputSum_kWs += g.Output_kW * dt;
                    double kg = Math.Min(g.Stock_kg, g.Output_kW * g.KgPerKJ * dt);
                    g.Stock_kg -= kg;
                    g.Burnt_kg += kg;
                }

                // Solar up to the demand plus what the batteries can take: the spare charges them.
                double generated = Math.Min(solar, wantGen) + fuelOutput;
                double delivered = generated * power.GridEfficiency;

                // The batteries sit on the delivered side of the grid: they charge from what is left
                // after the demand and give back (without further grid loss) what the demand lacks,
                // before any tier goes short. Average kW over the segment, like the plants.
                // Known simplification (TessaBot P3, deferred): a plant that runs dry mid-segment is averaged
                // over the whole segment, so the discharge cap applies to the segment-average shortfall, not to
                // the deeper post-runout gap. Splitting the segment into before- and after-runout phases
                // would need each fuel group's own wanted load and a ramp for the other groups after
                // the runout, and would change what TierSatisfaction means for such a day.
                // Who gets the power, and where the batteries charge and cover, follows the colony's
                // priority order; the default order is the rule above.
                var dispatch = Dispatch(order, delivered, BatterySupply_kW(power, dt), chargeWant, power.DemandByTier,
                    Math.Min(solar, wantGen) * power.GridEfficiency);
                if (dt > 0)
                    power.Stored_kJ = Math.Clamp(power.Stored_kJ + (dispatch.ChargeIn_kW * eta - dispatch.DischargeOut_kW) * dt, 0, power.StoreMax_kJ);
                generatedSum += generated * dt;
                deliveredSum += delivered * dt;
                chargeSum += dispatch.ChargeIn_kW * dt;
                dischargeSum += dispatch.DischargeOut_kW * dt;
                foreach (var (tier, share) in dispatch.Shares)
                    shareSum[tier] = (shareSum.TryGetValue(tier, out var sum) ? sum : 0) + share * dt;
                lastShares = dispatch.Shares;
            }

            // Pass averages, kW. A zero-length pass keeps its one segment's shares and has no rates.
            double chargeIn = seconds > 0 ? chargeSum / seconds : 0;
            double dischargeOut = seconds > 0 ? dischargeSum / seconds : 0;
            double deliveredAvg = seconds > 0 ? deliveredSum / seconds : 0;
            var shares = seconds > 0
                ? shareSum.ToDictionary(kv => kv.Key, kv => kv.Value / seconds >= 1 - 1e-9 ? 1 : kv.Value / seconds)
                : lastShares ?? new Dictionary<PowerTier, double>();

            var burnt = new Dictionary<string, double>();
            foreach (var g in groups)
            {
                if (g.Burnt_kg > 0)
                {
                    BurnFuel(colonyEntity, power, g.FuelId, g.Burnt_kg);
                    burnt[g.FuelId] = g.Burnt_kg;
                }
            }
            power.Dispatched_kW = seconds > 0 ? generatedSum / seconds : 0;
            power.FuelBurnt_kgLastDay = burnt;
            power.BatteryCharge_kW = chargeIn;
            power.BatteryDischarge_kW = dischargeOut;
            power.Battery_kW = chargeIn * eta - dischargeOut;
            power.TierSatisfaction = shares;
            power.LastDispatch = colonyEntity.StarSysDateTime;
            RecordFuelOutput(power, groups, seconds);

            RaiseEvents(colonyEntity, power, groups);

            // Plants whose fuel ran out today show it from now on. The day's charge, discharge and shares stand.
            if (groups.Any(g => g.Short))
            {
                Recalc(colonyEntity);
                power.TierSatisfaction = shares;
            }

            power.RecordDay(new ColonyPowerSample(colonyEntity.StarSysDateTime, power.Demand_kW, power.Generation_kW, deliveredAvg,
                power.Stored_kJ, chargeIn, dischargeOut, MadeByPlant(power), UsedByTier(power, shares)), colonyEntity.Manager?.Game?.Settings?.Retention?.ColonyPowerHistory);
        }

        /// <summary>What each plant gave in the pass just run, kW, by design id: a fuel plant its average, a solar farm what the sun allowed.</summary>
        static Dictionary<string, double> MadeByPlant(ColonyPowerDB power)
        {
            var made = new Dictionary<string, double>();
            foreach (var plant in power.Plants)
                if (plant.Kind != ColonyPowerPlantKind.Battery)
                    made[plant.DesignId] = Math.Round((made.TryGetValue(plant.DesignId, out double sum) ? sum : 0) + (plant.ActualOutput_kW ?? plant.Output_kW), 3);
            return made;
        }

        /// <summary>What each tier got in the pass just run, kW, by the tier's number.</summary>
        static Dictionary<int, double> UsedByTier(ColonyPowerDB power, Dictionary<PowerTier, double> shares)
        {
            var used = new Dictionary<int, double>();
            foreach (var (tier, demand) in power.DemandByTier)
                if (demand > 0)
                    used[(int)tier] = Math.Round(demand * (shares.TryGetValue(tier, out double share) ? share : 1), 3);
            return used;
        }

        /// <summary>Fills the colony's grid batteries to their capacity (a scenario start). No grid or no batteries: nothing.</summary>
        public static void FillBatteries(Entity colonyEntity)
        {
            if (colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                power.Stored_kJ = Math.Max(0, power.StoreMax_kJ);
        }

        /// <summary>
        /// What the batteries ask for over <paramref name="seconds"/>, kW (grid side, before the loss):
        /// their charge rate, or less when the room left fills sooner.
        /// </summary>
        internal static double ChargeWant_kW(ColonyPowerDB power, double seconds)
        {
            double room = Math.Max(0, power.StoreMax_kJ - power.Stored_kJ);
            double eta = power.ChargeEfficiency > 0 ? power.ChargeEfficiency : 1;
            return seconds > 0 ? Math.Min(Math.Max(0, power.MaxCharge_kW), room / (eta * seconds)) : 0;
        }

        /// <summary>
        /// What the batteries can give on average over <paramref name="seconds"/>, kW: their
        /// discharge rate, or less when the charge runs out sooner.
        /// </summary>
        internal static double BatterySupply_kW(ColonyPowerDB power, double seconds)
        {
            if (!(seconds > 0) || !(power.Stored_kJ > 0))
                return 0;
            return Math.Min(Math.Max(0, power.MaxDischarge_kW), power.Stored_kJ / seconds);
        }

        /// <summary>
        /// The share of its demand a tier gets, 0..1. 1 when the colony has no grid or the
        /// tier draws nothing, so colonies without a grid (old saves) are unaffected.
        /// </summary>
        public static double Satisfaction(Entity? colonyEntity, PowerTier tier)
        {
            // A station's lines get their share of what its plant gives the loads.
            if (Pulsar4X.Ships.Stations.IsStation(colonyEntity) && colonyEntity!.TryGetDataBlob<EnergyGenAbilityDB>(out var plant))
                return plant.AuxDemand > 0 ? Math.Clamp(plant.AuxServed / plant.AuxDemand, 0, 1) : 1;
            if (colonyEntity == null || !colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                return 1;
            if (!power.DemandByTier.TryGetValue(tier, out var demand) || demand <= 0)
                return 1;
            return power.TierSatisfaction.TryGetValue(tier, out var s) ? Math.Clamp(s, 0, 1) : 1;
        }

        static void RaiseEvents(Entity colonyEntity, ColonyPowerDB power, List<FuelGroup> groups)
        {
            string name = colonyEntity.TryGetDataBlob<Pulsar4X.Names.NameDB>(out var nameDB)
                ? nameDB.GetName(colonyEntity.FactionOwnerID)
                : "Colony";

            var shortTiers = power.TierSatisfaction
                .Where(kv => kv.Value < 1 - 1e-9)
                .OrderBy(kv => (int)kv.Key)
                .Select(kv => kv.Key)
                .ToList();
            bool isShort = shortTiers.Count > 0;
            if (isShort && !power.Short)
            {
                string tiers = string.Join(", ", shortTiers.Select(t =>
                    $"{TierName(t)} {power.TierSatisfaction[t] * 100:0}%"));
                Publish(colonyEntity, Pulsar4X.Events.EventType.PowerShortage,
                    $"{name}: power shortage. {tiers}.");
            }
            else if (!isShort && power.Short)
            {
                Publish(colonyEntity, Pulsar4X.Events.EventType.PowerRestored,
                    $"{name}: power restored.");
            }
            power.Short = isShort;

            foreach (var g in groups.Where(g => g.Short))
            {
                if (power.FuelOut.Contains(g.FuelId))
                    continue;
                power.FuelOut.Add(g.FuelId);
                string fuelName = FuelName(colonyEntity, g.FuelId);
                string plantsText = string.Join(", ", g.Plants.Select(p => p.Name).Distinct());
                Publish(colonyEntity, Pulsar4X.Events.EventType.PlantOutOfFuel,
                    $"{name}: {plantsText} ran out of {fuelName}.");
            }
        }

        static void Publish(Entity colonyEntity, Pulsar4X.Events.EventType type, string message)
        {
            colonyEntity.Manager.Game.Events.Publish(Pulsar4X.Events.Event.Create(
                type,
                colonyEntity.StarSysDateTime,
                message,
                colonyEntity.FactionOwnerID,
                colonyEntity.Manager.ManagerID,
                colonyEntity.Id));
        }

        internal static string TierName(PowerTier tier) => tier == PowerTier.LifeSupport ? "Life support" : tier.ToString();

        /// <summary>
        /// Units of this cargo the colony keeps for its plants: <see cref="FuelReserveBurnDays"/> of the fuel they
        /// burnt in the last daily pass, but at least <see cref="FuelReserveFloorDays"/> of the burn they would have
        /// at the colony's current demand (capped at full nameplate load; a plant that is out of fuel still counts).
        /// Before the first daily pass the recent burn is taken as that demand burn. 0 for anything else.
        /// </summary>
        public static long FuelReserveUnits(Entity colonyEntity, string cargoId)
        {
            if (colonyEntity == null || !colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                return 0;
            // Plain loop: the market pass asks this for every policy row (twice), and the LINQ form allocated per call.
            double kgPerDay = 0, allFuelNameplate_kW = 0, fuelNameplate_kW = 0, kgPerKJ = 0;
            foreach (var p in power.Plants)
            {
                if (p.Kind != ColonyPowerPlantKind.Fuel || !(p.FuelKgPerKJ > 0))
                    continue;
                allFuelNameplate_kW += p.Nameplate_kW;
                if (p.FuelId != cargoId)
                    continue;
                kgPerDay += p.Nameplate_kW * p.FuelKgPerKJ * SecondsPerDay;
                fuelNameplate_kW += p.Nameplate_kW;
                kgPerKJ = p.FuelKgPerKJ;
            }
            if (kgPerDay <= 0)
                return 0;
            // Burn at the current demand: the generation the demand needs, less what the solar farms give on
            // average, split over the fuel plants by nameplate.
            double solarAvg_kW = 0;
            foreach (var p in power.Plants)
                if (p.Kind == ColonyPowerPlantKind.Solar)
                    solarAvg_kW += p.Output_kW;
            double needGen_kW = power.GridEfficiency > 0 ? power.Demand_kW / power.GridEfficiency : power.Demand_kW;
            double fuelNeed_kW = Math.Max(0, needGen_kW - solarAvg_kW);
            double demandKgPerDay = allFuelNameplate_kW > 0
                ? Math.Min(fuelNameplate_kW, fuelNeed_kW * fuelNameplate_kW / allFuelNameplate_kW) * kgPerKJ * SecondsPerDay
                : 0;
            double recentKgPerDay = power.LastDispatch != default
                ? (power.FuelBurnt_kgLastDay.TryGetValue(cargoId, out var burnt) ? burnt : 0)
                : demandKgPerDay;
            double reserveKg = Math.Max(recentKgPerDay * FuelReserveBurnDays, demandKgPerDay * FuelReserveFloorDays);
            var cargo = FuelCargo(colonyEntity, cargoId);
            double massPerUnit = cargo != null && cargo.MassPerUnit > 0 ? cargo.MassPerUnit : 1;
            return (long)Math.Ceiling(reserveKg / massPerUnit - 1e-9);
        }

        static ICargoable? FuelCargo(Entity colonyEntity, string fuelId)
        {
            if (string.IsNullOrEmpty(fuelId)
                || !colonyEntity.Manager.Game.Factions.TryGetValue(colonyEntity.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
                return null;
            return factionInfo.Data.CargoGoods.GetAny(fuelId);
        }

        static string FuelName(Entity colonyEntity, string fuelId) => FuelCargo(colonyEntity, fuelId)?.Name ?? fuelId;

        /// <summary>Fuel the colony can still burn, kg: whole units in the stockpile less the part-unit already burnt.</summary>
        internal static double FuelAvailable_kg(Entity colonyEntity, ColonyPowerDB power, string fuelId)
        {
            var cargo = FuelCargo(colonyEntity, fuelId);
            if (cargo == null || cargo.MassPerUnit <= 0 || !colonyEntity.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            double stock = storage.GetUnitsStored(cargo, includeEscro: false) * (double)cargo.MassPerUnit;
            double owed = power.FuelBurnDebt_kg.TryGetValue(fuelId, out var d) ? d : 0;
            return Math.Max(0, stock - owed);
        }

        /// <summary>
        /// Takes kg of fuel from the stockpile. Cargo is stored in whole units, so the part
        /// unit is carried as a debt and taken with the next whole unit.
        /// </summary>
        static void BurnFuel(Entity colonyEntity, ColonyPowerDB power, string fuelId, double kg)
        {
            var cargo = FuelCargo(colonyEntity, fuelId);
            if (cargo == null || cargo.MassPerUnit <= 0 || !colonyEntity.TryGetDataBlob<CargoStorageDB>(out var storage))
                return;
            double owed = (power.FuelBurnDebt_kg.TryGetValue(fuelId, out var d) ? d : 0) + kg;
            long units = (long)Math.Floor(owed / cargo.MassPerUnit + 1e-9);
            long stored = storage.GetUnitsStored(cargo, includeEscro: false);
            if (units > stored)
                units = stored;
            long removed = units > 0 ? storage.RemoveCargoByUnit(cargo, units) : 0;
            owed -= removed * (double)cargo.MassPerUnit;
            // Never owe more than what is left, so an emptied store reads as empty.
            long left = storage.GetUnitsStored(cargo, includeEscro: false);
            owed = Math.Clamp(owed, 0, left * (double)cargo.MassPerUnit);
            if (left == 0)
                owed = 0;
            power.FuelBurnDebt_kg[fuelId] = owed;
        }

        sealed class FuelGroup
        {
            public FuelGroup(string fuelId, List<ColonyPowerPlant> plants, double stock)
            {
                FuelId = fuelId;
                Plants = plants;
                Stock_kg = stock;
                Capacity_kW = plants.Sum(p => p.Output_kW);
                // Plants on one fuel can differ in efficiency: use the output-weighted mix.
                KgPerKJ = Capacity_kW > 0 ? plants.Sum(p => p.Output_kW * p.FuelKgPerKJ) / Capacity_kW : 0;
            }

            public string FuelId { get; }
            public List<ColonyPowerPlant> Plants { get; }
            /// <summary>Fuel left to burn in the pass, kg: what was in store at its start less what earlier segments burnt.</summary>
            public double Stock_kg { get; set; }
            public double Capacity_kW { get; }
            /// <summary>Fuel burnt over the pass so far, kg.</summary>
            public double Burnt_kg { get; set; }
            public double KgPerKJ { get; }
            public double Output_kW { get; set; }
            /// <summary>Output summed over the pass's segments, kW x s.</summary>
            public double OutputSum_kWs { get; set; }
            public bool Short { get; set; }
        }

        /// <summary>
        /// Life support kW = Σ over species: people × (base + hostile × colony cost).
        /// Colony cost is capped at MAX_COST (3); an unsurvivable body counts as MAX_COST.
        /// </summary>
        internal static (double kW, long colonists) LifeSupport(Entity colonyEntity, ColonyInfoDB colonyInfo)
        {
            var settings = colonyEntity.Manager?.Game?.Settings;
            double garden = settings?.ColonyGardenLifeSupport_kWPerPerson ?? LifeSupportBase_kWPerColonist;
            double sealedBase = settings?.ColonySealedLifeSupport_kWPerPerson ?? LifeSupportSealed_kWPerColonist;
            double hostile = (settings?.ColonyHostileLifeSupport_kWPerPersonPerCost ?? LifeSupportHostile_kWPerColonistPerCost)
                * Pulsar4X.Ships.CrewTech.LifeSupportFactor(colonyEntity);
            double kw = 0;
            long colonists = 0;
            // Trained crew waiting in the pool live at the colony too (crew plan phase 4).
            var people = new Dictionary<int, long>();
            foreach (var (speciesId, count) in colonyInfo.Population)
                if (count > 0)
                    people[speciesId] = count;
            if (colonyEntity.TryGetDataBlob<Pulsar4X.Colonies.ColonyCrewPoolDB>(out var pool))
                foreach (var (speciesId, count) in pool.Trained)
                    if (count > 0)
                        people[speciesId] = (people.TryGetValue(speciesId, out var have) ? have : 0) + count;
            foreach (var (speciesId, count) in people)
            {
                double cost = 0;
                if (colonyEntity.Manager.TryGetGlobalEntityById(speciesId, out var speciesEntity)
                    && speciesEntity.TryGetDataBlob<SpeciesDB>(out var species)
                    && colonyInfo.PlanetEntity != null
                    && colonyInfo.PlanetEntity.HasDataBlob<SystemBodyInfoDB>()
                    // ColonyCost reads the orbit for temperature; bare test bodies have none.
                    && colonyInfo.PlanetEntity.HasDataBlob<Pulsar4X.Orbits.OrbitDB>())
                {
                    cost = species.ColonyCost(colonyInfo.PlanetEntity);
                    // ColonyCost can exceed MAX_COST (Venus's air does, for humans); the hostility
                    // term is capped there, as is an unsurvivable body (-1).
                    if (cost < 0 || double.IsNaN(cost) || cost > SpeciesDBExtensions.MAX_COST)
                        cost = SpeciesDBExtensions.MAX_COST;
                }
                double perPerson = cost > 0 ? sealedBase + hostile * cost : garden;
                kw += count * perPerson;
                colonists += count;
            }
            return (kw, colonists);
        }

        /// <summary>
        /// Shares delivered power out by tier in the default order, with no batteries. Each tier
        /// gets min(1, left / demand). Tiers with no demand are 1.
        /// </summary>
        internal static Dictionary<PowerTier, double> ShareByTier(double delivered, Dictionary<PowerTier, double> demandByTier)
            => Dispatch(PowerPriorityOrder.Default, delivered, 0, 0, demandByTier).Shares;

        /// <summary>
        /// Sets each fuel plant's <see cref="ColonyPowerPlant.ActualOutput_kW"/> to its average output over the pass, kW.
        /// A fuel group's output is split over its plants in proportion to what each can give; a fuel plant that could
        /// not run (no fuel, no oxygen) reads 0.
        /// </summary>
        static void RecordFuelOutput(ColonyPowerDB power, List<FuelGroup> groups, double seconds)
        {
            var actual = new Dictionary<string, double>();
            foreach (var g in groups)
            {
                double avg = seconds > 0 ? g.OutputSum_kWs / seconds : 0;
                foreach (var p in g.Plants)
                    actual[p.DesignId] = g.Capacity_kW > 0 ? avg * p.Output_kW / g.Capacity_kW : 0;
            }
            for (int i = 0; i < power.Plants.Count; i++)
            {
                var p = power.Plants[i];
                if (p.Kind != ColonyPowerPlantKind.Fuel)
                    continue;
                power.Plants[i] = p with { ActualOutput_kW = actual.TryGetValue(p.DesignId, out var a) ? a : 0 };
            }
        }

        /// <summary>
        /// The grid power, kW on the delivered side, that fuel plants must make in a segment: what the demand lacks
        /// after <paramref name="solarDelivered"/> and, for the tiers below <see cref="PowerPriority.BatteryDischarge"/>
        /// in <paramref name="order"/>, after <paramref name="batterySupply"/>. Walks the order as <see cref="Dispatch"/>
        /// does, with the batteries charging from spare solar only, so no fuel is counted for charging.
        /// </summary>
        internal static double FuelNeedDelivered_kW(IReadOnlyList<PowerPriority> order, double solarDelivered, double batterySupply,
            Dictionary<PowerTier, double> demandByTier)
        {
            double solarLeft = Math.Max(0, solarDelivered);
            double battery = Math.Max(0, batterySupply);
            bool batteryOn = false;
            double fuel = 0;

            void Need(PowerTier tier)
            {
                double demand = demandByTier.TryGetValue(tier, out var d) ? d : 0;
                if (demand <= 0)
                    return;
                double fromSolar = Math.Min(solarLeft, demand);
                solarLeft -= fromSolar;
                double rest = demand - fromSolar;
                if (batteryOn)
                {
                    double fromBattery = Math.Min(battery, rest);
                    battery -= fromBattery;
                    rest -= fromBattery;
                }
                fuel += Math.Max(0, rest);
            }

            foreach (var entry in order)
            {
                if (entry == PowerPriority.BatteryDischarge)
                    batteryOn = true;
                else if (entry != PowerPriority.BatteryCharge && PowerPriorityOrder.TierOf(entry) is PowerTier tier)
                    Need(tier);
            }
            // The reserved Charging tier gets grid power only, as in Dispatch.
            batteryOn = false;
            Need(PowerTier.Charging);
            return fuel;
        }

        /// <summary>What <see cref="Dispatch"/> gave: each tier's share, 0..1, and the batteries' charge and discharge, kW.</summary>
        internal sealed record PowerDispatch(Dictionary<PowerTier, double> Shares, double ChargeIn_kW, double DischargeOut_kW);

        /// <summary>
        /// Shares <paramref name="delivered"/> grid power out down <paramref name="order"/>, top first
        /// (docs/plans/power-priority-order.md). A consumer entry takes what the grid has left, then, below
        /// <see cref="PowerPriority.BatteryDischarge"/>, the rest of its demand from <paramref name="batterySupply"/>.
        /// <see cref="PowerPriority.BatteryCharge"/> takes up to <paramref name="chargeWant"/> from what the grid has
        /// left at its place. Tiers with no demand are 1. With the default order this is the old rule: the
        /// batteries cover any shortfall, and charging gets only what is left after all demand.
        /// </summary>
        /// <param name="solarDelivered">
        /// The solar part of <paramref name="delivered"/>, kW. When given, <see cref="PowerPriority.BatteryCharge"/>
        /// takes only spare solar, never power from fuel plants. Null (between daily passes) lets it take any spare.
        /// </param>
        internal static PowerDispatch Dispatch(IReadOnlyList<PowerPriority> order, double delivered, double batterySupply,
            double chargeWant, Dictionary<PowerTier, double> demandByTier, double? solarDelivered = null)
        {
            var shares = new Dictionary<PowerTier, double>();
            foreach (PowerTier tier in Enum.GetValues(typeof(PowerTier)))
                shares[tier] = 1;
            double left = Math.Max(0, delivered);
            // Solar left on the grid; loads use solar before fuel, so spare solar is what charging may take.
            double solarLeft = solarDelivered is double sd ? Math.Clamp(sd, 0, left) : left;
            double battery = Math.Max(0, batterySupply);
            bool batteryOn = false;
            double chargeIn = 0, dischargeOut = 0;

            double Serve(PowerTier tier)
            {
                double demand = demandByTier.TryGetValue(tier, out var d) ? d : 0;
                if (demand <= 0)
                    return 1;
                double fromGrid = Math.Min(left, demand);
                left -= fromGrid;
                solarLeft = Math.Max(0, solarLeft - fromGrid);
                double fromBattery = batteryOn ? Math.Min(battery, demand - fromGrid) : 0;
                battery -= fromBattery;
                dischargeOut += fromBattery;
                double got = fromGrid + fromBattery;
                // Rounding in the dispatch must not leave the last tier at 0.999999...
                return got >= demand * (1 - 1e-9) ? 1 : got / demand;
            }

            foreach (var entry in order)
            {
                if (entry == PowerPriority.BatteryDischarge)
                    batteryOn = true;
                else if (entry == PowerPriority.BatteryCharge)
                {
                    chargeIn = Math.Min(Math.Min(left, solarLeft), Math.Max(0, chargeWant));
                    left -= chargeIn;
                    solarLeft -= chargeIn;
                }
                else if (PowerPriorityOrder.TierOf(entry) is PowerTier tier)
                    shares[tier] = Serve(tier);
            }
            // The reserved Charging tier has no entry. No data puts demand in it; if a mod did, it
            // gets what the grid has left after the whole order.
            batteryOn = false;
            shares[PowerTier.Charging] = Serve(PowerTier.Charging);
            return new PowerDispatch(shares, chargeIn, dischargeOut);
        }

        /// <summary>The colony's priority order, or the default when the saved one is missing or not valid.</summary>
        public static IReadOnlyList<PowerPriority> PriorityOrder(ColonyPowerDB power)
            => PowerPriorityOrder.IsValid(power.PriorityOrder) ? power.PriorityOrder : PowerPriorityOrder.Default;

        /// <summary>
        /// Sets the colony's priority order (a copy of <paramref name="order"/>) and recalcs, so the
        /// between-pass estimate follows at once. Returns why not, or null when set.
        /// </summary>
        public static string? SetPriorityOrder(Entity colonyEntity, IReadOnlyList<PowerPriority> order)
        {
            if (colonyEntity == null || !colonyEntity.TryGetDataBlob<ColonyPowerDB>(out var power))
                return "This colony has no power grid.";
            if (PowerPriorityOrder.Refusal(order) is { } refusal)
                return refusal;
            power.PriorityOrder = order.ToList();
            Recalc(colonyEntity);
            return null;
        }

        /// <summary>
        /// Output of one panel at the colony with the sun up, kW, before the atmosphere.
        /// Reuses the ship solar model (star spectrum × panel efficiency × area).
        /// </summary>
        static double SolarPanelOutput(Entity colonyEntity, Entity body, EnergySolarGenerationAtb panel)
        {
            Pulsar4X.Movement.PositionDB? position = null;
            if (!colonyEntity.TryGetDataBlob<PositionDB>(out position))
                body?.TryGetDataBlob<PositionDB>(out position);
            if (position == null)
                return 0;
            return EnergyGenHotloopProcessor.SolarAt(colonyEntity.Manager!, position.AbsolutePosition, new[] { panel });
        }

        /// <summary>
        /// Share of sunlight that reaches the ground: 1 / (1 + 1.5 × pressure in atm).
        /// Airless 1; Earth 0.4 (with the sun up about half the day, that is about a 20 % capacity factor).
        /// </summary>
        public static double SolarAtmosphereFactor(Entity body)
        {
            if (body == null || !body.TryGetDataBlob<AtmosphereDB>(out var atmosphere))
                return 1;
            double p = Math.Max(0, atmosphere.Pressure);
            return 1 / (1 + 1.5 * p);
        }

        internal static bool HasAtmosphericOxygen(Entity body)
        {
            if (body == null || !body.TryGetDataBlob<AtmosphereDB>(out var atmosphere) || atmosphere.Composition == null)
                return false;
            return atmosphere.Composition.TryGetValue(CoreIds.Oxygen, out var o2) && o2 >= MinOxygen_atm;
        }

        static void Add<TKey>(Dictionary<TKey, double> dict, TKey key, double value) where TKey : notnull
        {
            dict[key] = (dict.TryGetValue(key, out var v) ? v : 0) + value;
        }
    }

    /// <summary>
    /// Daily colony grid pass: burns fuel and sets tier satisfaction, before research (0.5 h),
    /// mining (1 h) and industry (3 h) read it.
    /// </summary>
    public class ColonyPowerHotloopProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromHours(0.25);

        public Type GetParameterType => typeof(ColonyPowerDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds) => ColonyPowerProcessor.RunDay(entity);

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var entities = manager.GetAllEntitiesWithDataBlob<ColonyPowerDB>();
            foreach (var entity in entities)
                ProcessEntity(entity, deltaSeconds);
            return entities.Count;
        }
    }
}
