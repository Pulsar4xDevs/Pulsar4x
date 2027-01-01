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
    /// <see cref="ColonyInfoDB"/>, on the body's turning surface (map-zoom item 9: latitude from its equator, longitude east from
    /// its prime meridian, <see cref="Pulsar4X.Api.Surfaces.BodySpin"/>), and the colony's <see cref="PositionDB"/> is the body's
    /// radius along it as the body has turned at the game time (<see cref="UpAt"/>), relative to the body: refreshed with the
    /// orbits (<see cref="RefreshAll"/>) and worked out exactly when a state at a time is asked for. So a strike or a ship at a
    /// colony goes where the map's marker is.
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
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            if (!info.PlanetEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double radius = massVolumeDB.RadiusInM;
            var (lat, lon) = latitudeDeg is { } givenLat && longitudeDeg is { } givenLon
                ? (InBand(givenLat), givenLon)
                : Pick(colony);
            info.SiteLatitudeDeg = lat;
            info.SiteLongitudeDeg = lon;
            var at = colony.Manager?.ManagerSubpulses?.StarSysDateTime;
            if (!colony.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            positionDB.RelativePosition = (at is { } now ? UpAt(info.PlanetEntity, lat, lon, now) : Up(lat, lon)) * radius;
        }

        /// <summary>The system-frame unit vector from <paramref name="body"/>'s centre to a site at <paramref name="latitudeDeg"/>,
        /// <paramref name="longitudeDeg"/> at <paramref name="at"/>, the body turned by its spin (<see cref="BodyOrientation.SiteUp"/>).</summary>
        public static Vector3 UpAt(Entity body, double latitudeDeg, double longitudeDeg, DateTime at)
            => BodyOrientation.SiteUp(body, latitudeDeg, longitudeDeg, at);

        /// <summary>The colony's position relative to its body at <paramref name="at"/> (its site turned with the body), or null
        /// when it has no site or no body with a size.</summary>
        public static Vector3? RelativePositionAt(Entity colony, DateTime at)
        {
            if (colony.TryGetDataBlob<GroundCombat.GroundBattleDB>(out var battle) && colony.TryGetDataBlob<PositionDB>(out var place) && place.Parent is { } under && under.TryGetDataBlob<MassVolumeDB>(out var size))
                return UpAt(under, battle.Site.LatitudeDeg, battle.Site.LongitudeDeg, at) * size.RadiusInM;
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info) || info.SiteLatitudeDeg is not { } lat || info.SiteLongitudeDeg is not { } lon
                || info.PlanetEntity is not { } body || !body.TryGetDataBlob<MassVolumeDB>(out var mv))
                return null;
            return UpAt(body, lat, lon, at) * mv.RadiusInM;
        }

        /// <summary>The colony's velocity relative to its body: the ground turning about the body's pole at its spin rate.</summary>
        public static Vector3 GroundVelocity(Entity body, Vector3 relativePosition)
        {
            double w = BodyOrientation.SpinRate(body);
            if (w == 0)
                return Vector3.Zero;
            var pole = BodyOrientation.Pole(body);
            return new Vector3(pole.Y * relativePosition.Z - pole.Z * relativePosition.Y,
                pole.Z * relativePosition.X - pole.X * relativePosition.Z,
                pole.X * relativePosition.Y - pole.Y * relativePosition.X) * w;
        }

        /// <summary>Moves every sited colony in <paramref name="manager"/> to where its site has turned at <paramref name="at"/>.
        /// Returns how many moved.</summary>
        public static int RefreshAll(EntityManager manager, DateTime at)
        {
            int moved = 0;
            Dictionary<Entity, BodyOrientation.Turn>? turns = null;
            foreach (var colony in manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
            {
                Vector3? place;
                if (!colony.HasDataBlob<GroundCombat.GroundBattleDB>() && colony.TryGetDataBlob<ColonyInfoDB>(out var info)
                    && info.SiteLatitudeDeg is { } lat && info.SiteLongitudeDeg is { } lon
                    && info.PlanetEntity is { } body && body.TryGetDataBlob<MassVolumeDB>(out var mv))
                {
                    // Colonies on one body share its turn.
                    turns ??= new();
                    if (!turns.TryGetValue(body, out var turn))
                        turns[body] = turn = BodyOrientation.TurnAt(body, at);
                    place = turn.SiteUp(lat, lon) * mv.RadiusInM;
                }
                else
                    place = RelativePositionAt(colony, at);
                if (place is { } p && colony.TryGetDataBlob<PositionDB>(out var pos))
                {
                    pos.RelativePosition = p;
                    moved++;
                }
            }
            GroundCombat.GroundArmies.RefreshPositions(manager, at, turns);
            return moved;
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
        /// places. On a body with an ocean it is one of the ocean's shore sites (<see cref="OceanShores"/>) at least
        /// <see cref="MinSpacingM"/> from every other colony on the body. On a body without one, or when no such shore is left, it
        /// is anywhere on land: up to <see cref="Tries"/> points spread evenly over the band (±<see cref="MaxLatitudeDeg"/>), the first at least <see cref="MinSpacingM"/>
        /// from every other colony on the body, else (a small or crowded body) the one furthest from its nearest neighbour. A point
        /// in the sea of the body's surface (<see cref="BodySurfaces"/>) is passed over while any try finds dry ground
        /// (designer-fixes item 7: a colony is not founded in the ocean).
        /// </summary>
        public static (double LatitudeDeg, double LongitudeDeg) Pick(Entity colony)
        {
            if (!colony.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
            var body = colonyInfoDB.PlanetEntity;
            if (!body.TryGetDataBlob<MassVolumeDB>(out var bodyMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double radius = bodyMassVolumeDB.RadiusInM;
            int seed = colony.Manager?.Game?.Settings?.MasterSeed ?? GameSettings.DefaultMasterSeed;
            var others = new List<Vector3>();
            if (colony.Manager != null)
            {
                foreach (var other in colony.Manager.GetAllEntitiesWithDataBlob<ColonyInfoDB>())
                {
                    if (!other.TryGetDataBlob<ColonyInfoDB>(out var otherInfo)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
                    if (other.Id == colony.Id || otherInfo.PlanetEntity?.Id != body.Id
                        || otherInfo.SiteLatitudeDeg is not { } otherLat || otherInfo.SiteLongitudeDeg is not { } otherLon)
                        continue;
                    // Compared on the body's surface (its own latitude and longitude), not where the sites have turned to.
                    others.Add(Up(otherLat, otherLon));
                }
            }

            var surface = body.HasDataBlob<SystemBodyInfoDB>() ? BodySurfaces.SurfaceFor(body) : null;
            double Gap(Vector3 up) => others.Count == 0
                ? double.PositiveInfinity
                : others.Min(o => Math.Acos(Math.Clamp(Vector3.Dot(o, up), -1, 1))) * radius;

            var random = new Pcg32Random(SeedTree.Derive(SeedTree.Root(seed), "colony-site", colony.Id));
            if (surface != null)
            {
                var shores = OceanShores.Sites(surface).Where(s => Gap(Up(s.LatitudeDeg, s.LongitudeDeg)) >= MinSpacingM).ToList();
                if (shores.Count > 0)
                {
                    var shore = shores[(int)(random.NextDouble() * shores.Count)];
                    return (shore.LatitudeDeg, shore.LongitudeDeg);
                }
            }

            (double Lat, double Lon) best = (0, 0);
            double bestGap = -1;
            bool bestDry = false;
            for (int i = 0; i < Tries; i++)
            {
                double lat = Math.Asin((2 * random.NextDouble() - 1) * Math.Sin(MaxLatitudeDeg * Math.PI / 180)) * 180 / Math.PI;
                double lon = random.NextDouble() * 360 - 180;
                var up = Up(lat, lon);
                bool dry = surface == null || surface.SampleAt(up.X, up.Y, up.Z).Kind != Pulsar4X.Api.Surfaces.SurfaceKind.Ocean;
                double gap = Gap(up);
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
                    if (!colony.TryGetDataBlob<ColonyInfoDB>(out var info)) throw new KeyNotFoundException(nameof(ColonyInfoDB));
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
