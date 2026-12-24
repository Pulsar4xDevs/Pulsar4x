using System;
using System.Collections.Generic;
using GameEngine.Engine.Orders;
using GameEngine.People;
using Pulsar4X.Api;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Fleets;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Comms;

/// <summary>The person (or office) a message is sent as. <see cref="EntityId"/> is -1 and <see cref="PortraitSeed"/> 0 for an office.</summary>
public sealed record CommsSpeaker(
    CommsSpeakerRole Role,
    int EntityId,
    string Name,
    string Title,
    int PortraitSeed,
    string PortraitRole,
    string PortraitSpecies)
{
    public bool IsPerson => EntityId >= 0;
}

/// <summary>
/// Picks who in the faction says a message, from its real personnel:
/// <list type="bullet">
/// <item><description>Administrator: whoever sits a city-hall chair on the colony named, else on the faction's colonies in order (the first is the home colony).</description></item>
/// <item><description>Captain: the captain of the ship named, or the Flag Officer of the fleet named, else of a fleet flagship, else of any captained ship in the faction's fleets.</description></item>
/// <item><description>ChiefScientist: the faction's first scientist commander.</description></item>
/// </list>
/// When the post is empty the message comes from an office of the faction (no portrait), so a message can always be posted.
/// </summary>
public static class CommsSpeakerResolver
{
    public static CommsSpeaker Resolve(Entity faction, CommsSpeakerRole role, Entity? about = null)
    {
        switch (role)
        {
            case CommsSpeakerRole.Administrator:
                return Administrator(faction, about) ?? Office(faction, role);
            case CommsSpeakerRole.Captain:
                return Captain(faction, about) ?? Office(faction, role);
            case CommsSpeakerRole.ChiefScientist:
                return Scientist(faction) ?? Office(faction, role);
        }
        return Office(faction, role);
    }

    /// <summary>The faction's colonies with the one named first, when it is one of them.</summary>
    static IEnumerable<Entity> ColoniesFirst(Entity faction, Entity? about)
    {
        if (about != null && about.IsValid && about.HasDataBlob<ColonyInfoDB>() && about.FactionOwnerID == faction.Id)
            yield return about;
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            yield break;
        foreach (var colony in info.Colonies)
        {
            if (colony != about)
                yield return colony;
        }
    }

    static CommsSpeaker? Administrator(Entity faction, Entity? about)
    {
        foreach (var colony in ColoniesFirst(faction, about))
        {
            if (!colony.IsValid || !colony.TryGetDataBlob<AdminSpaceDB>(out var space))
                continue;
            foreach (var seat in space.CommanderSeats)
            {
                if (TryPerson(faction, seat.CommanderID, out var person))
                    return Person(faction, CommsSpeakerRole.Administrator, person, $"Administrator of {colony.GetName(faction.Id)}");
            }
        }
        return null;
    }

    static CommsSpeaker? Captain(Entity faction, Entity? about)
    {
        if (about != null && about.IsValid && about.FactionOwnerID == faction.Id && (FlagOfficerOf(faction, about) ?? CaptainOf(faction, about)) is { } named)
            return named;
        return CaptainedShip(faction) is { } ship ? CaptainOf(faction, ship) : null;
    }

    /// <summary>
    /// The ship whose captain speaks when no ship is named: a fleet flagship with a captain, else any captained ship, in fleet order.
    /// With <paramref name="where"/>, only ships it accepts.
    /// </summary>
    public static Entity? CaptainedShip(Entity faction, Func<Entity, bool>? where = null)
    {
        if (!faction.TryGetDataBlob<FleetDB>(out var root) || root.RootDB?.Children is not { } fleets)
            return null;
        foreach (var fleet in fleets)
        {
            if (fleet.TryGetDataBlob<FleetDB>(out var fleetDB) && fleetDB.FlagShipID >= 0
                && faction.Manager!.TryGetGlobalEntityById(fleetDB.FlagShipID, out var flagship)
                && CaptainOf(faction, flagship) != null && (where == null || where(flagship)))
                return flagship;
        }
        foreach (var fleet in fleets)
        {
            if (FirstCaptained(faction, fleet, where) is { } any)
                return any;
        }
        return null;
    }

    static Entity? FirstCaptained(Entity faction, Entity node, Func<Entity, bool>? where)
    {
        if (CaptainOf(faction, node) != null && (where == null || where(node)))
            return node;
        if (node.TryGetDataBlob<FleetDB>(out var fleet))
        {
            foreach (var child in fleet.GetChildren())
            {
                if (FirstCaptained(faction, child, where) is { } inner)
                    return inner;
            }
        }
        return null;
    }

    static CommsSpeaker? FlagOfficerOf(Entity faction, Entity fleet)
    {
        if (!fleet.HasDataBlob<FleetDB>() || CommandGate.FlagHolderOf(fleet, out _) is not { } holder
            || !CommandGate.TryGetFlagOfficer(holder, out var officer, out _))
            return null;
        return Person(faction, CommsSpeakerRole.Captain, officer, $"Flag Officer, {fleet.GetName(faction.Id)}") with { PortraitRole = PortraitRoles.Captain };
    }

    static CommsSpeaker? CaptainOf(Entity faction, Entity ship)
    {
        if (!ship.IsValid || !ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo) || !TryPerson(faction, shipInfo.CommanderID, out var person))
            return null;
        // The role follows the post: a seated captain wears the captain's uniform whatever their track.
        return Person(faction, CommsSpeakerRole.Captain, person, $"Captain, {ship.GetName(faction.Id)}") with { PortraitRole = PortraitRoles.Captain };
    }

    static CommsSpeaker? Scientist(Entity faction)
    {
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return null;
        foreach (var person in info.Commanders)
        {
            if (person.IsValid && person.TryGetDataBlob<CommanderDB>(out var db) && db.Type == CommanderTypes.Scientist)
                return Person(faction, CommsSpeakerRole.ChiefScientist, person, "Chief Scientist");
        }
        return null;
    }

    static bool TryPerson(Entity faction, int id, out Entity person)
    {
        person = Entity.InvalidEntity;
        if (id < 0 || faction.Manager == null || !faction.Manager.TryGetGlobalEntityById(id, out var found))
            return false;
        if (!found.IsValid || !found.HasDataBlob<CommanderDB>())
            return false;
        person = found;
        return true;
    }

    static CommsSpeaker Person(Entity faction, CommsSpeakerRole role, Entity person, string title)
        => new(role, person.Id, (person.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Name, title,
            Portraits.SeedOf(person), Portraits.RoleOf(person), Portraits.PackFor(person, faction.Id));

    /// <summary>The office that speaks when no one holds the post.</summary>
    public static CommsSpeaker Office(Entity faction, CommsSpeakerRole role)
    {
        string factionName = faction.GetName(faction.Id);
        string name = role switch
        {
            CommsSpeakerRole.Administrator => "Colonial Administration",
            CommsSpeakerRole.Captain => "Fleet Operations",
            CommsSpeakerRole.ChiefScientist => "Science Directorate",
            _ => "Operations",
        };
        return new CommsSpeaker(role, -1, name, factionName, 0, PortraitRoles.Civilian, Portraits.DefaultPack);
    }
}
