using System;
using System.Linq;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Sensors;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// A creature's weapons (docs/plans/thrumbrood-combat-plan.md, slice C): the sensor pits are its fire control, the spines and the
/// crown its guns, wired as a ship's are; the heat vents are point defence and fire on their own. No AI yet: tests (and later the
/// combat AI) call <see cref="Engage"/> and <see cref="Cease"/>. The bite is <see cref="ThrumbroodBite"/>, outside all of this.
/// </summary>
public static class ThrumbroodWeapons
{
    /// <summary>
    /// After a growth step: the sensor pits' fire control holds the spine and crown weapons, and a creature that is firing re-adds
    /// them, so the firing list picks up their new numbers.
    /// </summary>
    public static void Wire(Entity creature)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return;
        var weapons = Weapons(instances);
        var fireControl = FireControlOf(instances);
        if (fireControl != null)
            fireControl.SetChildren(weapons.Select(w => (ComponentTreeHeirarchyAbilityState)w.GetAbilityState<WeaponState>()).ToArray());
        if (creature.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing) && weapons.Length > 0)
        {
            firing.RemoveWeapons(weapons);
            firing.AddWeapons(weapons);
        }
    }

    /// <summary>Sets the creature's fire control on <paramref name="target"/> and opens fire, as the Set Target and Open Fire orders do.</summary>
    public static bool Engage(Entity creature, Entity target)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances) || FireControlOf(instances) is not { } fc)
            return false;
        Wire(creature);
        var weapons = fc.GetChildrenInstances();
        if (weapons.Length == 0)
            return false;
        fc.SetTarget(target);
        fc.IsEngaging = true;
        if (creature.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing))
            firing.AddWeapons(weapons);
        else
            creature.SetDataBlob(new GenericFiringWeaponsDB(weapons));
        LaserEngagement.EngagementChanged(creature);
        return true;
    }

    /// <summary>Weapons tight, as the Cease Fire order: the firing list and the target go, and the torch goes dark.</summary>
    public static void Cease(Entity creature)
    {
        if (!creature.TryGetDataBlob<ComponentInstancesDB>(out var instances) || FireControlOf(instances) is not { } fc)
            return;
        fc.IsEngaging = false;
        fc.SetTarget(null!); // no target: the crown idles and stops drawing power
        if (creature.HasDataBlob<GenericFiringWeaponsDB>())
            creature.RemoveDataBlob<GenericFiringWeaponsDB>();
        LaserEngagement.EngagementChanged(creature);
        SensorTools.ClearTorch(creature, FireControlTracking.TorchKey(fc));
    }

    /// <summary>
    /// The spine organs grow their ammunition: over <paramref name="days"/>, each living spine organ turns up to
    /// <see cref="ThrumbroodSettings.SpineChitin_kgPerDay"/> per kg of it of stored biomass into chitin cargo. Returns the kg made.
    /// </summary>
    public static double GrowSpines(Entity creature, ThrumbroodDB db, ThrumbroodSettings settings, double days)
    {
        double spineKg = db.Organs.Where(o => !o.Lost && o.Id == "spine-launcher").Sum(o => o.Mass_kg);
        if (!(spineKg > 0) || !(days > 0) || !creature.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return 0;
        if (!creature.GetFactionOwner.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        var goods = factionInfoDB.Data.CargoGoods;
        var biomass = goods.GetAny(settings.BiomassId);
        var chitin = goods.GetAny(settings.ChitinId);
        if (biomass == null || chitin == null)
            return 0;
        long units = Math.Min(cargo.GetUnitsStored(biomass, false), (long)Math.Floor(spineKg * settings.SpineChitin_kgPerDay * days));
        if (units <= 0)
            return 0;
        long taken = cargo.RemoveCargoByUnit(biomass, units);
        long added = cargo.AddCargoByUnit(chitin, (long)Math.Floor((double)taken * biomass.MassPerUnit / chitin.MassPerUnit));
        return added * chitin.MassPerUnit;
    }

    /// <summary>The spine and crown parts: the weapons a fire control holds (not the heat vents, which are point defence).</summary>
    static ComponentInstance[] Weapons(ComponentInstancesDB instances)
        => instances.AllComponents.Values
            .Where(c => c.HasAblity<WeaponState>() && (c.Design.HasAttribute<KineticWeaponAtb>() || c.Design.HasAttribute<GenericBeamWeaponAtb>()))
            .OrderBy(c => c.SlotId, StringComparer.Ordinal)
            .ToArray();

    static FireControlAbilityState? FireControlOf(ComponentInstancesDB instances)
        => instances.AllComponents.Values
            .Where(c => c.HasAblity<FireControlAbilityState>())
            .OrderBy(c => c.SlotId, StringComparer.Ordinal)
            .Select(c => c.GetAbilityState<FireControlAbilityState>())
            .FirstOrDefault();
}
