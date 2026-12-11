using System;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Weapons
{
    /// <summary>
    /// A point defence mount (a CIWS turret or a longer reaching PD mount). Made by the templates in
    /// <c>pointdefence.json</c> through <c>AtbConstrArgs(range, tracking, rate, effectiveness, finalFireOnly)</c>.
    /// Installing one gives the parent a <see cref="PointDefenceDB"/>; <see cref="PointDefenceProcessor"/> fires it.
    /// </summary>
    public class PointDefenceAtb : IComponentDesignAttribute
    {
        /// <summary>Range at which the mount can engage a missile, m.</summary>
        [JsonProperty] public double Range_m { get; private set; }
        /// <summary>Speed of a missile, relative to the mount, that it still tracks fully, m/s. Faster ones are hit less.</summary>
        [JsonProperty] public double TrackingSpeed_ms { get; private set; }
        /// <summary>Shots per second.</summary>
        [JsonProperty] public double ShotsPerSecond { get; private set; }
        /// <summary>Chance that one shot kills a missile it tracks fully and that is at least the reference size, 0 to 1.</summary>
        [JsonProperty] public double Effectiveness { get; private set; }
        /// <summary>The mount fires only at missiles aimed at its own ship, whatever the mode (a CIWS).</summary>
        [JsonProperty] public bool FinalFireOnly { get; private set; }

        [JsonConstructor]
        private PointDefenceAtb() { }

        public PointDefenceAtb(double range_m, double trackingSpeed_ms, double shotsPerSecond, double effectiveness, bool finalFireOnly)
        {
            Range_m = Math.Max(0, range_m);
            TrackingSpeed_ms = Math.Max(0, trackingSpeed_ms);
            ShotsPerSecond = Math.Max(0, shotsPerSecond);
            Effectiveness = Math.Clamp(effectiveness, 0, 1);
            FinalFireOnly = finalFireOnly;
        }

        /// <summary>Template formulas give numbers; final fire only is any value above a half.</summary>
        public PointDefenceAtb(double range_m, double trackingSpeed_ms, double shotsPerSecond, double effectiveness, double finalFireOnly)
            : this(range_m, trackingSpeed_ms, shotsPerSecond, effectiveness, finalFireOnly > 0.5)
        { }

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.HasDataBlob<PointDefenceDB>())
                parentEntity.SetDataBlob(new PointDefenceDB());
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
        }

        public string AtbName()
        {
            return FinalFireOnly ? "Close-In Weapon System" : "Point Defence";
        }

        public string AtbDescription()
        {
            return $"Engages incoming missiles out to {Range_m / 1000:0.#} km, {ShotsPerSecond:0.#} shots/s, tracks {TrackingSpeed_ms / 1000:0.#} km/s";
        }
    }
}
