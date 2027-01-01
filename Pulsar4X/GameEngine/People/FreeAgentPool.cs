using System;
using System.Collections.Generic;
using System.Linq;
using GameEngine.People;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Extensions;
using Pulsar4X.Interfaces;
using Pulsar4X.Factions;
using Pulsar4X.Ships;
using Pulsar4X.Technology;

namespace Pulsar4X.People;

/// <summary>
/// Marks a dismissed named leader (<see cref="CommanderDB"/>) who is waiting in the free-agent pool. The person keeps
/// their entity, skills and face; they belong to nobody (<see cref="Game.NeutralFactionId"/>) until a faction hires them,
/// or they retire once <see cref="RetiresOn"/> passes.
/// </summary>
public class FreeAgentDB : BaseDataBlob
{
    /// <summary>How long a dismissed leader waits for a new employer before retiring.</summary>
    public const double HangAroundYears = 2;

    /// <summary>The faction that dismissed them.</summary>
    [JsonProperty] public int FormerFactionId { get; internal set; } = -1;

    [JsonProperty] public DateTime DismissedOn { get; internal set; }

    /// <summary>When they leave the pool for good.</summary>
    [JsonProperty] public DateTime RetiresOn { get; internal set; }

    [JsonConstructor]
    public FreeAgentDB() { }

    public FreeAgentDB(int formerFactionId, DateTime dismissedOn)
    {
        FormerFactionId = formerFactionId;
        DismissedOn = dismissedOn;
        RetiresOn = dismissedOn.AddDays(365.25 * HangAroundYears);
    }

    public FreeAgentDB(FreeAgentDB other)
    {
        FormerFactionId = other.FormerFactionId;
        DismissedOn = other.DismissedOn;
        RetiresOn = other.RetiresOn;
    }

    public override object Clone() => new FreeAgentDB(this);
}

/// <summary>
/// Dismissing named leaders (administrators, captains, scientists and lab technicians, ground officers) and the
/// free-agent pool they wait in. A dismissal is clean: every seat and assignment is vacated, the person leaves the
/// faction's roster at once (named leaders have no separate salary line, so the roster is their payroll), with no
/// severance and no grudge. They wait <see cref="FreeAgentDB.HangAroundYears"/> game years, and can be hired by the
/// faction that dismissed them, by the player, or by a faction friendly both ways with the one that dismissed them.
/// A newly chartered NPC company takes its administrators from the pool before generating new ones.
/// </summary>
public static class FreeAgentPool
{
    static IEnumerable<EntityManager> Managers(Game game)
    {
        yield return game.GlobalManager;
        foreach (var system in game.Systems)
            yield return system;
    }

    static DateTime Now(Game game) => game.TimePulse.GameGlobalDateTime;

    /// <summary>Everyone waiting in the pool now, expired ones left out.</summary>
    public static List<Entity> All(Game game)
    {
        var now = Now(game);
        var list = new List<Entity>();
        foreach (var manager in Managers(game))
            foreach (var person in manager.GetAllEntitiesWithDataBlob<FreeAgentDB>())
                if (person.IsValid && person.HasDataBlob<CommanderDB>() && person.TryGetDataBlob<FreeAgentDB>(out var free)
                    && free.RetiresOn > now)
                    list.Add(person);
        return list;
    }

    /// <summary>The free agents <paramref name="viewerFactionId"/> may see and hire.</summary>
    public static List<Entity> VisibleTo(Game game, int viewerFactionId)
        => All(game).Where(p => p.TryGetDataBlob<FreeAgentDB>(out var free) && CanHire(game, viewerFactionId, free.FormerFactionId)).ToList();

    /// <summary>
    /// Who may hire someone dismissed by <paramref name="formerFactionId"/>: that faction itself, a human player
    /// (<see cref="Game.IsHumanFaction"/>), and any faction friendly both ways with the former employer.
    /// </summary>
    public static bool CanHire(Game game, int viewerFactionId, int formerFactionId)
        => viewerFactionId == formerFactionId
           || game.IsHumanFaction(viewerFactionId)
           || Workforce.FriendlyBothWays(game, viewerFactionId, formerFactionId);

    /// <summary>
    /// Dismisses one of the faction's named leaders into the free-agent pool. Null on success, otherwise why not.
    /// </summary>
    public static string? Dismiss(Game game, Entity faction, Entity person)
    {
        if (!person.IsValid || !person.TryGetDataBlob<CommanderDB>(out var db))
            return "That is not a named leader.";
        if (person.HasDataBlob<FreeAgentDB>())
            return "That person is already a free agent.";
        if (person.FactionOwnerID != faction.Id)
            return "That person is not in your service.";
        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return "Unknown faction.";

        VacateAll(game, person, db);
        info.Commanders.Remove(person);
        person.FactionOwnerID = Game.NeutralFactionId;
        var now = Now(game);
        person.SetDataBlob(new FreeAgentDB(faction.Id, now));

        game.Events.Publish(Event.Create(
            EventType.CrewLosses,
            now,
            $"{db.Name} has been dismissed and is looking for a new employer",
            faction.Id,
            person.Manager?.ManagerID,
            person.Id));
        return null;
    }

    /// <summary>Hires a free agent into <paramref name="faction"/>, unassigned. Null on success, otherwise why not.</summary>
    public static string? Hire(Game game, Entity faction, int personId)
    {
        Expire(game);
        if (!game.GlobalManager.TryGetGlobalEntityById(personId, out var person) || !person.IsValid
            || !person.TryGetDataBlob<FreeAgentDB>(out var free) || !person.TryGetDataBlob<CommanderDB>(out var db))
            return "That free agent is no longer available.";
        if (!CanHire(game, faction.Id, free.FormerFactionId))
            return "That free agent is not looking for work with your faction.";
        Take(game, faction, person, db);
        return null;
    }

    /// <summary>Moves a free agent onto a faction's roster, unassigned.</summary>
    static void Take(Game game, Entity faction, Entity person, CommanderDB db)
    {
        person.RemoveDataBlob<FreeAgentDB>();
        person.FactionOwnerID = faction.Id;
        db.AssignedTo = -1;
        if (faction.TryGetDataBlob<FactionInfoDB>(out var info) && !info.Commanders.Contains(person))
            info.Commanders.Add(person);
    }

    /// <summary>
    /// Takes one free agent of <paramref name="type"/> for a newly founded NPC faction, preferring one dismissed by its
    /// sponsor. Null when the pool has none of that type.
    /// </summary>
    public static Entity? ClaimForNewFaction(Game game, Entity faction, CommanderTypes type, int sponsorFactionId = -1)
    {
        Expire(game);
        var candidates = All(game)
            .Where(p => p.TryGetDataBlob<CommanderDB>(out var db) && db.Type == type)
            .OrderBy(p => p.TryGetDataBlob<FreeAgentDB>(out var free) && free.FormerFactionId == sponsorFactionId ? 0 : 1)
            .ThenBy(p => p.TryGetDataBlob<FreeAgentDB>(out var free) ? free.DismissedOn : DateTime.MaxValue)
            .ToList();
        if (candidates.Count == 0)
            return null;
        var person = candidates[0];
        if (!person.TryGetDataBlob<CommanderDB>(out var claimed)) return null;
        Take(game, faction, person, claimed);
        return person;
    }

    /// <summary>Retires free agents whose hang-around window has passed. Returns how many retired.</summary>
    public static int Expire(Game game)
    {
        var now = Now(game);
        int retired = 0;
        foreach (var manager in Managers(game).ToList())
        {
            foreach (var person in manager.GetAllEntitiesWithDataBlob<FreeAgentDB>().ToList())
            {
                if (!person.IsValid || !person.TryGetDataBlob<FreeAgentDB>(out var free) || free.RetiresOn > now)
                    continue;
                person.Destroy();
                retired++;
            }
        }
        return retired;
    }

    /// <summary>Clears every seat, post, lab chair, flag seat and academy course the person holds.</summary>
    public static void VacateAll(Game game, Entity person, CommanderDB db)
    {
        int id = person.Id;
        IndustrySeat.ClearOnRemoval(person);
        MarketSeat.ClearOnRemoval(person);

        foreach (var manager in Managers(game))
        {
            foreach (var ship in manager.GetAllEntitiesWithDataBlob<ShipInfoDB>())
            {
                if (ship.TryGetDataBlob<ShipInfoDB>(out var shipInfo) && shipInfo.CommanderID == id)
                    shipInfo.CommanderID = -1;
            }
            foreach (var flag in manager.GetAllEntitiesWithDataBlob<FlagBridgeDB>())
            {
                if (flag.TryGetDataBlob<FlagBridgeDB>(out var flagDB) && flagDB.FlagOfficerID == id)
                    FlagBridgeDB.Unseat(flag, flagDB);
            }
            foreach (var admin in manager.GetAllEntitiesWithDataBlob<AdminSpaceDB>())
            {
                if (!admin.TryGetDataBlob<AdminSpaceDB>(out var adminDB)) continue;
                foreach (var seat in adminDB.CommanderSeats)
                {
                    if (seat.CommanderID == id)
                    {
                        seat.CommanderID = -1;
                        seat.Commander = null;
                    }
                }
            }
            foreach (var lab in manager.GetAllEntitiesWithDataBlob<ResearcherDB>())
            {
                if (lab.TryGetDataBlob<ResearcherDB>(out var researcher) && researcher.ScientistId == id)
                    researcher.ScientistId = -1;
            }
            foreach (var colony in manager.GetAllEntitiesWithDataBlob<NavalAcademyDB>())
            {
                if (!colony.TryGetDataBlob<NavalAcademyDB>(out var academy)) continue;
                for (int i = 0; i < academy.Academies.Count; i++)
                {
                    var row = academy.Academies[i];
                    NavalAcademyCourse.FoldLegacy(ref row);
                    row.Cohorts.RemoveAll(c => c.Kind == AcademyCourseKind.Command && c.OfficerId == id);
                    academy.Academies[i] = row;
                }
            }
        }

        // Officer seats other than an acting captain's chair (cleared above through CommanderID).
        OfficerSeatsDB.ClearSeatsOf(game, id);
        db.AssignedTo = -1;
    }
}

/// <summary>Daily: retires free agents whose hang-around window has passed.</summary>
public class FreeAgentExpiryProcessor : IFullRateHotloopProcessor
{
    public TimeSpan RunFrequency { get; } = TimeSpan.FromDays(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.FromHours(6);
    public Type GetParameterType { get; } = typeof(FreeAgentDB);

    public void Init(Game game) { }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if (entity.IsValid && entity.TryGetDataBlob<FreeAgentDB>(out var free)
            && free.RetiresOn <= entity.StarSysDateTime)
            entity.Destroy();
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var people = manager.GetAllEntitiesWithDataBlob<FreeAgentDB>().ToList();
        foreach (var person in people)
            ProcessEntity(person, deltaSeconds);
        return people.Count;
    }
}
