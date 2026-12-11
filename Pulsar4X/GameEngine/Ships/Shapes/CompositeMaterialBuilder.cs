using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Blueprints;

namespace Pulsar4X.Ships.Shapes
{
    /// <summary>Bulk physical properties of one material, SI units.</summary>
    /// <param name="Key">Resource id for a plain material, "composite:..." for a blend.</param>
    /// <param name="Density">kg/m^3</param>
    /// <param name="SpecificHeat">J/(kg K)</param>
    /// <param name="ThermalConductivity">W/(m K)</param>
    /// <param name="MeltingPoint">K</param>
    /// <param name="YieldStrength">Pa, 0 for a fluid</param>
    public sealed record MaterialProfile(
        string Key,
        double Density,
        double SpecificHeat,
        double ThermalConductivity,
        double MeltingPoint,
        double YieldStrength)
    {
        public static MaterialProfile FromBlueprint(string key, ParticleMaterialBlueprint blueprint)
        {
            return new MaterialProfile(key, blueprint.Density, blueprint.ThermalCapacity, blueprint.ThermalConductivity,
                blueprint.MeltingPoint, blueprint.YieldStrength);
        }
    }

    /// <summary>
    /// Blends the structural resources of one zone into a single composite profile for the damage engine.
    /// Only for resources mixed through one zone; distinct layers (a tank wall around its fuel) stay separate zones.
    /// Rules, with mass fractions w and volume fractions v = (w / density) / sum(w / density):
    /// density = 1 / sum(w / density) (the volumes add up);
    /// specific heat = sum(w x c) (heat capacity is per kg);
    /// thermal conductivity = sum(v x k) (parallel rule of mixtures, the upper bound: heat runs along the stiffest path);
    /// yield strength = sum(v x yield) (rule of mixtures under equal strain);
    /// melting point = the lowest of the constituents (the blend loses its shape when the first part melts).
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
            double melting = double.MaxValue;
            foreach (var (fraction, profile) in parts)
            {
                double volumeFraction = fraction / profile.Density / specificVolume;
                specificHeat += fraction * profile.SpecificHeat;
                conductivity += volumeFraction * profile.ThermalConductivity;
                yield += volumeFraction * profile.YieldStrength;
                melting = Math.Min(melting, profile.MeltingPoint);
            }
            return new MaterialProfile(KeyOf(fractions), density, specificHeat, conductivity, melting, yield);
        }
    }
}
