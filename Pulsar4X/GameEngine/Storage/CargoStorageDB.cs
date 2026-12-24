using Newtonsoft.Json;
using System.Collections.Generic;
using Pulsar4X.DataStructures;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Storage
{
/// <summary>
/// TODO: this needs to be made threadsafe for reading form the ui!
/// </summary>
    public class CargoStorageDB : BaseDataBlob, IAbilityDescription
    {
        public SafeDictionary<string, TypeStore> TypeStores = new();

        [JsonProperty]
        internal List<CargoTransferDataDB> EscroItems { get; } = new();

        /// <summary>
        /// Blended goods (industry-water plan §6A): cargo id -> the pile's share map (normalised to 1). Read and written only
        /// through <see cref="Blends"/>; a blended good with no entry has its material's default blend.
        /// </summary>
        [JsonProperty]
        public Dictionary<string, Dictionary<string, double>> BlendMaps { get; internal set; } = new();
        
        /// <summary>
        /// This includes Escro Items.
        /// </summary>
        public double TotalStoredMass { get; internal set; } = 0;

        /// <summary>Transfer rate with no working shuttlebay (and of a store that never had one), kg/s.</summary>
        public const double DefaultTransferRate = 1;
        /// <summary>Transfer range with no working shuttlebay (and of a store that never had one), m/s of delta-v.</summary>
        public const double DefaultTransferRangeDv_mps = 100;

        [JsonProperty]
        double _transferRate = DefaultTransferRate;
        [JsonProperty]
        double _transferRange = DefaultTransferRangeDv_mps;

        /// <summary>
        /// kg per second: the sum of the working shuttlebays' rates (<see cref="TransferBays"/>), whatever their range. Setting it
        /// by hand (tests, crates, wrecks) drops the per-bay list, so the store then moves this rate out to <see cref="TransferRangeDv_mps"/>.
        /// </summary>
        [JsonIgnore]
        public double TransferRate
        {
            get => _transferRate;
            internal set { _transferRate = value; TransferBays = null; }
        }

        /// <summary>
        /// m/s of delta-v: the longest range of the working shuttlebays (shuttlebay rework 1219: the max, not the average). Setting it
        /// by hand drops the per-bay list, as <see cref="TransferRate"/>.
        /// </summary>
        [JsonIgnore]
        public double TransferRangeDv_mps
        {
            get => _transferRange;
            internal set { _transferRange = value; TransferBays = null; }
        }

        /// <summary>
        /// Each working shuttlebay's (rate kg/s, range m/s), or null when the rate and range were set by hand (or there is no working
        /// bay): then the store is one bay of <see cref="TransferRate"/> out to <see cref="TransferRangeDv_mps"/>.
        /// </summary>
        [JsonProperty]
        public List<(double RateKgS, double RangeDv_mps)>? TransferBays { get; private set; }

        /// <summary>Sets the rate and range from the working bays (sum of rates, longest range), keeping the list.</summary>
        internal void SetTransferBays(List<(double RateKgS, double RangeDv_mps)> bays)
        {
            if (bays.Count == 0)
            {
                _transferRate = DefaultTransferRate;
                _transferRange = DefaultTransferRangeDv_mps;
                TransferBays = null;
                return;
            }
            double rate = 0, range = 0;
            foreach (var (r, d) in bays)
            {
                rate += r;
                range = System.Math.Max(range, d);
            }
            _transferRate = rate;
            _transferRange = range;
            TransferBays = bays;
        }

        /// <summary>
        /// This store's own transfer rate (kg/s, before crew) at a delta-v of <paramref name="dv_mps"/>: the sum of the working bays
        /// whose own range covers it (a bay of shorter range sits that transfer out); 0 when none does.
        /// </summary>
        public double RateAt(double dv_mps)
        {
            // An unknown delta-v (no usable orbit) blocks nothing, as the old range check (dv > range) let it through.
            if (double.IsNaN(dv_mps))
                dv_mps = 0;
            if (TransferBays == null)
                return dv_mps <= _transferRange ? _transferRate : 0;
            double rate = 0;
            foreach (var (r, d) in TransferBays)
                if (dv_mps <= d)
                    rate += r;
            return rate;
        }

        [JsonConstructor]
        internal CargoStorageDB()
        {
        }

        public CargoStorageDB(string type, double maxVolume)
        {
            TypeStores.Add(type, new TypeStore(maxVolume));
        }


        public CargoStorageDB(CargoStorageDB db)
        {
            foreach (var kvp in db.TypeStores)
            {
                TypeStores.Add(kvp.Key, kvp.Value.Clone());
            }
            TotalStoredMass = db.TotalStoredMass;
            _transferRange = db._transferRange;
            _transferRate = db._transferRate;
            TransferBays = db.TransferBays == null ? null : new List<(double, double)>(db.TransferBays);
            foreach (var (id, mix) in db.BlendMaps)
                BlendMaps[id] = new Dictionary<string, double>(mix);
        }

        public override object Clone()
        {
            return new CargoStorageDB(this);
        }

        public string AbilityName()
        {
            return "Cargo Volume";
        }

        public string AbilityDescription()
        {
            string desc = "Total Volume storage\n";
            foreach (var kvp in TypeStores)
            {
                //string name = StaticRefLib.StaticData.CargoTypes[kvp.Key].Name;
                //desc += name + "\t" + kvp.Value.MaxVolume + "\n";
                desc += kvp.Value.MaxVolume + "\n";
            }

            return desc;
        }
    }

    public class TypeStore
    {
        public double MaxVolume;
        [JsonProperty]
        internal double FreeVolume;
        /// <summary>
        /// The fluid tanks making up this store, m³ each (<see cref="FluidTanks"/>): null for an ordinary store. A store with
        /// tanks holds one fluid per tank.
        /// </summary>
        [JsonProperty]
        public List<double>? TankSizes;
        /// <summary>
        /// Key is ICargoable.ID
        /// </summary>
        [JsonProperty]
        public SafeDictionary<int, long> CurrentStoreInUnits = new ();
        /// <summary>
        /// Key is ICargoable.ID
        /// </summary>
        [JsonProperty]
        internal SafeDictionary<int, ICargoable> Cargoables =  new ();
        public TypeStore(double maxVolume)
        {
            MaxVolume = maxVolume;
            FreeVolume = maxVolume;
        }

        public Dictionary<int, ICargoable> GetCargoables()
        {
            return new (Cargoables);
        }

        public bool HasCargoInStore(int cargoID)
        {
            return CurrentStoreInUnits.ContainsKey(cargoID);
        }
        
        public TypeStore Clone()
        {
            TypeStore clone = new TypeStore(MaxVolume);
            clone.FreeVolume = FreeVolume;
            clone.TankSizes = TankSizes == null ? null : new List<double>(TankSizes);
            clone.CurrentStoreInUnits = new SafeDictionary<int, long>(CurrentStoreInUnits);
            clone.Cargoables = new SafeDictionary<int, ICargoable>(Cargoables);
            return clone;
        }

    }
}
