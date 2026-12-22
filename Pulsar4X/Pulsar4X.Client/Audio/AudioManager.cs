using System;
using SDL3;

namespace Pulsar4X.Client.Audio
{
    /// <summary>
    /// The game's one audio output: an SDL3 audio stream on the default playback device (mono, 32-bit float,
    /// <see cref="AudioMixer.SampleRate"/>), fed by the <see cref="Mixer"/> from SDL's audio thread.
    /// <para>The device runs only while a voice has something to play on an audible bus (<see cref="AudioMixer.AnyActive"/>);
    /// otherwise it is paused, SDL stops asking for samples, and nothing is synthesized. <see cref="Update"/> (once a frame)
    /// makes that switch.</para>
    /// <para>When there is no audio device (headless, a server, a broken driver) <see cref="TryOpen"/> logs one line and the
    /// manager stays closed: every call is then a cheap no-op.</para>
    /// See docs/design/audio.md.
    /// </summary>
    public sealed class AudioManager : IDisposable
    {
        public AudioMixer Mixer { get; } = new();

        nint _stream;
        bool _running;
        float[] _scratch = new float[2048];
        // Kept in a field: SDL holds only a function pointer, so the delegate must outlive the stream.
        readonly SDL.AudioStreamCallback _callback;

        AudioManager()
        {
            _callback = OnAudioWanted;
        }

        /// <summary>True when the device is open: sound can be heard.</summary>
        public bool IsOpen => _stream != 0;

        /// <summary>True while the device runs (a voice is playing). False while paused or closed.</summary>
        public bool IsRunning => _running;

        /// <summary>
        /// Opens the default playback device, paused. On failure (no device, SDL audio will not start) writes one line to the
        /// console and returns a closed manager, which still mixes nothing and never throws.
        /// </summary>
        public static AudioManager TryOpen()
        {
            var manager = new AudioManager();
            try
            {
                if (!SDL.InitSubSystem(SDL.InitFlags.Audio))
                {
                    Console.WriteLine($"Audio off: SDL audio did not start ({SDL.GetError()}).");
                    return manager;
                }
                var spec = new SDL.AudioSpec { Format = SDL.AudioFormat.AudioF32LE, Channels = 1, Freq = AudioMixer.SampleRate };
                nint stream = SDL.OpenAudioDeviceStream(SDL.AudioDeviceDefaultPlayback, in spec, manager._callback, IntPtr.Zero);
                if (stream == 0)
                {
                    Console.WriteLine($"Audio off: no playback device ({SDL.GetError()}).");
                    SDL.QuitSubSystem(SDL.InitFlags.Audio);
                    return manager;
                }
                // The device opens paused; it is resumed when a voice starts.
                manager._stream = stream;
            }
            catch (Exception e)
            {
                Console.WriteLine($"Audio off: {e.Message}");
            }
            return manager;
        }

        /// <summary>Runs the device while a voice is active on an audible bus and pauses it otherwise. Call once a frame,
        /// after the voices' targets are set.</summary>
        public void Update()
        {
            if (_stream == 0)
                return;
            bool want = Mixer.AnyActive;
            if (want == _running)
                return;
            bool ok = want ? SDL.ResumeAudioStreamDevice(_stream) : SDL.PauseAudioStreamDevice(_stream);
            if (ok)
                _running = want;
        }

        // SDL's audio thread asks for at least additionalAmount more bytes.
        void OnAudioWanted(nint userdata, nint stream, int additionalAmount, int totalAmount)
        {
            try
            {
                int samples = additionalAmount / sizeof(float);
                if (samples <= 0)
                    return;
                if (_scratch.Length < samples)
                    _scratch = new float[samples];
                var span = _scratch.AsSpan(0, samples);
                Mixer.Mix(span);
                unsafe
                {
                    fixed (float* p = _scratch)
                        SDL.PutAudioStreamData(stream, (nint)p, samples * sizeof(float));
                }
            }
            catch
            {
                // An exception must not cross into SDL's thread; a missed buffer is a moment of silence.
            }
        }

        public void Dispose()
        {
            if (_stream == 0)
                return;
            SDL.DestroyAudioStream(_stream);
            _stream = 0;
            _running = false;
            SDL.QuitSubSystem(SDL.InitFlags.Audio);
        }
    }
}
