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
        public static SensorReturnValues[] GetDetectedEntites(SensorReceiverAtb sensorAtb, Vector3 position, List<Entity> detectableEntities, DateTime atDate, int factionOwnerId,  bool filterSameFaction = true, bool torchOn = false,
            Entity? scanner = null)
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

                    var detectableProfile = detectableEntity.GetDataBlob<SensorProfileDB>();
                    var attentuatedSignal = AttenuatedForDistance(detectableProfile, detectablePosDB.AbsolutePosition, position);
                    if (torchOn && sensorAtb.IsActive)
                        AddEcho(attentuatedSignal, sensorAtb, detectableProfile.ReflectionCoefficent, (detectablePosDB.AbsolutePosition - position).Length());
                    SensorReturnValues detectionValue = DetectonQuality(sensorAtb, attentuatedSignal);
                    //if(detectionValue.SignalStrength_W > 0)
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
        public static void AddEcho(Dictionary<EMWaveForm, double> signalAtPosition, SensorReceiverAtb receiver, double sigmaRho_m2, double range_m)
        {
            double echo = ActiveSensorMath.EchoFlux_Wm2(receiver.TorchPower_W, receiver.BeamSolidAngle_sr, sigmaRho_m2, range_m) * receiver.ProcessingGain;
            if (echo <= 0)
                return;
            var band = receiver.RecevingWaveformCapabilty;
            signalAtPosition.TryGetValue(band, out double sum);
            signalAtPosition[band] = sum + echo;
        }

        /// <summary>
        /// Puts the torch <paramref name="key"/> on <paramref name="owner"/>'s profile: an emission at
        /// <paramref name="band"/> of the torch's effective isotropic power (<see cref="ActiveSensorMath.EffectiveIsotropicPower_W"/>),
        /// heard one-way by every other faction's receivers. An owner with no profile gets one.
        /// </summary>
        public static void SetTorch(Entity owner, string key, EMWaveForm band, double torch_W, double beam_sr)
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
                    quality = new PercentValue((float)Math.Clamp(1 - SignalDistortion(signal, bandMin, bandPeak, bandMax), 0, 1));
                }
            }
            return new SensorReturnValues()
            {
                SignalStrength_W = detectedMagnatude,
                SignalQuality = quality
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
        /// The share, 0-1, of <paramref name="signal"/>'s power that falls between <paramref name="bandMin_nm"/> and
        /// <paramref name="bandMax_nm"/>. The waveform is a triangle (<see cref="EMWaveForm"/>): zero at its min and max,
        /// peaked at its average, so this is the triangle's area inside the band over its whole area. A zero-width signal is
        /// all in or all out.
        /// </summary>
        public static double InBandShare(EMWaveForm signal, double bandMin_nm, double bandMax_nm)
        {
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

        /// <summary>
        /// Clears recever InstanceAtributes and InstanceStates lists from the SensorAbilityDB and re-adds the attributes and states.
        /// </summary>
        /// <param name="entity"></param>
        internal static void SetInstances(Entity entity)
        {

            if (entity.GetDataBlob<ComponentInstancesDB>().TryGetComponentsByAttribute<SensorReceiverAtb>(out var receivers))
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
            foreach (var emdat in emissionProfile.EmittedEMSpectra)
            {
                dict.TryGetValue(emdat.WaveForm, out double sum);
                dict[emdat.WaveForm] = sum + emdat.Magnitude * factor;
            }
            foreach (var emdat in emissionProfile.TorchEmissions.Values)
            {
                dict.TryGetValue(emdat.WaveForm, out double sum);
                dict[emdat.WaveForm] = sum + emdat.Magnitude * factor;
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
        internal static SensorProfileDB SetStarEmmisionSig(StarInfoDB starInfoDB, MassVolumeDB starMassVolumeDB)
        {

            var wavelength = StarPeakWavelengthNm(starInfoDB.Temperature);
            var magnitude_W = starInfoDB.Luminosity * SolarLuminosity_W;

            //-300, + 600, semi arbitrary number pulled outa my ass from 10min of internet research.
            EMWaveForm waveform = new EMWaveForm(wavelength - 300, wavelength, wavelength + 600);


            var emisionSignature = new SensorProfileDB() {

            };
            EMData emdata = new EMData()
            {
                WaveForm = waveform,
                Magnitude = magnitude_W,
            };
                
            emisionSignature.EmittedEMSpectra.Add(emdata);

            return emisionSignature;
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

            //-400 & +600, semi arbitrary number pulled outa my ass from 0min of internet research.
            EMWaveForm waveform = new EMWaveForm(wavelength - 400, wavelength, wavelength + 600);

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
