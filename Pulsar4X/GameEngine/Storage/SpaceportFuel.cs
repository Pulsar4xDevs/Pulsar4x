using System;
using System.Collections.Generic;
using System.Linq;
using NCalc;
using Pulsar4X.Colonies;
using Pulsar4X.Galaxy;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Industry;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Ships;
using Pulsar4X.Api;

namespace Pulsar4X.Storage;

/// <summary>
/// ADA-352: the propellant a colony's Spaceport burns to move cargo, and ships, between the ground and orbit. The rocket equation with
/// the payload as the dry mass: <see cref="FuelPerKg"/> kg of launch fuel per kg moved, at the exhaust velocity of the colony's chosen
/// launch fuel (<see cref="FuelIdOf"/>, one of <see cref="LaunchComplexAtb.AllowedLaunchFuels"/>).
/// <list type="bullet">
/// <item>Up: the climb (<see cref="SurfaceLaunch.LaunchDv_mps"/>, air drag and gravity losses in it) plus the Hohmann to the ship's
/// orbit, the whole <see cref="SurfaceLaunch.Leg.Dv_mps"/>.</item>
/// <item>Down onto a body with air: only the deorbit burn; the air brakes the rest (aerobraking), so landing is cheap.</item>
/// <item>Down onto an airless body (Luna, Ceres): a powered landing, the same delta-v as the climb.</item>
/// </list>
/// Only the colony's own transfer bays (a Spaceport or a Prefab Spaceport) burn it; a ship's shuttles bring their own. The System
/// delta-v map (DeltaVMap) uses the same climb and landing figures.
/// </summary>
public static class SpaceportFuel
{
    /// <summary>The basemod exhaust velocities (m/s), for a fuel whose material carries no ExhaustVelocity formula.</summary>
    static readonly Dictionary<string, double> BaseExhaustVelocity = new()
    {
        [CoreIds.Rp1] = 3510,
        [CoreIds.Methalox] = 3615,
        [CoreIds.Hydrolox] = 4462,
    };

    /// <summary>
    /// Propellant (kg) per kg of payload for a burn of <paramref name="dv_mps"/> at exhaust velocity <paramref name="ve_mps"/>:
    /// e^(dv/ve) − 1. 0 for no burn; infinite when there is no exhaust velocity or the burn is infinite.
    /// </summary>
    public static double FuelPerKg(double dv_mps, double ve_mps)
    {
        if (double.IsNaN(dv_mps) || dv_mps <= 0)
            return 0;
        if (ve_mps <= 0 || double.IsInfinity(dv_mps))
            return double.PositiveInfinity;
        return Math.Exp(dv_mps / ve_mps) - 1;
    }

    /// <summary>Delta-v (m/s) to lift cargo across <paramref name="leg"/>: the climb and the Hohmann to the orbit.</summary>
    public static double UpDv_mps(SurfaceLaunch.Leg leg) => leg.Dv_mps;

    /// <summary>
    /// Delta-v (m/s) to land cargo across <paramref name="leg"/>: the deorbit burn alone where there is air to brake in, else the
    /// whole powered way down (as the way up).
    /// </summary>
    public static double DownDv_mps(SurfaceLaunch.Leg leg) => leg.Atmosphere ? leg.DeorbitDv_mps : leg.Dv_mps;

    /// <summary>
    /// Delta-v (m/s) from a circular orbit at the body's radius down to its surface: 0 with air (aerobraking), else the same as the
    /// climb (<see cref="SurfaceLaunch.LaunchDv_mps"/>), a powered landing.
    /// </summary>
    public static double LandingDv_mps(Entity body) => SurfaceLaunch.HasAtmosphere(body) ? 0 : SurfaceLaunch.LaunchDv_mps(body);

    /// <summary>
    /// Delta-v (m/s) between the surface of <paramref name="body"/> and its low orbit (<see cref="OrbitMath.LowOrbitRadius(double)"/>):
    /// up, the climb and the Hohmann out to low orbit; down, the deorbit burn alone with air (aerobraking), else the Hohmann in and a
    /// powered landing. The figures a Spaceport pays for cargo to and from a ship in low orbit, and the delta-v map's landing legs.
    /// </summary>
    public static (double Up_mps, double Down_mps) LowOrbitDv_mps(Entity body)
    {
        if (!body.TryGetDataBlob<MassVolumeDB>(out var mv) || mv.RadiusInM <= 0)
            return (0, 0);
        double radius = mv.RadiusInM, low = OrbitMath.LowOrbitRadius(radius);
        double sgp = GeneralMath.StandardGravitationalParameter(mv.MassDry);
        var hohmann = OrbitalMath.Hohmann(sgp, radius, low);
        double transfer = hohmann[0].deltaV.Length() + hohmann[1].deltaV.Length();
        double up = SurfaceLaunch.LaunchDv_mps(body) + transfer;
        double down = SurfaceLaunch.HasAtmosphere(body)
            ? OrbitalMath.Hohmann(sgp, low, radius)[0].deltaV.Length()
            : LandingDv_mps(body) + transfer;
        return (up, down);
    }

    /// <summary>
    /// The colony's launch fuel: the one picked in its Launch window (<see cref="ColonyInfoDB.SpaceportFuelId"/>), else its first
    /// Spaceport pad's design fuel, else rp-1. Always one of <see cref="LaunchComplexAtb.AllowedLaunchFuels"/>.
    /// </summary>
    public static string FuelIdOf(Entity colony)
    {
        if (colony.TryGetDataBlob<ColonyInfoDB>(out var info) && !string.IsNullOrWhiteSpace(info.SpaceportFuelId))
            return LaunchComplexAtb.NormalizeLaunchFuel(info.SpaceportFuelId);
        if (colony.TryGetDataBlob<LaunchComplexDB>(out var launch) && launch.Pads.Count > 0)
            return LaunchComplexAtb.NormalizeLaunchFuel(launch.Pads.Values.First().LaunchFuelId); // not a fuel picked for that pad alone
        return LaunchComplexAtb.DefaultLaunchFuel;
    }

    /// <summary>
    /// Sets the colony's launch fuel for cargo and for every Spaceport pad it has (and pads built later), over any picked for one pad.
    /// Returns why not, or null.
    /// </summary>
    public static string? SetFuel(Entity colony, string fuelId)
    {
        if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info))
            return "Not a colony.";
        string id = fuelId?.Trim() ?? "";
        if (!LaunchComplexAtb.AllowedLaunchFuels.Contains(id))
            return $"{fuelId} is not a launch fuel.";
        info.SpaceportFuelId = id;
        if (colony.TryGetDataBlob<LaunchComplexDB>(out var launch))
            foreach (var pad in launch.Pads.Values)
            {
                pad.LaunchFuelId = id;
                pad.PickedFuelId = null;
            }
        return null;
    }

    /// <summary>
    /// Sets the launch fuel of one pad; cargo and the other pads keep theirs. It burns from the colony's store, as every pad does.
    /// Returns why not, or null.
    /// </summary>
    public static string? SetPadFuel(Entity colony, string padId, string fuelId)
    {
        if (!colony.TryGetDataBlob<LaunchComplexDB>(out var launch) || !launch.Pads.TryGetValue(padId ?? "", out var pad))
            return "No such launch pad.";
        string id = fuelId?.Trim() ?? "";
        if (!LaunchComplexAtb.AllowedLaunchFuels.Contains(id))
            return $"{fuelId} is not a launch fuel.";
        pad.PickedFuelId = id;
        return null;
    }

    /// <summary>The exhaust velocity (m/s) of <paramref name="fuelId"/>: its material's ExhaustVelocity formula, else the basemod value.</summary>
    public static double ExhaustVelocity_mps(Entity colony, string fuelId)
    {
        if (colony.IsValid && colony.FactionOwnerID >= 0 && colony.Manager?.Game?.Factions.TryGetValue(colony.FactionOwnerID, out var faction) == true
            && faction.TryGetDataBlob<FactionInfoDB>(out var factionInfo)
            && (factionInfo.Data.CargoGoods.GetAny(fuelId) ?? factionInfo.Data.LockedCargoGoods.GetAny(fuelId)) is ProcessedMaterial { Formulas: { } formulas }
            && formulas.TryGetValue("ExhaustVelocity", out var formula))
        {
            double ve = Convert.ToDouble(new Expression(formula).Evaluate());
            if (ve > 0)
                return ve;
        }
        return BaseExhaustVelocity.TryGetValue(fuelId, out var baseVe) ? baseVe : BaseExhaustVelocity[CoreIds.Rp1];
    }

    /// <summary>
    /// Launch fuel (kg) to put a ship of <paramref name="mass_kg"/> from the colony's ground into a circular orbit at
    /// <paramref name="targetRadius_m"/> round <paramref name="planet"/> (low orbit when 0 or below it), burning <paramref name="fuelId"/>.
    /// </summary>
    public static double ShipLaunchFuel_kg(Entity colony, Entity planet, double mass_kg, double targetRadius_m, string fuelId)
    {
        if (!planet.TryGetDataBlob<MassVolumeDB>(out var mv)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double low = OrbitMath.LowOrbitRadius(mv.RadiusInM);
        double r = targetRadius_m > low ? targetRadius_m : low;
        double sgp = GeneralMath.StandardGravitationalParameter(mv.MassDry);
        var hohmann = OrbitalMath.Hohmann(sgp, mv.RadiusInM, r);
        double dv = SurfaceLaunch.LaunchDv_mps(planet) + hohmann[0].deltaV.Length() + hohmann[1].deltaV.Length();
        return mass_kg * FuelPerKg(dv, ExhaustVelocity_mps(colony, fuelId));
    }

    /// <summary>
    /// The launch fuel (kg) the colony may burn: all it holds of a plain propellant, only what is above the power plants' runway
    /// reserve of a plant fuel. 0 when it holds none.
    /// </summary>
    public static double Available_kg(Entity colony, string fuelId)
    {
        if (!colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        return LaunchComplexProcessor.LaunchFuelAvailable(colony, storage, fuelId).Mass;
    }

    /// <summary>Burns up to <paramref name="kg"/> of the colony's <paramref name="fuelId"/> (no more than it may burn). Returns the kg burned.</summary>
    public static double Burn(Entity colony, string fuelId, double kg)
    {
        if (kg <= 0 || !colony.TryGetDataBlob<CargoStorageDB>(out var storage))
            return 0;
        var (fuel, available) = LaunchComplexProcessor.LaunchFuelAvailable(colony, storage, fuelId);
        if (fuel == null)
            return 0;
        double burn = Math.Min(kg, available);
        if (burn > 0)
            CargoTransferProcessor.AddRemoveCargoMass(colony, fuel, -burn);
        return burn;
    }

    /// <summary>
    /// True when <paramref name="self"/> is the colony on the ground of <paramref name="leg"/> and moves cargo with its own transfer
    /// bays (a Spaceport or a Prefab Spaceport), so its share of the transfer burns launch fuel.
    /// </summary>
    public static bool Burns(Entity? self, CargoStorageDB store, SurfaceLaunch.Leg leg)
        => self != null && leg.Surface != null && self == leg.Surface && store.TransferBays != null && !double.IsInfinity(leg.Dv_mps);
}
