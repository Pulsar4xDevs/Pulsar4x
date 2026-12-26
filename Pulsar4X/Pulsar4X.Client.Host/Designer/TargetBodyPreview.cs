using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Energy;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Movement;
using Pulsar4X.Names;
using Pulsar4X.Api;
using Pulsar4X.Storage;

namespace Pulsar4X.Client
{
    /// <summary>How a preview row reads: plain, a pass (green) or a fail (red).</summary>
    public enum PreviewVerdict { None, Yes, No }

    /// <summary>One row of the component designer's statistics table for the previewed world.</summary>
    public sealed record PreviewRow(string Label, string Value, string Tooltip, PreviewVerdict Verdict = PreviewVerdict.None);

    /// <summary>
    /// One entry of the "Preview at" dropdown: a body, the player's colony on it (or null), the text shown and the star system it is in.
    /// </summary>
    public sealed record TargetBodyOption(Entity Body, Entity? Colony, string Label, string SystemName);

    /// <summary>
    /// The component designer's "Preview at" world: which bodies it lists, which it starts on, and the statistics rows for a part on
    /// that world (solar output there, whether shuttles and spaceports reach orbit from it, whether drop pods can land on it). A
    /// design-time preview: of the design, only an auto name whose rule has {Body} or {Star} follows it. No ImGui, so it can be tested without a GUI.
    /// </summary>
    public static class TargetBodyPreview
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Asteroids smaller than this (radius, m) are left out of the "All bodies" list.</summary>
        public const double MinAsteroidRadius_m = 200_000;

        /// <summary>Attributes whose statistics depend on the world the part is used at.</summary>
        static readonly Type[] BodyDependent =
        {
            typeof(EnergySolarGenerationAtb), typeof(CargoTransferAtb), typeof(DropPodAtb), typeof(Pulsar4X.Sensors.SensorReceiverAtb),
        };

        /// <summary>True when the template being designed has a statistic that depends on the world: solar, cargo transfer, drop pods or a sensor (its star).</summary>
        public static bool IsBodyDependent(ComponentDesigner designer)
            => designer.ComponentDesignProperties.Values.Any(p => p.IsEnabled && p.AttributeType != null && BodyDependent.Contains(p.AttributeType));

        /// <summary>True when the design is previewed under a star the player can pick (the Light dropdown): a sensor or solar panels.</summary>
        public static bool IsLightDependent(ComponentDesigner designer)
            => Live<Pulsar4X.Sensors.SensorReceiverAtb>(designer) is { IsEnergyGen: false } || Live<EnergySolarGenerationAtb>(designer) != null;

        /// <summary>
        /// The {Body} and {Star} of the design's name: the "Preview at" body, and the star it is previewed under (the
        /// <paramref name="light"/> preset picked, else the body's own). Both empty for a template that does not show the picker, and
        /// a preset is ignored for one that does not show the Light dropdown, so a pick made for another template never gets into a name.
        /// </summary>
        public static (string Body, string Star) NamePlaces(ComponentDesigner designer, Entity? body, int factionId, PreviewStar? light)
        {
            if (body is not { IsValid: true } || !IsBodyDependent(designer))
                return ("", "");
            string star = light != null && IsLightDependent(designer) ? light.Name : StarOf(body)?.GetName(factionId) ?? "";
            return (body.GetName(factionId), star);
        }

        /// <summary>The designer's current attribute of type <typeparamref name="T"/>, built when a fresh template has not built it yet; else null.</summary>
        public static T? Live<T>(ComponentDesigner designer) where T : class, IComponentDesignAttribute
        {
            if (designer.TryGetAttribute<T>(out var atb))
                return atb;
            if (!designer.ComponentDesignProperties.Values.Any(p => p.AttributeType == typeof(T) && p.IsEnabled))
                return null;
            designer.SetAttributes();
            return designer.TryGetAttribute<T>(out atb) ? atb : null;
        }

        /// <summary>The body a colony stands on, or null.</summary>
        static Entity? BodyOf(Entity? colony)
            => colony is { IsValid: true } && colony.TryGetDataBlob<ColonyInfoDB>(out var info) && info.PlanetEntity is { IsValid: true } body ? body : null;

        /// <summary>The faction's colonies that stand on a body, the first (the homeworld) first.</summary>
        static List<(Entity Colony, Entity Body)> ColoniesWithBodies(FactionInfoDB faction)
        {
            var list = new List<(Entity, Entity)>();
            foreach (var colony in faction.Colonies)
                if (BodyOf(colony) is { } body && list.All(c => c.Item2 != body))
                    list.Add((colony, body));
            return list;
        }

        /// <summary>
        /// The world the dropdown starts on: the homeworld (the faction's first colony); with no colonies, Earth in the viewed system;
        /// else null (only the 1 AU figures are shown).
        /// </summary>
        public static Entity? DefaultBody(FactionInfoDB faction, StarSystem? viewed)
        {
            var colonies = ColoniesWithBodies(faction);
            if (colonies.Count > 0)
                return colonies[0].Body;
            return viewed?.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>()
                .FirstOrDefault(b => b.TryGetDataBlob<NameDB>(out var name) && name.DefaultName == "Earth");
        }

        /// <summary>
        /// The dropdown's entries. Colonies only: the faction's colonies, the homeworld first, then by system and distance from the star.
        /// <paramref name="allBodies"/>: every planet, dwarf planet, moon and large asteroid of each system with a colony (and the viewed
        /// system), by distance from the star with each planet's moons after it, indented; colonies are marked.
        /// </summary>
        public static List<TargetBodyOption> Options(FactionInfoDB faction, int factionId, StarSystem? viewed, bool allBodies)
        {
            var colonies = ColoniesWithBodies(faction);
            Entity? home = colonies.Count > 0 ? colonies[0].Body : null;
            Entity? ColonyOn(Entity body) => colonies.FirstOrDefault(c => c.Body == body).Colony;
            string SystemName(Entity body) => (body.Manager as StarSystem)?.NameDB?.GetName(factionId) ?? "";

            var options = new List<TargetBodyOption>();
            if (!allBodies)
            {
                foreach (var (colony, body) in colonies.OrderBy(c => c.Body == home ? 0 : 1)
                             .ThenBy(c => SystemName(c.Body)).ThenBy(c => StarDistance_m(c.Body)))
                    options.Add(new TargetBodyOption(body, colony, body.GetName(factionId) + (body == home ? " (homeworld)" : ""), SystemName(body)));
                return options;
            }

            var systems = new List<StarSystem>();
            foreach (var (_, body) in colonies)
                if (body.Manager is StarSystem s && !systems.Contains(s))
                    systems.Add(s);
            if (viewed != null && !systems.Contains(viewed))
                systems.Add(viewed);

            foreach (var system in systems)
            {
                var bodies = system.GetAllEntitiesWithDataBlob<SystemBodyInfoDB>().Where(Listed).ToList();
                var planets = bodies.Where(b => b.GetSOIParentEntity()?.HasDataBlob<StarInfoDB>() == true).OrderBy(StarDistance_m);
                string systemName = system.NameDB?.GetName(factionId) ?? "";
                foreach (var planet in planets)
                {
                    options.Add(new TargetBodyOption(planet, ColonyOn(planet), Label(planet, ColonyOn(planet), home, factionId, ""), systemName));
                    var moons = bodies.Where(b => b.GetSOIParentEntity() == planet)
                        .OrderBy(m => m.TryGetDataBlob<PositionDB>(out var pos) ? pos.RelativePosition.Length() : 0);
                    foreach (var moon in moons)
                        options.Add(new TargetBodyOption(moon, ColonyOn(moon), Label(moon, ColonyOn(moon), home, factionId, "    "), systemName));
                }
            }
            return options;
        }

        static string Label(Entity body, Entity? colony, Entity? home, int factionId, string indent)
            => indent + body.GetName(factionId) + (body == home ? " (homeworld)" : colony != null ? " (colony)" : "");

        /// <summary>Listed under "All bodies": not a comet, and an asteroid only when large.</summary>
        static bool Listed(Entity body)
        {
            if (!body.TryGetDataBlob<SystemBodyInfoDB>(out var info))
                return false;
            var type = info.BodyType;
            if (type == BodyType.Comet)
                return false;
            if (type == BodyType.Asteroid)
                return body.TryGetDataBlob<MassVolumeDB>(out var mv) && mv.RadiusInM >= MinAsteroidRadius_m;
            return body.HasDataBlob<PositionDB>();
        }

        /// <summary>The star the body (or the planet it is a moon of) goes round, or null.</summary>
        public static Entity? StarOf(Entity body)
        {
            var at = body.GetSOIParentEntity();
            for (int depth = 0; at != null && depth < 8; depth++)
            {
                if (at.HasDataBlob<StarInfoDB>())
                    return at;
                at = at.GetSOIParentEntity();
            }
            return null;
        }

        /// <summary>The body's distance from its own star now (m), or NaN with no star.</summary>
        public static double StarDistance_m(Entity body)
        {
            var star = StarOf(body);
            if (star == null || !body.TryGetDataBlob<PositionDB>(out var pos) || !star.TryGetDataBlob<PositionDB>(out var starPos))
                return double.NaN;
            return (pos.AbsolutePosition - starPos.AbsolutePosition).Length();
        }

        /// <summary>The share of the sunlight above the air a solar farm on the ground gets, day average: the sun up about half
        /// the day (a colony works out its own day and night) x atmosphere factor.</summary>
        public static double SurfaceFactor(Entity body)
            => ColonyPowerProcessor.SolarDayFraction * ColonyPowerProcessor.SolarAtmosphereFactor(body);

        static double PressureAtm(Entity body)
            => body.TryGetDataBlob<AtmosphereDB>(out var air) && air.Exists ? Math.Max(0, air.Pressure) : 0;

        static string Air(Entity body)
            => SurfaceLaunch.HasAtmosphere(body) ? "air " + PressureAtm(body).ToString("0.00", Inv) + " atm" : "airless";

        static string Mps(double v) => v.ToString("0", Inv) + " m/s";

        static PreviewVerdict Verdict(bool yes) => yes ? PreviewVerdict.Yes : PreviewVerdict.No;

        /// <summary>
        /// Solar output of <paramref name="components"/> at the body: in orbit there (its distance from its own star, the star's
        /// spectrum, as a ship's panels) and, with <paramref name="surface"/>, on the ground (the colony model: full output by day, none at night, about half a day of sun, and
        /// the atmosphere factor 1 / (1 + 1.5 x pressure in atm)).
        /// </summary>
        /// <param name="light">A preset star (<see cref="SensorDesignPreview.Presets"/>) to light the panels instead of the body's own; the body still gives the air.</param>
        public static List<PreviewRow> SolarRows(Entity body, int factionId, IEnumerable<(ComponentDesign design, int count)> components, bool surface,
            PreviewStar? light = null)
        {
            var rows = new List<PreviewRow>();
            string name = body.GetName(factionId);
            var star = StarOf(body);
            double distance = StarDistance_m(body);
            if (light == null && (star == null || !double.IsFinite(distance)))
            {
                rows.Add(new PreviewRow("Solar Output", "unknown", name + " goes round no star to measure against."));
                return rows;
            }
            double au = (light?.Distance_m ?? distance) / Pulsar4X.Orbital.UniversalConstants.Units.MetersPerAu;
            double space = light != null ? SolarAt1AU.Under(light, components) : SolarAt1AU.AtDistance(star!, distance, components);
            string where = light != null ? "at " + au.ToString("0.00", Inv) + " AU from a " + light.Name + " star"
                : "at " + name + "'s distance from " + star!.GetName(factionId) + " now (" + au.ToString("0.000", Inv) + " AU)";
            if ((light ?? SensorDesignPreview.StarFor(body, factionId)) is { } lit)
                rows.Add(new PreviewRow("Lit by", $"{lit.Name}, peak {lit.Peak_nm:0} nm, {lit.Flux_Wm2:0} W/m²",
                    "A panel works best with its ideal absorption wavelength at the star's peak (\"Tune to star\"),\nand gives less under a star of another colour."));
            rows.Add(new PreviewRow(
                "Solar Output (" + au.ToString("0.00", Inv) + " AU)",
                double.IsFinite(space) ? Stringify.Power(space) : "unknown",
                "What one panel absorbs in space " + where + ",\nfrom the star's spectrum, as a ship's panels in orbit there.\nOutput falls with the square of the distance."));
            if (!surface)
                return rows;
            double factor = SurfaceFactor(body);
            double atmosphere = ColonyPowerProcessor.SolarAtmosphereFactor(body);
            double ground = space * factor;
            rows.Add(new PreviewRow(
                "On the surface",
                double.IsFinite(ground) ? Stringify.Power(ground) : "unknown",
                "Day-average output of one panel on the ground at " + name + ", as a colony works it out:\n"
                + "in space " + (double.IsFinite(space) ? Stringify.Power(space) : "?")
                + " x " + ColonyPowerProcessor.SolarDayFraction.ToString("0.0", Inv) + " (sun up about half a day: full output by day, none at night)"
                + " x " + atmosphere.ToString("0.00", Inv) + " (atmosphere: 1 / (1 + 1.5 x " + PressureAtm(body).ToString("0.00", Inv) + " atm))"
                + " = x" + factor.ToString("0.00", Inv) + "."));
            return rows;
        }

        /// <summary>
        /// Cargo transfer at the body: the climb from the ground to low orbit, and whether the part's range covers it.
        /// <paramref name="groundInstallation"/>: a colony's Spaceport (both ways within range); else a ship's shuttle bay (lands
        /// within range, lifts only off a body that does not need a Spaceport). Cargo drop pods 1219: for a shuttle bay, a last row on
        /// cargo packed in drop pods, which goes down where the shuttles cannot.
        /// </summary>
        public static List<PreviewRow> TransferRows(Entity body, int factionId, CargoTransferAtb transfer, bool groundInstallation)
        {
            var rows = new List<PreviewRow>();
            string name = body.GetName(factionId);
            // A Spaceport is judged at the default low orbit, the Hohmann out to it included.
            double climb = groundInstallation ? SpaceportFuel.LowOrbitDv_mps(body).Up_mps : SurfaceLaunch.LaunchDv_mps(body);
            bool air = SurfaceLaunch.HasAtmosphere(body);
            bool needsPort = SurfaceLaunch.NeedsSpaceport(body);
            double range = transfer.TransferRange_ms;
            string why = air ? "it has an atmosphere" : "the climb is over " + Mps(SurfaceLaunch.SpaceportNeededAboveDv_mps);
            string rangeText = "range " + Mps(range);
            string numbers = "Needs " + Mps(climb) + " from the ground to low orbit; this part's range is " + Mps(range) + ".\n";

            rows.Add(new PreviewRow("Ground to low orbit", Mps(climb) + ", " + Air(body),
                "Delta-v from " + name + "'s surface to a low orbit: its circular speed plus a tenth for gravity losses,\n"
                + "plus 700 m/s x the square root of the surface pressure in atm"
                + (groundInstallation ? ", and the Hohmann transfer out to low orbit.\n" : ".\n")
                + "A ship in a higher orbit adds the Hohmann transfer between the two orbits."));

            double rate = transfer.Bay.RateAt(climb);
            bool reaches = rate > 0;
            if (groundInstallation)
            {
                rows.Add(new PreviewRow("Reaches orbit", (reaches ? "yes, " : "no, ") + rangeText,
                    numbers + "A colony's Spaceport lifts and lands cargo both ways when its range covers the climb to the ship's orbit\n"
                    + "(the climb to low orbit, plus the Hohmann out to a higher one).", Verdict(reaches)));
                rows.Add(new PreviewRow("Spaceport needed", needsPort ? (air ? "yes (air)" : "yes (heavy)") : "no",
                    needsPort
                        ? "Only a Spaceport on the colony can lift cargo off " + name + ": " + why + ". Ship shuttles still land cargo there within their range."
                        : "Ships' shuttles can lift cargo off " + name + " too (airless, climb at most " + Mps(SurfaceLaunch.SpaceportNeededAboveDv_mps) + ")."));
            }
            else
            {
                rows.Add(new PreviewRow("Lands cargo", (reaches ? "yes, " : "no, ") + rangeText,
                    numbers + "Ship shuttles bring cargo down when their range covers the way down (the climb, plus the Hohmann from a higher orbit).",
                    Verdict(reaches)));
                bool lifts = !needsPort && reaches;
                rows.Add(new PreviewRow("Lifts cargo",
                    needsPort ? "no, Spaceport only" : (reaches ? "yes, " : "no, ") + rangeText,
                    needsPort
                        ? "Only a Spaceport on the colony lifts cargo off " + name + ": " + why + "."
                        : numbers + "Shuttles lift cargo off airless, low-gravity worlds (climb at most " + Mps(SurfaceLaunch.SpaceportNeededAboveDv_mps) + ") within their range.",
                    Verdict(lifts)));
            }

            rows.Add(new PreviewRow("Transfer rate", reaches ? rate.ToString("0.###", Inv) + " kg/s" : "0 (out of reach)",
                "What this part adds to the transfer rate for cargo between " + name + "'s surface and low orbit (before crew)."
                + (transfer.RatedDv_ms > 0
                    ? "\nIts rated " + transfer.TransferRate_kgs.ToString("0.###", Inv) + " kg/s is at " + Mps(transfer.RatedDv_ms)
                      + ": a nearer orbit takes less fuel, so each launch carries more\n(up to "
                      + (transfer.MaxPayloadKg / 1000).ToString("0", Inv) + " t, all a launch vehicle holds); a further one less."
                    : "")));
            if (transfer.RatedDv_ms > 0)
                rows.Add(new PreviewRow("Max range (1 kg)", Mps(range),
                    "The delta-v from the ground at which a launch carries only 1 kg; nothing goes further. The same on every world."));

            // Cargo drop pods 1219: where the shuttles cannot land, cargo packed in drop pods still goes down from low orbit.
            if (!groundInstallation)
            {
                bool pods = air || climb <= DropPods.MaxRetroLandingDv_mps;
                rows.Add(new PreviewRow("Cargo in drop pods", pods ? (air ? "lands, chutes" : "lands, retro-rockets") : "no, too heavy",
                    "Cargo packed in drop pods (tick \"Pack in drop pods\" when loading it) is dropped from low orbit one way down onto a colony\n"
                    + "with no Spaceport, whatever these shuttles reach: aerobraking and parachutes where there is air, retro-rockets on an\n"
                    + "airless world whose way down is at most " + Mps(DropPods.MaxRetroLandingDv_mps) + ". It unpacks where it lands. "
                    + "The shuttles push the pods out at their rate.", Verdict(pods)));
            }
            return rows;
        }

        /// <summary>
        /// Drop pods onto the body: the pods one unit of <paramref name="massKg"/> packs into, and whether they can come down there from
        /// low orbit (aerobraking on a world with air; retro-landing on an airless one within <see cref="DropPods.MaxRetroLandingDv_mps"/>).
        /// </summary>
        public static List<PreviewRow> DropPodRows(Entity body, int factionId, DropPodAtb pod, double massKg)
        {
            var rows = new List<PreviewRow>();
            string name = body.GetName(factionId);
            int pods = pod.PodsFor(massKg);
            rows.Add(new PreviewRow("Drop pods per unit", pods.ToString(Inv) + " (" + pod.KgPerPod.ToString("0", Inv) + " kg each)",
                "One unit of " + massKg.ToString("0", Inv) + " kg is packed into " + pods + " pod" + (pods == 1 ? "" : "s")
                + " (at most " + pod.MaxPods + ")."));

            double climb = SurfaceLaunch.LaunchDv_mps(body);
            string rules = "With air the pods aerobrake and come down on parachutes, from an orbit whose deorbit burn is at most "
                           + Mps(DropPods.MaxDeorbitDv_mps) + " (a low orbit always is).\n"
                           + "On an airless world they retro-land on their own rockets when the way down from orbit is at most "
                           + Mps(DropPods.MaxRetroLandingDv_mps) + ".";
            if (SurfaceLaunch.HasAtmosphere(body))
                rows.Add(new PreviewRow("Drop pods land", "yes, aerobrake + chutes", rules, PreviewVerdict.Yes));
            else
            {
                bool lands = climb <= DropPods.MaxRetroLandingDv_mps;
                rows.Add(new PreviewRow("Drop pods land",
                    (lands ? "yes, retro-rockets " : "no, ") + climb.ToString("0", Inv) + " of " + Mps(DropPods.MaxRetroLandingDv_mps),
                    rules + (lands ? "" : "\n" + name + " is too heavy for them: build a Spaceport there instead."), Verdict(lands)));
            }
            return rows;
        }

        /// <summary>Whether a part that only works within a gravity, pressure or temperature range (infrastructure) works on the body.</summary>
        public static List<PreviewRow> ToleranceRows(Entity body, int factionId, GravityToleranceAtb? gravity, PressureToleranceAtb? pressure,
            TemperatureToleranceAtb? temperature)
        {
            var rows = new List<PreviewRow>();
            if (gravity == null && pressure == null && temperature == null)
                return rows;
            string name = body.GetName(factionId);
            double g = body.TryGetDataBlob<SystemBodyInfoDB>(out var info) ? info.Gravity : 0;
            double p = body.TryGetDataBlob<AtmosphereDB>(out var air) ? air.Pressure : 0;
            double t = TemperatureToleranceAtb.BodyTemperature(body);
            bool gravityOk = gravity?.SupportsBodyGravity(g) ?? true;
            bool pressureOk = pressure?.SupportsBodyPressure(p) ?? true;
            bool temperatureOk = temperature?.SupportsBodyTemperature(t) ?? true;
            var parts = new List<string>();
            if (gravity != null)
                parts.Add("gravity " + g.ToString("0.00", Inv) + " m/s² (works " + gravity.MinGravity.ToString("0.##", Inv) + " to " + gravity.MaxGravity.ToString("0.##", Inv) + ")");
            if (pressure != null)
                parts.Add("pressure " + p.ToString("0.00", Inv) + " atm (works " + pressure.MinPressure.ToString("0.##", Inv) + " to " + pressure.MaxPressure.ToString("0.##", Inv) + ")");
            if (temperature != null)
                parts.Add("temperature " + t.ToString("0", Inv) + " °C (works " + temperature.MinTemperature.ToString("0", Inv) + " to " + temperature.MaxTemperature.ToString("0", Inv) + ")");
            var outOfRange = new List<string>();
            if (!gravityOk)
                outOfRange.Add("gravity");
            if (!pressureOk)
                outOfRange.Add("pressure");
            if (!temperatureOk)
                outOfRange.Add("temperature");
            bool ok = outOfRange.Count == 0;
            rows.Add(new PreviewRow("Works here", ok ? "yes" : "no, " + string.Join(", ", outOfRange) + " out of range",
                "On " + name + ": " + string.Join(";\n", parts) + ".\nOutside its range the part supports no one there.", Verdict(ok)));
            return rows;
        }

        /// <summary>The designer's input for the wavelength its solar panels absorb best, or null (a prefab's is fixed).</summary>
        public static ComponentDesignProperty? SolarWavelength(ComponentDesigner designer)
            => designer.ComponentDesignProperties.TryGetValue("Ideal Absorption Wavelength", out var wavelength) && wavelength.IsEnabled ? wavelength : null;

        /// <summary>All the preview rows for the part being designed, at <paramref name="body"/>.</summary>
        /// <param name="light">For a sensor or solar panels: a preset star to light them instead of the body's (<see cref="SensorDesignPreview.Presets"/>).</param>
        public static List<PreviewRow> Rows(ComponentDesigner designer, Entity body, int factionId, PreviewStar? light = null)
        {
            var rows = new List<PreviewRow>();
            if (Live<Pulsar4X.Sensors.SensorReceiverAtb>(designer) is { IsEnergyGen: false } receiver)
                rows.AddRange(SensorDesignPreview.Rows(body, factionId, receiver, light));
            bool onGround = designer.GetActiveMountTypes().Contains(ComponentMountType.PlanetInstallation);
            if (Live<EnergySolarGenerationAtb>(designer) is { } panel)
            {
                var design = new ComponentDesign();
                design.AttributesByType[typeof(EnergySolarGenerationAtb)] = panel;
                rows.AddRange(SolarRows(body, factionId, new[] { (design, 1) }, onGround, light));
            }
            if (Live<CargoTransferAtb>(designer) is { } transfer)
                rows.AddRange(TransferRows(body, factionId, transfer, onGround));
            if (Live<DropPodAtb>(designer) is { } pod)
                rows.AddRange(DropPodRows(body, factionId, pod, designer.MassValue));
            var gravity = Live<GravityToleranceAtb>(designer);
            var pressure = Live<PressureToleranceAtb>(designer);
            var temperature = Live<TemperatureToleranceAtb>(designer);
            rows.AddRange(ToleranceRows(body, factionId, gravity, pressure, temperature));
            return rows;
        }
    }
}
