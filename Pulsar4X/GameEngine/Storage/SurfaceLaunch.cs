using System;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Storage;

/// <summary>
/// Spaceport rework 1219: cargo between a colony on a body's surface and a ship (or anything else) in orbit round that body. The
/// delta-v of such a transfer is the climb from the ground to a circular orbit at the body's radius (<see cref="LaunchDv_mps"/>) plus
/// the Hohmann between that radius and the ship's. Two ends both on the ground, or both in orbit, are as before (a Hohmann only).
/// <list type="bullet">
/// <item>The colony's own transfer parts (a Spaceport, a Prefab Spaceport: ground launchers) work both ways within their range.</item>
/// <item>A ship's shuttles bring cargo down within their range. They lift cargo off the surface only from a body that does not
/// <see cref="NeedsSpaceport"/> (airless and low gravity: Luna, Ceres, asteroids); from Earth, Mars or Mercury only the colony's
/// Spaceport lifts.</item>
/// </list>
/// Drop pods (prefabs, colonists and cargo drop pods 1219: cargo packed in drop pods) have their own way down on top of these
/// (<see cref="DropPods"/>).
/// </summary>
public static class SurfaceLaunch
{
    /// <summary>A body whose climb to orbit takes more than this (m/s) needs a Spaceport on the colony to lift cargo, atmosphere or not.</summary>
    public const double SpaceportNeededAboveDv_mps = 2500;

    /// <summary>Thinner than this (atm) is no atmosphere to aerobrake in, and none to climb through.</summary>
    public const double AtmosphereMin_atm = 0.001;

    /// <summary>
    /// A transfer's delta-v and the surface it touches. <see cref="Surface"/> is the end on the ground (a colony) when exactly one end
    /// is a colony standing on the surface of the shared parent <see cref="Body"/>; else both are null and <see cref="Dv_mps"/> is the plain Hohmann.
    /// </summary>
    public readonly record struct Leg(double Dv_mps, double DeorbitDv_mps, Entity? Surface, Entity? Body, bool Atmosphere, bool NeedsSpaceport);

    /// <summary>The body a colony stands on, or null when <paramref name="entity"/> is not a colony. A station is a ship: never a surface.</summary>
    public static Entity? SurfaceBodyOf(Entity entity)
        => !Pulsar4X.Ships.Stations.IsStation(entity) && entity.TryGetDataBlob<ColonyInfoDB>(out var colony) && colony.PlanetEntity is { IsValid: true } body ? body : null;

    /// <summary>
    /// Ground to a circular orbit at the body's radius, m/s: its circular speed there plus a tenth for gravity losses, plus
    /// 700 m/s x the square root of its surface pressure in atm (drag and the thick-air climb; capped at 10 atm). About 9400 m/s for
    /// Earth, 4550 for the game's Mars (0.87 atm in its data), 1850 for Luna, 400 for Ceres.
    /// </summary>
    public static double LaunchDv_mps(Entity body)
    {
        if (!body.TryGetDataBlob<MassVolumeDB>(out var mv) || mv.RadiusInM <= 0)
            return 0;
        double circular = Math.Sqrt(GeneralMath.StandardGravitationalParameter(mv.MassDry) / mv.RadiusInM);
        return 1.1 * circular + 700 * Math.Min(Math.Sqrt(PressureAtm(body)), 10);
    }

    /// <summary>Surface pressure, atm; 0 with no air.</summary>
    internal static double PressureAtm(Entity body)
        => body.TryGetDataBlob<AtmosphereDB>(out var air) && air.Exists ? Math.Max(0, air.Pressure) : 0;

    /// <summary>True when the body has air enough to aerobrake in (and to climb through).</summary>
    public static bool HasAtmosphere(Entity body) => PressureAtm(body) >= AtmosphereMin_atm;

    /// <summary>True when only a Spaceport on the colony can lift cargo off this body: it has an atmosphere, or the climb is over <see cref="SpaceportNeededAboveDv_mps"/>.</summary>
    public static bool NeedsSpaceport(Entity body) => HasAtmosphere(body) || LaunchDv_mps(body) > SpaceportNeededAboveDv_mps;

    /// <summary>The transfer between <paramref name="a"/> and <paramref name="b"/>; an infinite delta-v when they share no parent.</summary>
    public static Leg LegOf(Entity a, Entity b)
    {
        Entity? soiA = a.GetSOIParentEntity();
        Entity? soiB = b.GetSOIParentEntity();
        if (soiA is null || soiB is null || soiA != soiB || !soiA.TryGetDataBlob<MassVolumeDB>(out var parentMass))
            return new Leg(double.PositiveInfinity, double.PositiveInfinity, null, null, false, false);

        double sgp = GeneralMath.StandardGravitationalParameter(parentMass.MassDry);
        // A hull in tow is where its tug is.
        double rA = RangeFromParent(Pulsar4X.Towing.Tow.TugOf(a) ?? a);
        double rB = RangeFromParent(Pulsar4X.Towing.Tow.TugOf(b) ?? b);
        var hohmann = OrbitalMath.Hohmann(sgp, rA, rB);
        double dv = hohmann[0].deltaV.Length() + hohmann[1].deltaV.Length();

        double radius = parentMass.RadiusInM;
        bool aOnGround = SurfaceBodyOf(a) == soiA && OnSurface(rA, radius);
        bool bOnGround = SurfaceBodyOf(b) == soiA && OnSurface(rB, radius);
        if (aOnGround == bOnGround)
            return new Leg(dv, dv, null, null, false, false);

        var surface = aOnGround ? a : b;
        double rOrbit = aOnGround ? rB : rA, rGround = aOnGround ? rA : rB;
        double deorbit = OrbitalMath.Hohmann(sgp, rOrbit, rGround)[0].deltaV.Length();
        return new Leg(dv + LaunchDv_mps(soiA), deorbit, surface, soiA, HasAtmosphere(soiA), NeedsSpaceport(soiA));
    }

    /// <summary>
    /// Distance from the SOI parent now. A ship on an orbit is read from the orbit itself: its
    /// <see cref="PositionDB"/> only follows the orbit every few minutes, so just after a capture it
    /// still holds the arrival point (an orbit not yet processed is still MoveType None). Read in 3D:
    /// <see cref="MoveMath.GetRelativeFuturePosition"/> is flat and would shorten an inclined orbit's
    /// radius. A colony keeps its turning site, with its height above the equator.
    /// </summary>
    static double RangeFromParent(Entity entity)
    {
        if (entity.TryGetDataBlob<OrbitDB>(out var orbit) && entity.TryGetDataBlob<PositionDB>(out var position)
            && position.MoveType is PositionDB.MoveTypes.Orbit or PositionDB.MoveTypes.None)
            return OrbitMath.GetStateVectors(orbit, entity.StarSysDateTime).pos.Length();
        return MoveMath.GetRelativeState(entity).pos.Length();
    }

    /// <summary>True when <paramref name="r_m"/> from the body's centre is on its surface (within 1%, or 1 km): where a colony stands.</summary>
    static bool OnSurface(double r_m, double radius_m) => radius_m > 0 && Math.Abs(r_m - radius_m) <= Math.Max(1000, 0.01 * radius_m);

    /// <summary>
    /// One end's own rate (kg/s, before crew) for cargo going from <paramref name="from"/> to <paramref name="to"/> across
    /// <paramref name="leg"/>: what the bays of <paramref name="end"/> give at its delta-v (<see cref="CargoStorageDB.RateAt"/>), by the rules in the class summary.
    /// </summary>
    public static double EndRate(Entity end, CargoStorageDB store, Entity from, Entity to, Leg leg)
    {
        if (leg.Surface == null || end == leg.Surface)
            return store.RateAt(leg.Dv_mps);
        if (from == leg.Surface)
            return leg.NeedsSpaceport ? 0 : store.RateAt(leg.Dv_mps);
        return store.RateAt(leg.Dv_mps);
    }

    /// <summary>Both ends' rate (kg/s, before crew) for cargo going from <paramref name="from"/> to <paramref name="to"/>, whether or not a transfer runs.</summary>
    public static double Rate(Entity from, Entity to)
    {
        var leg = LegOf(from, to);
        double rate = 0;
        if (from.TryGetDataBlob<CargoStorageDB>(out var fromStore))
            rate += EndRate(from, fromStore, from, to, leg);
        if (to.TryGetDataBlob<CargoStorageDB>(out var toStore))
            rate += EndRate(to, toStore, from, to, leg);
        return rate;
    }

    /// <summary>
    /// Why no cargo can go from <paramref name="from"/> to <paramref name="to"/> wherever the ship in orbit is: cargo to lift off a
    /// body that <see cref="NeedsSpaceport"/> from a colony with no Spaceport, or unpacked cargo to land on a body with an atmosphere
    /// for a colony with no Spaceport from a ship whose shuttles do not reach. Null otherwise (moving closer may help).
    /// </summary>
    public static string? NoSpaceportReason(Entity from, Entity to, int factionId)
    {
        var leg = LegOf(from, to);
        if (leg.Surface == null || double.IsInfinity(leg.Dv_mps) || Rate(from, to) > 0)
            return null;
        if (leg.Surface.TryGetDataBlob<CargoStorageDB>(out var ground) && ground.TransferBays != null)
            return null;
        string colony = leg.Surface.GetName(factionId);
        if (from == leg.Surface)
            return leg.NeedsSpaceport ? $"Build a Spaceport on {colony} to lift cargo to orbit." : null;
        if (leg.Atmosphere)
            return $"Landing cargo on {colony} needs a Spaceport there. {DropPodHint}";
        return null;
    }

    /// <summary>
    /// Cargo drop pods 1219: true when <paramref name="ship"/> can put unpacked cargo down on <paramref name="colony"/> from a low orbit
    /// over it: the colony has a Spaceport, or it is not on the ground, or the ship's shuttles (or the colony's own) reach the climb
    /// (<see cref="LaunchDv_mps"/>). False means only drop pods can go down there. Used where the ship is not there yet (a haul
    /// captain choosing at load time whether to pack).
    /// </summary>
    public static bool ReceivesUnpacked(Entity ship, Entity colony)
    {
        if (SurfaceBodyOf(colony) is not { } body || colony.GetSOIParentEntity() != body
            || !body.TryGetDataBlob<MassVolumeDB>(out var mass) || !OnSurface(MoveMath.GetRelativeState(colony).pos.Length(), mass.RadiusInM))
            return true;
        if (colony.TryGetDataBlob<CargoStorageDB>(out var ground) && ground.TransferBays != null)
            return true;
        double dv = LaunchDv_mps(body);
        return (ship.TryGetDataBlob<CargoStorageDB>(out var hold) && hold.RateAt(dv) > 0) || (ground != null && ground.RateAt(dv) > 0);
    }

    /// <summary>
    /// Cargo drop pods 1219: the actionable hint shown wherever unpacked cargo is refused a way down onto a colony with no Spaceport.
    /// </summary>
    public const string DropPodHint = "Drop a Prefab Spaceport first, or load cargo packed in drop pods (tick \"Pack in drop pods\" when loading).";

    /// <summary>
    /// Why no cargo can go from <paramref name="from"/> to <paramref name="to"/> when one of them is a colony on the ground, or null
    /// when it can (or the two are not a ground and orbit pair). Names are as <paramref name="factionId"/> knows them.
    /// </summary>
    public static string? BlockedReason(Entity from, Entity to, int factionId)
    {
        var leg = LegOf(from, to);
        if (leg.Surface == null || double.IsInfinity(leg.Dv_mps) || Rate(from, to) > 0)
            return null;
        string colony = leg.Surface.GetName(factionId);
        string needs = leg.Dv_mps.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        bool hasPort = leg.Surface.TryGetDataBlob<CargoStorageDB>(out var ground) && ground.TransferBays != null;
        if (from == leg.Surface)
        {
            if (hasPort)
                return $"The Spaceport on {colony} cannot reach that orbit: it takes {needs} m/s from the ground, the Spaceport reaches {ground!.TransferRangeDv_mps:0} m/s.";
            return leg.NeedsSpaceport
                ? $"Build a Spaceport on {colony} to lift cargo to orbit ({needs} m/s from the ground)."
                : $"Out of shuttle range: lifting cargo off {colony} takes {needs} m/s; longer-range shuttles or a Spaceport on {colony} can.";
        }
        if (leg.Atmosphere)
            return $"Landing cargo on {colony} takes {needs} m/s, out of shuttle reach. {DropPodHint}";
        if (LaunchDv_mps(leg.Body!) <= DropPods.MaxRetroLandingDv_mps)
            return $"Out of shuttle range: landing cargo on {colony} takes {needs} m/s; longer-range shuttles can. Or: {DropPodHint}";
        return $"Out of shuttle range: landing cargo on {colony} takes {needs} m/s; longer-range shuttles or a Spaceport on {colony} can.";
    }
}
