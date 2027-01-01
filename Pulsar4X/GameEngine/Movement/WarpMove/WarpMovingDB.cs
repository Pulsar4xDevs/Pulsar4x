using System;
using System.Runtime.Serialization;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Orbital;
using Pulsar4X.Engine;
using Pulsar4X.Orbits;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Movement
{


    /// <summary>
    /// This datablob gets added to an entity when that entity is doing non-newtonion translation type movement.
    /// It gets removed from the entity once the entity has finished the translation.
    /// </summary>
    public class WarpMovingDB : BaseDataBlob
    {

        #region InWarpData
        public bool HasStarted { get; internal set; } = false;

        public DateTime LastProcessDateTime = new DateTime();
        public float Heading_Radians { get; internal set; }

        public Vector3 CurrentNonNewtonionVectorMS { get; internal set; }

        [JsonProperty]
        internal Vector2 _position;
        [JsonProperty]
        internal Entity _parentEnitity;

        [JsonProperty]
        internal bool IsAtTarget { get; set; }

        #endregion


        #region StartPointData

        public DateTime EntryDateTime { get; internal set; }
        public Vector3 SavedNewtonionVector { get; internal set; }

        public Vector3 EntryPointAbsolute { get; internal set; }

        #endregion

        #region EndPointData

        public DateTime PredictedExitTime { get; internal set; }

        public Vector3 ExitPointAbsolute { get; internal set; }

        public Vector3 ExitPointrelative { get; internal set; }

        /// <summary>
        /// Sustain booked when this bubble opened. Old saves leave this 0 and ChargedSustain false.
        /// </summary>
        public double SustainDemandKW { get; internal set; }

        public bool ChargedSustain { get; internal set; }

        public string LimitLine { get; internal set; } = "";
        public KeplerElements EndpointTargetOrbit { get; private set; }

        [JsonProperty]
        internal Entity? TargetEntity;


        [JsonProperty] 
        internal PositionDB? TargetPositionDB;
        [JsonIgnore]
        public PositionDB? GetTargetPosDB
        {
            get { return TargetPositionDB; }
        }

        #endregion


        public WarpMovingDB()
        {
        }


        /// <summary>
        /// Initializes a new instance of the <see cref="T:Pulsar4X.ECSLib.TranslateMoveDB"/> class.
        /// Use this one to move to a specific postion vector.
        /// </summary>
        /// <param name="targetPosition_m">Target position in Meters.</param>
        public WarpMovingDB(Entity thisEntity, Vector3 targetPosition_m)
        {
            ExitPointAbsolute = targetPosition_m;

            var startState = MoveMath.GetAbsoluteState(thisEntity);

            ExitPointAbsolute = targetPosition_m;
            EntryPointAbsolute = startState.pos;
            EntryDateTime = thisEntity.Manager.ManagerSubpulses.StarSysDateTime;
            ExitPointrelative = Vector3.Zero;
            //PredictedExitTime = targetIntercept.atDateTime;
            SavedNewtonionVector = MoveMath.GetRelativeState(thisEntity).Velocity; //TODO: this needs to check GameSettings.UseRelativeVelocity
            TargetEntity = null;

            var delta = ExitPointAbsolute - EntryPointAbsolute;
            Heading_Radians = delta.X * delta.X + delta.Y * delta.Y > 0
                ? (float)Math.Atan2(delta.Y, delta.X)
                : 0f;
        }

        /// <summary>
        ///
        /// </summary>
        /// <param name="targetPositiondb"></param>
        /// <param name="offsetPosition">normaly you want to move to a position next to the entity, this is
        /// a position relative to the entity you're wanting to move to</param>
        public WarpMovingDB(Entity thisEntity, Entity targetEntity, Vector3 offsetPosition, KeplerElements endpointTargetOrbit)
        {
            EntryDateTime = thisEntity.Manager.ManagerSubpulses.StarSysDateTime;
            var targetIntercept = WarpMath.GetInterceptPosition(thisEntity, targetEntity, EntryDateTime, offsetPosition);

            var startState = MoveMath.GetAbsoluteState(thisEntity);
            ExitPointAbsolute = targetIntercept.position;
            EntryPointAbsolute = startState.pos;
            ExitPointrelative = offsetPosition;
            PredictedExitTime = targetIntercept.etiDateTime;
            EndpointTargetOrbit = endpointTargetOrbit;
            SavedNewtonionVector = MoveMath.GetRelativeState(thisEntity).Velocity; //TODO: this needs to check GameSettings.UseRelativeVelocity
            TargetEntity = targetEntity;
            if (!targetEntity.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            TargetPositionDB = positionDB;
            var delta = ExitPointAbsolute - EntryPointAbsolute;
            Heading_Radians = delta.X * delta.X + delta.Y * delta.Y > 0
                ? (float)Math.Atan2(delta.Y, delta.X)
                : 0f;
        }

        public WarpMovingDB(WarpMovingDB db)
        {
            LastProcessDateTime = db.LastProcessDateTime;
            Heading_Radians = db.Heading_Radians;
            SavedNewtonionVector = db.SavedNewtonionVector;
            EntryPointAbsolute = db.EntryPointAbsolute;
            ExitPointAbsolute = db.ExitPointAbsolute;
            CurrentNonNewtonionVectorMS = db.CurrentNonNewtonionVectorMS;
            EndpointTargetOrbit = db.EndpointTargetOrbit;
            IsAtTarget = db.IsAtTarget;
            TargetEntity = db.TargetEntity;

            HasStarted = db.HasStarted;
            TargetPositionDB = db.TargetPositionDB;
            SustainDemandKW = db.SustainDemandKW;
            ChargedSustain = db.ChargedSustain;
            LimitLine = db.LimitLine;

        }
        // JSON deserialization callback.
        [OnDeserialized]
        private void Deserialized(StreamingContext context)
        {
            
        }

        public override object Clone()
        {
            return new WarpMovingDB(this);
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
            if (OwningEntity.HasDataBlob<NewtonMoveDB>())
            {
                OwningEntity.RemoveDataBlob<NewtonMoveDB>();
            }
            if (OwningEntity.HasDataBlob<NewtonSimpleMoveDB>())
            {
                OwningEntity.RemoveDataBlob<NewtonSimpleMoveDB>();
            }

        }
    }
}
