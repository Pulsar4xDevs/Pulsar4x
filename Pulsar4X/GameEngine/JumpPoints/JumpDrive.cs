using System;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;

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
    /// that needs energy the ship cannot store or make. A store that is only short is not a refusal: the jump waits.
    /// </summary>
    public static bool CanJump(Entity ship, out string reason)
    {
        reason = "";
        if (!ship.TryGetDataBlob<JumpDriveAbilityDB>(out var drive))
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
        if (need <= 0)
            return true;
        if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var power)
            || !power.EnergyStoreMax.TryGetValue(drive.EnergyType, out double storeMax)
            || storeMax + 1e-6 < need
            || power.TotalOutputMax <= 0)
        {
            reason = "the ship cannot store the energy a jump takes";
            return false;
        }
        return true;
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
        var drive = ship.GetDataBlob<JumpDriveAbilityDB>();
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
