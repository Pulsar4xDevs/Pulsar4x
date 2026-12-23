using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.DoomAsteroid.Fracture;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;
using Pulsar4X.Sensors;

namespace Pulsar4X.DoomAsteroid;

/// <summary>What a split made: the tracked pieces (heaviest first) and the debris cloud, if the debris was enough for one.</summary>
public sealed record DoomSplitOutcome(IReadOnlyList<Entity> Pieces, Entity? Cloud, int PiecesDropped);

/// <summary>
/// A doom asteroid (or a piece of one) splitting (the splitting doom asteroid plan, section 3 and phase 4). It replaces the old
/// "shattered = safe": the parent is marked <see cref="DoomAsteroidState.Split"/> and every fragment the fracture returned
/// (<see cref="AsteroidSplit"/>) becomes a real body on its own orbit round the star, from the parent's state at the split plus the
/// fragment's offset and velocity (in the body frame: +X along the orbital velocity, Z the orbit normal). Each piece works out its
/// closest approach to the target (<see cref="DoomTracking.Encounter"/>) and so whether it hits, and when. Across all splits at most
/// <see cref="AsteroidInteriorBlueprint.MaxTrackedPieces"/> pieces are tracked; over that the smallest go into the debris cloud. The
/// debris becomes one <see cref="DebrisCloudDB"/> entity per split.
/// </summary>
public static class DoomSplit
{
    /// <summary>
    /// Splits <paramref name="parent"/> by <paramref name="result"/> (an <see cref="SplitOutcome.Split"/>) at <paramref name="at"/>. The
    /// parent is left marked <see cref="DoomAsteroidState.Split"/>; the caller removes it once it has reported the hit.
    /// </summary>
    public static DoomSplitOutcome Spawn(Entity parent, AsteroidSplitResult result, DateTime at)
    {
        if (!parent.TryGetDataBlob<DoomsdayAsteroidDB>(out var doom)) throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB));
        var game = parent.Manager!.Game;
        var s = AsteroidInteriorGenerator.Settings(game);
        if (!parent.TryGetDataBlob<OrbitDB>(out var orbit)) throw new KeyNotFoundException(nameof(OrbitDB));
        var star = orbit.Parent!;
        if (!star.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
        double starMass = massVolumeDB.MassDry;
        var r0 = OrbitMath.GetPosition(orbit, at);
        var v0 = OrbitMath.InstantaneousOrbitalVelocityVector_m(orbit, at);
        var x = Vector3.Normalise(v0);
        var z = Vector3.Normalise(Vector3.Cross(r0, v0));
        var y = Vector3.Cross(z, x);
        // The parent's earlier pushes were only counted against its miss distance; its pieces carry them in their orbits.
        v0 += x * doom.DeflectionDeltaVMs;
        Vector3 Body(double bx, double by, double bz) => x * bx + y * by + z * bz;

        doom.State = DoomAsteroidState.Split;
        bool parentIsPiece = parent.TryGetDataBlob<DoomFragmentDB>(out var parentPiece);
        int rootId = parentIsPiece ? parentPiece!.RootId : parent.Id;
        string rootName = parentIsPiece ? parentPiece!.RootName : parent.GetDefaultName();
        int generation = parentIsPiece ? parentPiece!.Generation + 1 : 1;

        // The cap over every tracked piece: the new ones and those already out there compete by mass.
        var others = parent.Manager.GetAllEntitiesWithDataBlob<DoomFragmentDB>()
            .Where(e => e.Id != parent.Id && (e.TryGetDataBlob<DoomsdayAsteroidDB>(out var doomsdayAsteroidDB) ? doomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).State is DoomAsteroidState.Inbound or DoomAsteroidState.Deflected)
            .ToList();
        var candidates = result.Fragments.Select(f => (Mass: f.MassKg, Fragment: (Fragment?)f, Existing: (Entity?)null))
            .Concat(others.Select(e => (Mass: (e.TryGetDataBlob<DoomsdayAsteroidDB>(out var eDoomsdayAsteroidDB) ? eDoomsdayAsteroidDB : throw new KeyNotFoundException(nameof(DoomsdayAsteroidDB))).MassKg, Fragment: (Fragment?)null, Existing: (Entity?)e)))
            .OrderByDescending(c => c.Mass)
            .ToList();
        int cap = Math.Max(1, s.MaxTrackedPieces);
        double dropped = 0;
        int droppedCount = 0;
        foreach (var c in candidates.Skip(cap))
        {
            dropped += c.Mass;
            droppedCount++;
            c.Existing?.Destroy();
        }
        var kept = candidates.Take(cap).Where(c => c.Fragment != null).Select(c => c.Fragment!).ToList();

        string baseName = parent.GetDefaultName();
        var targetOrbit = parent.Manager.TryGetEntityById(doom.TargetBodyId, out var target) ? (target.TryGetDataBlob<OrbitDB>(out var orbitDB) ? orbitDB : throw new KeyNotFoundException(nameof(OrbitDB))) : null;
        double targetRadius = DoomAsteroidDamage.TargetRadiusM(doom);
        double targetEscape = target != null && target.TryGetDataBlob<MassVolumeDB>(out var tmv) && tmv.RadiusInM > 0
            ? Math.Sqrt(2 * GeneralMath.StandardGravitationalParameter(tmv.MassDry) / tmv.RadiusInM) : 0;
        var pieces = new List<Entity>();
        for (int i = 0; i < kept.Count; i++)
        {
            var f = kept[i];
            var position = r0 + Body(f.X, f.Y, f.Z);
            var velocity = v0 + Body(f.VX, f.VY, f.VZ);
            var pieceOrbit = OrbitDB.FromVector(star, f.MassKg, starMass, position, velocity, at);
            var encounter = targetOrbit != null ? DoomTracking.Encounter(pieceOrbit, targetOrbit, at, doom.PredictedImpactDate) : null;
            double miss = encounter?.DistanceM ?? 0;
            var date = encounter?.At ?? doom.PredictedImpactDate;
            double relative = encounter?.RelativeSpeedMs ?? doom.ImpactSpeedMs;
            var interior = AsteroidInteriorDB.From(f.Interior, AsteroidInteriorGenerator.SeedFor(game, parent.Id * 64 + i));
            bool misses = miss >= DoomTracking.CaptureRadiusM(targetRadius);
            var pieceDoom = new DoomsdayAsteroidDB
            {
                TargetBodyId = doom.TargetBodyId,
                TargetName = doom.TargetName,
                PredictedImpactDate = date,
                InitialMassKg = f.MassKg,
                MassKg = f.MassKg,
                RadiusM = f.RadiusM,
                ImpactSpeedMs = encounter != null ? Math.Sqrt(relative * relative + targetEscape * targetEscape) : doom.ImpactSpeedMs,
                ImpactAngleDeg = doom.ImpactAngleDeg,
                DisruptionEnergyJPerKg = AsteroidInteriorGenerator.EffectiveQStarD(AsteroidInteriorGenerator.Options(s), f.Interior),
                AlienDeviceName = doom.AlienDeviceName,
                AlienCoreDestroyed = true,
                BaseMissM = miss,
                TrackedSince = at,
                UncertaintyStartM = DoomTracking.ResetUncertaintyM(Math.Max(result.MeanDispersalMS, Math.Sqrt(f.VX * f.VX + f.VY * f.VY + f.VZ * f.VZ)), at, date, s),
                State = misses ? DoomAsteroidState.Deflected : DoomAsteroidState.Inbound,
            };
            foreach (var (faction, seen) in doom.DetectedBy)
                pieceDoom.DetectedBy[faction] = seen;
            var fragment = new DoomFragmentDB
            {
                ParentId = parent.Id,
                RootId = rootId,
                RootName = rootName,
                Generation = generation,
                Material = f.Material,
                SplitDate = at,
                RemoveAfter = misses ? date.AddDays(365.25 * s.MissedPieceRemovalYears) : DateTime.MaxValue,
            };
            var piece = Entity.Create();
            parent.Manager.AddEntity(piece, new List<BaseDataBlob>
            {
                new NameDB($"{baseName}-{Letter(i)}"),
                new PositionDB(OrbitMath.GetPosition(pieceOrbit, at), star),
                MassVolumeDB.NewFromMassAndRadius_m(f.MassKg, f.RadiusM),
                new SystemBodyInfoDB { SupportsPopulations = false, BodyType = BodyType.Asteroid },
                pieceOrbit,
                new SensorProfileDB { Reflectivity = AsteroidFactory.DoomAlbedo },
                pieceDoom,
                fragment,
                interior,
            });
            pieces.Add(piece);
            // Whoever was tracking the rock tracks its pieces, however small.
            foreach (int faction in doom.DetectedBy.Keys)
                DoomTracking.Track(piece, faction, at);
        }

        Entity? cloud = null;
        double debrisMass = result.Debris.TotalMassKg + dropped;
        if (debrisMass >= s.MinCloudMassKg)
            cloud = SpawnCloud(parent, doom, result, debrisMass, rootId, rootName, star, starMass, r0, v0 + Body(result.DeltaVX, result.DeltaVY, result.DeltaVZ),
                at, targetOrbit, targetRadius, targetEscape, s);
        return new DoomSplitOutcome(pieces, cloud, droppedCount);
    }

    /// <summary>A, B, ... Z, then AA, AB, ...</summary>
    static string Letter(int i) => i < 26 ? ((char)('A' + i)).ToString() : Letter(i / 26 - 1) + Letter(i % 26);

    static Entity SpawnCloud(Entity parent, DoomsdayAsteroidDB doom, AsteroidSplitResult result, double massKg, int rootId, string rootName,
        Entity star, double starMass, Vector3 position, Vector3 velocity, DateTime at, OrbitDB? targetOrbit, double targetRadius, double targetEscape,
        AsteroidInteriorBlueprint s)
    {
        var orbit = OrbitDB.FromVector(star, massKg, starMass, position, velocity, at);
        var encounter = targetOrbit != null ? DoomTracking.Encounter(orbit, targetOrbit, at, doom.PredictedImpactDate) : null;
        double relative = encounter?.RelativeSpeedMs ?? doom.ImpactSpeedMs;
        var db = new DebrisCloudDB
        {
            RootId = rootId,
            RootName = rootName,
            SplitDate = at,
            DispersalMs = Math.Max(result.Debris.MeanDispersalMS, 1e-3),
            TotalMassKg = massKg,
            Fractions = result.Debris.Fractions.ToList(),
            TargetBodyId = doom.TargetBodyId,
            TargetName = doom.TargetName,
            PassageDate = encounter?.At ?? doom.PredictedImpactDate,
            CentreMissM = encounter?.DistanceM ?? 0,
            ImpactSpeedMs = encounter != null ? Math.Sqrt(relative * relative + targetEscape * targetEscape) : doom.ImpactSpeedMs,
            CaptureRadiusM = s.CloudCaptureRadiusFactor * targetRadius,
        };
        // Neutral, like a body: shown to whoever tracked the rock, but never a fire-control target.
        var cloud = Entity.Create(Game.NeutralFactionId);
        var manager = parent.Manager!;
        manager.AddEntity(cloud, new List<BaseDataBlob>
        {
            new NameDB($"{parent.GetDefaultName()} debris"),
            new PositionDB(OrbitMath.GetPosition(orbit, at), star),
            // The orbit processors need a mass; the cloud's size is its own (DebrisCloudDB.RadiusAt), not a body's.
            MassVolumeDB.NewFromMassAndRadius_m(massKg, 1),
            orbit,
            db,
        });
        foreach (int faction in doom.DetectedBy.Keys)
            manager.ShowNeutralEntityToFaction(faction, cloud.Id);
        return cloud;
    }
}
