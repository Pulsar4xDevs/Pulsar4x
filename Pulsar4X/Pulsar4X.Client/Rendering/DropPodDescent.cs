using System;
using Pulsar4X.Orbital;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>Where a drop pod is in its descent (<see cref="DropPodDescent"/>).</summary>
    public enum DescentPhase
    {
        /// <summary>Pushed clear of the ship.</summary>
        Separation,
        /// <summary>Falling from orbit toward the top of the air (or, airless, all the way down to the braking burn).</summary>
        Coast,
        /// <summary>In the air at reentry speed: the plasma sheath and the fiery trail, brightening to peak heating and cooling.</summary>
        Plasma,
        /// <summary>Slowed: hanging under its parachute, a smoke trail cooling above it.</summary>
        Chute,
        /// <summary>Airless: the terminal retro-burn, braking hard just above the ground.</summary>
        Retro,
        /// <summary>Down: a dust puff, the pod fading out.</summary>
        Touchdown,
    }

    /// <summary>
    /// One pod at one moment of <see cref="DropPodDescent.At"/>: where (planet view frame, radii), which way it moves (unit), the
    /// phase, and how hard each effect burns (0..1): <see cref="Heat"/> the reentry plasma, <see cref="Chute"/> the canopy,
    /// <see cref="Retro"/> the braking burn, <see cref="Dust"/> the touchdown puff; <see cref="Size"/> the pod's drawn size share
    /// (1, fading to 0 after touchdown); <see cref="AltitudeShare"/> its height above the ground in radii.
    /// </summary>
    public readonly record struct DescentState(Vector3 At, Vector3 Heading, DescentPhase Phase, double Heat, double Chute, double Retro,
        double Dust, double Size, double AltitudeShare);

    /// <summary>
    /// Planetary traffic 1222: a drop pod's descent from the ship in orbit to the colony's site on the planet sphere, at the planet
    /// zoom (<see cref="PlanetaryTraffic"/>). Visual only; timed by the ship's <see cref="Api.DropPodStreamView"/> (the same
    /// <see cref="DropPodCapsule.Fall"/> share the ship-scale drawing uses).
    /// <para>
    /// The pod is pushed off the ship (<see cref="SeparationShare"/>), then sweeps round the planet toward the site, its height
    /// falling ever faster. Heights are cheated well above a real descent, as the cargo planes' cruise is, so the arc stands off the
    /// ground when seen from space.
    /// </para>
    /// <list type="bullet">
    /// <item>With air: it hits the top of the air (<see cref="EntryAltitudeShare"/>) at <see cref="EntryShare"/>; the plasma sheath
    /// brightens to peak heating and cools as the air slows it; at <see cref="ChuteShare"/> the parachute opens at
    /// <see cref="ChuteAltitudeShare"/> and it drifts straight down to touch down at <see cref="TouchdownShare"/>.</item>
    /// <item>Airless (Luna): a clean ballistic arc down to <see cref="RetroAltitudeShare"/> at <see cref="RetroShare"/>, then a
    /// crisp retro-burn brakes it to the ground at <see cref="TouchdownShare"/>.</item>
    /// </list>
    /// After touchdown a dust puff spreads and the pod fades out by the end of the fall.
    /// </summary>
    public static class DropPodDescent
    {
        /// <summary>Share of the fall spent being pushed clear of the ship.</summary>
        public const double SeparationShare = 0.06;

        /// <summary>With air: the share of the fall where the pod meets the top of the air.</summary>
        public const double EntryShare = 0.42;

        /// <summary>With air: the share where the parachute opens.</summary>
        public const double ChuteShare = 0.78;

        /// <summary>Airless: the share where the braking burn lights.</summary>
        public const double RetroShare = 0.82;

        /// <summary>The share where the pod touches down; the rest is the dust puff and the fade.</summary>
        public const double TouchdownShare = 0.96;

        /// <summary>The top of the air, radii above the ground (cheated: a real 100 km is 1.6 % of Earth's radius).</summary>
        public const double EntryAltitudeShare = 0.06;

        /// <summary>Where the parachute opens, radii above the ground (cheated).</summary>
        public const double ChuteAltitudeShare = 0.014;

        /// <summary>Airless: where the braking burn lights, radii above the ground (cheated).</summary>
        public const double RetroAltitudeShare = 0.012;

        /// <summary>The lowest start height, radii above the ground: a ship at or under the air still drops from above it.</summary>
        public const double MinStartAltitudeShare = 1.6 * EntryAltitudeShare;

        /// <summary>How far apart a drop's pods come down, radii at most (<see cref="PlanetaryTraffic.Scatter"/>).</summary>
        public const double ScatterShare = 0.012;

        /// <summary>At building scale on a pinned colony (<see cref="OnPad"/>): how high above the pad the parachute opens, metres.</summary>
        public const double PadChuteM = 300;

        /// <summary>At building scale: how far apart a drop's pods come down round the pad, metres at most.</summary>
        public const double PadScatterM = 12;

        /// <summary>The <see cref="PlanetaryTraffic.Scatter"/> share (radii) that <see cref="OnPad"/> shrinks to <see cref="PadScatterM"/>
        /// on any planet.</summary>
        public const double PadScatterShare = PadScatterM * ChuteAltitudeShare / PadChuteM;

        /// <summary>
        /// A descent point <paramref name="at"/> (planet view frame, radii, from <see cref="At"/> toward <paramref name="site"/>, the
        /// colony's unit site) moved <paramref name="share"/> of the way onto the colony's pad <paramref name="pad"/> (planet view frame,
        /// radii) on a planet of <paramref name="radiusM"/>: the whole descent shrunk about the site, so the parachute opens (or the
        /// braking burn lights) a few hundred metres up (<see cref="PadChuteM"/>) and the pod touches down on the pad. A uniform shrink
        /// keeps the path's shape and the pod's heading. Share 0 is <paramref name="at"/> unchanged.
        /// </summary>
        public static Vector3 OnPad(Vector3 at, Vector3 site, Vector3 pad, double radiusM, double share)
        {
            if (!(share > 0) || !(radiusM > 0))
                return at;
            double k = PadChuteM / (ChuteAltitudeShare * radiusM);
            var shrunk = pad + (at - site) * k;
            return at + (shrunk - at) * Math.Min(share, 1);
        }

        /// <summary>
        /// The pod at <paramref name="fall"/> (0..1, clamped) of its descent from <paramref name="start"/> (the ship, planet view frame,
        /// radii from the centre) to <paramref name="site"/> (unit: the colony's site), through the air when
        /// <paramref name="atmosphere"/>.
        /// </summary>
        public static DescentState At(double fall, Vector3 start, Vector3 site, bool atmosphere)
        {
            fall = double.IsFinite(fall) ? Math.Clamp(fall, 0, 1) : 0;
            site = PlanetaryTraffic.Unit(site, new Vector3(0, 0, 1));
            var at = Position(fall, start, site, atmosphere);
            // Heading: the way it is moving (straight down once it stands on the ground).
            const double step = 0.004;
            var ahead = Position(Math.Min(1, fall + step), start, site, atmosphere);
            var behind = Position(Math.Max(0, fall - step), start, site, atmosphere);
            var heading = PlanetaryTraffic.Unit(ahead - behind, site * -1);
            double altitude = Math.Max(0, at.Length() - 1);

            double heat = 0, chute = 0, retro = 0, dust = 0, size = 1;
            DescentPhase phase;
            if (fall < SeparationShare)
                phase = DescentPhase.Separation;
            else if (fall >= TouchdownShare)
            {
                phase = DescentPhase.Touchdown;
                double u = (fall - TouchdownShare) / (1 - TouchdownShare);
                dust = 1 - u;
                size = 1 - PlanetaryTraffic.Smooth(u);
                heading = site * -1;
            }
            else if (atmosphere)
            {
                if (fall < EntryShare)
                    phase = DescentPhase.Coast;
                else if (fall < ChuteShare)
                {
                    phase = DescentPhase.Plasma;
                    heat = HeatAt((fall - EntryShare) / (ChuteShare - EntryShare));
                }
                else
                {
                    phase = DescentPhase.Chute;
                    double u = (fall - ChuteShare) / (TouchdownShare - ChuteShare);
                    chute = PlanetaryTraffic.Smooth(u / 0.12);
                    dust = 0.35 * PlanetaryTraffic.Smooth((u - 0.85) / 0.15);
                }
            }
            else
            {
                if (fall < RetroShare)
                    phase = DescentPhase.Coast;
                else
                {
                    phase = DescentPhase.Retro;
                    double u = (fall - RetroShare) / (TouchdownShare - RetroShare);
                    // Lights hard, burns, and cuts just before the legs touch.
                    retro = PlanetaryTraffic.Smooth(u / 0.08) * (1 - PlanetaryTraffic.Smooth((u - 0.9) / 0.1));
                    // Exhaust kicking regolith up as the ground comes near.
                    dust = 0.6 * PlanetaryTraffic.Smooth((u - 0.55) / 0.4);
                }
            }
            return new DescentState(at, heading, phase, heat, chute, retro, dust, size, altitude);
        }

        /// <summary>
        /// Reentry heating over the plasma phase (<paramref name="u"/> 0..1): quick onset, peak a little under half way, cooling
        /// slower as the air slows the pod. 0 at both ends, at most 1.
        /// </summary>
        public static double HeatAt(double u)
        {
            if (!(u > 0) || u >= 1)
                return 0;
            double shaped = Math.Pow(u, 0.7);
            return Math.Pow(Math.Sin(Math.PI * shaped), 1.4);
        }

        /// <summary>Where along the fall the pod is: the share of the fall a short trail behind it reaches back to.</summary>
        public static double[] TrailFalls(double fall, int steps, double length)
        {
            var result = new double[steps + 1];
            for (int i = 0; i <= steps; i++)
                result[i] = Math.Max(0, fall - length * i / Math.Max(1, steps));
            return result;
        }

        static Vector3 Position(double fall, Vector3 start, Vector3 site, bool atmosphere)
        {
            double startR = start.Length();
            var startDir = PlanetaryTraffic.Unit(start, site);
            double h0 = double.IsFinite(startR) ? Math.Max(startR - 1, MinStartAltitudeShare) : MinStartAltitudeShare;

            // Across the ground: none while it is pushed off, then most of the way before the chute or the burn (ease-out: fast
            // while it still has orbital speed); the last part straight down.
            double sweepEnd = atmosphere ? ChuteShare : RetroShare;
            double s = Math.Clamp((fall - 0.5 * SeparationShare) / (sweepEnd - 0.5 * SeparationShare), 0, 1);
            double sweep = 1 - Math.Pow(1 - s, 1.7);
            var dir = CargoPlane.Slerp(startDir, site, sweep);

            double h;
            if (fall < SeparationShare)
                h = h0 * (1 - 0.02 * PlanetaryTraffic.Smooth(fall / SeparationShare));
            else if (atmosphere)
            {
                double hs = 0.98 * h0;
                double entry = Math.Min(EntryAltitudeShare, 0.8 * hs);
                if (fall < EntryShare)
                {
                    double u = (fall - SeparationShare) / (EntryShare - SeparationShare);
                    h = entry + (hs - entry) * (1 - u * u);
                }
                else if (fall < ChuteShare)
                {
                    double u = (fall - EntryShare) / (ChuteShare - EntryShare);
                    double chute = Math.Min(ChuteAltitudeShare, 0.5 * entry);
                    h = chute + (entry - chute) * Math.Pow(1 - u, 1.3);
                }
                else if (fall < TouchdownShare)
                {
                    double u = (fall - ChuteShare) / (TouchdownShare - ChuteShare);
                    h = Math.Min(ChuteAltitudeShare, 0.5 * entry) * (1 - u);
                }
                else
                    h = 0;
            }
            else
            {
                double hs = 0.98 * h0;
                double retro = Math.Min(RetroAltitudeShare, 0.5 * hs);
                if (fall < RetroShare)
                {
                    double u = (fall - SeparationShare) / (RetroShare - SeparationShare);
                    h = retro + (hs - retro) * (1 - u * u);
                }
                else if (fall < TouchdownShare)
                {
                    // Braking: fast at first, slowing to a soft touch.
                    double u = (fall - RetroShare) / (TouchdownShare - RetroShare);
                    h = retro * (1 - u) * (1 - u);
                }
                else
                    h = 0;
            }
            return dir * (1 + Math.Max(0, h));
        }
    }
}
