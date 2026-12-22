using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>What the thruster sound is decided from, read from the client each frame (<see cref="ThrusterAudio"/>).</summary>
    /// <param name="AudioEnabled">The "Enable Audio" setting (off is mute).</param>
    /// <param name="MasterVolume">The Master Volume setting, 0 to 1.</param>
    /// <param name="EffectsVolume">The Sound Effects Volume setting, 0 to 1.</param>
    /// <param name="ClockRunning">The game clock is running (not paused).</param>
    /// <param name="GameSecondsPerRealSecond">Time-warp: tick length ÷ tick frequency of the clock.</param>
    /// <param name="HasFocusedShip">A ship is focused: the camera is pinned to it, or it is the selected entity and on screen.</param>
    /// <param name="Burning">The focused ship's main engines are firing now.</param>
    /// <param name="Throttle">The focused ship's share of full thrust, 0 to 1.</param>
    /// <param name="ShipSizePx">The focused ship's hull length on screen, pixels.</param>
    public readonly record struct ThrusterAudioInputs(
        bool AudioEnabled,
        float MasterVolume,
        float EffectsVolume,
        bool ClockRunning,
        double GameSecondsPerRealSecond,
        bool HasFocusedShip,
        bool Burning,
        double Throttle,
        double ShipSizePx);

    /// <summary>The thruster voice's target: synthesize or not, and at what loudness (0 to 1, before the volume sliders)
    /// and throttle (0 to 1).</summary>
    public readonly record struct ThrusterAudioDecision(bool Synthesize, double Gain, double Throttle)
    {
        public static readonly ThrusterAudioDecision Silent = new(false, 0, 0);
    }

    /// <summary>
    /// Whether the main-thruster sound plays, and how loud: only while audio is on and audible, the clock runs at no more
    /// than <see cref="MaxGameSecondsPerRealSecond"/>, and a focused ship is burning close enough on screen (fading in
    /// between <see cref="SilentAtPx"/> and <see cref="FullAtPx"/>). Anything else is <see cref="ThrusterAudioDecision.Silent"/>,
    /// which lets the voice fade out and the device pause. Pure, so it is tested headless.
    /// </summary>
    public static class ThrusterAudioGate
    {
        /// <summary>Fastest time-warp with sound: one game minute per real second.</summary>
        public const double MaxGameSecondsPerRealSecond = 60;

        /// <summary>At or below this hull length on screen (pixels) the ship is too far away to hear.</summary>
        public const double SilentAtPx = 8;

        /// <summary>At or above this hull length on screen (pixels) the ship is heard at full loudness: where the map starts
        /// drawing it as a 3D model with its plumes (<see cref="Rendering.MapLod.ShipModelMinPx"/>).</summary>
        public const double FullAtPx = Rendering.MapLod.ShipModelMinPx;

        public static ThrusterAudioDecision Decide(in ThrusterAudioInputs inputs)
        {
            if (!inputs.AudioEnabled || !(inputs.MasterVolume * inputs.EffectsVolume > 0))
                return ThrusterAudioDecision.Silent;
            if (!inputs.ClockRunning || !(inputs.GameSecondsPerRealSecond <= MaxGameSecondsPerRealSecond))
                return ThrusterAudioDecision.Silent;
            if (!inputs.HasFocusedShip || !inputs.Burning || !(inputs.Throttle > 0))
                return ThrusterAudioDecision.Silent;
            double fade = ZoomFade(inputs.ShipSizePx);
            if (fade <= 0)
                return ThrusterAudioDecision.Silent;
            return new ThrusterAudioDecision(true, fade, Math.Min(1, inputs.Throttle));
        }

        /// <summary>
        /// Loudness by how big the ship is on screen: 0 at or below <see cref="SilentAtPx"/>, 1 at or above
        /// <see cref="FullAtPx"/>, and a smoothstep on the log of the size between, so each zoom step changes it about evenly
        /// and it never jumps. NaN is 0.
        /// </summary>
        public static double ZoomFade(double shipSizePx)
        {
            if (!(shipSizePx > SilentAtPx))
                return 0;
            if (shipSizePx >= FullAtPx)
                return 1;
            double t = Math.Log(shipSizePx / SilentAtPx) / Math.Log(FullAtPx / SilentAtPx);
            return t * t * (3 - 2 * t);
        }
    }
}
