using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Api;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>An air group within reach of a clash, and how it will fly there: worked out by its airfield when the window opens (<see cref="Airfields"/>).</summary>
/// <param name="Id">Its number in the battle, from <see cref="FirstId"/>: random draws are keyed by it. What it hits names it as the shooter by minus this.</param>
/// <param name="Group">Its aircraft, with the fuel and munitions that its base holds for it.</param>
/// <param name="FromDeg">Where it comes from as seen from the battlefield: 0 is east, 90 north.</param>
public sealed record ClashAir(int Id, int Side, string Name, GroupState Group, double FromDeg)
{
    /// <summary>Below it are the sides, whose strikes from orbit are -1 and -2 as shooters.</summary>
    public const int FirstId = 1000;

    /// <summary>Whether the shooter of a <see cref="MemberHit"/> is an air group.</summary>
    public static bool IsAir(int byGroupId) => byGroupId <= -FirstId;

    /// <summary>The beat in which its first sortie is over the battlefield, and how many pass from one going home until the next is there.</summary>
    public int ArrivesAtBeat { get; init; }
    public int TurnaroundBeats { get; init; }
    public int MostSorties { get; init; }
    /// <summary>Full loads of munitions that each aircraft takes along, and the fuel for the way there and back.</summary>
    public double Load { get; init; } = 1;
    public double FuelKgPerAircraft { get; init; }
    public double SpeedMs { get; init; }
}

/// <summary>What a clash made of an air group: its aircraft, and what is left at its base.</summary>
public sealed record ClashAirResult(int Id, int Side, string Name, GroupState Start, GroupState End, int Sorties)
{
    [JsonIgnore] public int Lost => End.CountWithAny(GroundCondition.Out) - Start.CountWithAny(GroundCondition.Out);
}

/// <summary>Something that a sortie of an air group did, or that was done to it.</summary>
public abstract record AirEvent(int Beat, int AirId) : ClashEvent(Beat);

/// <summary>A sortie is near the battlefield, out of reach of the guns there, and waits to be called in.</summary>
/// <param name="Sortie">1 for its first of the clash.</param>
/// <param name="FromDeg">Where it comes from: 0 is east, 90 north.</param>
public sealed record SortieArrived(int Beat, int AirId, int Sortie, int Aircraft, double FromDeg) : AirEvent(Beat, AirId);

/// <summary>Guns or missiles of a group on the ground fire at a sortie on its run in.</summary>
public sealed record AirFired(int Beat, int GroupId, int AirId, string RoundId, int Rounds, int Hits, double RangeM) : GroupEvent(Beat, GroupId);

/// <summary>A hit on an aircraft, also when it did nothing.</summary>
public sealed record SortieHit(int Beat, int AirId, int ByGroupId, string DesignId, GroundCondition Before, GroundCondition After, HitShot Shot) : AirEvent(Beat, AirId);

/// <summary>An aircraft came down.</summary>
public sealed record SortieShotDown(int Beat, int AirId, int ByGroupId, string DesignId, Vec2d AtM) : AirEvent(Beat, AirId);

/// <summary>The fire from the ground made what is left of the sortie turn away before it let go of anything.</summary>
/// <param name="ByGroupId">The group whose fire was worst.</param>
public sealed record SortieDrivenOff(int Beat, int AirId, int ByGroupId, Vec2d AtM) : AirEvent(Beat, AirId);

/// <summary>
/// One kind of weapon of a sortie at one group. The <see cref="MemberHit"/> events of it, on whomever it fell, are the next
/// <paramref name="Hits"/> events of the report.
/// </summary>
/// <param name="ObserverId">The group of forward observers that called it in, or null when others did.</param>
/// <param name="LandedM">Where each bomb or rocket came down; empty for what is aimed at one target.</param>
/// <param name="LethalRadiusM">As for a <see cref="StrikeLanding"/>.</param>
public sealed record SortieAttacked(int Beat, int AirId, int TargetId, int? ObserverId, string RoundId, int Rounds, int Hits, Vec2d AtM, IReadOnlyList<Vec2d> LandedM,
    double LethalRadiusM, double SuppressionRadiusM) : AirEvent(Beat, AirId)
{
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public AttackProfile Profile { get; init; }
}

/// <param name="Attacked">False for one that nobody called in, or that was driven off.</param>
public sealed record SortieWentHome(int Beat, int AirId, bool Attacked) : AirEvent(Beat, AirId);
