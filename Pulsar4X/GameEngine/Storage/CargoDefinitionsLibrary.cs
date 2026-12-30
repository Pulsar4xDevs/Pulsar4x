using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Storage
{
    public class CargoDefinitionsLibrary
    {

        [JsonProperty]
        private SafeDictionary<int, ICargoable> _definitions;
        [JsonProperty]
        private SafeDictionary<int, Mineral> _minerals;
        [JsonProperty]
        private SafeDictionary<int, ProcessedMaterial> _processedMaterials;

        public CargoDefinitionsLibrary() : this(new List<Mineral>(),
            new List<ProcessedMaterial>(),
            new List<ICargoable>())
        {
        }

        public CargoDefinitionsLibrary(List<Mineral> minerals,
            List<ProcessedMaterial> processedMaterials,
            List<ICargoable> otherCargo)
        {
            _definitions = new SafeDictionary<int, ICargoable>();
            _minerals = new SafeDictionary<int, Mineral>();
            _processedMaterials = new SafeDictionary<int, ProcessedMaterial>();

            LoadDefinitions(minerals, processedMaterials, otherCargo);
        }

        public CargoDefinitionsLibrary(CargoDefinitionsLibrary other)
        {
            _definitions = new SafeDictionary<int, ICargoable>(other._definitions);
            _minerals = new SafeDictionary<int, Mineral>(other._minerals);
            _processedMaterials = new SafeDictionary<int, ProcessedMaterial>(other._processedMaterials);
        }


        public void LoadDefinitions(List<Mineral> minerals,
            List<ProcessedMaterial> processedMaterials,
            List<ICargoable> otherCargo)
        {
            LoadMineralDefinitions(minerals);
            LoadMaterialsDefinitions(processedMaterials);
            LoadOtherDefinitions(otherCargo);
        }

        public void LoadMineralDefinitions(List<Mineral> minerals)
        {
            if (minerals != null)
            {
                foreach (var entry in minerals)
                {
                    Add(entry);
                }
            }
        }

        public void LoadMaterialsDefinitions(List<ProcessedMaterial> materials)
        {
            if (materials != null)
            {
                foreach (var entry in materials)
                {
                    Add(entry);
                }
            }
        }

        public void LoadOtherDefinitions(List<ICargoable> otherCargo)
        {
            if (otherCargo != null)
            {
                foreach (var entry in otherCargo)
                {
                    Add(entry);
                }
            }
        }

        // Under ByUniqueId's lock: that walks the definitions, and another system's thread may be looking an id up.
        public void Add(ICargoable cargoable)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                _definitions[cargoable.ID] = cargoable;
            }
        }

        public void Add(Mineral mineral)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                _definitions[mineral.ID] = mineral;
                _minerals[mineral.ID] = mineral;
            }
        }

        public void Add(ProcessedMaterial material)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                _definitions[material.ID] = material;
                _processedMaterials[material.ID] = material;
            }
            // material.MineralsRequired?.ToList().ForEach(x => material.ResourceCosts[x.Key] = x.Value);
            // material.MaterialsRequired?.ToList().ForEach(x => material.ResourceCosts[x.Key] = x.Value);
        }

        public bool Remove(ICargoable cargoable)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                return _definitions.Remove(cargoable.ID);
            }
        }

        public bool Remove(Mineral mineral)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                return _definitions.Remove(mineral.ID) && _minerals.Remove(mineral.ID);
            }
        }

        public bool Remove(ProcessedMaterial material)
        {
            lock (_definitions)
            {
                _definitionsVersion++;
                return _definitions.Remove(material.ID) && _processedMaterials.Remove(material.ID);
            }
        }

        public ICargoable this[int id]
        {
            get { return _definitions[id]; }
        }

        public ICargoable this[string uniqueID]
        {
            get { return ByUniqueId(uniqueID, out var found) ? found! : throw new InvalidOperationException("Sequence contains no elements"); }
        }

        public ICargoable GetAny(int id) => _definitions[id];
        public ICargoable? GetAny(string id) => ByUniqueId(id, out var found) ? found : null;

        // UniqueID -> definition, built on first use and rebuilt when the library's count changes (definitions are
        // added or removed only through Add/Remove, which bump a version). The scan it replaces walked every definition and allocated a
        // closure per call, and the market pass asks for stock by id thousands of times.
        private Dictionary<string, ICargoable>? _byUniqueId;
        private int _byUniqueIdVersion = -1;
        private int _definitionsVersion;
        private int _byUniqueIdCount = -1;

        private bool ByUniqueId(string id, out ICargoable? found)
        {
            found = null;
            if (id == null)
                return false;
            lock (_definitions)
            {
                if (_byUniqueId == null || _byUniqueIdVersion != _definitionsVersion || _byUniqueIdCount != _definitions.Count)
                {
                    var map = new Dictionary<string, ICargoable>(StringComparer.Ordinal);
                    foreach (var d in _definitions.Values)
                        if (d.UniqueID != null && !map.ContainsKey(d.UniqueID))
                            map[d.UniqueID] = d; // first in enumeration order, as FirstOrDefault returned
                    _byUniqueId = map;
                    _byUniqueIdVersion = _definitionsVersion;
                    _byUniqueIdCount = _definitions.Count;
                }
                return _byUniqueId.TryGetValue(id, out found);
            }
        }

        public bool Contains(int id) => _definitions.ContainsKey(id);
        public bool Contains(string uniqueID) => ByUniqueId(uniqueID, out _);

        public SafeDictionary<int, ICargoable> GetAll() => _definitions;

        public bool IsOther(int id) => _definitions.ContainsKey(id) && !IsMineral(id) && !IsMaterial(id);

        public ICargoable GetOtherByName(string nameOfCargo) => _definitions.Values.Where(c => c.Name.Equals(nameOfCargo)).First();

        public ICargoable GetOther(int id) => _definitions[id];
        public ICargoable GetOther(string uniqueID) => _definitions.Values.Where(m => m.UniqueID.Equals(uniqueID)).First();

        public bool IsMineral(int id) => _minerals.ContainsKey(id);
        public bool IsMineral(string uniqueID) => _minerals.Values.Any(m => m.UniqueID.Equals(uniqueID));

        public Mineral GetMineralByName(string name) => _minerals.Values.Where(m => m.Name.Equals(name)).First();

        public Mineral GetMineral(int id) => _minerals[id];
        public Mineral GetMineral(string uniqueID) => _minerals.Values.Where(m => m.UniqueID.Equals(uniqueID)).First();

        public SafeDictionary<int, Mineral> GetMinerals() => _minerals;

        public SafeList<Mineral> GetMineralsList() => new SafeList<Mineral>(_minerals.Values.ToList());

        public bool IsMaterial(int id) => _processedMaterials.ContainsKey(id);
        public bool IsMaterial(string uniqueID) => _processedMaterials.Values.Any(m => m.UniqueID.Equals(uniqueID));

        public ProcessedMaterial GetMaterialByName(string name) => _processedMaterials.Values.Where(p => p.Name.Equals(name)).First();

        public ProcessedMaterial GetMaterial(int id) => _processedMaterials[id];
        public ProcessedMaterial GetMaterial(string uniqueID) => _processedMaterials.Values.Where(p => p.UniqueID.Equals(uniqueID)).First();

        public SafeDictionary<int, ProcessedMaterial> GetMaterials() => _processedMaterials;

        public SafeList<ProcessedMaterial> GetMaterialsList() => new SafeList<ProcessedMaterial>(_processedMaterials.Values.ToList());
    }
}
