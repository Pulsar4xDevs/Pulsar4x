namespace Pulsar4X.Api;

/// <summary>
/// A ship class worked out on the server from its parts and armour, for the browser's ship designer, which cannot see the fuel a
/// design's tanks hold or the engines' burn rates. Built as <see cref="SaveShipDesignCommand"/> builds it, and not saved.
/// </summary>
/// <param name="Problem">Empty when the class could be worked out; otherwise why not, in words.</param>
public sealed record ShipDesignPreview(string Problem)
{
    /// <summary>The armour's mass, in kg, as the desktop designer works it out.</summary>
    public double ArmorMassKg { get; init; }
    /// <summary>Mass with empty tanks, armour and supports included, in kg.</summary>
    public double DryMassKg { get; init; }
    /// <summary>Mass with full fuel tanks, in kg.</summary>
    public double WetMassKg { get; init; }
    /// <summary>The good the engines burn, by name; empty when there is no engine.</summary>
    public string FuelName { get; init; } = "";
    /// <summary>How much of it the tanks hold.</summary>
    public double FuelVolumeM3 { get; init; }
    public double FuelMassKg { get; init; }
    /// <summary>All engines at full thrust, in N.</summary>
    public double ThrustN { get; init; }
    /// <summary>The thrust-weighted exhaust velocity of the engines, in m/s.</summary>
    public double ExhaustVelocityMps { get; init; }
    /// <summary>The Tsiolkovsky delta-v of a full tank, in m/s.</summary>
    public double DeltaVMps { get; init; }
    /// <summary>How long the engines can burn at full thrust on a full tank, in seconds.</summary>
    public double BurnTimeS { get; init; }
    /// <summary>Acceleration at full thrust on a full tank, and on an empty one (the most it gets), in m/s².</summary>
    public double WetAccelerationMps2 { get; init; }
    public double MaxAccelerationMps2 { get; init; }

    public static ShipDesignPreview None(string problem) => new(problem);
}

/// <summary>A server that can work out a ship class for a client (see <see cref="ShipDesignPreview"/>). A separate interface so the
/// test doubles of <see cref="IGameServer"/> need not grow; the network host offers the wire op only when its server has it.</summary>
public interface IShipDesignPreviewer
{
    ShipDesignPreview PreviewShipDesign(PlayerSession session, IReadOnlyList<ShipComponentCount> components, string armorId, float armorThickness, float? armorTopBottom, bool station);
}
