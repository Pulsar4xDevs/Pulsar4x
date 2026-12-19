using System;
using System.Collections.Generic;

namespace Pulsar4X.Blueprints;
public class SystemBodyBlueprint : Blueprint
{
    public struct SystemBodyInfoBlueprint
    {
        public double? Gravity { get; set; }
        public string? Type { get; set; }
        public string? Tectonics { get; set; }
        public float? Albedo { get; set; }
        public float? AxialTilt { get; set; }
        public float? MagneticField { get; set; }
        public float? BaseTemperature { get; set; }
        public float? RadiationLevel { get; set; }
        public float? AtmosphericDust { get; set; }
        public TimeSpan? LengthOfDay { get; set; }
        public double? Mass { get; set; }
        public double? Radius { get; set; }
    }

    public struct OrbitBlueprint
    {
        // Game will prefer no suffix, then try for values in this order: _m > _km > _au
        public double? SemiMajorAxis { get; set; }
        public double? SemiMajorAxis_m { get; set; }
        public double? SemiMajorAxis_km { get; set; }
        public double? SemiMajorAxis_au { get; set; }

        public double? Eccentricity { get; set; }

        // Game prefers _r (radians), then will try _d or no suffix (assumes any no suffix value is in degrees)
        public double? EclipticInclination { get; set; }
        public double? EclipticInclination_r { get; set; }
        public double? EclipticInclination_d { get; set; }

        // Game prefer _r (radians), then will try _o or no suffix (assumes no suffix value is in degrees)
        public double? LoAN { get; set; }
        public double? LoAN_r { get; set; }
        public double? LoAN_d { get; set; }

        public double? AoP { get; set; }
        public double? AoP_d { get; set; }
        public double? AoP_r { get; set; }

        public double? MeanAnomaly { get; set; }
        public double? MeanAnomaly_r { get; set; }
        public double? MeanAnomaly_d { get; set; }

        /// <summary>
        /// Epoch the mean anomaly is measured from.
        /// If omitted, CreateFromBlueprint uses J2000 so published planet elements stay correct.
        /// Set this to game start when MeanAnomaly is "now" (e.g. a hyperbolic body).
        /// </summary>
        public DateTime? Epoch { get; set; }

    }

    public struct AtmosphericGasValue
    {
        public string Symbol { get; set; }
        public float Percent { get; set; }
    }

    public struct AtmosphereBlueprint
    {
        public float? Pressure { get; set; }
        public List<AtmosphericGasValue>? Gases { get; set; }
        public bool? Hydrosphere { get; set; }
        public decimal? HydroExtent { get; set; }
        public float? GreenhouseFactor { get; set; }
        public float? GreenhousePressure { get; set; }
        public float? SurfaceTemperature { get; set; }
    }

    public struct StartingMineralBlueprint
    {
        public string Id { get; set; }
        public double Abundance { get; set; }
        public double Accessibility { get; set; }
    }

    public string Name { get; set; }

    // Can this body be selected as a starting location
    public bool CanStartHere { get; set; } = false;
    public string? Parent { get; set; }
    public bool? Colonizable { get; set; }
    public uint? GeoSurveyPointsRequired { get; set; }

    public SystemBodyInfoBlueprint Info { get; set; }
    public OrbitBlueprint Orbit { get; set; }
    public AtmosphereBlueprint? Atmosphere { get; set; }
    public List<StartingMineralBlueprint>? Minerals { get; set; }
    /// <summary>When present, overrides random mantle generation for this body.</summary>
    public List<StartingMineralBlueprint>? MantleMinerals { get; set; }
    /// <summary>When present, overrides random seabed generation for this body.</summary>
    public List<StartingMineralBlueprint>? SeabedMinerals { get; set; }
    /// <summary>When true, this body has a seabed layer even if its hydrosphere is below the ocean threshold.</summary>
    public bool? Ocean { get; set; }
    public string? GenerateMinerals { get; set; }
    /// <summary>
    /// When true, every faction present at game start knows this body's crust at L2 (full, exact readings), with no
    /// Crust Survey. Unset counts as true for <see cref="Pulsar4X.Api.CoreIds.EarthBody"/> only, so data written before
    /// this flag still grants Earth's crust; false turns that off.
    /// </summary>
    public bool? KnownCrust { get; set; }

    /// <summary>
    /// A premade look for the body (docs/plans/map-3d.md §2.5), drawn on the system map in place of the generated surface (a
    /// setting switches back). Paths are relative to the system's folder in the data file and are made absolute when it loads.
    /// </summary>
    public SurfaceBlueprint? Surface { get; set; }

    /// <summary>The body's rings (map-zoom item 6), drawn on the map in its equatorial plane; visual only, no game effect.</summary>
    public RingsBlueprint? Rings { get; set; }

    public class RingsBlueprint
    {
        /// <summary>The ring system's inner and outer edge, km from the planet's centre.</summary>
        public double InnerKm { get; set; }
        public double OuterKm { get; set; }
        /// <summary>Opacity to starlight, 0 to 1, where there are no <see cref="Bands"/> (and no picture).</summary>
        public double Opacity { get; set; } = 0.3;
        /// <summary>Colour as "#rrggbb".</summary>
        public string? Colour { get; set; }
        /// <summary>A radial strip picture (PNG, inner edge on the left; alpha is opacity), relative to the system's folder; absolute once loaded.</summary>
        public string? Texture { get; set; }
        /// <summary>The separate rings, when it is not one sheet.</summary>
        public List<RingBandBlueprint>? Bands { get; set; }
        /// <summary>Seed of the fine structure drawn over bands (0: none).</summary>
        public int Seed { get; set; }
    }

    public class RingBandBlueprint
    {
        public double InnerKm { get; set; }
        public double OuterKm { get; set; }
        public double Opacity { get; set; }
    }

    public class SurfaceBlueprint
    {
        /// <summary>Equirectangular colour map (PNG or JPG): longitude -180° at the left edge, 0 in the middle, north up.</summary>
        public string? Texture { get; set; }
        /// <summary>Equirectangular land/sea mask, same layout: light land, dark sea. Decides land or sea in the generated surface
        /// (the impact cinematic, strike scenes) and in the map's generated look.</summary>
        public string? Mask { get; set; }
        /// <summary>A cloud layer; read but not drawn yet (a later item).</summary>
        public string? Clouds { get; set; }

        /// <summary>A copy with each relative path made absolute against <paramref name="directory"/>.</summary>
        public SurfaceBlueprint ResolvedAgainst(string directory) => new()
        {
            Texture = Resolve(Texture, directory),
            Mask = Resolve(Mask, directory),
            Clouds = Resolve(Clouds, directory),
        };

        static string? Resolve(string? path, string directory)
            => string.IsNullOrWhiteSpace(path) ? null : System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, path));
    }
}