using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.JumpPoints;
using Pulsar4X.Movement;
using Pulsar4X.People;
using Pulsar4X.Salvage;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Weapons;

namespace Pulsar4X.GeoSurveys;

/// <summary>What a fleet has to survey a system with, by what each ship carries (docs/plans/fleet-survey-escort-doctrine.md).</summary>
public sealed class SurveyForce
{
    public readonly List<Entity> Surveyors = new();
    /// <summary>Armed ships with no survey scanner, the flagship last: it is the last to be sent off as an escort.</summary>
    public readonly List<Entity> Warships = new();
    /// <summary>Everything else: tankers, colliers, freighters. They hold at the rally point.</summary>
    public readonly List<Entity> Support = new();
}

/// <summary>The rules a system survey uses to sort its ships and share out its warships.</summary>
public static class SurveyDoctrine
{
    /// <summary>A surveyor whose unmet demand is below this gets no (further) escort.</summary>
    public const double EscortThreshold = 0.5;

    /// <summary>A cautious officer wants this much more escort, a bold one this much less.</summary>
    public const double CautiousEscort = 1.5;
    public const double BoldEscort = 0.5;

    /// <summary>A body with a hostile contact this near waits, unless the officer is bold.</summary>
    public const double KeepClear_m = 1e10;

    /// <summary>Command quality at which an officer sends warships ahead to look a body over before an exposed surveyor goes.</summary>
    public const float SweepCommandQuality = 1.25f;
    /// <summary>Nav quality at which a sweep passes several bodies in one run, warping on from each pass.</summary>
    public const float ChainNavQuality = 1.25f;
    public const int ChainLength = 4;

    /// <summary>A ship that lit one of ours up this lately counts as a contact, seen or not.</summary>
    public static readonly TimeSpan PaintedMemory = TimeSpan.FromHours(6);

    /// <summary>The Flag Officer who runs the fleet, else its flagship's captain. Null when there is neither.</summary>
    public static CommanderDB? OfficerOf(Entity fleet)
    {
        if (CommandGate.FlagHolderOf(fleet, out _) is { } holder && CommandGate.TryGetFlagOfficer(holder, out _, out var officer))
            return officer;
        return CommanderSkills.TryGetCommander(fleet, out _, out var captain) ? captain : null;
    }

    /// <summary>How much of a surveyor's <see cref="EscortDemand(Entity)"/> this officer wants met.</summary>
    public static double EscortFactor(OfficerDoctrine doctrine)
        => doctrine.Cautious ? CautiousEscort : doctrine.Bold ? BoldEscort : 1;

    /// <summary>How many warships <see cref="ShareEscorts"/> gives this demand when there are enough of them.</summary>
    public static int WarshipsFor(double demand) => (int)Math.Floor(demand - EscortThreshold) + 1;

    /// <summary>
    /// The hostile ships the faction sees in the unit's system now, and the ones painting it or a ship below it, in id order.
    /// No stance is hostile.
    /// </summary>
    public static List<Entity> HostileContacts(Entity unit, DateTime now)
    {
        var manager = unit.Manager!;
        var seen = new HashSet<int>(manager.GetSensorContacts(unit.FactionOwnerID).GetAllContactIds());
        foreach (var ship in FleetChildDuty.Descendants(unit).Append(unit))
        {
            if (ship.TryGetDataBlob<EmconDB>(out var emcon) && emcon.LastPaintedBy >= 0 && now - emcon.LastPaintedAt <= PaintedMemory)
                seen.Add(emcon.LastPaintedBy);
        }
        var hostile = new List<Entity>();
        foreach (int id in seen)
        {
            if (manager.TryGetEntityById(id, out var ship) && ship.FactionOwnerID != Game.NeutralFactionId
                && MissileTargeting.IsHostileShip(manager.Game, unit.FactionOwnerID, ship) && !Wrecks.IsWreck(ship) && ship.HasDataBlob<PositionDB>())
                hostile.Add(ship);
        }
        return hostile.OrderBy(ship => ship.Id).ToList();
    }

    public static bool IsNear(Entity place, List<Entity> contacts, double within_m)
    {
        if (!place.TryGetDataBlob<PositionDB>(out var there)) throw new KeyNotFoundException(nameof(PositionDB));
        return contacts.Exists(ship => ship.TryGetDataBlob<PositionDB>(out var here) && here.GetDistanceTo_m(there) <= within_m);
    }

    /// <summary>The ships below <paramref name="fleet"/>, sub-fleets included, that can move, follow it, and are in its system.</summary>
    public static SurveyForce Sort(Entity fleet, Goal goal)
    {
        var force = new SurveyForce();
        foreach (var ship in FleetChildDuty.Descendants(fleet))
        {
            if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || ship.Manager != fleet.Manager || Wrecks.IsWreck(ship)
                || !MovePlanner.CanMove(ship, out _) || !CommandGate.FollowsFleet(ship, fleet))
                continue;

            if (ship.HasDataBlob<GeoSurveyAbilityDB>() || ship.HasDataBlob<JPSurveyAbilityDB>())
            {
                // Its scanner failed it under this order: it is no surveyor now.
                if (ship.TryGetDataBlob<GoalsDB>(out var held) && held.ActiveGoal is { Status: GoalStatus.Failed, FailCause: FailCause.Unit } failed
                    && failed.ParentGoalId == goal.Id)
                    continue;
                force.Surveyors.Add(ship);
            }
            else if (!info.Tanker && !info.Collier && !info.SupplyShip && Guns(ship) > 0)
                force.Warships.Add(ship);
            else
                force.Support.Add(ship);
        }

        if (CommandGate.FlagshipOf(fleet) is { } flagship && force.Warships.Remove(flagship))
            force.Warships.Add(flagship);
        return force;
    }

    /// <summary>Working weapons, point defence mounts left out. A ship that is firing has at least one.</summary>
    public static int Guns(Entity ship)
    {
        int guns = 0;
        if (ship.TryGetDataBlob<ComponentInstancesDB>(out var parts) && parts.TryGetComponentsByAttribute<GenericWeaponAtb>(out var weapons))
            guns = weapons.Count(w => w.IsWorking && !w.Design.HasAttribute<PointDefenceAtb>());
        if (ship.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing))
            guns = Math.Max(guns, Math.Max(1, firing.WpnIDs.Length));
        return guns;
    }

    public static double EscortDemand(Entity surveyor)
    {
        if (!surveyor.TryGetDataBlob<ShipInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ShipInfoDB));
        return EscortDemand(Guns(surveyor), surveyor.HasDataBlob<PointDefenceDB>(), info.Design is { IsUnarmoured: false });
    }

    /// <summary>
    /// How much escort a surveyor wants, in warships. Unarmed: 1.5, or 1 with armour. One weapon, or point defence only:
    /// 1, or 0.5 with armour. A survey cruiser with more than that: 0.25, or 0 with armour.
    /// </summary>
    public static double EscortDemand(int guns, bool pointDefence, bool armoured)
    {
        if (guns >= 2)
            return armoured ? 0 : 0.25;
        if (guns == 1 || pointDefence)
            return armoured ? 0.5 : 1;
        return armoured ? 1 : 1.5;
    }

    /// <summary>
    /// Shares the free warships out one at a time, each to the surveyor with the most unmet demand, until none is left or
    /// nobody's unmet demand reaches <see cref="EscortThreshold"/>. Ties go to the lower ship id. <paramref name="demand"/>
    /// is what is still unmet, by surveyor, and is counted down.
    /// </summary>
    public static List<(Entity Warship, Entity Ward)> ShareEscorts(Dictionary<Entity, double> demand, List<Entity> warships, Func<Entity, Entity, bool> avoids)
    {
        var shared = new List<(Entity, Entity)>();
        foreach (var warship in warships)
        {
            Entity? ward = demand.Where(d => d.Value >= EscortThreshold && !avoids(warship, d.Key))
                .OrderByDescending(d => d.Value).ThenBy(d => d.Key.Id).Select(d => d.Key).FirstOrDefault();
            if (ward == null)
                continue;
            demand[ward] -= 1;
            shared.Add((warship, ward));
        }
        return shared;
    }
}
