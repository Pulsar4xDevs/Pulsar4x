using System;
using System.Diagnostics;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// How a jump point looks on the map: a violet, ragged rift while it is natural, a calm cyan one held in a steel gate once
    /// stabilized. Colours, sizes and the bending of light only, no SDL, so it is tested. Sizes are in rift radii
    /// (<see cref="MapLod.JumpPointRadiusM"/>).
    /// </summary>
    /// <param name="Inner">The swirl's colour at the throat, 0 to 1 a channel.</param>
    /// <param name="Outer">The swirl's colour at its outer edge.</param>
    /// <param name="Rim">The ring of bent light round the throat.</param>
    /// <param name="Gate">Whether a stabilizer gate stands round it.</param>
    public readonly record struct JumpPointLook((float r, float g, float b) Inner, (float r, float g, float b) Outer, (float r, float g, float b) Rim, bool Gate)
    {
        /// <summary>The throat's radius: the dark globe the swirl runs into, showing the far side's sky.</summary>
        public const double Throat = 0.36;
        /// <summary>The gate's main ring, inner and outer edge, and the outer edge of its pylons.</summary>
        public const double GateInner = 1.10, GateOuter = 1.24, PylonOuter = 1.46;

        /// <summary>The least radius the flat icon's swirl is drawn at, pixels.</summary>
        public const double IconMinPx = 10;

        static readonly JumpPointLook Natural = new((0.93f, 0.80f, 1f), (0.32f, 0.16f, 0.95f), (0.80f, 0.62f, 1f), false);
        static readonly JumpPointLook Stabilized = new((0.80f, 1f, 1f), (0.05f, 0.42f, 0.80f), (0.50f, 0.95f, 1f), true);

        public static JumpPointLook For(bool isStabilized) => isStabilized ? Stabilized : Natural;

        /// <summary>How far the drawing reaches from its middle, its glow aside: the gate's pylons, or the rift's edge.</summary>
        public static double Reach(bool isStabilized) => isStabilized ? PylonOuter : 1;

        /// <summary>The flat icon's radius for a rift of <paramref name="riftPx"/> on screen, so it grows into the 3D one.</summary>
        public static double IconRadius(double riftPx) => Math.Max(IconMinPx, riftPx);

        /// <summary>
        /// How bright the 3D rift is drawn at <paramref name="riftPx"/> of radius: full until it is larger than the window, then dimmed
        /// to a third as the camera goes on in, so the ships inside it stay readable.
        /// </summary>
        public static double CloseDim(double riftPx) => 1 - 0.65 * Math.Clamp(Math.Log10(Math.Max(1, riftPx) / 1500), 0, 1);

        /// <summary>
        /// Where a point of the swirl at <paramref name="distance"/> from the throat's middle on screen is seen when it lies
        /// <paramref name="behind"/> behind it: pushed outward as a mass at the throat bends its light, r' = (r + √(r² + 4E²)) / 2 with the
        /// Einstein radius E growing with the depth behind. Nothing in front is moved.
        /// </summary>
        public static double Lensed(double distance, double behind)
        {
            double e2 = 0.36 * Math.Max(0, behind) * Throat;
            return 0.5 * (distance + Math.Sqrt(distance * distance + 4 * e2));
        }
    }

    /// <summary>
    /// The seconds the jump points' swirl has turned for. It moves only while the map's drawn game time does (<see cref="MapDisplayClock"/>),
    /// never faster than real time: at an hour a second the game time alone would only make it flicker. Shared by all of
    /// them, so an icon made again on a new snapshot carries on where the old one was.
    /// </summary>
    public sealed class JumpPointClock
    {
        public static JumpPointClock Shared { get; } = new();

        static readonly Stopwatch Wall = Stopwatch.StartNew();

        /// <summary>The most one frame adds, so the swirl does not leap on after a pause.</summary>
        public const double MaxStepS = 0.1;

        DateTime _game;
        double _wallS, _seconds;

        public double Seconds(DateTime game) => Seconds(game, Wall.Elapsed.TotalSeconds);

        /// <summary>The seconds at game time <paramref name="game"/>, at wall time <paramref name="wallS"/>. The same game time again (another
        /// jump point in the frame, or a paused game) adds nothing; one before the last (a load) starts from there.</summary>
        public double Seconds(DateTime game, double wallS)
        {
            if (game == _game)
                return _seconds;
            _seconds += Math.Clamp(Math.Min((game - _game).TotalSeconds, wallS - _wallS), 0, MaxStepS);
            _game = game;
            _wallS = wallS;
            return _seconds;
        }
    }
}
