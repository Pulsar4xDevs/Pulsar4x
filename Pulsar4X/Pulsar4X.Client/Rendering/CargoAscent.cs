using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a cargo launch is in its climb (<see cref="CargoAscent"/>).</summary>
    public enum AscentPhase
    {
        /// <summary>On the pad: engines lighting, flame and steam building under it.</summary>
        Ignition,
        /// <summary>Clearing the tower: straight up.</summary>
        Liftoff,
        /// <summary>Pitching over downrange under full thrust.</summary>
        GravityTurn,
        /// <summary>Engines cut: coasting up to the ship.</summary>
        Coast,
        /// <summary>Closing on the ship, fading into the ship-scale shuttles.</summary>
        Arrive,
    }

    /// <summary>
    /// One launch at one moment of <see cref="CargoAscent.At"/>: where (planet view frame, radii), which way it points (unit), the
    /// phase, <see cref="Thrust"/> (0..1, the plume), <see cref="Air"/> (0..1, how thick the air round it still is: the plume's
    /// shape, the contrail, the roar), <see cref="Size"/> (drawn size share) and <see cref="AltitudeShare"/> (radii above the ground).
    /// </summary>
    public readonly record struct AscentState(Vector3 At, Vector3 Heading, AscentPhase Phase, double Thrust, double Air, double Size,
        double AltitudeShare);

    /// <summary>
    /// Planetary traffic 1222: a colony Spaceport's cargo launch climbing from the colony's site to the ship in orbit, at the planet
    /// zoom (<see cref="PlanetaryTraffic"/>). Visual only. Timed by the same Spaceport shuttle round trips the ship-scale drawing
    /// flies (<see cref="CargoShuttle.AddVisitors"/>): the climb is the in-bound leg (<see cref="LaunchShare"/>).
    /// <para>
    /// Ignition on the pad (<see cref="IgnitionShare"/>), straight up off it (<see cref="VerticalShare"/>), then a gravity turn: the
    /// height rises quickly and flattens while the track over the ground grows ever faster, so the path bends over toward the ship.
    /// Main engine cutoff at <see cref="CutoffShare"/> (the plume fades over <see cref="CutoffFadeShare"/>), a coast up to the ship,
    /// and a fade as it reaches the ship at the end (<see cref="ArriveShare"/>).
    /// </para>
    /// </summary>
    public static class CargoAscent
    {
        /// <summary>Share of the climb spent on the pad, lighting up.</summary>
        public const double IgnitionShare = 0.05;

        /// <summary>Share of the climb (after ignition) flown straight up.</summary>
        public const double VerticalShare = 0.14;

        /// <summary>Share of the climb at main engine cutoff.</summary>
        public const double CutoffShare = 0.74;

        /// <summary>Share of the climb over which the plume dies after cutoff.</summary>
        public const double CutoffFadeShare = 0.04;

        /// <summary>Share of the climb from which it fades as it reaches the ship.</summary>
        public const double ArriveShare = 0.94;

        /// <summary>The air's scale height for the drawn climb, radii (cheated well above a real 8.5 km, like the heights).</summary>
        public const double AirScaleShare = 0.018;

        /// <summary>The lowest ship height the climb aims at, radii above the ground.</summary>
        public const double MinTargetAltitudeShare = 0.05;

        /// <summary>
        /// The share of a Spaceport shuttle's round trip (<see cref="CargoShuttle.Phase"/>) that is the climb from the ground to the
        /// ship: its in-bound leg, up to where it arrives at the docking point.
        /// </summary>
        public const double LaunchShare = CargoShuttle.VisitorArriveShare;

        /// <summary>
        /// The climb's share flown (0..1) at <paramref name="roundTripPhase"/> of a Spaceport shuttle's round trip; null once it is at
        /// the ship or on its way back (the ship-scale drawing shows it there).
        /// </summary>
        public static double? Climb(double roundTripPhase)
        {
            if (!double.IsFinite(roundTripPhase) || roundTripPhase < 0 || roundTripPhase >= LaunchShare)
                return null;
            return roundTripPhase / LaunchShare;
        }

        /// <summary>
        /// The launch at <paramref name="along"/> (0..1, clamped) of its climb from <paramref name="site"/> (unit: the colony's
        /// Spaceport) to <paramref name="target"/> (the ship, planet view frame, radii from the centre), through the air when
        /// <paramref name="atmosphere"/>.
        /// </summary>
        public static AscentState At(double along, Vector3 site, Vector3 target, bool atmosphere)
        {
            along = double.IsFinite(along) ? Math.Clamp(along, 0, 1) : 0;
            site = PlanetaryTraffic.Unit(site, new Vector3(0, 0, 1));
            var at = Position(along, site, target);
            const double step = 0.004;
            var ahead = Position(Math.Min(1, along + step), site, target);
            var behind = Position(Math.Max(0, along - step), site, target);
            // Standing on the pad it points straight up.
            var heading = along < IgnitionShare ? site : PlanetaryTraffic.Unit(ahead - behind, site);
            double altitude = Math.Max(0, at.Length() - 1);
            double air = atmosphere ? Math.Exp(-altitude / AirScaleShare) : 0;

            double thrust;
            AscentPhase phase;
            if (along < IgnitionShare)
            {
                phase = AscentPhase.Ignition;
                thrust = 0.25 + 0.75 * PlanetaryTraffic.Smooth(along / IgnitionShare);
            }
            else if (along < CutoffShare)
            {
                double u = (along - IgnitionShare) / (1 - IgnitionShare);
                phase = u < VerticalShare ? AscentPhase.Liftoff : AscentPhase.GravityTurn;
                thrust = 1;
            }
            else
            {
                phase = along >= ArriveShare ? AscentPhase.Arrive : AscentPhase.Coast;
                thrust = 1 - PlanetaryTraffic.Smooth((along - CutoffShare) / CutoffFadeShare);
            }
            double size = along >= ArriveShare ? 1 - PlanetaryTraffic.Smooth((along - ArriveShare) / (1 - ArriveShare)) : 1;
            return new AscentState(at, heading, phase, thrust, air, size, altitude);
        }

        static Vector3 Position(double along, Vector3 site, Vector3 target)
        {
            double targetR = target.Length();
            var targetDir = PlanetaryTraffic.Unit(target, site);
            double hT = double.IsFinite(targetR) ? Math.Max(targetR - 1, MinTargetAltitudeShare) : MinTargetAltitudeShare;
            if (along < IgnitionShare)
                return site;
            double u = (along - IgnitionShare) / (1 - IgnitionShare);
            // Height: quick off the pad, flattening toward the ship's orbit.
            double height = hT * (1 - Math.Pow(1 - u, 1.8));
            // Over the ground: none while it clears the tower, then ever faster (the gravity turn), all the way by the end.
            double v = Math.Clamp((u - VerticalShare) / (1 - VerticalShare), 0, 1);
            double downrange = Math.Pow(v, 1.5);
            var dir = CargoPlane.Slerp(site, targetDir, downrange);
            return dir * (1 + height);
        }
    }
}
