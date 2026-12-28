using System.Collections.Generic;
using System.Linq;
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

    /// <summary>Whether the shooter of a hit, or an observer, is an air group, named by minus its id.</summary>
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
    /// <summary>What it flew for. Those of before there were others all attacked the ground.</summary>
    public GroundAirRole Role { get; init; }
    [JsonIgnore] public int Lost => End.CountWithAny(GroundCondition.Out) - Start.CountWithAny(GroundCondition.Out);
}

/// <summary>Something that a sortie of an air group did, or that was done to it.</summary>
public abstract record AirEvent(int Beat, int AirId) : ClashEvent(Beat);

/// <summary>A sortie is near the battlefield. One that attacks the ground waits out of reach of the guns there to be called in.</summary>
/// <param name="Sortie">1 for its first of the clash.</param>
/// <param name="FromDeg">Where it comes from: 0 is east, 90 north.</param>
public sealed record SortieArrived(int Beat, int AirId, int Sortie, int Aircraft, double FromDeg) : AirEvent(Beat, AirId);

/// <summary>The way of a sortie over the map in a beat: part of its circle, or the run in to its target.</summary>
public sealed record SortieMoved(int Beat, int AirId, Vec2d FromM, Vec2d ToM, GroundAirBand Band) : AirEvent(Beat, AirId);

/// <summary>Guns or missiles of a group on the ground fire at a sortie over the map.</summary>
public sealed record AirFired(int Beat, int GroupId, int AirId, string RoundId, int Rounds, int Hits, double RangeM) : GroupEvent(Beat, GroupId);

/// <summary>One kind of weapon of a sortie is fired at another in the air, near <paramref name="AtM"/>.</summary>
public sealed record SortieFired(int Beat, int AirId, int TargetAirId, string RoundId, int Rounds, int Hits, double RangeM, Vec2d AtM) : AirEvent(Beat, AirId);

/// <summary>A hit on an aircraft, also when it did nothing.</summary>
/// <param name="ByGroupId">The group on the ground that fired, or minus the id of the air group that did.</param>
public sealed record SortieHit(int Beat, int AirId, int ByGroupId, string DesignId, GroundCondition Before, GroundCondition After, HitShot Shot) : AirEvent(Beat, AirId);

/// <summary>An aircraft came down.</summary>
/// <param name="ByGroupId">As for a <see cref="SortieHit"/>.</param>
public sealed record SortieShotDown(int Beat, int AirId, int ByGroupId, string DesignId, Vec2d AtM) : AirEvent(Beat, AirId);

/// <summary>Fire from the ground or from other aircraft made what is left of the sortie turn away.</summary>
/// <param name="ByGroupId">The group whose fire was worst, as for a <see cref="SortieHit"/>.</param>
public sealed record SortieDrivenOff(int Beat, int AirId, int ByGroupId, Vec2d AtM) : AirEvent(Beat, AirId);

/// <summary>
/// One kind of weapon of a sortie at one group. The <see cref="MemberHit"/> events of it, on whomever it fell, are the next
/// <paramref name="Hits"/> events of the report.
/// </summary>
/// <param name="ObserverId">The group of forward observers that called it in, or minus the id of the scouts in the air that did, or null when others did.</param>
/// <param name="LandedM">Where each bomb or rocket came down; empty for what is aimed at one target.</param>
/// <param name="LethalRadiusM">As for a <see cref="StrikeLanding"/>.</param>
public sealed record SortieAttacked(int Beat, int AirId, int TargetId, int? ObserverId, string RoundId, int Rounds, int Hits, Vec2d AtM, IReadOnlyList<Vec2d> LandedM,
    double LethalRadiusM, double SuppressionRadiusM) : AirEvent(Beat, AirId)
{
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public AttackProfile Profile { get; init; }
}

/// <param name="Attacked">False for one that nobody called in, that was driven off, or that does not attack the ground.</param>
public sealed record SortieWentHome(int Beat, int AirId, bool Attacked) : AirEvent(Beat, AirId);

/// <summary>Which side has fighters over the battlefield from this beat on, given only when it changes.</summary>
/// <param name="Side">The one side that has, or null when neither has or both have.</param>
/// <param name="Contested">Both have.</param>
public sealed record AirSuperiority(int Beat, int? Side, bool Contested) : ClashEvent(Beat)
{
    /// <summary>In how many beats of a clash a side had the air to itself.</summary>
    internal static int BeatsHeld(ClashReport report, int side, int beats)
    {
        var told = report.Events.OfType<AirSuperiority>().ToList();
        return told.Select((e, i) => e.Side == side ? (i + 1 < told.Count ? told[i + 1].Beat : beats) - e.Beat : 0).Sum();
    }
}
