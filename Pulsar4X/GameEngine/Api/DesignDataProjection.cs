using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// The designer's data for a remote client (multiplayer rule 1): the faction's unlocked data store, its
    /// component and ship designs, its ordnance designs and its own auto-naming rules, and nothing else from <see cref="FactionInfoDB"/>.
    /// <see cref="Materialize"/> rebuilds a <see cref="FactionInfoDB"/>/<see cref="FactionTechDB"/> replica the existing
    /// designer windows use unchanged; the replica's species, known systems, stances and contacts are empty.
    /// </summary>
    public static class DesignDataProjection
    {
        private sealed class Package
        {
            public FactionDataStore Data = new();
            public Dictionary<string, ComponentDesign> ComponentDesigns = new();
            public Dictionary<string, ShipDesign> ShipDesigns = new();
            public Dictionary<string, OrdnanceDesign> MissileDesigns = new();
            public Pulsar4X.Naming.NamingRules NamingRules = new();
        }

        /// <summary>Reads only types from the game's own assemblies and the basic collections, so a hostile payload
        /// cannot make the reader build arbitrary types (type-tagged JSON is otherwise a known attack).</summary>
        private sealed class KnownTypesBinder : ISerializationBinder
        {
            private readonly DefaultSerializationBinder _inner = new();

            public Type BindToType(string? assemblyName, string typeName)
            {
                var type = _inner.BindToType(assemblyName, typeName);
                if (!Allowed(type)) throw new JsonSerializationException($"Type '{typeName}' is not allowed in design data.");
                return type;
            }

            public void BindToName(Type serializedType, out string? assemblyName, out string? typeName)
                => _inner.BindToName(serializedType, out assemblyName, out typeName);

            private static bool Allowed(Type t)
            {
                if (t.IsArray) return Allowed(t.GetElementType()!);
                if (t.IsGenericType && !t.GetGenericArguments().All(Allowed)) return false;
                var asm = t.Assembly;
                if (asm == typeof(FactionInfoDB).Assembly || asm == typeof(DesignDataSnapshot).Assembly) return true;
                string? name = asm.GetName().Name;
                return name is "System.Private.CoreLib" or "System.Collections" or "System.Runtime" or "mscorlib" or "System.Linq";
            }
        }

        private static JsonSerializerSettings Settings() => new()
        {
            Formatting = Formatting.None,
            PreserveReferencesHandling = PreserveReferencesHandling.Objects,
            TypeNameHandling = TypeNameHandling.Objects,
            ContractResolver = new NonPublicResolver(),
            SerializationBinder = new KnownTypesBinder(),
        };

        public static DesignDataSnapshot Project(FactionInfoDB info)
        {
            var package = new Package
            {
                Data = FactionDataStore.UnlockedOnly(info.Data),
                ComponentDesigns = new Dictionary<string, ComponentDesign>(info.ComponentDesigns),
                ShipDesigns = new Dictionary<string, ShipDesign>(info.ShipDesigns),
                MissileDesigns = new Dictionary<string, OrdnanceDesign>(info.MissileDesigns),
                NamingRules = info.NamingRules.Clone(),
            };
            return new DesignDataSnapshot(DesignDataSnapshot.CurrentVersion, JsonConvert.SerializeObject(package, Settings()));
        }

        public static (FactionInfoDB Info, FactionTechDB Techs) Materialize(DesignDataSnapshot snapshot)
        {
            if (snapshot.Version != DesignDataSnapshot.CurrentVersion)
                throw new InvalidOperationException($"Unsupported design data version {snapshot.Version}.");
            // A joined client has no game: the cargoable ids the copy's constructors draw while it is read come from a
            // counter of its own (thrown away with it), never from a game current on this thread.
            using var ids = EntityIDGenerator.EnterModStore(new IdCounters());
            var package = JsonConvert.DeserializeObject<Package>(snapshot.Json, Settings())
                ?? throw new InvalidOperationException("Empty design data.");
            var info = new FactionInfoDB(package.Data, new List<Entity>(), new List<string>(), new List<Entity>(),
                package.ComponentDesigns, package.ShipDesigns);
            foreach (var kv in package.MissileDesigns) info.MissileDesigns[kv.Key] = kv.Value;
            info.NamingRules = package.NamingRules ?? new Pulsar4X.Naming.NamingRules();
            return (info, new FactionTechDB());
        }
    }
}
