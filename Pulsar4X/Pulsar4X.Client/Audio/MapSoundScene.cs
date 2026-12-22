using System.Collections.Generic;

namespace Pulsar4X.Client.Audio
{
    /// <summary>The kinds of map animation that make a sound (<see cref="MapSoundEmitter"/>).</summary>
    public enum MapSoundKind
    {
        /// <summary>A colony's cargo planes in the air (<see cref="Rendering.CargoPlane"/>): one emitter per flight.</summary>
        CargoPlanes,
        /// <summary>A ship's cargo shuttles out (its own, or a Spaceport's visiting): one emitter per ship.</summary>
        Shuttles,
        /// <summary>One drop pod coming down to a colony (<see cref="Rendering.DropPodDescent"/>).</summary>
        DropPod,
        /// <summary>One Spaceport ferry's engines: lighting on the pad, climbing to a ship, its landing burn (<see cref="Rendering.SpaceportFerryFlight"/>).</summary>
        Launch,
    }

    /// <summary>
    /// One sounding animation on the map this frame, as the drawing code saw it. <see cref="Id"/> is stable across frames for the same
    /// thing (one pod, one launch, one flight), so a one-shot (touchdown, ignition) fires once. <see cref="ScreenX"/>,
    /// <see cref="ScreenY"/> where it is drawn; <see cref="SizePx"/> how big its scene is on screen (the planet's radius for planetary
    /// traffic and planes, the hull length for shuttles); <see cref="Visibility"/> how strongly it is drawn (0..1);
    /// <see cref="Hidden"/> when it is behind the planet. The rest describe its state; each kind reads its own.
    /// </summary>
    public readonly record struct MapSoundEmitter(MapSoundKind Kind, long Id, double ScreenX, double ScreenY, double SizePx)
    {
        public double Visibility { get; init; } = 1;
        public bool Hidden { get; init; }
        /// <summary>Drop pod: reentry plasma, 0..1.</summary>
        public double Heat { get; init; }
        /// <summary>Drop pod: parachute out, 0..1.</summary>
        public double Chute { get; init; }
        /// <summary>Drop pod: retro-burn, 0..1.</summary>
        public double Retro { get; init; }
        /// <summary>Drop pod: down on the ground (the touchdown one-shot fires as this turns true).</summary>
        public bool Landed { get; init; }
        /// <summary>Launch: engine thrust, 0..1.</summary>
        public double Thrust { get; init; }
        /// <summary>Launch: how thick the air round it is, 0..1 (0 in vacuum or on an airless world).</summary>
        public double Air { get; init; }
        /// <summary>Launch: lit and on the pad (the ignition one-shot fires as this first shows).</summary>
        public bool Igniting { get; init; }
        /// <summary>Planes or shuttles: how many are out.</summary>
        public int Count { get; init; } = 1;
    }

    /// <summary>
    /// Map animation sounds 1222: where the drawing code reports what it drew that can be heard (<see cref="Report"/>), and the audio
    /// glue (<see cref="AnimationAudio"/>) takes it once a frame (<see cref="Take"/>). While nobody listens (audio off, paused, too
    /// fast) <see cref="Listening"/> is false and a report costs one test. UI thread only; no SDL.
    /// </summary>
    public sealed class MapSoundScene
    {
        /// <summary>The scene the map reports to and the audio reads.</summary>
        public static MapSoundScene Shared { get; } = new();

        List<MapSoundEmitter> _filling = new();
        List<MapSoundEmitter> _taken = new();

        /// <summary>True while the audio wants reports (set each frame by the audio glue).</summary>
        public bool Listening { get; set; }

        public void Report(in MapSoundEmitter emitter)
        {
            if (Listening)
                _filling.Add(emitter);
        }

        /// <summary>What was reported since the last take; the list is reused, so read it before the next take.</summary>
        public IReadOnlyList<MapSoundEmitter> Take()
        {
            (_filling, _taken) = (_taken, _filling);
            _filling.Clear();
            return _taken;
        }
    }
}
