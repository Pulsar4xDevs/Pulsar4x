using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.GroundCombat;

/// <summary>What is in the air of a room, each gas by its partial pressure. All zero is a vacuum.</summary>
/// <param name="PoisonKPa">Gases that hurt whoever breathes them, carbon dioxide among them.</param>
/// <param name="Smoke">How thick the smoke is, 0 to 100. It adds no pressure.</param>
public readonly record struct RoomAir(double OxygenKPa, double InertKPa, double PoisonKPa = 0, double Smoke = 0, double VolatileKPa = 0)
{
    [JsonIgnore] public double PressureKPa => OxygenKPa + InertKPa + PoisonKPa + VolatileKPa;

    /// <summary>Share of the air that is oxygen, 0 to 1.</summary>
    [JsonIgnore] public double OxygenShare => PressureKPa > 0 ? OxygenKPa / PressureKPa : 0;

    public static RoomAir operator +(RoomAir a, RoomAir b) => new(a.OxygenKPa + b.OxygenKPa, a.InertKPa + b.InertKPa, a.PoisonKPa + b.PoisonKPa, a.Smoke + b.Smoke, a.VolatileKPa + b.VolatileKPa);
    public static RoomAir operator -(RoomAir a, RoomAir b) => a + b * -1;
    public static RoomAir operator *(RoomAir a, double s) => new(a.OxygenKPa * s, a.InertKPa * s, a.PoisonKPa * s, a.Smoke * s, a.VolatileKPa * s);
}

/// <summary>A piece of a colony's road, or its river, top-down in metres in the colony layout's frame; <see cref="Bridge"/> where the road crosses the river.</summary>
public sealed record InteriorRoad(double MinX, double MinY, double MaxX, double MaxY, bool Bridge);

/// <summary>A straight bridge deck of an <see cref="InteriorWay"/>, between two dry banks.</summary>
public sealed record InteriorBridge(Vec2d FromM, Vec2d ToM);

/// <summary>A road of a colony's saved layout (<see cref="Pulsar4X.Colonies.Layout.ColonyLayoutDB"/>): a polyline <see cref="WidthM"/> wide in the colony frame, with its bridges.</summary>
public sealed record InteriorWay(string Id, IReadOnlyList<Vec2d> PointsM, double WidthM, IReadOnlyList<InteriorBridge> Bridges);

/// <summary>One room of a building, one lot of a colony's facilities, or one component of a ship that people can go into.</summary>
/// <param name="Id">Its place in <see cref="InteriorMap.Rooms"/>.</param>
/// <param name="CentreM">In a ship, in the ship's own frame; of a facility, where it stands in the <see cref="Pulsar4X.Colonies.Layout.ColonyLayout"/>.</param>
public sealed record InteriorRoom(int Id, string Name, double VolumeM3, double Cover, Vec3d CentreM, RoomAir Air)
{
    /// <summary>How strongly it burns, 0 to 100.</summary>
    public double Fire { get; init; }
    /// <summary>The attackers have won when they hold every such room.</summary>
    public bool Objective { get; init; }
    /// <summary>The side that holds it: 0 the attackers, 1 the defenders.</summary>
    public int HeldBy { get; init; } = 1;
    /// <summary>Holes to the outside that air goes through and people do not.</summary>
    public double LeakM2 { get; init; }
    /// <summary>How much of what is in it is wrecked, 0 to 100. The fight goes on the same; it is what there is to repair afterwards.</summary>
    public double Damage { get; init; }
    /// <summary>What fires have wrecked of it, all beats together. In a ship its component suffers it (<see cref="ShipBoarding"/>).</summary>
    public double Burnt { get; init; }
    /// <summary>The ship's component slot that it is, or that of one installation of a colony's lot; empty for a building's room.</summary>
    public string SlotId { get; init; } = "";
    /// <summary>The ground that a colony's lot takes up, east to west and south to north; 0 for a ship's or building's room.</summary>
    public double LengthM { get; init; }
    public double WidthM { get; init; }
    /// <summary>For a facility of a saved colony layout, the heading of <see cref="LengthM"/>, radians counter-clockwise from east; 0 otherwise.</summary>
    public double HeadingRad { get; init; }
    /// <summary>The saved layout's plot it stands on (<see cref="Pulsar4X.Colonies.Layout.ColonyPlot.Id"/>); empty without a saved layout.</summary>
    public string PlotId { get; init; } = "";
}

/// <summary>A door or a wall between two rooms, or between a room and the outside.</summary>
/// <param name="Id">Its place in <see cref="InteriorMap.Passages"/>.</param>
/// <param name="RoomA">A room, or <see cref="InteriorMap.Outside"/>.</param>
/// <param name="AreaM2">Of its opening; for a wall that is whole, the most that a breach opens.</param>
public sealed record InteriorPassage(int Id, int RoomA, int RoomB, PassageKind Kind, PassageState State, double AreaM2, double HitPoints, double MostHitPoints)
{
    /// <summary>Where it is, and where a charge against it lies.</summary>
    public Vec3d AtM { get; init; }

    /// <summary>Air and shots go through.</summary>
    [JsonIgnore] public bool IsOpen => State is PassageState.Open or PassageState.Breached;
    [JsonIgnore] public bool LeadsOutside => RoomA == InteriorMap.Outside || RoomB == InteriorMap.Outside;

    public int Beyond(int room) => room == RoomA ? RoomB : RoomA;

    /// <summary>Whether people of a side go through it as it is. The defenders have the keys.</summary>
    public bool LetsThrough(int side) => State is PassageState.Open or PassageState.Breached or PassageState.Closed || side == 1 && Kind == PassageKind.Door;
}

/// <summary>The rooms of a ship or building, what joins them, and the air outside.</summary>
public sealed record InteriorMap(IReadOnlyList<InteriorRoom> Rooms, IReadOnlyList<InteriorPassage> Passages, RoomAir OutsideAir)
{
    /// <summary>Stands for a room wherever a room is named.</summary>
    public const int Outside = -1;

    /// <summary>A colony's roads and bridges, as its colony layout has them, in the frame of the rooms' centres; empty for a ship or a building of the data.</summary>
    public IReadOnlyList<InteriorRoad> Roads { get; init; } = Array.Empty<InteriorRoad>();

    /// <summary>A colony's roads from its saved layout, curved and bridged, colony frame; empty without one (then <see cref="Roads"/> has them).</summary>
    public IReadOnlyList<InteriorWay> Ways { get; init; } = Array.Empty<InteriorWay>();

    /// <summary>The river through the colony, as its colony layout has it, or null.</summary>
    public InteriorRoad? River { get; init; }

    /// <summary>The doors and walls round a room, or those of the hull or outer wall.</summary>
    public IEnumerable<InteriorPassage> Around(int room) => Passages.Where(p => p.RoomA == room || p.RoomB == room);

    /// <summary>Whether a wall or door of the room has the outside on its other side.</summary>
    public bool IsOnHull(int room) => Around(room).Any(p => p.LeadsOutside);

    /// <summary>What is wrong with it, or null when it can be fought in.</summary>
    public string? Problem()
    {
        if (Rooms.Where((r, i) => r.Id != i || !(r.VolumeM3 > 0) || !(r.Cover is >= 0 and <= 1)).FirstOrDefault() is { } room)
            return $"the room '{room.Name}' needs its place in the list for an id, a volume, and cover from 0 to 1";
        if (!Rooms.Any(r => r.Objective))
            return "it has no objective";
        bool IsPlace(int id) => id == Outside || id >= 0 && id < Rooms.Count;
        if (Passages.Where((p, i) => p.Id != i || !IsPlace(p.RoomA) || !IsPlace(p.RoomB) || p.RoomA == p.RoomB || !(p.AreaM2 > 0)).FirstOrDefault() is { } passage)
            return $"passage {passage.Id} needs its place in the list for an id, two different ends, and an area";
        if (Passages.FirstOrDefault(p => p.Kind == PassageKind.Bulkhead && p.State is PassageState.Open or PassageState.Closed) is { } wall)
            return $"passage {wall.Id} is a bulkhead, which has no door to open";
        return Passages.Any(p => p.LeadsOutside) ? null : "nothing leads into it from the outside";
    }
}
