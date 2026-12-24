using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.Industry;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.Orbits;
using Pulsar4X.Storage;

namespace Pulsar4X.Ships;

/// <summary>
/// Stations (docs/plans/stations.md): a ship design saved with <see cref="ShipDesign.Station"/> set. A station is a ship entity with no
/// thrust that keeps the orbit it was released into. Its orbital facilities (the Zero-G Module, the Orbital Drydock) and the
/// sectors' workshops (<see cref="IsWorkshop"/>) are production lines in orbit, run by its own crew, power and stores, and its yard
/// releases hulls straight into its orbit.
/// </summary>
public static class Stations
{
    /// <summary>The trusses, joints and docking spine every station has, kg.</summary>
    public const double BaseStructure_kg = 20_000;

    /// <summary>Structure for each kg of parts, on top of <see cref="BaseStructure_kg"/>.</summary>
    public const double StructureShare = 0.5;

    /// <summary>What the structure is built of.</summary>
    public const string StructureMaterialId = "structural-steel";

    public const string CannotMove = "A station cannot move.";

    public static bool IsStation(Entity? entity)
        => entity != null && entity.TryGetDataBlob<ShipInfoDB>(out var info) && info.Design is { Station: true };

    public static double StructureKg(IEnumerable<(ComponentDesign design, int count)> components)
        => BaseStructure_kg + StructureShare * components.Sum(c => (double)c.design.MassPerUnit * c.count);

    /// <summary>The heaviest hull the part's slip holds, kg; 0 for a part with no slip.</summary>
    public static double SlipKg(ComponentDesign design)
        => design.TryGetAttribute<IndustryAtb>(out var line) && double.IsFinite(line.MaxVolume) ? line.MaxVolume : 0;

    /// <summary>True for a part that moves a ship: thrusters, warp drives and jump drives. The designer leaves them out for a station.</summary>
    public static bool IsPropulsion(ComponentDesign design)
        => design.HasAttribute<NewtonionThrustAtb>() || design.HasAttribute<WarpDriveAtb>() || design.HasAttribute<JumpDriveAtb>();

    /// <summary>The sectors whose workshops a station can carry. Building sites and munitions stay on the ground.</summary>
    static readonly string[] WorkshopSectors = { Sectors.Smelting, Sectors.Electronics, Sectors.Precision, Sectors.Chemical, Sectors.Bio };

    /// <summary>
    /// True for a sector's workshop (Smelter and Foundry, Electronics Fab, Precision Works, Chemical and Propellant Plant, Bio-lab): on
    /// a station its line is a zero-G one that keeps its sector. Hydroponics is a farm, whose food feeds a colony only, so it is not one.
    /// </summary>
    public static bool IsWorkshop(ComponentDesign design)
        => design.TryGetAttribute<SectorAtb>(out var sector) && WorkshopSectors.Contains(sector.Sector)
           && design.TryGetAttribute<IndustryAtb>(out var line)
           && (line.IndustryPoints.ContainsKey("refining") || line.IndustryPoints.ContainsKey("manufacturing"));

    /// <summary>True for a colony facility a station can carry: an orbital one, or a sector's workshop.</summary>
    public static bool IsStationFacility(ComponentDesign design) => design.HasAttribute<OrbitalAtb>() || IsWorkshop(design);

    /// <summary>True for a facility whose line on a station is a zero-G one (<see cref="Sectors.IsZeroGLine"/>): any but a drydock.</summary>
    public static bool IsZeroGFacility(ComponentDesign design) => IsStationFacility(design) && SlipKg(design) == 0;

    /// <summary>
    /// Why the part cannot go on a ship design, or null. An orbital facility and a sector's workshop go on a station only, and no other
    /// colony-only facility leaves the ground.
    /// </summary>
    public static string? MountRefusal(ComponentDesign design, bool station)
    {
        if (!LocalConstructionJob.IsSiteOnly(design))
            return null;
        if (!IsStationFacility(design))
            return $"{design.Name} stands on a colony's ground.";
        return station ? null : $"{design.Name} goes on a station, not on a ship.";
    }

    /// <summary>What a station design still needs beyond the rules for every ship design (power and a battery), one line each.</summary>
    public static List<string> Problems(IReadOnlyCollection<(ComponentDesign design, int count)> components)
    {
        var problems = new List<string>();
        var parts = components.Where(c => c.count > 0).ToList();
        if (!parts.Any(c => c.design.HasAttribute<IndustryAtb>()))
            return problems;
        if (!ShipCrew.NeedsCaptain(parts))
            problems.Add("Its industry needs a crew, and a crew needs a bridge.");
        if (!parts.Any(c => c.design.HasAttribute<CargoStorageAtb>()))
            problems.Add("Its industry needs a cargo hold to work from.");
        return problems;
    }

    /// <summary>True for an order that would take its ship somewhere.</summary>
    public static bool IsMovement(EntityAction action)
        => action is NewtonThrustAction or NewtonSimpleAction or ThrustToTargetCmd or Thrust90ToTargetCmd
            or LowThrustTransferAction or SoiTransferAction or CirculariseAction or ChangeOrbitalAltitudeAction or MatchOrbitAction
            or ShedSpeedAction or WarpMoveAction or WarpFleetTowardsTargetOrder or MoveToNearestAction or JumpOrder or ShipJumpAction;

    /// <summary>
    /// Puts the hulls finished in the station's own yard into its orbit: no pad, no tonnage and no launch fuel, as they are up
    /// already. Their crew come from the faction's colony on the body below, if there is one.
    /// </summary>
    public static void ReleaseHulls(Entity station)
    {
        if (!IsStation(station) || !station.TryGetDataBlob<IndustryAbilityDB>(out var industry)
            || FactionSpending.IsBlocked(station)
            || !station.TryGetDataBlob<OrbitDB>(out var orbit) || orbit.Parent is not { IsValid: true } body)
            return;
        var faction = station.GetFactionOwner;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return;
        foreach (var line in industry.ProductionLines.Values)
        {
            foreach (var hull in line.Hulls.ToArray())
            {
                if (!info.IndustryDesigns.TryGetValue(hull.DesignId, out var built) || built is not ShipDesign design)
                    continue;
                var ship = ShipFactory.CreateShip(design, faction, orbit.GetElements(), body, hull.Name);
                line.Hulls.Remove(hull);
                ShipCrew.BoardAtLaunch(ship, ColonyBelow(station), station.StarSysDateTime);
                if (ship.HasDataBlob<EnergyGenAbilityDB>())
                    EnergyGenProcessor.EnergyGen(ship, ship.Manager.ManagerSubpulses.NextSafeInterruptTime);
                if (faction.TryGetDataBlob<FleetDB>(out var fleet))
                    fleet.AddChild(ship);
            }
        }
    }

    /// <summary>The station owner's colony on the body it orbits, the largest first; null with none.</summary>
    public static Entity? ColonyBelow(Entity station)
        => station.TryGetDataBlob<PositionDB>(out var position) && position.Parent is { } body
            ? station.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>()
                .Where(c => c.FactionOwnerID == station.FactionOwnerID && SurfaceLaunch.SurfaceBodyOf(c) == body)
                .OrderByDescending(Workforce.PopulationOf).ThenBy(c => c.Id).FirstOrDefault()
            : null;
}
