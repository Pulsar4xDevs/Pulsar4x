using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.JumpPoints;
using Pulsar4X.People;

namespace GameEngine.Engine.Orders;

/// <summary>How much trouble an officer expects, 0 to 1, and why, for the player to read. The reason is empty when there is none.</summary>
public readonly record struct ExpectedThreat(double Level, bool Missiles, string Reason);

/// <summary>
/// What a faction knows about its enemies (<see cref="FactionInfoDB.Intel"/>: where hostile ships were seen, and what they
/// shot with) and what an officer has been through (<see cref="CommanderDB.CombatMemory"/>: fights, ships lost, enemies
/// beaten). Both are <see cref="MemoryBook"/>s, so they fade unless it happens again. Read when a fleet sizes its escorts.
/// </summary>
/// <remarks>Systems run on their own threads and share a faction's book, so every access locks the book.</remarks>
public static class CombatIntel
{
    const int MaxFactionEntries = 64;
    const int MaxOfficerEntries = 16;

    /// <summary>Sightings in a system next door count this much.</summary>
    const double NextDoor = 0.5;

    /// <summary>From here on the officer changes the plan for it and says so.</summary>
    public const double Worrying = 0.25;

    // ------------------------------------------------------------------ write

    /// <summary>The faction's sensors picked up a hostile ship.</summary>
    public static void NoteSighting(Entity faction, Entity ship, DateTime at)
    {
        if (faction.TryGetDataBlob<FactionInfoDB>(out var info))
            Remember(info.Intel, MemoryKind.HostileSeen, at, MaxFactionEntries, ship.FactionOwnerID, ship.Manager.ManagerID);
    }

    /// <summary>The ship's captain and the Flag Officer over it. Asked before a hit is applied: a destroyed ship has neither.</summary>
    internal static List<CommanderDB> OfficersOver(Entity ship)
    {
        var officers = new List<CommanderDB>();
        if (CommanderSkills.TryGetCommander(ship, out _, out var captain))
            officers.Add(captain);
        if (CommandGate.HoldingFleetOf(ship) is { } fleet && CommandGate.FlagHolderOf(fleet, out _) is { } holder
            && CommandGate.TryGetFlagOfficer(holder, out _, out var flag) && !officers.Contains(flag))
            officers.Add(flag);
        return officers;
    }

    /// <summary>
    /// A ship was hit. Its faction learns where the attacker is and what it shoots with, and the officers on both sides
    /// remember the fight. Hits on one day are one fight; a ship destroyed always counts.
    /// </summary>
    internal static void NoteHit(Game game, int victimFactionId, string systemId, List<CommanderDB> victims, Entity? attacker,
        IReadOnlyList<DamageEvent> events, bool destroyed, DateTime at)
    {
        if (attacker == null || attacker.FactionOwnerID == victimFactionId)
            return;
        int enemy = attacker.FactionOwnerID;
        if (game.Factions.TryGetValue(victimFactionId, out var faction) && faction.TryGetDataBlob<FactionInfoDB>(out var info))
        {
            Remember(info.Intel, MemoryKind.HostileSeen, at, MaxFactionEntries, enemy, systemId);
            Remember(info.Intel, MemoryKind.WeaponSeen, at, MaxFactionEntries, enemy, WeaponOf(events));
        }
        foreach (var officer in victims)
        {
            Remember(officer.CombatMemory, MemoryKind.Fought, at, MaxOfficerEntries, enemy, systemId);
            if (destroyed)
                Remember(officer.CombatMemory, MemoryKind.ShipLost, at, MaxOfficerEntries, enemy, systemId, always: true);
        }
        foreach (var officer in OfficersOver(attacker))
        {
            Remember(officer.CombatMemory, MemoryKind.Fought, at, MaxOfficerEntries, victimFactionId, systemId);
            if (destroyed)
                Remember(officer.CombatMemory, MemoryKind.EnemyBeaten, at, MaxOfficerEntries, victimFactionId, systemId, always: true);
        }
    }

    public const string Missiles = "missiles";

    static string WeaponOf(IReadOnlyList<DamageEvent> events)
        => events.Any(e => e is BlastHit) ? Missiles
            : events.All(e => e is BeamHit) ? "beams"
            : events.All(e => e is KineticHit) ? "guns"
            : "mixed weapons";

    static void Remember(MemoryBook book, MemoryKind kind, DateTime at, int max, int enemy, string text, bool always = false)
    {
        lock (book)
        {
            if (!always && book.Find(kind, -1, enemy, text) is { } entry && (at - entry.At).TotalDays < 1)
                return;
            book.Remember(kind, at, max, -1, enemy, text);
        }
    }

    // ------------------------------------------------------------------ read

    /// <summary>
    /// What the officer expects in the fleet's system: hostile ships seen here lately, or next door (half as much), more
    /// after ships lost under their command and less after enemies beaten. A bold officer halves what others have seen.
    /// </summary>
    public static ExpectedThreat Expect(Entity fleet, CommanderDB? officer, DateTime now)
    {
        if (!fleet.Manager.Game.Factions.TryGetValue(fleet.FactionOwnerID, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info))
            return default;

        double here = Strongest(info.Intel, MemoryKind.HostileSeen, now, fleet.Manager.ManagerID);
        double near = 0;
        foreach (var gate in fleet.Manager.GetAllEntitiesWithDataBlob<JumpPointDB>())
        {
            if (gate.TryGetDataBlob<JumpPointDB>(out var jump) && jump.IsDiscovered.Contains(fleet.FactionOwnerID) && jump.DestinationId > 0
                && fleet.Manager.TryGetGlobalEntityById(jump.DestinationId, out var far) && far.Manager != null)
                near = Math.Max(near, NextDoor * Strongest(info.Intel, MemoryKind.HostileSeen, now, far.Manager.ManagerID));
        }

        double level = Math.Max(here, near) * (OfficerDoctrine.Of(officer).Bold ? 0.5 : 1);
        double lost = 0;
        if (officer != null)
        {
            lost = Strongest(officer.CombatMemory, MemoryKind.ShipLost, now);
            level += 0.5 * lost + 0.25 * Strongest(officer.CombatMemory, MemoryKind.Fought, now)
                - 0.5 * Strongest(officer.CombatMemory, MemoryKind.EnemyBeaten, now);
        }
        level = Math.Clamp(level, 0, 1);
        if (level < Worrying)
            return new ExpectedThreat(level, false, "");

        string weapon = "";
        lock (info.Intel)
            weapon = info.Intel.Strongest(MemoryKind.WeaponSeen, now) is { } seen && MemoryBook.StrengthOf(seen, now) >= Worrying ? seen.Text : "";
        string reason = weapon.Length > 0 ? $"The last enemy we met carried {weapon}"
            : here >= Worrying ? "Hostile ships have been seen in this system"
            : near >= Worrying ? "Hostile ships have been seen next door"
            : lost >= Worrying ? "I have lost ships to an ambush before"
            : "I have been shot at lately";
        return new ExpectedThreat(level, weapon == Missiles, reason);
    }

    static double Strongest(MemoryBook book, MemoryKind kind, DateTime now, string? text = null)
    {
        lock (book)
            return book.Strongest(kind, now, text: text) is { } entry ? MemoryBook.StrengthOf(entry, now) : 0;
    }
}
