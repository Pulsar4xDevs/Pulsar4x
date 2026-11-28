using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.DataStructures;
using Pulsar4X.Colonies;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;

namespace Pulsar4X.Industry
{
    public static class MiningHelper
    {
        public const string CrustMiningTechId = "tech-crust-mining";

        /// <summary>
        /// Seabed deposits only exist on bodies with a hydrosphere extent of at least 30,
        /// or with the blueprint <c>Ocean</c> flag (e.g. icy-moon seas).
        /// </summary>
        public static bool HasOcean(Entity body)
        {
            if (body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && info.Ocean)
                return true;
            if (!body.TryGetDataBlob<AtmosphereDB>(out var atmo))
                return false;
            return atmo.Hydrosphere && atmo.HydrosphereExtent >= 30;
        }

        /// <summary>Mantle deposits exist on terrestrial planets, moons and dwarf planets only.</summary>
        public static bool HasMantle(Entity body)
            => body.TryGetDataBlob<SystemBodyInfoDB>(out var info) && IsMantleBodyType(info.BodyType);

        public static bool IsMantleBodyType(BodyType type)
            => type is BodyType.Terrestrial or BodyType.Moon or BodyType.DwarfPlanet;

        /// <summary>
        /// Additive accessibility bonus from Crust Mining at the faction's current level, applied to crust (surface) deposits
        /// (<c>[Level] * 0.05</c>, 0 at level 0, 0.25 at level 5). Returns 0 if the tech is
        /// missing or still locked (locked techs live in <c>LockedTechs</c>, not <c>Techs</c>).
        /// This is a runtime bonus, not baked into a mine design. Uxie should call this with
        /// the viewer's <see cref="FactionInfoDB"/> and pass the result to
        /// <see cref="EffectiveAccessibility"/> when showing deposit accessibility for the
        /// viewer's own mines (DepositAccess / MineralMiningRow). Leave raw accessibility
        /// in MineralsDBDisplay and BlueprintsWindow.
        /// </summary>
        public static double AccessibilityBonus(FactionInfoDB? faction)
        {
            if (faction?.Data?.Techs == null)
                return 0;
            if (!faction.Data.Techs.TryGetValue(CrustMiningTechId, out var tech))
                return 0;
            return tech.TechDataFormula();
        }

        /// <summary>
        /// Crust (surface) deposit accessibility plus Crust Mining bonus, capped at 1. A deposit whose raw
        /// accessibility is 0 stays 0 (it is never opened by the bonus). Uxie should display
        /// this figure, not the raw deposit accessibility, on the colony mining view.
        /// </summary>
        public static double EffectiveAccessibility(MineralDeposit deposit, double bonus)
        {
            if (deposit == null || deposit.Accessibility <= 0)
                return 0;
            if (!double.IsFinite(bonus) || bonus < 0)
                bonus = 0;
            return Math.Min(1.0, deposit.Accessibility + bonus);
        }

        /// <summary>
        /// Recalculates <see cref="MiningDB.ActualMiningRate"/> for every colony the faction
        /// owns. ResearchProcessor calls this when Crust Mining levels up so existing mines
        /// pick up the new bonus without being redesigned.
        /// </summary>
        public static void RefreshFactionMiningRates(Game? game, int factionId)
        {
            if (game == null)
                return;
            foreach (var system in game.Systems)
            {
                foreach (var colony in system.GetAllEntitiesWithDataBlob<MiningDB>())
                {
                    if (colony.FactionOwnerID == factionId)
                        MineResourcesProcessor.CalcMaxRate(colony);
                }
            }
        }

        public static Dictionary<int, long> CalculateActualMiningRates(Entity colonyEntity)
        {
            if (!colonyEntity.TryGetDataBlob<MiningDB>(out var miningDB))
                throw new Exception("Entity does not have MiningDB");
            if (!colonyEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB))
                throw new Exception("Entity does not have ColonyInfoDB");
            if (!colonyInfoDB.PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB))
                throw new Exception("Planet entity does not have MineralsDB");

            float miningBonuses = 1.0f;
            if (colonyEntity.TryGetDataBlob<ColonyBonusesDB>(out var colonyBonusesDB))
            {
                miningBonuses = colonyBonusesDB.GetBonus(AbilityType.Mine);
            }

            var planetMinerals = mineralsDB.Minerals;
            var mineRates = new Dictionary<int, long>();
            double accessBonus = 0;
            if (colonyEntity.Manager?.Game != null
                && colonyEntity.Manager.Game.Factions.TryGetValue(colonyEntity.FactionOwnerID, out var owner)
                && owner.TryGetDataBlob<FactionInfoDB>(out var factionInfo))
            {
                accessBonus = AccessibilityBonus(factionInfo);
            }

            // A mine design lists every mineral it can extract. A body only has some of them.
            foreach (var (key, baseRate) in miningDB.BaseMiningRate)
            {
                if (!planetMinerals.TryGetValue(key, out var deposit))
                    continue;
                double actualRate = baseRate * miningBonuses * EffectiveAccessibility(deposit, accessBonus);
                mineRates[key] = Convert.ToInt64(actualRate);
            }

            return mineRates;
        }

        /// <summary>
        /// Annual production of one mineral by every colony on the body (all factions), at each colony's
        /// current actual rate. The figure is the true sum, not limited by what a viewer can see.
        /// </summary>
        public static long BodyAnnualProduction(Entity body, int mineralId)
        {
            long total = 0;
            foreach (var colony in body.ColoniesOnBody())
            {
                if (colony.TryGetDataBlob<MiningDB>(out var mining)
                    && mining.ActualMiningRate.TryGetValue(mineralId, out var rate))
                    total += 365 * rate;
            }
            return total;
        }

        /// <summary>Years until <paramref name="amount"/> runs out at <paramref name="annual"/>; null if nothing mines it.</summary>
        public static double? YearsToDepletion(long? amount, long annual)
            => amount is long a && annual > 0 ? (double)a / annual : null;

        /// <summary>
        /// Subtract mined units and cube accessibility down the same way the colony mine does.
        /// A zero or negative half-original amount does not divide; accessibility drops to the floor.
        /// </summary>
        public static void Deplete(MineralDeposit deposit, long unitsMined)
        {
            if (deposit == null)
                return;
            if (unitsMined < 0)
                unitsMined = 0;

            long next = deposit.Amount.Actual - unitsMined;
            if (next < 0)
                next = 0;

            var amount = deposit.Amount;
            amount.Actual = next;
            deposit.Amount = amount;

            if (deposit.HalfOriginalAmount <= 0)
            {
                deposit.Accessibility = 0.1;
                return;
            }

            double access = Math.Pow((float)next / deposit.HalfOriginalAmount, 3) * deposit.Accessibility;
            deposit.Accessibility = GeneralMath.Clamp(access, 0.1, deposit.Accessibility);
        }
    }
}
