using System;
using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Ships;

namespace Pulsar4X.Damage;

/// <summary>What applying a damage result did to the ship.</summary>
/// <param name="ComponentsDamaged">Components whose health went down.</param>
/// <param name="ComponentsDisabled">Components that were working and no longer are (<see cref="Pulsar4X.Components.ComponentInstance.IsWorking"/>).</param>
/// <param name="ComponentsDestroyed">Components removed at 0 health.</param>
/// <param name="ShipDestroyed">The last component went, and the ship with it.</param>
public sealed record DamageApplication(DamageResult Result, int ComponentsDamaged, int ComponentsDisabled, int ComponentsDestroyed, bool ShipDestroyed);

/// <summary>Writes an engine's <see cref="DamageResult"/> onto the ship's components.</summary>
public static class DamageResultApplier
{
    /// <summary>
    /// Sets each reported slot's health (slots the ship does not have are ignored, except armour plates, "armor.*", which go to <see cref="ShipArmorDamageDB"/>), removes components at 0 health,
    /// destroys the ship when none are left, else recalculates it. A cancelled or failed result changes nothing.
    /// </summary>
    public static DamageApplication Apply(Entity ship, DamageResult result)
    {
        if (result.Status is DamageStatus.Cancelled or DamageStatus.Failed
            || !ship.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return new DamageApplication(result, 0, 0, 0, false);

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
            return new DamageApplication(result, damaged, disabled, destroyed, true);
        }

        // Armour health keeps breaches open until repaired. It has no effect on the ship's parts or its survival.
        if (plates != null)
            foreach (var plate in plates)
                if (float.IsFinite(plate.NewHealth))
                    ShipArmor.SetArmorPlateHealth(ship, plate.SlotId, plate.Destroyed ? 0f : plate.NewHealth);

        if (damaged > 0 || destroyed > 0)
        {
            ReCalcProcessor.ReCalcAbilities(ship);
            ship.Manager.Game.ProcessorManager.RecalcEntity(ship);
        }
        return new DamageApplication(result, damaged, disabled, destroyed, false);
    }
}
