using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Modding;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Material profiles for one damage run: the plain profile of each resource (its mineral or processed material's
    /// PartMatUniqueID, looked up in the PartMat data) and the composites made for zones that mix resources.
    /// </summary>
    public class MaterialTable
    {
        readonly ModDataStore _data;
        readonly Dictionary<string, MaterialProfile> _profiles = new(StringComparer.Ordinal);
        readonly Dictionary<string, MaterialProfile> _contents = new(StringComparer.Ordinal);

        public MaterialTable(ModDataStore data)
        {
            _data = data;
        }

        /// <summary>The mod data the profiles come from.</summary>
        public ModDataStore Data => _data;

        /// <summary>Every profile handed out so far, plain and composite, by key.</summary>
        public IReadOnlyDictionary<string, MaterialProfile> Profiles => _profiles;

        /// <summary>The PartMat id a resource links to, or null when it has none or the link is broken.</summary>
        public static string? PartMatIdOf(ModDataStore data, string resourceId)
        {
            string? partMatId = null;
            if (data.Minerals.TryGetValue(resourceId, out var mineral))
                partMatId = mineral.PartMatUniqueID;
            else if (data.ProcessedMaterials.TryGetValue(resourceId, out var material))
                partMatId = material.PartMatUniqueID;
            if (string.IsNullOrEmpty(partMatId) || !data.ParticleMaterials.ContainsKey(partMatId))
                return null;
            return partMatId;
        }

        /// <summary>
        /// The PartMat an armour is made of: its own <see cref="ArmorBlueprint.PartMatUniqueID"/> (the HDPE armour made from the plastic
        /// resource), else its resource's; null when neither is in the data. The one rule for an armour's mass, strength and heat
        /// limits, on ships and missiles.
        /// </summary>
        public static ParticleMaterialBlueprint? PartMatOf(ModDataStore data, ArmorBlueprint armor)
        {
            string? id = !string.IsNullOrEmpty(armor.PartMatUniqueID) ? armor.PartMatUniqueID : PartMatIdOf(data, armor.ResourceID);
            return id != null && data.ParticleMaterials.TryGetValue(id, out var partMat) ? partMat : null;
        }

        /// <summary>Plain profile of a resource id; throws KeyNotFoundException if it has no physics profile.</summary>
        public MaterialProfile ProfileOf(string resourceId)
        {
            if (_profiles.TryGetValue(resourceId, out var profile))
                return profile;
            string partMatId = PartMatIdOf(_data, resourceId)
                ?? throw new KeyNotFoundException($"resource '{resourceId}' has no PartMat physics profile");
            profile = MaterialProfile.FromBlueprint(resourceId, _data.ParticleMaterials[partMatId]);
            _profiles[resourceId] = profile;
            return profile;
        }

        /// <summary>
        /// Plain profile of a PartMat id, keyed by that id (the default material, stainless steel, is one). Throws
        /// KeyNotFoundException when the data has no such PartMat.
        /// </summary>
        public MaterialProfile PartMatProfile(string partMatId)
        {
            if (!_data.ParticleMaterials.TryGetValue(partMatId, out var blueprint))
                throw new KeyNotFoundException($"the mod data has no PartMat '{partMatId}'");
            return MaterialProfile.FromBlueprint(partMatId, blueprint);
        }

        /// <summary>Profile for a zone's structure: the plain profile for one resource, a cached composite for several.</summary>
        public MaterialProfile ForZone(ZoneMass zone)
        {
            var masses = zone.Masses.ToDictionary(m => m.Key, m => (double)m.Value, StringComparer.Ordinal);
            string key = CompositeMaterialBuilder.Key(masses);
            if (_profiles.TryGetValue(key, out var cached))
                return cached;
            var profile = CompositeMaterialBuilder.Blend(masses, ProfileOf);
            _profiles[key] = profile;
            return profile;
        }

        /// <summary>
        /// Profile of something a tank or hold holds (fuel, cargo), by its cargo id. A resource with a PartMat profile gets
        /// that; xenon and argon propellant their PartMat (<see cref="ContentsMaterials.Bulk"/>);
        /// anything else the <see cref="ContentsMaterials.LooseGoods"/> PartMat, key "contents:id". The last two take
        /// <paramref name="densityKgM3"/> (the cargo's mass per volume) as their density when it is above 0. Never throws for an
        /// unknown id (the data must have the loose-goods PartMat). A bipropellant (a resource with a Composition) is not asked
        /// for here: the scene builders store it as its parts (ShipSceneBuilder.StoredGoods).
        /// </summary>
        public MaterialProfile ContentsProfileOf(string cargoId, double densityKgM3)
        {
            if (_contents.TryGetValue(cargoId, out var known))
                return known;
            MaterialProfile profile;
            if (PartMatIdOf(_data, cargoId) != null)
                profile = ProfileOf(cargoId);
            else if (ContentsMaterials.Bulk.TryGetValue(cargoId, out var bulkId) && _data.ParticleMaterials.TryGetValue(bulkId, out var bulk))
                profile = MaterialProfile.FromBlueprint(cargoId, bulk) with { Density = densityKgM3 > 0 ? densityKgM3 : bulk.Density };
            else
            {
                var loose = PartMatProfile(ContentsMaterials.LooseGoods);
                profile = loose with { Key = "contents:" + cargoId, Density = densityKgM3 > 0 ? densityKgM3 : loose.Density };
            }
            _profiles[profile.Key] = profile;
            _contents[cargoId] = profile;
            return profile;
        }
    }
}
