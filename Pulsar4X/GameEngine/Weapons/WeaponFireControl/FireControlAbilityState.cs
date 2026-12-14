using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Names;
using Pulsar4X.Sensors;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// Fire control instance ability state.
    /// This goes on each fire control component instance
    /// </summary>
    public class FireControlAbilityState : ComponentTreeHeirarchyAbilityState
    {
        [JsonProperty]
        public Entity Target { get; private set; }
        [JsonProperty]
        private NameDB? _TargetNameDB;

        /// <summary>
        /// The installation (its slot id) this fire control aims at when its target is a colony; null aims at the whole
        /// colony. See docs/plans/space-to-ground-combat.md.
        /// </summary>
        [JsonProperty]
        public string? AimSlotId { get; private set; }

        /// <summary>
        /// The track on the target: the fire control's estimate and lock (<see cref="FireControlTracking"/>). Weapons fire
        /// and missiles launch on this, not on the target's true state.
        /// </summary>
        [JsonProperty]
        public FireControlTrack Track { get; private set; } = new();

        /// <summary>
        /// Takes the faction's contact on <paramref name="target"/> as the target: the track starts from it. A new target
        /// is cued for <see cref="FireControlTracking.CueWindow_s"/> even if the contact is lost before the first lock.
        /// </summary>
        internal void SetTarget(Entity target, string? aimSlotId = null)
        {
            if (target?.Id != Target?.Id || Track.TargetId != (target?.Id ?? -1))
                Track.Reset(target, target?.Manager != null ? target.StarSysDateTime : default);
            Target = target;
            AimSlotId = aimSlotId;
            if (target == null && ComponentInstance?.ParentInstances?.OwningEntity is { } owner)
                SensorTools.ClearTorch(owner, FireControlTracking.TorchKey(this));
            if (target == null)
                _TargetNameDB = null;
            else
                _TargetNameDB = target.GetDataBlob<NameDB>();
        }

        private int _factionOwner;
        public string TargetName
        {
            get
            {
                if (_TargetNameDB == null)
                    return "No Target";
                else
                {
                    return _TargetNameDB.GetName(_factionOwner);
                }
            }
        }

        //public ComponentInstance[] AssignedWeapons {get{return GetChildrenOfType<WeaponState>()}}

        public bool IsEngaging { get; internal set; } = false;

        [JsonConstructor]
        private FireControlAbilityState(){}
        public FireControlAbilityState(ComponentInstance componentInstance) : base(componentInstance)
        {
            _factionOwner = componentInstance.ParentInstances.OwningEntity.FactionOwnerID;
        }

        public FireControlAbilityState(FireControlAbilityState db) : base(db.ComponentInstance)
        {
            Target = db.Target;
            AimSlotId = db.AimSlotId;
            IsEngaging = db.IsEngaging;
        }
    }
}
