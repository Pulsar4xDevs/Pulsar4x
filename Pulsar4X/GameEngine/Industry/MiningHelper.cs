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
        public const string CrustMiningTechId = CoreIds.CrustMiningTech;
        public const string MantleMiningTechId = CoreIds.MantleMiningTech;
        public const string SeabedMiningTechId = CoreIds.SeabedMiningTech;

        public static string MiningTechId(DepositLayer layer) => layer switch
        {
            DepositLayer.Mantle => MantleMiningTechId,
            DepositLayer.Seabed => SeabedMiningTechId,
            _ => CrustMiningTechId,
        };

        public const string BulkOreTechId = CoreIds.BulkOreTech;
        public const string BaseMetalsTechId = CoreIds.BaseMetalsTech;
        public const string StrategicMineralsTechId = CoreIds.StrategicMineralsTech;

        /// <summary>
        /// The mineral group techs (mining rework 3.3D) and the mineral UniqueIDs each one speeds up. Each tech's
        /// DataFormula is the multiplier on its minerals' colony mine rates, applied at run time like the layer techs.
        /// </summary>
        public static IReadOnlyDictionary<string, string[]> MineralGroups { get; } = new Dictionary<string, string[]>
        {
            [BulkOreTechId] = new[] { "iron", "aluminium", "silicon", "graphite", "hydrocarbons", "water", "regolith" },
            [BaseMetalsTechId] = new[] { "copper", "nickel", "chromium", "tungsten", "titanium", "lithium", "cobalt" },
            [StrategicMineralsTechId] = new[] { "fissionables", "rare-earth-elements" },
        };

        /// <summary>
        /// Mine rate multipliers from the faction's mineral group techs, keyed by mineral id (int). A mineral with no
        /// researched group tech is absent (multiplier 1). On top of Mining Production, which is in the design.
        /// </summary>
        public static Dictionary<int, double> GroupMultipliers(FactionInfoDB? faction, Game? game)
        {
            var multipliers = new Dictionary<int, double>();
            if (faction?.Data?.Techs == null || game == null)
                return multipliers;
            foreach (var (techId, minerals) in MineralGroups)
            {
                if (!faction.Data.Techs.TryGetValue(techId, out var tech) || tech.Level <= 0)
                    continue;
                double multiplier = tech.TechDataFormula();
                foreach (var mineralId in minerals)
                {
                    if (game.StartingGameData.Minerals.TryGetValue(mineralId, out var mineral))
                        multipliers[mineral.ID] = multiplier;
                }
            }
            return multipliers;
        }

        public static IReadOnlyList<DepositLayer> Layers { get; } = new[]
        {
            DepositLayer.Crust, DepositLayer.Mantle, DepositLayer.Seabed,
        };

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
            => AccessibilityBonus(faction, DepositLayer.Crust);

        /// <summary>
        /// Additive accessibility bonus from the layer's mining tech (<c>[Level] * 0.05</c>).
        /// <see cref="CrustMiningTechId"/> applies only to crust, <see cref="MantleMiningTechId"/>
        /// only to mantle, and <see cref="SeabedMiningTechId"/> only to seabed. Returns 0 if
        /// the tech is missing or still locked.
        /// </summary>
        public static double AccessibilityBonus(FactionInfoDB? faction, DepositLayer layer)
        {
            if (faction?.Data?.Techs == null)
                return 0;
            if (!faction.Data.Techs.TryGetValue(MiningTechId(layer), out var tech))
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

        /// <summary>Crust actual rates. Existing callers and the MiningDB crust view use this.</summary>
        public static Dictionary<int, long> CalculateActualMiningRates(Entity colonyEntity)
            => CalculateActualMiningRates(colonyEntity, DepositLayer.Crust);

        /// <summary>
        /// Actual rates for mines on <paramref name="layer"/>. An unknown layer (no
        /// <see cref="MineralsDB.GrantLayerAccess"/> / access is <see cref="AccessLevel.None"/>)
        /// yields 0. By-product minerals are taken only from this layer's deposit dict.
        /// </summary>
        public static Dictionary<int, long> CalculateActualMiningRates(Entity colonyEntity, DepositLayer layer)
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

            var planetMinerals = mineralsDB.For(layer);
            var mineRates = new Dictionary<int, long>();
            FactionInfoDB? factionInfo = null;
            if (colonyEntity.Manager?.Game != null
                && colonyEntity.Manager.Game.Factions.TryGetValue(colonyEntity.FactionOwnerID, out var owner))
            {
                owner.TryGetDataBlob(out factionInfo);
            }
            else if (colonyEntity.GetFactionOwner != null)
                colonyEntity.GetFactionOwner.TryGetDataBlob(out factionInfo);
            double accessBonus = AccessibilityBonus(factionInfo, layer);
            var groupMultipliers = GroupMultipliers(factionInfo, colonyEntity.Manager?.Game);
            int factionMask = factionInfo?.FactionMask ?? 0;

            // A mine design lists every mineral it can extract, including by-products.
            // Those by-products are looked up in this layer only.
            foreach (var (key, baseRate) in miningDB.BaseRate(layer))
            {
                if (!planetMinerals.TryGetValue(key, out var deposit))
                    continue;
                if (!LayerIsKnown(deposit, factionMask))
                    continue;
                double actualRate = baseRate * miningBonuses * EffectiveAccessibility(deposit, accessBonus)
                    * (groupMultipliers.TryGetValue(key, out var groupMultiplier) ? groupMultiplier : 1);
                mineRates[key] = Convert.ToInt64(actualRate);
            }

            return mineRates;
        }

        /// <summary>True when this faction has been granted access to the deposit (not <see cref="AccessLevel.None"/>).</summary>
        public static bool LayerIsKnown(MineralDeposit deposit, int factionMask)
            => deposit != null && deposit.Amount.GetAccess(factionMask) != AccessLevel.None;

        /// <summary>Recalculates mining rates for every colony on the body (after a layer survey completes).</summary>
        public static void RefreshBodyMiningRates(Entity? body)
        {
            if (body == null)
                return;
            foreach (var colony in body.ColoniesOnBody())
            {
                if (colony.HasDataBlob<MiningDB>())
                    MineResourcesProcessor.CalcMaxRate(colony);
            }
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
                if (!colony.TryGetDataBlob<MiningDB>(out var mining))
                    continue;
                foreach (var layer in Layers)
                {
                    if (mining.ActualRate(layer).TryGetValue(mineralId, out var rate))
                        total += 365 * rate;
                }
            }
            return total;
        }

        /// <summary>
        /// Annual production of one mineral on one layer by every colony on the body (all factions).
        /// Depletion of a layer's deposit is judged against this, not the all-layer sum.
        /// </summary>
        public static long BodyAnnualProduction(Entity body, int mineralId, DepositLayer layer)
        {
            long total = 0;
            foreach (var colony in body.ColoniesOnBody())
            {
                if (!colony.TryGetDataBlob<MiningDB>(out var mining))
                    continue;
                if (mining.ActualRate(layer).TryGetValue(mineralId, out var rate))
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
