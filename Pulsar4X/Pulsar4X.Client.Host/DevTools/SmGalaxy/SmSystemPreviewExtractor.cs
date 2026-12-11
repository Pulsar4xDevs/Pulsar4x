using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Pulsar4X.Api;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Turns a built system into a <see cref="SmSystemPreview"/>: names, kinds, masses, radii and orbital elements, and the
/// jump points by graph target; these lists have no entity ids and no positions, so the same system built at another
/// time compares equal. <see cref="SmSystemPreview.Map"/> adds what the system map draws from (the main map's own views,
/// with positions at the moment of extraction). Used inside the preview's load context, and by tests on the real build.
/// </summary>
public static class SmSystemPreviewExtractor
{
    const double MetresPerAu = 1.495978707e11;

    public static SmSystemPreview Extract(Game game, int starId)
    {
        var galaxy = game.Galaxy ?? throw new InvalidOperationException("This game has no lazy galaxy.");
        var system = galaxy.SystemFor(starId) ?? throw new InvalidOperationException($"Star {starId} is not built.");

        var stars = system.GetAllEntitiesWithDataBlob<StarInfoDB>()
            .Select(e => Body(e, e.TryGetDataBlob<StarInfoDB>(out var star) ? star.Class : ""))
            .OrderBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.MassKg)
            .ToList();
        var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
            .Select(e =>
            {
                e.TryGetDataBlob<SystemBodyInfoDB>(out var info);
                return Body(e, info?.BodyType.ToString() ?? "") with { SupportsPopulations = info?.SupportsPopulations ?? false };
            })
            .OrderBy(b => b.SemiMajorAxisAu).ThenBy(b => b.Name, StringComparer.Ordinal).ThenBy(b => b.MassKg)
            .ToList();
        var jumpPoints = system.GetAllDataBlobsOfType<JumpPointDB>()
            .Where(j => j.TargetStarId != null)
            .Select(j => new SmPreviewJumpPoint(j.TargetStarId!.Value, !j.IsStub))
            .OrderBy(j => j.TargetStarId)
            .ToList();
        return new SmSystemPreview(starId, system.NameDB.DefaultName, system.ManagerID, stars, bodies, jumpPoints)
        {
            Date = system.StarSysDateTime,
            Map = ExtractMap(game, system),
        };
    }

    /// <summary>
    /// The stars, bodies and jump points of <paramref name="system"/> as the main system map sees them: each entity's
    /// position, orbit, mass/volume, star and body views, made by the engine's own projector (the one that feeds the
    /// client) for the all-seeing SpaceMaster faction, so the preview map draws from exactly what the main map would.
    /// </summary>
    public static IReadOnlyList<SmMapEntity> ExtractMap(Game game, StarSystem system)
    {
        var project = Projector(game);
        int viewer = game.GameMasterFaction.Id;
        var entities = system.GetAllEntitiesWithDataBlob<StarInfoDB>()
            .Concat(system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>())
            .Concat(system.GetAllEntitiesWithDataBlob<JumpPointDB>())
            .Distinct()
            .OrderBy(e => e.Id);
        var map = new List<SmMapEntity>();
        foreach (var e in entities)
        {
            var snapshot = project(e, viewer);
            e.TryGetDataBlob<JumpPointDB>(out var jp);
            map.Add(new SmMapEntity(
                snapshot.Id,
                snapshot.Kind,
                snapshot.GetView<NameView>()?.Name ?? e.GetDefaultName(),
                snapshot.GetView<PositionView>(),
                snapshot.GetView<OrbitView>(),
                snapshot.GetView<MassVolumeView>(),
                snapshot.GetView<StarView>(),
                snapshot.GetView<BodyView>())
            {
                IsJumpPoint = jp != null,
                JumpTargetStarId = jp?.TargetStarId,
                JumpLinked = jp != null && !jp.IsStub,
            });
        }
        return map;
    }

    // GameProjector is internal to the engine (no InternalsVisibleTo for the host), so it is reached by reflection. It
    // only reads the entity; the engine's public server API would need a session and an event subscription instead.
    static Func<Entity, int, EntitySnapshot> Projector(Game game)
    {
        var type = typeof(Game).Assembly.GetType("Pulsar4X.Engine.Api.GameProjector", throwOnError: true)!;
        object projector = Activator.CreateInstance(type, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, new object[] { game }, null)!;
        var method = type.GetMethod("ProjectEntity", BindingFlags.Public | BindingFlags.Instance, new[] { typeof(Entity), typeof(int) })
            ?? throw new MissingMethodException("GameProjector.ProjectEntity(Entity, int)");
        return (e, f) => (EntitySnapshot)method.Invoke(projector, new object[] { e, f })!;
    }

    static SmPreviewBody Body(Entity e, string kind)
    {
        e.TryGetDataBlob<MassVolumeDB>(out var mass);
        e.TryGetDataBlob<Pulsar4X.Orbits.OrbitDB>(out var orbit);
        string parent = orbit?.Parent?.GetDefaultName() ?? "";
        return new SmPreviewBody(
            e.GetDefaultName(),
            kind,
            parent,
            mass?.MassDry ?? 0,
            (mass?.RadiusInM ?? 0) / 1000.0,
            (orbit?.SemiMajorAxis ?? 0) / MetresPerAu,
            orbit?.Eccentricity ?? 0,
            false);
    }
}
