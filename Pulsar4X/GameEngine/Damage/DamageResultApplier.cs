using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Shapes;
using Pulsar4X.Storage;

namespace Pulsar4X.Damage;

/// <summary>What applying a damage result did to the ship.</summary>
/// <param name="ComponentsDamaged">Components whose health went down.</param>
/// <param name="ComponentsDisabled">Components that were working and no longer are (<see cref="Pulsar4X.Components.ComponentInstance.IsWorking"/>).</param>
/// <param name="ComponentsDestroyed">Components removed at 0 health.</param>
/// <param name="ShipDestroyed">The last component went, and the ship with it.</param>
/// <param name="ResourcesLostKg">Stored resources (cargo id) taken off the ship for the result's <see cref="DamageResult.ContentsLost"/>, kg;
/// null when none were.</param>
/// <param name="StructureLostKg">Structure taken off the ship's dry mass for the result's <see cref="DamageResult.StructureLost"/> (metal burned), kg.</param>
public sealed record DamageApplication(DamageResult Result, int ComponentsDamaged, int ComponentsDisabled, int ComponentsDestroyed, bool ShipDestroyed,
    IReadOnlyDictionary<string, double>? ResourcesLostKg = null, double StructureLostKg = 0);

/// <summary>Writes an engine's <see cref="DamageResult"/> onto the ship's components.</summary>
public static class DamageResultApplier
{
    /// <summary>
    /// Sets each reported slot's health (slots the ship does not have are ignored, except armour plates, "armor.*", which go to <see cref="ShipArmorDamageDB"/>), removes components at 0 health,
    /// destroys the ship when none are left, else recalculates it. A cancelled or failed result changes nothing.
    /// First, while every tank is still aboard, the contents the engine reports lost come off the ship's stores (<see cref="TakeContentsLost"/>),
    /// and the structure it reports burned comes off the ship's dry mass (<see cref="TakeStructureLost"/>).
    /// </summary>
    public static DamageApplication Apply(Entity ship, DamageResult result)
    {
        if (result.Status is DamageStatus.Cancelled or DamageStatus.Failed
            || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return new DamageApplication(result, 0, 0, 0, false);

        var lost = TakeContentsLost(ship, instances, result.ContentsLost);
        double structureLost = TakeStructureLost(ship, result.StructureLost);
        int damaged = 0, disabled = 0, destroyed = 0;
        List<ComponentDamage>? plates = null;
        foreach (var change in result.Components)
        {
            if (!instances.BySlot.TryGetValue(change.SlotId, out var component))
            {
                // An armour plate: kept on the ship below, never counted as a component.
                if (ShipArmor.IsArmorSlot(change.SlotId))
                    (plates ??= new List<ComponentDamage>()).Add(change);
                continue;
            }
            float health = float.IsFinite(change.NewHealth) ? Math.Clamp(change.NewHealth, 0f, 1f) : component.HealthPercent;
            bool wasWorking = component.IsWorking;
            if (health < component.HealthPercent)
                damaged++;
            component.HealthPercent = health;
            if (wasWorking && !component.IsWorking)
                disabled++;
            if (change.Destroyed || health <= 0)
            {
                component.HealthPercent = 0;
                ship.RemoveComponent(component);
                // A destroyed hold takes its volume with it; what no longer fits is thrown clear as salvage crates.
                Pulsar4X.Storage.StorageSpaceProcessor.ShrinkAfterHoldLost(ship, component);
                destroyed++;
            }
        }

        // A colony outlives its installations: only a ship (or another body of parts) goes with its last one.
        if (instances.AllComponents.Count == 0 && !ship.HasDataBlob<Pulsar4X.Colonies.ColonyInfoDB>())
        {
            if (ship.HasDataBlob<ShipInfoDB>())
                ShipFactory.DestroyShip(ship);
            else
                ship.Destroy();
            return new DamageApplication(result, damaged, disabled, destroyed, true, lost, structureLost);
        }

        // Armour health keeps breaches open until repaired. It has no effect on the ship's parts or its survival.
        if (plates != null)
            foreach (var plate in plates)
                if (float.IsFinite(plate.NewHealth))
                    ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, plate.Destroyed ? 0f : plate.NewHealth);

        if (damaged > 0 || destroyed > 0 || lost != null || structureLost > 0)
        {
            ReCalcProcessor.ReCalcAbilities(ship);
            ship.Manager.Game.ProcessorManager.RecalcEntity(ship);
        }
        return new DamageApplication(result, damaged, disabled, destroyed, false, lost, structureLost);
    }

    /// <summary>
    /// Takes the structure the engine reports gone (<see cref="DamageResult.StructureLost"/>: metal burned in a fire) off the ship's
    /// dry mass, never below zero, and returns the kg taken. Ships only. A component keeps its design mass: the ship's dry mass is
    /// the one figure that holds what burned (it is set when the ship is built and nothing else changes it).
    /// </summary>
    internal static double TakeStructureLost(Entity ship, IReadOnlyList<StructureLoss>? structureLost)
    {
        if (structureLost == null || structureLost.Count == 0 || !ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<MassVolumeDB>(out var mass))
            return 0;
        double kg = Math.Min(mass.MassDry, structureLost.Where(l => l.LostKg > 0).Sum(l => l.LostKg));
        if (!(kg > 0))
            return 0;
        mass.MassDry -= kg;
        if (ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
            mass.UpdateMassTotal(cargo);
        else
            mass.SetMassTotal(mass.MassTotal - kg);
        return kg;
    }

    /// <summary>
    /// Takes what the engine reports lost from tanks and holds (<see cref="DamageResult.ContentsLost"/>) off the ship's stores, and
    /// returns it by resource (cargo id), kg; null when nothing was taken. Ships only: a colony's contents blocks hold the goods of
    /// several installations under one slot.
    /// <para>The rule (docs/plans/material-data-tidy.md, split bipropellant tanks): each loss is matched to the slot's contents block
    /// of that material, as the scene builder makes them now (<see cref="ShipSceneBuilder.StoredGoods"/>), giving the share f of the
    /// block lost (at most 1). A resource in that slot loses f times its mass there, the largest f of the blocks holding it. So a
    /// plain good loses its block's share, and a bipropellant (methalox, hydrolox, RP-1: its fuel in one block, its LOX in the
    /// other) loses max(fuel lost / fuel mass, LOX lost / LOX mass) of the mix in that tank: losing either part makes the matching
    /// share of the mix unusable. Slots add up. The mass is taken in whole units (rounded), never more than the store holds.</para>
    /// </summary>
    internal static IReadOnlyDictionary<string, double>? TakeContentsLost(Entity ship, ComponentInstancesDB instances, IReadOnlyList<ContentsLoss>? contentsLost)
    {
        if (contentsLost == null || contentsLost.Count == 0 || !ship.HasDataBlob<ShipInfoDB>() || !ship.TryGetDataBlob<CargoStorageDB>(out var cargo))
            return null;
        var table = new MaterialTable(ship.Manager?.Game?.StartingGameData ?? new ModDataStore());
        // Work out every slot from the stores as they are, then take.
        var byResource = new Dictionary<string, (ICargoable Good, double Kg)>(StringComparer.Ordinal);
        foreach (var slot in contentsLost.GroupBy(l => l.SlotId, StringComparer.Ordinal))
        {
            if (!instances.BySlot.TryGetValue(slot.Key, out var component)
                || !component.Design.TryGetAttribute<CargoStorageAtb>(out var atb)
                || !cargo.TypeStores.TryGetValue(atb.StoreTypeID, out var store)
                || ShipSceneBuilder.StoredGoods(table, cargo, component.Design, 1) is not { } parts)
                continue;
            var share = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var loss in slot)
            {
                var part = parts.FirstOrDefault(p => p.Material.Key == loss.MaterialKey);
                if (part == null || !(part.Mass > 0) || !(loss.LostKg > 0))
                    continue;
                double f = Math.Min(1, loss.LostKg / part.Mass);
                foreach (var id in part.Resources.Keys)
                    share[id] = Math.Max(share.GetValueOrDefault(id), f);
            }
            var cargoables = store.GetCargoables().Values;
            foreach (var (id, f) in share)
            {
                double kg = f * parts.Where(p => p.Resources.ContainsKey(id)).Max(p => p.Resources[id]);
                var good = cargoables.FirstOrDefault(c => c.UniqueID == id);
                if (kg > 0 && good != null)
                    byResource[id] = (good, byResource.GetValueOrDefault(id).Kg + kg);
            }
        }

        var taken = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, (good, kg)) in byResource.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            long units = good.MassPerUnit > 0 ? (long)Math.Round(kg / good.MassPerUnit) : 0;
            long removed = units > 0 ? cargo.RemoveCargoByUnit(good, units) : 0;
            if (removed > 0)
                taken[id] = removed * good.MassPerUnit;
        }
        return taken.Count > 0 ? taken : null;
    }
}
