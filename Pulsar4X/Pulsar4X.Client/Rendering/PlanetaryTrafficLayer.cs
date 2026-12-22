using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Client.Audio;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client.Rendering
{
    /// <summary>
    /// Planetary traffic 1222: draws, round each planet sphere big enough on screen (<see cref="PlanetaryTraffic.Visibility"/>), the
    /// drop pods ships are dropping to colonies (<see cref="DropPodDescent"/>, from each ship's <see cref="DropPodExitView"/>) and the
    /// cargo launches colony Spaceports fly up to ships (<see cref="CargoAscent"/>, the in-bound legs of the Spaceport shuttles a ship's
    /// <see cref="CargoShuttleView"/> brings). Drawn over the map in screen space, three batches: smoke (blended), light (added) and
    /// the vehicles (blended); anything behind a planet's disc is left out. Each pod and launch is also reported to the
    /// <see cref="MapSoundScene"/>. UI thread only.
    /// </summary>
    internal sealed class PlanetaryTrafficLayer
    {
        readonly TrafficGeometry _smoke = new(), _light = new(), _solid = new();

        // Scratch for trails, reused.
        readonly Vector2[] _trailPoints = new Vector2[TrailSteps + 1];
        readonly double[] _trailWidths = new double[TrailSteps + 1];
        readonly SDL.FColor[] _trailColours = new SDL.FColor[TrailSteps + 1];
        readonly bool[] _trailSkip = new bool[TrailSteps + 1];
        readonly Vector2[] _shape = new Vector2[8];

        const int TrailSteps = 12;

        /// <summary>The drawn length of a pod, pixels, round a planet <paramref name="radiusPx"/> across: cheated well up (a real pod is
        /// a speck), 7 to 15 px.</summary>
        public static double PodPx(double radiusPx) => Math.Clamp(0.03 * radiusPx, 7, 15);

        /// <summary>The drawn length of a launch vehicle, pixels: 9 to 18 px.</summary>
        public static double RocketPx(double radiusPx) => Math.Clamp(0.036 * radiusPx, 9, 18);

        /// <summary>Pods and launches drawn last frame (for the dev view and tests).</summary>
        public int LastDrawn { get; private set; }

        readonly List<TrafficVehicle> _vehicles = new();

        /// <summary>
        /// Camera follow 1222: every drop pod and launch in flight this frame, drawn at this zoom or not, and every cargo shuttle the
        /// ships drew (<see cref="ShipIcon.ShuttlesShown"/>), for the follow button and the camera (<see cref="TrafficFollowController"/>).
        /// </summary>
        public IReadOnlyList<TrafficVehicle> Vehicles => _vehicles;

        /// <summary>
        /// Builds this frame's traffic from the ships' icons (<paramref name="entityIcons"/>) round the planets' icons
        /// (<paramref name="bodyIcons"/>), at map time <paramref name="now"/>. Planets in <paramref name="culled"/> or behind the camera
        /// are skipped.
        /// </summary>
        public void Update(IClientSystem system, Camera camera, DateTime now, IReadOnlyDictionary<int, Icon> entityIcons,
            IReadOnlyDictionary<int, Icon> bodyIcons, ISet<int> culled)
        {
            _smoke.Clear();
            _light.Clear();
            _solid.Clear();
            _vehicles.Clear();
            LastDrawn = 0;
            double wall = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            foreach (var (shipId, icon) in entityIcons)
            {
                if (icon is not ShipIcon ship)
                    continue;
                if (ship.DropPods is { } pods)
                {
                    for (int k = 0; k < pods.Streams.Count; k++)
                    {
                        var stream = pods.Streams[k];
                        var body = Planet(stream.PlanetId, bodyIcons, culled, camera);
                        if (bodyIcons.TryGetValue(stream.PlanetId, out var any) && any is SysBodyIcon anyBody)
                            CollectDrop(system, camera, now, shipId, k, ship, stream, anyBody, body != null);
                        if (body != null)
                            AddDrop(system, camera, now, wall, shipId, k, ship, stream, body);
                    }
                }
                if (ship.ShuttleRun is { View: { } shuttles } run && shuttles.PartnerPositionId != shuttles.PartnerId
                    && shuttles.RateKgPerSec - shuttles.OwnRateKgPerSec > 0)
                {
                    var planet = Planet(shuttles.PartnerPositionId, bodyIcons, culled, camera);
                    if (bodyIcons.TryGetValue(shuttles.PartnerPositionId, out var any) && any is SysBodyIcon anyBody)
                        CollectLaunches(system, camera, now, shipId, ship, shuttles, run.Since, anyBody, planet != null);
                    if (planet != null)
                        AddLaunches(system, camera, now, wall, shipId, ship, shuttles, run.Since, planet);
                }
                if (ship.ShuttleRun.View is { } view)
                {
                    int planetId = view.PartnerPositionId != view.PartnerId ? view.PartnerPositionId : -1;
                    foreach (var (group, index, offset, phase) in ship.ShuttlesShown)
                        _vehicles.Add(new TrafficVehicle(new TrafficVehicleKey(TrafficVehicleKind.Shuttle, shipId, group, index), shipId,
                            offset, phase, phase >= CargoShuttle.VisitorArriveShare, true, view.PartnerId, planetId, 0));
                }
            }
        }

        // ---- camera follow ----

        /// <summary>
        /// Where to put the camera's point, map-plane metres from the planet's centre, to have the planet view frame point
        /// <paramref name="v"/> (radii, on a planet of <paramref name="radiusM"/>) in the middle of the screen: its screen offset from
        /// the planet's centre, back onto the plane (<see cref="Camera.ScreenToPlane"/>; the same at any zoom).
        /// </summary>
        public static Vector3 PlaneOffset(Camera camera, Vector3 v, double radiusM)
        {
            var (x, y) = camera.ScreenToPlane(v.X * radiusM, -v.Y * radiusM);
            return new Vector3(x, y, 0);
        }

        /// <summary>The zoom (pixels per AU) at which a planet of <paramref name="radiusM"/> is
        /// <see cref="TrafficFollowController.FollowBodyRadiusPx"/> in radius on screen.</summary>
        public static double FollowZoom(double radiusM)
            => radiusM > 0 ? Math.Clamp(TrafficFollowController.FollowBodyRadiusPx / Distance.MToAU(radiusM), Camera.MinZoomLevel, Camera.MaxZoomLevel) : 0;

        void CollectDrop(IClientSystem system, Camera camera, DateTime now, int shipId, int streamIndex, ShipIcon ship,
            DropPodStreamView stream, SysBodyIcon body, bool shown)
        {
            var frame = body.Frame(camera);
            if (!(frame.RadiusPx > 0))
                return;
            var (start, site) = DropEnds(system, camera, ship, stream, body, frame);
            double since = (now - stream.StartedAt).TotalSeconds;
            double zoom = FollowZoom(body.WorldRadiusM);
            for (int i = 0; i < stream.Drawn; i++)
            {
                if (DropPodCapsule.Fall(i, since, stream.GapS, stream.FlightS) is not { } fall)
                    continue;
                var state = DropPodDescent.At(fall, start, PlanetaryTraffic.Scatter(site, i, DropPodDescent.ScatterShare), stream.Atmosphere);
                _vehicles.Add(new TrafficVehicle(new TrafficVehicleKey(TrafficVehicleKind.DropPod, shipId, streamIndex, i), stream.PlanetId,
                    PlaneOffset(camera, state.At, body.WorldRadiusM), fall, state.Phase == DescentPhase.Touchdown, shown,
                    stream.ColonyId, stream.PlanetId, zoom));
            }
        }

        void CollectLaunches(IClientSystem system, Camera camera, DateTime now, int shipId, ShipIcon ship, CargoShuttleView view,
            DateTime? since, SysBodyIcon body, bool shown)
        {
            var frame = body.Frame(camera);
            if (!(frame.RadiusPx > 0) || Site(system, view.PartnerId, frame) is not { } site)
                return;
            bool atmosphere = body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm;
            var target = ShipInFrame(camera, ship, body, frame);
            var (count, trips, progress) = LaunchRun(view, since, now);
            double zoom = FollowZoom(body.WorldRadiusM);
            for (int i = 0; i < count; i++)
            {
                if (CargoShuttle.Phase(progress, i, count, trips) is not { } phase || CargoAscent.Climb(phase) is not { } along)
                    continue;
                var state = CargoAscent.At(along, PlanetaryTraffic.Scatter(site, i, 0.004), target, atmosphere);
                _vehicles.Add(new TrafficVehicle(new TrafficVehicleKey(TrafficVehicleKind.Launch, shipId, 0, i), view.PartnerPositionId,
                    PlaneOffset(camera, state.At, body.WorldRadiusM), along, along >= CargoAscent.ArriveShare, shown,
                    view.PartnerId, view.PartnerPositionId, zoom));
            }
        }

        public void Draw(IntPtr renderer)
        {
            _smoke.Draw(renderer, SDL.BlendMode.Blend);
            _light.Draw(renderer, SDL.BlendMode.Add);
            _solid.Draw(renderer, SDL.BlendMode.Blend);
        }

        static SysBodyIcon? Planet(int planetId, IReadOnlyDictionary<int, Icon> bodyIcons, ISet<int> culled, Camera camera)
        {
            if (culled.Contains(planetId) || !bodyIcons.TryGetValue(planetId, out var icon) || icon is not SysBodyIcon body)
                return null;
            if (PlanetaryTraffic.Visibility(body.TrueRadiusPx) <= 0 || camera.IsBehindCamera(body.WorldPosition_m, body.WorldRadiusM))
                return null;
            return body;
        }

        /// <summary>The colony's site on the planet (unit, planet view frame), or null when it has none.</summary>
        static Vector3? Site(IClientSystem system, int colonyId, PlanetFrame frame)
            => system.GetEntity(colonyId)?.GetView<ColonyView>() is { SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon }
                ? frame.Site(lat, lon)
                : null;

        /// <summary>The ship in the planet view frame (radii): on its icon, at its depth.</summary>
        static Vector3 ShipInFrame(Camera camera, ShipIcon ship, SysBodyIcon body, PlanetFrame frame)
        {
            var screen = camera.ViewCoordinateV2_m(ship.WorldPosition_m);
            double depth = camera.ViewDepth(ship.WorldPosition_m) - camera.ViewDepth(body.WorldPosition_m);
            return frame.FromScreen(screen.X, screen.Y, depth, body.WorldRadiusM);
        }

        // A unit screen direction for a planet view frame direction at a point (falls back to toward the planet's centre).
        static Vector2 ScreenDir(PlanetFrame frame, Vector3 at, Vector3 dir)
        {
            var a = frame.ToScreen(at);
            var b = frame.ToScreen(at + dir * 0.002);
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1e-6 * Math.Max(1, frame.RadiusPx))
                return new Vector2(dx / len, dy / len);
            double cx = frame.CentreX - a.X, cy = frame.CentreY - a.Y, cl = Math.Sqrt(cx * cx + cy * cy);
            return cl > 1e-9 ? new Vector2(cx / cl, cy / cl) : new Vector2(0, 1);
        }

        static bool OnScreen(Vector2 p, Camera camera, double margin)
        {
            var size = camera.ViewPortSize;
            return p.X > -margin && p.Y > -margin && p.X < size.X + margin && p.Y < size.Y + margin;
        }

        // ---- drop pods ----

        void AddDrop(IClientSystem system, Camera camera, DateTime now, double wall, int shipId, int streamIndex, ShipIcon ship,
            DropPodStreamView stream, SysBodyIcon body)
        {
            var frame = body.Frame(camera);
            double vis = PlanetaryTraffic.Visibility(frame.RadiusPx);
            var (start, site) = DropEnds(system, camera, ship, stream, body, frame);
            double since = (now - stream.StartedAt).TotalSeconds;
            double podPx = PodPx(frame.RadiusPx);
            for (int i = 0; i < stream.Drawn; i++)
            {
                if (DropPodCapsule.Fall(i, since, stream.GapS, stream.FlightS) is not { } fall)
                    continue;
                var podSite = PlanetaryTraffic.Scatter(site, i, DropPodDescent.ScatterShare);
                var state = DropPodDescent.At(fall, start, podSite, stream.Atmosphere);
                var at = frame.ToScreen(state.At);
                bool hidden = PlanetaryTraffic.Hidden(state.At);
                if (!OnScreen(at, camera, 4 * podPx + 0.1 * frame.RadiusPx))
                    continue;
                MapSoundScene.Shared.Report(new MapSoundEmitter(MapSoundKind.DropPod, Key(shipId, streamIndex, i, 1), at.X, at.Y, frame.RadiusPx)
                {
                    Visibility = vis * state.Size,
                    Hidden = hidden,
                    Heat = state.Heat,
                    Chute = state.Chute,
                    Retro = state.Retro,
                    Landed = state.Phase == DescentPhase.Touchdown,
                });
                DrawDust(frame, podSite, state, stream.Atmosphere, podPx, vis);
                if (hidden)
                    continue;
                if (stream.Atmosphere)
                    DrawReentryTrail(frame, fall, start, podSite, podPx, vis);
                DrawPod(frame, state, at, podPx, vis, wall + i * 0.37);
                LastDrawn++;
            }
        }

        // The ship (planet view frame, radii) and the colony's site (unit) a drop's pods fly between.
        static (Vector3 Start, Vector3 Site) DropEnds(IClientSystem system, Camera camera, ShipIcon ship, DropPodStreamView stream,
            SysBodyIcon body, PlanetFrame frame)
        {
            var start = ShipInFrame(camera, ship, body, frame);
            // A colony with no site on record: the pods come down under the ship.
            return (start, Site(system, stream.ColonyId, frame) ?? PlanetaryTraffic.Unit(start, new Vector3(0, 0, 1)));
        }

        static long Key(int shipId, int stream, int item, int kind) => ((long)shipId << 24) ^ ((long)stream << 16) ^ ((long)item << 2) ^ kind;

        void DrawDust(PlanetFrame frame, Vector3 site, in DescentState state, bool atmosphere, double podPx, double vis)
        {
            if (state.Dust <= 0.01 || PlanetaryTraffic.Hidden(site * 1.0005))
                return;
            var p = frame.ToScreen(site);
            // The puff spreads over the touchdown share, flat on the ground seen at a slant (squashed toward the planet's centre).
            double spread = state.Phase == DescentPhase.Touchdown ? 1 + 2.4 * (1 - state.Dust) : 0.8 + 0.6 * state.Dust;
            double r = podPx * spread;
            var outward = ScreenDir(frame, site, site);
            double squash = Math.Clamp(Math.Abs(site.Z), 0.25, 1);
            var (cr, cg, cb) = atmosphere ? (0.72, 0.64, 0.52) : (0.62, 0.61, 0.6);
            _smoke.Glow(p.X, p.Y, r * squash, r, outward, TrafficGeometry.Colour(cr, cg, cb, 0.55 * state.Dust * vis),
                TrafficGeometry.Colour(cr, cg, cb, 0));
        }

        void DrawReentryTrail(PlanetFrame frame, double fall, Vector3 start, Vector3 site, double podPx, double vis)
        {
            if (fall < DropPodDescent.EntryShare)
                return;
            var falls = DropPodDescent.TrailFalls(fall, TrailSteps, 0.09);
            // Plasma: hot white-yellow at the pod, orange, dying to a dark red.
            bool anyHot = false, anySmoke = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                var s = DropPodDescent.At(falls[k], start, site, true);
                double age = (double)k / TrailSteps;
                _trailPoints[k] = frame.ToScreen(s.At);
                _trailSkip[k] = PlanetaryTraffic.Hidden(s.At);
                double heat = s.Heat * (1 - age);
                anyHot |= heat > 0.02;
                _trailWidths[k] = podPx * (0.85 - 0.55 * age) * (0.6 + 0.6 * s.Heat);
                _trailColours[k] = TrafficGeometry.Colour(1, 0.85 - 0.5 * age, 0.55 - 0.45 * age, 0.85 * heat * vis);
            }
            if (anyHot)
                _light.Ribbon(_trailPoints, _trailWidths, _trailColours, _trailSkip);
            // Smoke: once past peak heating the trail cools into a grey plume that billows as it ages.
            for (int k = 0; k <= TrailSteps; k++)
            {
                double age = (double)k / TrailSteps;
                double f = falls[k];
                double cooled = PlanetaryTraffic.Smooth((f - DropPodDescent.EntryShare - 0.12) / 0.15);
                anySmoke |= cooled > 0.02;
                _trailWidths[k] = podPx * (0.4 + 1.4 * age);
                _trailColours[k] = TrafficGeometry.Colour(0.78, 0.76, 0.72, 0.32 * cooled * (1 - age) * vis);
            }
            if (anySmoke)
                _smoke.Ribbon(_trailPoints, _trailWidths, _trailColours, _trailSkip);
        }

        void DrawPod(PlanetFrame frame, in DescentState state, Vector2 at, double podPx, double vis, double wall)
        {
            double L = podPx * state.Size;
            if (L < 0.5)
                return;
            var h = ScreenDir(frame, state.At, state.Heading);
            var up = new Vector2(-h.X, -h.Y);
            var n = new Vector2(-h.Y, h.X);
            double flicker = 0.85 + 0.15 * Math.Sin(wall * 41) * Math.Sin(wall * 23 + 1.3);

            // Reentry: the shock layer round the shield and a bow-shock glow ahead of it.
            if (state.Heat > 0.01)
            {
                double g = state.Heat * flicker;
                double fx = at.X + h.X * 0.45 * L, fy = at.Y + h.Y * 0.45 * L;
                _light.Glow(fx, fy, L * (1.0 + 1.6 * g), L * (1.2 + 1.2 * g), h,
                    TrafficGeometry.Colour(1, 0.45, 0.12, 0.55 * g * vis), TrafficGeometry.Colour(1, 0.25, 0.05, 0));
                _light.Glow(fx + h.X * 0.15 * L, fy + h.Y * 0.15 * L, L * (0.45 + 0.35 * g), L * (0.7 + 0.3 * g), h,
                    TrafficGeometry.Colour(1, 0.95, 0.75, 0.9 * g * vis), TrafficGeometry.Colour(1, 0.7, 0.35, 0));
            }
            // Airless: the braking burn, fired ahead toward the ground.
            if (state.Retro > 0.01)
            {
                double r = state.Retro * (0.8 + 0.2 * Math.Sin(wall * 67));
                double bx = at.X + h.X * 0.45 * L, by = at.Y + h.Y * 0.45 * L;
                _light.Plume(bx, by, h, L * (0.8 + 1.7 * r), L * (0.35 + 0.2 * r),
                    TrafficGeometry.Colour(0.75, 0.88, 1, 0.9 * r * vis), TrafficGeometry.Colour(0.45, 0.6, 1, 0));
                _light.Glow(bx, by, L * 0.45, L * 0.45, h, TrafficGeometry.Colour(0.9, 0.95, 1, 0.8 * r * vis), TrafficGeometry.Colour(0.6, 0.75, 1, 0));
            }
            // The parachute: a canopy above the pod on its risers.
            if (state.Chute > 0.01)
            {
                double c = state.Chute;
                double reach = L * (0.6 + 1.3 * c);
                double cx = at.X + up.X * reach, cy = at.Y + up.Y * reach;
                double half = L * (0.25 + 0.75 * c);
                var canopy = TrafficGeometry.Colour(0.98, 0.52, 0.16, 0.95 * vis);
                // A dome: half an ellipse bulging up, its rim across the line down.
                Span<Vector2> dome = _shape.AsSpan(0, 7);
                for (int k = 0; k < 7; k++)
                {
                    double a = Math.PI * k / 6;
                    double u = Math.Cos(a) * half, v = Math.Sin(a) * half * 0.6;
                    dome[k] = new Vector2(cx + n.X * u + up.X * v, cy + n.Y * u + up.Y * v);
                }
                _solid.Convex(dome, canopy);
                var riser = TrafficGeometry.Colour(0.9, 0.9, 0.88, 0.7 * c * vis);
                Line(_solid, cx + n.X * half, cy + n.Y * half, at.X, at.Y, 0.8, riser);
                Line(_solid, cx - n.X * half, cy - n.Y * half, at.X, at.Y, 0.8, riser);
            }

            // The capsule: dark heat shield ahead, white cone behind, the orange band between.
            var shell = TrafficGeometry.Colour(0.9, 0.9, 0.86, vis);
            var band = TrafficGeometry.Colour(0.96, 0.52, 0.12, vis);
            var shield = TrafficGeometry.Colour(0.32, 0.22, 0.15, vis);
            if (state.Heat > 0.3)
                shield = TrafficGeometry.Colour(0.32 + 0.6 * state.Heat, 0.22 + 0.3 * state.Heat, 0.15, vis);
            Quad(at, h, n, L, (0.12, 0.44), (-0.34, 0.2), shell);
            Quad(at, h, n, L, (0.22, 0.49), (0.12, 0.44), band);
            Span<Vector2> cap = _shape.AsSpan(0, 5);
            cap[0] = P(at, h, n, L, 0.22, 0.49);
            cap[1] = P(at, h, n, L, 0.36, 0.36);
            cap[2] = P(at, h, n, L, 0.44, 0);
            cap[3] = P(at, h, n, L, 0.36, -0.36);
            cap[4] = P(at, h, n, L, 0.22, -0.49);
            _solid.Convex(cap, shield);
        }

        // ---- launches ----

        void AddLaunches(IClientSystem system, Camera camera, DateTime now, double wall, int shipId, ShipIcon ship, CargoShuttleView view,
            DateTime? since, SysBodyIcon body)
        {
            var frame = body.Frame(camera);
            if (Site(system, view.PartnerId, frame) is not { } site)
                return;
            double vis = PlanetaryTraffic.Visibility(frame.RadiusPx);
            bool atmosphere = body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm;
            var target = ShipInFrame(camera, ship, body, frame);
            var (count, trips, progress) = LaunchRun(view, since, now);
            double rocketPx = RocketPx(frame.RadiusPx);
            for (int i = 0; i < count; i++)
            {
                if (CargoShuttle.Phase(progress, i, count, trips) is not { } phase || CargoAscent.Climb(phase) is not { } along)
                    continue;
                // Pads a little apart.
                var pad = PlanetaryTraffic.Scatter(site, i, 0.004);
                var state = CargoAscent.At(along, pad, target, atmosphere);
                var at = frame.ToScreen(state.At);
                bool hidden = PlanetaryTraffic.Hidden(state.At);
                if (!OnScreen(at, camera, 6 * rocketPx + 0.1 * frame.RadiusPx))
                    continue;
                MapSoundScene.Shared.Report(new MapSoundEmitter(MapSoundKind.Launch, Key(shipId, 0, i, 2), at.X, at.Y, frame.RadiusPx)
                {
                    Visibility = vis * state.Size,
                    Hidden = hidden,
                    Thrust = state.Thrust,
                    Air = state.Air,
                    Igniting = state.Phase == AscentPhase.Ignition,
                });
                DrawPadCloud(frame, pad, along, atmosphere, rocketPx, vis);
                if (hidden)
                    continue;
                DrawContrail(frame, along, pad, target, atmosphere, rocketPx, vis);
                DrawRocket(frame, state, at, rocketPx, vis, wall + i * 0.53);
                LastDrawn++;
            }
        }

        // The Spaceport's launches: how many, the round trips each flies and the transfer's progress now; the same timeline the
        // ship-scale Spaceport shuttles fly (ShipIcon.Shuttles).
        static (int Count, int Trips, double Progress) LaunchRun(CargoShuttleView view, DateTime? since, DateTime now)
        {
            double partnerRate = view.RateKgPerSec - view.OwnRateKgPerSec;
            int count = CargoShuttle.VisitorCount(partnerRate);
            double elapsed = since.HasValue ? (now - since.Value).TotalSeconds : 0;
            var measured = CargoShuttle.ProgressNow(view.Progress, elapsed, view.RateKgPerSec, view.TotalKg);
            int trips = measured.HasValue ? CargoShuttle.TripsPerShuttle(view.TotalKg, view.RateKgPerSec, CargoShuttle.VisitorRoundTripS) : 1;
            double progress = measured ?? CargoShuttle.Looping(now.Ticks / (double)TimeSpan.TicksPerSecond, CargoShuttle.VisitorRoundTripS, count);
            return (count, trips, progress);
        }

        void DrawPadCloud(PlanetFrame frame, Vector3 pad, double along, bool atmosphere, double px, double vis)
        {
            // Steam and dust boiling off the pad, spreading and thinning as the vehicle climbs away.
            double t = along / 0.22;
            if (t >= 1 || PlanetaryTraffic.Hidden(pad * 1.0005))
                return;
            var p = frame.ToScreen(pad);
            var outward = ScreenDir(frame, pad, pad);
            double squash = Math.Clamp(Math.Abs(pad.Z), 0.3, 1);
            double r = px * (0.8 + 3.2 * Math.Sqrt(t));
            var (cr, cg, cb) = atmosphere ? (0.9, 0.9, 0.88) : (0.62, 0.61, 0.6);
            double a = (atmosphere ? 0.6 : 0.4) * (1 - t) * vis;
            _smoke.Glow(p.X, p.Y, r * squash, r, outward, TrafficGeometry.Colour(cr, cg, cb, a), TrafficGeometry.Colour(cr, cg, cb, 0));
            if (along < CargoAscent.IgnitionShare * 2)
            {
                double flash = 1 - along / (CargoAscent.IgnitionShare * 2);
                _light.Glow(p.X, p.Y, px * 1.2, px * 1.2, outward, TrafficGeometry.Colour(1, 0.8, 0.45, 0.7 * flash * vis), TrafficGeometry.Colour(1, 0.5, 0.2, 0));
            }
        }

        void DrawContrail(PlanetFrame frame, double along, Vector3 pad, Vector3 target, bool atmosphere, double px, double vis)
        {
            if (along < CargoAscent.IgnitionShare)
                return;
            bool any = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                double age = (double)k / TrailSteps;
                double a = Math.Max(CargoAscent.IgnitionShare, along - 0.3 * age);
                var s = CargoAscent.At(a, pad, target, atmosphere);
                _trailPoints[k] = frame.ToScreen(s.At);
                _trailSkip[k] = PlanetaryTraffic.Hidden(s.At);
                double alpha;
                if (atmosphere)
                {
                    // Exhaust condensing in the air: thick and white low down, gone where the air is gone; spreading with age.
                    alpha = 0.5 * Math.Pow(s.Air, 0.6) * (1 - age) * s.Thrust;
                    _trailWidths[k] = px * (0.3 + 1.6 * age) * (0.6 + 0.4 * s.Air);
                    _trailColours[k] = TrafficGeometry.Colour(0.93, 0.93, 0.95, alpha * vis);
                }
                else
                {
                    alpha = 0.22 * (1 - age) * s.Thrust;
                    _trailWidths[k] = px * (0.2 + 0.3 * age);
                    _trailColours[k] = TrafficGeometry.Colour(0.6, 0.72, 1, alpha * vis);
                }
                any |= alpha > 0.01;
            }
            if (!any)
                return;
            if (atmosphere)
                _smoke.Ribbon(_trailPoints, _trailWidths, _trailColours, _trailSkip);
            else
                _light.Ribbon(_trailPoints, _trailWidths, _trailColours, _trailSkip);
        }

        void DrawRocket(PlanetFrame frame, in AscentState state, Vector2 at, double px, double vis, double wall)
        {
            double L = px * state.Size;
            if (L < 0.5)
                return;
            var h = ScreenDir(frame, state.At, state.Heading);
            var back = new Vector2(-h.X, -h.Y);
            var n = new Vector2(-h.Y, h.X);

            // The plume: narrow and fierce low in the air, ballooning wide and pale as the air thins (a vacuum plume).
            if (state.Thrust > 0.01)
            {
                double flicker = 0.85 + 0.15 * Math.Sin(wall * 53) * Math.Sin(wall * 29 + 0.7);
                double t = state.Thrust * flicker, thin = 1 - state.Air;
                double tx = at.X + back.X * 0.5 * L, ty = at.Y + back.Y * 0.5 * L;
                double length = L * (1.1 + 2.2 * t) * (1 + 0.7 * thin);
                double width = L * (0.18 + 0.12 * t) * (1 + 2.2 * thin);
                // Outer: orange in air, pale blue-violet in vacuum.
                double r = 1 - 0.35 * thin, g = 0.55 + 0.2 * thin, b = 0.18 + 0.8 * thin;
                _light.Plume(tx, ty, back, length, width, TrafficGeometry.Colour(r, g, b, (0.55 - 0.15 * thin) * t * vis), TrafficGeometry.Colour(r, g * 0.7, b, 0));
                // Core: white-hot, short.
                _light.Plume(tx, ty, back, length * 0.45, L * 0.13, TrafficGeometry.Colour(1, 0.97, 0.85, 0.95 * t * vis), TrafficGeometry.Colour(1, 0.8, 0.5, 0));
                // Shock diamonds while the air still squeezes the exhaust.
                if (state.Air > 0.35)
                {
                    double d = (state.Air - 0.35) / 0.65 * t;
                    for (int k = 1; k <= 3; k++)
                    {
                        double s = 0.12 * k * length;
                        _light.Glow(tx + back.X * s, ty + back.Y * s, L * 0.09, L * 0.07, back,
                            TrafficGeometry.Colour(1, 0.95, 0.8, 0.7 * d * vis), TrafficGeometry.Colour(1, 0.7, 0.4, 0));
                    }
                }
                _light.Glow(tx, ty, L * 0.35, L * 0.35, back, TrafficGeometry.Colour(1, 0.9, 0.7, 0.6 * t * vis), TrafficGeometry.Colour(1, 0.6, 0.3, 0));
            }

            // The vehicle: a white stack with a dark nose and the Spaceport ferry's blue fins.
            var body = TrafficGeometry.Colour(0.93, 0.93, 0.9, vis);
            var nose = TrafficGeometry.Colour(0.22, 0.24, 0.28, vis);
            var fin = TrafficGeometry.Colour(0.16, 0.38, 0.82, vis);
            Quad(at, h, n, L, (0.3, 0.09), (-0.46, 0.09), body);
            Span<Vector2> tip = _shape.AsSpan(0, 3);
            tip[0] = P(at, h, n, L, 0.5, 0);
            tip[1] = P(at, h, n, L, 0.3, 0.09);
            tip[2] = P(at, h, n, L, 0.3, -0.09);
            _solid.Convex(tip, nose);
            for (int side = -1; side <= 1; side += 2)
            {
                Span<Vector2> f = _shape.AsSpan(0, 3);
                f[0] = P(at, h, n, L, -0.24, side * 0.09);
                f[1] = P(at, h, n, L, -0.5, side * 0.22);
                f[2] = P(at, h, n, L, -0.46, side * 0.09);
                _solid.Convex(f, fin);
            }
        }

        // ---- shapes ----

        static Vector2 P(Vector2 at, Vector2 h, Vector2 n, double L, double x, double y)
            => new(at.X + (h.X * x + n.X * y) * L, at.Y + (h.Y * x + n.Y * y) * L);

        // A symmetric band from (x0, ±half0) to (x1, ±half1) in body lengths.
        void Quad(Vector2 at, Vector2 h, Vector2 n, double L, (double X, double Half) front, (double X, double Half) rear, SDL.FColor colour)
        {
            Span<Vector2> q = _shape.AsSpan(0, 4);
            q[0] = P(at, h, n, L, front.X, front.Half);
            q[1] = P(at, h, n, L, front.X, -front.Half);
            q[2] = P(at, h, n, L, rear.X, -rear.Half);
            q[3] = P(at, h, n, L, rear.X, rear.Half);
            _solid.Convex(q, colour);
        }

        static void Line(TrafficGeometry into, double x0, double y0, double x1, double y1, double width, SDL.FColor colour)
        {
            double dx = x1 - x0, dy = y1 - y0, len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > 1e-6))
                return;
            double nx = -dy / len * width / 2, ny = dx / len * width / 2;
            Span<Vector2> q = stackalloc Vector2[4];
            q[0] = new Vector2(x0 + nx, y0 + ny);
            q[1] = new Vector2(x1 + nx, y1 + ny);
            q[2] = new Vector2(x1 - nx, y1 - ny);
            q[3] = new Vector2(x0 - nx, y0 - ny);
            into.Convex(q, colour);
        }
    }
}
