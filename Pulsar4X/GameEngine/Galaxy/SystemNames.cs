using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Factions.Ai;
using Pulsar4X.JumpPoints;
using Pulsar4X.Names;
using Pulsar4X.Thrumbrood;

namespace Pulsar4X.Galaxy;

/// <summary>
/// Each faction's own names for star systems (on the system's <see cref="NameDB"/>, by faction id). Jon (30 Dec 2026):
/// "On discovering, pop up with an autoname already filled in." When a player faction's first ship enters a generated
/// system, the system joins <see cref="FactionInfoDB.SystemsToName"/>; the client offers the generated name, and the
/// answer (a name, or none to keep it) leaves the queue. Pre-made systems (Sol, Alpha Centauri, Canopus) and NPCs are
/// never asked.
/// </summary>
public static class SystemNames
{
    /// <summary>A system the lazy galaxy generated, not an anchored (pre-made) one.</summary>
    public static bool IsGenerated(Game game, StarSystem system)
        => game.Galaxy?.GraphIdOf(system) is int graphId && graphId >= 0;

    /// <summary>The faction's first ship entered <paramref name="system"/>: ask the player to name it, if it is generated.</summary>
    internal static void Entered(Game game, Entity faction, FactionInfoDB info, StarSystem system)
    {
        if (!IsGenerated(game, system) || info.SystemsToName.Contains(system.ManagerID))
            return;
        // NPCs keep the generated names.
        if (faction.Id == game.GameMasterFaction?.Id || info.AutoHires || info.NpcEconomy
            || faction.HasDataBlob<FactionAiDB>() || faction.HasDataBlob<ThrumbroodFactionDB>())
            return;
        info.SystemsToName.Add(system.ManagerID);
    }

    /// <summary>The player answered the prompt for <paramref name="system"/>: a name, or null or blank to keep the one it has.</summary>
    public static void Answer(Game game, int factionId, FactionInfoDB info, StarSystem system, string? name)
    {
        info.SystemsToName.Remove(system.ManagerID);
        if (!string.IsNullOrWhiteSpace(name))
            Rename(game, factionId, system, name.Trim());
    }

    /// <summary>
    /// The faction's name for <paramref name="system"/> becomes <paramref name="name"/>. Its stars and bodies, named after
    /// the system ("Old A", "Old A - 2"), and the jump points leading there ("Old Jump Point") follow, for this faction
    /// only. A name the player gave one of those itself is kept.
    /// </summary>
    public static void Rename(Game game, int factionId, StarSystem system, string name)
    {
        string old = system.NameDB.GetName(factionId);
        if (old == name)
            return;
        system.NameDB.SetName(factionId, name);
        foreach (var entity in system.GetAllEntitiesWithDataBlob<NameDB>())
        {
            if (!entity.HasDataBlob<StarInfoDB>() && !entity.HasDataBlob<SystemBodyInfoDB>())
                continue;
            if (!entity.TryGetDataBlob<NameDB>(out var names))
                continue;
            string current = names.GetName(factionId);
            if (current == old)
                names.SetName(factionId, name);
            else if (current.StartsWith(old + " ", System.StringComparison.Ordinal))
                names.SetName(factionId, name + current.Substring(old.Length));
        }
        JumpPointNames.SystemRenamed(game, factionId, system, old);
    }
}
