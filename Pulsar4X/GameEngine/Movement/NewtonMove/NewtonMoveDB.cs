using System;
using System.Collections.Generic;
using Pulsar4X.Datablobs;
using Newtonsoft.Json;
using Pulsar4X.Orbital;
using Pulsar4X.Engine;
using Pulsar4X.Orbits;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Movement
{
    /// <summary>
    /// This gets added to an entity when it's doing a newton thrust manuver.
    /// </summary>
    public class NewtonMoveDB : BaseDataBlob
    {
        [JsonProperty]
        internal DateTime LastProcessDateTime = new DateTime();


        /// <summary>
        /// This is the parent ralitive manuver deltaV (ie within SOI not StarSystem Global)
        /// </summary>
        /// <value></value>
        public Vector3 ManuverDeltaV {get; internal set;}

        /// <summary>
        /// Just returns the lengths of the manuver deltaV
        /// </summary>
        /// <returns></returns>
        [JsonIgnore]
        public double ManuverDeltaVLen {get{return ManuverDeltaV.Length();}}
        /// <summary>
        /// Orbital Frame Of Reference: Y is prograde
        /// </summary>
        //public Vector3 DeltaVForManuver_FoRO_m { get; private set; }
        public DateTime ActionOnDateTime { get; internal set; }

        /// <summary>
        /// Parent relative velocity vector.
        /// </summary>
        public Vector3 CurrentVector_ms { get; internal set; }

        public Vector2 _position;

        public Entity SOIParent { get; internal set; }

        public double ParentMass { get; internal set; }

        [JsonProperty]
        private KeplerElements _ke;

        internal void UpdateKeplerElements(KeplerElements ke)
        {
            _ke = ke;
        }

        internal void UpdateKeplerElements() => UpdateKeplerElements(OwningEntity.StarSysDateTime);

        /// <summary>
        /// Re-derives the elements from the current position and velocity, with <paramref name="dateTime"/> as their epoch:
        /// the time the position and velocity are at. A mover integrated ahead of the manager's clock (the
        /// <see cref="NewtonianMovementProcessor"/> steps a second at a time inside one pulse) must pass the time it
        /// integrated to, or a client that propagates the elements to the clock draws it that far ahead.
        /// </summary>
        internal void UpdateKeplerElements(DateTime dateTime)
        {
            if (!OwningEntity.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            double myMass = massVolumeDB.MassTotal;
            var sgp = GeneralMath.StandardGravitationalParameter(myMass + ParentMass);
            if (!OwningEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var pos = positionDB.RelativePosition;
            _ke = OrbitMath.KeplerFromPositionAndVelocity(sgp, pos, CurrentVector_ms, dateTime);
        }

        [JsonConstructor]
        private NewtonMoveDB() { }

        /// <summary>
        ///
        /// </summary>
        /// <param name="sphereOfInfluenceParent"></param>
        /// <param name="velocity_ms">Parentrelative Velocity</param>
        /// <param name="manuverDeltaV">Parentrelative Manuver</param>
        public NewtonMoveDB(Entity sphereOfInfluenceParent, Vector3 velocity_ms, Vector3 manuverDeltaV)
        {
            CurrentVector_ms = velocity_ms;
            SOIParent = sphereOfInfluenceParent;
            ManuverDeltaV = manuverDeltaV;
            if (!SOIParent.TryGetDataBlob<MassVolumeDB>(out var sOIParentMassVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            ParentMass = sOIParentMassVolumeDB.MassDry;
            LastProcessDateTime = sphereOfInfluenceParent.Manager.ManagerSubpulses.StarSysDateTime;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="sphereOfInfluenceParent"></param>
        /// <param name="velocity_ms">Parentrelative Velocity</param>
        public NewtonMoveDB(Entity sphereOfInfluenceParent, Vector3 velocity_ms)
        {
            CurrentVector_ms = velocity_ms;
            SOIParent = sphereOfInfluenceParent;
            if (!SOIParent.TryGetDataBlob<MassVolumeDB>(out var massVolumeDB)) throw new KeyNotFoundException(nameof(MassVolumeDB));
            ParentMass = massVolumeDB.MassDry;
            LastProcessDateTime = sphereOfInfluenceParent.Manager.ManagerSubpulses.StarSysDateTime;

        }

        public NewtonMoveDB(NewtonMoveDB db)
        {
            LastProcessDateTime = db.LastProcessDateTime;
            CurrentVector_ms = db.CurrentVector_ms;
            SOIParent = db.SOIParent;
            ParentMass = db.ParentMass;

        }
        public override object Clone()
        {
            return new NewtonMoveDB(this);
        }

        internal override void OnSetToEntity()
        {
            if (OwningEntity.HasDataBlob<OrbitDB>())
            {
                OwningEntity.RemoveDataBlob<OrbitDB>();
            }
            if (OwningEntity.HasDataBlob<OrbitUpdateOftenDB>())
            {
                OwningEntity.RemoveDataBlob<OrbitUpdateOftenDB>();
            }
            if (OwningEntity.HasDataBlob<WarpMovingDB>())
            {
                OwningEntity.RemoveDataBlob<WarpMovingDB>();
            }
            if(OwningEntity.HasDataBlob<MassVolumeDB>())
            {
                UpdateKeplerElements();
            }

            if (!OwningEntity.TryGetDataBlob<PositionDB>(out var owningEntityPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            _position = owningEntityPositionDB.RelativePosition2;
        }

        public KeplerElements GetElements()
        {
            return _ke;
        }
    }
}