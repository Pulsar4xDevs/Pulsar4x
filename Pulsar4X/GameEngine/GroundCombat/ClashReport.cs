using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>One thing that happened in a beat. The events of a report, applied in order to its starting groups, give its closing groups.</summary>
public abstract record ClashEvent(int Beat);

/// <summary>Something that happened to one group, or that it did.</summary>
public abstract record GroupEvent(int Beat, int GroupId) : ClashEvent(Beat);

public sealed record GroupEntered(int Beat, int GroupId, Vec2d AtM) : GroupEvent(Beat, GroupId);

/// <summary>A new action, given only when it changes.</summary>
public sealed record GroupActed(int Beat, int GroupId, GroupAction Action) : GroupEvent(Beat, GroupId);

/// <summary>A new phase of its contact drill.</summary>
/// <param name="Reason">Such as "the enemy is suppressed"; empty when the drill is over.</param>
public sealed record GroupDrilled(int Beat, int GroupId, GroupDrill Phase, string Reason) : GroupEvent(Beat, GroupId);

/// <summary>The enemy finds the group, or loses sight of it.</summary>
public sealed record GroupSpotted(int Beat, int GroupId, bool Seen) : GroupEvent(Beat, GroupId)
{
    /// <summary>The enemy has lost sight of it only because of the smoke between them.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool BySmoke { get; init; }
    /// <summary>The air group that found it, when nobody on the ground did.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? ByAirId { get; init; }
    /// <summary>It gave itself away: those it fired at saw where that came from.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool ByFire { get; init; }
    /// <summary>For that, when in the beat it was, 0 to 1.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public double At { get; init; }
}

/// <summary>A move, or a turn on the spot.</summary>
public sealed record GroupMoved(int Beat, int GroupId, Vec2d FromM, Vec2d ToM, double FacingDeg) : GroupEvent(Beat, GroupId)
{
    /// <summary>For a sandworm, which goes far in a beat and round every rock: where it began, turned and ended.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public IReadOnlyList<WayPoint>? Way { get; init; }
}

/// <summary>A place on a group's way.</summary>
/// <param name="At">When in the beat it was there, 0 to 1.</param>
public readonly record struct WayPoint(double At, Vec2d PlaceM);

/// <summary>One gun type of a group fires at one group.</summary>
/// <param name="Suppression">What the fire adds to the target, before the limit of 100.</param>
public sealed record GroupFired(int Beat, int GroupId, int TargetId, string RoundId, int Rounds, int Hits, double RangeM, GroundAspect Aspect, GroundExposure Exposure,
    double ImpactSpeedMs, double Suppression) : GroupEvent(Beat, GroupId)
{
    /// <summary>How a guided missile was flown.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public AttackProfile Profile { get; init; }
    /// <summary>For a laser, the share of its energy that got through air and smoke.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public double? BeamShare { get; init; }
}

/// <summary>
/// One kind of gun of a group lobs its shells at a group that others have spotted. The <see cref="MemberHit"/> events of its shells, on
/// whomever they fell, are the next <paramref name="Hits"/> events of the report.
/// </summary>
/// <param name="ObserverId">The group of forward observers that directed it, or minus the id of the scouts in the air that did (<see cref="ClashAir.IsAir"/>), or null.</param>
/// <param name="LandedM">Where each shell came down.</param>
/// <param name="LethalRadiusM">As for a <see cref="StrikeLanding"/>.</param>
public sealed record GroupShelled(int Beat, int GroupId, int TargetId, string RoundId, int Rounds, int Hits, double RangeM, int? ObserverId, IReadOnlyList<Vec2d> LandedM,
    double LethalRadiusM, double SuppressionRadiusM) : GroupEvent(Beat, GroupId)
{
    /// <summary>For smoke before the target, the group whose advance it covers; null for everything else.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public int? ScreensId { get; init; }
}

/// <summary>A group hides itself with smoke of its own, where it stands at the start of the beat.</summary>
/// <param name="Reason">Such as "it is pinned in the open".</param>
public sealed record GroupSmoked(int Beat, int GroupId, string RoundId, int Rounds, string Reason) : GroupEvent(Beat, GroupId);

/// <summary>The shot of a duel table that a hit was drawn as. With the table's data it can be fired again (<see cref="DuelTableSampler.Replay"/>).</summary>
/// <param name="RoundId">What hit: the round that was fired, or, from a shell that burst, its fragment.</param>
/// <param name="SpeedBand">Index in the rules' speed bands.</param>
/// <param name="Shot">Its number in the table's row, or -1 when the table is of a save from before rows kept their shots.</param>
/// <param name="Effect">What it does to an undamaged target.</param>
public sealed record HitShot(string RoundId, GroundAspect Aspect, GroundExposure Exposure, int SpeedBand, int Shot, GroundCondition Effect);

/// <summary>A hit on a member of the group, also when it did nothing.</summary>
/// <param name="ByGroupId">
/// The shooter, or -1 minus the side for a strike from outside; the <paramref name="RoundId"/> of its blast is empty. Minus the id of an air
/// group for one of those (<see cref="ClashAir.IsAir"/>). For one hurt in a transport that was knocked out, the transport, and the round is empty too.
/// </param>
public sealed record MemberHit(int Beat, int GroupId, int ByGroupId, string RoundId, string DesignId, GroundCondition Before, GroundCondition After) : GroupEvent(Beat, GroupId)
{
    /// <summary>The shot it was, or null for the blast of a strike, of a lobbed shell, or of any shell in a room.</summary>
    public HitShot? Shot { get; init; }
    /// <summary>What ran out of a tank that it holed, of the group's <see cref="ClashRunner.Fuel"/> and of its <see cref="ClashRunner.CargoFuel"/>.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public int FuelLostKg { get; init; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public int CargoFuelLostKg { get; init; }
}

/// <summary>The group's state of mind and its digging after the beat, given only when one changed.</summary>
public sealed record GroupPressed(int Beat, int GroupId, double Suppression, double Morale, double DugIn, GroupMood Mood) : GroupEvent(Beat, GroupId);

public sealed record GroupResupplied(int Beat, int GroupId, int FromGroupId, string RoundId, int Rounds) : GroupEvent(Beat, GroupId)
{
    /// <summary>What it took of the truck's <see cref="ClashRunner.Supplies"/>.</summary>
    public int SuppliesKg { get; init; }
}

/// <summary>A tanker fills the tanks of a group beside it from its <see cref="ClashRunner.CargoFuel"/>.</summary>
public sealed record GroupRefuelled(int Beat, int GroupId, int FromGroupId, int FuelKg) : GroupEvent(Beat, GroupId);

/// <summary>Support vehicles are refilled by others of the next level up.</summary>
/// <param name="What"><see cref="ClashRunner.Supplies"/> or <see cref="ClashRunner.CargoFuel"/>.</param>
public sealed record GroupRefilled(int Beat, int GroupId, int FromGroupId, string What, int Kg) : GroupEvent(Beat, GroupId);

/// <summary>A sandworm goes under the sand. Nobody sees or hits it there.</summary>
public sealed record GroupDived(int Beat, int GroupId) : GroupEvent(Beat, GroupId)
{
    /// <summary>When in the beat, 0 to 1.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public double At { get; init; }
}

/// <summary>It comes up out of the sand at a group, and is in the open until it dives.</summary>
public sealed record GroupSurfaced(int Beat, int GroupId, int TargetId, Vec2d AtM) : GroupEvent(Beat, GroupId)
{
    /// <summary>When in the beat, 0 to 1.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public double At { get; init; }
}

/// <summary>A sandworm that came up at a group took some of it: their <see cref="MemberHit"/> events, first of those who were swallowed and then of the crushed, are the next of the report.</summary>
public sealed record GroupEngulfed(int Beat, int GroupId, int TargetId, int Swallowed, int Crushed) : GroupEvent(Beat, GroupId);

/// <summary>An enemy sees the dust of a sandworm that goes under the sand, for the first time since it dived. Only the place is known, and there is nothing to shoot at.</summary>
public sealed record WormsignSeen(int Beat, int GroupId, int ByGroupId, Vec2d AtM) : GroupEvent(Beat, GroupId);

/// <summary>The group gives up the fight.</summary>
public sealed record GroupWithdrew(int Beat, int GroupId, string Reason) : GroupEvent(Beat, GroupId);

/// <summary>The group lays down its arms. It is out of the clash from then on, where it stands.</summary>
/// <param name="ToGroupId">The enemy that was upon it.</param>
/// <param name="Reason">Such as "it is starving".</param>
public sealed record GroupLaidDownArms(int Beat, int GroupId, int ToGroupId, string Reason) : GroupEvent(Beat, GroupId);

/// <summary>The group gets into a transport and goes with it from now on. Until it gets out it is not on the map, and has nothing dug.</summary>
public sealed record GroupMounted(int Beat, int GroupId, int TransportId) : GroupEvent(Beat, GroupId);

/// <summary>It gets out, in order, at <paramref name="AtM"/>.</summary>
/// <param name="Reason">Such as "the enemy is near".</param>
public sealed record GroupDismounted(int Beat, int GroupId, int TransportId, string Reason, Vec2d AtM) : GroupEvent(Beat, GroupId);

/// <summary>
/// A vehicle was knocked out with some of the group in it, and all who still can get out beside it. The <see cref="MemberHit"/> events of
/// those who were hurt in it are the next <paramref name="Hits"/> events of the report.
/// </summary>
public sealed record GroupBailedOut(int Beat, int GroupId, int TransportId, int Hits, Vec2d AtM) : GroupEvent(Beat, GroupId);

/// <summary>
/// A landing craft with some of the group aboard was hit. Those who went down with it or were hurt in it have the next <paramref name="Hits"/> events of the
/// report; the others stay aboard.
/// </summary>
/// <param name="Sunk">It went down. Otherwise it was only damaged.</param>
public sealed record GroupHitAboard(int Beat, int GroupId, int TransportId, int Hits, bool Sunk) : GroupEvent(Beat, GroupId);

/// <summary>A withdrawing group is off the map.</summary>
public sealed record GroupLeft(int Beat, int GroupId) : GroupEvent(Beat, GroupId);

public sealed record ArmyWithdrew(int Beat, int Side) : ClashEvent(Beat);

public sealed record ObjectiveTaken(int Beat, int Side, int ByGroupId) : ClashEvent(Beat);

public sealed record StrikeLanded(int Beat, StrikeLanding Landing) : ClashEvent(Beat);

/// <summary>The smoke on the field at the end of the beat, by cell of the terrain, in whole points. None is told when there is none.</summary>
public sealed record SmokeOnField(int Beat, IReadOnlyList<int> Cells, IReadOnlyList<int> Levels) : ClashEvent(Beat)
{
    /// <summary>By the same cells, how much of it hides heat as well; null when none does.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public IReadOnlyList<int>? BlocksThermal { get; init; }
}

/// <param name="ObjectiveBeat">When an attacker first had the objective, or null.</param>
/// <param name="WithdrewBeat">When the army gave up, or null.</param>
public sealed record ClashSideResult(string Name, IReadOnlyList<GroupState> Start, IReadOnlyList<GroupState> End, int? ObjectiveBeat, int? WithdrewBeat);

/// <summary>What happened in a clash, for the log, for playing it back, and for the next clash to go on from.</summary>
/// <param name="Coarse">A duel table it used was made by the Simple engine.</param>
public sealed record ClashReport(ulong BattleSeed, int ClashIndex, double BeatMinutes, IReadOnlyList<ClashSideResult> Sides, IReadOnlyList<ClashEvent> Events, bool Coarse)
{
    public Vec2d ObjectiveM { get; init; }
    /// <summary>Groups that were not on the map at the start: they came later, or never, or sat in a transport.</summary>
    public IReadOnlyList<int> OffMapAtStart { get; init; } = Array.Empty<int>();
    /// <summary>The air groups that could fly to it.</summary>
    public IReadOnlyList<ClashAirResult> Air { get; init; } = Array.Empty<ClashAirResult>();
    /// <summary>How many of its beats were fought in steps (<see cref="Pulsar4X.Blueprints.GroundStepRulesBlueprint"/>).</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public int SteppedBeats { get; init; }
}
