using System.Collections.Generic;
using Pulsar4X.Api;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Stringify = Pulsar4X.Api.Stringify;

namespace Pulsar4X.Industry
{
    public class MiningDB : BaseDataBlob, IAbilityDescription
    {
        /// <summary>Crust base rates. Old saves and the existing API treat this as the only rate dict.</summary>
        public Dictionary<int, long> BaseMiningRate { get; set; }
        /// <summary>Crust actual rates (accessibility, layer knowledge and the crust-mining bonus applied).</summary>
        public Dictionary<int, long> ActualMiningRate { get; set; }

        [JsonProperty]
        public Dictionary<int, long> MantleBaseMiningRate { get; set; }
        [JsonProperty]
        public Dictionary<int, long> MantleActualMiningRate { get; set; }
        [JsonProperty]
        public Dictionary<int, long> SeabedBaseMiningRate { get; set; }
        [JsonProperty]
        public Dictionary<int, long> SeabedActualMiningRate { get; set; }

        public int NumberOfMines { get; set;} = 0;
        [JsonIgnore]
        public Dictionary<int, MineralDeposit> MineralDeposit => ((OwningEntity.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity.TryGetDataBlob<MineralsDB>(out var mineralsDB) ? mineralsDB : throw new KeyNotFoundException(nameof(MineralsDB))).Minerals;

        public MiningDB()
        {
            BaseMiningRate = new Dictionary<int, long>();
            ActualMiningRate = new Dictionary<int, long>();
            MantleBaseMiningRate = new Dictionary<int, long>();
            MantleActualMiningRate = new Dictionary<int, long>();
            SeabedBaseMiningRate = new Dictionary<int, long>();
            SeabedActualMiningRate = new Dictionary<int, long>();
        }

        public Dictionary<int, long> BaseRate(DepositLayer layer)
        {
            EnsureLayerRates();
            return layer switch
            {
                DepositLayer.Mantle => MantleBaseMiningRate,
                DepositLayer.Seabed => SeabedBaseMiningRate,
                _ => BaseMiningRate,
            };
        }

        public Dictionary<int, long> ActualRate(DepositLayer layer)
        {
            EnsureLayerRates();
            return layer switch
            {
                DepositLayer.Mantle => MantleActualMiningRate,
                DepositLayer.Seabed => SeabedActualMiningRate,
                _ => ActualMiningRate,
            };
        }

        public void SetBaseRate(DepositLayer layer, Dictionary<int, long> rates)
        {
            EnsureLayerRates();
            rates ??= new Dictionary<int, long>();
            switch (layer)
            {
                case DepositLayer.Mantle: MantleBaseMiningRate = rates; break;
                case DepositLayer.Seabed: SeabedBaseMiningRate = rates; break;
                default: BaseMiningRate = rates; break;
            }
        }

        public void SetActualRate(DepositLayer layer, Dictionary<int, long> rates)
        {
            EnsureLayerRates();
            rates ??= new Dictionary<int, long>();
            switch (layer)
            {
                case DepositLayer.Mantle: MantleActualMiningRate = rates; break;
                case DepositLayer.Seabed: SeabedActualMiningRate = rates; break;
                default: ActualMiningRate = rates; break;
            }
        }

        internal void EnsureLayerRates()
        {
            BaseMiningRate ??= new Dictionary<int, long>();
            ActualMiningRate ??= new Dictionary<int, long>();
            MantleBaseMiningRate ??= new Dictionary<int, long>();
            MantleActualMiningRate ??= new Dictionary<int, long>();
            SeabedBaseMiningRate ??= new Dictionary<int, long>();
            SeabedActualMiningRate ??= new Dictionary<int, long>();
        }

        public MiningDB(MiningDB db)
        {

        }

        public override object Clone()
        {
            return new MiningDB(this);
        }

        public string AbilityName()
        {
            return "Resource Mining";
        }

        public string AbilityDescription()
        {
            // FIXME:
            //string time = StaticRefLib.Game.Settings.EconomyCycleTime.ToString();
            string desc = "Mines Resources at Rates of: \n";
            foreach (var kvp in BaseMiningRate)
            {
                //string resourceName = StaticRefLib.StaticData.CargoGoods.GetMineral(kvp.Key).Name;
                //desc += resourceName + "\t" + Stringify.Number(kvp.Value) + "\n";
            }

            return desc; // + "per " + time;
        }
    }
}