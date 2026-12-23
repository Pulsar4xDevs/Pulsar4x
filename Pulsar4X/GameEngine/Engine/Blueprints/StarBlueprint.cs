namespace Pulsar4X.Blueprints;

public class StarBlueprint : Blueprint
{
    public struct StarInfoBlueprint
    {
        public double? Mass { get; set; }
        public double? Radius { get; set; }
        public double? Age { get; set; }
        public string? Class { get; set; }
        public double? Temperature { get; set; }
        public double? Luminosity { get; set; }
        public string? LuminosityClass { get; set; }
        public string? SpectralType { get; set; }

        /// <summary>Makes a neutron star (spectral type NS) a pulsar with this time of one turn, s.</summary>
        public double? PulsarPeriod_s { get; set; }

        /// <summary>A pulsar's surface magnetic field, tesla (1e8 when left out). With the period it sets how brightly it beams.</summary>
        public double? MagneticField_T { get; set; }

        /// <summary>Gives a black hole (spectral type BH) an accretion disk this bright in X-rays, Sun = 1.</summary>
        public double? AccretionLuminosity { get; set; }
    }

    public string Name { get; set; }
    public StarInfoBlueprint Info { get; set; }

    /// <summary>A companion star's orbit round the system's first star, in a body's orbit fields (units by suffix as there). The first
    /// star's is ignored.</summary>
    public SystemBodyBlueprint.OrbitBlueprint? Orbit { get; set; }

    /// <summary>A premade surface for the map (map-zoom item 5), as a body's (<see cref="SystemBodyBlueprint.Surface"/>; only the
    /// texture is used): relative to the system's folder in the data file, absolute once loaded. Without one the map generates a
    /// surface from the star's type.</summary>
    public SystemBodyBlueprint.SurfaceBlueprint? Surface { get; set; }
}