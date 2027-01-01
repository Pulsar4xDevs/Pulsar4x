using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Datablobs;
using Pulsar4X.Orbital;
using Pulsar4X.DataStructures;
using Pulsar4X.Extensions;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Movement;

namespace Pulsar4X.Sensors
{

    public static class SensorTools
    {

        /// <param name="torchOn">For an active sensor (<see cref="SensorReceiverAtb.IsActive"/>): its torch is on, so each
        /// target's echo (<see cref="AddEcho"/>) is added to what it receives.</param>
        /// <param name="scanner">The entity scanning: a colony below its horizon, or a ship below a scanning colony's, is not
        /// seen through the body (<see cref="Pulsar4X.Weapons.FireControlTracking.InSight"/>). Null: not checked.</param>
        /// <param name="echoFilter">For a pointed torch (<see cref="SensorReceiverAbility.Pointing"/>): only targets it lets
        /// through are lit. Null: everyone (the sweep).</param>
        /// <param name="echoGain">Extra gain on the echo for a torch held on a sector or a target (longer dwell). 1 for a sweep.</param>
        public static SensorReturnValues[] GetDetectedEntites(SensorReceiverAtb sensorAtb, Vector3 position, List<Entity> detectableEntities, DateTime atDate, int factionOwnerId,  bool filterSameFaction = true, bool torchOn = false,
            Entity? scanner = null, Func<Entity, Vector3, bool>? echoFilter = null, double echoGain = 1)
        {
            SensorReturnValues[] detectionValues = new SensorReturnValues[detectableEntities.Count];
            for (int i = 0; i < detectableEntities.Count; i++)
            {
                var detectableEntity = detectableEntities[i];
                if (filterSameFaction && detectableEntity.FactionOwnerID == factionOwnerId)
                    continue;
                else
                {
                    if(!detectableEntity.TryGetDataBlob<PositionDB>(out var detectablePosDB))
                    {
                        continue;
                    }
                    // The body between them blocks every band.
                    if (scanner != null && !Pulsar4X.Weapons.FireControlTracking.InSight(scanner, position, detectableEntity, detectablePosDB.AbsolutePosition))
                        continue;

                    //TODO: check if the below actualy saves us anything. it might be better just to seperatly loop through each of the entites and set the reflection profiles every so often..
                    // TimeSpan timeSinceLastCalc = atDate - detectableProfile.LastDatetimeOfReflectionSet;
                    // double distanceSinceLastCalc = detectablePosDB.GetDistanceTo_m(detectableProfile.LastPositionOfReflectionSet);
                    // if (timeSinceLastCalc > TimeSpan.FromMinutes(30) || distanceSinceLastCalc > 5000) //TODO: move the time and distance numbers here to settings?
                    //     SetReflectedEMProfile.SetEntityProfile(detectableEntity, atDate);

                    if (!detectableEntity.TryGetDataBlob<SensorProfileDB>(out var detectableProfile)) throw new KeyNotFoundException(nameof(SensorProfileDB));
                    double range = (detectablePosDB.AbsolutePosition - position).Length();
                    bool echo = torchOn && sensorAtb.IsActive && (echoFilter == null || echoFilter(detectableEntity, detectablePosDB.AbsolutePosition));
                    double sigmaRho = echo ? detectableProfile.ReflectionCoefficentAt(sensorAtb.RecevingWaveformCapabilty.WavelengthAverage_nm) : 0;
                    // Phase 6 early-out: nothing it sends can be over the threshold, so skip the waveform work.
                    if (EnableEarlyOut && CannotDetect(sensorAtb, detectableProfile, range, echo ? sigmaRho * echoGain : 0))
                        continue;
                    var attentuatedSignal = AttenuatedForDistance(detectableProfile, detectablePosDB.AbsolutePosition, position);
                    double echoFlux = 0;
                    if (echo)
                        echoFlux = AddEcho(attentuatedSignal, sensorAtb, sigmaRho, range, echoGain);
                    SensorReturnValues detectionValue = DetectonQuality(sensorAtb, attentuatedSignal);
                    if (detectionValue.SignalStrength_W > 0)
                    {
                        // The echo alone over the threshold: the round trip gives the range.
                        detectionValue.EchoRanged = echoFlux > sensorAtb.BestSensitivity_W;
                        detectionValue.ResolutionElements = SensorResolution.ResolutionElements(sensorAtb, TargetSize_m(detectableEntity), range);
                    }
                    detectionValues[i] = detectionValue;
                }
            }

            return detectionValues;
        }
        
        /// <summary>
        /// Adds the echo of <paramref name="receiver"/>'s own torch from a target of albedo × cross section
        /// <paramref name="sigmaRho_m2"/> at <paramref name="range_m"/> to <paramref name="signalAtPosition"/>, under the
        /// receiver's band: P σρ / (4π Ω R⁴) times the processing gain (<see cref="ActiveSensorMath"/>). The gain stands
        /// for comparing the echo with T / G: only the sender knows its waveform, so only its own echoes get it.
        /// </summary>
        /// <returns>The echo flux added, W/m² (gain included).</returns>
        public static double AddEcho(Dictionary<EMWaveForm, double> signalAtPosition, SensorReceiverAtb receiver, double sigmaRho_m2, double range_m, double extraGain = 1)
        {
            double echo = ActiveSensorMath.EchoFlux_Wm2(receiver.TorchPower_W, receiver.BeamSolidAngle_sr, sigmaRho_m2, range_m) * receiver.ProcessingGain * extraGain;
            if (echo <= 0)
                return 0;
            var band = receiver.RecevingWaveformCapabilty;
            signalAtPosition.TryGetValue(band, out double sum);
            signalAtPosition[band] = sum + echo;
            return echo;
        }

        /// <summary>
        /// Phase 6 early-out switch. The bound (<see cref="CannotDetect"/>) never drops a detection, so this is only for
        /// tests that compare the scan with and without it.
        /// </summary>
        internal static bool EnableEarlyOut = true;

        /// <summary>
        /// Upper bound, W, on what <paramref name="profile"/> sends in all directions: every emission and torch at full
        /// strength plus every reflection at full phase (<see cref="SensorProfileDB.PeakReflected_W"/>, kept by the
        /// reflection pass). The emissions' sum is read each time: missiles, colonies and torches change it between passes.
        /// </summary>
        public static double PeakTotal_W(SensorProfileDB profile)
        {
            double total = 0;
            foreach (var emdat in profile.EmittedEMSpectra)
                total += emdat.Magnitude;
            foreach (var emdat in profile.TorchEmissions.Values)
                total += emdat.Magnitude;
            double reflected = profile.PeakReflected_W;
            if (reflected < 0)
            {
                reflected = 0;
                foreach (var emdat in profile.ReflectedEMSpectra)
                    reflected += emdat.Magnitude;
            }
            return total + reflected;
        }

        /// <summary>
        /// True when <paramref name="receiver"/> cannot pick up anything from <paramref name="profile"/> at
        /// <paramref name="range_m"/>: the whole of it (<see cref="PeakTotal_W"/>) over 4π d², plus the receiver's own
        /// echo (<paramref name="echoSigmaRhoGain_m2"/> = σρ × any extra gain, 0 without a torch), is not over its best
        /// threshold. Every in-band share, phase and state factor is at most 1, so no detection is lost (phase 6).
        /// </summary>
        public static bool CannotDetect(SensorReceiverAtb receiver, SensorProfileDB profile, double range_m, double echoSigmaRhoGain_m2 = 0)
        {
            double bound = PeakTotal_W(profile) * AttenuationFactor(range_m);
            if (echoSigmaRhoGain_m2 > 0)
                bound += ActiveSensorMath.EchoFlux_Wm2(receiver.TorchPower_W, receiver.BeamSolidAngle_sr, echoSigmaRhoGain_m2, range_m) * receiver.ProcessingGain;
            return bound <= receiver.BestSensitivity_W;
        }

        /// <summary>A target's size for resolution, m: its diameter from <see cref="MassVolumeDB"/>, else 10 m.</summary>
        public static double TargetSize_m(Entity target)
            => target.TryGetDataBlob<MassVolumeDB>(out var mv) && mv.RadiusInM > 0 ? 2 * mv.RadiusInM : 10;

        /// <summary>
        /// Puts the torch <paramref name="key"/> on <paramref name="owner"/>'s profile: an emission at
        /// <paramref name="band"/> of the torch's effective isotropic power (<see cref="ActiveSensorMath.EffectiveIsotropicPower_W"/>),
        /// heard one-way by every other faction's receivers. An owner with no profile gets one.
        /// </summary>
        /// <param name="beamAxis">A pointed torch's axis (absolute direction); null for a sweep, heard by everyone at main-beam strength.</param>
        /// <param name="beamHalfAngle_rad">Half-angle of the cone heard at main-beam strength; outside it, <see cref="ActiveSensorMath.SidelobeShare"/>.</param>
        public static void SetTorch(Entity owner, string key, EMWaveForm band, double torch_W, double beam_sr, Vector3? beamAxis = null, double beamHalfAngle_rad = 0)
        {
            if (!owner.TryGetDataBlob<SensorProfileDB>(out var profile))
            {
                profile = new SensorProfileDB();
                owner.SetDataBlob(profile);
            }
            profile.TorchEmissions[key] = new EMData
            {
                SourceEntity = owner,
                WaveForm = band,
                Magnitude = ActiveSensorMath.EffectiveIsotropicPower_W(torch_W, beam_sr),
                BeamAxis = beamAxis,
                BeamHalfAngle_rad = beamAxis == null ? 0 : beamHalfAngle_rad,
                SidelobeShare = ActiveSensorMath.SidelobeShare,
            };
        }

        /// <summary>Takes the torch <paramref name="key"/> off <paramref name="owner"/>'s profile.</summary>
        public static void ClearTorch(Entity owner, string key)
        {
            if (owner.TryGetDataBlob<SensorProfileDB>(out var profile))
                profile.TorchEmissions.Remove(key);
        }

        /// <summary>True when <paramref name="owner"/>'s torch <paramref name="key"/> is on.</summary>
        public static bool TorchIsOn(Entity owner, string key)
            => owner.TryGetDataBlob<SensorProfileDB>(out var profile) && profile.TorchEmissions.ContainsKey(key);

        public static SensorReturnValues DetectonQuality(SensorReceiverAtb recever, Dictionary<EMWaveForm, double> signalAtPosition)
        {
            /*
             * Thoughts (spitballing):
             *
             * What we need:
             * detect enough of a signal to get a position
             * decide what "enough" is. probibly get this from the signal strength. - should the target SensorSigDB define what enough is?
             * we could require more than one detection (ie two ships in different locations) to get an acurate position, but that could get tricky to code.
             * and how would we display a non acurate position? maybe a line out to a question mark, showing the angle of detection but not range?
             *
             * detect enough of a signal to get intel if it's a ship
             * decide what "enough" for this is. maybe compare the detected waveform and the emited waveform and compare the angles to see if the triangle is simular.
             *
             * it'd be nifty if we could include background noise in there too, ie so ships close to a sun would be hidden.
             * also have resoulution be required to pick out multiple ships close together instead of just one big signal.
             *
             * With range attenuation, we'll never get the full signal uneless we're right ontop of it.
             * maybe if we get half the emited strength and its a simular triange (all same angles) we get "Full" intel?
             *
             * should we add time into the mix as well? multiple detections over a given time period to get position/velocity/orbitDB?
             *
             *
             * how are multiple components on a ship going to work? they are entitys in and of themselfs, so they could have a SensorSigDB all of thier own.
             * that could help with getting intel on individual components of a target.
             *
             * recever resolution should play into how much gets detected.
             *
             * Note that each entity will(may) have multiple waveforms.
             *
             * Data that can be glened from this detection system:
             * detectedStrength (altitide of the intersecting triangle)
             * detectedArea - the area of the detected intersection, could compare this to the target signal as well.
             * compare angles of the detected intersection and the target signal to see if the shape is simular?
             * if range is known acurately, this could affect the intel gathered.
             */

            /*
            var myPosition = recever.OwningEntity.GetDataBlob<ComponentInstanceInfoDB>().ParentEntity.GetDataBlob<PositionDB>();//recever is a componentDB. not a shipDB
            if (myPosition == null) //then it's probilby a colony
                myPosition = recever.OwningEntity.GetDataBlob<ComponentInstanceInfoDB>().ParentEntity.GetDataBlob<ColonyInfoDB>().PlanetEntity.GetDataBlob<PositionDB>();
            PositionDB targetPosition;
            if( target.OwningEntity.HasDataBlob<PositionDB>())
                targetPosition = target.OwningEntity.GetDataBlob<PositionDB>();
            else
                targetPosition = target.OwningEntity.GetDataBlob<ComponentInstanceInfoDB>().ParentEntity.GetDataBlob<PositionDB>();//target may be a componentDB. not a shipDB
            double distance = PositionDB.GetDistanceBetween(myPosition, targetPosition);

            var detectionResolution = recever.Resolution;

            var signalAtPosition = AttenuatedForDistance(target, distance);
*/
            // Jon's triangle model (docs/plans/sensor-rework.md). Strength: a receiver picks up only the part of each
            // waveform inside its band (InBandShare); the threshold (the upside-down V) rises from BestSensitivity_W at
            // the band's middle to WorstSensitivity_W at its edges, taken where the overlap is centred. The strongest
            // waveform over its threshold is the detection. Quality: SignalDistortion, from the signal's peak.
            double bandMin = recever.RecevingWaveformCapabilty.WavelengthMin_nm;
            double bandPeak = recever.RecevingWaveformCapabilty.WavelengthAverage_nm;
            double bandMax = recever.RecevingWaveformCapabilty.WavelengthMax_nm;
            double halfBand = (bandMax - bandMin) / 2;
            PercentValue quality = new PercentValue(0.0f);
            double detectedMagnatude = 0;
            double snr = 0;
            foreach (var waveSpectra in signalAtPosition)
            {
                var signal = waveSpectra.Key;
                double inBand_W = waveSpectra.Value * InBandShare(signal, bandMin, bandMax);
                if (inBand_W <= recever.BestSensitivity_W)
                    continue;

                double overlapCentre = (Math.Max(bandMin, signal.WavelengthMin_nm) + Math.Min(bandMax, signal.WavelengthMax_nm)) / 2;
                double offPeak = halfBand > 0 ? Math.Clamp(Math.Abs(overlapCentre - bandPeak) / halfBand, 0, 1) : 0;
                double threshold_W = recever.BestSensitivity_W + (recever.WorstSensitivity_W - recever.BestSensitivity_W) * offPeak;

                double waveMagnitude = inBand_W - threshold_W;
                if (waveMagnitude > detectedMagnatude)
                {
                    detectedMagnatude = waveMagnitude;
                    snr = threshold_W > 0 ? inBand_W / threshold_W : double.MaxValue;
                    quality = new PercentValue((float)Math.Clamp(1 - SignalDistortion(signal, bandMin, bandPeak, bandMax), 0, 1));
                }
            }
            return new SensorReturnValues()
            {
                SignalStrength_W = detectedMagnatude,
                SignalQuality = quality,
                SignalToNoise = snr,
            };
        }

        /// <summary>
        /// How badly a receiver with ideal wavelength <paramref name="bandPeak_nm"/> sees the shape of
        /// <paramref name="signal"/>: the offset between the signal's peak and the receiver's ideal wavelength, over the
        /// signal's half-width on the receiver's side (peak to max when the receiver's ideal is longer, min to peak when
        /// shorter), doubled when the signal's peak lies outside the receiver's band. 0 is a perfect match; detection
        /// quality is 1 - distortion. A zero-width side counts as 0 on the peak and 1 off it.
        /// </summary>
        public static double SignalDistortion(EMWaveForm signal, double bandMin_nm, double bandPeak_nm, double bandMax_nm)
        {
            double signalPeak = signal.WavelengthAverage_nm;
            double offset = Math.Abs(bandPeak_nm - signalPeak);
            double halfWidth = bandPeak_nm > signalPeak
                ? signal.WavelengthMax_nm - signalPeak
                : signalPeak - signal.WavelengthMin_nm;
            double distortion = halfWidth > 0 ? offset / halfWidth : (offset > 0 ? 1 : 0);
            if (signalPeak < bandMin_nm || signalPeak > bandMax_nm)
                distortion *= 2;
            return distortion;
        }

        /// <summary>
        /// The share of <paramref name="signal"/>'s power per nm at <paramref name="wavelength_nm"/>: the height of its triangle
        /// (<see cref="EMWaveForm"/>) when the triangle's area is 1. Times its magnitude, W/m² per nm. <see cref="InBandShare"/>
        /// is the area under this. 0 for a zero-width signal, which has no height.
        /// </summary>
        public static double SpectrumAt(EMWaveForm signal, double wavelength_nm)
        {
            double a = signal.WavelengthMin_nm;
            double b = signal.WavelengthMax_nm;
            if (wavelength_nm < a || wavelength_nm > b || b <= a)
                return 0;
            double c = Math.Clamp(signal.WavelengthAverage_nm, a, b);
            double peak = 2 / (b - a);
            if (wavelength_nm < c)
                return peak * (wavelength_nm - a) / (c - a);
            return wavelength_nm > c ? peak * (b - wavelength_nm) / (b - c) : peak;
        }

        /// <summary>
        /// The share, 0-1, of <paramref name="signal"/>'s power that falls between <paramref name="bandMin_nm"/> and
        /// <paramref name="bandMax_nm"/>. The waveform is a triangle (<see cref="EMWaveForm"/>): zero at its min and max,
        /// peaked at its average, so this is the triangle's area inside the band over its whole area. A zero-width signal is
        /// all in or all out.
        /// </summary>
        public static double InBandShare(EMWaveForm signal, double bandMin_nm, double bandMax_nm)
        {
            // A star's light, and the starlight bodies and ships reflect, follows Planck's curve, as for the solar
            // panels, not the triangle drawn between its min and max.
            if (signal.Starlight && signal.Blackbody_K > 0)
                return BlackbodyInBandShare(signal, bandMin_nm, bandMax_nm);
            double a = signal.WavelengthMin_nm;
            double b = signal.WavelengthMax_nm;
            if (b <= a)
                return a >= bandMin_nm && a <= bandMax_nm ? 1 : 0;
            double c = Math.Clamp(signal.WavelengthAverage_nm, a, b);

            // The triangle's cumulative share up to x.
            double Below(double x)
            {
                if (x <= a)
                    return 0;
                if (x >= b)
                    return 1;
                if (x <= c)
                    return (x - a) * (x - a) / ((b - a) * (c - a));
                return 1 - (b - x) * (b - x) / ((b - a) * (b - c));
            }

            return Math.Max(0, Below(bandMax_nm) - Below(bandMin_nm));
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<(double Kelvin, double Min_nm, double Max_nm), double> BlackbodyShares = new();

        /// <summary>
        /// <see cref="InBandShare"/> of a blackbody's light, from <see cref="BlackbodySpectrum"/>, kept per temperature and
        /// band so a scan does not redo Planck's sums for every contact: a system's stars and the sensor bands are few.
        /// </summary>
        static double BlackbodyInBandShare(EMWaveForm signal, double bandMin_nm, double bandMax_nm)
        {
            // One sensor checks contact after contact in the same band against the same star's light, so the last
            // answer is kept per thread and reused without hashing or allocating.
            if (LastBlackbodySignal != null && ReferenceEquals(LastBlackbodySignal, signal) && LastBlackbodyMin_nm == bandMin_nm && LastBlackbodyMax_nm == bandMax_nm)
                return LastBlackbodyShare;
            double share = LookupBlackbodyShare(signal, bandMin_nm, bandMax_nm);
            LastBlackbodySignal = signal;
            LastBlackbodyMin_nm = bandMin_nm;
            LastBlackbodyMax_nm = bandMax_nm;
            LastBlackbodyShare = share;
            return share;
        }

        [ThreadStatic] static EMWaveForm? LastBlackbodySignal;
        [ThreadStatic] static double LastBlackbodyMin_nm;
        [ThreadStatic] static double LastBlackbodyMax_nm;
        [ThreadStatic] static double LastBlackbodyShare;

        static double LookupBlackbodyShare(EMWaveForm signal, double bandMin_nm, double bandMax_nm)
        {
            var key = (signal.Blackbody_K, bandMin_nm, bandMax_nm);
            if (BlackbodyShares.TryGetValue(key, out double share))
                return share;
            share = BlackbodySpectrum.PowerBetween(signal.Blackbody_K, bandMin_nm, bandMax_nm);
            if (BlackbodyShares.Count > 4096)
                BlackbodyShares.Clear();
            BlackbodyShares[key] = share;
            return share;
        }

        /// <summary>
        /// Clears recever InstanceAtributes and InstanceStates lists from the SensorAbilityDB and re-adds the attributes and states.
        /// </summary>
        /// <param name="entity"></param>
        internal static void SetInstances(Entity entity)
        {

            if (!entity.TryGetDataBlob<ComponentInstancesDB>(out var componentInstancesDB)) throw new KeyNotFoundException(nameof(ComponentInstancesDB));
            if (componentInstancesDB.TryGetComponentsByAttribute<SensorReceiverAtb>(out var receivers))
            {
                if (!entity.TryGetDataBlob<SensorAbilityDB>(out var abilityDB))
                {
                    abilityDB = new SensorAbilityDB();
                    entity.SetDataBlob(abilityDB);
                }
                
                abilityDB.InstanceAtributes = new ();
                abilityDB.InstanceStates = new ();
                foreach (var receiverInstance in receivers)
                {
                    //we're cloning the design to the instance here.
                    if (!receiverInstance.TryGetAbilityState<SensorReceiverAbility>(out var abilityState))
                    {
                        abilityState = new SensorReceiverAbility(receiverInstance);
                        receiverInstance.SetAbilityState<SensorReceiverAbility>(abilityState);
                    }
                    //add the state to a list in the SensorAbilityDB
                    abilityDB.InstanceStates.Add(abilityState);
                    //add the SensorReceiverAtb to a list in the SensorAbilityDB
                    var sensorAtb = receiverInstance.Design.GetAttribute<SensorReceiverAtb>();
                    abilityDB.InstanceAtributes.Add(sensorAtb);
                }
                SensorScan.QueueScan(entity);
            }
        }

        /// <summary>
        /// The flux, W/m² per waveform, a sensor at <paramref name="sensorPosition"/> receives from the entity at
        /// <paramref name="targetPosition"/>: everything it emits, plus the starlight it reflects scaled by the phase
        /// (<see cref="ReflectionPhase"/>), all divided by 4π d².
        /// </summary>
        public static Dictionary<EMWaveForm, double> AttenuatedForDistance(SensorProfileDB emissionProfile, Vector3 targetPosition, Vector3 sensorPosition)
        {
            var dict = new Dictionary<EMWaveForm, double>();
            double factor = AttenuationFactor((targetPosition - sensorPosition).Length());
            var owner = emissionProfile.OwningEntity;
            double throttle = -1, reactorLoad = -1;
            foreach (var emdat in emissionProfile.EmittedEMSpectra)
            {
                double magnitude = emdat.Magnitude;
                if (emdat.Kind == EmissionKind.Drive)
                {
                    if (throttle < 0)
                        throttle = DriveLoad(owner);
                    magnitude *= throttle;
                }
                else if (emdat.Kind == EmissionKind.Reactor)
                {
                    if (reactorLoad < 0)
                        reactorLoad = ReactorLoad(owner);
                    magnitude *= reactorLoad;
                }
                if (magnitude <= 0)
                    continue;
                dict.TryGetValue(emdat.WaveForm, out double sum);
                dict[emdat.WaveForm] = sum + magnitude * factor;
            }
            foreach (var emdat in emissionProfile.TorchEmissions.Values)
            {
                dict.TryGetValue(emdat.WaveForm, out double sum);
                dict[emdat.WaveForm] = sum + emdat.Magnitude * BeamShare(emdat, targetPosition, sensorPosition) * factor;
            }
            foreach (var emdat in emissionProfile.ReflectedEMSpectra)
            {
                double phase = 1; // the source is unknown after a load until the next reflection pass
                if (emdat.SourceEntity != null && emdat.SourceEntity.IsValid && emdat.SourceEntity.TryGetDataBlob<PositionDB>(out var sourcePosition))
                    phase = ReflectionPhase(sourcePosition.AbsolutePosition, targetPosition, sensorPosition);
                dict.TryGetValue(emdat.WaveForm, out double sum);
                dict[emdat.WaveForm] = sum + emdat.Magnitude * phase * factor;
            }
            return dict;
        }

        /// <summary>
        /// Share of a drive plume's nameplate a ship shows now (phase 2b): its engines' current throttle
        /// (<see cref="EngineThrottle.Of"/>), so a coasting ship is dark in the plume's band and a burning one loud. A
        /// missile's plume is put on and taken off its profile by its guidance, so it is always 1 here.
        /// </summary>
        public static double DriveLoad(Entity? owner)
        {
            if (owner == null || !owner.IsValid)
                return 1;
            if (owner.HasDataBlob<Pulsar4X.Weapons.MissileGuidanceDB>())
                return 1;
            return EngineThrottle.Of(owner);
        }

        /// <summary>
        /// Share of its reactors' nameplate heat a ship shows now: output over the most it can make
        /// (<see cref="Pulsar4X.Energy.EnergyGenAbilityDB.Output"/> / TotalOutputMax), never below a tenth (a hot core idles warm).
        /// 1 when there is nothing to read.
        /// </summary>
        public static double ReactorLoad(Entity? owner)
        {
            if (owner == null || !owner.IsValid || !owner.TryGetDataBlob<Pulsar4X.Energy.EnergyGenAbilityDB>(out var gen))
                return 1;
            double max = gen.TotalOutputMax;
            if (!(max > 0))
                return 1;
            return Math.Clamp(gen.Output / max, IdleReactorShare, 1);
        }

        /// <summary>The least share of nameplate heat a reactor shows: a core kept hot at idle.</summary>
        public const double IdleReactorShare = 0.1;

        /// <summary>
        /// Share of a torch's main-beam flux a listener at <paramref name="sensorPosition"/> hears: 1 inside the beam
        /// (or for an unpointed, sweeping torch), its <see cref="EMData.SidelobeShare"/> outside.
        /// </summary>
        public static double BeamShare(EMData torch, Vector3 emitterPosition, Vector3 sensorPosition)
        {
            if (torch.BeamAxis is not { } axis || !(torch.BeamHalfAngle_rad > 0))
                return 1;
            var toListener = sensorPosition - emitterPosition;
            double length = toListener.Length() * axis.Length();
            if (length <= 0)
                return 1;
            double cos = Math.Clamp(Vector3.Dot(toListener, axis) / length, -1, 1);
            return Math.Acos(cos) <= torch.BeamHalfAngle_rad ? 1 : Math.Clamp(torch.SidelobeShare, 0, 1);
        }

        /// <summary>
        /// A blackbody's waveform at <paramref name="kelvin"/>: from half its Wien peak to three times it (the width the
        /// colonies' waste heat uses; docs/plans/sensor-rework.md, phase 2b).
        /// </summary>
        public static EMWaveForm BlackbodyWaveform(double kelvin, bool starlight = false)
        {
            double peak = 2898000.0 / Math.Max(1, kelvin);
            return new EMWaveForm(peak * 0.5, peak, peak * 3, Math.Max(1, kelvin), starlight);
        }

        /// <summary>
        /// The share of its full-phase reflection a body shows a sensor: (1 + cos α) / 2, α the star–body–sensor angle.
        /// 1 with the star behind the sensor (a full moon), 0 with the body between them (a new moon). A cheap stand-in for
        /// a Lambert sphere's phase curve, which falls off faster.
        /// </summary>
        public static double ReflectionPhase(Vector3 sourcePosition, Vector3 reflectorPosition, Vector3 sensorPosition)
        {
            var toSource = sourcePosition - reflectorPosition;
            var toSensor = sensorPosition - reflectorPosition;
            double lengths = toSource.Length() * toSensor.Length();
            if (lengths <= 0)
                return 1;
            double cosAlpha = Math.Clamp(Vector3.Dot(toSource, toSensor) / lengths, -1, 1);
            return (1 + cosAlpha) / 2;
        }

        /// <summary>
        /// returns a dictionary of all emmisions including reflected emmisions.
        /// </summary>
        /// <returns>The for distance.</returns>
        /// <param name="emissionProfile">Emission.</param>
        /// <param name="distance">Distance.</param>
        public static List<EMData> AttenuatedForDistanceList(SensorProfileDB emissionProfile, double distance, double cullBelow = 0.01)
        {
            var list = new List<EMData>();
            var factor = AttenuationFactor(distance);
            foreach (var emdat in emissionProfile.EmittedEMSpectra.Concat(emissionProfile.TorchEmissions.Values).Concat(emissionProfile.ReflectedEMSpectra))
            {
                var reflectedValue = emdat.Magnitude * factor;
                if(reflectedValue >= cullBelow)
                {
                    EMData newdata = new EMData();
                    newdata.WaveForm = emdat.WaveForm;
                    newdata.Magnitude = reflectedValue;
                    list.Add(newdata);
                }
            }
            return list;
        }

        /// <summary>
        /// Flux, W/m², at <paramref name="distance"/> from an isotropic source of <paramref name="sourceValue"/> watts.
        /// note that this is *not* a decebel mesurment, decebels are mesured logrithmicaly.
        /// </summary>
        /// <returns>souce / (4 pi r^2)</returns>
        /// <param name="sourceValue">Source value.</param>
        /// <param name="distance">Distance. must be > 1 or it'll just return the source value</param>
        public static double AttenuationCalc(double sourceValue, double distance)
        {
            // source / (4 pi r^2)
            if (distance < 1) //if distance is too small, 4 pi r^2 ends up being < 1
                distance = 1;

            // TODO: need to rebalance this
            // dividing by 4pi r^2 makes it incredibly hard to detect things from far away
            // even if they have large signatures. For example, using this formula the default
            // sensor on Earth doesn't detect Uranus or Neptune.
            return sourceValue / (4 * Math.PI * distance * distance);
            //return sourceValue;
        }

        /// <summary>
        /// Multiply sourceValue by this to get attenuation value.
        /// usefull for instances where you have multiple sources for the same distance.
        /// </summary>
        /// <param name="distance">in meters</param>
        /// <returns></returns>
        public static double AttenuationFactor(double distance)
        {
            if(distance < 1)
                distance = 1;
            return 1 / (4 * Math.PI * distance * distance);
        }

        /// <summary>
        /// Wien's displacement law in nanometers. Returns 0 if the temperature is at or below absolute zero.
        /// </summary>
        public static double StarPeakWavelengthNm(double temperatureC)
        {
            double kelvin = temperatureC + 273.15;
            if (kelvin <= 0)
                return 0;
            return 2898000.0 / kelvin;
        }

        /// <summary>The Sun's luminosity, watts (IAU nominal). A star's <see cref="StarInfoDB.Luminosity"/> is in these.</summary>
        public const double SolarLuminosity_W = 3.828e26;

        /// <summary>
        /// The star's emission, watts. Probibly only needs to be done at star creation, unless we do funky stuff like change a stars temprature and stuff.
        /// </summary>
        /// <returns>The star emmision sig.</returns>
        /// <param name="starInfoDB">Star info db.</param>
        /// <param name="starMassVolumeDB">Star mass volume db.</param>
        /// <remarks>
        /// A star's own light comes first, then a pulsar's beams or a black hole's disk. A black hole with no disk emits nothing:
        /// its list is empty.
        /// </remarks>
        internal static SensorProfileDB SetStarEmmisionSig(StarInfoDB starInfoDB, MassVolumeDB starMassVolumeDB)
        {
            var emisionSignature = new SensorProfileDB();
            void Add(EMWaveForm waveForm, double luminosity)
            {
                if (luminosity > 0)
                    emisionSignature.EmittedEMSpectra.Add(new EMData { WaveForm = waveForm, Magnitude = luminosity * SolarLuminosity_W });
            }

            if (starInfoDB.SpectralType == SpectralType.BH)
            {
                if (starInfoDB.HasAccretionDisk)
                    Add(AccretionDiskWaveform, starInfoDB.HighEnergyLuminosity);
                return emisionSignature;
            }

            Add(StarWaveform(starInfoDB.SpectralType, starInfoDB.Temperature), starInfoDB.Luminosity);
            if (starInfoDB.IsPulsar)
            {
                // The beams go round far faster than any scan, so a sensor gets their average over a turn wherever it is.
                Add(PulsarXRayWaveform, starInfoDB.HighEnergyLuminosity * (1 - PulsarRadioShare));
                Add(PulsarRadioWaveform, starInfoDB.HighEnergyLuminosity * PulsarRadioShare);
            }
            return emisionSignature;
        }

        /// <summary>The share of a pulsar's beams that is radio, the rest X-rays. Far more than a real one's, so that a radio receiver hears it.</summary>
        public const double PulsarRadioShare = 0.1;

        /// <summary>A pulsar's X-rays: 0.01 to 1.2 nm.</summary>
        static EMWaveForm PulsarXRayWaveform => new(0.01, 0.1, 1.2);

        /// <summary>A pulsar's radio pulses: 1 cm to 10 m, strongest at 75 cm (400 MHz).</summary>
        static EMWaveForm PulsarRadioWaveform => new(1e7, 7.5e8, 1e10);

        /// <summary>The gas of an accretion disk at some ten million K: 0.1 to 10 nm.</summary>
        static EMWaveForm AccretionDiskWaveform => new(0.1, 1, 10);

        /// <summary>
        /// The waveform of a star's own light. From 300 nm below its Wien peak to 600 nm above for a star that shines in or near
        /// the visible. A blackbody's (<see cref="BlackbodyWaveform"/>) for a brown dwarf, nearly all infrared, and a neutron
        /// star, all X-rays: the fixed width would give the first too narrow a band and the second visible light.
        /// </summary>
        public static EMWaveForm StarWaveform(SpectralType spectralType, double temperatureC)
        {
            if (StarTypes.IsBrownDwarf(spectralType) || spectralType == SpectralType.NS)
                return BlackbodyWaveform(temperatureC + 273.15, starlight: true);
            double peak = StarPeakWavelengthNm(temperatureC);
            // The hottest stars peak below 300 nm: their light starts at a tenth of the peak, not below zero.
            return new EMWaveForm(Math.Max(peak * 0.1, peak - 300), peak, peak + 600, temperatureC + 273.15, starlight: true);
        }

        /// <summary>
        /// probibly only needs to be done at entity creation, once the bodies mass is set.
        /// some of this should be taken out and done with reflective.
        /// </summary>
        /// <returns>The emmision sig.</returns>
        /// <param name="sysBodyInfoDB">Sys body info db.</param>
        /// <param name="massVolDB">Mass vol db.</param>
        internal static void PlanetEmmisionSig(SensorProfileDB profile, SystemBodyInfoDB sysBodyInfoDB, MassVolumeDB massVolDB)
        {
            var tempDegreesC = sysBodyInfoDB.BaseTemperature;
            var kelvin = tempDegreesC + 273.15;
            double b = 2898000; //Wien's displacement constant for nanometers.
            var wavelength = b / kelvin; //Wien's displacement law https://en.wikipedia.org/wiki/Wien%27s_displacement_law


            var cop = 5.670373E-8;
            var emisivity = 1 - sysBodyInfoDB.Albedo;
            var j = emisivity * cop * Math.Pow(kelvin, 4);
            var surfaceArea = 4 * Math.PI * massVolDB.RadiusInM * massVolDB.RadiusInM;
            var magnitude = j * surfaceArea; // watts

            // A blackbody is wide: about half to three times its Wien peak (phase 2b).
            EMWaveForm waveform = BlackbodyWaveform(kelvin);

            EMData emdata = new EMData()
            {
                WaveForm = waveform,
                Magnitude = magnitude,
            };
            profile.EmittedEMSpectra.Add(emdata);//TODO this may need adjusting to make good balanced detections.
            profile.Reflectivity = sysBodyInfoDB.Albedo;
        }


        /// <summary>
        /// TODO: Refactor: each entity (or parent) should have thier own Random based off a seed.
        /// all random should be psudo random and threadsafe. or at least, we need to be aware of higher level randoms which can be called by any thread. ie avoid this.
        /// some random should be able to be figured out by remote clients, and some not.
        /// </summary>
        /// <returns>The sigmoid.</returns>
        /// <param name="acurateNumber">Acurate number.</param>
        /// <param name="acuracy">Acuracy.</param>
        public static double RndSigmoid(double acurateNumber, PercentValue acuracy, Random rng)
        {
            double sigmoid = Math.Tanh(acuracy * 10);
            double maxRand = Rnd(1, sigmoid, rng);
            double result = Rnd(acurateNumber + (acurateNumber * maxRand), acurateNumber - (acurateNumber * maxRand), rng);
            return result;
        }

        public static double Rnd(double max, double min, Random rng)
        {
            return rng.NextDouble() * (max - min) + max;
        }
    }
}
