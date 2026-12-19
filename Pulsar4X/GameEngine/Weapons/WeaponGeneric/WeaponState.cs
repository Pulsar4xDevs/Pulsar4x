using Newtonsoft.Json;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Serialization;
using Pulsar4X.Components;
using Pulsar4X.Interfaces;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Weapons
{
    public class WeaponState : ComponentTreeHeirarchyAbilityState
    {
        
        [JsonProperty]
        public ComponentInstance WeaponComponentInstance { get; set; }
        [JsonProperty]
        public IFireWeaponInstr FireWeaponInstructions;
        
        [JsonProperty]
        public DateTime CoolDown { get; internal set; }
        [JsonProperty]
        public bool ReadyToFire { get; internal set; }
        
        
        [JsonProperty]
        public string WeaponType = "";
        [JsonIgnore]
        public (string name, double value, ValueTypeStruct valueType)[] WeaponStats;
        [JsonProperty]
        public int InternalMagCurAmount = 0;

        /// <summary>The fraction of a reload point a power-starved weapon has charged but not yet banked (see GenericFiringWeaponsProcessor).</summary>
        [JsonProperty]
        public double ReloadCarry;

        /// <summary>
        /// The missile this launcher is loaded with; null when none is (or the weapon takes no ordnance). Held per
        /// launcher: two launchers of one design can carry different missiles. Set by <see cref="AssignOrdnance"/>.
        /// </summary>
        [JsonProperty]
        public OrdnanceDesign? AssignedOrdnance { get; private set; }


        [JsonConstructor]
        private WeaponState(){}
        
        public WeaponState(ComponentInstance componentInstance, IFireWeaponInstr weaponInstr) : base(componentInstance)
        {
            FireWeaponInstructions = weaponInstr;
            //weapon starts loaded, max value from component design.
            InternalMagCurAmount = componentInstance.Design.GetAttribute<GenericWeaponAtb>().InternalMagSize;
        }
        

        public WeaponState(WeaponState db): base(db.ComponentInstance)
        {
            CoolDown = db.CoolDown;
            ReadyToFire = db.ReadyToFire;
            WeaponComponentInstance = db.WeaponComponentInstance;
            WeaponStats = db.WeaponStats;
            AssignedOrdnance = db.AssignedOrdnance;
            InternalMagCurAmount = db.InternalMagCurAmount;
            ReloadCarry = db.ReloadCarry;

        }
        
        /// <summary>Loads this launcher with <paramref name="ordnanceDesign"/> if its design can take it (<see cref="IFireWeaponInstr.CanLoadOrdnance"/>).</summary>
        public bool AssignOrdnance(OrdnanceDesign ordnanceDesign)
        {
            if (FireWeaponInstructions == null || !FireWeaponInstructions.CanLoadOrdnance(ordnanceDesign))
                return false;
            AssignedOrdnance = ordnanceDesign;
            return true;
        }

        public bool TryGetOrdnance([NotNullWhen(true)] out OrdnanceDesign? ordnanceDesign)
        {
            ordnanceDesign = AssignedOrdnance;
            return ordnanceDesign != null;
        }

        // JSON deserialization callback.
        [OnDeserialized]
        private void Deserialized(StreamingContext context)
        {
            FireWeaponInstructions.SetWeaponState(this);
        }

    }
}
