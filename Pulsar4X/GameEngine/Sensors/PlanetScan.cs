using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Colonies;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Events;
using Pulsar4X.Galaxy;
using Pulsar4X.GeoSurveys;
using Pulsar4X.Movement;
using Pulsar4X.Orbital;
using Pulsar4X.Extensions;

namespace Pulsar4X.Sensors
{
    /// <summary>What a faction's passive sensors have read off a body (<see cref="PlanetScanRecord.Fields"/>).</summary>
    [Flags]
    public enum PlanetScanFields
    {
        None = 0,
        BodyType = 1,
        Temperature = 2,
        Albedo = 4,
        Gravity = 8,
        Atmosphere = 16,
        SpectralHint = 32,
    }

    /// <summary>A faction's best passive-sensor reading of one body (<see cref="GeoSurveyableDB.SensorScans"/>).</summary>
    public class PlanetScanRecord
    {
        /// <summary>The body passed the resolution gate (<see cref="PlanetScan.GateElements"/>) at least once: it is sensor-scanned.</summary>
        [JsonProperty] public bool Scanned;
        /// <summary>Most resolution elements across the disc in a detection, n.</summary>
        [JsonProperty] public double BestElements;
        /// <summary>Best quality (triangle model) of any detection with at least one element across the disc, 0-1.</summary>
        [JsonProperty] public float BestQuality;
        [JsonProperty] public PlanetScanFields Fields;
        /// <summary>A spectral-type hint with no amounts ("carbon-rich", "silicate", "metallic", …); empty until read.</summary>
        [JsonProperty] public string SpectralHint = "";
        [JsonProperty] public DateTime ScannedAt;
    }

    /// <summary>One receiver's reading of a body now.</summary>
    public readonly record struct PlanetScanReading(double Elements, double Strength_W, float Quality, bool ThermalSeen, double FractionalBandwidth)
    {
        public bool Detected => Strength_W > 0;
        public bool PassesGate => Detected && Elements >= PlanetScan.GateElements;
    }

    /// <summary>
    /// The first planet scan is a passive-sensor job (docs/plans/sensor-rework.md, "First planet scan by passive sensor").
    /// A body is sensor-scanned for a faction once one of its passive sensors detects it with at least
    /// <see cref="GateElements"/> resolution elements across its disc (n = diameter / (R θ), <see cref="SensorResolution"/>).
    /// Being sensor-scanned lets the faction found a colony there (<see cref="GeoSurveyLevels.CanFoundColony"/>), as the
    /// Surface survey (L1) does. The quality of the detections fills a ladder of what the faction knows of the body:
    /// body type, temperature, albedo, gravity, rough atmosphere and a spectral hint. Mineral amounts stay with geo surveys.
    /// </summary>
    public static class PlanetScan
    {
        /// <summary>Resolution elements across the disc a first scan needs (Jon, 2026-12-14: keep 100).</summary>
        public const double GateElements = 100;

        /// <summary>Quality that reads the body type.</summary>
        public const float BodyTypeQuality = 0.2f;
        /// <summary>Quality that reads the albedo (from brightness and size).</summary>
        public const float AlbedoQuality = 0.4f;
        /// <summary>Quality that reads gravity and a spectral hint.</summary>
        public const float GravityQuality = 0.5f;
        /// <summary>Quality that, with a narrow band (<see cref="AtmosphereMaxFraction"/>), reads a rough atmosphere.</summary>
        public const float AtmosphereQuality = 0.8f;
        /// <summary>Widest band, Δλ/λ, that gives the spectral detail for a rough atmosphere.</summary>
        public const double AtmosphereMaxFraction = 0.5;

        /// <summary>Planet thermal emissivity times σ, as in <see cref="SensorTools.PlanetEmmisionSig"/>.</summary>
        const double Sigma = 5.670373e-8;

        /// <summary>The body's diameter, m (0 without a <see cref="MassVolumeDB"/>).</summary>
        public static double Diameter_m(Entity body)
            => body.TryGetDataBlob<MassVolumeDB>(out var mv) ? 2 * mv.RadiusInM : 0;

        /// <summary>The range, m, inside which <paramref name="receiver"/> resolves <paramref name="body"/> to the gate.</summary>
        public static double GateRange_m(SensorReceiverAtb receiver, Entity body)
            => SensorResolution.RangeForElements_m(receiver, Diameter_m(body), GateElements);

        /// <summary>
        /// The flux, W/m² per waveform, a sensor at <paramref name="sensorPosition"/> gets from <paramref name="body"/>, and
        /// the waveform of its thermal glow. A body with a <see cref="SensorProfileDB"/> uses it; a Sol body loaded from
        /// JSON has none, so its reflected starlight (phase included) and its blackbody glow are worked out here.
        /// </summary>
        public static Dictionary<EMWaveForm, double> BodySignal(Entity body, Vector3 sensorPosition, List<Entity> illuminators, out EMWaveForm? thermal)
        {
            if (!body.TryGetDataBlob<PositionDB>(out var positionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var bodyPosition = positionDB.AbsolutePosition;
            body.TryGetDataBlob<SystemBodyInfoDB>(out var info);
            body.TryGetDataBlob<SensorProfileDB>(out var profile);
            if (HasSpectra(profile))
                return BodySignal(body, bodyPosition, info, profile, null, sensorPosition, illuminators, null, out thermal);
            body.TryGetDataBlob<MassVolumeDB>(out var mv);
            return BodySignal(body, bodyPosition, info, null, mv, sensorPosition, illuminators, null, out thermal);
        }

        static bool HasSpectra(SensorProfileDB? profile) => profile != null && (profile.EmittedEMSpectra.Count > 0 || profile.ReflectedEMSpectra.Count > 0);

        /// <summary>An illuminator's place and profile, read once for a pass over the bodies.</summary>
        readonly record struct Light(Entity Star, Vector3 Position, SensorProfileDB Profile);

        static Light LightOf(Entity star)
        {
            if (!star.TryGetDataBlob<PositionDB>(out var starPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var starPosition = starPositionDB.AbsolutePosition;
            if (!star.TryGetDataBlob<SensorProfileDB>(out var sensorProfileDB)) throw new KeyNotFoundException(nameof(SensorProfileDB));
            return new Light(star, starPosition, sensorProfileDB);
        }

        static Dictionary<EMWaveForm, double> BodySignal(Entity body, Vector3 bodyPosition, SystemBodyInfoDB? info, SensorProfileDB? profile, MassVolumeDB? mv,
            Vector3 sensorPosition, List<Entity> illuminators, Light[]? lights, out EMWaveForm? thermal)
        {
            thermal = null;
            if (HasSpectra(profile))
            {
                if (info != null && profile!.EmittedEMSpectra.Count > 0)
                    thermal = profile.EmittedEMSpectra[0].WaveForm;
                return SensorTools.AttenuatedForDistance(profile, bodyPosition, sensorPosition);
            }

            var dict = new Dictionary<EMWaveForm, double>();
            if (mv == null || info == null)
                return dict;
            double r = mv.RadiusInM;
            double albedo = info.Albedo;
            double factor = SensorTools.AttenuationFactor((bodyPosition - sensorPosition).Length());
            for (int i = 0; i < illuminators.Count; i++)
            {
                var star = illuminators[i];
                if (star == body)
                    continue;
                var light = lights != null ? lights[i] : LightOf(star);
                var starPosition = light.Position;
                double phase = SensorTools.ReflectionPhase(starPosition, bodyPosition, sensorPosition);
                double starRange = (starPosition - bodyPosition).Length();
                foreach (var emitted in light.Profile.EmittedEMSpectra)
                {
                    double reflected = SensorTools.AttenuationCalc(emitted.Magnitude, starRange) * Math.PI * r * r * albedo;
                    dict.TryGetValue(emitted.WaveForm, out double sum);
                    dict[emitted.WaveForm] = sum + reflected * phase * factor;
                }
            }
            double kelvin = info.BaseTemperature + 273.15;
            if (kelvin > 0)
            {
                thermal = SensorTools.BlackbodyWaveform(kelvin);
                double glow = (1 - albedo) * Sigma * Math.Pow(kelvin, 4) * 4 * Math.PI * r * r;
                dict.TryGetValue(thermal, out double sum);
                dict[thermal] = sum + glow * factor;
            }
            return dict;
        }

        /// <summary>What <paramref name="receiver"/> at <paramref name="sensorPosition"/> reads off <paramref name="body"/> now.</summary>
        public static PlanetScanReading Read(SensorReceiverAtb receiver, Entity body, Vector3 sensorPosition, List<Entity> illuminators)
        {
            if (!body.TryGetDataBlob<PositionDB>(out var bodyPositionDB)) throw new KeyNotFoundException(nameof(PositionDB));
            var bodyPosition = bodyPositionDB.AbsolutePosition;
            double range = (bodyPosition - sensorPosition).Length();
            double elements = SensorResolution.ResolutionElements(receiver, Diameter_m(body), range);
            var signal = BodySignal(body, sensorPosition, illuminators, out var thermal);
            return Reading(receiver, elements, signal, thermal);
        }

        static PlanetScanReading Reading(SensorReceiverAtb receiver, double elements, Dictionary<EMWaveForm, double> signal, EMWaveForm? thermal)
        {
            var detection = SensorTools.DetectonQuality(receiver, signal);
            bool thermalSeen = false;
            if (thermal != null && signal.TryGetValue(thermal, out var thermalFlux))
            {
                var band = receiver.RecevingWaveformCapabilty;
                bool coversPeak = thermal.WavelengthAverage_nm >= band.WavelengthMin_nm && thermal.WavelengthAverage_nm <= band.WavelengthMax_nm;
                thermalSeen = coversPeak && SensorTools.DetectonQuality(receiver, new Dictionary<EMWaveForm, double> { { thermal, thermalFlux } }).SignalStrength_W > 0;
            }
            return new PlanetScanReading(elements, detection.SignalStrength_W, detection.SignalQuality, thermalSeen, SensorResolution.FractionalBandwidth(receiver));
        }

        /// <summary>The ladder fields a reading that passed the gate fills.</summary>
        public static PlanetScanFields FieldsFor(PlanetScanReading reading)
        {
            var fields = PlanetScanFields.None;
            if (!reading.PassesGate)
                return fields;
            if (reading.Quality >= BodyTypeQuality)
                fields |= PlanetScanFields.BodyType;
            if (reading.ThermalSeen)
                fields |= PlanetScanFields.Temperature;
            if (reading.Quality >= AlbedoQuality)
                fields |= PlanetScanFields.Albedo;
            if (reading.Quality >= GravityQuality)
                fields |= PlanetScanFields.Gravity | PlanetScanFields.SpectralHint;
            if (reading.Quality >= AtmosphereQuality && reading.FractionalBandwidth <= AtmosphereMaxFraction)
                fields |= PlanetScanFields.Atmosphere;
            return fields;
        }

        /// <summary>
        /// A spectral-type hint from what light can tell, no amounts: gas and ice giants by type, rocks by albedo
        /// (dark carbon-rich, mid silicate, bright metallic or icy).
        /// </summary>
        public static string SpectralHintFor(SystemBodyInfoDB info)
        {
            switch (info.BodyType)
            {
                case BodyType.GasGiant:
                case BodyType.GasDwarf:
                    return "hydrogen-helium";
                case BodyType.IceGiant:
                    return "ices and hydrogen";
            }
            double albedo = info.Albedo;
            if (albedo < 0.1)
                return "carbon-rich";
            if (albedo < 0.25)
                return "silicate";
            if (info.BaseTemperature < -100)
                return "icy";
            return "metallic";
        }

        /// <summary>The ladder fields a record holds, as words ("body type, temperature, albedo"), plus its spectral hint.</summary>
        public static string KnownText(PlanetScanRecord record)
        {
            var parts = new List<string>();
            if ((record.Fields & PlanetScanFields.BodyType) != 0) parts.Add("body type");
            if ((record.Fields & PlanetScanFields.Temperature) != 0) parts.Add("temperature");
            if ((record.Fields & PlanetScanFields.Albedo) != 0) parts.Add("albedo");
            if ((record.Fields & PlanetScanFields.Gravity) != 0) parts.Add("gravity");
            if ((record.Fields & PlanetScanFields.Atmosphere) != 0) parts.Add("rough atmosphere");
            string text = string.Join(", ", parts);
            if (record.SpectralHint.Length > 0)
                text += (text.Length > 0 ? "; " : "") + "spectrum: " + record.SpectralHint;
            return text;
        }

        /// <summary>True when <paramref name="factionId"/> has sensor-scanned the body (passed the gate once).</summary>
        public static bool IsScanned(GeoSurveyableDB? geo, int factionId)
            => geo?.SensorScans != null && geo.SensorScans.TryGetValue(factionId, out var record) && record != null && record.Scanned;

        /// <summary>The faction's record for the body, or null.</summary>
        public static PlanetScanRecord? RecordFor(Entity body, int factionId)
            => body.TryGetDataBlob<GeoSurveyableDB>(out var geo) && geo.SensorScans != null && geo.SensorScans.TryGetValue(factionId, out var record) ? record : null;

        /// <summary>Folds <paramref name="reading"/> into the faction's record; returns true when this reading made the body scanned.</summary>
        public static bool Record(GeoSurveyableDB geo, int factionId, SystemBodyInfoDB info, PlanetScanReading reading, DateTime at)
        {
            if (!reading.Detected)
                return false;
            geo.SensorScans ??= new SafeDictionary<int, PlanetScanRecord>();
            if (!geo.SensorScans.TryGetValue(factionId, out var record) || record == null)
            {
                record = new PlanetScanRecord();
                geo.SensorScans[factionId] = record;
            }
            record.BestElements = Math.Max(record.BestElements, reading.Elements);
            record.BestQuality = Math.Max(record.BestQuality, reading.Quality);
            if (!reading.PassesGate)
                return false;
            bool first = !record.Scanned;
            record.Scanned = true;
            record.Fields |= FieldsFor(reading);
            if ((record.Fields & PlanetScanFields.SpectralHint) != 0)
                record.SpectralHint = SpectralHintFor(info);
            if (first)
                record.ScannedAt = at;
            return first;
        }

        /// <summary>
        /// Run from <see cref="SensorScan"/>: each passive sensor of <paramref name="scanner"/> reads every body in its
        /// system that has a survey record. Only bodies inside about the gate range of some sensor cost more than a distance.
        /// </summary>
        internal static void ScanBodies(Entity scanner, SensorAbilityDB ability, Vector3 position, DateTime at)
        {
            var manager = scanner.Manager;
            if (manager == null)
                return;
            var receivers = ability.InstanceAtributes;
            int count = receivers.Count;
            double[]? angles = null;
            for (int i = 0; i < count; i++)
            {
                if (receivers[i].IsEnergyGen)
                    continue;
                angles ??= new double[count];
                angles[i] = SensorResolution.AngularResolution_rad(receivers[i]);
            }
            if (angles == null)
                return;
            int factionId = scanner.FactionOwnerID;
            List<Entity>? illuminators = null;
            Light[]? lights = null;
            foreach (var body in manager.GetAllEntitiesWithDataBlob<GeoSurveyableDB>())
            {
                if (!body.TryGetDataBlob<MassVolumeDB>(out var mv))
                    continue;
                double diameter = 2 * mv.RadiusInM;
                if (diameter <= 0 || !body.TryGetDataBlob<PositionDB>(out var bodyPositionDB))
                    continue;
                var bodyPosition = bodyPositionDB.AbsolutePosition;
                double range = (bodyPosition - position).Length();
                SystemBodyInfoDB? info = null;
                GeoSurveyableDB? geo = null;
                Dictionary<EMWaveForm, double>? signal = null;
                EMWaveForm? thermal = null;
                bool announced = false;
                for (int i = 0; i < count; i++)
                {
                    var receiver = receivers[i];
                    if (receiver.IsEnergyGen)
                        continue;
                    // SensorResolution.ResolutionElements, with the receiver's angle worked out once.
                    double elements = diameter > 0 ? diameter / (Math.Max(1, range) * angles[i]) : 0;
                    // Under one element across the disc the body is a point: nothing for the ladder or the gate.
                    if (elements < 1)
                        continue;
                    if (info == null)
                    {
                        if (!body.TryGetDataBlob<SystemBodyInfoDB>(out info))
                            break;
                        if (!body.TryGetDataBlob<GeoSurveyableDB>(out geo)) throw new KeyNotFoundException(nameof(GeoSurveyableDB));
                    }
                    if (announced)
                    {
                        var again = Read(receiver, body, position, illuminators!);
                        if (Record(geo!, factionId, info, again, at))
                            Announce(manager, factionId, body, again, at);
                        continue;
                    }
                    if (illuminators == null)
                    {
                        illuminators = SensorProfileTools.Illuminators(manager);
                        lights = new Light[illuminators.Count];
                        for (int l = 0; l < lights.Length; l++)
                            lights[l] = LightOf(illuminators[l]);
                    }
                    if (signal == null)
                    {
                        body.TryGetDataBlob<SensorProfileDB>(out var profile);
                        signal = BodySignal(body, bodyPosition, info, profile, mv, position, illuminators, lights, out thermal);
                    }
                    var reading = Reading(receiver, elements, signal, thermal);
                    if (Record(geo!, factionId, info, reading, at))
                    {
                        Announce(manager, factionId, body, reading, at);
                        // Whatever heard of it may have changed the body or the stars.
                        announced = true;
                        for (int l = 0; l < lights!.Length; l++)
                            lights[l] = LightOf(illuminators[l]);
                    }
                }
            }
        }

        static void Announce(EntityManager manager, int factionId, Entity body, PlanetScanReading reading, DateTime at)
        {
            if (manager.Game == null)
                return;
            string name = body.GetName(factionId);
            string text = $"Sensor scan of {name} complete: {reading.Elements:N0} resolution elements across it, quality {reading.Quality * 100:N0} %. A colony may be founded there.";
            manager.Game.Events.Publish(Event.Create(EventType.SensorScanCompleted, at, text, factionId, manager.ManagerID, body.Id));
        }

        /// <summary>
        /// The faction's best reading of the body now, over every passive sensor it has in the body's system (ships and
        /// colonies): for the survey views' "needs a sensor scan" line. Default when it has none there.
        /// </summary>
        public static PlanetScanReading BestReadingNow(Entity body, int factionId)
        {
            var best = default(PlanetScanReading);
            var manager = body.Manager;
            if (manager == null || !body.HasDataBlob<PositionDB>() || !body.HasDataBlob<MassVolumeDB>())
                return best;
            var illuminators = SensorProfileTools.Illuminators(manager);
            foreach (var scanner in manager.GetAllEntitiesWithDataBlob<SensorAbilityDB>())
            {
                if (scanner.FactionOwnerID != factionId)
                    continue;
                var position = SensorScan.ScannerPosition(scanner);
                if (position == null)
                    continue;
                if (!scanner.TryGetDataBlob<SensorAbilityDB>(out var ability)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
                foreach (var receiver in ability.InstanceAtributes)
                {
                    if (receiver.IsEnergyGen)
                        continue;
                    var reading = Read(receiver, body, position.Value, illuminators);
                    if (reading.Elements > best.Elements || (reading.Elements == best.Elements && reading.Quality > best.Quality))
                        best = reading;
                }
            }
            return best;
        }

        /// <summary>The best gate range, m, of the faction's passive sensors on ships for <paramref name="body"/>: how close a ship must come.</summary>
        public static double BestShipGateRange_m(Entity body, int factionId)
        {
            double best = 0;
            var manager = body.Manager;
            if (manager == null)
                return 0;
            foreach (var scanner in manager.GetAllEntitiesWithDataBlob<SensorAbilityDB>())
            {
                if (scanner.FactionOwnerID != factionId || scanner.HasDataBlob<ColonyInfoDB>())
                    continue;
                if (!scanner.TryGetDataBlob<SensorAbilityDB>(out var sensorAbilityDB)) throw new KeyNotFoundException(nameof(SensorAbilityDB));
                foreach (var receiver in sensorAbilityDB.InstanceAtributes)
                    if (!receiver.IsEnergyGen)
                        best = Math.Max(best, GateRange_m(receiver, body));
            }
            return best;
        }
    }
}
