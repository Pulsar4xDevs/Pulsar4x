using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>What a member of a group has lost. None (0) is a hit without effect.</summary>
[Flags]
public enum GroundCondition
{
    NoEffect = 0,
    WeaponOut = 1,
    MobilityOut = 2,
    /// <summary>A person: wounded. A vehicle: one of the crew is.</summary>
    CrewHurt = 4,
    /// <summary>A person: dead or incapacitated. A vehicle: nobody left to fight it, or destroyed.</summary>
    Out = 8,
    /// <summary>A vehicle's ammunition went off and wrecked it. Always with <see cref="Out"/>.</summary>
    Catastrophic = 16,
    /// <summary>
    /// A person who was alive when the fighting stopped and was carried off hurt: one of those who may come back (<see cref="GroundBattle.TakeHome(BattleArmy, ClashRunner)"/>).
    /// Always with <see cref="Out"/>. The dead have wounds as well, so nothing else tells the two apart. No hit gives it.
    /// </summary>
    CarriedOff = 32,
    /// <summary>
    /// With <see cref="Out"/>: out of this clash like any other, but not lost. A medic kept the person alive, or mechanics can put the vehicle
    /// right. Only a clash sets it, never a hit by itself, and only what comes after the clash takes it away (<see cref="GroundCare"/>).
    /// </summary>
    Stabilised = 64,
    /// <summary>A vehicle: one of its fuel tanks was holed, and what was in it ran out. When it was the only one the vehicle cannot move either, and so it is when a second one is holed.</summary>
    TankOut = 128,
    /// <summary>A vehicle with several sets of tracks: one track was shot off, and it goes on, slower, on those it has left. With none left on one side it cannot move either, and so it is when it loses a second one.</summary>
    TrackOut = 256,
    /// <summary>A harvester: its head, which has no armour, is wrecked. It harvests nothing until that is repaired (<see cref="SpiceHarvesting"/>).</summary>
    HarvesterOut = 512,
    /// <summary>A harvester: its spice processor is wrecked. Until that is repaired it delivers only what raw sand gives (<see cref="SpiceHarvesting"/>).</summary>
    ProcessorOut = 1024,
}

/// <summary>Turns an engine's part damage into conditions. The engine says how hurt each part is; what that means is decided here only.</summary>
public static class GroundConditions
{
    /// <summary>What mechanics can put right on a vehicle that is not out.</summary>
    public const GroundCondition Repairable = GroundCondition.WeaponOut | GroundCondition.MobilityOut | GroundCondition.TankOut | GroundCondition.TrackOut | GroundCondition.HarvesterOut | GroundCondition.ProcessorOut;

    /// <summary>Dead or destroyed: out, and nobody has saved it.</summary>
    public static bool IsLost(GroundCondition c) => (c & (GroundCondition.Out | GroundCondition.Stabilised)) == GroundCondition.Out;

    /// <summary>How many different sets of flags a hit can have: a row counts its shots by the flags' value, in an array of this length or up to <see cref="WithoutTanks"/> when no tank, no track of several sets and neither head nor processor of a harvester was lost.</summary>
    public const int Combinations = 2048;

    /// <summary>The same for hits that hole no tank, shoot off no track of several sets and wreck neither head nor processor of a harvester.</summary>
    public const int WithoutTanks = 32;

    /// <param name="woundShare">Of the round (<see cref="GroundRoundBlueprint.WoundShare"/>). It counts for people only.</param>
    public static GroundCondition Classify(GroundTarget target, IReadOnlyList<ComponentDamage> damage, GroundCombatRulesBlueprint rules, double woundShare = 1)
    {
        double wounds = target.IsPerson ? woundShare : 1;
        var lostShare = damage.Where(d => target.Roles.ContainsKey(d.SlotId)).ToDictionary(d => d.SlotId, d => (target.Roles[d.SlotId] == GroundPartRole.Power ? 1 : wounds) * (d.Destroyed ? 1.0 : 1.0 - d.NewHealth));
        if (lostShare.Count == 0)
            return GroundCondition.NoEffect;
        bool Lost(string slot, GroundPartRole role) => lostShare.TryGetValue(slot, out double share) && share >= rules.LostAtDamage[role is GroundPartRole.Power or GroundPartRole.Track ? GroundPartRole.Mobility : role is GroundPartRole.Harvester or GroundPartRole.Processor ? GroundPartRole.Weapon : role];
        bool AnyLost(GroundPartRole role) => target.Roles.Any(r => r.Value == role && Lost(r.Key, role));
        bool Hurt(string slot) => lostShare.TryGetValue(slot, out double share) && share >= rules.HurtAtDamage;

        var result = GroundCondition.NoEffect;
        if (AnyLost(GroundPartRole.Weapon) || AnyLost(GroundPartRole.WeaponArm))
            result |= GroundCondition.WeaponOut;
        if (AnyLost(GroundPartRole.Mobility) || AnyLost(GroundPartRole.Power))
            result |= GroundCondition.MobilityOut;
        if (AnyLost(GroundPartRole.Track))
            // The left and the right tracks have odd and even numbers in turn.
            result |= GroundCondition.TrackOut | (target.Roles.Where(r => r.Value == GroundPartRole.Track).GroupBy(r => (r.Key[^1] - '0') % 2).Any(side => side.All(r => Lost(r.Key, GroundPartRole.Track))) ? GroundCondition.MobilityOut : 0);
        if (AnyLost(GroundPartRole.Harvester))
            result |= GroundCondition.HarvesterOut;
        if (AnyLost(GroundPartRole.Processor))
            result |= GroundCondition.ProcessorOut;
        if (AnyLost(GroundPartRole.Fuel))
            result |= GroundCondition.TankOut | (target.Roles.Where(r => r.Value == GroundPartRole.Fuel).All(r => Lost(r.Key, GroundPartRole.Fuel)) ? GroundCondition.MobilityOut : 0);
        if (target.IsPerson)
        {
            if (target.Roles.Any(r => r.Value != GroundPartRole.Power && Hurt(r.Key)))
                result |= GroundCondition.CrewHurt;
            if (AnyLost(GroundPartRole.Vital))
                result |= GroundCondition.Out;
            return result;
        }

        var crew = target.Roles.Where(r => r.Value == GroundPartRole.Crew).Select(r => r.Key).ToList();
        if (crew.Any(Hurt))
            result |= GroundCondition.CrewHurt;
        if (crew.Count > 0 && crew.All(slot => Lost(slot, GroundPartRole.Crew)))
            result |= GroundCondition.Out;
        var others = target.Roles.Where(r => r.Value is not (GroundPartRole.Ammunition or GroundPartRole.Minor or GroundPartRole.Fuel or GroundPartRole.Harvester or GroundPartRole.Processor)).Select(r => r.Key).ToList();
        if (AnyLost(GroundPartRole.Ammunition)
            && others.Count(slot => lostShare.TryGetValue(slot, out double share) && share >= 1) >= rules.CatastrophicAtShare * others.Count)
            result |= GroundCondition.Out | GroundCondition.Catastrophic;
        return result;
    }

    /// <summary>A second hit on a member already in <paramref name="before"/>: both sets of flags, hurt twice is out, and with two tanks holed or two tracks gone it cannot move.</summary>
    public static GroundCondition Add(GroundCondition before, GroundCondition hit)
    {
        var both = before | hit;
        if ((before & hit & (GroundCondition.TankOut | GroundCondition.TrackOut)) != 0)
            both |= GroundCondition.MobilityOut;
        return (before & hit & GroundCondition.CrewHurt) != 0 ? both | GroundCondition.Out : both;
    }
}
