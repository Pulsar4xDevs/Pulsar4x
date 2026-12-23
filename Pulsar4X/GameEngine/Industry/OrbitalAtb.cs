using System;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Ships;
using Pulsar4X.Storage;

namespace Pulsar4X.Industry;

/// <summary>
/// A colony facility that hangs in orbit over its colony (industry progression plan v3: the Zero-G Module and the Orbital
/// Drydock). The colony needs a Spaceport to lift it. Its production line is an orbital one
/// (<see cref="IndustryAbilityDB.ProductionLine.Orbital"/>): a hull finished there goes straight to orbit, with no pad and
/// no tonnage limit. Its parts go up in small loads as it is assembled, burning the colony's launch fuel for its mass
/// (<see cref="LiftFuel"/>). It shares the colony's stores, power and crew; a free-standing station is docs/plans/stations.md.
/// </summary>
public class OrbitalAtb : IComponentDesignAttribute
{
    public const string NeedsSpaceport = "An orbital facility needs a Spaceport on the colony to lift it.";

    public OrbitalAtb() { }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance) { }
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance) { }

    /// <summary>Why this design cannot go up over a colony, or null.</summary>
    public static string? InstallRefusal(ComponentDesign design, Entity colony)
        => design.HasAttribute<OrbitalAtb>() && !(colony.TryGetDataBlob<LaunchComplexDB>(out var launch) && launch.Pads.Count > 0)
            ? NeedsSpaceport : null;

    /// <summary>
    /// The launch fuel that lifts the whole of <paramref name="design"/> to low orbit over <paramref name="colony"/>, burning the
    /// colony's chosen launch fuel (<see cref="SpaceportFuel.FuelIdOf"/>). 0 kg for a facility on the ground.
    /// </summary>
    public static (string FuelId, double Kg) LiftFuel(ComponentDesign design, Entity colony)
    {
        string fuelId = SpaceportFuel.FuelIdOf(colony);
        if (!design.HasAttribute<OrbitalAtb>() || !colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.PlanetEntity == null)
            return (fuelId, 0);
        return (fuelId, SpaceportFuel.ShipLaunchFuel_kg(colony, info.PlanetEntity, design.MassPerUnit, 0, fuelId));
    }

    /// <summary>
    /// How many of <paramref name="points"/> installation points of this job the colony has the launch fuel for: each point lifts
    /// its share of the facility. All of them for a facility on the ground.
    /// </summary>
    internal static long PointsFuelled(LocalConstructionJob job, Entity colony, long points)
    {
        var (fuelId, kg) = LiftFuel(job.Design, colony);
        if (kg <= 0 || job.PointCost <= 0)
            return points;
        double perPoint = kg / job.PointCost;
        return Math.Min(points, (long)Math.Floor(SpaceportFuel.Available_kg(colony, fuelId) / perPoint + 1e-6));
    }

    /// <summary>Burns the launch fuel for points just applied (<see cref="PointsFuelled"/> has checked it is there).</summary>
    internal static void BurnLift(LocalConstructionJob job, Entity colony, long points)
    {
        var (fuelId, kg) = LiftFuel(job.Design, colony);
        if (kg > 0 && job.PointCost > 0)
            SpaceportFuel.Burn(colony, fuelId, kg * points / job.PointCost);
    }

    /// <summary>"Not enough RP-1" while the job has parts still to lift and no launch fuel for the next of them, else empty.</summary>
    public static string LiftWait(LocalConstructionJob job, Entity colony)
        => !job.IsComplete && PointsFuelled(job, colony, 1) < 1
            ? LaunchComplexProcessor.NotEnoughOf(LaunchComplexProcessor.FuelName(colony, SpaceportFuel.FuelIdOf(colony))) : "";

    public string AtbName() => "Orbital";

    public string AtbDescription() => "Hangs in orbit over the colony. Needs a Spaceport to lift it, and launch fuel for its mass.";
}
