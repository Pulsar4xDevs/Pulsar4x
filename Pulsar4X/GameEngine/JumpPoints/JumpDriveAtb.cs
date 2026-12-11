using System;
using Newtonsoft.Json;
using Pulsar4X.Components;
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
            parentEntity.SetDataBlob(new JumpDriveAbilityDB(MaxJumpMass_kg, EnergyType, EnergyPerTonne_kJ));
            return;
        }
        ability.MaxJumpMass_kg += MaxJumpMass_kg;
        ability.EnergyPerTonne_kJ = Math.Max(ability.EnergyPerTonne_kJ, EnergyPerTonne_kJ);
    }

    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (!parentEntity.TryGetDataBlob<JumpDriveAbilityDB>(out var ability))
            return;
        ability.MaxJumpMass_kg -= MaxJumpMass_kg;
        if (ability.MaxJumpMass_kg <= 0)
            parentEntity.RemoveDataBlob<JumpDriveAbilityDB>();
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
