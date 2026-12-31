using System;
using Pulsar4X.Orbital;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>A hull launch from a colony pad being drawn (<see cref="ShipBuildScene.StartLaunch"/>), from wall time <see cref="StartedAt"/>.</summary>
    public sealed record HullLaunchRun(int ColonyId, string DesignId, double StartedAt);

    /// <summary>
    /// Item 62 live: what the map draws of a ship build and a hull launch at the colony or station the camera is pinned to. Which
    /// design is building and how far (<see cref="Build"/>: the 12 s <see cref="ShipBuildReplay"/> when one plays there, else the
    /// head ship job of a shipyard line), where on the ground its cradle stands (<see cref="YardOf"/>), and the launches seen
    /// starting (<see cref="Watch"/>, <see cref="LaunchPhase"/>). The drawing is <see cref="PlanetaryTrafficLayer.UpdateBuilds"/>.
    /// UI thread only.
    /// </summary>
    public static class ShipBuildScene
    {
        /// <summary>How long a drawn hull launch takes, wall seconds.</summary>
        public const double LaunchSeconds = 20;

        /// <summary>With no lot after the Spaceport, how far east of the pad the cradle stands, metres.</summary>
        public const double YardFallbackEastM = 120;

        static readonly Dictionary<int, HullLaunchRun> s_launches = new();
        static readonly Dictionary<int, (int Hulls, int Completed, string DesignId)> s_seen = new();

        /// <summary>The launches being drawn now, by colony.</summary>
        public static IReadOnlyCollection<HullLaunchRun> Launches => s_launches.Values;

        /// <summary>
        /// The design building at <paramref name="entityId"/> and its progress 0..1: the replay's when one plays there, else the first
        /// ship job of its first shipyard line in orbit (<paramref name="orbital"/>, a station) or on the ground. A replay just ended
        /// starts the hull's launch from a ground yard. Null with nothing building.
        /// </summary>
        public static (string DesignId, double Progress)? Build(int entityId, IndustryView? industry, bool orbital, double wallSeconds)
        {
            if (ShipBuildReplay.Playing is { } replay && replay.ColonyId == entityId)
            {
                if (ShipBuildReplay.Progress(wallSeconds) is { } p)
                    return (replay.DesignId, p);
                if (!orbital)
                    StartLaunch(entityId, replay.DesignId, wallSeconds);
            }
            return Job(industry, orbital);
        }

        /// <summary>The first ship job (not a refit or a recycle) of the first shipyard line in orbit or not, and its progress 0..1.</summary>
        public static (string DesignId, double Progress)? Job(IndustryView? industry, bool orbital)
        {
            if (industry == null)
                return null;
            foreach (var line in industry.ProductionLines)
            {
                if (!line.IsShipyard || line.IsOrbital != orbital)
                    continue;
                foreach (var job in line.Jobs)
                    if (job.DesignId.Length > 0 && !job.IsRefit && !job.IsRecycle)
                        return (job.DesignId, Math.Clamp(job.PercentComplete / 100, 0, 1));
            }
            return null;
        }

        /// <summary>
        /// Where the cradle stands on the ground: the first cell of the lot of the design built on the saved layout's shipyard plot
        /// (<see cref="ColonyLayoutView.Saved"/>, never a lot picked by list order), at the pad's height; <see cref="YardFallbackEastM"/>
        /// east of the pad with no built shipyard.
        /// </summary>
        public static ColonyPadAnchor YardOf(ColonyLayoutView? view, ColonyPadAnchor pad)
        {
            var yard = view?.Saved?.Plots.Where(p => p.Role == "shipyard" && p.Status == "Built" && p.DesignId != null).OrderBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
            if (view != null && yard != null)
                foreach (var lot in view.Lots)
                    if (lot.DesignId == yard.DesignId && lot.Cells.Count > 0)
                        return new ColonyPadAnchor(lot.Cells[0].CentreX, lot.Cells[0].CentreY, pad.UpM, pad.Source);
            return new ColonyPadAnchor(pad.EastM + YardFallbackEastM, pad.NorthM, pad.UpM, pad.Source);
        }

        /// <summary>
        /// The heading a launch leaves the pad on, radians counter-clockwise from east: the saved complex's first pad's stored downrange
        /// heading, else away from the yard (west with the yard on the pad).
        /// </summary>
        public static double DownrangeOf(ColonyLayoutView? view, ColonyPadAnchor pad, ColonyPadAnchor yard)
        {
            if (view?.Saved?.LaunchPads is { Count: > 0 } pads)
                return pads[0].DownrangeRad;
            double east = pad.EastM - yard.EastM, north = pad.NorthM - yard.NorthM;
            return east * east + north * north > 1e-12 ? Math.Atan2(north, east) : Math.PI;
        }

        /// <summary>
        /// Notes colony <paramref name="colonyId"/>'s ground yards this frame and starts a launch when a hull has left (fewer hulls
        /// waiting) or a ship job has finished one with no hull left waiting for a pad: the new ship went straight up.
        /// </summary>
        public static void Watch(int colonyId, IndustryView? industry, double wallSeconds)
        {
            if (industry == null)
                return;
            int hulls = 0, completed = 0;
            string designId = "", left = "";
            foreach (var line in industry.ProductionLines)
            {
                if (!line.IsShipyard || line.IsOrbital)
                    continue;
                hulls += line.Hulls.Count;
                foreach (var job in line.Jobs)
                    if (job.DesignId.Length > 0 && !job.IsRefit && !job.IsRecycle)
                    {
                        completed += job.NumberCompleted;
                        if (designId.Length == 0)
                            designId = job.DesignId;
                    }
                if (line.Hulls.Count > 0 && left.Length == 0)
                    left = line.Hulls[0].DesignId;
            }
            if (s_seen.TryGetValue(colonyId, out var before))
            {
                if (hulls < before.Hulls || completed > before.Completed && hulls == before.Hulls)
                    StartLaunch(colonyId, hulls < before.Hulls ? before.DesignId : designId, wallSeconds);
            }
            s_seen[colonyId] = (hulls, completed, left.Length > 0 ? left : designId);
        }

        /// <summary>Starts drawing a hull of <paramref name="designId"/> launching from colony <paramref name="colonyId"/>'s pad,
        /// unless one is launching there already.</summary>
        public static void StartLaunch(int colonyId, string designId, double wallSeconds)
        {
            if (!s_launches.ContainsKey(colonyId))
                s_launches[colonyId] = new HullLaunchRun(colonyId, designId, wallSeconds);
        }

        /// <summary>The launch at <paramref name="colonyId"/> and its <see cref="HullLaunchFlight"/> phase 0..1 at
        /// <paramref name="wallSeconds"/>; null with none, and once it is over (it is then forgotten).</summary>
        public static (HullLaunchRun Run, double Phase)? LaunchPhase(int colonyId, double wallSeconds)
        {
            if (!s_launches.TryGetValue(colonyId, out var run))
                return null;
            double phase = (wallSeconds - run.StartedAt) / LaunchSeconds;
            if (phase > 1)
            {
                s_launches.Remove(colonyId);
                return null;
            }
            return (run, Math.Max(0, phase));
        }

        /// <summary>Forgets every launch and what was seen of the yards (a new game, and tests).</summary>
        public static void Clear()
        {
            s_launches.Clear();
            s_seen.Clear();
        }
    
        /// <summary>
        /// Orthonormal gantry basis in the XY map plane for an orbital station at <paramref name="headingRad"/>
        /// (matching <see cref="Icons.ShipIcon"/>'s drawn nose heading; defaults to 0 rad / +X when absent).
        /// </summary>
        public static (Vector3 Forward, Vector3 Side, Vector3 Up) StationBasis(double? headingRad)
        {
            double h = headingRad is { } v && double.IsFinite(v) ? v : 0;
            double c = Math.Cos(h), s = Math.Sin(h);
            return (new Vector3(c, s, 0), new Vector3(-s, c, 0), new Vector3(0, 0, 1));
        }
    }

}
