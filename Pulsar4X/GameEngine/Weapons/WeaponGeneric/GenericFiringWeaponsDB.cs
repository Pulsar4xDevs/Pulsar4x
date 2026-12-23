using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Orbits;
using Pulsar4X.Ships;

namespace Pulsar4X.Weapons
{
    public class GenericFiringWeaponsDB : BaseDataBlob
    {


        public string[] WpnIDs = new string[0];
        public int[] InternalMagSizes = new int[0];
        public int[] InternalMagQty = new int[0]; //this is reload amount not shot amount.
        public int[] ReloadAmountsPerSec = new int[0];
        public int[] AmountPerShot = new int[0];
        public int[] MinShotsPerfire = new int[0];
        public int[] ShotsFiredThisTick = new int[0];
        public IFireWeaponInstr[] FireInstructions = new IFireWeaponInstr[0];
        public double[] LaunchForces = new double[0];
        public FireControlAbilityState[] FireControlStates = new FireControlAbilityState[0];
        public WeaponState[] WeaponStates = new WeaponState[0];

        /// <summary>For loading a save. The arrays come back from the json; PreserveReferencesHandling keeps the
        /// weapon and fire control states the same objects as the ship's live component ability states.</summary>
        [JsonConstructor]
        private GenericFiringWeaponsDB() { }

        internal GenericFiringWeaponsDB(ComponentInstance[] wpns)
        {
            SetWeapons(wpns);
        }

        /// <summary>
        /// A ship that opens fire is in combat. Its marker wakes <see cref="OrbitUpdateCombatProcessor"/>, which then
        /// keeps the markers of the whole system up to date every second.
        /// </summary>
        internal override void OnSetToEntity()
        {
            if (OwningEntity != null)
                Pulsar4X.Energy.LaserEngagement.EngagementChanged(OwningEntity);
            if (OwningEntity != null && OwningEntity.HasDataBlob<ShipInfoDB>() && !OwningEntity.HasDataBlob<OrbitUpdateCombatDB>())
                OwningEntity.SetDataBlob(new OrbitUpdateCombatDB());
        }

        /// <summary>
        /// Adds to exsisting weapons.
        /// not thread safe.
        /// </summary>
        /// <param name="wpns"></param>
        internal void AddWeapons(ComponentInstance[] wpns)
        {
            //first check that the weapons to add don't already exsist in the blob.
            List<ComponentInstance> weaponsToAdd = new List<ComponentInstance>();
            foreach (var wpn in wpns)
            {
                bool add = true;
                foreach (var wpnID in WpnIDs)
                {
                    if (wpn.UniqueID == wpnID)
                        add = false;
                }
                if(add)
                    weaponsToAdd.Add(wpn);
            }
            if (weaponsToAdd.Count == 0)
                return;

            int count = WpnIDs.Length + weaponsToAdd.Count;
            int currentCount = WpnIDs.Length;
            int addCount = weaponsToAdd.Count;


            string[] wpnIDs = new string[count];
            int[] internalMagSizes = new int[count];
            int[] internalMagQty = new int[count];
            int[] reloadAmountsPerSec = new int[count];
            int[] amountPerShot = new int[count];
            int[] minShotsPerfire = new int[count];
            int[] shotsfireThisTick = new int[count];
            IFireWeaponInstr[] fireInstr = new IFireWeaponInstr[count];
            WeaponState[] wpnStates = new WeaponState[count];
            double[] launchForce =  new double[count];

            FireControlAbilityState[] fcStates = new FireControlAbilityState[count];


            if(WpnIDs.Length > 0)
            {
                Array.Copy(WpnIDs, wpnIDs, currentCount); //we can't blockcopy a non primitive.
                Array.Copy(FireControlStates, fcStates, currentCount);
                Array.Copy(FireInstructions, fireInstr, currentCount);
                Array.Copy(WeaponStates, wpnStates, currentCount);
                // Array.Copy counts elements; Buffer.BlockCopy counted bytes here, so a second fire control's
                // AddWeapons zeroed the first one's ints (AmountPerShot 0: divide by zero in the next firing tick).
                Array.Copy(InternalMagSizes, internalMagSizes, currentCount);
                Array.Copy(InternalMagQty, internalMagQty, currentCount);
                Array.Copy(ReloadAmountsPerSec, reloadAmountsPerSec, currentCount);
                Array.Copy(AmountPerShot, amountPerShot, currentCount);
                Array.Copy(MinShotsPerfire, minShotsPerfire, currentCount);
                Array.Copy(ShotsFiredThisTick, shotsfireThisTick, currentCount);
                Array.Copy(LaunchForces, launchForce, currentCount);
            }
            int offset = currentCount;
            for (int i = 0; i < addCount; i++)
            {
                int thisIndex = i + offset;
                GenericWeaponAtb wpnAtb = weaponsToAdd[i].Design.GetAttribute<GenericWeaponAtb>();
                var wpnState = weaponsToAdd[i].GetAbilityState<WeaponState>();

                wpnIDs[thisIndex] = weaponsToAdd[i].UniqueID;
                internalMagSizes[thisIndex] = wpnAtb.InternalMagSize;
                internalMagQty[thisIndex] = wpnState.InternalMagCurAmount;
                reloadAmountsPerSec[thisIndex] = wpnAtb.ReloadAmountPerSec;
                amountPerShot[thisIndex] = wpnAtb.AmountPerShot;
                minShotsPerfire[thisIndex] = wpnAtb.MinShotsPerfire;
                fcStates[thisIndex] = (FireControlAbilityState)wpnState.ParentState;
                wpnStates[thisIndex] = wpnState;
                fireInstr[thisIndex] = wpnState.FireWeaponInstructions;
                shotsfireThisTick[thisIndex] = 0;
                if (weaponsToAdd[i].Design.HasAttribute<MissileLauncherAtb>())
                    launchForce[thisIndex] = weaponsToAdd[i].Design.GetAttribute<MissileLauncherAtb>().LaunchForce;
                else
                {
                    launchForce[thisIndex] = 1;
                }

            }

            WpnIDs = wpnIDs;
            InternalMagSizes = internalMagSizes;
            InternalMagQty = internalMagQty;
            ReloadAmountsPerSec = reloadAmountsPerSec;
            AmountPerShot = amountPerShot;
            MinShotsPerfire = minShotsPerfire;
            FireControlStates = fcStates;
            WeaponStates = wpnStates;
            FireInstructions = fireInstr;
            ShotsFiredThisTick = shotsfireThisTick;
            LaunchForces = launchForce;
        }

        internal void RemoveWeapons(string wpnId)
        {
            ComponentInstance[] wpnInstances = new ComponentInstance[1];
            if (!OwningEntity.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            wpnInstances[0]= componentInstancesDB.AllComponents[wpnId];
            RemoveWeapons(wpnInstances);
        }

        internal void RemoveWeapons(string[] wpnIds)
        {
            ComponentInstance[] wpnInstances = new ComponentInstance[wpnIds.Length];
            for (int i = 0; i < wpnIds.Length; i++)
            {
                if (!OwningEntity.TryGetDataBlob<ComponentInstancesDB>(out var owningEntityComponentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
                wpnInstances[i]= owningEntityComponentInstancesDB.AllComponents[wpnIds[i]];
            }
            RemoveWeapons(wpnInstances);
        }


        /// <summary>
        /// removes weapons from the index.
        /// </summary>
        /// <param name="wpns"></param>
        internal void RemoveWeapons(ComponentInstance[] wpns)
        {
            //Guid[] wpnToRemoveIDs = new Guid[wpns.Length];
            //bool[] keepOrRemove = new bool[WpnIDs.Length];
            List<(string id, int index)> wpnsToKeep = new List<(string, int)>();
            //List<int> removeIndexs;

            for (int i = 0; i < WpnIDs.Length; i++)
            {
                bool keep = true;
                foreach (var wpn in wpns)
                {
                    if (WpnIDs[i] == wpn.UniqueID)
                    {
                        keep = false;
                        var wpnState = wpn.GetAbilityState<WeaponState>();
                        wpnState.InternalMagCurAmount = InternalMagQty[i];
                        break;
                    }
                }
                if(keep)
                    wpnsToKeep.Add((WpnIDs[i], i));
            }

            int count = wpnsToKeep.Count;

            string[] wpnIDs = new string[count];
            int[] internalMagSizes = new int[count];
            int[] internalMagQty = new int[count];
            int[] reloadAmountsPerSec = new int[count];
            int[] amountPerShot = new int[count];
            int[] minShotsPerfire = new int[count];
            IFireWeaponInstr[] fireInstr = new IFireWeaponInstr[count];
            double[] launchForce =  new double[count];
            FireControlAbilityState[] fcStates = new FireControlAbilityState[count];
            WeaponState[] wpnStates = new WeaponState[count];
            int newIndex = 0;
            foreach (var wpn in wpnsToKeep)
            {
                int oldIndex = wpn.index;
                wpnIDs[newIndex] = WpnIDs[oldIndex];
                internalMagSizes[newIndex] = InternalMagSizes[oldIndex];
                internalMagQty[newIndex] = InternalMagQty[oldIndex];
                reloadAmountsPerSec[newIndex] = ReloadAmountsPerSec[oldIndex];
                amountPerShot[newIndex] = AmountPerShot[oldIndex];
                minShotsPerfire[newIndex] = MinShotsPerfire[oldIndex];
                fireInstr[newIndex] = FireInstructions[oldIndex];
                launchForce[newIndex] = LaunchForces[oldIndex];
                fcStates[newIndex] = FireControlStates[oldIndex];
                wpnStates[newIndex] = WeaponStates[oldIndex];
                newIndex++;
            }

            WpnIDs = wpnIDs;
            InternalMagSizes = internalMagSizes;
            InternalMagQty = internalMagQty;
            ReloadAmountsPerSec = reloadAmountsPerSec;
            AmountPerShot = amountPerShot;
            MinShotsPerfire = minShotsPerfire;
            FireControlStates = fcStates;
            WeaponStates = wpnStates;
            FireInstructions = fireInstr;
            LaunchForces = launchForce;
        }

        /// <summary>
        /// Sets weapons, this will remove exsisting.
        /// </summary>
        /// <param name="wpns"></param>
        internal void SetWeapons(ComponentInstance[] wpns)
        {
            int count = wpns.Length;

            string[] wpnIDs = new string[count];
            int[] internalMagSizes = new int[count];
            int[] internalMagQty = new int[count];
            int[] reloadAmountsPerSec = new int[count];
            int[] amountPerShot = new int[count];
            int[] minShotsPerfire = new int[count];
            FireControlAbilityState[] fcStates = new FireControlAbilityState[count];
            WeaponState[] wpnStates = new WeaponState[count];
            IFireWeaponInstr[] fireInstr = new IFireWeaponInstr[count];
            double[] launchForce = new double[count];
            ShotsFiredThisTick = new int[count];
            for (int i = 0; i < count; i++)
            {
                GenericWeaponAtb wpnAtb = wpns[i].Design.GetAttribute<GenericWeaponAtb>();
                var wpnState = wpns[i].GetAbilityState<WeaponState>();

                wpnIDs[i] = wpns[i].UniqueID;
                internalMagSizes[i] = wpnAtb.InternalMagSize;
                internalMagQty[i] = wpnState.InternalMagCurAmount;
                reloadAmountsPerSec[i] = wpnAtb.ReloadAmountPerSec;
                amountPerShot[i] = wpnAtb.AmountPerShot;
                minShotsPerfire[i] = wpnAtb.MinShotsPerfire;
                fcStates[i] = (FireControlAbilityState)wpnState.ParentState;
                wpnStates[i] = wpnState;
                fireInstr[i] = wpnState.FireWeaponInstructions;
                if (wpns[i].Design.HasAttribute<MissileLauncherAtb>())
                    launchForce[i] = wpns[i].Design.GetAttribute<MissileLauncherAtb>().LaunchForce;
                else
                {
                    launchForce[i] = 1;
                }

                ShotsFiredThisTick[i] = 0;
            }

            WpnIDs = wpnIDs;
            InternalMagSizes = internalMagSizes;
            InternalMagQty = internalMagQty;
            ReloadAmountsPerSec = reloadAmountsPerSec;
            AmountPerShot = amountPerShot;
            MinShotsPerfire = minShotsPerfire;
            FireControlStates = fcStates;
            WeaponStates = wpnStates;
            FireInstructions = fireInstr;
            LaunchForces = launchForce;
        }

        public override object Clone()
        {
            throw new NotImplementedException();
        }
    }
}