using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// What a class of ground units cannot do without, and of what it has only one: the unit designer adds a part by itself when nothing else would do, and
/// lists no others beside the one there is. Whether a design is right is up to the engine. See docs/design/ground-kit-templates.md, "Parts that a class needs".
/// </summary>
internal static class GroundPartRules
{
    /// <summary>A kind of part that a design needs.</summary>
    /// <param name="Serves">Whether a part is of that kind.</param>
    /// <param name="Met">It has one.</param>
    public sealed record Need(string Name, Predicate<GroundComponentView> Serves, bool Met);

    /// <summary>What a unit needs by its class, and by the parts that it has.</summary>
    /// <param name="unit">As <see cref="GroundUnitDesigner.KindOf(GroundDesignView)"/> says it.</param>
    public static IReadOnlyList<Need> Needs(string unit, IReadOnlyCollection<GroundComponentView> parts)
    {
        var needs = new List<Need>();
        void Add(string name, Predicate<GroundComponentView> serves) => needs.Add(new(name, serves, parts.Any(p => serves(p))));
        // An engine of the wrong kind is there to be swapped, and not for another beside it.
        void AddEngine(params GroundDrive[] drives) => needs.Add(new("engine", c => c.Kind == GroundPartKind.Engine && drives.Contains(c.Drive), parts.Any(p => p.Kind == GroundPartKind.Engine)));
        bool Has(params GroundMover[] movers) => parts.Any(p => movers.Contains(p.Mover));
        bool Driven(params GroundDrive[] drives) => parts.Any(p => p.Kind == GroundPartKind.Engine && drives.Contains(p.Drive));

        if (unit is "Soldier" or GroundUnitDesigner.PowerArmour)
        {
            if (unit == GroundUnitDesigner.PowerArmour)
            {
                foreach (var kind in new[] { GroundPartKind.PoweredFrame, GroundPartKind.PowerPack, GroundPartKind.Actuators })
                    Add(kind.ToString(), c => c.Kind == kind);
                if (parts.Any(OnMount))
                    Add("mount", c => c.Kind == GroundPartKind.WeaponMount);
            }
            Add("weapon", c => c.Kind == GroundPartKind.Gun || c.MedicalCare > 0 || c.RepairSkill > 0);
            return needs;
        }
        Add("crew", c => c.Kind == GroundPartKind.Crew);
        // What the engines run on, once there are any.
        void AddFuel()
        {
            if (parts.Any(p => p.NeedsPower))
                Add("power supply", c => c.Kind == GroundPartKind.PowerSupply);
            if (parts.Any(p => p.BurnsFuel))
                Add("fuel tank", c => c.Kind == GroundPartKind.FuelTank && !c.ForOthers);
        }
        if (unit == "Aircraft")
        {
            Add("lift", c => c.Kind == GroundPartKind.Lift);
            if (Has(GroundMover.FanPods))
                AddEngine(GroundDrive.GasTurbine, GroundDrive.Jet, GroundDrive.Turboshaft, GroundDrive.Electric);
            else if (Has(GroundMover.FlappingWings))
                AddEngine(GroundDrive.Electric, GroundDrive.Combustion, GroundDrive.GasTurbine, GroundDrive.Turboshaft);
            else if (Has(GroundMover.Wings))
            {
                AddEngine(GroundDrive.Combustion, GroundDrive.GasTurbine, GroundDrive.Electric, GroundDrive.Jet, GroundDrive.Turboshaft);
                if (Driven(GroundDrive.Combustion, GroundDrive.Electric))
                    Add("propeller", c => c.Mover == GroundMover.Propeller);
                else if (Driven(GroundDrive.Jet, GroundDrive.GasTurbine))
                    Add("propeller or exhaust", c => c.Mover is GroundMover.Propeller or GroundMover.JetExhaust);
                else if (Driven(GroundDrive.Turboshaft))
                    Add("propeller or rotor", c => c.Mover is GroundMover.Propeller or GroundMover.Rotors);
            }
            else if (Has(GroundMover.Rotors))
                AddEngine(GroundDrive.Turboshaft);
            else if (Has(GroundMover.Thrusters))
                AddEngine(GroundDrive.Rocket);
            AddFuel();
            return needs;
        }
        if (Has(GroundMover.Legs, GroundMover.Boat, GroundMover.HoverSkirt, GroundMover.SwimDrive))
            AddEngine(GroundDrive.Combustion, GroundDrive.GasTurbine, GroundDrive.Electric);
        if (parts.Any(p => p.Kind == GroundPartKind.Engine))
            Add("running gear", c => c.Kind == GroundPartKind.RunningGear);
        if (Has(GroundMover.HoverSkirt))
            Add("thrust fans", c => c.Mover == GroundMover.ThrustFans);
        AddFuel();
        return needs;
    }

    static bool OnMount(GroundComponentView c) => c.Kind == GroundPartKind.Gun && !c.ForSoldiers;

    /// <summary>A unit has room for one of these two, and not for both.</summary>
    public static bool Rivals(string unit, GroundComponentView a, GroundComponentView b)
    {
        if (a.Id == b.Id || a.Kind != b.Kind)
            return false;
        return a.Kind switch
        {
            // A person has one in the hands, and power armour one on a mount beside it; a vehicle one main gun and one machine gun. An aircraft has several.
            GroundPartKind.Gun => unit switch { "Aircraft" => false, "Vehicle" => a.Secondary == b.Secondary, _ => a.ForSoldiers == b.ForSoldiers },
            GroundPartKind.PoweredFrame or GroundPartKind.PowerPack or GroundPartKind.Actuators or GroundPartKind.LifeSupport or GroundPartKind.WeaponMount => true,
            GroundPartKind.PoweredShell => a.Covers.Intersect(b.Covers).Any(),
            _ => false,
        };
    }
}
