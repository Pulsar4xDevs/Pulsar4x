using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;

namespace Pulsar4X.Industry
{
    public class MineralDeposit
    {
        [JsonProperty]
        public Masked<long> Amount { get; internal set; }
        [JsonProperty]
        public long HalfOriginalAmount { get; internal set; }
        [JsonProperty]
        public double Accessibility { get; internal set; }
    }

    public class MineralsDB : BaseDataBlob
    {
        /// <summary>Crust (and the only layer on asteroids). Unchanged from the pre-layer minerals dict.</summary>
        [PublicAPI]
        public Dictionary<int, MineralDeposit> Minerals { get; internal set; }

        [JsonProperty]
        public Dictionary<int, MineralDeposit> MantleMinerals { get; internal set; }

        [JsonProperty]
        public Dictionary<int, MineralDeposit> SeabedMinerals { get; internal set; }

        /// <summary>True once mantle/seabed have been generated or skipped for this body (old saves start false).</summary>
        [JsonProperty]
        public bool LayersGenerated { get; internal set; }

        public MineralsDB()
        {
            Minerals = new();
            MantleMinerals = new();
            SeabedMinerals = new();
        }

        public MineralsDB(MineralsDB other)
        {
            Minerals = new Dictionary<int, MineralDeposit>(other.Minerals);
            MantleMinerals = new Dictionary<int, MineralDeposit>(other.MantleMinerals ?? new());
            SeabedMinerals = new Dictionary<int, MineralDeposit>(other.SeabedMinerals ?? new());
            LayersGenerated = other.LayersGenerated;
        }

        public Dictionary<int, MineralDeposit> For(DepositLayer layer)
        {
            EnsureLayerDicts();
            return layer switch
            {
                DepositLayer.Crust => Minerals,
                DepositLayer.Mantle => MantleMinerals,
                DepositLayer.Seabed => SeabedMinerals,
                _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, null),
            };
        }

        /// <summary>
        /// Grants full access to all mineral deposit data for the specified faction.
        /// Call this when a faction establishes a colony. Crust only — mantle and seabed stay hidden until surveyed.
        /// </summary>
        /// <param name="factionMask">The faction's bit mask from FactionInfoDB.FactionMask.</param>
        public void GrantFactionAccess(int factionMask)
        {
            GrantAccess(Minerals, factionMask, full: true);
        }

        /// <summary>
        /// Grants partial access to all mineral deposit data for the specified faction.
        /// Call this when a faction completes a geo survey. Crust only.
        /// </summary>
        /// <param name="factionMask">The faction's bit mask from FactionInfoDB.FactionMask.</param>
        public void GrantFactionPartialAccess(int factionMask)
        {
            GrantAccess(Minerals, factionMask, full: false);
        }

        /// <summary>Grants full (exact) access to every deposit on the given layer.</summary>
        public void GrantLayerAccess(DepositLayer layer, int factionMask)
        {
            GrantAccess(For(layer), factionMask, full: true);
        }

        static void GrantAccess(Dictionary<int, MineralDeposit> deposits, int factionMask, bool full)
        {
            foreach (var deposit in deposits.Values)
            {
                var amount = deposit.Amount;
                if (full)
                    amount.GrantFull(factionMask);
                else
                    amount.GrantPartial(factionMask);
                deposit.Amount = amount;
            }
        }

        internal void EnsureLayerDicts()
        {
            Minerals ??= new();
            MantleMinerals ??= new();
            SeabedMinerals ??= new();
        }

        public override object Clone()
        {
            return new MineralsDB(this);
        }

        public new static List<Type> GetDependencies() => new List<Type>();
    }
}
