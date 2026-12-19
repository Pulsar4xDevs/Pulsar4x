using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.Orbits
{
    /// <summary>
    /// Marks a ship in combat (<see cref="CombatOrbits.ShipsInCombat"/>). While it carries this marker,
    /// <see cref="OrbitUpdateCombatProcessor"/> moves its <see cref="PositionDB"/> along its <see cref="OrbitDB"/>
    /// every second, so fuzes, beams, sensors and the map do not see it hold still and then jump 5 minutes along its orbit.
    /// A marker, as <see cref="OrbitUpdateSlowDB"/> is, rather than <see cref="OrbitUpdateOftenDB"/>: the ship keeps its
    /// plain OrbitDB, so the places that look up OrbitDB by its exact type still find it, and entering or leaving combat
    /// never replaces the orbit.
    /// </summary>
    public class OrbitUpdateCombatDB : BaseDataBlob
    {
        [JsonConstructor]
        public OrbitUpdateCombatDB() { }

        public override object Clone() => new OrbitUpdateCombatDB();
    }

    public static class CombatOrbits
    {
        /// <summary>
        /// The ships of <paramref name="manager"/> in combat now: each ship with a fire control open fire
        /// (<see cref="GenericFiringWeaponsDB"/>), each ship with a fire control engaging
        /// (<see cref="FireControlAbilityState.IsEngaging"/>) a valid target, each ship one of those fire controls
        /// targets, each ship a guided missile in flight targets, and each ship that launched a guided missile still
        /// in flight.
        /// </summary>
        internal static HashSet<Entity> ShipsInCombat(EntityManager manager)
        {
            var ships = new HashSet<Entity>();
            foreach (var firing in manager.GetAllDataBlobsOfType<GenericFiringWeaponsDB>())
            {
                AddShip(ships, manager, firing.OwningEntity);
                foreach (var fireControl in firing.FireControlStates)
                    AddShip(ships, manager, fireControl?.Target);
            }
            foreach (var components in manager.GetAllDataBlobsOfType<ComponentInstancesDB>())
            {
                var owner = components.OwningEntity;
                if (owner == null || !owner.IsValid || !owner.HasDataBlob<ShipInfoDB>())
                    continue;
                foreach (var component in components.AllComponents.Values)
                {
                    if (!component.HasAblity<FireControlAbilityState>())
                        continue;
                    var fireControl = component.GetAbilityState<FireControlAbilityState>();
                    if (!fireControl.IsEngaging || fireControl.Target == null || !fireControl.Target.IsValid)
                        continue;
                    AddShip(ships, manager, owner);
                    AddShip(ships, manager, fireControl.Target);
                }
            }
            foreach (var guidance in manager.GetAllDataBlobsOfType<MissileGuidanceDB>())
            {
                if (manager.TryGetGlobalEntityById(guidance.TargetId, out var target))
                    AddShip(ships, manager, target);
                // The ship that launched a missile still in flight stays on the 1 s pass even if it has ceased fire.
                if (manager.TryGetGlobalEntityById(guidance.LaunchedById, out var launcher))
                    AddShip(ships, manager, launcher);
            }
            return ships;
        }

        static void AddShip(HashSet<Entity> ships, EntityManager manager, Entity? entity)
        {
            if (entity != null && entity.IsValid && entity.Manager == manager && entity.HasDataBlob<ShipInfoDB>())
                ships.Add(entity);
        }
    }

    /// <summary>
    /// Every second: marks the ships in combat (<see cref="OrbitUpdateCombatDB"/>), drops the marker from ships that are
    /// no longer, and moves each marked ship on an <see cref="OrbitDB"/> to where its orbit has it now. Same maths as
    /// <see cref="OrbitProcessor"/>, so the 5-minute pass lands on the same position. A ship under thrust or warp keeps
    /// its marker and is moved by its own processor. Woken by the first marker, which
    /// <see cref="GenericFiringWeaponsDB"/> sets on a ship that opens fire.
    /// </summary>
    public class OrbitUpdateCombatProcessor : IFullRateHotloopProcessor
    {
        public TimeSpan RunFrequency => TimeSpan.FromSeconds(1);

        public TimeSpan FirstRunOffset => TimeSpan.FromTicks(0);

        public Type GetParameterType => typeof(OrbitUpdateCombatDB);

        public void Init(Game game) { }

        public void ProcessEntity(Entity entity, int deltaSeconds)
        {
            DateTime toDate = entity.Manager!.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
                Update(orbit, toDate);
        }

        public int ProcessManager(EntityManager manager, int deltaSeconds)
        {
            DateTime toDate = manager.ManagerSubpulses.StarSysDateTime + TimeSpan.FromSeconds(deltaSeconds);
            var inCombat = CombatOrbits.ShipsInCombat(manager);
            foreach (var ship in inCombat)
            {
                if (!ship.HasDataBlob<OrbitUpdateCombatDB>())
                    ship.SetDataBlob(new OrbitUpdateCombatDB());
            }

            int count = 0;
            foreach (var mark in manager.GetAllDataBlobsOfType<OrbitUpdateCombatDB>())
            {
                var entity = mark.OwningEntity;
                if (entity == null || !entity.IsValid)
                    continue;
                if (!inCombat.Contains(entity))
                {
                    entity.RemoveDataBlob<OrbitUpdateCombatDB>();
                    continue;
                }
                count++;
                if (entity.TryGetDataBlob<OrbitDB>(out var orbit))
                    Update(orbit, toDate);
            }
            // Stay awake while guided missiles are in flight, so their targets and launchers are picked up again
            // even if every marker was dropped (for example a missile whose target was destroyed is retargeted).
            if (count == 0 && manager.GetAllDataBlobsOfType<MissileGuidanceDB>().Count > 0)
                return 1;
            return count;
        }

        static void Update(OrbitDB orbit, DateTime toDate)
        {
            if (orbit.OwningEntity is null)
                return;
            if (OrbitProcessor.TryRelativePosition(orbit, toDate, out var position, out double ta))
                orbit._position = (Vector2)position;
            MoveStateProcessor.ProcessForType(orbit, toDate, ta);
        }
    }
}
