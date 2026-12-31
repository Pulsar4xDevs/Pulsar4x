using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbits;
using Pulsar4X.Interfaces;
using Pulsar4X.Industry;
using Pulsar4X.Logistics;
using Pulsar4X.People;
using Pulsar4X.Storage;
using Pulsar4X.Api;
using Pulsar4X.Modding;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// Food, water and satisfaction for one colony (multi-faction phase 7a, plan §7.4). Created at colony creation
    /// and at load; a colony loaded with empty stock starts its shortage clock on the first day it runs short,
    /// never backdated.
    /// </summary>
    public class ColonyNeedsDB : BaseDataBlob
    {
        /// <summary>First day of the current shortage (null when supplied).</summary>
        [JsonProperty] public DateTime? ShortSince { get; internal set; }
        /// <summary>Consecutive fully supplied days since the last short day (10 resets the clock).</summary>
        [JsonProperty] public int SuppliedDays { get; internal set; }
        /// <summary>Last shortage day number processed (−1 when none), so stage events fire once.</summary>
        [JsonProperty] public int LastShortDay { get; internal set; } = -1;
        /// <summary>Last day consumption ran.</summary>
        [JsonProperty] public DateTime? LastDay { get; internal set; }
        /// <summary>Needed and supplied kg in the current 10-day shortage window.</summary>
        [JsonProperty] public double WindowFoodNeeded { get; internal set; }
        [JsonProperty] public double WindowFoodSupplied { get; internal set; }
        [JsonProperty] public double WindowWaterNeeded { get; internal set; }
        [JsonProperty] public double WindowWaterSupplied { get; internal set; }
        /// <summary>Food or water ran short at least once in the current shortage window.</summary>
        [JsonProperty] public bool FoodShort { get; internal set; }
        [JsonProperty] public bool WaterShort { get; internal set; }
        /// <summary>The under-30-days warning was sent and stock has not recovered since.</summary>
        [JsonProperty] public bool LowStockWarned { get; internal set; }
        /// <summary>Fractional people owed to the shortage decline.</summary>
        [JsonProperty] public double DeclineOwed { get; internal set; }
        [JsonProperty] public long DeathsTotal { get; internal set; }
        [JsonProperty] public long LeftTotal { get; internal set; }
        /// <summary>0..100; new games start at 60.</summary>
        [JsonProperty] public double Satisfaction { get; internal set; } = ColonyNeeds.StartSatisfaction;
        [JsonProperty] public double SatisfactionTarget { get; internal set; } = ColonyNeeds.StartSatisfaction;
        [JsonProperty] public DateTime? LastSatisfactionTick { get; internal set; }
        /// <summary>Phase 7b: whether last month's want for each good was met in full (null until the first monthly draw).</summary>
        [JsonProperty] public bool? ConsumerMet { get; internal set; }
        [JsonProperty] public bool? MedicalMet { get; internal set; }
        [JsonProperty] public bool? LuxuryMet { get; internal set; }
        /// <summary>Spice (item 17): whether last month's spice want was met; null while the faction has no spice. Bonus only.</summary>
        [JsonProperty] public bool? SpiceMet { get; internal set; }
        /// <summary>Water each person had on the last day consumption ran, kg (comfort, plus idle water-building capacity).</summary>
        [JsonProperty] public double WaterPerPerson { get; internal set; } = ColonyNeeds.WaterPerPersonPerDay;
        /// <summary>Water drunk and person-days counted since the last satisfaction tick; their ratio becomes <see cref="WaterPerPersonMonth"/>.</summary>
        [JsonProperty] public double MonthWaterKg { get; internal set; }
        [JsonProperty] public double MonthPeopleDays { get; internal set; }
        /// <summary>Last month's average water per person a day, kg; satisfaction and leaving read it.</summary>
        [JsonProperty] public double WaterPerPersonMonth { get; internal set; } = ColonyNeeds.WaterPerPersonPerDay;
        /// <summary>
        /// The player paused the colony's farms (SetFarmsPausedCommand): they grow no food, take no water or power and spread
        /// no fertiliser until resumed. One switch for the colony, as the food cap and the farms' output are the colony's.
        /// </summary>
        [JsonProperty] public bool FarmsPaused { get; internal set; }
        /// <summary>Tiered food eaten since the last satisfaction tick: units x tier points, and the food needed.</summary>
        [JsonProperty] public double MonthFoodTierPoints { get; internal set; }
        [JsonProperty] public double MonthFoodNeeded { get; internal set; }
        /// <summary>Last month's satisfaction points from tiered goods (<see cref="CivilianTiers"/>).</summary>
        [JsonProperty] public double FoodTierBonus { get; internal set; }
        [JsonProperty] public double ConsumerTierBonus { get; internal set; }
        [JsonProperty] public double MedicalTierBonus { get; internal set; }
        [JsonProperty] public double LuxuryTierBonus { get; internal set; }
        /// <summary>The blend of the food eaten since the last satisfaction tick, kg by tag.</summary>
        [JsonProperty] public Dictionary<string, double> MonthDiet { get; internal set; } = new();
        /// <summary>Last month's diet, as shares; empty before the first month.</summary>
        [JsonProperty] public Dictionary<string, double> Diet { get; internal set; } = new();

        public ColonyNeedsDB() { }
        public ColonyNeedsDB(ColonyNeedsDB db)
        {
            ShortSince = db.ShortSince; SuppliedDays = db.SuppliedDays; LastShortDay = db.LastShortDay; LastDay = db.LastDay;
            WindowFoodNeeded = db.WindowFoodNeeded; WindowFoodSupplied = db.WindowFoodSupplied;
            WindowWaterNeeded = db.WindowWaterNeeded; WindowWaterSupplied = db.WindowWaterSupplied;
            FoodShort = db.FoodShort; WaterShort = db.WaterShort; LowStockWarned = db.LowStockWarned;
            DeclineOwed = db.DeclineOwed; DeathsTotal = db.DeathsTotal; LeftTotal = db.LeftTotal;
            Satisfaction = db.Satisfaction; SatisfactionTarget = db.SatisfactionTarget;
            LastSatisfactionTick = db.LastSatisfactionTick;
            ConsumerMet = db.ConsumerMet; MedicalMet = db.MedicalMet; LuxuryMet = db.LuxuryMet;
            SpiceMet = db.SpiceMet;
            WaterPerPerson = db.WaterPerPerson; MonthWaterKg = db.MonthWaterKg; MonthPeopleDays = db.MonthPeopleDays;
            WaterPerPersonMonth = db.WaterPerPersonMonth;
            FarmsPaused = db.FarmsPaused;
            MonthFoodTierPoints = db.MonthFoodTierPoints; MonthFoodNeeded = db.MonthFoodNeeded;
            FoodTierBonus = db.FoodTierBonus; ConsumerTierBonus = db.ConsumerTierBonus;
            MedicalTierBonus = db.MedicalTierBonus; LuxuryTierBonus = db.LuxuryTierBonus;
            MonthDiet = new Dictionary<string, double>(db.MonthDiet); Diet = new Dictionary<string, double>(db.Diet);
        }
        public override object Clone() => new ColonyNeedsDB(this);
    }

    /// <remarks>
    /// <see cref="FoodId"/>, <see cref="WaterId"/>, the goods ids and <see cref="AgricultureId"/> name roles
    /// (docs/plans/mod-data-coupling.md, step 5): a mod may rename the good and tag it, so code that meets a real cargo or
    /// industry id compares it with <see cref="Good"/> or <see cref="Agriculture"/>. <see cref="WantPer1000"/>,
    /// <see cref="GoodsMet"/> and <see cref="GoodsPerDay"/> take the role name; <see cref="Stock"/> and
    /// <see cref="DaysOfStock"/> take the role name or the cargo id; <see cref="HoldUnits"/> takes the cargo id.
    /// </remarks>
    public static class ColonyNeeds
    {
        public const string FoodId = CoreIds.Food;
        public const string WaterId = CoreIds.Water;
        public const string AgricultureId = CoreIds.Agriculture;
        public const double FoodPerPersonPerDay = 0.5;
        /// <summary>
        /// Water a person drinks, washes and cooks with at comfort, kg a day: drawn from stock every day. Below it people ration
        /// (<see cref="WaterShortPerPerson"/> to 10 kg), and above it they take the water buildings' idle capacity, up to
        /// <see cref="WaterMostPerPerson"/> (industry progression plan, tiered water, 2026-12-23).
        /// </summary>
        public const double WaterPerPersonPerDay = 10.0;
        /// <summary>Under 1 kg a person a day people die of thirst (deaths from the first 10-day step, not day 90).</summary>
        public const double WaterDyingPerPerson = 1.0;
        /// <summary>Under 4 kg a person a day the colony is short of water: the shortage ladder (growth stops, people leave from day 30).</summary>
        public const double WaterShortPerPerson = 4.0;
        /// <summary>The most a person takes a day, kg (gardens, baths, pools); the plenty bonus tops out here.</summary>
        public const double WaterMostPerPerson = 200.0;
        /// <summary>Satisfaction: rationed (4-10 kg) −10; plenty above 10 kg up to +6 at 200 kg, on a log scale.</summary>
        public const double WaterRationedPenalty = -10, WaterPlentyMaxBonus = 6;
        public const double StartSatisfaction = 60;
        public const int WarnDays = 30;
        public const int DeclineDay = 30;
        public const int WarnEveryFromDay = 60;
        public const int DeathDay = 90;
        public const int StepDays = 10;
        public const int ResetDays = 10;
        public const double DeclinePerMonth = 0.01;
        public const double DeathRate = 0.01;
        /// <summary>Runway an off-world colony holds back from sale (and bids for, with a demand row).</summary>
        public const double HoldDays = 180;
        /// <summary>Share of a starving or unhappy colony that wants to leave (posted as relocation listings).</summary>
        public const double LeavingShare = 0.05;
        public const string ConsumerGoodsId = CoreIds.ConsumerGoods;
        public const string MedicalId = CoreIds.MedicalSupplies;
        public const string LuxuryId = CoreIds.LuxuryGoods;
        /// <summary>Monthly wants per 1,000 people, kg (phase 7b, plan §7.4). Habitable worlds do not self-supply them.</summary>
        public const double ConsumerPer1000PerMonth = 2;
        public const double MedicalPer1000PerMonth = 1;
        public const double LuxuryPer1000PerMonth = 0.5;
        public static readonly string[] GoodsIds = { ConsumerGoodsId, MedicalId, LuxuryId };
        /// <summary>
        /// The five population needs a colony draws from stock (food, water and the three goods), as role names. The cargo
        /// pickers' and warehouse's "Colony Needs" filter keeps these (<see cref="NeedGoods"/>). Spice is a bonus only, not here.
        /// </summary>
        public static readonly string[] NeedIds = { FoodId, WaterId, ConsumerGoodsId, MedicalId, LuxuryId };
        /// <summary>Satisfaction target adjustments: consumer met +5 / missing −10, medical +5 / −15, luxuries +5 / −5.</summary>
        public const double ConsumerMetBonus = 5, ConsumerMissPenalty = -10;
        public const double MedicalMetBonus = 5, MedicalMissPenalty = -15;
        public const double LuxuryMetBonus = 5, LuxuryMissPenalty = -5;
        /// <summary>Growth: consumer goods met ×1.10; medical met ×1.10, missing ×0.75.</summary>
        public const double ConsumerGrowth = 1.10, MedicalGrowth = 1.10, MedicalMissGrowth = 0.75;
        /// <summary>Medical met halves shortage deaths; luxuries met raise the colony's rank as a migration destination by 20 %.</summary>
        public const double MedicalDeathFactor = 0.5, LuxuryMigrationPull = 1.2;

        /// <summary>The cargo id that plays a need role (<see cref="FoodId"/>, <see cref="WaterId"/>, a goods id) in the colony's game.</summary>
        public static string Good(Entity colony, string role) => CoreRoles.Id(colony, CoreIdKind.CargoGood, role);

        /// <summary>The cargo ids that play the <see cref="NeedIds"/> roles in <paramref name="entity"/>'s game.</summary>
        public static HashSet<string> NeedGoods(Entity entity)
            => NeedIds.Select(role => Good(entity, role)).Concat(CivilianTiers.AllIds(entity)).ToHashSet(StringComparer.Ordinal);

        /// <summary>The industry type farms grow food with, in the colony's game.</summary>
        public static string Agriculture(Entity colony) => CoreRoles.Id(colony, CoreIdKind.IndustryType, AgricultureId);

        /// <summary>Shortage-death multiplier: 0.5 while last month's medical want was met, else 1.</summary>
        public static double MedicalFactor(Entity colony)
            => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) && db.MedicalMet == true ? MedicalDeathFactor : 1.0;

        /// <summary>Per person per 1,000 per month for a population good; 0 for anything else.</summary>
        public static double WantPer1000(string id) => id switch
        {
            ConsumerGoodsId => ConsumerPer1000PerMonth,
            MedicalId => MedicalPer1000PerMonth,
            LuxuryId => LuxuryPer1000PerMonth,
            _ => 0,
        };

        /// <summary>Average kg a day this colony wants of a population good (monthly want / 30).</summary>
        public static double GoodsPerDay(Entity colony, string id)
            => People(colony) / 1000.0 * WantPer1000(id) / PopulationProcessor.TickDays;

        /// <summary>Last month's result for a good: true met, false short, null not yet checked.</summary>
        public static bool? GoodsMet(Entity colony, string id)
            => !colony.TryGetDataBlob<ColonyNeedsDB>(out var db) ? null
                : id == ConsumerGoodsId ? db.ConsumerMet : id == MedicalId ? db.MedicalMet : db.LuxuryMet;

        /// <summary>Days of stock at the average daily want; null when there is no want.</summary>
        public static double? GoodsDaysOfStock(Entity colony, string id)
        {
            double use = GoodsPerDay(colony, id);
            return use > 0 ? NeedStock(colony, id) / use : null;
        }

        /// <summary>Growth multiplier from goods: consumer met ×1.10; medical met ×1.10, missing ×0.75. 1 until checked.</summary>
        public static double GoodsGrowthFactor(Entity colony)
        {
            double f = 1;
            if (GoodsMet(colony, ConsumerGoodsId) == true) f *= ConsumerGrowth;
            var med = GoodsMet(colony, MedicalId);
            if (med == true) f *= MedicalGrowth;
            else if (med == false) f *= MedicalMissGrowth;
            return f;
        }

        /// <summary>Migration rank multiplier: 1.2 while luxuries are supplied, times the colony's wage pull
        /// (<see cref="Workforce.WageMigrationPull"/>) when its owner pays wages.</summary>
        public static double MigrationPull(Entity colony)
        {
            double pull = GoodsMet(colony, LuxuryId) == true ? LuxuryMigrationPull : 1.0;
            if (Pulsar4X.Factions.FactionSpending.PaysWages(colony.Manager?.Game, colony.FactionOwnerID))
                pull *= Workforce.WageMigrationPull(Workforce.WageLevel(colony));
            return pull;
        }

        public static void Ensure(Entity colony)
        {
            if (colony == null || !colony.HasDataBlob<ColonyInfoDB>() || colony.HasDataBlob<ColonyNeedsDB>())
                return;
            colony.SetDataBlob(new ColonyNeedsDB());
        }

        public static long People(Entity colony)
            => colony.TryGetDataBlob<ColonyInfoDB>(out var info) ? NavalAcademyCourse.PopulationOf(info) : 0;

        /// <summary>
        /// True when every species living here has colony cost 0 (Earth). Such a world can pump its own water, but since
        /// 2026-12-23 its people eat and drink from stock like any colony's.
        /// </summary>
        public static bool Habitable(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity?.Manager == null)
                return true;
            var planet = info.PlanetEntity;
            if (!planet.HasDataBlob<SystemBodyInfoDB>() || !planet.HasDataBlob<OrbitDB>())
                return true;
            foreach (var (id, count) in info.Population)
            {
                if (count <= 0 || !colony.Manager.TryGetGlobalEntityById(id, out var species)
                    || !species.TryGetDataBlob<SpeciesDB>(out var sdb))
                    continue;
                if (sdb.ColonyCost(planet) > 0)
                    return false;
            }
            return true;
        }

        public static double FoodPerDay(Entity colony) => People(colony) * FoodPerPersonPerDay;
        /// <summary>Water the people draw from stock a day at comfort (<see cref="WaterPerPersonPerDay"/>).</summary>
        public static double WaterPerDay(Entity colony) => People(colony) * WaterPerPersonPerDay;

        static ICargoable? Cargo(Entity colony, string id)
        {
            id = Good(colony, id);
            var game = colony.Manager?.Game;
            if (game == null || !game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return null;
            return info.Data.CargoGoods.Contains(id) ? info.Data.CargoGoods.GetAny(id) : null;
        }

        public static long Stock(Entity colony, string id)
        {
            var cargo = Cargo(colony, id);
            return cargo != null && colony.TryGetDataBlob<CargoStorageDB>(out var storage) ? storage.GetUnitsStored(cargo, false) : 0;
        }

        /// <summary>Days of stock at today's use (water: the people's and the farms', <see cref="WaterUsePerDay"/>); null when the colony draws none.</summary>
        public static double? DaysOfStock(Entity colony, string id)
        {
            double use = Good(colony, id) == Good(colony, FoodId) ? FoodPerDay(colony) : WaterUsePerDay(colony);
            return use > 0 ? (Good(colony, id) == Good(colony, FoodId) ? NeedStock(colony, FoodId) : Stock(colony, id)) / use : null;
        }

        /// <summary>A need's stock over all its tiers (role name): the plain good and its <see cref="CivilianTiers"/>.</summary>
        public static long NeedStock(Entity colony, string need) => Stock(colony, need) + CivilianTiers.Stock(colony, need);

        /// <summary>
        /// Food or water a colony holds back: <see cref="HoldDays"/> of use off-world; on a habitable world, <see cref="WarnDays"/>
        /// of food and <see cref="WarnDays"/> of the water use its own water sources do not cover. 0 for anything else, or when a
        /// demand row with a Min governs.
        /// </summary>
        public static long HoldUnits(Entity colony, string cargoId)
        {
            // A scenario demand row (Luna's gap rows) sets its own hold; the runway applies only without one.
            if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(cargoId, out var row) && row.Min > 0)
                return 0;
            bool food = cargoId == Good(colony, FoodId);
            if (!food && cargoId != Good(colony, WaterId))
                return 0;
            if (!Habitable(colony))
                return (long)Math.Ceiling((food ? FoodPerDay(colony) : WaterPerDay(colony)) * HoldDays);
            if (food)
                return (long)Math.Ceiling(FoodPerDay(colony) * WarnDays);
            // A habitable world holds back only the water its own sources do not make; otherwise a bloc whose Water Works
            // match its use would bid for 30 days of its whole draw.
            double made = 0;
            foreach (var kind in new[] { WaterPlantKind.Pump, WaterPlantKind.Ice, WaterPlantKind.Moisture })
                if (WaterSector.Works(colony, kind))
                    made += WaterSector.Capacity(colony, kind);
            return (long)Math.Ceiling(Math.Max(0, WaterPerDay(colony) - made) * WarnDays);
        }

        /// <summary>Whole days into the current shortage, or null.</summary>
        public static int? ShortageDay(Entity colony, DateTime now)
            => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) && db.ShortSince is DateTime since
                ? Math.Max(0, (int)Math.Floor((now - since).TotalDays)) : null;

        public static double Satisfaction(Entity colony)
            => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) ? db.Satisfaction : StartSatisfaction;

        /// <summary>Population growth multiplier: (0.5 + S/100) x the goods factor (phase 7b). 1 without a needs record.</summary>
        public static double GrowthFactor(Entity colony)
            => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) ? (0.5 + db.Satisfaction / 100.0) * GoodsGrowthFactor(colony) : 1.0;

        /// <summary>Growth stops on day 0 of a shortage.</summary>
        public static bool GrowthStopped(Entity colony) => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) && db.ShortSince != null;

        /// <summary>Industry, mining and research: × 0.9 below satisfaction 20, × 1.05 above 80, and × what an occupier gets out of a colony it took.</summary>
        public static double OutputFactor(Entity colony)
        {
            double occupied = Pulsar4X.GroundCombat.ColonyOccupations.OutputShare(colony);
            if (!colony.TryGetDataBlob<ColonyNeedsDB>(out var db))
                return occupied;
            if (db.Satisfaction < 20) return 0.9 * occupied;
            if (db.Satisfaction > 80) return 1.05 * occupied;
            return occupied;
        }

        /// <summary>
        /// People who want to leave: 5 % while starving (day 30 on), below satisfaction 30, or on rationed water (under 10 kg a
        /// person a day last month) while another need (food, consumer goods, medical supplies, luxuries) went unmet.
        /// </summary>
        public static long Leaving(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyNeedsDB>(out var db))
                return 0;
            bool starving = db.ShortSince != null && db.LastShortDay >= DeclineDay;
            bool rationed = db.WaterPerPersonMonth < WaterPerPersonPerDay - 0.05
                && ((db.ShortSince != null && db.FoodShort) || db.ConsumerMet == false || db.MedicalMet == false || db.LuxuryMet == false);
            if (!starving && !rationed && db.Satisfaction >= 30)
                return 0;
            return (long)Math.Floor(People(colony) * LeavingShare);
        }

        /// <summary>One day of consumption, the shortage clock and (every 30 days) satisfaction.</summary>
        public static void RunDay(Entity colony, DateTime now)
        {
            Ensure(colony);
            if (!colony.TryGetDataBlob<ColonyNeedsDB>(out var db) || !colony.TryGetDataBlob<ColonyInfoDB>(out var info))
                return;
            // The hotloop may run less often than daily when time jumps: consume for the days elapsed (1 on the
            // first run, so a loaded save is never charged for time before it loaded; capped at 30).
            double elapsed = db.LastDay is DateTime last ? (now - last).TotalDays : 1;
            if (elapsed < 23.0 / 24)
                return;
            int days = (int)Math.Min(30, Math.Round(elapsed));
            db.LastDay = now;
            long people = NavalAcademyCourse.PopulationOf(info);
            double needFood = people * FoodPerPersonPerDay * days;
            double comfort = people * WaterPerPersonPerDay * days;
            double gotFood = 0;
            double gotWater = 0;
            // Day by day, also when the hotloop runs for several (a Background system runs it every 10 days): a colony's
            // store need only hold a day or two of water when its pumps and treatment plants work every day.
            for (int day = 0; day < days; day++)
            {
                // The water sector (industry-water slice 1): buildings make water, people and farms turn it into waste water,
                // and treatment plants recover it, all inside the day like the farms.
                WaterSector.SourceDays(colony, 1, out double spare);
                // Air separation (industry progression plan §4.3): oxygen, argon and xenon from the body's air.
                AirSeparation.RunDays(colony, 1);
                FarmDays(colony, 1);

                gotFood += CivilianTiers.Draw(colony, FoodId, people * FoodPerPersonPerDay, out double foodPoints, db.MonthDiet);
                db.MonthFoodTierPoints += foodPoints;
                db.MonthFoodNeeded += Math.Ceiling(people * FoodPerPersonPerDay);
                double dayComfort = people * WaterPerPersonPerDay;
                double dayWater = Draw(colony, WaterId, dayComfort);
                // Above comfort, people take what the water buildings could have made but had no room to store, up to 200 kg each.
                if (dayWater + 0.5 >= dayComfort)
                    dayWater += Math.Min(spare, people * (WaterMostPerPerson - WaterPerPersonPerDay));
                gotWater += dayWater;
                // Most of the water people use comes back as waste water, on every world.
                WaterSector.AddWaste(colony, dayWater * WaterSector.DrinkingWasteShare);
                WaterSector.TreatDays(colony, 1);
            }
            double perPerson = people > 0 ? gotWater / (people * (double)days) : WaterPerPersonPerDay;
            db.WaterPerPerson = perPerson;
            db.MonthWaterKg += gotWater;
            db.MonthPeopleDays += people * (double)days;
            // Scrap and residue above their warehouse cap go to the colony's dumps (industry progression plan §4.2).
            Pulsar4X.Industry.Dumps.RunDay(colony);
            Pulsar4X.GroundCombat.GroundTraining.RunDays(colony, days);
            Pulsar4X.GroundCombat.GroundArmyUpkeep.ConsumeSupplies(colony, days, now);
            bool foodShort = gotFood + 0.5 < needFood;
            bool waterShort = people > 0 && perPerson < WaterShortPerPerson;

            // Under 30 days of either: one warning until stock recovers.
            double? stockDays = MinDays(colony, needFood / days, comfort / days);
            if (stockDays is double dd && dd < WarnDays && db.ShortSince == null && !foodShort && !waterShort)
            {
                if (!db.LowStockWarned)
                {
                    db.LowStockWarned = true;
                    Publish(colony, EventType.SupplyWarning, now, $"{Name(colony)} has {Math.Floor(dd)} days of food and water left.");
                }
            }
            else if (stockDays is not double d2 || d2 >= WarnDays)
                db.LowStockWarned = false;

            if (foodShort || waterShort)
            {
                db.SuppliedDays = 0;
                if (db.ShortSince == null)
                {
                    db.ShortSince = now;
                    db.LastShortDay = -1;
                    ResetWindow(db);
                    Publish(colony, EventType.SupplyShortage, now,
                        $"{Name(colony)} is short of {(foodShort && waterShort ? "food and water" : foodShort ? "food" : "water")}. Growth has stopped.");
                }
            }
            else if (db.ShortSince != null)
            {
                db.SuppliedDays += days;
                if (db.SuppliedDays >= ResetDays)
                {
                    db.ShortSince = null;
                    db.SuppliedDays = 0;
                    db.LastShortDay = -1;
                    db.DeclineOwed = 0;
                    ResetWindow(db);
                }
            }

            if (db.ShortSince is DateTime since)
            {
                // Water deaths are counted against the 1 kg a day people need to live, not the comfort level.
                double toLive = people * WaterDyingPerPerson * days;
                db.WindowFoodNeeded += needFood; db.WindowFoodSupplied += gotFood;
                db.WindowWaterNeeded += toLive; db.WindowWaterSupplied += Math.Min(gotWater, toLive);
                db.FoodShort |= foodShort; db.WaterShort |= waterShort;
                int day = Math.Max(0, (int)Math.Floor((now - since).TotalDays));
                for (int d = db.LastShortDay + 1; d <= day; d++)
                    Stage(colony, db, info, d, now);
                db.LastShortDay = day;
                if (day >= DeclineDay)
                    Decline(colony, db, info, now, Math.Min(days, day - DeclineDay + 1));
            }

            if (db.LastSatisfactionTick is not DateTime tick)
                db.LastSatisfactionTick = now;
            else if ((now - tick).TotalDays >= PopulationProcessor.TickDays - 0.01)
            {
                int months = Math.Max(1, (int)Math.Floor((now - tick).TotalDays / PopulationProcessor.TickDays + 0.01));
                db.LastSatisfactionTick = now;
                if (db.MonthPeopleDays > 0)
                    db.WaterPerPersonMonth = db.MonthWaterKg / db.MonthPeopleDays;
                db.MonthWaterKg = db.MonthPeopleDays = 0;
                db.FoodTierBonus = db.MonthFoodNeeded > 0 ? db.MonthFoodTierPoints / db.MonthFoodNeeded : 0;
                db.MonthFoodTierPoints = db.MonthFoodNeeded = 0;
                db.Diet = FoodBlend.Cap(db.MonthDiet);
                db.MonthDiet = new Dictionary<string, double>();
                DrawGoods(colony, db, months);
                db.SatisfactionTarget = Target(colony, db);
                db.Satisfaction = Math.Clamp(db.Satisfaction + 0.2 * (db.SatisfactionTarget - db.Satisfaction), 0, 100);
            }
        }

        /// <summary>
        /// Monthly wants (phase 7b): per 1,000 people, drawn from the owner's stock. A want is met when the whole
        /// amount (rounded up to a kilo) came out of stock; the result drives satisfaction, growth and shortage deaths.
        /// </summary>
        static void DrawGoods(Entity colony, ColonyNeedsDB db, int months)
        {
            long people = People(colony);
            if (people <= 0)
                return;
            foreach (var id in GoodsIds)
            {
                double need = people / 1000.0 * WantPer1000(id) * months;
                double got = CivilianTiers.Draw(colony, id, need, out double points);
                bool met = got + 0.5 >= Math.Ceiling(need);
                double tierBonus = met && need > 0 ? points / Math.Ceiling(need) : 0;
                // What people replace they throw away (medical supplies are used up).
                if (id != MedicalId)
                    PopulationScrap.Discard(colony, Good(colony, id), got);
                if (id == ConsumerGoodsId) { db.ConsumerMet = met; db.ConsumerTierBonus = tierBonus; }
                else if (id == MedicalId) { db.MedicalMet = met; db.MedicalTierBonus = tierBonus; }
                else { db.LuxuryMet = met; db.LuxuryTierBonus = tierBonus; }
            }

            // Spice: only once the owner has spice as cargo (researched Spice Harvesting); a bonus when met, nothing when short.
            if (Cargo(colony, Spice.MineralId) != null)
            {
                double need = people / 1000.0 * Spice.WantPer1000(colony.Manager?.Game) * months;
                db.SpiceMet = need > 0 && Draw(colony, Spice.MineralId, need) + 0.5 >= Math.Ceiling(need);
            }
        }

        /// <summary>The satisfaction target, itemised (the base 50 first); the sum is clamped 0-100 by <see cref="Target"/>.</summary>
        public static List<(string Label, double Delta)> Breakdown(Entity colony, ColonyNeedsDB db)
        {
            var parts = new List<(string, double)> { ("Base", 50) };
            if (db.ShortSince != null && db.FoodShort) parts.Add(("Food short", -20));
            if (db.ShortSince != null && db.WaterShort) parts.Add(("Water short", -30));
            else if (WaterBonus(db.WaterPerPersonMonth) is double water && Math.Abs(water) >= 0.5)
                parts.Add((water < 0 ? "Water rationed" : "Plenty of water", Math.Round(water, 1)));
            if (db.ConsumerMet is bool c) parts.Add(c ? ("Consumer goods", ConsumerMetBonus) : ("Consumer goods short", ConsumerMissPenalty));
            if (db.MedicalMet is bool m) parts.Add(m ? ("Medical supplies", MedicalMetBonus) : ("Medical supplies short", MedicalMissPenalty));
            if (db.LuxuryMet is bool l) parts.Add(l ? ("Luxury goods", LuxuryMetBonus) : ("Luxury goods short", LuxuryMissPenalty));
            // Tiered goods: the extra points of the better tiers people had last month.
            if (!(db.ShortSince != null && db.FoodShort)) AddTier(parts, "Food quality", db.FoodTierBonus);
            if (db.ConsumerMet == true) AddTier(parts, "Consumer goods quality", db.ConsumerTierBonus);
            if (db.MedicalMet == true) AddTier(parts, "Medical supplies quality", db.MedicalTierBonus);
            if (db.LuxuryMet == true) AddTier(parts, "Luxury goods quality", db.LuxuryTierBonus);
            var game = colony.Manager?.Game;
            // Spice is a bonus only: no line at all when short or unknown.
            if (db.SpiceMet == true) parts.Add(("Spice", Spice.SatisfactionBonus(game)));
            // Food variety (slice 3): a colony that eats from its stores gains up to +6 for a varied pantry, with diminishing returns.
            var diet = DietOf(colony, db);
            if (Math.Round(BlendMath.VarietyBonus(diet), 1) is double variety && variety >= 0.5)
                parts.Add(("Food variety", variety));
            if (Math.Round(CivilianTiers.MonotonyPenalty(People(colony), BlendMath.EffectiveTypes(diet)), 1) is double dull && dull <= -0.5)
                parts.Add(("Dull diet", dull));
            if (game != null && Pulsar4X.Factions.FactionSpending.PaysWages(game, colony.FactionOwnerID)
                && colony.TryGetDataBlob<ColonyWorkforceDB>(out var wf) && wf.Employed > 0
                && game.Factions.TryGetValue(colony.FactionOwnerID, out var faction)
                && faction.TryGetDataBlob<FactionInfoDB>(out var fi))
            {
                bool unpaid = fi.Money.GetCurrentFunds() < 0;
                parts.Add(unpaid ? ("Wages unpaid", -15) : ("Wages paid", 5));
                // The colony's wage level, only while wages are paid; none at the baseline 1x.
                if (!unpaid && wf.WageLevel != 1.0)
                    parts.Add(($"Wage level {wf.WageLevel * 100:0}%", Workforce.WageSatisfaction(wf.WageLevel)));
            }
            if (!Habitable(colony) && colony.TryGetDataBlob<ColonyInfoDB>(out var info)
                && info.Population.Keys.Any(id => MigrationPlanner.Crowded(colony, id, includeLeaving: false) > 0))
                parts.Add(("Overcrowded", -15));
            if (colony.TryGetDataBlob<Pulsar4X.Weapons.ColonyStrikeDB>(out var struck) && struck.RecentlyStruck(colony.StarSysDateTime))
                parts.Add(("Bombarded from orbit", Pulsar4X.Weapons.GroundStrike.BombardedSatisfaction));
            return parts;
        }

        /// <summary>The blend of the food people ate last month, every kind and tier; before the first month, the store's.</summary>
        public static IReadOnlyDictionary<string, double> DietOf(Entity colony, ColonyNeedsDB db)
            => db.Diet.Count > 0 ? db.Diet : CivilianTiers.Pantry(colony);

        static void AddTier(List<(string, double)> parts, string label, double bonus)
        {
            if (Math.Round(bonus, 1) is double points && points > 0)
                parts.Add((label, points));
        }

        /// <summary>
        /// Satisfaction from last month's water per person (above the short level): −10 while rationed under 10 kg, else up to
        /// +6 at 200 kg, rising with the log of the amount (+3 at about 45 kg).
        /// </summary>
        public static double WaterBonus(double perPerson)
        {
            if (perPerson < WaterPerPersonPerDay - 0.05)
                return WaterRationedPenalty;
            double plenty = Math.Log(Math.Min(perPerson, WaterMostPerPerson) / WaterPerPersonPerDay) / Math.Log(WaterMostPerPerson / WaterPerPersonPerDay);
            return WaterPlentyMaxBonus * Math.Clamp(plenty, 0, 1);
        }

        /// <summary>Satisfaction target: 50, food short −20, water short −30 (rationed −10, plenty up to +6, <see cref="WaterBonus"/>), consumer +5 / −10, medical +5 / −15, luxuries +5 / −5, spice + a small setting (no penalty), food variety up to +6, wages +5 / −15 (and the wage level while paid, <see cref="Workforce.WageSatisfaction"/>), overcrowded −15, bombarded from orbit in the last 30 days −20.</summary>
        public static double Target(Entity colony, ColonyNeedsDB db)
            => Math.Clamp(Breakdown(colony, db).Sum(p => p.Delta), 0, 100);

        static void Stage(Entity colony, ColonyNeedsDB db, ColonyInfoDB info, int day, DateTime now)
        {
            if (day > 0 && day % StepDays == 0)
            {
                // Under 1 kg of water a person a day, people die from the first step, not day 90.
                bool thirst = db.WindowWaterNeeded > 0 && db.WindowWaterSupplied + 0.5 < db.WindowWaterNeeded;
                if (day >= DeathDay || thirst)
                    Deaths(colony, db, info, now, day);
                else if (day >= WarnEveryFromDay)
                    Publish(colony, EventType.SupplyWarning, now, $"{Name(colony)} has been short for {day} days. Deaths begin on day {DeathDay}.");
                else if (day == DeclineDay)
                    Publish(colony, EventType.SupplyWarning, now, $"{Name(colony)} has been short for {day} days. People are leaving.");
                ResetWindow(db);
            }
        }

        /// <summary>Unfed share over the last window, water (against the 1 kg a day to live) counted double (a full water outage is 2 %/10 days).</summary>
        public static double UnfedShare(ColonyNeedsDB db)
        {
            double food = db.WindowFoodNeeded > 0 ? Math.Max(0, 1 - db.WindowFoodSupplied / db.WindowFoodNeeded) : 0;
            double water = db.WindowWaterNeeded > 0 ? Math.Max(0, 1 - db.WindowWaterSupplied / db.WindowWaterNeeded) : 0;
            return Math.Max(food, 2 * water);
        }

        static void Deaths(Entity colony, ColonyNeedsDB db, ColonyInfoDB info, DateTime now, int day)
        {
            long people = NavalAcademyCourse.PopulationOf(info);
            long dead = (long)Math.Floor(DeathRate * UnfedShare(db) * MedicalFactor(colony) * people);
            if (dead <= 0)
                return;
            Remove(info, dead);
            db.DeathsTotal += dead;
            Publish(colony, EventType.PopulationStarved, now, $"{dead} people died at {Name(colony)} after {day} days of shortage.");
        }

        static void Decline(Entity colony, ColonyNeedsDB db, ColonyInfoDB info, DateTime now, int days)
        {
            long people = NavalAcademyCourse.PopulationOf(info);
            db.DeclineOwed += people * (1 - Math.Pow(1 - DeclinePerMonth, days / PopulationProcessor.TickDays));
            long gone = (long)Math.Floor(db.DeclineOwed);
            if (gone <= 0)
                return;
            db.DeclineOwed -= gone;
            Remove(info, gone);
            db.LeftTotal += gone;
            int? day = ShortageDay(colony, now);
            if (day is int d && d % StepDays == 0)
                Publish(colony, EventType.PopulationLeft, now, $"People are leaving {Name(colony)}: {db.LeftTotal} gone so far.");
        }

        internal static void Remove(ColonyInfoDB info, long count)
        {
            while (count > 0)
            {
                int take = (int)Math.Min(int.MaxValue, count);
                NavalAcademyCourse.TakePeople(info, take);
                count -= take;
            }
            if (info.OwningEntity != null)
                Workforce.Recalc(info.OwningEntity);
        }

        internal static double Draw(Entity colony, string id, double need)
        {
            if (need <= 0)
                return 0;
            var cargo = Cargo(colony, id);
            if (cargo == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            long want = (long)Math.Ceiling(need);
            long have = storage.GetUnitsStored(cargo, false);
            return storage.RemoveCargoByUnit(cargo, Math.Min(want, have));
        }

        static double? MinDays(Entity colony, double needFood, double needWater)
        {
            double? best = null;
            if (needFood > 0) best = NeedStock(colony, FoodId) / needFood;
            if (needWater > 0) { double w = Stock(colony, WaterId) / needWater; best = best is double b ? Math.Min(b, w) : w; }
            return best;
        }

        static void ResetWindow(ColonyNeedsDB db)
        {
            db.WindowFoodNeeded = db.WindowFoodSupplied = db.WindowWaterNeeded = db.WindowWaterSupplied = 0;
            db.FoodShort = db.WaterShort = false;
        }

        /// <summary>
        /// Farms grow food on their own: every agriculture line turns 1 kg water (and the 1 kWh
        /// its nameplate draws) into 1 kg food per point per day, scaled by infrastructure, life-support power, essential
        /// staffing and the satisfaction output factor, until the food rule's Make (IndustryMin), else the food row's Max (else
        /// 180 days of use, at least 30 t).
        /// Fertiliser in stock grows up to a quarter more (<see cref="Fertiliser"/>), and a Hydroponics line grows food at the specialist's rate.
        /// Food is never queued as an industry job (the market pass skips it). Runs inside the needs pass so a background system (whose hotloops run
        /// less often) still grows the right amount for the days elapsed. Returns kg grown.
        /// </summary>
        public static long FarmDays(Entity colony, int days)
        {
            if (days <= 0 || !colony.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industry))
                return 0;
            // Food is the only agriculture recipe and the farms grow it here; a stray food job would double it.
            string agriculture = Agriculture(colony);
            string foodId = Good(colony, FoodId);
            foreach (var line in industry.ProductionLines.Values)
            {
                if (line.IndustryTypeRates != null && line.IndustryTypeRates.ContainsKey(agriculture))
                    line.Jobs.RemoveAll(j => j.ItemGuid == foodId);
            }
            if (FarmsPaused(colony))
                return 0;
            double rate = FarmRate(colony, days, out double fertilised);
            if (rate <= 0)
                return 0;
            var food = Cargo(colony, FoodId);
            var water = Cargo(colony, WaterId);
            if (food == null || water == null || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
                return 0;
            long cap = FoodCap(colony);
            long stock = NeedStock(colony, FoodId);
            long grow = (long)Math.Floor(rate * days);
            grow = Math.Min(grow, Math.Max(0, cap - stock));
            grow = Math.Min(grow, storage.GetUnitsStored(water, false));
            if (grow <= 0)
                return 0;
            long used = storage.RemoveCargoByUnit(water, grow);
            WaterSector.AddWaste(colony, used * WaterSector.FarmWasteShare);
            Fertiliser.Spread(colony, used, fertilised);
            return FarmKinds.Grow(colony, industry, storage, food, used);
        }

        /// <summary>
        /// The colony's farm points: kg of food (and of water) its agriculture lines can turn over a day at full share. A bio
        /// specialist's line (Hydroponics) counts at its sector's rate (<see cref="Sectors.PointFactor"/>).
        /// </summary>
        public static double FarmPoints(Entity colony)
        {
            if (!colony.TryGetDataBlob<Pulsar4X.Industry.IndustryAbilityDB>(out var industry))
                return 0;
            string agriculture = Agriculture(colony);
            var food = Cargo(colony, FoodId) as IConstructableDesign;
            double points = 0;
            foreach (var line in industry.ProductionLines.Values)
                if (line.IndustryTypeRates != null && line.IndustryTypeRates.TryGetValue(agriculture, out var rate))
                    points += FarmKinds.LinePoints(colony, line, rate, food);
            return points;
        }

        /// <summary>
        /// The farms' food a day at full stock room, kg (the same in water): the agriculture lines' points, scaled as
        /// <see cref="FarmDays"/> scales them, with the fertiliser in stock spread over <paramref name="days"/>
        /// (<paramref name="fertilised"/>: the share of full use it covers). 0 without farms.
        /// </summary>
        static double FarmRate(Entity colony, int days, out double fertilised)
        {
            fertilised = 0;
            double points = FarmPoints(colony);
            if (points <= 0)
                return 0;
            double plain = points
                * InfrastructureProcessor.GetEfficiency(colony)
                * Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.LifeSupport)
                * Workforce.Share(colony, StaffTier.Essential)
                * OutputFactor(colony);
            fertilised = Fertiliser.Coverage(colony, plain * days);
            return plain * (1 + Fertiliser.Boost * fertilised);
        }

        /// <summary>
        /// Water the farms draw a day, kg (<see cref="FarmDays"/>: 1 kg water for each 1 kg of food grown). They grow at their full
        /// rate while the food stock is below its cap (<see cref="FoodCap"/>), and once it is there only replace what is eaten, so this is
        /// the full rate capped at the larger of the room left and a day's food. 0 while the farms are paused.
        /// </summary>
        public static double FarmWaterPerDay(Entity colony)
        {
            if (FarmsPaused(colony))
                return 0;
            double rate = FarmRate(colony, 1, out _);
            if (rate <= 0)
                return 0;
            double room = Math.Max(0, FoodCap(colony) - NeedStock(colony, FoodId));
            return Math.Min(rate, Math.Max(room, FoodPerDay(colony)));
        }

        /// <summary>All the water drawn a day: the people's (<see cref="WaterPerDay"/>) and the farms' (<see cref="FarmWaterPerDay"/>).</summary>
        public static double WaterUsePerDay(Entity colony) => WaterPerDay(colony) + FarmWaterPerDay(colony);

        /// <summary>True while the player has paused the colony's farms (<see cref="ColonyNeedsDB.FarmsPaused"/>).</summary>
        public static bool FarmsPaused(Entity colony)
            => colony.TryGetDataBlob<ColonyNeedsDB>(out var db) && db.FarmsPaused;

        /// <summary>
        /// Food the farms grow on the next day, kg, as <see cref="FarmDays"/> grows it: their rate (<see cref="FarmRate"/>), capped
        /// by the room below <see cref="FoodCap"/> and by the water in stock. 0 while paused.
        /// </summary>
        public static double FarmGrowPerDay(Entity colony)
        {
            if (FarmsPaused(colony))
                return 0;
            double rate = FarmRate(colony, 1, out _);
            double room = Math.Max(0, FoodCap(colony) - NeedStock(colony, FoodId));
            return Math.Min(rate, Math.Min(room, Stock(colony, WaterId)));
        }

        /// <summary>
        /// The farms' state for the Industry window (a <see cref="Pulsar4X.Api.PassiveFarmStatus"/> value), first that applies:
        /// paused; no life-support power; water in stock short of the day's growth; stock within a day's eating of
        /// <see cref="FoodCap"/> (the needs pass grows before the people eat, so a full store sits one day's food below the cap); else growing.
        /// </summary>
        public static string FarmStatus(Entity colony)
        {
            if (FarmsPaused(colony))
                return PassiveFarmStatus.Paused;
            if (Pulsar4X.Energy.ColonyPowerProcessor.Satisfaction(colony, Pulsar4X.Energy.PowerTier.LifeSupport) <= 0)
                return PassiveFarmStatus.NoPower;
            double room = Math.Max(0, FoodCap(colony) - NeedStock(colony, FoodId));
            double want = Math.Min(FarmRate(colony, 1, out _), room);
            if (want >= 1 && Stock(colony, WaterId) < want)
                return PassiveFarmStatus.WaitingOnWater;
            if (room <= Math.Ceiling(FoodPerDay(colony)))
                return PassiveFarmStatus.AtCap;
            return PassiveFarmStatus.Growing;
        }

        /// <summary>
        /// True when the colony sits on open water (hydrosphere extent 30 or more) and its people need no life support:
        /// Earth. A dry world, or an icy-moon sea (the Ocean flag without a hydrosphere), does not count. Where a Water Works
        /// (<see cref="WaterPlantKind.Pump"/>) can pump (industry-water slice 1; it replaced the interim free water).
        /// </summary>
        public static bool HasLocalWater(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity?.Manager == null)
                return false;
            if (!info.PlanetEntity.TryGetDataBlob<AtmosphereDB>(out var atmo) || !atmo.Hydrosphere || atmo.HydrosphereExtent < 30)
                return false;
            return Habitable(colony);
        }

        /// <summary>
        /// Food stock farms grow up to: the warehouse Make when set, else the food row's Max, else 180 days of use (at least 30 t);
        /// never less than <see cref="WarnDays"/> of the colony's own eating, so a Make sized for sale cannot starve the people.
        /// </summary>
        public static long FoodCap(Entity colony)
        {
            // The warehouse Make (IndustryMin) is where the farms stop, as for any industry, on top of the 30 days the
            // people eat (since 2026-12-23 everyone eats from stock), so a selling bloc still has its Make to sell.
            string foodId = Good(colony, FoodId);
            long own = (long)Math.Ceiling(FoodPerDay(colony) * WarnDays);
            if (Pulsar4X.Logistics.StockRules.Get(colony, foodId)?.Min is long make)
                return Pulsar4X.Logistics.StockRules.UsesPlayerStockRules(colony) ? make : make + own;
            if (colony.TryGetDataBlob<ColonyMarketPolicyDB>(out var policy) && policy.Rows.TryGetValue(foodId, out var row) && row.Max > 0)
                return Math.Max(row.Max, own);
            return Math.Max(30_000, (long)Math.Ceiling(FoodPerDay(colony) * HoldDays));
        }

        static string Name(Entity colony) => colony.GetName(colony.FactionOwnerID);

        static void Publish(Entity colony, EventType type, DateTime now, string message)
            => colony.Manager.Game.Events.Publish(Event.Create(type, now, message, colony.FactionOwnerID, colony.Manager.ManagerID, colony.Id));
    }

    /// <summary>Daily food and water (multi-faction phase 7a). Keyed on the needs record.</summary>
    public class ColonyNeedsProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromDays(1);
        public TimeSpan FirstRunOffset => TimeSpan.FromHours(0.25);
        public Type GetParameterType => typeof(ColonyNeedsDB);
        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds) => ColonyNeeds.RunDay(entity, entity.StarSysDateTime);

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            var colonies = manager.GetAllEntitiesWithDataBlob<ColonyNeedsDB>();
            foreach (var colony in colonies)
                ColonyNeeds.RunDay(colony, manager.StarSysDateTime);
            return colonies.Count;
        }
    }
}
