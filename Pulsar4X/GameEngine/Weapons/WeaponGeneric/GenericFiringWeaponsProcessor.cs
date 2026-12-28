using System;
using GameEngine.People;
using Pulsar4X.Colonies;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Engine.Orders;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Weapons;

public class GenericFiringWeaponsProcessor : IFullRateHotloopProcessor
{
    public void Init(Game game)
    {
        //do nothing
    }

    public void ProcessEntity(Entity entity, int deltaSeconds)
    {
        if(entity.TryGetDataBlob<GenericFiringWeaponsDB>(out var db))
            UpdateWeapons(db);
    }

    public int ProcessManager(EntityManager manager, int deltaSeconds)
    {
        var list = manager.GetAllDataBlobsOfType<GenericFiringWeaponsDB>();
        foreach(GenericFiringWeaponsDB db in list)
            UpdateWeapons(db);
        return list.Count;
    }

    private void UpdateWeapons(GenericFiringWeaponsDB db)
    {
        // Lasers in the firing list are engaged and draw their recharge power (LaserEngagement).
        if (db.OwningEntity != null)
            LaserEngagement.RefreshAuxDemand(db.OwningEntity);
        //fire weapons that are able: each needs its fire control's lock (FireControlTracking), updated once a second.
        for (int i = 0; i < db.WpnIDs.Length; i++)
        {
            int shots = (int)(db.InternalMagQty[i] / db.AmountPerShot[i]);
            if (shots >= db.MinShotsPerfire[i] && db.OwningEntity != null)
            {
                db.ShotsFiredThisTick[i] = shots;
                var tgt = db.FireControlStates[i].Target;
                if(tgt != null && tgt.IsValid)
                {
                    var track = FireControlTracking.Update(db.OwningEntity, db.FireControlStates[i], db.OwningEntity.StarSysDateTime);
                    // A colony below the horizon: beams and guns hold fire; a missile goes if it can fly round on an arc.
                    bool overHorizon = !track.Locked && track.BelowHorizon && db.FireInstructions[i] is MissileLauncherAtb arcLauncher
                        && arcLauncher.ReachesOverHorizon(db.OwningEntity, tgt, db.WeaponStates[i]);
                    if (!track.Locked && !overHorizon)
                    {
                        db.ShotsFiredThisTick[i] = 0;
                        continue; // no lock: hold fire, keep the magazine
                    }
                    if (!overHorizon && db.FireInstructions[i] is MissileLauncherAtb launcher && !launcher.InLaunchRange(db.OwningEntity, track, db.WeaponStates[i]))
                    {
                        db.ShotsFiredThisTick[i] = 0;
                        continue; // the loaded missile cannot reach the track's intercept: hold it
                    }
                    db.FireInstructions[i].FireWeapon(db.OwningEntity, tgt, shots, db.WeaponStates[i]);
                    OfficerSeatsDB.GrantWorkXp(db.OwningEntity, OfficerSeatRole.Weapons, db.OwningEntity.StarSysDateTime);
                    db.InternalMagQty[i] -= shots * db.AmountPerShot[i];
                    db.WeaponStates[i].InternalMagCurAmount = db.InternalMagQty[i];
                }
                else
                {
                    // If we encounter an invalid target check to see if any valid targets exist
                    ValidateTargetExists(db, db.FireControlStates);
                }
            }
        }

        //reload all internal magazines, up to full (Math.Max here used to fill an empty magazine in one tick and let a
        //magazine that was not firing grow past its size). A weapon that draws ship power (a laser's PowerConsumerAtb)
        //reloads at the share of the ship's loads its power plant serves; the fraction of a point carries over.
        double powerShare = -1;
        for (int i = 0; i < db.WpnIDs.Length ; i++)
        {
            var tickReloadAmount = db.ReloadAmountsPerSec[i];
            var state = db.WeaponStates[i];
            if (state.ComponentInstance.Design.TryGetAttribute<PowerConsumerAtb>(out var draw) && draw.Draw_kW > 0)
            {
                if (powerShare < 0)
                    powerShare = ShipLoadShare(db.OwningEntity);
                double charge = state.ReloadCarry + tickReloadAmount * powerShare;
                tickReloadAmount = (int)charge;
                state.ReloadCarry = charge - tickReloadAmount;
            }
            var magQty = Math.Min(db.InternalMagQty[i] + tickReloadAmount, db.InternalMagSizes[i]);
            db.InternalMagQty[i] = magQty;
            db.WeaponStates[i].InternalMagCurAmount = magQty;
        }
    }

    /// <summary>
    /// Share of a ship's sensor and weapon loads (<see cref="EnergyGenAbilityDB.AuxDemand"/>) its power serves now, 0 to 1:
    /// 0 with no power plant or store. A colony's weapons run on the colony grid and get 1.
    /// </summary>
    internal static double ShipLoadShare(Entity? entity)
    {
        if (entity == null || entity.HasDataBlob<ColonyInfoDB>())
            return 1;
        if (!entity.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB) || !(genDB.AuxDemand > 0))
            return 0;
        return Math.Clamp(genDB.AuxServed / genDB.AuxDemand, 0, 1);
    }

    /// <summary>
    /// Check if each of the FireControlAbilityStates have a valid target,
    /// if not issue the cease firing command for that fire control.
    /// </summary>
    ///<param name="genericFiringWeaponsDB"></param>
    /// <param name="fireControlAbilityStates"></param>
    private void ValidateTargetExists(GenericFiringWeaponsDB genericFiringWeaponsDB, FireControlAbilityState[] fireControlAbilityStates)
    {
        for(int i  = 0; i < fireControlAbilityStates.Length; i++)
        {
            if(fireControlAbilityStates[i].Target == null || !fireControlAbilityStates[i].Target.IsValid)
            {
                SetOpenFireControlOrder.CreateCmd(
                    genericFiringWeaponsDB.OwningEntity.Manager.Game,
                    genericFiringWeaponsDB.OwningEntity.FactionOwnerID,
                    genericFiringWeaponsDB.OwningEntity.Id,
                    fireControlAbilityStates[i].ID,
                    SetOpenFireControlOrder.FireModes.CeaseFire);
                return; // We only need to send the CeaseFire command once
            }
        }
    }

    public TimeSpan RunFrequency { get; } = TimeSpan.FromSeconds(1);
    public TimeSpan FirstRunOffset { get; } = TimeSpan.Zero;
    public Type GetParameterType { get; } = typeof(GenericFiringWeaponsDB);
}