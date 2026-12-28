using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Components;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Solar output 1 AU from a reference star, shared by the ship designer (the fitted collectors) and the component
    /// designer (one panel). The reference is the main star of the system being viewed, else of the capital's system.
    /// No ImGui, so it can be tested without a GUI.
    /// </summary>
    public sealed class SolarAt1AU
    {
        /// <summary>kW absorbed 1 AU from the reference star, or NaN when there is no star to measure against.</summary>
        public double Output { get; private set; } = double.NaN;
        public string StarName { get; private set; } = "";
        public string SystemName { get; private set; } = "";
        public double Luminosity { get; private set; }
        public bool FromCapital { get; private set; }
        private string? _systemKey;

        /// <summary>
        /// Recomputes <see cref="Output"/> when the components changed (<paramref name="force"/>) or the reference
        /// system changed: <paramref name="viewed"/>, else the capital's (the faction's first colony), its heaviest star.
        /// </summary>
        public void Refresh(StarSystem? viewed, FactionInfoDB faction, int factionId,
            IEnumerable<(ComponentDesign design, int count)> components, bool force)
        {
            StarSystem? system = viewed;
            bool fromCapital = false;
            if (system == null)
            {
                fromCapital = true;
                var capital = faction.Colonies.FirstOrDefault(c => c?.Manager is StarSystem);
                system = capital?.Manager as StarSystem;
            }
            string key = system?.ID ?? "";
            if (!force && key == _systemKey)
                return;
            _systemKey = key;
            FromCapital = fromCapital;
            Output = double.NaN;
            StarName = "";
            SystemName = "";
            Luminosity = 0;
            if (system == null)
                return;
            var star = MainStar(system);
            if (star == null)
                return;
            StarName = star.GetName(factionId);
            SystemName = system.NameDB?.GetName(factionId) ?? StarName;
            Luminosity = star.TryGetDataBlob<Pulsar4X.Galaxy.StarInfoDB>(out var info) ? info.Luminosity : 0;
            Output = AtDistance(star, Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu, components);
        }

        /// <summary>"Solar Output (1 AU, Sol)".</summary>
        public string Label => OutputLabel(StarName);

        /// <summary>"Solar Output (1 AU, Sol)".</summary>
        public static string OutputLabel(string starName)
            => string.IsNullOrEmpty(starName) ? "Solar Output (1 AU)" : "Solar Output (1 AU, " + starName + ")";

        /// <summary>Explains <see cref="Output"/>. <paramref name="whatAbsorbs"/> starts the text, e.g. "What the fitted collectors absorb".</summary>
        public string Tooltip(string whatAbsorbs)
        {
            string where = FromCapital
                ? "the capital's system (" + SystemName + "); no system is being viewed"
                : "the system being viewed (" + SystemName + ")";
            return whatAbsorbs + " 1 AU from " + StarName + " (L = "
                + Luminosity.ToString("0.00") + "), the main star of " + where + ".\n"
                + "Uses the star's emission spectrum and each panel's absorption band, as the running ship does.\n"
                + "Output falls with the square of distance and differs around other stars.";
        }

        /// <summary>The system's heaviest star with an emission profile, or null.</summary>
        public static Entity? MainStar(StarSystem system)
            => system.GetStarsSortedByDryMass().FirstOrDefault(s => s.HasDataBlob<Pulsar4X.Sensors.SensorProfileDB>());

        /// <summary>
        /// kW the solar panels absorb at <paramref name="distance_m"/> from <paramref name="star"/>, from its
        /// spectrum, the way EnergyGenHotloopProcessor.SolarAt does for a live ship (one star only):
        /// SensorTools.AttenuatedForDistanceList then AbsorbedPower per panel, times the panel count.
        /// </summary>
        public static double AtDistance(Entity star, double distance_m, IEnumerable<(ComponentDesign design, int count)> components)
        {
            if (!(distance_m > 0) || !star.TryGetDataBlob<Pulsar4X.Sensors.SensorProfileDB>(out var profile))
                return double.NaN;
            return Absorbed(Pulsar4X.Sensors.SensorTools.AttenuatedForDistanceList(profile, distance_m, 100), components); // W/m²
        }

        /// <summary>kW the solar panels absorb under <paramref name="star"/> (a preset, or a body's own star) at its distance.</summary>
        public static double Under(PreviewStar star, IEnumerable<(ComponentDesign design, int count)> components)
            => Absorbed(new List<Pulsar4X.Sensors.EMData> { new() { WaveForm = star.Waveform, Magnitude = star.Flux_Wm2 } }, components);

        static double Absorbed(List<Pulsar4X.Sensors.EMData> emissions, IEnumerable<(ComponentDesign design, int count)> components)
        {
            double total = 0;
            foreach (var (design, count) in components)
            {
                if (count <= 0 || design == null || !design.TryGetAttribute<EnergySolarGenerationAtb>(out var panel))
                    continue;
                total += EnergyGenHotloopProcessor.AbsorbedPower(panel, emissions) * 0.001 * count; // W to kW
            }
            return total;
        }

        /// <summary>
        /// The component designer's current solar attribute, or null when the template makes none. The designer
        /// rebuilds its attributes on every input change, so a new instance means the inputs changed. A freshly
        /// opened template has not built them yet, so that is done here.
        /// </summary>
        public static EnergySolarGenerationAtb? LivePanel(ComponentDesigner designer)
        {
            if (designer.TryGetAttribute<EnergySolarGenerationAtb>(out var panel))
                return panel;
            if (!designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(EnergySolarGenerationAtb) && p.IsEnabled))
                return null;
            designer.SetAttributes();
            return designer.TryGetAttribute<EnergySolarGenerationAtb>(out panel) ? panel : null;
        }
    }
}
