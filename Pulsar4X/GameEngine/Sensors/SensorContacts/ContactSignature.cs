using Newtonsoft.Json;
using Pulsar4X.Engine;
using Pulsar4X.Orbital;

namespace Pulsar4X.Sensors
{
    /// <summary>
    /// What a contact cannot switch off: hull and reactor heat and the light it reflects, as one detection found them.
    /// Drive plumes and torches are left out, so a ship that only stopped burning or went silent is not taken for gone.
    /// </summary>
    public class ContactSignature
    {
        [JsonProperty] public SensorProfileDB Profile { get; private set; } = new();
        [JsonProperty] public double CrossSection_m2 { get; private set; }

        [JsonConstructor]
        private ContactSignature() { }

        /// <summary>The signature of <paramref name="entity"/> now, or null when it has no profile.</summary>
        public static ContactSignature? Capture(Entity entity)
        {
            if (!entity.TryGetDataBlob<SensorProfileDB>(out var live))
                return null;
            var profile = new SensorProfileDB(live);
            profile.TorchEmissions.Clear();
            profile.EmittedEMSpectra.Clear();
            foreach (var emission in live.EmittedEMSpectra)
            {
                if (emission.Kind == EmissionKind.Drive)
                    continue;
                var kept = emission;
                if (emission.Kind == EmissionKind.Reactor)
                    kept.Magnitude *= SensorTools.ReactorLoad(entity);
                kept.Kind = EmissionKind.Fixed;
                kept.Instance = null!;
                kept.SourceEntity = null!;
                profile.EmittedEMSpectra.Add(kept);
            }
            return new ContactSignature { Profile = profile, CrossSection_m2 = live.TargetCrossSection_msq };
        }

        /// <summary>
        /// The signal to noise <paramref name="receiver"/> at <paramref name="here"/> would have from it at
        /// <paramref name="there"/>, with its own torch's echo when <paramref name="lit"/>; 0 when it would see nothing.
        /// </summary>
        public double SignalToNoise(SensorReceiverAtb receiver, Vector3 here, Vector3 there, bool lit, double echoGain)
        {
            if (receiver.IsEnergyGen)
                return 0;
            var signal = SensorTools.AttenuatedForDistance(Profile, there, here);
            if (lit)
            {
                double sigmaRho = Profile.GetAlbedoAt(receiver.RecevingWaveformCapabilty.WavelengthAverage_nm) * CrossSection_m2;
                SensorTools.AddEcho(signal, receiver, sigmaRho, (there - here).Length(), echoGain);
            }
            var seen = SensorTools.DetectonQuality(receiver, signal);
            return seen.SignalStrength_W > 0 ? seen.SignalToNoise : 0;
        }
    }
}
