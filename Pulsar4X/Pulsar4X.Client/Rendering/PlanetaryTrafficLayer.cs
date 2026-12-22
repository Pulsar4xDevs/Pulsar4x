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
    /// drop pods ships are dropping to colonies (<see cref="DropPodDescent"/>, from each ship's <see cref="DropPodExitView"/>; on a
    /// pinned colony at any zoom, down onto its pad), and
    /// the ferries colony Spaceports fly between their pad and the ships (stitched shuttle flight 1223: <see cref="ShipIcon.Ferries"/>,
    /// flown by <see cref="SpaceportFerryFlight"/>) wherever the ship's own model does not draw them: the planet zoom's rocket, and
    /// from <see cref="FerryModelMinPx"/> on screen the ferry's 3D model, up to building scale on the colony's pad. Drawn over the map
    /// in screen space: smoke (blended), the 3D ferries, light (added) and the vehicles (blended); anything behind a planet's disc is
    /// left out. Each pod and ferry is also reported to the <see cref="MapSoundScene"/>. UI thread only.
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
            IReadOnlyDictionary<int, Icon> bodyIcons, ISet<int> culled, MapLight? light = null)
        {
            _smoke.Clear();
            _light.Clear();
            _solid.Clear();
            _vehicles.Clear();
            _modelsUsed = 0;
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
                        bool pinned = camera.IsPinnedToEntity && camera.PinnedEntityGuid == stream.ColonyId;
                        var body = Planet(stream.PlanetId, bodyIcons, culled, camera, pinned);
                        if (bodyIcons.TryGetValue(stream.PlanetId, out var any) && any is SysBodyIcon anyBody)
                            CollectDrop(system, camera, now, shipId, k, ship, stream, anyBody, body != null);
                        if (body != null)
                            AddDrop(system, camera, now, wall, shipId, k, ship, stream, body, pinned);
                    }
                }
                if (ship.Ferries.Count > 0 && ship.ShuttleRun.View is { } ferried
                    && bodyIcons.TryGetValue(ferried.PartnerPositionId, out var ground) && ground is SysBodyIcon groundBody)
                {
                    bool planetShown = !culled.Contains(ferried.PartnerPositionId) && groundBody.TrueRadiusPx > PlanetaryTraffic.MinBodyRadiusPx
                        && !camera.IsBehindCamera(groundBody.WorldPosition_m, groundBody.WorldRadiusM);
                    AddFerries(camera, wall, shipId, ship, ferried, groundBody, planetShown, light);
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

        public void Draw(IntPtr renderer)
        {
            _smoke.Draw(renderer, SDL.BlendMode.Blend);
            for (int i = 0; i < _modelsUsed; i++)
                _models[i].Renderer.Draw(renderer);
            _light.Draw(renderer, SDL.BlendMode.Add);
            _solid.Draw(renderer, SDL.BlendMode.Blend);
        }

        static SysBodyIcon? Planet(int planetId, IReadOnlyDictionary<int, Icon> bodyIcons, ISet<int> culled, Camera camera, bool colonyPinned)
        {
            if (culled.Contains(planetId) || !bodyIcons.TryGetValue(planetId, out var icon) || icon is not SysBodyIcon body)
                return null;
            if (PlanetaryTraffic.DropPodVisibility(body.TrueRadiusPx, colonyPinned) <= 0 || camera.IsBehindCamera(body.WorldPosition_m, body.WorldRadiusM))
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

        // Pinned to the drop's colony and zoomed past the planet scale, the pods come down on the colony's pad (DropPodDescent.OnPad),
        // drawn at least their true size, the way the Spaceport's ferries take off from it.
        void AddDrop(IClientSystem system, Camera camera, DateTime now, double wall, int shipId, int streamIndex, ShipIcon ship,
            DropPodStreamView stream, SysBodyIcon body, bool colonyPinned)
        {
            var frame = body.Frame(camera);
            double radiusM = body.WorldRadiusM;
            double vis = PlanetaryTraffic.DropPodVisibility(frame.RadiusPx, colonyPinned);
            var (start, site) = DropEnds(system, camera, ship, stream, body, frame);
            double padShare = colonyPinned && radiusM > 0 ? PlanetaryTraffic.DropPodPadShare(frame.RadiusPx) : 0;
            var pad = padShare > 0 ? PadInFrame(system, camera, stream.ColonyId, body) ?? site : site;
            double scatter = DropPodDescent.ScatterShare + (DropPodDescent.PadScatterShare - DropPodDescent.ScatterShare) * padShare;
            double since = (now - stream.StartedAt).TotalSeconds;
            double podPx = PodPx(frame.RadiusPx);
            if (padShare > 0)
                podPx = Math.Max(podPx, DropPodCapsule.LengthM * frame.RadiusPx / radiusM);
            for (int i = 0; i < stream.Drawn; i++)
            {
                if (DropPodCapsule.Fall(i, since, stream.GapS, stream.FlightS) is not { } fall)
                    continue;
                var podSite = PlanetaryTraffic.Scatter(site, i, scatter);
                var state = DropPodDescent.At(fall, start, podSite, stream.Atmosphere);
                if (padShare > 0)
                    state = state with { At = DropPodDescent.OnPad(state.At, site, pad, radiusM, padShare) };
                var landing = DropPodDescent.OnPad(podSite, site, pad, radiusM, padShare);
                var at = frame.ToScreen(state.At);
                bool hidden = PlanetaryTraffic.Hidden(state.At);
                if (!OnScreen(at, camera, 4 * podPx + 0.1 * Math.Min(frame.RadiusPx, 1e5)))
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
                DrawDust(frame, landing, state, stream.Atmosphere, podPx, vis);
                if (hidden)
                    continue;
                if (stream.Atmosphere)
                    DrawReentryTrail(frame, fall, start, podSite, podPx, vis, site, pad, radiusM, padShare);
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

        /// <summary>The colony's Spaceport pad as its ground patch draws it (<see cref="ColonyGroundPatchCache.PadOf"/>, the ferries'
        /// pad), planet view frame (radii); null when the colony has no site.</summary>
        static Vector3? PadInFrame(IClientSystem system, Camera camera, int colonyId, SysBodyIcon body)
        {
            var colony = system.GetEntity(colonyId);
            if (colony?.GetView<ColonyView>() is not { SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon })
                return null;
            var bodyAt = body.WorldPosition_m;
            var pad = ColonyGroundPatchCache.Shared.PadOf(colonyId, colony.GetView<ColonyLayoutView>());
            var ground = FerryGround.Of(bodyAt, body.SurfaceInWorld(lat, lon), pad);
            return InFrame(camera, ground.PadM - ground.CentreM, body.WorldRadiusM);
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

        void DrawReentryTrail(PlanetFrame frame, double fall, Vector3 start, Vector3 site, double podPx, double vis,
            Vector3 colonySite, Vector3 pad, double radiusM, double padShare)
        {
            if (fall < DropPodDescent.EntryShare)
                return;
            var falls = DropPodDescent.TrailFalls(fall, TrailSteps, 0.09);
            // Plasma: hot white-yellow at the pod, orange, dying to a dark red.
            bool anyHot = false, anySmoke = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                var s = DropPodDescent.At(falls[k], start, site, true);
                var point = DropPodDescent.OnPad(s.At, colonySite, pad, radiusM, padShare);
                double age = (double)k / TrailSteps;
                _trailPoints[k] = frame.ToScreen(point);
                _trailSkip[k] = PlanetaryTraffic.Hidden(point);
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

        // ---- Spaceport ferries (stitched shuttle flight 1223) ----

        /// <summary>A ferry drawn this long on screen (pixels) or longer starts to show as its 3D model; it is all model at twice this.</summary>
        public const double FerryModelMinPx = 6;

        /// <summary>How much of a ferry <paramref name="lengthPx"/> long on screen is drawn as its 3D model (the rest as the planet
        /// zoom's rocket): 0 under <see cref="FerryModelMinPx"/>, 1 from twice it.</summary>
        public static double FerryModelShare(double lengthPx) => PlanetaryTraffic.Smooth((lengthPx - FerryModelMinPx) / FerryModelMinPx);

        // The 3D ferries drawn on their own this frame: a renderer and a turned copy of the ferry's model each, kept from frame to frame.
        readonly List<(ShipModelRenderer Renderer, Mesh3D Mesh)> _models = new();
        int _modelsUsed;

        /// <summary>A world offset (metres, from the planet's centre) in the planet view frame (radii; <see cref="PlanetFrame"/>).</summary>
        public static Vector3 InFrame(Camera camera, Vector3 offsetM, double radiusM)
        {
            var (x, y, z) = MapFrames.WorldToView(offsetM.X, offsetM.Y, offsetM.Z, camera.TiltRad, camera.Azimuth);
            return radiusM > 0 ? new Vector3(x, y, z) * (1.0 / radiusM) : Vector3.Zero;
        }

        /// <summary>
        /// Where a Spaceport ferry at <paramref name="atM"/> (world, on the map's plane) is drawn: on its planet's drawing
        /// (<paramref name="frame"/>, orthographic about the planet's centre <paramref name="centreM"/> of radius
        /// <paramref name="radiusM"/>), moved by <paramref name="shipWeight"/> of the way the ship's own drawing is off it
        /// (<paramref name="shipScreen"/> where the ship is drawn, <paramref name="shipOrtho"/> where the planet's drawing would put
        /// it). The two agree in an orthographic view (a colony pin, a followed ferry, any untilted map); tilted with perspective, the
        /// ferry leaves the pad on the planet and docks at the ship as drawn. Its pixels per metre are blended the same way.
        /// </summary>
        public static (Vector2 Screen, double Ppm, Vector3 InFrame) FerryOnScreen(Camera camera, PlanetFrame frame, Vector3 centreM,
            double radiusM, Vector3 atM, double shipWeight, Vector2 shipScreen, Vector2 shipOrtho, double shipPpm)
        {
            var v = InFrame(camera, atM - centreM, radiusM);
            var p = frame.ToScreen(v);
            double w = Math.Clamp(shipWeight, 0, 1);
            double ppm = (1 - w) * (radiusM > 0 ? frame.RadiusPx / radiusM : 0) + w * shipPpm;
            return (new Vector2(p.X + w * (shipScreen.X - shipOrtho.X), p.Y + w * (shipScreen.Y - shipOrtho.Y)), ppm, v);
        }

        // A colony Spaceport's ferries for one ship's transfer (ShipIcon.Ferries): the follow's vehicles, and, at the share the ship's
        // own model leaves (ShipIcon.FerryShipShare), the planet zoom's rocket, its plume, contrail and pad cloud, or the ferry's own
        // 3D model once it is big enough on screen (FerryModelShare), at any zoom: no upper limit, so it lifts off the pad at
        // building scale.
        void AddFerries(Camera camera, double wall, int shipId, ShipIcon ship, CargoShuttleView view, SysBodyIcon body, bool planetShown,
            MapLight? light)
        {
            var frame = body.Frame(camera);
            double radiusM = body.WorldRadiusM;
            if (!(frame.RadiusPx > 0) || !(radiusM > 0))
                return;
            var bodyAt = body.WorldPosition_m;
            var centre = new Vector3(bodyAt.X, bodyAt.Y, 0);
            var shipAt = ship.WorldPosition_m;
            var shipScreen = camera.ViewCoordinateV2_m(shipAt);
            var shipOrtho = frame.ToScreen(InFrame(camera, new Vector3(shipAt.X, shipAt.Y, 0) - centre, radiusM));
            double zoomPpm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel);
            double shipPpm = zoomPpm * camera.PerspectiveScale(shipAt);
            double fade = frame.RadiusPx < PlanetaryTraffic.FullBodyRadiusPx ? PlanetaryTraffic.Visibility(frame.RadiusPx) : 1;
            double shipShare = ship.FerryShipShare;
            bool atmosphere = body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm;
            double rocketPx = RocketPx(frame.RadiusPx);
            // Watched from far out the camera comes in to the planet zoom; nearer, it keeps the player's zoom (judged by the planet's
            // size at the camera's point: tilted in perspective the planet's own drawn radius may be far smaller).
            double followZoom = radiusM * zoomPpm < TrafficFollowController.FollowBodyRadiusPx ? FollowZoom(radiusM) : 0;
            foreach (var f in ship.Ferries)
            {
                var (at, ppm, v) = FerryOnScreen(camera, frame, centre, radiusM, f.AtM, f.Pose.ShipWeight, shipScreen, shipOrtho, shipPpm);
                double lengthPx = f.Route.LengthM * ppm;
                var (ox, oy) = camera.ScreenToPlane((at.X - shipScreen.X) / zoomPpm, (at.Y - shipScreen.Y) / zoomPpm);
                _vehicles.Add(new TrafficVehicle(new TrafficVehicleKey(TrafficVehicleKind.Shuttle, shipId, -1, f.Index), shipId,
                    new Vector3(ox, oy, 0), f.Phase, f.Pose.Stage == FerryStage.Landed, planetShown || shipShare > 0, view.PartnerId,
                    view.PartnerPositionId, followZoom));

                double own = (1 - shipShare) * f.Pose.Alpha;
                if (!planetShown || own <= 0)
                    continue;
                double model = FerryModelShare(lengthPx);
                double px = rocketPx + (Math.Max(rocketPx, lengthPx) - rocketPx) * model;
                if (!OnScreen(at, camera, 6 * px + 0.1 * Math.Min(frame.RadiusPx, 1e5)))
                    continue;
                bool hidden = PlanetaryTraffic.Hidden(v);
                double air = atmosphere ? Math.Exp(-Math.Max(0, f.Pose.AltitudeM) / (AirScaleShare * radiusM)) : 0;
                var pad = InFrame(camera, ship.FerryToWorld(f.Route.Pad) - centre, radiusM);
                MapSoundScene.Shared.Report(new MapSoundEmitter(MapSoundKind.Launch, Key(shipId, 0, f.Index, 2), at.X, at.Y, frame.RadiusPx)
                {
                    Visibility = own * Math.Max(fade, model),
                    Hidden = hidden,
                    Thrust = f.Pose.Thrust,
                    Air = air,
                    Igniting = f.Pose.Stage == FerryStage.OnPad && f.Pose.Thrust > 0,
                });
                DrawPadCloud(frame, pad, f, atmosphere, px, own * fade);
                if (hidden)
                    continue;
                if (f.Pose.Stage == FerryStage.Ascent)
                    DrawContrail(camera, frame, ship, f, centre, radiusM, shipScreen, shipOrtho, shipPpm, atmosphere, px, own * fade);
                var h = ScreenDir(frame, v, InFrame(camera, f.Heading, 1));
                DrawPlume(at, h, f.Pose.Thrust, air, px, own * Math.Max(fade, model), wall + f.Index * 0.53);
                if (model < 1)
                    DrawRocketBody(at, h, px, own * fade * (1 - model));
                if (model > 0)
                    DrawFerryModel(camera, f, at, ppm, (float)(own * model), light);
                LastDrawn++;
            }
        }

        static (double X, double Y, double Z) ToVector(Vector3 v) => (v.X, v.Y, v.Z);

        /// <summary>
        /// Where to put the camera's point, map-plane metres from a ship, to have a point <paramref name="fromShipM"/> from it (world,
        /// its height out of the map included) in the middle of an orthographic screen: its screen offset, back onto the plane. The
        /// same as <see cref="AddFerries"/> gives a ferry's vehicle in an orthographic view (<see cref="Camera.FerryRide"/>).
        /// </summary>
        public static Vector3 FerryPlaneOffset(Camera camera, Vector3 fromShipM)
        {
            var (sx, sy) = camera.PlaneToScreen(fromShipM.X, fromShipM.Y);
            var (x, y) = camera.ScreenToPlane(sx, sy - fromShipM.Z * Math.Sin(camera.TiltRad));
            return new Vector3(x, y, 0);
        }

        /// <summary>
        /// Stitched shuttle flight 1223: moves the followed ferry <paramref name="key"/>'s vehicle on to where <paramref name="ship"/>
        /// flies it now (<see cref="ShipIcon.FlyFerries"/>, before this frame's <see cref="Update"/>), so the camera follow rides it
        /// without a frame's lag (kilometres at its speed). Leaves the list alone when it is not there.
        /// </summary>
        public void RefreshFerry(TrafficVehicleKey key, ShipIcon ship, Camera camera)
        {
            for (int k = 0; k < _vehicles.Count; k++)
            {
                if (_vehicles[k].Key != key)
                    continue;
                var shipAt = ship.WorldPosition_m;
                foreach (var f in ship.Ferries)
                {
                    if (f.Index != key.Index)
                        continue;
                    _vehicles[k] = _vehicles[k] with
                    {
                        OffsetM = FerryPlaneOffset(camera, f.AtM - new Vector3(shipAt.X, shipAt.Y, 0)),
                        Progress = f.Phase,
                        Arrived = f.Pose.Stage == FerryStage.Landed,
                    };
                    return;
                }
                return;
            }
        }

        /// <summary>The air's scale height for a ferry's plume and contrail, radii (cheated well above a real 8.5 km, so the contrail
        /// shows at the planet zoom).</summary>
        public const double AirScaleShare = 0.018;

        // The ferry's own 3D model at its place on screen, world-turned (its nose and top in the world), lit by the star.
        void DrawFerryModel(Camera camera, in SpaceportFerry f, Vector2 at, double ppm, float alpha, MapLight? light)
        {
            if (_modelsUsed == _models.Count)
                _models.Add((new ShipModelRenderer(), SpaceportFerryFlight.Copy(SpaceportShuttle.Model)));
            var (renderer, mesh) = _models[_modelsUsed++];
            SpaceportFerryFlight.Orient(SpaceportShuttle.Model, mesh, ToVector(f.Heading), ToVector(f.Up), f.Route.LengthM);
            var (lx, ly) = camera.TurnByAzimuth(light?.DirectionFrom(f.AtM) ?? (0, 0));
            renderer.Build(mesh, camera.Azimuth, ppm, at.X, at.Y, camera.TiltRad, lx, ly, (200, 200, 200), (200, 200, 200), alpha);
        }

        void DrawPadCloud(PlanetFrame frame, Vector3 pad, in SpaceportFerry f, bool atmosphere, double px, double vis)
        {
            // Steam and dust boiling off the pad under the engines, spreading and thinning as the ferry climbs away (or as its landing
            // burn dies on the pad).
            double c = f.Phase < CargoShuttle.VisitorArriveShare
                ? f.Phase / CargoShuttle.VisitorArriveShare
                : (1 - f.Phase) / (1 - CargoShuttle.VisitorLeaveShare);
            double t = c / 0.22;
            double strength = f.Pose.Stage == FerryStage.Ascent ? 1 : f.Pose.Thrust;
            if (t >= 1 || strength <= 0.01 || PlanetaryTraffic.Hidden(pad * 1.0005))
                return;
            var p = frame.ToScreen(pad);
            var outward = ScreenDir(frame, pad, pad);
            double squash = Math.Clamp(Math.Abs(pad.Z) / Math.Max(1e-9, pad.Length()), 0.3, 1);
            double r = px * (0.8 + 3.2 * Math.Sqrt(t));
            var (cr, cg, cb) = atmosphere ? (0.9, 0.9, 0.88) : (0.62, 0.61, 0.6);
            double a = (atmosphere ? 0.6 : 0.4) * (1 - t) * strength * vis;
            _smoke.Glow(p.X, p.Y, r * squash, r, outward, TrafficGeometry.Colour(cr, cg, cb, a), TrafficGeometry.Colour(cr, cg, cb, 0));
            if (f.Pose.Stage == FerryStage.OnPad || c < 2 * SpaceportFerryFlight.PadShare)
            {
                double flash = strength * (1 - c / (2 * SpaceportFerryFlight.PadShare));
                _light.Glow(p.X, p.Y, px * 1.2, px * 1.2, outward, TrafficGeometry.Colour(1, 0.8, 0.45, 0.7 * flash * vis), TrafficGeometry.Colour(1, 0.5, 0.2, 0));
            }
        }

        // The climb's exhaust trail: the ferry's own path back over the last stretch of its climb, where it was then.
        void DrawContrail(Camera camera, PlanetFrame frame, ShipIcon ship, in SpaceportFerry f, Vector3 centre, double radiusM,
            Vector2 shipScreen, Vector2 shipOrtho, double shipPpm, bool atmosphere, double px, double vis)
        {
            double first = CargoShuttle.VisitorArriveShare * SpaceportFerryFlight.PadShare;
            double span = 0.3 * CargoShuttle.VisitorArriveShare * SpaceportFerryFlight.HopShare;
            bool any = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                double age = (double)k / TrailSteps;
                var s = SpaceportFerryFlight.Pose(Math.Max(first, f.Phase - span * age), f.Route);
                var (p, _, v) = FerryOnScreen(camera, frame, centre, radiusM, ship.FerryToWorld(s.At), s.ShipWeight, shipScreen, shipOrtho, shipPpm);
                _trailPoints[k] = p;
                _trailSkip[k] = PlanetaryTraffic.Hidden(v);
                double airK = atmosphere ? Math.Exp(-Math.Max(0, s.AltitudeM) / (AirScaleShare * radiusM)) : 0;
                double alpha;
                if (atmosphere)
                {
                    // Exhaust condensing in the air: thick and white low down, gone where the air is gone; spreading with age.
                    alpha = 0.5 * Math.Pow(airK, 0.6) * (1 - age) * s.Thrust;
                    _trailWidths[k] = px * (0.3 + 1.6 * age) * (0.6 + 0.4 * airK);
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

        // The plume behind a ferry L px long at `at`, nose along screen direction h: narrow and fierce low in the air, ballooning wide
        // and pale as the air thins (a vacuum plume).
        void DrawPlume(Vector2 at, Vector2 h, double thrust, double air, double L, double vis, double wall)
        {
            if (thrust <= 0.01 || L < 0.5)
                return;
            var back = new Vector2(-h.X, -h.Y);
            double flicker = 0.85 + 0.15 * Math.Sin(wall * 53) * Math.Sin(wall * 29 + 0.7);
            double t = thrust * flicker, thin = 1 - air;
            double tx = at.X + back.X * 0.5 * L, ty = at.Y + back.Y * 0.5 * L;
            double length = L * (1.1 + 2.2 * t) * (1 + 0.7 * thin);
            double width = L * (0.18 + 0.12 * t) * (1 + 2.2 * thin);
            // Outer: orange in air, pale blue-violet in vacuum.
            double r = 1 - 0.35 * thin, g = 0.55 + 0.2 * thin, b = 0.18 + 0.8 * thin;
            _light.Plume(tx, ty, back, length, width, TrafficGeometry.Colour(r, g, b, (0.55 - 0.15 * thin) * t * vis), TrafficGeometry.Colour(r, g * 0.7, b, 0));
            // Core: white-hot, short.
            _light.Plume(tx, ty, back, length * 0.45, L * 0.13, TrafficGeometry.Colour(1, 0.97, 0.85, 0.95 * t * vis), TrafficGeometry.Colour(1, 0.8, 0.5, 0));
            // Shock diamonds while the air still squeezes the exhaust.
            if (air > 0.35)
            {
                double d = (air - 0.35) / 0.65 * t;
                for (int k = 1; k <= 3; k++)
                {
                    double s = 0.12 * k * length;
                    _light.Glow(tx + back.X * s, ty + back.Y * s, L * 0.09, L * 0.07, back,
                        TrafficGeometry.Colour(1, 0.95, 0.8, 0.7 * d * vis), TrafficGeometry.Colour(1, 0.7, 0.4, 0));
                }
            }
            _light.Glow(tx, ty, L * 0.35, L * 0.35, back, TrafficGeometry.Colour(1, 0.9, 0.7, 0.6 * t * vis), TrafficGeometry.Colour(1, 0.6, 0.3, 0));
        }

        // The planet zoom's ferry: a white stack L px long with a dark nose and the Spaceport ferry's blue fins.
        void DrawRocketBody(Vector2 at, Vector2 h, double L, double vis)
        {
            if (L < 0.5 || vis <= 0)
                return;
            var n = new Vector2(-h.Y, h.X);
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
