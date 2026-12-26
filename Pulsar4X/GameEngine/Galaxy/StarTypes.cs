using System;
using Pulsar4X.Blueprints;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;

namespace Pulsar4X.Galaxy
{
    /// <summary>The generation limits of one kind of star, by spectral type and luminosity class (<see cref="StarTypes.RangesFor"/>).</summary>
    public readonly record struct StarRanges(MinMaxStruct Mass_kg, MinMaxStruct Radius_AU, MinMaxStruct Temperature_C,
        MinMaxStruct Age_yr, MinMaxStruct OrbitalDistance_AU, double PlanetGenerationRatio);

    /// <summary>What the kinds of star are, what they are called, and the physics their numbers come from.</summary>
    public static class StarTypes
    {
        /// <summary>The Sun's effective temperature, K.</summary>
        const double SolarTemperature_K = 5772;

        /// <summary>
        /// A pulsar's spin-down power, W, with a field of 1e8 T and a period of 1 s: B²R⁶Ω⁴/6c³ (CGS) for a 10 km star.
        /// </summary>
        const double SpinDown_W = 9.6e23;

        /// <summary>The share of a pulsar's spin-down power that leaves as radiation.</summary>
        const double PulsarRadiatedShare = 0.1;

        public static bool IsBrownDwarf(SpectralType type) => type is SpectralType.L or SpectralType.T or SpectralType.Y;

        /// <summary>A hydrogen-burning type, O to M: main sequence unless its luminosity class says otherwise.</summary>
        public static bool IsClassicType(SpectralType type) => type <= SpectralType.M;

        public static bool IsNeutronStarOrBlackHole(SpectralType type) => type is SpectralType.NS or SpectralType.BH;

        /// <summary>The luminosity class of a star of <paramref name="type"/> that is not one of the settings' evolved stars.</summary>
        public static LuminosityClass DefaultLuminosityClass(SpectralType type) => type switch
        {
            SpectralType.D => LuminosityClass.D,
            SpectralType.C => LuminosityClass.III,
            SpectralType.W => LuminosityClass.Ia,
            SpectralType.L or SpectralType.T or SpectralType.Y => LuminosityClass.Substellar,
            SpectralType.NS or SpectralType.BH => LuminosityClass.Remnant,
            _ => LuminosityClass.V,
        };

        /// <summary>
        /// The generation limits for a star: its entry in <see cref="SystemGenSettingsBlueprint.EvolvedStars"/>, else the
        /// tables by spectral type.
        /// </summary>
        public static StarRanges RangesFor(this SystemGenSettingsBlueprint settings, SpectralType type, LuminosityClass luminosityClass)
        {
            var evolved = settings.EvolvedStars?.Find(e => e.SpectralType == type && e.LuminosityClass == luminosityClass);
            if (evolved != null)
                return new StarRanges(evolved.Mass_kg, evolved.Radius_AU, evolved.Temperature_C, evolved.Age_yr, evolved.OrbitalDistance_AU, evolved.PlanetGenerationRatio);
            return new StarRanges(settings.StarMassBySpectralType[type], settings.StarRadiusBySpectralType[type], settings.StarTemperatureBySpectralType[type],
                settings.StarAgeBySpectralType[type], settings.OrbitalDistanceByStarSpectralType[type], settings.StarSpectralTypePlanetGenerationRatio[type]);
        }

        /// <summary>
        /// The number after the spectral type, 0 (hottest) to 9. A white dwarf's is 50,400 K over its temperature; the others go
        /// by the temperature over the type's hottest. 0 for a neutron star or black hole, which have none.
        /// </summary>
        public static ushort SubDivision(SpectralType type, double temperature_C, double maxTemperature_C)
        {
            if (IsNeutronStarOrBlackHole(type))
                return 0;
            double sub = type == SpectralType.D
                ? 50400 / Temperature.ToKelvin(temperature_C)
                : (1 - temperature_C / maxTemperature_C) * 10;
            return (ushort)Math.Clamp(Math.Round(sub), 0, 9);
        }

        /// <summary>The class as written in a star's name and card: "G2V", "K1III", "D4", "L5", "PSR", "BH".</summary>
        /// <param name="separator">Goes before the luminosity class, where there is one.</param>
        public static string Designation(StarInfoDB star, string separator = "")
        {
            switch (star.SpectralType)
            {
                case SpectralType.NS:
                    return star.IsPulsar ? "PSR" : "NS";
                case SpectralType.BH:
                    return "BH";
                case SpectralType.D:
                case SpectralType.C:
                case SpectralType.L:
                case SpectralType.T:
                case SpectralType.Y:
                case SpectralType.W:
                    return star.SpectralType.ToString() + star.SpectralSubDivision;
                default:
                    return star.SpectralType.ToString() + star.SpectralSubDivision + separator + star.LuminosityClass;
            }
        }

        /// <summary>What kind of star it is, in words. Empty for a main-sequence star, whose class says it all.</summary>
        public static string Describe(StarInfoDB star)
        {
            switch (star.SpectralType)
            {
                case SpectralType.NS:
                    if (!star.IsPulsar)
                        return "Neutron star";
                    return star.SpinPeriod_s < 0.03 ? "Millisecond pulsar" : "Pulsar";
                case SpectralType.BH:
                    return star.HasAccretionDisk ? "Accreting black hole" : "Black hole";
                case SpectralType.D:
                    return "White dwarf";
                case SpectralType.C:
                    return "Carbon star";
                case SpectralType.W:
                    return "Wolf-Rayet star";
                case SpectralType.L:
                case SpectralType.T:
                case SpectralType.Y:
                    return "Brown dwarf";
            }
            string colour = star.SpectralType switch
            {
                SpectralType.O or SpectralType.B => "Blue",
                SpectralType.A => "White",
                SpectralType.F or SpectralType.G => "Yellow",
                SpectralType.K => "Orange",
                _ => "Red",
            };
            return star.LuminosityClass switch
            {
                LuminosityClass.Ia or LuminosityClass.Iab or LuminosityClass.Ib => colour + " supergiant",
                LuminosityClass.II => "Bright giant",
                LuminosityClass.III => colour + " giant",
                LuminosityClass.IV => "Subgiant",
                _ => "",
            };
        }

        /// <summary>A sphere's luminosity (Sun = 1) from its radius and temperature, by the Stefan-Boltzmann law.</summary>
        public static double BlackbodyLuminosity(double radius_AU, double temperature_C)
        {
            double r = radius_AU / UniversalConstants.Units.SolarRadiusInAu;
            double t = Math.Max(0, Temperature.ToKelvin(temperature_C)) / SolarTemperature_K;
            return r * r * t * t * t * t;
        }

        /// <summary>A black hole's event horizon, m: 2GM/c².</summary>
        public static double SchwarzschildRadius_m(double mass_kg)
            => 2 * UniversalConstants.Science.GravitationalConstant * mass_kg / Math.Pow(UniversalConstants.Units.SpeedOfLightInMetresPerSecond, 2);

        /// <summary>
        /// What a pulsar radiates in its beams (Sun = 1), averaged over a turn: a tenth of its spin-down power, which goes as
        /// B²/P⁴. Kept between 1e24 W, so that a slow one still stands out from any other star, and 1e31 W, the Crab's.
        /// </summary>
        public static double PulsarBeamLuminosity(double spinPeriod_s, double magneticField_T)
        {
            double b = magneticField_T / 1e8;
            double watts = PulsarRadiatedShare * SpinDown_W * b * b / Math.Pow(Math.Max(1e-3, spinPeriod_s), 4);
            return Math.Clamp(watts, 1e24, 1e31) / Sensors.SensorTools.SolarLuminosity_W;
        }
    }
}
