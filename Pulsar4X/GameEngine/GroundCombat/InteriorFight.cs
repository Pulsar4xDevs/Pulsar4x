using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Datablobs;

namespace Pulsar4X.GroundCombat;

public enum InteriorOutcome
{
    Undecided,
    /// <summary>The attackers hold every objective.</summary>
    Captured,
    /// <summary>The attackers have given up, or run out of time.</summary>
    Held,
    /// <summary>The ship was destroyed round them.</summary>
    Destroyed,
}

/// <summary>A group in a fight inside a ship or building.</summary>
/// <param name="Side">0 the attackers, 1 the defenders.</param>
/// <param name="Room">The room it is in, or <see cref="InteriorMap.Outside"/>.</param>
/// <param name="Charges">Breaching charges it has left.</param>
/// <param name="State">The same as between the clashes of a battle, which it can come from and go back to. Its place and facing there are not used.</param>
public sealed record InteriorGroup(int Side, int Room, int Charges, GroupState State)
{
    /// <summary>The passage it is setting charges at, or -1. They go off at the start of the next beat.</summary>
    public int SetsAt { get; init; } = -1;
    /// <summary>How many of its charges it is setting there.</summary>
    public int Sets { get; init; }
    /// <summary>Beats since somebody last shot at it.</summary>
    public int QuietBeats { get; init; }
    public bool Surrendered { get; init; }
    /// <summary>All of it wear sealed suits, whatever their design says: they were made ready for the air there.</summary>
    public bool Suited { get; init; }

    /// <summary>It has neither left nor surrendered, and somebody of it is left.</summary>
    [JsonIgnore] public bool InFight => !State.Withdrawn && !Surrendered && State.Members.Any(m => (m.Condition & GroundCondition.Out) == 0);
}

/// <summary>
/// A fight inside a ship or building after so many beats: all there is to go on from (<see cref="InteriorClash.Run"/>), so it can be saved
/// at any beat. The same fight always goes on in the same way.
/// </summary>
/// <param name="Beat">Beats fought.</param>
/// <param name="Coarse">A duel table it used was made by the Simple engine.</param>
public sealed record InteriorFight(ulong Seed, int Beat, InteriorMap Map, IReadOnlyList<InteriorGroup> Groups, IReadOnlyList<ClashEvent> Events, InteriorOutcome Outcome, bool Coarse);

/// <summary>Who took part in an assault: an army or a ship's troops, or the people of the colony or the crew.</summary>
/// <param name="Number">Its groups' ids in the fight are this many thousands and their own.</param>
/// <param name="ArmyId">The entity of the army, or of the ship that the troops are from; -1 for the people of the place itself, and <see cref="Barracks"/>.</param>
public sealed record AssaultParty(int Number, int Side, int ArmyId, string Name)
{
    /// <summary>The <see cref="ArmyId"/> of a colony's trained soldiers who are in no army.</summary>
    public const int Barracks = -2;
}

/// <summary>What of a party's group did not go in: all of it, or the vehicles of one whose soldiers did.</summary>
/// <param name="Id">The id that the group has in the fight, or would have.</param>
/// <param name="Strength">People and vehicles of it that stayed and were not out.</param>
public sealed record AssaultBystander(int Id, string GroupDesignId, int Strength, bool OnlyVehicles);

/// <summary>
/// The fight for a colony (<see cref="ColonyAssaults"/>) or a ship (<see cref="ShipBoarding"/>), which has this. It stays there when it is
/// over, to be looked at, until the next one.
/// </summary>
public class InteriorFightDB : BaseDataBlob
{
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public InteriorFight? Fight { get; internal set; }

    /// <summary>The <see cref="Blueprints.GroundStructureBlueprint"/> that is fought over, or <see cref="InteriorMaps.ColonyLayoutId"/> for a colony's own facilities; empty for a ship.</summary>
    [JsonProperty] public string StructureId { get; internal set; } = "";
    [JsonIgnore] public bool IsShip => StructureId == "";
    [JsonProperty] public DateTime Started { get; internal set; }
    /// <summary>The attackers' faction and the defenders'.</summary>
    [JsonProperty] public int[] Factions { get; internal set; } = { -1, -1 };
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<AssaultParty> Parties { get; internal set; } = new();
    /// <summary>Who stayed out of it, only to be told in <see cref="AfterActionReport"/>. Null for a fight that began before this was kept.</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<AssaultBystander>? StayedOutside { get; internal set; }
    /// <summary>The fight as it was at the start and after every beat, each without its events, for playing it back.</summary>
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public List<InteriorFight> Frames { get; internal set; } = new();

    /// <summary>When the next beats are fought; null when it is over. An interrupt of any other time is out of date.</summary>
    [JsonProperty] internal DateTime? NextEvent { get; set; }

    /// <summary>For a ship: the health of its rooms' components and of its holed plates that <see cref="Fight"/> knows of (<see cref="InteriorMaps.HealthOf"/>).</summary>
    [JsonProperty] internal Dictionary<string, float> KnownHealth { get; set; } = new();

    [JsonIgnore] public bool Over => Fight == null || Fight.Outcome != InteriorOutcome.Undecided;

    /// <summary>A ship that goes to another system takes the fight along, but not what the old one had booked for it.</summary>
    internal override void OnSetToEntity()
    {
        if (IsShip && NextEvent is { } next)
            NextEvent = ShipBoarding.Book(OwningEntity!, next);
    }

    public InteriorFightDB() { }

    // A fight never changes: the next beat makes a new one.
    public override object Clone() => new InteriorFightDB
    {
        Fight = Fight, StructureId = StructureId, Started = Started, Factions = (int[])Factions.Clone(), Parties = new(Parties), Frames = new(Frames), NextEvent = NextEvent,
        KnownHealth = new(KnownHealth), StayedOutside = StayedOutside?.ToList(),
    };
}

/// <summary>What a fight has left of a colony's facilities or building, until it is repaired (<see cref="ColonyRuins"/>). The next assault starts from it.</summary>
public class ColonyRuinsDB : BaseDataBlob
{
    /// <summary>As <see cref="InteriorFightDB.StructureId"/>.</summary>
    [JsonProperty] public string StructureId { get; internal set; } = "";
    [JsonProperty, JsonConverter(typeof(GroundBattleJson))] public InteriorMap Map { get; internal set; } = null!;
    [JsonProperty] public DateTime Since { get; internal set; }
    /// <summary>The time that the air and the fires of <see cref="Map"/> are of.</summary>
    [JsonProperty] internal DateTime AiredAt { get; set; }
    /// <summary>When the next day's repairs are done.</summary>
    [JsonProperty] internal DateTime NextEvent { get; set; }

    public ColonyRuinsDB() { }

    public override object Clone() => new ColonyRuinsDB { StructureId = StructureId, Map = Map, Since = Since, AiredAt = AiredAt, NextEvent = NextEvent };
}

/// <summary>A colony that was taken by force, until its people have settled down or thrown the new owner out (<see cref="ColonyOccupations"/>).</summary>
public class ColonyOccupationDB : BaseDataBlob
{
    /// <summary>Whom it was taken from.</summary>
    [JsonProperty] public int FormerOwnerId { get; internal set; } = -1;
    [JsonProperty] public DateTime Since { get; internal set; }
    /// <summary>0 to 100. What is missing is unrest.</summary>
    [JsonProperty] public double Control { get; internal set; }
    [JsonProperty] internal DateTime NextEvent { get; set; }

    [JsonIgnore] public double Unrest => 100 - Control;

    public ColonyOccupationDB() { }

    public override object Clone() => new ColonyOccupationDB { FormerOwnerId = FormerOwnerId, Since = Since, Control = Control, NextEvent = NextEvent };
}

/// <summary>Charges that go off inside a ship, in the ship's frame.</summary>
/// <param name="Direction">The way a shaped charge points.</param>
/// <param name="TntKg">Of all that go off together.</param>
public sealed record InteriorBlast(Vec3d AtM, Vec3d Direction, double TntKg, double JetDepthMm, double JetDiameterMm);

/// <summary>What charges did to the ship.</summary>
/// <param name="Breaches">The holes in its hull.</param>
/// <param name="SlotsLost">Components that are gone.</param>
public sealed record InteriorBlastDamage(IReadOnlyList<Breach> Breaches, IReadOnlySet<string> SlotsLost, bool ShipDestroyed);

/// <summary>Sets charges off on the live ship that is fought in (<see cref="InteriorMaps.BlastsOn"/>).</summary>
public delegate InteriorBlastDamage InteriorBlasts(InteriorBlast blast);

/// <summary>A group goes from room to room.</summary>
/// <param name="PassageId">What it went through.</param>
public sealed record GroupEnteredRoom(int Beat, int GroupId, int FromRoom, int RoomId, int PassageId) : GroupEvent(Beat, GroupId);

/// <summary>A group begins to set charges at a door or wall.</summary>
public sealed record ChargesSet(int Beat, int GroupId, int PassageId, int Charges) : GroupEvent(Beat, GroupId);

/// <summary>Charges go off.</summary>
/// <param name="PassageId">The door or wall they were set at, or -1 for one thrown into the room.</param>
/// <param name="RoomId">The room that the blast goes into, or <see cref="InteriorMap.Outside"/>.</param>
/// <param name="Breached">The door or wall gave way.</param>
public sealed record ChargesWentOff(int Beat, int GroupId, int PassageId, int RoomId, double TntKg, bool Breached) : GroupEvent(Beat, GroupId);

/// <summary>The air of a room, or a fire in it, hurts somebody.</summary>
public sealed record MemberStricken(int Beat, int GroupId, int RoomId, string DesignId, bool ByFire, GroundCondition Before, GroundCondition After) : GroupEvent(Beat, GroupId);

public sealed record GroupSurrendered(int Beat, int GroupId, int RoomId) : GroupEvent(Beat, GroupId);

/// <summary>Something from outside, or a fire, has destroyed the component that is a room of a ship, and everybody in it.</summary>
public sealed record RoomDestroyed(int Beat, int RoomId, int Lost) : ClashEvent(Beat);

/// <summary>Hits from outside have opened a room of a ship to space.</summary>
public sealed record RoomHoled(int Beat, int RoomId) : ClashEvent(Beat);

/// <summary>A side has a room to itself that the other side held.</summary>
public sealed record RoomTaken(int Beat, int GroupId, int Side, int RoomId) : GroupEvent(Beat, GroupId);
