using Pulsar4X.Orbital;
using System;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using System.Collections.Generic;
using System.Reflection;
using Pulsar4X.Colonies;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;
using Pulsar4X.Storage;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Extensions
{
    public static class EntityExtensions
    {
        public static string GetDefaultName(this Entity entity)
        {
            if (entity.IsValid && entity.TryGetDataBlob<NameDB>(out var nameDB))
                return nameDB.DefaultName;
            return "Unknown";
        }

        public static string GetOwnersName(this Entity entity)
        {
            if (entity.IsValid && entity.TryGetDataBlob<NameDB>(out var entityNameDB))
                return entityNameDB.OwnersName;
            return "Unknown";
        }

        public static string GetName(this Entity entity, int factionID)
        {
            if (entity.IsValid && entity.TryGetDataBlob<NameDB>(out var nameDB))
                return nameDB.GetName(factionID);
            return "Unknown";
        }


        /// <summary>
        /// Gets the Sphere of influence parent (the entity this object is orbiting) for a given entity.
        /// *Does not check if the entity is infact within the sphere of influence, just the current position heirarchy.*
        /// A hull in tow is round whatever its tug is round.
        /// </summary>
        /// <param name="entity"></param>
        /// <param name="positionDB">provide this to save looking it up</param>
        /// <returns>The parent, or null when there is none or the entity is null or removed.</returns>
        public static Entity? GetSOIParentEntity(this Entity? entity, PositionDB? positionDB = null)
        {
            if(positionDB == null)
            {
                if(entity == null || entity.Manager == null || !entity.IsValid)
                    return null;
                return (Pulsar4X.Towing.Tow.TugOf(entity) ?? entity).TryGetDataBlob<PositionDB>(out positionDB) ? positionDB.Parent : null;
            }

            return positionDB.Parent;
        }


        public static double GetSOI_m(this Entity entity)
        {
            if(entity.TryGetDataBlob<OrbitDB>(out var orbitDB) && orbitDB.Parent != null) //if we're not the parent star
            {
                var semiMajAxis = orbitDB.SemiMajorAxis;

                if (!entity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var myMass = massVolumeDB.MassDry;

                if (!orbitDB.Parent.TryGetDataBlob<MassVolumeDB>(out var parentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
                var parentMass = parentMassVolumeDB.MassDry;

                return OrbitMath.GetSOI(semiMajAxis, myMass, parentMass);
            }
            else return double.PositiveInfinity; //if we're the parent star, then soi is infinate.
        }

        /// <summary>
        /// True when this body's Laplace sphere is a usable patched-conic frame: it reaches
        /// well outside the body, at least <see cref="OrbitMath.MinSoiLowOrbits"/> low-orbit radii.
        /// A sphere at or inside the surface is never a parent (every point in it intersects the
        /// body; Sol Phobos). A sphere just outside the surface is not one either: no parking or
        /// capture orbit fits in it, so a MoveTo that tried to enter it found no launch window
        /// (Sol Deimos: sphere ~8.3 km, radius 6.2 km, low orbit 6.8 km). The SOI entry scans, the
        /// planners and warp drop-in all use this one test, so such a body is a rendezvous target
        /// around its parent in every path.
        /// </summary>
        public static bool HasExteriorSoi(this Entity entity)
        {
            double soi = entity.GetSOI_m();
            if (!double.IsFinite(soi) || !(soi > 0))
                return false;
            if (entity.TryGetDataBlob<MassVolumeDB>(out var mass)
                && soi <= OrbitMath.MinSoiLowOrbits * OrbitMath.LowOrbitRadius(mass.RadiusInM))
                return false;
            return true;
        }

        /// <summary>
        /// Gets the SOI radius of a given body.
        /// </summary>
        /// <returns>The SOI radius in AU</returns>
        /// <param name="entity">Entity which has OrbitDB and MassVolumeDB</param>
        public static double GetSOI_AU(this Entity entity)
        {
            return Distance.MToAU(entity.GetSOI_m());
        }

        public static double GetFuelPercent(this Entity entity, CargoDefinitionsLibrary cargoLibrary)
        {
            if(entity.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) && entity.TryGetDataBlob<CargoStorageDB>(out var volumeStorageDB))
            {
                string thrusterFuel = String.Empty;
                foreach(var component in shipInfoDB.Design.Components.ToArray())
                {
                    if(!component.design.TryGetAttribute<NewtonionThrustAtb>(out var newtonionThrustAtb)) continue;
                    thrusterFuel = newtonionThrustAtb.FuelType;
                    break;
                }

                if(thrusterFuel == String.Empty) return 0;

                var fuelType = cargoLibrary.GetAny(thrusterFuel);
                if(fuelType == null) return 0;

                var typeStore = volumeStorageDB.TypeStores[fuelType.CargoTypeID];
                var freeVolume = volumeStorageDB.GetFreeVolume(fuelType.CargoTypeID);
                var percentFree = (freeVolume / typeStore.MaxVolume) * 100;
                var percentStored = Math.Round( 100 - percentFree, 3);

                return percentStored;
            }
            return 0;
        }

        public static (ICargoable?, double) GetFuelInfo(this Entity entity, CargoDefinitionsLibrary cargoLibrary)
        {
            if(entity.TryGetDataBlob<ShipInfoDB>(out var shipInfoDB) && entity.TryGetDataBlob<CargoStorageDB>(out var volumeStorageDB))
            {
                string thrusterFuel = String.Empty;
                foreach(var component in shipInfoDB.Design.Components.ToArray())
                {
                    if(!component.design.TryGetAttribute<NewtonionThrustAtb>(out var newtonionThrustAtb)) continue;
                    thrusterFuel = newtonionThrustAtb.FuelType;
                    break;
                }

                if(thrusterFuel == String.Empty) return (null, 0);

                var fuelType = cargoLibrary.GetAny(thrusterFuel);
                if(fuelType == null) return (null, 0);

                var typeStore = volumeStorageDB.TypeStores[fuelType.CargoTypeID];
                var freeVolume = volumeStorageDB.GetFreeVolume(fuelType.CargoTypeID);
                var percentFree = freeVolume / typeStore.MaxVolume;
                var percentStored = Math.Round( 1 - percentFree, 3);

                return (fuelType, percentStored);
            }

            return (null, 0);
        }

        // Extension method to check if all dependencies are present for a given entity.
        internal static bool AreAllDependenciesPresent(this IDataBlobContainer entity)
        {
            List<BaseDataBlob> dataBlobs = entity.GetAllDataBlobs();
            HashSet<Type> entityDataBlobTypes = new();
            HashSet<Type> requiredDataBlobTypes = new();
            foreach (BaseDataBlob blob in dataBlobs)
            {
                entityDataBlobTypes.Add(blob.GetType());

                // List<Type> dependencies = GetDependencies(blob);
                List<Type> dependencies = new();
                { // Inlined Method
                    // TODO: Consider removing this reflection for something more type-safe. Out-Of-Scope for this refactor.
                    MethodInfo? method = blob.GetType().GetMethod("GetDependencies", BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly);
                    if (method == null)
                        continue;

                    var blobDependencies = method.Invoke(null, null) as List<Type>;
                    dependencies.AddRange(blobDependencies ?? new List<Type>());
                }

                foreach (Type dependency in dependencies)
                {
                    requiredDataBlobTypes.Add(dependency);
                }
            }

            // Now Compare the two HashSets to make sure entityDataBlobTypes has all requiredDataBlobTypes
            return requiredDataBlobTypes.IsSubsetOf(entityDataBlobTypes);
        }

        /// <summary>
        /// Returns true if the entity or one of it's direct children is a colony.
        /// </summary>
        /// <param name="entity"></param>
        /// <returns>true and the colony ID or false and -1</returns>
        public static (bool, int) IsOrHasColony(this Entity entity)
        {
            if(entity.HasDataBlob<ColonyInfoDB>()) return (true, entity.Id);

            if(entity.TryGetDataBlob<PositionDB>(out var positionDB))
            {
                foreach(var child in positionDB.Children)
                {
                    if(child.HasDataBlob<ColonyInfoDB>())
                        return (true, child.Id);
                }
            }

            return (false, -1);
        }

        /// <summary>
        /// Every colony on a body: the body itself if it is a colony, plus its direct children
        /// that are colonies. Several factions can each have one colony on the same body.
        /// </summary>
        public static List<Entity> ColoniesOnBody(this Entity body)
        {
            var colonies = new List<Entity>();
            if (body.HasDataBlob<ColonyInfoDB>())
                colonies.Add(body);

            if (body.TryGetDataBlob<PositionDB>(out var positionDB))
            {
                foreach (var child in positionDB.Children)
                {
                    if (child.HasDataBlob<ColonyInfoDB>())
                        colonies.Add(child);
                }
            }

            return colonies;
        }

        /// <summary>
        /// The colony that the given faction owns on this body, if any.
        /// </summary>
        public static bool TryGetFactionColonyOnBody(this Entity body, int factionId, out Entity colony)
        {
            foreach (var candidate in body.ColoniesOnBody())
            {
                if (candidate.FactionOwnerID == factionId)
                {
                    colony = candidate;
                    return true;
                }
            }

            colony = null!;
            return false;
        }

        /// <summary>
        /// Checks if the entity has the ability to conduct geo-surveys
        /// </summary>
        /// <param name="entity"></param>
        /// <returns>True if itself or any child entities in a fleet have the ability to conduct geo-surveys</returns>
        public static bool HasGeoSurveyAbility(this Entity entity)
        {
            if(entity.HasDataBlob<GeoSurveyAbilityDB>()) return true;

            if(entity.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                foreach(var child in fleetDB.Children)
                {
                    if(child.HasGeoSurveyAbility())
                        return true;
                }
            }

            return false;
        }

        public static bool HasAsteroidMineAbility(this Entity entity)
        {
            if (entity.HasDataBlob<AsteroidMineAbilityDB>()) return true;

            if (entity.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                foreach (var child in fleetDB.Children)
                {
                    if (child.HasAsteroidMineAbility())
                        return true;
                }
            }

            return false;
        }

        public static bool HasJPSurveyAbililty(this Entity entity)
        {
            if(entity.HasDataBlob<JPSurveyAbilityDB>()) return true;

            if(entity.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                foreach(var child in fleetDB.Children)
                {
                    if(child.HasJPSurveyAbililty())
                        return true;
                }
            }

            return false;
        }

        public static bool HasOrChildHasAbility<T>(this Entity entity) where T : BaseDataBlob
        {
            if(entity.HasDataBlob<T>()) return true;

            if(entity.TryGetDataBlob<FleetDB>(out var fleetDB))
            {
                foreach(var child in fleetDB.Children)
                {
                    if(child.HasOrChildHasAbility<T>())
                        return true;
                }
            }

            return false;
        }

        public static CargoDefinitionsLibrary? GetFactionCargoDefinitions(this Entity entity)
        {
            if(entity.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB))
            {
                return factionInfoDB.Data.CargoGoods;
            }

            return null;
        }
    }
}
