using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Names;

namespace Pulsar4X.JumpPoints;

/// <summary>
/// Names a jump point after the system it leads to ("Sol Jump Point"), for each faction that knows where it leads. The
/// default name stays <see cref="PlainName"/>, so every other faction still sees that.
/// </summary>
internal static class JumpPointNames
{
    /// <summary>The name of a jump point whose destination is not known.</summary>
    internal const string PlainName = "Jump Point";

    /// <summary>
    /// A save from before jump points were named: every found and linked one gets its destination's name. Running it
    /// again changes nothing.
    /// </summary>
    internal static void AfterLoad(Game game)
    {
        foreach (var system in game.Systems)
            foreach (var jumpPoint in system.GetAllEntitiesWithDataBlob<JumpPointDB>())
                NameForFinders(game, jumpPoint);
    }

    /// <summary><see cref="NameForFaction"/> for every faction that found <paramref name="jumpPoint"/>.</summary>
    internal static void NameForFinders(Game game, Entity jumpPoint)
    {
        if (!jumpPoint.TryGetDataBlob<JumpPointDB>(out var jump))
            return;
        foreach (int factionId in jump.IsDiscovered)
            NameForFaction(game, factionId, jumpPoint);
    }

    /// <summary>
    /// Does nothing unless the faction found the point, its far side is built, and the faction knows the system there.
    /// A name other than <see cref="PlainName"/> is one somebody chose, and is kept.
    /// </summary>
    internal static void NameForFaction(Game game, int factionId, Entity jumpPoint)
    {
        if (!jumpPoint.TryGetDataBlob<JumpPointDB>(out var jump) || !jumpPoint.TryGetDataBlob<NameDB>(out var name))
            return;
        if (jump.DestinationId <= 0 || !jump.IsDiscovered.Contains(factionId))
            return;
        if (!game.GlobalManager.TryGetGlobalEntityById(jump.DestinationId, out var destination) || destination.Manager is not StarSystem system)
            return;
        if (!game.Factions.TryGetValue(factionId, out var faction) || !faction.TryGetDataBlob<FactionInfoDB>(out var info)
            || !info.KnownSystems.Contains(system.ManagerID))
            return;
        if (name.GetName(factionId) != PlainName)
            return;
        name.SetName(factionId, $"{system.NameDB.GetName(factionId)} {PlainName}");
    }

    /// <summary>
    /// The faction renamed <paramref name="system"/> from <paramref name="oldName"/>: every point it found that leads
    /// there and still carries the old system's name ("Old Jump Point") takes the new one. A name the player chose for
    /// the point itself is kept.
    /// </summary>
    internal static void SystemRenamed(Game game, int factionId, StarSystem system, string oldName)
    {
        string oldPointName = $"{oldName} {PlainName}";
        string newPointName = $"{system.NameDB.GetName(factionId)} {PlainName}";
        foreach (var other in game.Systems)
            foreach (var jumpPoint in other.GetAllEntitiesWithDataBlob<JumpPointDB>())
            {
                if (!jumpPoint.TryGetDataBlob<JumpPointDB>(out var jump) || !jumpPoint.TryGetDataBlob<NameDB>(out var name))
                    continue;
                if (jump.DestinationId <= 0 || !jump.IsDiscovered.Contains(factionId))
                    continue;
                if (!game.GlobalManager.TryGetGlobalEntityById(jump.DestinationId, out var destination) || destination.Manager != system)
                    continue;
                if (name.GetName(factionId) == oldPointName)
                    name.SetName(factionId, newPointName);
            }
    }
}
