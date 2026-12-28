using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Interfaces;
using Pulsar4X.Engine;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using System.Diagnostics.CodeAnalysis;
using Pulsar4X.Storage;

namespace Pulsar4X.Components
{
    public class ComponentInstance : ICargoable
    {

        #region ICargoable
        [JsonProperty]
        public int ID { get; private set; } = Game.GetEntityID();
        [JsonProperty]
        public string UniqueID { get; private set; }
        [JsonProperty]
        public string Name { get; private set; }


        public string CargoTypeID
        {
            get { return Design.CargoTypeID; }
        }

        public long MassPerUnit
        {
            get { return Design.MassPerUnit; }
        }

        public double VolumePerUnit
        {
            get { return Design.VolumePerUnit; }
        }

        public double Density
        {
            get { return Design.Density; }
        }

        #endregion

        /// <summary>
        /// This is the entity that this component  is mounted on.
        /// The setter looks up ComponentInstancesDB on that entity, which is not loaded yet.
        /// The entity itself is stored on <see cref="_parentEntity"/>.
        /// </summary>
        /// <value>The parent entity.</value>
        [JsonIgnore]
        public Entity ParentEntity
        {
            get { return _parentEntity; }
            internal set
            {
                _parentEntity = value;
                if (!ParentEntity.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                ParentInstances = componentInstancesDB;
            }
        }
        [JsonProperty]
        private Entity _parentEntity;

        [JsonProperty]
        public int SpawnedEntityId { get; internal set; } = -1;

        [JsonProperty]
        public ComponentInstancesDB ParentInstances { get; private set; }
        /// <summary>
        /// This is the design of this component.
        /// </summary>
        /// <value>The design entity.</value>
        [JsonProperty]
        public ComponentDesign Design { get; internal set; }

        // JSON: the parent's ComponentInstancesDB may have finished loading before this instance did (a
        // reference cycle through a refit job); it skipped indexing it, so index it now.
        [System.Runtime.Serialization.OnDeserialized]
        private void Deserialized(System.Runtime.Serialization.StreamingContext context)
            => ParentInstances?.CompleteLoadedInstance(this);
        [JsonProperty]
        public bool IsEnabled { get; internal set; }
        [JsonProperty]
        public PercentValue ComponentLoadPercent { get; internal set; }

        [JsonProperty] public float HealthPercent { get; internal set; } = 1.0f;

        public float StopWorkingAtPercent
        {
            get { return Design.DestructionPercent; }
        }

        /// <summary>
        /// True while health is above <see cref="StopWorkingAtPercent"/>. The threshold is clamped to 0..0.99, so a
        /// design whose DestructionPercent is 1 or more (bad data) still works at full health.
        /// </summary>
        public bool IsWorking => HealthPercent > Math.Clamp(StopWorkingAtPercent, 0f, 0.99f);

        /// <summary>
        /// The component's place in its ship, stable across save and load: the id damage engines report against. Set
        /// when the ship is built; an instance added without one gets "design id#n" from its ComponentInstancesDB.
        /// </summary>
        [JsonProperty]
        public string? SlotId { get; internal set; }

        /// <summary>
        /// Fluid tank selector: the UniqueID of the only fluid this tank stores, "" for Any, or null when never set (the
        /// default: Any, or Waste Water for a treatment plant's holding basin). See <see cref="Pulsar4X.Storage.FluidTanks"/>.
        /// </summary>
        [JsonProperty]
        public string? FluidTankGood { get; set; }

        [JsonProperty]
        private Dictionary<Type, ComponentAbilityState> _instanceAbilities = new Dictionary<Type, ComponentAbilityState>();

        public Dictionary<Type, ComponentAbilityState> GetAllStates()
        {
            return new Dictionary<Type, ComponentAbilityState>(_instanceAbilities);
        }

        public bool HasAblity<T>()
            where T : ComponentAbilityState
        {
            return _instanceAbilities.ContainsKey(typeof(T));
        }

        public T GetAbilityState<T>()
            where T : ComponentAbilityState
        {
            return (T)_instanceAbilities[typeof(T)];
        }

        public bool TryGetAbilityState<T>([NotNullWhen(true)] out T? attribute)
            where T : ComponentAbilityState
        {
            if (_instanceAbilities.ContainsKey(typeof(T)))
            {
                attribute = (T)_instanceAbilities[typeof(T)];
                return true;
            }
            attribute = default(T);
            return false;
        }

        internal void SetAbilityState<T>(ComponentAbilityState abilityState) where T: ComponentAbilityState
        {
            _instanceAbilities[typeof(T)] = abilityState;
        }

        public Dictionary<Type, IComponentDesignAttribute> GetAttributes()
        {
            return Design.AttributesByType;
        }

        /// <summary>
        /// returns the design name and index of this component ie "Thruster5k# 1"
        /// Avoid doing this each frame, it looks up the name via doing a GetDataBlob and an List.IndexOf()
        /// </summary>
        public string GetName()
        {
            string designName = Design.Name;
            return designName + "# " + ParentInstances.GetComponentsBySpecificDesign(Design.UniqueID).IndexOf(this);
        }

        [JsonConstructor]
        private ComponentInstance() { }

        /// <summary>
        /// Constructor for a componentInstance.
        /// ComponentInstance stores component specific data such as hit points remaining etc.
        /// </summary>
        /// <param name="design">The Component Entity, MUST have a ComponentInfoDB</param>
        /// <param name="isEnabled">whether the component is enabled on construction. default=true</param>
        public ComponentInstance(ComponentDesign design, bool isEnabled = true)
        {
            UniqueID = Guid.NewGuid().ToString();
            Design = design;
            IsEnabled = isEnabled;
            Name = design.Name;
        }


        public ComponentInstance(ComponentInstance instance)
        {
            ID = instance.ID;
            UniqueID = instance.UniqueID;
            Design = instance.Design;
            IsEnabled = instance.IsEnabled;
            ComponentLoadPercent = instance.ComponentLoadPercent;
            Name = instance.Name;
            SlotId = instance.SlotId;
        }

    }
}