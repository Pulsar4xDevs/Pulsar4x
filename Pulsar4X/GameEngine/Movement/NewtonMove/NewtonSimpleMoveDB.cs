using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Orbital;
using Pulsar4X.Orbits;

namespace Pulsar4X.Movement
{
    public class NewtonSimpleMoveDB : BaseDataBlob
    {
        [JsonProperty]
        internal DateTime LastProcessDateTime = new DateTime();
        public DateTime ActionOnDateTime { get; internal set; }
        public KeplerElements StartTrajectory { get; internal set; }
        public KeplerElements CurrentTrajectory { get; internal set; }
        public KeplerElements TargetTrajectory { get; internal set; }
        public bool IsComplete = false;
        public bool IsFailed = false;
        [JsonProperty]
        internal double FuelTotal = -1;
        [JsonProperty]
        internal double FuelBurned;
        public Entity SOIParent { get; internal set; }
        public double ParentMass { get; internal set; }

        [JsonConstructor]
        private NewtonSimpleMoveDB() { }

        public NewtonSimpleMoveDB(Entity soiParent, KeplerElements start, KeplerElements end, DateTime onDateTime)
        {
            LastProcessDateTime = onDateTime;
            ActionOnDateTime = onDateTime;
            StartTrajectory = start;
            CurrentTrajectory = start;
            TargetTrajectory = end;
            SOIParent = soiParent;
            if (!SOIParent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            ParentMass = massVolumeDB.MassTotal;
            ThrowIfTrajectoryUnusable(soiParent, start, onDateTime, "CurrentTrajectory");
            ThrowIfTrajectoryUnusable(soiParent, end, onDateTime, "TargetTrajectory");
        }

        /// <summary>
        /// Trajectories are parent-relative and must use that parent's µ.
        /// A Phobos-frame Kepler hung on Mars (MoveTo circularise after a parent-switch
        /// drop-in) is the usual offender: at epoch |r| still looks like 13 km, then
        /// GetStateVectors a few seconds later is 1e8 AU.
        /// </summary>
        internal static void ThrowIfTrajectoryUnusable(
            Entity soiParent, KeplerElements ke, DateTime at, string which)
        {
            if (soiParent is null)
                throw new ArgumentNullException(nameof(soiParent));

            if (!soiParent.TryGetDataBlob<MassVolumeDB>(out var soiParentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double parentSgp = GeneralMath.StandardGravitationalParameter(
                soiParentMassVolumeDB.MassTotal);
            if (ke.StandardGravParameter > 0 && parentSgp > 0)
            {
                double ratio = ke.StandardGravParameter / parentSgp;
                if (ratio < 0.1 || ratio > 10.0)
                {
                    throw new ArgumentException(
                        $"{which} µ={ke.StandardGravParameter:G6} does not match SOI parent " +
                        $"µ={parentSgp:G6} (ratio {ratio:G4}). Trajectory and parent are different gravity wells.");
                }
            }

            var r = OrbitalMath.GetStateVectors(ke, at).position;
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Z))
            {
                throw new ArgumentException($"{which} position at {at:o} is not finite: {r}");
            }

            const double maxParentRelative_m = 1e14; // ~670 AU — past any solar-system orbit
            if (r.Length() > maxParentRelative_m)
            {
                throw new ArgumentException(
                    $"{which} |r|={r.Length():G6} m from parent is not a solar-system trajectory.");
            }
        }

        internal override void OnSetToEntity()
        {
            // Same as NewtonMoveDB: the interpolating CurrentTrajectory is the live orbit.
            // Leaving OrbitDB attached makes the map draw the pre-burn ellipse forever
            // (AddIconable prefers OrbitView, and TryAdd will not replace it).
            if (OwningEntity.HasDataBlob<OrbitDB>())
                OwningEntity.RemoveDataBlob<OrbitDB>();
            if (OwningEntity.HasDataBlob<OrbitUpdateOftenDB>())
                OwningEntity.RemoveDataBlob<OrbitUpdateOftenDB>();
            if (OwningEntity.HasDataBlob<WarpMovingDB>())
                OwningEntity.RemoveDataBlob<WarpMovingDB>();
        }

        public override object Clone()
        {
            throw new NotImplementedException();
        }
    }
}