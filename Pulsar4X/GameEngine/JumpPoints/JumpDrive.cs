using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Towing;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// Who may jump, and what a jump costs. Warp takes a ship to the gate; the jump drive takes it through.
/// The jump order, the API, the projector and the route planners all ask here.
/// </summary>
public static class JumpDrive
{
    /// <summary>kJ a jump takes: the drive's energy per tonne times the ship's dry mass (cargo never changes it).</summary>
    public static double EnergyNeeded(Entity ship)
    {
        if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive))
            return 0;
        return drive.EnergyPerTonne_kJ * DryMass(ship) / 1000.0;
    }

    /// <summary>
    /// False when the ship can never make a jump as it is: no drive, a hull heavier than the drives can take, or a jump
    /// that needs energy the ship cannot store or make, or a hull in tow (the gate takes one ship at a time). A store that is only short is not a refusal: the jump waits.
    /// </summary>
    public static bool CanJump(Entity ship, out string reason)
    {
        reason = "";
        if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive) || drive.MaxJumpMass_kg <= 0)
        {
            reason = "no jump drive";
            return false;
        }
        if (DryMass(ship) > drive.MaxJumpMass_kg)
        {
            reason = "the hull is too heavy for its jump drive";
            return false;
        }
        double need = EnergyNeeded(ship);
        if (need > 0
            && (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)
                || !power.EnergyStoreMax.TryGetValue(drive.EnergyType, out double storeMax)
                || storeMax + 1e-6 < need
                || power.TotalOutputMax <= 0))
        {
            reason = "the ship cannot store the energy a jump takes";
            return false;
        }
        if (ship.HasDataBlob<TowingDB>())
        {
            reason = Tow.CannotJump;
            return false;
        }
        return true;
    }

    /// <summary>
    /// For the API: why <paramref name="ship"/> cannot jump now, with <paramref name="reason"/> in <see cref="CanJump"/>'s words.
    /// NoDrive, HullTooHeavy, BatteriesTooSmall and Towing are exactly the cases where CanJump is false, in its order.
    /// StillCharging is only reported when CanJump is true: the store could hold the jump energy but holds less now
    /// (as of its last update; nothing is charged here), so a jump order would wait. None otherwise.
    /// </summary>
    public static JumpRefusalReason Refusal(Entity ship, out string reason)
    {
        if (!CanJump(ship, out reason))
        {
            if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive) || drive.MaxJumpMass_kg <= 0)
                return JumpRefusalReason.NoDrive;
            if (DryMass(ship) > drive.MaxJumpMass_kg)
                return JumpRefusalReason.HullTooHeavy;
            if (reason == Tow.CannotJump)
                return JumpRefusalReason.Towing;
            return JumpRefusalReason.BatteriesTooSmall;
        }

        double need = EnergyNeeded(ship);
        if (need > 0)
        {
            if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var store)) throw new KeyNotFoundException(nameof(EnergyGenAbilityDB));
            if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var jumpDriveAbilityDB)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
            string energyType = jumpDriveAbilityDB.EnergyType;
            if (!store.EnergyStored.TryGetValue(energyType, out double stored) || stored < need)
            {
                reason = "charging the jump drive";
                return JumpRefusalReason.StillCharging;
            }
        }
        return JumpRefusalReason.None;
    }

    /// <summary>
    /// Takes the jump energy from the ship's store at <paramref name="at"/>. False, taking nothing, while the store holds
    /// less than the jump needs.
    /// </summary>
    public static bool TryPayEnergy(Entity ship, DateTime at)
    {
        double need = EnergyNeeded(ship);
        if (need <= 0)
            return true;
        if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive)) throw new KeyNotFoundException(nameof(JumpDriveAbilityDB));
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power) || !power.EnergyStored.ContainsKey(drive.EnergyType))
            return false;
        if (ship.Manager != null && at > power.dateTimeLastProcess)
            EnergyGenProcessor.EnergyGen(ship, at);

        double stored = power.EnergyStored[drive.EnergyType];
        if (stored < need)
            return false;
        power.EnergyStored[drive.EnergyType] = stored - need;
        // Book the recharge.
        if (ship.Manager != null)
            EnergyGenProcessor.EnergyGen(ship, power.dateTimeLastProcess);
        return true;
    }

    static double DryMass(Entity ship)
        => ship.TryGetDataBlob<MassVolumeDB>(out var mass) ? mass.MassDry : 0;
}
