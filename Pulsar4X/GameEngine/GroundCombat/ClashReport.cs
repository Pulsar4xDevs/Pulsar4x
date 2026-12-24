using System.Collections.Generic;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>One thing that happened in a beat. The events of a report, applied in order to its starting groups, give its closing groups.</summary>
public abstract record ClashEvent(int Beat);

/// <summary>Something that happened to one group, or that it did.</summary>
public abstract record GroupEvent(int Beat, int GroupId) : ClashEvent(Beat);

public sealed record GroupEntered(int Beat, int GroupId, Vec2d AtM) : GroupEvent(Beat, GroupId);

/// <summary>A new action, given only when it changes.</summary>
public sealed record GroupActed(int Beat, int GroupId, GroupAction Action) : GroupEvent(Beat, GroupId);

/// <summary>The enemy finds the group, or loses sight of it.</summary>
public sealed record GroupSpotted(int Beat, int GroupId, bool Seen) : GroupEvent(Beat, GroupId);

/// <summary>A move, or a turn on the spot.</summary>
public sealed record GroupMoved(int Beat, int GroupId, Vec2d FromM, Vec2d ToM, double FacingDeg) : GroupEvent(Beat, GroupId);

/// <summary>One gun type of a group fires at one group.</summary>
/// <param name="Suppression">What the fire adds to the target, before the limit of 100.</param>
public sealed record GroupFired(int Beat, int GroupId, int TargetId, string RoundId, int Rounds, int Hits, double RangeM, GroundAspect Aspect, GroundExposure Exposure,
    double ImpactSpeedMs, double Suppression) : GroupEvent(Beat, GroupId);

/// <summary>A hit on a member of the group, also when it did nothing.</summary>
/// <param name="ByGroupId">The shooter, or -1 minus the side for a strike from outside; its <paramref name="RoundId"/> is empty.</param>
public sealed record MemberHit(int Beat, int GroupId, int ByGroupId, string RoundId, string DesignId, GroundCondition Before, GroundCondition After) : GroupEvent(Beat, GroupId);

/// <summary>The group's state of mind and its digging after the beat, given only when one changed.</summary>
public sealed record GroupPressed(int Beat, int GroupId, double Suppression, double Morale, double DugIn, GroupMood Mood) : GroupEvent(Beat, GroupId);

public sealed record GroupResupplied(int Beat, int GroupId, int FromGroupId, string RoundId, int Rounds) : GroupEvent(Beat, GroupId);

/// <summary>The group gives up the fight.</summary>
public sealed record GroupWithdrew(int Beat, int GroupId, string Reason) : GroupEvent(Beat, GroupId);

/// <summary>A withdrawing group is off the map.</summary>
public sealed record GroupLeft(int Beat, int GroupId) : GroupEvent(Beat, GroupId);

public sealed record ArmyWithdrew(int Beat, int Side) : ClashEvent(Beat);

public sealed record ObjectiveTaken(int Beat, int Side, int ByGroupId) : ClashEvent(Beat);

public sealed record StrikeLanded(int Beat, StrikeLanding Landing) : ClashEvent(Beat);

/// <param name="ObjectiveBeat">When an attacker first had the objective, or null.</param>
/// <param name="WithdrewBeat">When the army gave up, or null.</param>
public sealed record ClashSideResult(string Name, IReadOnlyList<GroupState> Start, IReadOnlyList<GroupState> End, int? ObjectiveBeat, int? WithdrewBeat);

/// <summary>What happened in a clash, for the log, for playing it back, and for the next clash to go on from.</summary>
/// <param name="Coarse">A duel table it used was made by the Simple engine.</param>
public sealed record ClashReport(ulong BattleSeed, int ClashIndex, double BeatMinutes, IReadOnlyList<ClashSideResult> Sides, IReadOnlyList<ClashEvent> Events, bool Coarse);
