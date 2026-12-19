namespace Pulsar4X.Api.Surfaces;

/// <summary>What a body's surface looks like at the largest scale: solid ground, gas giant bands, ice giant haze, or a small
/// lumpy body.</summary>
public enum SurfaceStyle
{
    Rocky,
    GasGiant,
    IceGiant,
    /// <summary>Asteroids and comets: bare regolith on a lumpy shape.</summary>
    Small,
}

/// <summary>
/// The inputs of a body's generated surface (<see cref="BodySurface"/>): a pure function of these, so the engine, the map and
/// the impact views all get the same surface without storing it. The engine fills it from the body's data
/// (<c>BodySurfaces.ParamsFor</c>); the client receives it in <see cref="BodySurfaceView"/>.
/// </summary>
/// <param name="Seed">Noise seed: from the body's name for a blueprint body (Sol), else from the game seed and the body's id
/// (<see cref="BodySurfaceSeeds"/>).</param>
/// <param name="Style">Solid ground, gas giant, ice giant or small body.</param>
/// <param name="RadiusM">Body radius, metres.</param>
/// <param name="Albedo">Bond albedo, 0 to 1 (0 when unknown).</param>
/// <param name="SurfaceTempC">Mean surface temperature, °C.</param>
/// <param name="PressureAtm">Surface air pressure, atm.</param>
/// <param name="HydroExtentPercent">Share of the surface under liquid or frozen water, 0 to 100.</param>
/// <param name="Tectonics">Tectonic activity, 0 (dead) to 1 (major): more relief, and lava on a hot active body.</param>
/// <param name="Dust">Atmospheric dust, as <c>BodyView.AtmosphericDust</c>.</param>
/// <param name="IronShare">Iron's share of the crust minerals, 0 to 1: reddens dry ground (iron oxide, as on Mars).</param>
public sealed record BodySurfaceParams(
    int Seed,
    SurfaceStyle Style,
    double RadiusM,
    double Albedo,
    double SurfaceTempC,
    double PressureAtm,
    double HydroExtentPercent,
    double Tectonics,
    double Dust,
    double IronShare);

/// <summary>Seeds for <see cref="BodySurfaceParams.Seed"/>; stable across runs and platforms (no string.GetHashCode).</summary>
public static class BodySurfaceSeeds
{
    /// <summary>From the body's name (FNV-1a, case-insensitive): a blueprint body such as Mars looks the same in every game.</summary>
    public static int ByName(string name)
    {
        uint hash = 2166136261;
        foreach (char c in name.ToLowerInvariant())
        {
            hash ^= c;
            hash *= 16777619;
        }
        return (int)hash;
    }

    /// <summary>From the game's master seed and the body's entity id: a generated body differs from game to game.</summary>
    public static int ByGame(int masterSeed, int bodyId)
    {
        unchecked
        {
            uint h = (uint)masterSeed * 0x9E3779B1u;
            h ^= (uint)bodyId + 0x7F4A7C15u + (h << 6) + (h >> 2);
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            return (int)h;
        }
    }
}
