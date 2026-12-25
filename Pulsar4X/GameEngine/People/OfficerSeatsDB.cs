using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.Engine.Orders;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace GameEngine.People;

/// <summary>One officer seat in one room.</summary>
public class OfficerSeat
{
    /// <summary>The seat's number on its entity; never used again after the room goes.</summary>
    [JsonProperty] public int Id { get; internal set; }
    [JsonProperty] public OfficerSeatRole Role { get; internal set; }
    /// <summary>The <see cref="ComponentInstance.UniqueID"/> of the room.</summary>
    [JsonProperty] public string RoomId { get; internal set; } = "";
    /// <summary>The officer's entity id, or -1 for an empty seat.</summary>
    [JsonProperty] public int OfficerID { get; internal set; } = -1;
}

/// <summary>
/// The officer seats of a ship, station or colony, by room (docs/design/officer-seats.md). A role is run from one seat only, its
/// active seat: the first installed one whose room works. The other seats of that role are backups and give nothing until it is lost.
/// <para>The acting captain stays <see cref="ShipInfoDB.CommanderID"/>. The active Captain seat holds the same officer: setting the
/// CommanderID seats them there, and <see cref="RefreshCaptain"/> follows the active seat when a room is added, lost or damaged.</para>
/// </summary>
public class OfficerSeatsDB : BaseDataBlob
{
    /// <summary>XP for one piece of work in a specialist seat, and the most a game day of it gives.</summary>
    public const int WorkXp = 1;
    public const int WorkXpDailyCap = 10;

    /// <summary>In the order the rooms were installed.</summary>
    [JsonProperty] public List<OfficerSeat> Seats { get; internal set; } = new();

    [JsonProperty] int _nextSeatId = 1;

    [JsonConstructor]
    public OfficerSeatsDB() { }

    public OfficerSeatsDB(OfficerSeatsDB other)
    {
        Seats = other.Seats.Select(s => new OfficerSeat { Id = s.Id, Role = s.Role, RoomId = s.RoomId, OfficerID = s.OfficerID }).ToList();
        _nextSeatId = other._nextSeatId;
    }

    public override object Clone() => new OfficerSeatsDB(this);

    // ---------------- rooms ----------------

    internal void AddRoom(ComponentInstance room, IEnumerable<OfficerSeatRole> roles)
    {
        foreach (var role in roles)
            Seats.Add(new OfficerSeat { Id = _nextSeatId++, Role = role, RoomId = room.UniqueID });
    }

    internal void RemoveRoom(Entity holder, ComponentInstance room)
    {
        var lost = Seats.Where(s => s.RoomId == room.UniqueID).ToList();
        Seats.RemoveAll(s => s.RoomId == room.UniqueID);
        if (holder.HasDataBlob<ColonyInfoDB>())
        {
            if (Seats.All(s => s.Role != OfficerSeatRole.Market))
                MarketSeat.SeatLost(holder);
            if (Seats.All(s => s.Role != OfficerSeatRole.Industry))
                IndustrySeat.SeatLost(holder);
        }
        holder.TryGetDataBlob<ShipInfoDB>(out var ship);
        int captain = ship?.CommanderID ?? -1;
        foreach (var seat in lost)
            if (seat.OfficerID >= 0 && seat.OfficerID != captain)
                Release(holder, seat.OfficerID);
        if (ship == null || captain < 0 || lost.All(s => s.OfficerID != captain))
            return;

        if (Seats.Any(s => s.Role == OfficerSeatRole.Captain))
        {
            // The backup's officer takes over; an empty backup takes the captain whose bridge is gone.
            RefreshCaptain(holder);
            if (ship.CommanderID != captain)
                Release(holder, captain);
        }
        else if (HasOtherRoom(holder, room))
        {
            // The ship keeps its helm in another room, but no one can captain it.
            ship.CommanderID = -1;
            Release(holder, captain);
        }
        // With no room left at all the ship is a wreck, or in a yard having its only bridge changed: the captain stays with it.
    }

    static bool HasOtherRoom(Entity holder, ComponentInstance room)
        => holder.TryGetDataBlob<ComponentInstancesDB>(out var instances)
           && instances.AllComponents.Values.Any(part => part != room && part.Design != null && ShipCrew.IsBridge(part.Design));

    /// <summary>The officer is out of their seat on <paramref name="holder"/> and free to be seated again.</summary>
    internal static void Release(Entity holder, int officerId)
    {
        if (holder.Manager != null && holder.Manager.TryGetGlobalEntityById(officerId, out var officer)
            && officer.TryGetDataBlob<CommanderDB>(out var commander) && commander.AssignedTo == holder.Id)
            commander.AssignedTo = -1;
    }

    public static bool RoomWorks(Entity holder, OfficerSeat seat)
        => holder.TryGetDataBlob<ComponentInstancesDB>(out var instances)
           && instances.AllComponents.TryGetValue(seat.RoomId, out var room) && room.IsWorking;

    /// <summary>True for a room a captain can run the ship from. A bridge with no seat list (another mod's) has a Captain seat.</summary>
    public static bool HasCaptainSeat(ComponentDesign design)
        => design.TryGetAttribute<OfficerSeatsAtb>(out var seats)
            ? seats.Seats.Contains(OfficerSeatRole.Captain)
            : design.HasAttribute<AdminSpaceAtb>();

    // ---------------- the active seat ----------------

    /// <summary>The seat the role is run from now: the first whose room works. Null when there is none.</summary>
    public static OfficerSeat? ActiveSeat(Entity holder, OfficerSeatRole role)
        => holder.TryGetDataBlob<OfficerSeatsDB>(out var db)
            ? db.Seats.FirstOrDefault(s => s.Role == role && RoomWorks(holder, s))
            : null;

    /// <summary>
    /// Why no one can run a colony's <see cref="OfficerSeatRole.Market"/> or <see cref="OfficerSeatRole.Industry"/> now, or null when
    /// it has a working seat for that head. The head is held in <see cref="MarketSeatDB"/> or <see cref="IndustrySeatDB"/>, not in
    /// <see cref="OfficerSeat.OfficerID"/>, so they go on from a backup seat by themselves.
    /// </summary>
    public static string? HeadSeatRefusal(Entity colony, OfficerSeatRole role)
    {
        if (ActiveSeat(colony, role) != null)
            return null;
        return colony.TryGetDataBlob<OfficerSeatsDB>(out var db) && db.Seats.Any(s => s.Role == role)
            ? $"The Colony Admin with this colony's {role} seat is too damaged to work."
            : $"This colony has no {role} seat. Build a Colony Admin with {(role == OfficerSeatRole.Industry ? "an" : "a")} {role} seat.";
    }

    /// <summary>The officer running the role now, or null: no working seat, or no one in the active one. A backup's officer does not count.</summary>
    public static Entity? GetActiveOfficer(Entity holder, OfficerSeatRole role)
    {
        int id = ActiveSeat(holder, role)?.OfficerID ?? -1;
        return id >= 0 && holder.Manager != null && holder.Manager.TryGetGlobalEntityById(id, out var officer)
               && officer.HasDataBlob<CommanderDB>() ? officer : null;
    }

    /// <summary>The skill domain a role uses, or null for none.</summary>
    public static SkillDomain? DomainOf(OfficerSeatRole role) => role switch
    {
        OfficerSeatRole.Captain => SkillDomain.Command,
        OfficerSeatRole.Sensors => SkillDomain.Sensors,
        OfficerSeatRole.Weapons => SkillDomain.Weapons,
        OfficerSeatRole.Engineering => SkillDomain.Engineering,
        OfficerSeatRole.Market => SkillDomain.Trade,
        OfficerSeatRole.Industry => SkillDomain.Industry,
        _ => null,
    };

    /// <summary>The active officer's points in the role's domain; 0 with no active officer.</summary>
    public static int GetActiveSkillLevel(Entity holder, OfficerSeatRole role)
        => DomainOf(role) is SkillDomain domain && GetActiveOfficer(holder, role) is Entity officer
           && officer.TryGetDataBlob<CommanderDB>(out var db) ? CommanderSkills.Get(db, domain) : 0;

    /// <summary>The role's multiplier: 1 with no active officer or at skill 0, 2 at skill 100 (<see cref="CommanderSkills.Quality"/>).</summary>
    public static float GetActiveQuality(Entity holder, OfficerSeatRole role)
        => DomainOf(role) is SkillDomain domain && GetActiveOfficer(holder, role) is Entity officer
           && officer.TryGetDataBlob<CommanderDB>(out var db) ? CommanderSkills.Quality(db, domain) : 1f;

    // Hooks for the systems that will use the specialists. Nothing reads them yet: ships have no repair processor, and how much an
    // officer adds to sensors and gunnery is a balance choice still to be made.

    /// <summary>How much faster the Engineering officer makes repairs aboard.</summary>
    public static float RepairMultiplier(Entity holder) => GetActiveQuality(holder, OfficerSeatRole.Engineering);

    /// <summary>How much better the Weapons officer makes fire control and gunnery.</summary>
    public static float GunneryMultiplier(Entity holder) => GetActiveQuality(holder, OfficerSeatRole.Weapons);

    /// <summary>How much better the Sensors officer makes the sensor watch.</summary>
    public static float SensorMultiplier(Entity holder) => GetActiveQuality(holder, OfficerSeatRole.Sensors);

    /// <summary>The active officer learns from one piece of the role's work, up to <see cref="WorkXpDailyCap"/> points a game day.</summary>
    public static void GrantWorkXp(Entity holder, OfficerSeatRole role, DateTime at)
    {
        if (DomainOf(role) is SkillDomain domain && GetActiveOfficer(holder, role) is Entity officer
            && officer.TryGetDataBlob<CommanderDB>(out var db))
            CommanderSkills.GrantDaily(db, domain, at, WorkXp, WorkXpDailyCap);
    }

    // ---------------- the captain ----------------

    /// <summary>The Captain seat <see cref="ShipInfoDB.CommanderID"/> stands for: the active one, else the first while none works.</summary>
    public static OfficerSeat? CaptainSeat(Entity ship)
        => ActiveSeat(ship, OfficerSeatRole.Captain)
           ?? (ship.TryGetDataBlob<OfficerSeatsDB>(out var db) ? db.Seats.FirstOrDefault(s => s.Role == OfficerSeatRole.Captain) : null);

    /// <summary>Puts the ship's new <see cref="ShipInfoDB.CommanderID"/> (or no one, -1) in its Captain seat.</summary>
    internal static void SeatCaptain(Entity ship, int officerId)
    {
        // A ship still being created has no manager and no rooms yet.
        if (ship.Manager == null || !ship.TryGetDataBlob<OfficerSeatsDB>(out var db) || CaptainSeat(ship) is not OfficerSeat seat)
            return;
        if (officerId >= 0)
            foreach (var other in db.Seats)
                if (other.OfficerID == officerId)
                    other.OfficerID = -1;
        seat.OfficerID = officerId;
    }

    /// <summary>
    /// Makes the officer in the active Captain seat the acting captain. When that seat is empty the captain moves to it, so a captain
    /// whose bridge is knocked out goes on from a free backup. Called when a room is added, lost or damaged.
    /// </summary>
    public static void RefreshCaptain(Entity ship)
    {
        if (!ship.TryGetDataBlob<ShipInfoDB>(out var info) || CaptainSeat(ship) is not OfficerSeat active)
            return;
        if (active.OfficerID < 0)
            SeatCaptain(ship, info.CommanderID);
        else if (active.OfficerID != info.CommanderID)
            info.CommanderID = active.OfficerID;
    }

    // ---------------- officers ----------------

    /// <summary>Everyone in a seat on the ship, station or colony, the captain included.</summary>
    public static List<int> OfficersOn(Entity holder)
    {
        var ids = new List<int>();
        if (holder.TryGetDataBlob<ShipInfoDB>(out var ship) && ship.CommanderID >= 0)
            ids.Add(ship.CommanderID);
        if (holder.TryGetDataBlob<OfficerSeatsDB>(out var db))
            foreach (var seat in db.Seats)
                if (seat.OfficerID >= 0 && !ids.Contains(seat.OfficerID))
                    ids.Add(seat.OfficerID);
        return ids;
    }

    /// <summary>
    /// Empties every seat the officer holds, on any ship, station or colony, and returns the holders vacated. An acting captain's
    /// chair is left alone: clear that through <see cref="ShipInfoDB.CommanderID"/>.
    /// </summary>
    public static List<Entity> ClearSeatsOf(Game game, int officerId)
    {
        var vacated = new List<Entity>();
        var managers = new List<EntityManager> { game.GlobalManager };
        managers.AddRange(game.Systems);
        foreach (var manager in managers)
            foreach (var holder in manager.GetAllEntitiesWithDataBlob<OfficerSeatsDB>())
            {
                if (!holder.TryGetDataBlob<OfficerSeatsDB>(out var db)) throw new KeyNotFoundException(nameof(OfficerSeatsDB));
                if (holder.TryGetDataBlob<ShipInfoDB>(out var ship) && ship.CommanderID == officerId)
                    continue;
                foreach (var seat in db.Seats)
                    if (seat.OfficerID == officerId)
                    {
                        seat.OfficerID = -1;
                        vacated.Add(holder);
                    }
            }
        return vacated;
    }
}
