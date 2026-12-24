using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Components;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;
using Pulsar4X.Api;

namespace Pulsar4X.Ships
{
    /// <summary>
    /// The ship-launch side of a site-built Spaceport: its launch pads also lift the colony's
    /// finished shipyard hulls (and its launch queue) to low orbit. One <see cref="LaunchPad"/> per
    /// Spaceport pad, each taking ships up to <see cref="MaxTonnage"/> kg and burning
    /// <see cref="LaunchFuel"/>. The Prefab Spaceport has no such attribute: it moves cargo only.
    /// </summary>
    public class LaunchComplexAtb : IComponentDesignAttribute
    {
        /// <summary>
        /// The launch fuel of a design or pad that has none: a save from before the design chose
        /// one, or a pad made without a design. Matches the template's default.
        /// </summary>
        public const string DefaultLaunchFuel = CoreIds.Rp1;

        /// <summary>The propellants a Spaceport's pads may burn. The one list every launch fuel id is checked against.</summary>
        public static readonly IReadOnlyList<string> AllowedLaunchFuels = new[] { CoreIds.Rp1, CoreIds.Methalox, CoreIds.Hydrolox };

        /// <summary>
        /// The launch fuel to use for an id from a design, a pad or a save: the id when it is on
        /// <see cref="AllowedLaunchFuels"/>, else <see cref="DefaultLaunchFuel"/>. Null, empty,
        /// whitespace, unknown ids and plant fuels such as fissile fuels all give rp-1.
        /// </summary>
        public static string NormalizeLaunchFuel(string? fuelId)
        {
            string id = fuelId?.Trim() ?? "";
            return AllowedLaunchFuels.Contains(id) ? id : DefaultLaunchFuel;
        }

        [JsonProperty]
        public double MaxTonnage { get; private set; }

        /// <summary>
        /// Cargo id of the propellant this design's pads burn for launches, picked in the
        /// component designer's "Launch Fuel" property and checked by <see cref="NormalizeLaunchFuel"/>
        /// when the design is made. Null in a save from before the choice: see <see cref="LaunchFuel"/>.
        /// </summary>
        [JsonProperty]
        public string? LaunchFuelId { get; private set; }

        /// <summary>The launch fuel, checked by <see cref="NormalizeLaunchFuel"/>.</summary>
        public string LaunchFuel => NormalizeLaunchFuel(LaunchFuelId);

        /// <summary>Ship launch pads one installed component gives the colony: the Spaceport's Launch Pads. At least 1.</summary>
        [JsonProperty]
        public int PadCount { get; private set; } = 1;

        /// <summary>The delta-v (m/s) the pads are rated for: they launch no ship where low orbit takes more (<see cref="SurfaceLimits.Reaches"/>). 0 for no limit.</summary>
        [JsonProperty]
        public double RatedDv_mps { get; private set; }

        [JsonConstructor]
        private LaunchComplexAtb() { }

        public LaunchComplexAtb(double maxTonnage) : this(maxTonnage, DefaultLaunchFuel) { }

        public LaunchComplexAtb(double maxTonnage, string launchFuelId) : this(maxTonnage, launchFuelId, 1) { }

        /// <summary>The Spaceport template's <c>AtbConstrArgs(Ship Launch Mass, Launch Fuel, Launch Pads, Rated Delta-v)</c>, where the pad count comes as a double.</summary>
        public LaunchComplexAtb(double maxTonnage, string launchFuelId, double padCount, double ratedDv_mps) : this(maxTonnage, launchFuelId, (int)Math.Round(padCount))
        {
            RatedDv_mps = ratedDv_mps;
        }

        public LaunchComplexAtb(double maxTonnage, string launchFuelId, int padCount)
        {
            MaxTonnage = maxTonnage;
            LaunchFuelId = NormalizeLaunchFuel(launchFuelId);
            PadCount = Math.Max(1, padCount);
        }

        /// <summary>
        /// Key of a component's <paramref name="index"/>th pad (0-based) in <see cref="LaunchComplexDB.Pads"/>:
        /// the component instance id for the first, "{id}#n" for the rest.
        /// </summary>
        public static string PadKey(string componentInstanceId, int index)
            => index == 0 ? componentInstanceId : componentInstanceId + "#" + (index + 1);

        public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (!parentEntity.TryGetDataBlob<LaunchComplexDB>(out var db))
            {
                db = new LaunchComplexDB();
                parentEntity.SetDataBlob(db);
            }

            for (int i = 0; i < Math.Max(1, PadCount); i++)
            {
                db.Pads[PadKey(componentInstance.UniqueID, i)] = new LaunchPad
                {
                    MaxTonnage = (long)MaxTonnage,
                    RatedDv_mps = RatedDv_mps,
                    // ADA-352: a fuel picked for the colony's Spaceport in the Production tab wins over the design's.
                    LaunchFuelId = parentEntity.TryGetDataBlob<Pulsar4X.Colonies.ColonyInfoDB>(out var colony) && !string.IsNullOrWhiteSpace(colony.SpaceportFuelId)
                        ? NormalizeLaunchFuel(colony.SpaceportFuelId)
                        : LaunchFuel,
                };
            }
        }

        public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
        {
            if (parentEntity.TryGetDataBlob<LaunchComplexDB>(out var db))
            {
                for (int i = 0; i < Math.Max(1, PadCount); i++)
                    db.Pads.Remove(PadKey(componentInstance.UniqueID, i));
                if (db.Pads.Count == 0)
                {
                    parentEntity.RemoveDataBlob<LaunchComplexDB>();
                }
            }
        }

        public string AtbName()
        {
            return "Ship Launch";
        }

        public string AtbDescription()
        {
            string pads = PadCount == 1 ? "1 pad" : PadCount + " pads";
            return $"{pads} launching ships up to {Math.Min(MaxTonnage, SurfaceLimits.EarthCap_kg):N0} kg into orbit from Earth (more where the climb is easier), burning {LaunchFuel}";
        }
    }
}
