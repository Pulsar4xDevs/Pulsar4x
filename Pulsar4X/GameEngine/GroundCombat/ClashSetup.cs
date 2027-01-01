using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

public enum GroupAction
{
    Hold,
    Advance,
    /// <summary>On the march round the enemy's side.</summary>
    Flank,
    DigIn,
    Withdraw,
    /// <summary>A truck beside a group that is short of ammunition, handing it over. In older battles also one on its way there.</summary>
    Resupply,
    /// <summary>Running from the fight, back turned, not firing.</summary>
    Rout,
    /// <summary>Short of ammunition, on its way back to a truck or beside it. It means to return.</summary>
    FetchSupplies,
    /// <summary>Without guns, in its place behind the line.</summary>
    HoldBack,
    /// <summary>Without guns, going back out of the enemy's reach or behind a line that has shifted.</summary>
    FallBack,
    /// <summary>Without guns, following the line at a distance.</summary>
    MoveUp,
    /// <summary>Short of ammunition, on its way to a truck that is not behind it, as artillery in the rear does. It means to return.</summary>
    GoToSupplies,
    /// <summary>A support vehicle that is running low, on its way to one of the next level up to be refilled. It means to return.</summary>
    Refill,
    /// <summary>On the sand with wormsign in sight, on its way to ground that no worm can get to.</summary>
    SeekRock,
}

/// <summary>The state a group's morale has brought it to.</summary>
public enum GroupMood
{
    Steady,
    /// <summary>Fires less, and does not go forward.</summary>
    Shaken,
    /// <summary>Runs. It can rally when nobody has shot at it for some beats.</summary>
    Routing,
    /// <summary>It never comes back to this clash. A night in the rear can bring it back to the battle, unless its losses shattered it.</summary>
    Broken,
}

/// <summary>Where a group is in its contact drill (<see cref="GroundDrillRulesBlueprint"/>).</summary>
public enum GroupDrill
{
    /// <summary>Not in contact, or a group that has no part in it.</summary>
    None,
    /// <summary>It fires to suppress the enemy, at a higher rate at first. An attacker halts for it.</summary>
    Firefight,
    /// <summary>It goes on in dashes.</summary>
    Assault,
    /// <summary>It goes back some way, out of a firefight that it was losing.</summary>
    BreakOff,
    /// <summary>The contact is over: it sorts out ammunition and casualties.</summary>
    Reorganise,
}

/// <summary>How many members of one design are in one condition.</summary>
public readonly record struct GroupMembers(string DesignId, GroundCondition Condition, int Count);

/// <summary>A group between clashes, and at the start and end of one.</summary>
/// <param name="Id">Its number in the battle, the same in every clash. Never an entity id: random draws are keyed by it.</param>
/// <param name="FacingDeg">0 is +X (east), 90 is +Y (north). A dug-in group is dug in towards it.</param>
/// <param name="Morale">Will to fight, 0 to 100. It carries over from clash to clash.</param>
/// <param name="DugIn">Level 0 to 3; the part after the point is work on the next level.</param>
/// <param name="Ammo">Rounds left, by round id.</param>
/// <param name="Withdrawn">It has given up the fight: on its way off the field, or gone from it.</param>
/// <param name="Mood">What its morale has made of it. Not the morale alone: a routing group needs more to rally than it had when it ran.</param>
public sealed record GroupState(int Id, string GroupDesignId, int CompanyId, Vec2d PositionM, double FacingDeg, IReadOnlyList<GroupMembers> Members,
    double Suppression, double Morale, double DugIn, IReadOnlyDictionary<string, int> Ammo, GroupAction Action, bool Withdrawn = false,
    GroupMood Mood = GroupMood.Steady)
{
    /// <summary>
    /// The same on the soldiers of a ship's group who have gone to fight in a ship and on its vehicles that wait aboard, by which they find each
    /// other again (<see cref="ShipBoarding"/>). No two groups are ever given the same, so one that is left over does no harm.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string? SplitId { get; init; }

    /// <summary>The levels of the techs that its faction had when it went into the fight (<see cref="GroundTech"/>). Null for none.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public IReadOnlyDictionary<string, int>? Techs { get; init; }

    /// <summary>For how many days it has been without food, those on what everybody has in the pockets with them (<see cref="GroundRations"/>).</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public double HungryDays { get; init; }

    /// <summary>
    /// It has laid down its arms in a battle in the open, and is <see cref="Withdrawn"/> as well. It stays with its army's groups in the battle, out of the fighting, until that is decided
    /// (<see cref="GroundBattle.Winner"/>).
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Surrendered { get; init; }

    /// <summary>
    /// The formation of its army that it was raised in, as the number of each from the outermost to its own: "2.1" is the first one in the second. Null for a group that is straight in
    /// the army, as all are in saves from before this was kept.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string? Formation { get; init; }

    /// <summary>In a clash, for the support vehicles of a group that fights, the id of that group (<see cref="SupportTrucks"/>). Else null, and always between clashes, also when only one of the two has <see cref="Surrendered"/> and they stay apart.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? TrucksOf { get; init; }

    /// <summary>A fresh group at full strength with all its ammunition.</summary>
    public static GroupState Fresh(int id, GroundGroupBlueprint group, int companyId, Vec2d at, double facingDeg, double dugIn, ClashRunner runner)
        => new(id, group.UniqueID, companyId, at, facingDeg,
            group.Members.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new GroupMembers(m.Key, GroundCondition.NoEffect, m.Value)).ToList(),
            0, 100, dugIn, runner.FullAmmo(group.Members), GroupAction.Hold);

    /// <summary>Whether it is made up of sandworms, and nothing else.</summary>
    internal bool IsSandworm(ClashRunner runner) => Members.Count > 0 && Members.All(m => runner.PieceOf(m.DesignId).Burrows);

    /// <summary>Members with any of <paramref name="flags"/>.</summary>
    public int CountWithAny(GroundCondition flags) => Members.Where(m => (m.Condition & flags) != 0).Sum(m => m.Count);
}

public enum ClashPlan
{
    /// <summary>Stay, dig in, and turn to what threatens.</summary>
    Hold,
    /// <summary>Everyone straight at the objective.</summary>
    Frontal,
    /// <summary>Guns and part of the infantry fire from the front; the vehicles and the rest go round one side and take the objective from behind.</summary>
    PinAndFlank,
    /// <summary>Everyone leaves the field.</summary>
    Withdraw,
    /// <summary>Side by side over the whole field, and at the enemy where he is found.</summary>
    Sweep,
    /// <summary>After an enemy who leaves, each as fast as it can.</summary>
    Pursue,
}

/// <summary>Part of a side with its own way home and its own plan: an army that came by its own road.</summary>
public sealed record ClashForce(Vec2d HomeM, ClashPlan Plan, IReadOnlyCollection<int> GroupIds);

/// <param name="HomeM">Where its withdrawing groups leave the map.</param>
/// <param name="Groups">All its groups, those that enter later included.</param>
public sealed record ClashSide(string Name, ClashPlan Plan, Vec2d HomeM, IReadOnlyList<GroupState> Groups)
{
    /// <summary>
    /// The beat in which a group enters at its position, by group id; one that is not here is on the map from the start. A group for which
    /// there is no room yet (<see cref="GroundClashRulesBlueprint.MostGroupsPerSide"/>) waits, and enters from home when there is.
    /// </summary>
    public IReadOnlyDictionary<int, int> EntersAtBeat { get; init; } = new Dictionary<int, int>();

    /// <summary>
    /// For a landing: the groups that begin aboard the landing craft of another group, in the order in which they go ashore from it. They come onto the map
    /// with it. Unlike soldiers in a carrier, whole vehicles are among them, and nobody gets out before the craft lies at the beach.
    /// </summary>
    public IReadOnlyList<(int GroupId, int CraftId)> Aboard { get; init; } = Array.Empty<(int, int)>();

    /// <summary>Its armies, when there are several. A group in none has the side's own plan and home.</summary>
    public IReadOnlyList<ClashForce> Forces { get; init; } = Array.Empty<ClashForce>();
}

/// <summary>Something from outside that comes down on the battlefield in a beat.</summary>
/// <param name="LethalRadiusM">Within this of it, people in the open die.</param>
/// <param name="SuppressionRadiusM">And within this they keep their heads down.</param>
public readonly record struct StrikeLanding(int BySide, Vec2d AtM, string What, double LethalRadiusM = 0, double SuppressionRadiusM = 0)
{
    /// <summary>The group of forward observers that directed it, or minus the id of the scouts in the air that did (<see cref="ClashAir.IsAir"/>), or null.</summary>
    public int? ObserverId { get; init; }
    /// <summary>What a missile was aimed at. One for the roof looks for a vehicle near where it comes down, whoever is there.</summary>
    public AttackProfile Profile { get; init; }
}

/// <summary>The point that a side's spotters call for fire on. A target that moves has gone on from there, less far when an observer leads it.</summary>
/// <param name="ObserverId">The group of forward observers that sees it, as for a <see cref="StrikeLanding"/>, or null when only others have spotted it.</param>
public readonly record struct FireCall(Vec2d AtM, int? ObserverId);

/// <summary>
/// What supports a side from outside, asked once at the start of each beat with the point that each side's spotters call for (null when
/// they see nothing worth it). A battle fills this from its strike ledger.
/// </summary>
public delegate IEnumerable<StrikeLanding> StrikeSource(int beat, IReadOnlyList<FireCall?> calledFor);

/// <summary>Everything a clash depends on besides the mod data and the duel tables: the same setup gives the same clash.</summary>
/// <param name="Sides">Two.</param>
public sealed record ClashSetup(ulong BattleSeed, int ClashIndex, BattleTerrain Terrain, double AirDensityKgM3, Vec2d ObjectiveM, IReadOnlyList<ClashSide> Sides)
{
    public StrikeSource? Strikes { get; init; }
    /// <summary>Both sides want <paramref name="ObjectiveM"/>. When not it is only the middle of the field, by which everybody finds their way.</summary>
    public bool HasObjective { get; init; } = true;
    /// <summary>Partial pressure of oxygen in the air, for engines that need some. Null, as in battles from before it was kept: enough for all.</summary>
    public double? OxygenKPa { get; init; }
    /// <summary>Those who come during the clash enter no nearer than this to an enemy on the map (<see cref="Pulsar4X.Blueprints.GroundBattleRulesBlueprint.LeastDeploymentGapM"/>).</summary>
    public double EntryGapM { get; init; }
    /// <summary>The air groups that fly to it.</summary>
    public IReadOnlyList<ClashAir> Air { get; init; } = Array.Empty<ClashAir>();
}
