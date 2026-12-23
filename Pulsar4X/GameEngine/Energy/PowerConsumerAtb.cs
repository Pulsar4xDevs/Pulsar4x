using System;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Energy
{
    /// <summary>
    /// A colony installation's nameplate electrical draw, in kW, and its shortfall tier.
    /// The colony grid (<see cref="ColonyPowerProcessor"/>) sums these from the installed
    /// designs, so install and uninstall do nothing there. On a ship (energy phase 6) install adds
    /// the draw to <see cref="EnergyGenAbilityDB.AuxDemand"/>: it runs on spare output once the
    /// store is full, so warp and charging come first.
    /// </summary>
    public class PowerConsumerAtb : IComponentDesignAttribute
    {
        /// <summary>Nameplate draw of one installation, in kW.</summary>
        [JsonProperty]
        public double Draw_kW { get; internal set; }

        [JsonProperty]
        public PowerTier Tier { get; internal set; }

        /// <summary>
        /// Production lines only: the energy a line can turn into work, kW (x 24 = kWh a day), which caps
        /// its daily points (IndustryTools.LineEnergyBudget_kWh). <see cref="Draw_kW"/> is then the installed
        /// load, process plus lights, HVAC and machine tools, which a busy line draws in full. 0 (and any
        /// other consumer, or a design from an older save) means the process capacity is <see cref="Draw_kW"/>.
        /// </summary>
        [JsonProperty]
        public double ProcessCapacity_kW { get; internal set; }

        /// <summary>The process capacity: <see cref="ProcessCapacity_kW"/>, or <see cref="Draw_kW"/> when it is not set.</summary>
        [JsonIgnore]
        public double EffectiveProcessCapacity_kW => ProcessCapacity_kW > 0 ? ProcessCapacity_kW : Draw_kW;

        [JsonConstructor]
        private PowerConsumerAtb() { }

        /// <summary>A production line: installed load <paramref name="drawKw"/>, energy-to-work capacity <paramref name="processCapacityKw"/>.</summary>
        public PowerConsumerAtb(double drawKw, double tier, double processCapacityKw) : this(drawKw, tier)
        {
            ProcessCapacity_kW = double.IsFinite(processCapacityKw) ? Math.Max(0, processCapacityKw) : 0;
        }

        public PowerConsumerAtb(double drawKw, double tier)
        {
            Draw_kW = double.IsFinite(drawKw) ? Math.Max(0, drawKw) : 0;
            int t = (int)Math.Round(tier);
            Tier = Enum.IsDefined(typeof(PowerTier), t) ? (PowerTier)t : PowerTier.Industry;
        }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (parentEntity.HasDataBlob<Colonies.ColonyInfoDB>() || !(Draw_kW > 0))
                return;
            EnergyGenAbilityDB? genDB;
            if (!parentEntity.TryGetDataBlob(out genDB))
            {
                genDB = new EnergyGenAbilityDB(parentEntity.StarSysDateTime);
                parentEntity.SetDataBlob(genDB);
            }
            else
            {
                EnergyGenProcessor.CatchUp(parentEntity, genDB);
            }
            // A laser draws only while engaged (LaserEngagement): installing it idle adds nothing.
            if (componentInstance != null && LaserEngagement.IsPoweredLaser(componentInstance.Design))
                LaserEngagement.RefreshAuxDemand(parentEntity);
            else
                genDB.AuxDemand += Draw_kW;
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (parentEntity.HasDataBlob<Colonies.ColonyInfoDB>() || !(Draw_kW > 0))
                return;
            if (!parentEntity.TryGetDataBlob<EnergyGenAbilityDB>(out var genDB))
                return;
            EnergyGenProcessor.CatchUp(parentEntity, genDB);
            if (componentInstance != null && LaserEngagement.IsPoweredLaser(componentInstance.Design))
            {
                LaserEngagement.RefreshAuxDemand(parentEntity, componentInstance);
                return;
            }
            genDB.AuxDemand = Math.Max(0, genDB.AuxDemand - Draw_kW);
            if (genDB.AuxDemand < 1e-12)
                genDB.AuxDemand = 0;
        }

        public string AtbName() => "Power Draw";

        public string AtbDescription() => "Draws " + Draw_kW.ToString("0.###") + " kW (" + Tier + " priority)";
    }
}
