using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.JumpPoints;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Turns a built system into a <see cref="SmSystemPreview"/>: names, kinds, masses, radii and orbital elements, and the
/// jump points by graph target. No entity ids and no positions, so the same system built at another time compares equal.
/// Used inside the preview's load context, and by tests on the real build.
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
        return new SmSystemPreview(starId, system.NameDB.DefaultName, system.ManagerID, stars, bodies, jumpPoints);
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
