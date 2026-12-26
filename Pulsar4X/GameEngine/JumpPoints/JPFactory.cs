using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Extensions;

namespace Pulsar4X.JumpPoints
{
    public static class JPFactory
    {
        /// <summary>
        /// Creates the jump point in <paramref name="system"/> that leads to graph id <paramref name="targetStarId"/>.
        /// Its position comes from <paramref name="seed"/> (<see cref="GalaxyGraph.JumpPointSeed"/>), never from the
        /// system's own stream, so the point is the same whenever the system is built. It starts as a stub: it knows its
        /// target star but has no destination until the target's system is built (<see cref="LinkJumpPoints"/>).
        /// Returns null when the system has no star to place it around.
        /// </summary>
        internal static Entity? CreateGraphJumpPoint(StarSystem system, int targetStarId, ulong seed)
        {
            var anyStar = system.GetFirstEntityWithDataBlob<StarInfoDB>();
            if (anyStar == null || !anyStar.TryGetDataBlob<PositionDB>(out var starPosition))
                return null;
            var gravityRoot = starPosition.Root;
            var primaryStarInfoDB = gravityRoot.TryGetDataBlob<StarInfoDB>(out var rootInfo)
                ? rootInfo
                : (anyStar.TryGetDataBlob<StarInfoDB>(out var starInfoDB) ? starInfoDB : throw new KeyNotFoundException(nameof(StarInfoDB)));
            var jpPositionLimits = system.Game.SystemGenSettings.RangesFor(primaryStarInfoDB.SpectralType, primaryStarInfoDB.LuminosityClass).OrbitalDistance_AU;

            var rng = new Pcg32Random(seed);
            double X = GeneralMath.Lerp(jpPositionLimits, rng.NextDouble());
            double Y = GeneralMath.Lerp(jpPositionLimits, rng.NextDouble());
            if (rng.Next(0, 100) < 50) X = -X;
            if (rng.Next(0, 100) < 50) Y = -Y;

            var x_km = Distance.AuToKm(X);
            var y_km = Distance.AuToKm(Y);

            NameDB jpNameDB = new NameDB(JumpPointNames.PlainName);
            PositionDB jpPositionDB = new PositionDB(x_km * 1000, y_km * 1000, 0, gravityRoot);
            jpPositionDB.MoveType = PositionDB.MoveTypes.None;
            JumpPointDB jpTransitableDB = new JumpPointDB
            {
                IsStabilized = system.Game.Settings.AllJumpPointsStabilized ?? false,
                TargetStarId = targetStarId,
            };

            var dataBlobs = new List<BaseDataBlob> { jpNameDB, jpTransitableDB, jpPositionDB };

            Entity jumpPoint = Entity.Create();
            jumpPoint.FactionOwnerID = Game.NeutralFactionId;
            system.AddEntity(jumpPoint, dataBlobs);

            // The grav anomaly whose survey reveals this point: picked from the point's own seed among the system's
            // anomalies in name order, so surveying anomaly A always finds the same points, in any order.
            var anomalies = system.GetAllEntitiesWithDataBlob<JPSurveyableDB>()
                .OrderBy(a => a.GetDefaultName(), StringComparer.Ordinal)
                .ToList();
            if (anomalies.Count > 0)
                jpTransitableDB.SurveyAnomalyId = anomalies[(int)(SeedTree.Derive(seed, "anomaly", 0) % (ulong)anomalies.Count)].Id;
            return jumpPoint;
        }

        /// <summary>Links two jump points both ways, and names each for the factions that already found it and know the other's system.</summary>
        internal static void LinkJumpPoints(Entity JP1, Entity JP2)
        {
            if (!JP1.TryGetDataBlob<JumpPointDB>(out var jp1TransitableDB)) throw new KeyNotFoundException(nameof(JumpPointDB));
            if (!JP2.TryGetDataBlob<JumpPointDB>(out var jp2TransitableDB)) throw new KeyNotFoundException(nameof(JumpPointDB));

            jp1TransitableDB.DestinationId = JP2.Id;
            jp2TransitableDB.DestinationId = JP1.Id;

            JumpPointNames.NameForFinders(JP1.Manager.Game, JP1);
            JumpPointNames.NameForFinders(JP2.Manager.Game, JP2);
        }
    }
}
