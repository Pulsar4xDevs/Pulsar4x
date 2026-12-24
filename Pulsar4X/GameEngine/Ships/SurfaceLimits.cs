using System;
using System.Globalization;
using Pulsar4X.Colonies;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Industry;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships;

/// <summary>
/// How heavy a hull the ground can build and launch, by the climb to orbit (<see cref="SurfaceLaunch.LaunchDv_mps"/>). A slip's and a
/// pad's ratings are for Earth; on a body with an easier climb they take <see cref="Factor(Entity)"/> times that. No rating counts for
/// more than <see cref="EarthCap_kg"/>, so each body has a hard cap: about 220 t on Earth, 380 t on Mars, 820 t on Luna, and
/// effectively none on Ceres and the asteroids. A line in orbit (<see cref="IndustryAbilityDB.ProductionLine.Orbital"/>) keeps its own slip.
/// </summary>
public static class SurfaceLimits
{
    /// <summary>The heaviest hull the ground can build or launch on Earth, kg, however large the slip or the pad.</summary>
    public const double EarthCap_kg = 220_000;

    /// <summary>The climb the ratings are for: Earth's, m/s.</summary>
    public const double EarthDv_mps = 9400;

    /// <summary>At this climb and below the ground limits nothing: the factor grows without end toward it, up to <see cref="MaxFactor"/>.</summary>
    public const double FreeDv_mps = 500;

    /// <summary>How fast the limit grows as the climb gets easier.</summary>
    public const double Exponent = 0.7;

    /// <summary>The factor's top (Ceres, the asteroids): a 220 t rating is then 22,000 t.</summary>
    public const double MaxFactor = 100;

    /// <summary>
    /// ((Earth's climb - 500) / (this climb - 500)) ^ 0.7, to the nearest hundredth: 1 on Earth, about 1.7 on Mars, 3.7 on Luna, 100 at
    /// 500 m/s and below. Under 1 on a body harder to leave than Earth.
    /// </summary>
    public static double Factor(double launchDv_mps)
    {
        if (launchDv_mps <= FreeDv_mps)
            return MaxFactor;
        double factor = Math.Pow((EarthDv_mps - FreeDv_mps) / (launchDv_mps - FreeDv_mps), Exponent);
        return Math.Min(MaxFactor, Math.Round(factor, 2));
    }

    /// <summary>The factor of the body <paramref name="site"/> stands on; 1 for anything that is not a colony on a body.</summary>
    public static double Factor(Entity site)
        => SurfaceLaunch.SurfaceBodyOf(site) is { } body && SurfaceLaunch.LaunchDv_mps(body) is > 0 and var dv ? Factor(dv) : 1;

    /// <summary>The heaviest hull a ground slip or pad rated <paramref name="rated_kg"/> takes at <paramref name="site"/>, kg.</summary>
    public static double Limit_kg(Entity site, double rated_kg)
        => double.IsPositiveInfinity(rated_kg) ? rated_kg : Math.Min(rated_kg, EarthCap_kg) * Factor(site);

    /// <summary>The heaviest hull <paramref name="line"/> holds at <paramref name="site"/>, kg: an orbital line's own slip, a ground line's by the climb.</summary>
    public static double Slip_kg(Entity site, IndustryAbilityDB.ProductionLine line)
        => line.Orbital ? line.MaxVolume : Limit_kg(site, line.MaxVolume);

    /// <summary>
    /// The heaviest ship <paramref name="pad"/> launches from <paramref name="site"/>, kg; 0 when it does not reach orbit there. A pad
    /// rated below Earth's climb still has its payload class as its Earth rating, which counts only on the worlds it reaches.
    /// </summary>
    public static double Pad_kg(Entity site, LaunchPad pad) => Reaches(site, pad.RatedDv_mps) ? Limit_kg(site, pad.MaxTonnage) : 0;

    /// <summary>True when a pad rated for <paramref name="ratedDv_mps"/> (0 for no limit) reaches low orbit from <paramref name="site"/>.</summary>
    public static bool Reaches(Entity site, double ratedDv_mps)
        => ratedDv_mps <= 0 || SurfaceLaunch.SurfaceBodyOf(site) is not { } body || ratedDv_mps >= SpaceportFuel.LowOrbitDv_mps(body).Up_mps;

    public static bool OverSlip(Entity site, IndustryAbilityDB.ProductionLine line, long mass) => mass > Slip_kg(site, line);

    /// <summary>
    /// Why a hull of this mass is too heavy for the slip: the two masses and, on the ground, the climb that sets the limit.
    /// Empty when it fits.
    /// </summary>
    public static string SlipReason(Entity site, IndustryAbilityDB.ProductionLine line, long mass)
    {
        if (!OverSlip(site, line, mass))
            return "";
        return $"{Tonnes(mass)} is over this slip's {Tonnes(Slip_kg(site, line))}." + (line.Orbital ? "" : Climb(site));
    }

    /// <summary>The same for the colony's pads, with <see cref="LaunchComplexProcessor.OverTonnage"/> in front. <paramref name="best_kg"/> is the best pad's limit.</summary>
    public static string PadReason(Entity site, long mass, double best_kg)
        => $"{LaunchComplexProcessor.OverTonnage}: {Tonnes(mass)}, the heaviest pad here launches {Tonnes(best_kg)}." + Climb(site);

    /// <summary>" The climb from Earth takes 9,396 m/s: no ground yard or pad here takes more than 220 t. ..." Empty off a surface.</summary>
    static string Climb(Entity site)
    {
        if (SurfaceLaunch.SurfaceBodyOf(site) is not { } body)
            return "";
        string climb = $" The climb from {body.GetName(site.FactionOwnerID)} takes {SurfaceLaunch.LaunchDv_mps(body).ToString("N0", CultureInfo.InvariantCulture)} m/s: "
                       + $"no ground yard or pad here takes more than {Tonnes(Limit_kg(site, EarthCap_kg))}.";
        return climb + " A yard in orbit, or on a world with an easier climb, takes heavier hulls.";
    }

    static string Tonnes(double kg) => (kg / 1000).ToString("#,0.#", CultureInfo.InvariantCulture) + " t";
}
