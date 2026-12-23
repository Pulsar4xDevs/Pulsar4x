using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// The Thrumbrood of a scenario start (Warp Tech Start, and so Early Tech: <c>ThrumbroodJumps</c>, <c>ThrumbroodLarvae</c>).
/// The faction is made at the start with a nest star: a procedural star exactly that many jumps from the starting system,
/// picked by seed. The nest (a queen and her larvae) is seeded when that system is first built, so an unexplored galaxy
/// keeps only its pre-made systems built (docs/design/determinism.md) and the start system has no Thrumbrood.
/// </summary>
public static class ThrumbroodStart
{
    /// <summary>
    /// The start setting (Q6, thrumbrood.md section 8): makes the faction and picks its nest star, a procedural star at least
    /// <paramref name="jumps"/> (the settings' <see cref="ThrumbroodSettings.MinStartJumps"/>) from <paramref name="startingSystem"/>: the
    /// nearest distance that has one, up to <see cref="ThrumbroodSettings.StartJumpsSearch"/> further. Null (no faction) when the galaxy
    /// has none that far. A scenario turns this on with <c>ThrumbroodJumps</c> above 0.
    /// </summary>
    public static Entity? Apply(Game game, StarSystem startingSystem, int jumps, int larvae)
    {
        var galaxy = game.Galaxy;
        int? from = galaxy?.GraphIdOf(startingSystem);
        if (galaxy == null || from == null || jumps <= 0)
            return null;
        var settings = new ThrumbroodSettings { MinStartJumps = jumps };
        IReadOnlyList<int> stars = Array.Empty<int>();
        for (int far = jumps; far <= jumps + settings.StartJumpsSearch && stars.Count == 0; far++)
            stars = galaxy.Graph.StarsAtExactJumps(from.Value, far);
        if (stars.Count == 0)
            return null;
        ulong pick = SeedTree.Derive(SeedTree.Root(game.Settings.MasterSeed), "thrumbrood-nest", 0);
        int nest = stars[(int)(pick % (ulong)stars.Count)];

        var faction = ThrumbroodFactory.CreateFaction(game, settings);
        if (!faction.TryGetDataBlob<ThrumbroodFactionDB>(out var db)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        db.NestStar = nest;
        db.NestLarvae = larvae;
        // A random start builds stars on its way to a start; the nest may be one of them.
        var built = galaxy.SystemFor(nest);
        if (built != null)
            SeedNestsAt(game, built, nest);
        return faction;
    }

    /// <summary>Seeds the nest of every Thrumbrood faction waiting for procedural star <paramref name="star"/>, just built as <paramref name="system"/>.</summary>
    internal static void SeedNestsAt(Game game, StarSystem system, int star)
    {
        foreach (var faction in game.Factions.Values.OrderBy(f => f.Id).ToList())
        {
            if (!faction.TryGetDataBlob<ThrumbroodFactionDB>(out var db) || db.NestStar != star)
                continue;
            db.NestStar = null;
            SeedNest(faction, system, db.NestLarvae);
        }
    }

    /// <summary>
    /// A queen (full size, Q15) and <paramref name="larvae"/> stage-1 larvae round the system's first edible body, in the settings' order of
    /// edible types (an asteroid before a comet, which is mostly far from the star and its light), or failing that its
    /// first body, or failing that its star. The faction then knows the system.
    /// </summary>
    public static Entity SeedNest(Entity faction, StarSystem system, int larvae)
    {
        if (!faction.TryGetDataBlob<ThrumbroodFactionDB>(out var thrumbroodFactionDB)) throw new KeyNotFoundException(nameof(ThrumbroodFactionDB));
        var settings = thrumbroodFactionDB.Settings;
        var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().OrderBy(e => e.Id).ToList();
        Entity? body = null;
        foreach (var type in settings.EdibleBodyTypes)
        {
            body = bodies.FirstOrDefault(b => (b.TryGetDataBlob<SystemBodyInfoDB>(out var systemBodyInfoDB) ? systemBodyInfoDB : throw new KeyNotFoundException(nameof(SystemBodyInfoDB))).BodyType == type);
            if (body != null)
                break;
        }
        body ??= bodies.FirstOrDefault() ?? system.GetAllEntitiesWithDataBlob<StarInfoDB>().OrderBy(e => e.Id).First();

        var queen = ThrumbroodFactory.SeedQueen(faction, body);
        for (int i = 0; i < larvae; i++)
            ThrumbroodFactory.SpawnLarva(faction, body);

        if (!faction.TryGetDataBlob<FactionInfoDB>(out var info)) throw new KeyNotFoundException(nameof(FactionInfoDB));
        if (!info.KnownSystems.Contains(system.ID))
            info.KnownSystems.Add(system.ID);
        return queen;
    }
}
