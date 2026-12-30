using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Weapons;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// EMaser lasers on a ship draw their recharge power only while engaged (Jon, 17 Dec 2026): while the fire control
    /// they are assigned to has a target or is firing (open fire), or while they are in the ship's firing list.
    /// An idle laser draws nothing. Colonies are not affected: their lasers run on the colony grid.
    /// <see cref="EnergyGenAbilityDB.AuxDemand"/> is recomputed from the ship's installed parts whenever one of these changes.
    /// </summary>
    public static class LaserEngagement
    {
        /// <summary>A beam weapon that draws ship power.</summary>
        public static bool IsPoweredLaser(ComponentDesign design)
            => design.HasAttribute<GenericBeamWeaponAtb>() && design.TryGetAttribute<PowerConsumerAtb>(out var draw) && draw.Draw_kW > 0;

        /// <summary>True when the laser is assigned to a fire control with a target or open fire, or is in the firing list.</summary>
        public static bool IsEngaged(Entity ship, ComponentInstance laser)
        {
            if (laser.TryGetAbilityState<WeaponState>(out var state) && state.ParentState is FireControlAbilityState fc)
            {
                if (fc.IsEngaging)
                    return true;
                if (fc.Target != null && fc.Target.IsValid)
                    return true;
            }
            if (ship.TryGetDataBlob<GenericFiringWeaponsDB>(out var firing))
            {
                foreach (var w in firing.WeaponStates)
                    if (w != null && ReferenceEquals(w.ComponentInstance, laser))
                        return true;
            }
            return false;
        }

        /// <summary>
        /// Sets the ship's <see cref="EnergyGenAbilityDB.AuxDemand"/> to the draw of its installed power consumers,
        /// leaving out idle lasers; a station's production line draws a fifth of its load while it has no job. Does nothing on a colony or an entity without parts or power.
        /// </summary>
        /// <param name="removing">A part being uninstalled, left out of the sum.</param>
        public static void RefreshAuxDemand(Entity ship, ComponentInstance? removing = null)
        {
            if (ship == null || ship.HasDataBlob<Colonies.ColonyInfoDB>())
                return;
            if (!ship.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB) || !ship.TryGetDataBlob<ComponentInstancesDB>(out var parts))
                return;
            ship.TryGetDataBlob<Industry.IndustryAbilityDB>(out var industry);
            double sum = 0, sensors = 0;
            foreach (var part in parts.AllComponents.Values)
            {
                if (removing != null && ReferenceEquals(part, removing))
                    continue;
                if (!part.Design.TryGetAttribute<PowerConsumerAtb>(out var draw) || !(draw.Draw_kW > 0))
                    continue;
                if (IsPoweredLaser(part.Design) && !IsEngaged(ship, part))
                    continue;
                sum += industry != null && industry.ProductionLines.ContainsKey(part.UniqueID)
                    ? ColonyPowerProcessor.ProductionDraw_kW(industry, part, draw.Draw_kW, 1)
                    : draw.Draw_kW;
                if (ShipPowerLog.IsSensorLoad(part.Design))
                    sensors += draw.Draw_kW;
            }
            genDB.AuxDemand = sum < 1e-12 ? 0 : sum;
            genDB.SensorDemand = sensors;
        }

        /// <summary>
        /// Call after a fire control's target, open fire or assigned weapons change: runs the ship's power up to now at the
        /// old loads, then recounts them.
        /// </summary>
        public static void EngagementChanged(Entity? ship)
        {
            if (ship == null || ship.HasDataBlob<Colonies.ColonyInfoDB>())
                return;
            if (ship.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB))
                EnergyGenProcessor.CatchUp(ship, genDB);
            RefreshAuxDemand(ship);
        }
    }
}
