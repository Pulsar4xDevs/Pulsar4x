using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Weapons;

/// <summary>
/// Planetary defences: a colony with a fire control installation and weapon installations fights back on its own
/// (docs/plans/space-to-ground-combat.md). Every <see cref="RunFrequency"/> each colony fire control takes the colony's
/// unassigned weapons, keeps a target that is still a hostile ship in reach, else turns on the nearest hostile ship in
/// reach and opens fire, and ceases fire when there is none. In reach: within its weapons' range, or low enough over the
/// colony to strike it (<see cref="GroundStrike.TryGetGeometry"/>): what can strike the colony can be shot at, as a
/// ship's guns ignore their range against the ground. The weapons then fire through the
/// usual <see cref="GenericFiringWeaponsDB"/> pass, as a ship's do. Ships are left alone: their fire control is the player's.
/// </summary>
public class PlanetaryDefenceProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(5);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromSeconds(1);
    public Type GetParameterType { get; } = typeof(FireControlAbilityDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.HasDataBlob<ColonyInfoDB>())
            Defend(entity);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        int count = 0;
        foreach (var db in manager.GetAllDataBlobsOfType<FireControlAbilityDB>().ToList())
        {
            var entity = db.OwningEntity;
            if (entity == null || !entity.IsValid || !entity.HasDataBlob<ColonyInfoDB>())
                continue;
            Defend(entity);
            count++;
        }
        return count;
    }

    /// <summary>How far <paramref name="weapon"/> reaches, m: a gun's or a beam's max range; 0 for anything else (a launcher).</summary>
    public static double ReachM(WeaponState weapon)
    {
        var design = weapon.ComponentInstance.Design;
        if (design.TryGetAttribute<KineticWeaponAtb>(out var gun))
            return gun.MaxRangeM;
        if (design.TryGetAttribute<GenericBeamWeaponAtb>(out var beam))
            return beam.MaxRange;
        return 0;
    }

    /// <summary>One pass of the colony's defences (see the class summary).</summary>
    public static void Defend(Entity colony)
    {
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            || !instances.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> fireControls) || fireControls.Count == 0)
            return;
        var working = fireControls.Where(f => f.ComponentInstance.IsWorking).ToList();
        if (working.Count == 0)
            return;

        // Weapons no fire control holds go to the first working one.
        if (instances.TryGetStates<WeaponState>(out List<WeaponState> weapons))
        {
            var free = weapons.Where(w => w.ParentState == null && ReachM(w) > 0).ToList();
            if (free.Count > 0)
                working[0].SetChildren(working[0].ChildrenStates.Concat(free).ToArray());
        }

        if (!colony.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
        var here = positionDB.AbsolutePosition;
        foreach (var fc in working)
        {
            var guns = fc.ChildrenStates.OfType<WeaponState>().Where(w => w.ComponentInstance.IsWorking).ToList();
            double reach = guns.Count > 0 ? guns.Max(ReachM) : 0;
            // No further than the fire control locks (its Range is in thousands of km).
            if (fc.ComponentInstance.Design.TryGetAttribute<BeamFireControlAtbDB>(out var director) && director.Range > 0)
                reach = Math.Min(reach, director.Range * 1e6);
            var target = fc.Target;
            bool keep = target != null && target.IsValid && MissileTargeting.IsHostileShip(colony.Manager.Game, colony.FactionOwnerID, target)
                        && InReach(colony, here, target, reach);
            if (!keep)
            {
                var nearest = reach > 0
                    ? MissileTargeting.HostileShipsNear(colony.Manager!, colony.FactionOwnerID, here, double.MaxValue, colony.Id)
                        .FirstOrDefault(ship => InReach(colony, here, ship, reach))
                    : null;
                if (nearest == null)
                {
                    if (fc.IsEngaging)
                        CeaseFire(colony, fc);
                    continue;
                }
                fc.SetTarget(nearest);
            }
            if (!fc.IsEngaging || !colony.HasDataBlob<GenericFiringWeaponsDB>())
                OpenFire(colony, fc);
        }
    }

    /// <summary>True when <paramref name="ship"/> is within <paramref name="reachM"/> of the colony, or can strike it (and the colony has a weapon).</summary>
    public static bool InReach(Entity colony, Vector3 here, Entity ship, double reachM)
    {
        if (!(reachM > 0) || !ship.TryGetDataBlob<PositionDB>(out var pos))
            return false;
        // The planet blocks: a ship below the colony's horizon is out of reach whatever the range.
        return FireControlTracking.InSight(colony, here, ship, pos.AbsolutePosition)
            && ((pos.AbsolutePosition - here).Length() <= reachM || GroundStrike.TryGetGeometry(ship, colony, out _));
    }

    /// <summary>As <see cref="SetOpenFireControlOrder"/> opening fire.</summary>
    static void OpenFire(Entity colony, FireControlAbilityState fc)
    {
        var weapons = fc.GetChildrenInstances();
        if (weapons.Length == 0)
            return;
        fc.IsEngaging = true;
        if (colony.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing))
            firing.AddWeapons(weapons);
        else
            colony.SetDataBlob(new GenericFiringWeaponsDB(weapons));
    }

    /// <summary>
    /// As <see cref="SetOpenFireControlOrder"/> ceasing fire. The firing pass is rebuilt from the fire controls still
    /// engaging, so this one's weapons stop shooting at a target that left reach.
    /// </summary>
    static void CeaseFire(Entity colony, FireControlAbilityState fc)
    {
        fc.IsEngaging = false;
        if (colony.HasDataBlob<GenericFiringWeaponsDB>())
            colony.RemoveDataBlob<GenericFiringWeaponsDB>();
        if (colony.TryGetDataBlob<ComponentInstancesDB>(out var instances)
            && instances.TryGetStates<FireControlAbilityState>(out List<FireControlAbilityState> all))
            foreach (var other in all.Where(f => f.IsEngaging))
                OpenFire(colony, other);
    }
}
