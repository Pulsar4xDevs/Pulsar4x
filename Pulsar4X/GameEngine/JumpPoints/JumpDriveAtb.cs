using System;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// A jump drive component. Installing it adds to the ship's <see cref="JumpDriveAbilityDB"/>: the rated masses add up,
/// and the hungriest drive sets the energy per tonne.
/// </summary>
public class JumpDriveAtb : IComponentDesignAttribute
{
    /// <summary>Heaviest hull (dry mass, kg) this drive can jump.</summary>
    [JsonProperty]
    public double MaxJumpMass_kg { get; internal set; }

    [JsonProperty]
    public string EnergyType { get; internal set; }

    /// <summary>kJ a jump takes per tonne of the ship's dry mass.</summary>
    [JsonProperty]
    public double EnergyPerTonne_kJ { get; internal set; }

    [JsonConstructor]
    public JumpDriveAtb(double maxJumpMass_kg, string energyType, double energyPerTonne_kJ)
    {
        MaxJumpMass_kg = maxJumpMass_kg;
        EnergyType = energyType;
        EnergyPerTonne_kJ = energyPerTonne_kJ;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.TryGetDataBlob<JumpDriveAbilityDB>(out var ability))
        {
            ability = new JumpDriveAbilityDB(0, EnergyType, 0) { FromComponents = true };
            parentEntity.SetDataBlob(ability);
        }
        else
        {
            ability.FromComponents = true;
        }
        Recalc(parentEntity);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (parentEntity.TryGetDataBlob<JumpDriveAbilityDB>(out var ability))
            ability.FromComponents = true;
        Recalc(parentEntity, exclude: componentInstance);
    }

    /// <summary>
    /// Recomputes <see cref="JumpDriveAbilityDB"/> from installed, enabled and working <see cref="JumpDriveAtb"/> components.
    /// When all jump drive components are removed, removes the datablob. When installed drives are only disabled, keeps the
    /// datablob with 0 max mass so repair restores it cleanly. Synthetic test datablobs without drive components are untouched.
    /// </summary>
    public static void Recalc(Entity entity, ComponentInstance? exclude = null)
    {
        if (entity == null || !entity.IsValid)
            return;
        if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            return;

        bool hasAnyDrive = false;
        string? fallbackEnergyType = null;
        string? workingEnergyType = null;
        double maxMass = 0;
        double energyPerTonne = 0;

        if (instances.TryGetComponentsByAttribute<JumpDriveAtb>(out var drives))
        {
            foreach (var drive in drives)
            {
                if (drive == exclude)
                    continue;
                hasAnyDrive = true;
                var atb = drive.Design.GetAttribute<JumpDriveAtb>();
                if (!string.IsNullOrEmpty(atb.EnergyType))
                    fallbackEnergyType = atb.EnergyType;
                if (!drive.IsEnabled || !drive.IsWorking)
                    continue;
                if (!string.IsNullOrEmpty(atb.EnergyType))
                    workingEnergyType ??= atb.EnergyType;
                maxMass += atb.MaxJumpMass_kg;
                energyPerTonne = Math.Max(energyPerTonne, atb.EnergyPerTonne_kJ);
            }
        }

        bool hasDb = entity.TryGetDataBlob<JumpDriveAbilityDB>(out var db);
        if (!hasAnyDrive)
        {
            if (hasDb && db!.FromComponents)
                entity.RemoveDataBlob<JumpDriveAbilityDB>();
            return;
        }

        if (!hasDb || db == null)
        {
            db = new JumpDriveAbilityDB { FromComponents = true };
            entity.SetDataBlob(db);
        }
        else
        {
            db.FromComponents = true;
        }

        string? energyType = workingEnergyType ?? fallbackEnergyType;
        if (!string.IsNullOrEmpty(energyType))
            db.EnergyType = energyType;
        db.MaxJumpMass_kg = maxMass;
        db.EnergyPerTonne_kJ = energyPerTonne;
    }

    public string AtbName()
    {
        return "Jump Drive";
    }

    public string AtbDescription()
    {
        return "Jumps a hull of up to " + (MaxJumpMass_kg / 1000).ToString("0.#") + " t, drawing "
            + EnergyPerTonne_kJ.ToString("0") + " kJ per tonne of the ship from its store";
    }
}
