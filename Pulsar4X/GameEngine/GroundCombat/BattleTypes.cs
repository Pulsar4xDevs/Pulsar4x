using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;

namespace Pulsar4X.GroundCombat;

/// <summary>How two armies were when they met, before the battle changes anything about them. The type of the battle hangs on this alone.</summary>
/// <param name="Landing">One of them is being put ashore against the other.</param>
/// <param name="NearColony">There is a colony so near that they fight for it.</param>
/// <param name="BySea">One of them is a flotilla, or has a crossing of the sea in hand.</param>
/// <param name="DugIn">One of them stood there on the defence, and has had the time to dig in.</param>
/// <param name="Caught">The side that was on its way out, or was overtaken from behind; null when neither was.</param>
public sealed record BattleStart(bool Landing, bool NearColony, bool BySea, bool DugIn, int? Caught);

/// <param name="Goal">What it is about, for the player.</param>
/// <param name="HasObjective">There is a place on the field that both want.</param>
/// <param name="Fits">Whether a battle that starts like this can be one of these.</param>
public sealed record BattleKind(GroundBattleType Type, string Name, string Goal, bool HasObjective, Func<BattleStart, bool> Fits);

/// <summary>The types of battle, and which one a meeting becomes. A new type is one more entry in <see cref="All"/>, and what <see cref="GroundBattle"/> does for it.</summary>
public static class BattleTypes
{
    /// <summary>In the order in which they are asked: the first that fits is taken.</summary>
    public static readonly IReadOnlyList<BattleKind> All = new BattleKind[]
    {
        new(GroundBattleType.Objective, "Battle for an objective", "Both sides want the ground marked on the map. Take it, or hold it against the enemy.", true,
            s => s.Landing || s.NearColony || s.BySea || s.DugIn),
        new(GroundBattleType.Pursuit, "Pursuit", "An army has been caught on its way. It starts in the middle, and can run for the far edge or turn and fight. The pursuer starts at the edge behind it.", false,
            s => s.Caught != null),
        new(GroundBattleType.SearchAndDestroy, "Search and destroy", "There is no ground to take. Whoever attacks sweeps the field for the enemy; the other side can wait in cover, or leave.", false,
            _ => true),
    };

    public static BattleKind Of(BattleStart start) => All.First(k => k.Fits(start));
    public static BattleKind Of(GroundBattleType type) => All.First(k => k.Type == type);

    /// <summary>
    /// Whether an army of the AI that was caught turns and fights, and why. It does when it is strong enough for that; it asks for less when it could not get away anyway, and for more
    /// when its soldiers are in no state to fight.
    /// </summary>
    /// <param name="odds">Its strength over that of the pursuers.</param>
    /// <param name="pursuerSpeed">How fast the fastest of the pursuers are, over its own speed.</param>
    /// <param name="ammo">The share of its ammunition that it has left.</param>
    internal static (bool Fights, string Why) FightOrRun(double odds, double pursuerSpeed, double morale, double ammo, bool hungry, GroundBattleTypeRulesBlueprint rules)
    {
        if (ammo < rules.LeastAmmoToFight)
            return (false, "it has hardly any ammunition left");
        bool slower = pursuerSpeed >= rules.FasterBy;
        string? worn = morale < rules.WornBelowMorale ? "its morale is low" : hungry ? "it is hungry" : ammo < rules.ShortOfAmmoBelow ? "it is short of ammunition" : null;
        double needed = rules.TurnsAtStrength - (slower ? rules.LessWhenSlower : 0) + (worn != null ? rules.MoreWhenWorn : 0);
        return odds >= needed ? (true, slower && odds < rules.TurnsAtStrength ? "it cannot outrun the enemy" : "it is strong enough")
            : (false, worn != null && odds >= needed - rules.MoreWhenWorn ? worn : "the enemy is too strong");
    }
}
