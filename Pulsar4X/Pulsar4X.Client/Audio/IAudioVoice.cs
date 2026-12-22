using System;

namespace Pulsar4X.Client.Audio
{
    /// <summary>The volume slider a voice is turned by: <see cref="Effects"/> (Sound Effects Volume) or <see cref="Music"/>
    /// (Music Volume). Master Volume and Enable Audio turn both.</summary>
    public enum AudioBus
    {
        Effects,
        Music,
    }

    /// <summary>
    /// One sound source the <see cref="AudioMixer"/> plays: a synthesizer now (<see cref="ThrusterSynth"/>), later UI clicks,
    /// alerts, weapons or music. A voice makes its own samples and knows when it is quiet; it never calls SDL, so it can be
    /// tested without an audio device. See docs/design/audio.md.
    /// </summary>
    public interface IAudioVoice
    {
        /// <summary>Which volume slider turns this voice.</summary>
        AudioBus Bus { get; }

        /// <summary>True while the voice has something to play, fading out included. When no voice is active the audio
        /// device is paused and nothing is synthesized. Read from the main thread.</summary>
        bool IsActive { get; }

        /// <summary>Adds the voice's next <c>buffer.Length</c> mono samples (about −1 to 1) at <paramref name="sampleRate"/>
        /// into <paramref name="buffer"/>. Called on the audio thread, only while <see cref="IsActive"/>.</summary>
        void MixInto(Span<float> buffer, int sampleRate);
    }
}
