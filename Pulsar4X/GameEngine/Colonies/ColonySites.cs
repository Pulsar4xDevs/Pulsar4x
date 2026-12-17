using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;

namespace Pulsar4X.Colonies
{
    /// <summary>
    /// Each colony's own place on its body's surface (docs/plans/colony-impact.md §2). The place is a latitude and longitude kept on
    /// <see cref="ColonyInfoDB"/> (star system frame: latitude from the system's XY plane, longitude from its +X axis; the game
    /// models no spin axis), and the colony's <see cref="PositionDB"/> is the body's radius along it, relative to the body.
    /// </summary>
    public static class ColonySites
    {
        /// <summary>How far apart, along the surface, the game tries to put a body's colonies when it picks a place, metres.</summary>
        public const double MinSpacingM = 500_000;

        /// <summary>
        /// The band colonies are founded in, degrees either side of the system's XY plane (docs/plans/colony-impact.md §2.1). A ship in
        /// an equatorial (XY-plane) orbit 400 km up sees 20.3° of arc round the point below it (24.6° from 637 km), so every site
        /// in the band comes over the horizon of a low, low-inclination orbit. Pulsar's choice (a default; a game rule, not data).
        /// </summary>
        public const double MaxLatitudeDeg = 20;

        /// <summary><paramref name="latitudeDeg"/> brought into the band (±<see cref="MaxLatitudeDeg"/>).</summary>
        public static double InBand(double latitudeDeg) => Math.Clamp(latitudeDeg, -MaxLatitudeDeg, MaxLatitudeDeg);

        /// <summary>Places tried before taking the one furthest from the body's other colonies.</summary>
        const int Tries = 64;

        /// <summary>
        /// Puts <paramref name="colony"/> at <paramref name="latitudeDeg"/> (brought into the band, <see cref="InBand"/>),
        /// <paramref name="longitudeDeg"/> when both are given, else at a place picked from the game's seed and the colony's id (<see cref="Pick"/>). Sets the site on
        /// <see cref="ColonyInfoDB"/> and the colony's position. Call after the colony is added to its manager (it needs its id).
        /// </summary>
        public static void Place(Entity colony, double? latitudeDeg, double? longitudeDeg)
        {
            var info = colony.GetDataBlob<ColonyInfoDB>();
            double radius = info.PlanetEntity.GetDataBlob<MassVolumeDB>().RadiusInM;
            var (lat, lon) = latitudeDeg is { } givenLat && longitudeDeg is { } givenLon
                ? (InBand(givenLat), givenLon)
                : Pick(colony);
            info.SiteLatitudeDeg = lat;
            info.SiteLongitudeDeg = lon;
            colony.GetDataBlob<PositionDB>().RelativePosition = Up(lat, lon) * radius;
        }

        /// <summary>The unit vector from a body's centre to <paramref name="latitudeDeg"/>, <paramref name="longitudeDeg"/>.</summary>
        public static Vector3 Up(double latitudeDeg, double longitudeDeg)
        {
            double lat = latitudeDeg * Math.PI / 180;
            double lon = longitudeDeg * Math.PI / 180;
            return new Vector3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
        }

        /// <summary>
        /// A place for <paramref name="colony"/> from the game's master seed and the colony's id, so the same game makes the same
        /// places: up to <see cref="Tries"/> points spread evenly over the band (±<see cref="MaxLatitudeDeg"/>), the first at least <see cref="MinSpacingM"/>
        /// from every other colony on the body, else (a small or crowded body) the one furthest from its nearest neighbour. A point
        /// in the sea of the body's surface (<see cref="BodySurfaces"/>) is passed over while any try finds dry ground
        /// (designer-fixes item 7: a colony is not founded in the ocean).
        /// </summary>
        public static (double LatitudeDeg, double LongitudeDeg) Pick(Entity colony)
        {
            var body = colony.GetDataBlob<ColonyInfoDB>().PlanetEntity;
            double radius = body.GetDataBlob<MassVolumeDB>().RadiusInM;
            int seed = colony.Manager?.Game?.Settings?.MasterSeed ?? GameSettings.DefaultMasterSeed;
            var others = new List<Vector3>();
            if (colony.Manager != null)
            {
                foreach (var other in colony.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                {
                    if (other.Id == colony.Id || other.GetDataBlob<ColonyInfoDB>().PlanetEntity?.Id != body.Id
                        || !other.TryGetDataBlob<PositionDB>(out var pos) || pos.RelativePosition.Length() <= 0)
                        continue;
                    others.Add(Vector3.Normalise(pos.RelativePosition));
                }
            }

            var surface = body.HasDataBlob<SystemBodyInfoDB>() ? BodySurfaces.SurfaceFor(body) : null;
            var random = new Random(unchecked(seed * 1_000_003 + colony.Id));
            (double Lat, double Lon) best = (0, 0);
            double bestGap = -1;
            bool bestDry = false;
            for (int i = 0; i < Tries; i++)
            {
                double lat = Math.Asin((2 * random.NextDouble() - 1) * Math.Sin(MaxLatitudeDeg * Math.PI / 180)) * 180 / Math.PI;
                double lon = random.NextDouble() * 360 - 180;
                var up = Up(lat, lon);
                bool dry = surface == null || surface.SampleAt(up.X, up.Y, up.Z).Kind != Pulsar4X.Api.Surfaces.SurfaceKind.Ocean;
                double gap = others.Count == 0
                    ? double.PositiveInfinity
                    : others.Min(o => Math.Acos(Math.Clamp(Vector3.Dot(o, up), -1, 1))) * radius;
                if (dry && !bestDry || dry == bestDry && gap > bestGap)
                {
                    best = (lat, lon);
                    bestGap = gap;
                    bestDry = dry;
                }
                if (dry && gap >= MinSpacingM)
                    break;
            }
            return best;
        }

        /// <summary>
        /// A colony saved with a site outside the band (before <see cref="MaxLatitudeDeg"/>) is moved to the band's edge at its own
        /// longitude, its position with it. Returns how many moved. Called when a game is loaded.
        /// </summary>
        public static int ClampToBand(Game game)
        {
            int moved = 0;
            foreach (var system in game.Systems)
            {
                foreach (var colony in system.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                {
                    var info = colony.GetDataBlob<ColonyInfoDB>();
                    if (info.SiteLatitudeDeg is not { } lat || info.SiteLongitudeDeg is not { } lon || Math.Abs(lat) <= MaxLatitudeDeg
                        || info.PlanetEntity == null || !info.PlanetEntity.HasDataBlob<MassVolumeDB>() || !colony.HasDataBlob<PositionDB>())
                        continue;
                    Place(colony, lat, lon);
                    moved++;
                }
            }
            return moved;
        }
    }
}
