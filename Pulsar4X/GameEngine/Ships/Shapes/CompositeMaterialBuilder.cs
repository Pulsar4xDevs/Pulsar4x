using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// Bulk physical properties of one material, SI units. The positional fields are always given; the init-only ones are null
    /// when the PartMat data does not give them (docs/plans/material-data-tidy.md lists which engine reads which).
    /// </summary>
    /// <param name="Key">Resource id for a plain material, "composite:..." for a blend.</param>
    /// <param name="Density">kg/m^3</param>
    /// <param name="SpecificHeat">J/(kg K)</param>
    /// <param name="ThermalConductivity">W/(m K)</param>
    /// <param name="MeltingPoint">K</param>
    /// <param name="YieldStrength">Pa, 0 for a fluid</param>
    /// <param name="TensileStrength">Ultimate tensile strength, Pa, 0 for a fluid</param>
    /// <param name="Reflectivity">Share of beam energy reflected, 0..1</param>
    /// <param name="Elasticity">0 (plastic) to 1 (elastic)</param>
    public sealed record MaterialProfile(
        string Key,
        double Density,
        double SpecificHeat,
        double ThermalConductivity,
        double MeltingPoint,
        double YieldStrength,
        double TensileStrength = 0,
        double Reflectivity = 0,
        double Elasticity = 0.5)
    {
        /// <summary>Brinell hardness. From a blueprint: its own value, else UTS / <see cref="PaPerBrinell"/>.</summary>
        public double? HardnessBrinell { get; init; }
        /// <summary>Pa.</summary>
        public double? YoungsModulus { get; init; }
        /// <summary>Strain at break.</summary>
        public double? FractureStrain { get; init; }
        /// <summary>Pa.</summary>
        public double? CompressiveStrength { get; init; }
        /// <summary>K.</summary>
        public double? BoilingPoint { get; init; }
        /// <summary>J/kg.</summary>
        public double? LatentHeatFusion { get; init; }
        /// <summary>J/kg.</summary>
        public double? LatentHeatVaporisation { get; init; }
        /// <summary>Longitudinal, m/s.</summary>
        public double? SoundSpeed { get; init; }
        /// <summary>Shock Hugoniot C0, m/s.</summary>
        public double? HugoniotC0 { get; init; }
        /// <summary>Shock Hugoniot slope.</summary>
        public double? HugoniotS { get; init; }
        /// <summary>0..1.</summary>
        public double? Emissivity { get; init; }
        /// <summary>The hottest it may run for minutes without lasting harm, K. From a blueprint: its own value, else 0.6 of the melting point.</summary>
        public double? ServiceTemperature { get; init; }
        /// <summary>Of the vapour, kg/mol.</summary>
        public double? MolarMass { get; init; }
        /// <summary>kg/m^3.</summary>
        public double? LiquidDensity { get; init; }
        /// <summary>J/(kg K).</summary>
        public double? LiquidHeatCapacity { get; init; }
        /// <summary>W/(m K).</summary>
        public double? LiquidConductivity { get; init; }
        /// <summary>m/s.</summary>
        public double? LiquidSoundSpeed { get; init; }
        /// <summary>cv of the vapour, J/(kg K).</summary>
        public double? VapourHeatCapacity { get; init; }
        /// <summary>J/kg. Null: it does not burn.</summary>
        public double? HeatOfCombustion { get; init; }
        /// <summary>K.</summary>
        public double? IgnitionTemperature { get; init; }
        /// <summary>kg O2 per kg.</summary>
        public double? StoichO2PerKg { get; init; }
        /// <summary>The material is an oxidiser (oxygen).</summary>
        public bool Oxidiser { get; init; }
        /// <summary>For an oxidiser: kg of O2 per kg leaked. Null: not given.</summary>
        public double? OxidiserFraction { get; init; }
        /// <summary>PartMat id of what burning it makes (a metal's oxide). Null: a hydrocarbon, or it does not burn.</summary>
        public string? CombustionProduct { get; init; }

        /// <summary>Brinell hardness from ultimate tensile strength when the data gives none: HB is about UTS / 3.45 MPa for steels.</summary>
        public const double PaPerBrinell = 3.45e6;

        /// <summary>
        /// The PartMat values. TensileStrength on the blueprint is MPa and defaults to 110 when the data leaves it out, so a
        /// fluid (yield 0) gets 0 and a solid never less than its yield. An optional field the data leaves at 0 is null.
        /// </summary>
        public static MaterialProfile FromBlueprint(string key, ParticleMaterialBlueprint blueprint)
        {
            double tensile = blueprint.YieldStrength > 0 ? Math.Max(blueprint.TensileStrength * 1e6, blueprint.YieldStrength) : 0;
            double? hardness = blueprint.HardnessBrinell > 0 ? blueprint.HardnessBrinell : tensile > 0 ? tensile / PaPerBrinell : null;
            return new MaterialProfile(key, blueprint.Density, blueprint.ThermalCapacity, blueprint.ThermalConductivity,
                blueprint.MeltingPoint, blueprint.YieldStrength, tensile, blueprint.PhotonReflectivityPeak, blueprint.Elasticity)
            {
                HardnessBrinell = hardness,
                YoungsModulus = Given(blueprint.YoungsModulus),
                FractureStrain = Given(blueprint.FractureStrain),
                CompressiveStrength = Given(blueprint.CompressiveStrength),
                BoilingPoint = Given(blueprint.BoilingPoint),
                LatentHeatFusion = Given(blueprint.LatentHeatFusion),
                LatentHeatVaporisation = Given(blueprint.LatentHeatVaporisation),
                SoundSpeed = Given(blueprint.SoundSpeed),
                HugoniotC0 = Given(blueprint.HugoniotC0),
                HugoniotS = Given(blueprint.HugoniotS),
                Emissivity = Given(blueprint.Emissivity),
                ServiceTemperature = Given(blueprint.ServiceTemperatureOrDefault()),
                MolarMass = Given(blueprint.MolarMass),
                LiquidDensity = Given(blueprint.LiquidDensity),
                LiquidHeatCapacity = Given(blueprint.LiquidHeatCapacity),
                LiquidConductivity = Given(blueprint.LiquidConductivity),
                LiquidSoundSpeed = Given(blueprint.LiquidSoundSpeed),
                VapourHeatCapacity = Given(blueprint.VapourHeatCapacity),
                HeatOfCombustion = Given(blueprint.HeatOfCombustion),
                IgnitionTemperature = Given(blueprint.IgnitionTemperature),
                StoichO2PerKg = Given(blueprint.StoichO2PerKg),
                Oxidiser = blueprint.Oxidiser,
                OxidiserFraction = Given(blueprint.OxidiserFraction),
                CombustionProduct = string.IsNullOrEmpty(blueprint.CombustionProduct) ? null : blueprint.CombustionProduct,
            };
        }

        static double? Given(double value) => value > 0 && double.IsFinite(value) ? value : null;
    }

    /// <summary>
    /// Blends the structural resources of one zone into a single composite profile for the damage engine.
    /// Only for resources mixed through one zone; distinct layers (a tank wall around its fuel) stay separate zones.
    /// Rules, with mass fractions w and volume fractions v = (w / density) / sum(w / density):
    /// density = 1 / sum(w / density) (the volumes add up);
    /// specific heat = sum(w x c) (heat capacity is per kg);
    /// thermal conductivity = sum(v x k) (parallel rule of mixtures, the upper bound: heat runs along the stiffest path);
    /// yield strength, tensile strength, reflectivity and elasticity = sum(v x value) (rule of mixtures under equal strain;
    /// for reflectivity, the share of the surface each part shows);
    /// melting point = the lowest of the constituents (the blend loses its shape when the first part melts).
    /// The optional fields (null when any part lacks them, unless said otherwise):
    /// hardness, Young's modulus, fracture strain, compressive strength, sound speeds, Hugoniot C0 and s, emissivity and liquid
    /// conductivity = sum(v x value), like strength (a stand-in: the parts of a machine are side by side, not a true composite);
    /// boiling point = the lowest (the first part to boil starts the vapour); service temperature = the lowest;
    /// latent heats, liquid specific heat and vapour cv = sum(w x value) (per kg);
    /// liquid density = 1 / sum(w / liquid density); molar mass = 1 / sum(w / M) (moles add up);
    /// heat of combustion = sum(w x H), a part that does not burn counting 0, null when no part burns;
    /// ignition temperature = the lowest of the parts that burn;
    /// O2 per kg = sum(w x O2) of the parts that burn less the mass of the oxidiser parts (oxygen carried along), at least 0;
    /// combustion product = that of the part that brings the most heat (w x H), null when it has none (a hydrocarbon);
    /// oxidiser = the dominant part's (the largest mass fraction; ties to the first in id order).
    /// Fuel and oxidiser are not blended for damage: a bipropellant tank is a fuel block and an oxidiser block
    /// (ShipSceneBuilder.StoredGoods).
    /// Fractions are rounded to 3 places first and the profile is built from the rounded values, so one key always
    /// means one profile.
    /// </summary>
    public static class CompositeMaterialBuilder
    {
        public const int FractionDigits = 3;

        /// <summary>Mass fractions rounded to <see cref="FractionDigits"/> places, renormalised, zero parts dropped, in ordinal id order.</summary>
        public static List<(string Id, double Fraction)> RoundedFractions(IReadOnlyDictionary<string, double> masses)
        {
            double total = 0;
            foreach (var (id, mass) in masses)
            {
                if (mass < 0 || double.IsNaN(mass) || double.IsInfinity(mass))
                    throw new ArgumentException($"bad mass {mass} for '{id}'", nameof(masses));
                total += mass;
            }
            if (total <= 0)
                throw new ArgumentException("no mass to blend", nameof(masses));

            var rounded = masses
                .Select(m => (Id: m.Key, Fraction: Math.Round(m.Value / total, FractionDigits, MidpointRounding.AwayFromZero)))
                .Where(m => m.Fraction > 0)
                .OrderBy(m => m.Id, StringComparer.Ordinal)
                .ToList();
            double roundedTotal = rounded.Sum(m => m.Fraction);
            return rounded.Select(m => (m.Id, m.Fraction / roundedTotal)).ToList();
        }

        /// <summary>"composite:copper=0.300|stainless-steel=0.700", from the rounded mass fractions.</summary>
        public static string Key(IReadOnlyDictionary<string, double> masses)
        {
            return KeyOf(RoundedFractions(masses));
        }

        static string KeyOf(List<(string Id, double Fraction)> fractions)
        {
            if (fractions.Count == 1)
                return fractions[0].Id;
            var parts = fractions.Select(f => f.Id + "=" + f.Fraction.ToString("F" + FractionDigits, CultureInfo.InvariantCulture));
            return "composite:" + string.Join("|", parts);
        }

        /// <summary>
        /// Blend of the given resource masses. A single resource (after rounding) gives its own profile unchanged.
        /// <paramref name="profileOf"/> returns the plain profile of a resource id.
        /// </summary>
        public static MaterialProfile Blend(IReadOnlyDictionary<string, double> masses, Func<string, MaterialProfile> profileOf)
        {
            var fractions = RoundedFractions(masses);
            if (fractions.Count == 1)
                return profileOf(fractions[0].Id);

            var parts = fractions.Select(f => (f.Fraction, Profile: profileOf(f.Id))).ToList();
            foreach (var part in parts)
            {
                if (part.Profile.Density <= 0)
                    throw new ArgumentException($"'{part.Profile.Key}' has no density, it cannot be blended");
            }

            double specificVolume = parts.Sum(p => p.Fraction / p.Profile.Density);
            double density = 1 / specificVolume;
            double specificHeat = 0;
            double conductivity = 0;
            double yield = 0;
            double tensile = 0;
            double reflectivity = 0;
            double elasticity = 0;
            double melting = double.MaxValue;
            foreach (var (fraction, profile) in parts)
            {
                double volumeFraction = fraction / profile.Density / specificVolume;
                specificHeat += fraction * profile.SpecificHeat;
                conductivity += volumeFraction * profile.ThermalConductivity;
                yield += volumeFraction * profile.YieldStrength;
                tensile += volumeFraction * profile.TensileStrength;
                reflectivity += volumeFraction * profile.Reflectivity;
                elasticity += volumeFraction * profile.Elasticity;
                melting = Math.Min(melting, profile.MeltingPoint);
            }

            // Optional fields: null when any part lacks them.
            double? ByVolume(Func<MaterialProfile, double?> field)
                => parts.All(p => field(p.Profile) != null) ? parts.Sum(p => p.Fraction / p.Profile.Density / specificVolume * field(p.Profile)!.Value) : null;
            double? ByMass(Func<MaterialProfile, double?> field)
                => parts.All(p => field(p.Profile) != null) ? parts.Sum(p => p.Fraction * field(p.Profile)!.Value) : null;
            double? Harmonic(Func<MaterialProfile, double?> field)
                => parts.All(p => field(p.Profile) > 0) ? 1 / parts.Sum(p => p.Fraction / field(p.Profile)!.Value) : null;
            double? Lowest(Func<MaterialProfile, double?> field)
                => parts.All(p => field(p.Profile) != null) ? parts.Min(p => field(p.Profile)!.Value) : null;

            var fuels = parts.Where(p => p.Profile.HeatOfCombustion > 0).ToList();
            double? heatOfCombustion = fuels.Count > 0 ? fuels.Sum(p => p.Fraction * p.Profile.HeatOfCombustion!.Value) : null;
            double? ignition = fuels.Count > 0 && fuels.All(p => p.Profile.IgnitionTemperature != null)
                ? fuels.Min(p => p.Profile.IgnitionTemperature!.Value) : null;
            double oxidiserMass = parts.Where(p => p.Profile.Oxidiser).Sum(p => p.Fraction);
            double? o2 = fuels.Count > 0 && fuels.All(p => p.Profile.StoichO2PerKg != null)
                ? Math.Max(0, fuels.Sum(p => p.Fraction * p.Profile.StoichO2PerKg!.Value) - oxidiserMass) : null;
            var dominant = parts.OrderByDescending(p => p.Fraction).First();
            string? product = fuels.Count > 0
                ? fuels.OrderByDescending(p => p.Fraction * p.Profile.HeatOfCombustion!.Value).First().Profile.CombustionProduct
                : null;

            return new MaterialProfile(KeyOf(fractions), density, specificHeat, conductivity, melting, yield, tensile, reflectivity, elasticity)
            {
                HardnessBrinell = ByVolume(p => p.HardnessBrinell),
                YoungsModulus = ByVolume(p => p.YoungsModulus),
                FractureStrain = ByVolume(p => p.FractureStrain),
                CompressiveStrength = ByVolume(p => p.CompressiveStrength),
                BoilingPoint = Lowest(p => p.BoilingPoint),
                LatentHeatFusion = ByMass(p => p.LatentHeatFusion),
                LatentHeatVaporisation = ByMass(p => p.LatentHeatVaporisation),
                SoundSpeed = ByVolume(p => p.SoundSpeed),
                HugoniotC0 = ByVolume(p => p.HugoniotC0),
                HugoniotS = ByVolume(p => p.HugoniotS),
                Emissivity = ByVolume(p => p.Emissivity),
                ServiceTemperature = Lowest(p => p.ServiceTemperature),
                MolarMass = Harmonic(p => p.MolarMass),
                LiquidDensity = Harmonic(p => p.LiquidDensity),
                LiquidHeatCapacity = ByMass(p => p.LiquidHeatCapacity),
                LiquidConductivity = ByVolume(p => p.LiquidConductivity),
                LiquidSoundSpeed = ByVolume(p => p.LiquidSoundSpeed),
                VapourHeatCapacity = ByMass(p => p.VapourHeatCapacity),
                HeatOfCombustion = heatOfCombustion,
                IgnitionTemperature = ignition,
                StoichO2PerKg = o2,
                Oxidiser = dominant.Profile.Oxidiser,
                // An oxidiser blend gives off its oxidiser parts' O2 per kg of blend.
                OxidiserFraction = dominant.Profile.Oxidiser && parts.Any(p => p.Profile.OxidiserFraction != null)
                    ? parts.Sum(p => p.Fraction * (p.Profile.OxidiserFraction ?? 0)) : null,
                CombustionProduct = product,
            };
        }
    }
}
