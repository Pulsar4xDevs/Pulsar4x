using Pulsar4X.DataStructures;

namespace Pulsar4X.Sensors
{
    public struct SensorReturnValues
    {
        public double SignalStrength_W;
        public PercentValue SignalQuality;
        /// <summary>The detected flux over the threshold it beat, ≥ 1 for a detection (in-band flux / threshold).</summary>
        public double SignalToNoise;
        /// <summary>Resolution elements across the target, n = size / (R θ) (<see cref="SensorResolution"/>).</summary>
        public double ResolutionElements;
        /// <summary>The receiver's own torch echo alone was over the threshold: the round trip gives the range.</summary>
        public bool EchoRanged;
    }
}
