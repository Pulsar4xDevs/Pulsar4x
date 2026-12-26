using Pulsar4X.Sensors;

namespace Pulsar4X.Blueprints;

/// <summary>
/// One material's physics (particleMaterials.json, "PartMat"). The one source of material numbers for the damage engines
/// (docs/plans/material-data-tidy.md): an engine keeps only its own tuning. Defaults from stainless steel.
/// Every field below <see cref="PhotonTransparencyPeak"/> is optional: 0 means not given, and the engine derives it.
/// </summary>
public class ParticleMaterialBlueprint : Blueprint
{
    public uint PartMatID;
    public float Elasticity = 0.5f; //0 to 1 this is how elastic collisions will be
    /// <summary>Ultimate tensile strength, MPa (not Pa). 110 when the data leaves it out.</summary>
    public float TensileStrength = 110;
    public float ThermalCapacity = 500;
    public float ThermalConductivity = 16.3f;
    public float MeltingZeroPoint = 1673;
    /// <summary>Bulk density of the solid (or liquid, for a fluid), kg/m^3. 0 means not given.</summary>
    public float Density = 0;
    /// <summary>Melting point at 1 bar, K (freezing point for a fluid). 0 means not given.</summary>
    public float MeltingPoint = 0;
    /// <summary>Yield strength, Pa. 0 for a fluid.</summary>
    public float YieldStrength = 0;
    public PhasePoint TriplePoint = new PhasePoint(0.00001f, 1673);
    public PhasePoint CriticalPoint = new PhasePoint(30000, 20000);
    public EMWaveForm PhotonReflectivity = new EMWaveForm(300, 550, 750);
    public float PhotonReflectivityPeak = 0.85f;
    public EMWaveForm PhotonTransparency = new EMWaveForm(800, 1500, 2000);
    public float PhotonTransparencyPeak = 0.01f;

    /// <summary>Brinell hardness, HB. For a ceramic, the Brinell equivalent of its Vickers number. Not given: UTS / 3.45 MPa.</summary>
    public double HardnessBrinell;
    /// <summary>Young's modulus, Pa.</summary>
    public double YoungsModulus;
    /// <summary>Strain at break (elongation, 0.25 = 25 %).</summary>
    public double FractureStrain;
    /// <summary>Compressive strength, Pa.</summary>
    public double CompressiveStrength;
    /// <summary>Boiling point at 1 bar, K (sublimation or pyrolysis for a material that does not boil).</summary>
    public double BoilingPoint;
    /// <summary>Latent heat of fusion, J/kg.</summary>
    public double LatentHeatFusion;
    /// <summary>Latent heat of vaporisation (or sublimation, or gasification), J/kg.</summary>
    public double LatentHeatVaporisation;
    /// <summary>Longitudinal sound speed in the bulk material as <see cref="Density"/> describes it, m/s.</summary>
    public double SoundSpeed;
    /// <summary>Shock Hugoniot U_s = C0 + s u_p: C0, m/s.</summary>
    public double HugoniotC0;
    /// <summary>Shock Hugoniot slope s.</summary>
    public double HugoniotS;
    /// <summary>Thermal emissivity of the surface, 0..1.</summary>
    public double Emissivity;
    /// <summary>
    /// The hottest the surface may get for minutes without lasting harm, K: temper or strength lost (metals), shape lost (softening
    /// polymers), charring or scaling. Limits an aerobraking pass (<see cref="Pulsar4X.Ships.AerobrakeHeatLimit"/>). Not given:
    /// <see cref="ServiceTemperatureShare"/> of the melting point.
    /// </summary>
    public double ServiceTemperature;
    /// <summary>Service temperature over melting point when the data gives no <see cref="ServiceTemperature"/>.</summary>
    public const double ServiceTemperatureShare = 0.6;
    /// <summary><see cref="ServiceTemperature"/>, or its fallback, K; 0 when the melting point is not given either.</summary>
    public double ServiceTemperatureOrDefault()
        => ServiceTemperature > 0 && double.IsFinite(ServiceTemperature) ? ServiceTemperature : ServiceTemperatureShare * MeltingPoint;
    /// <summary>Molar mass of the vapour, kg/mol.</summary>
    public double MolarMass;
    /// <summary>Density of the melt, kg/m^3.</summary>
    public double LiquidDensity;
    /// <summary>Specific heat of the melt, J/(kg K).</summary>
    public double LiquidHeatCapacity;
    /// <summary>Thermal conductivity of the melt, W/(m K).</summary>
    public double LiquidConductivity;
    /// <summary>Sound speed in the melt, m/s.</summary>
    public double LiquidSoundSpeed;
    /// <summary>Specific heat of the vapour at constant volume (cv), J/(kg K).</summary>
    public double VapourHeatCapacity;
    /// <summary>Lower (net) heat of combustion in oxygen, J/kg of this material. 0: it does not burn.</summary>
    public double HeatOfCombustion;
    /// <summary>Autoignition temperature in air, K.</summary>
    public double IgnitionTemperature;
    /// <summary>Oxygen burned per kg of this material, kg/kg.</summary>
    public double StoichO2PerKg;
    /// <summary>The material is an oxidiser (oxygen).</summary>
    public bool Oxidiser;
    /// <summary>For an oxidiser: kg of O2 it gives off per kg leaked (liquid oxygen 1, high-test peroxide about 0.47). 0: not given.</summary>
    public double OxidiserFraction;
    /// <summary>PartMat id of what burning this material makes (a metal's oxide: ceramic for aluminium's alumina, titania, ...);
    /// all 1 + <see cref="StoichO2PerKg"/> kg per kg burned goes to it. Empty: a hydrocarbon (the engine splits it into water and
    /// carbon dioxide).</summary>
    public string CombustionProduct = "";
    /// <summary>Where the numbers come from. Not read by the game.</summary>
    public string Source = "";
}
