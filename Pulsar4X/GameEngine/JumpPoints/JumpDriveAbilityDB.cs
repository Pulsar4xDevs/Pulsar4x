using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Galaxy;
using Pulsar4X.Api;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// The ship can transit a jump point. Summed from its <see cref="JumpDriveAtb"/> components (or given on load to a ship
/// from an older save that had warp, see <see cref="JumpDriveMigration"/>). Warp moves the ship to the gate; this lets
/// it through. See <see cref="JumpDrive"/> for the rules.
/// </summary>
public class JumpDriveAbilityDB : BaseDataBlob, IAbilityDescription
{
    /// <summary>Heaviest hull (dry mass, kg) the drives can jump.</summary>
    [JsonProperty]
    public double MaxJumpMass_kg { get; internal set; }

    /// <summary>Energy type the jump draws from the ship's store.</summary>
    [JsonProperty]
    public string EnergyType { get; internal set; } = CoreIds.Electricity;

    /// <summary>kJ a jump takes per tonne of the ship's dry mass.</summary>
    [JsonProperty]
    public double EnergyPerTonne_kJ { get; internal set; }

    /// <summary>True once populated from installed <see cref="JumpDriveAtb"/> components.</summary>
    [JsonProperty]
    internal bool FromComponents;

    public JumpDriveAbilityDB()
    {
    }

    public JumpDriveAbilityDB(double maxJumpMass_kg, string energyType, double energyPerTonne_kJ)
    {
        MaxJumpMass_kg = maxJumpMass_kg;
        EnergyType = energyType;
        EnergyPerTonne_kJ = energyPerTonne_kJ;
    }

    public JumpDriveAbilityDB(JumpDriveAbilityDB db)
    {
        MaxJumpMass_kg = db.MaxJumpMass_kg;
        EnergyType = db.EnergyType;
        EnergyPerTonne_kJ = db.EnergyPerTonne_kJ;
        FromComponents = db.FromComponents;
    }

    public override object Clone()
    {
        return new JumpDriveAbilityDB(this);
    }

    public string AbilityName()
    {
        return "Jump Drive";
    }

    public string AbilityDescription()
    {
        string mass = MaxJumpMass_kg >= double.MaxValue ? "no limit" : (MaxJumpMass_kg / 1000).ToString("0.#") + " t";
        return "Max jump mass : " + mass + "\n"
            + "Jump energy : " + EnergyPerTonne_kJ.ToString("0") + " kJ per tonne\n";
    }
}
