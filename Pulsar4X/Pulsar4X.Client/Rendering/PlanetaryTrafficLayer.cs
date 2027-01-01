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
        /// The vehicle the camera looks at now (null: none), set by the map each frame before <see cref="Update"/>. It is drawn whole in
        /// the middle of the screen the whole trip: never faded out on the pad, nor left out as behind its planet.
        /// </summary>
        public TrafficVehicleKey? Followed { get; set; }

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
            _drawnModels = 0;
            BoostersDropped = 0;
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
                        bool pinned = camera.IsPinnedToEntity && camera.PinnedEntityGuid == stream.ColonyId && !camera.HasFocus;
                        var body = Planet(stream.PlanetId, bodyIcons, culled, camera, pinned || FollowsPodOf(shipId, k));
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

        bool FollowsPodOf(int shipId, int stream)
            => Followed is { Kind: TrafficVehicleKind.DropPod } f && f.ShipId == shipId && f.Group == stream;

        /// <summary>A planet view frame point (radii, on a planet of <paramref name="radiusM"/>) from the planet's centre in the world,
        /// metres; the inverse of <see cref="InFrame"/>.</summary>
        public static Vector3 FromFrame(Camera camera, Vector3 v, double radiusM)
        {
            var (x, y, z) = MapFrames.ViewToWorld(v.X, v.Y, v.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
            return new Vector3(x, y, z) * radiusM;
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
                    FromFrame(camera, state.At, body.WorldRadiusM), fall, state.Phase == DescentPhase.Touchdown, shown,
                    stream.ColonyId, stream.PlanetId, zoom));
            }
        }

        public void Draw(IntPtr renderer)
        {
            _smoke.Draw(renderer, SDL.BlendMode.Blend);
            for (int i = 0; i < _drawnModels; i++)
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
            // Looking at a pod the planet is drawn from its own depth and the ship is not: where the ship is, not where it is drawn.
            if (camera.HasFocus)
                return InFrame(camera, Flat(ship.WorldPosition_m) - Flat(body.WorldPosition_m), body.WorldRadiusM);
            var screen = camera.ViewCoordinateV2_m(ship.WorldPosition_m);
            double depth = camera.ViewDepth(ship.WorldPosition_m) - camera.ViewDepth(body.WorldPosition_m);
            return frame.FromScreen(screen.X, screen.Y, depth, body.WorldRadiusM);
        }

        static Vector3 Flat(Vector3 v) => new(v.X, v.Y, 0);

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
            double vis = PlanetaryTraffic.DropPodVisibility(frame.RadiusPx, colonyPinned || FollowsPodOf(shipId, streamIndex));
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
                bool followed = Followed == new TrafficVehicleKey(TrafficVehicleKind.DropPod, shipId, streamIndex, i);
                bool hidden = !followed && PlanetaryTraffic.Hidden(state.At);
                if (followed && camera.HasFocus)
                {
                    at = camera.NearFocus(Flat(body.WorldPosition_m) + FromFrame(camera, state.At, radiusM)).Screen;
                    podPx = Math.Max(podPx, DropPodCapsule.LengthM * TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel));
                }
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
            if (colony?.GetView<ColonyView>() is not { SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon } site)
                return null;
            var bodyAt = body.WorldPosition_m;
            var pad = ColonyGroundPatchCache.Shared.PadOf(colonyId, colony.GetView<ColonyLayoutView>(), site.SpaceportStyle, colony.GetView<ColonyGroundView>());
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

        // The 3D ferries, boosters and plumes drawn on their own this frame, in the order they are drawn: a renderer each, and for a
        // ferry or booster the model it shows and a turned copy of it, kept from frame to frame.
        readonly List<(ShipModelRenderer Renderer, Mesh3D? Model, Mesh3D? Mesh)> _models = new();
        int _drawnModels;

        /// <summary>Boosters falling away on their own drawn by the last <see cref="Update"/>.</summary>
        public int BoostersDropped { get; private set; }

        /// <summary>A world offset (metres, from the planet's centre) in the planet view frame (radii; <see cref="PlanetFrame"/>).</summary>
        public static Vector3 InFrame(Camera camera, Vector3 offsetM, double radiusM)
        {
            var (x, y, z) = MapFrames.WorldToView(offsetM.X, offsetM.Y, offsetM.Z, camera.TiltRad, camera.Azimuth, camera.Roll);
            return radiusM > 0 ? new Vector3(x, y, z) * (1.0 / radiusM) : Vector3.Zero;
        }

        /// <summary>
        /// Where a Spaceport ferry (or its booster, or its trail) at <paramref name="atM"/> (world, on the map's plane) is drawn, between
        /// two drawings: its planet's (<paramref name="frame"/>, orthographic about the planet's centre <paramref name="centreM"/> of
        /// radius <paramref name="radiusM"/>) and the ship's (<paramref name="shipAtM"/>, drawn at <paramref name="shipScreen"/> with
        /// <paramref name="shipPpm"/> pixels per metre). The two agree in an orthographic view (any untilted map); at a colony the planet's
    /// side is seen from the eye over its ground (<see cref="PlanetFrame.Eye"/>, its size there by <see cref="PlanetFrame.ScaleAt"/>).
        /// Tilted with perspective, a zoomed-in ship is drawn thousands of times bigger than the planet beyond it, so what flies between
        /// takes the size its distance gives it: the ship's within <see cref="ShipSpaceM"/> of the ship (or right at what the camera
        /// looks at), less and less farther off (<see cref="NearScale"/>), never under the planet's. Its place follows from the same
        /// size, so it leaves the pad on the planet and docks at the ship as drawn.
        /// </summary>
        public static (Vector2 Screen, double Ppm, Vector3 InFrame) FerryOnScreen(Camera camera, PlanetFrame frame, Vector3 centreM,
            double radiusM, Vector3 atM, Vector3 shipAtM, Vector2 shipScreen, double shipPpm)
        {
            var v = InFrame(camera, atM - centreM, radiusM);
            var p = frame.ToScreen(v);
            // On a colony's ground in perspective, the size its distance from the eye gives it.
            double planetPpm = radiusM > 0 ? frame.RadiusPx / radiusM * frame.ScaleAt(v) : 0;
            if (shipPpm <= planetPpm)
                return (p, planetPpm, v);
            var q = InFrame(camera, atM - shipAtM, 1) * shipPpm;
            double beyond = (atM - shipAtM).Length() - ShipSpaceM;
            if (camera.HasFocus)
                beyond = Math.Min(beyond, (atM - camera.FocusM).Length());
            double ppm = Math.Max(planetPpm, shipPpm * NearScale(beyond, camera.EyeDistance_m()));
            double w = (ppm - planetPpm) / (shipPpm - planetPpm);
            return (new Vector2(p.X + w * (shipScreen.X + q.X - p.X), p.Y + w * (shipScreen.Y - q.Y - p.Y)), ppm, v);
        }

        /// <summary>From a ship, how far a ferry is drawn at the ship's own size, metres: past the gate, where the ship's model takes it
        /// over (<see cref="SpaceportFerryFlight.GateLengths"/>).</summary>
        public const double ShipSpaceM = 1.5 * SpaceportFerryFlight.GateLengths * SpaceportShuttle.LengthM;

        /// <summary>The size of a thing <paramref name="beyondM"/> metres past what an eye <paramref name="eyeM"/> away looks at, over its
        /// size there: falling with distance, never over 1.</summary>
        public static double NearScale(double beyondM, double eyeM) => eyeM > 0 ? eyeM / (eyeM + Math.Max(0, beyondM)) : 1;

        // A colony Spaceport's ferries for one ship's transfer (ShipIcon.Ferries): the follow's vehicles, and, for all of the climb and
        // the way down and at the share the ship's own model leaves at the ship (ShipIcon.FerryShipShare), the planet zoom's rocket, its plume, contrail and pad cloud, or the ferry's own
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
            var centre = Flat(bodyAt);
            var shipAt = Flat(ship.WorldPosition_m);
            var shipScreen = camera.ViewCoordinateV2_m(shipAt);
            double zoomPpm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel);
            double shipPpm = zoomPpm * camera.PerspectiveScale(shipAt);
            double fade = frame.RadiusPx < PlanetaryTraffic.FullBodyRadiusPx ? PlanetaryTraffic.Visibility(frame.RadiusPx) : 1;
            bool shipShown = ship.FerryShipShare > 0;
            bool atmosphere = body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm;
            double rocketPx = RocketPx(frame.RadiusPx);
            foreach (var f in ship.Ferries)
            {
                var key = new TrafficVehicleKey(TrafficVehicleKind.Shuttle, shipId, -1, f.Index);
                bool followed = Followed == key && camera.HasFocus;
                double shipShare = f.Pose.ShipWeight < 1 ? 0 : ship.FerryShipShare;
                var (at, ppm, v) = FerryOnScreen(camera, frame, centre, radiusM, f.AtM, shipAt, shipScreen, shipPpm);
                double lengthPx = f.Route.LengthM * ppm;
                _vehicles.Add(new TrafficVehicle(key, shipId, f.AtM - shipAt, f.Phase, f.Pose.Stage == FerryStage.Landed,
                    planetShown || shipShown || followed, view.PartnerId, view.PartnerPositionId,
                    TrafficFollowController.FerryZoom(f.Route.LengthM, camera.ZoomLevel))
                {
                    ShipInView = TrafficFollowController.ShipInViewZoom((f.AtM - shipAt).Length() + ship.HullLengthM / 2, f.Route.LengthM, camera.ViewPortSize.Y),
                });

                // What flies behind the planet fades out past its edge; the followed one is always seen.
                double seen = followed ? 1 : PlanetaryTraffic.Seen(v);
                double own = (1 - shipShare) * (followed ? 1 : f.Pose.Alpha);
                if (!planetShown && !shipShown && !followed || own <= 0)
                    continue;
                double model = FerryModelShare(lengthPx);
                double px = rocketPx + (Math.Max(rocketPx, lengthPx) - rocketPx) * model;
                if (f.Pose.Booster is { Attached: false } dropped)
                    DrawDropped(camera, f, dropped, ship, frame, centre, radiusM, shipAt, shipScreen, shipPpm, at, ppm, atmosphere, rocketPx,
                        own, fade, wall + f.Index * 0.53, light, followed);
                if (!OnScreen(at, camera, 6 * px + 0.1 * Math.Min(frame.RadiusPx, 1e5)))
                    continue;
                bool hidden = seen <= 0;
                double air = AirAt(f.Pose.AltitudeM, atmosphere, radiusM);
                var pad = InFrame(camera, ship.FerryToWorld(f.Route.Pad) - centre, radiusM);
                MapSoundScene.Shared.Report(new MapSoundEmitter(MapSoundKind.Launch, Key(shipId, 0, f.Index, 2), at.X, at.Y, frame.RadiusPx)
                {
                    Visibility = own * Math.Max(fade, model),
                    Hidden = hidden,
                    Thrust = Math.Max(f.Pose.Thrust, f.Pose.Booster?.Thrust ?? 0),
                    Air = air,
                    Igniting = f.Pose.Stage == FerryStage.OnPad && f.Pose.Thrust > 0,
                });
                // The pad is on the ground, drawn at the ground's size.
                double padPx = px * Math.Min(1, frame.RadiusPx * frame.ScaleAt(pad) / radiusM / ppm);
                DrawPadCloud(frame, pad, f, atmosphere, padPx, own * fade);
                if (f.Pose.Stage == FerryStage.Ascent)
                    DrawContrail(camera, frame, ship, f, centre, radiusM, shipAt, shipScreen, shipPpm, atmosphere, px / ppm, own * fade, followed);
                if (hidden)
                    continue;
                own *= seen;
                var h = ScreenDir(frame, v, InFrame(camera, f.Heading, 1));
                // On its booster, the stack burns at the booster's tail.
                bool stacked = f.Pose.Booster is { Attached: true };
                double tail = stacked ? SpaceportFerryFlight.BoosterOffset + SpaceportShuttle.BoosterLengths / 2 : 0.5;
                double toGround = f.Pose.AltitudeM / f.Route.LengthM - tail, burning = wall + f.Index * 0.53;
                var under = Behind(camera, at, f.Heading, h, SpaceportFerryFlight.BoosterOffset, lengthPx, px);
                if (model < 1)
                {
                    DrawPlume(Behind(camera, at, f.Heading, h, tail, lengthPx, px), h, f.Pose.Thrust, air, px, own * fade * (1 - model), burning, toGround,
                        Foreshortened(camera, f.Heading));
                    if (stacked)
                        DrawBoosterBody(under, h, px, own * fade * (1 - model), f.Route.Style);
                    DrawRocketBody(at, h, px, own * fade * (1 - model), f.Route.Style);
                }
                if (model > 0)
                {
                    // Far to near: with its nose toward the viewer the plume is the farthest of it.
                    float solid = (float)(own * model);
                    bool noseOn = InFrame(camera, f.Heading, 1).Z > 0;
                    for (int k = 0; k < 3; k++)
                        switch (noseOn ? k : 2 - k)
                        {
                            case 0:
                                AddPlumeModel(camera, f.Heading, tail, stacked ? BoosterNozzles : FerryNozzles, f.Pose.Thrust, air, toGround, f.Route.LengthM,
                                    at, ppm, solid, burning);
                                break;
                            case 1 when stacked:
                                AddModel(camera, SpaceportShuttle.BoosterFor(f.Route.Style), f.AtM, f.Heading, f.Up, f.Route.LengthM, under, ppm, solid, light);
                                break;
                            case 2:
                                AddModel(camera, SpaceportShuttle.ModelFor(f.Route.Style), f.AtM, f.Heading, f.Up, f.Route.LengthM, at, ppm, solid, light);
                                break;
                        }
                }
                if (f.Pose.Heat > 0.02 && f.Pose.Stage == FerryStage.Descent)
                {
                    DrawReentryWake(camera, frame, ship, f, centre, radiusM, shipAt, shipScreen, shipPpm, px / ppm, own * fade, followed);
                    // The sheath: its own 3D glow round the belly once the ferry is drawn as its model, and a glow on the windward side
                    // of the planet zoom's rocket while it is small.
                    if (model > 0)
                        AddModel(camera, ShuttleReentryPlasma.CachedSheath(f.Route.Style, f.Pose.Heat), f.AtM, f.Heading, f.Up, f.Route.LengthM, at, ppm,
                            (float)(own * model), light);
                    if (model < 1)
                    {
                        var belly = ScreenDir(frame, v, InFrame(camera, Neg3(f.Up), 1));
                        ShuttleReentryPlasma.Glow(_light, at.X + belly.X * 0.35 * px, at.Y + belly.Y * 0.35 * px, px,
                            ShuttleReentryPlasma.Flicker(f.Pose.Heat, burning), h, own * fade * (1 - model));
                    }
                }
                LastDrawn++;
            }
        }

        static Vector3 Neg3(Vector3 v) => new(-v.X, -v.Y, -v.Z);

        // The fiery wake behind a ferry coming down through air: hot white-yellow at the ferry, orange, dying to dark red, laid along
        // where it has flown (as the drop pods' reentry trail).
        void DrawReentryWake(Camera camera, PlanetFrame frame, ShipIcon ship, in SpaceportFerry f, Vector3 centre, double radiusM,
            Vector3 shipAt, Vector2 shipScreen, double shipPpm, double drawnM, double vis, bool followed)
        {
            double span = 0.07 * (1 - CargoShuttle.VisitorLeaveShare) * SpaceportFerryFlight.HopShare;
            double earliest = CargoShuttle.VisitorLeaveShare + (1 - CargoShuttle.VisitorLeaveShare) * SpaceportFerryFlight.ApproachShare;
            bool any = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                double age = (double)k / TrailSteps;
                var s = SpaceportFerryFlight.Pose(Math.Max(earliest, f.Phase - span * (followed ? age * age * age : age)), f.Phase, f.Route);
                var trailAt = ship.FerryToWorld(s.At);
                var (p, ppm, v) = FerryOnScreen(camera, frame, centre, radiusM, trailAt, shipAt, shipScreen, shipPpm);
                double px = drawnM * ppm;
                double seen = followed ? 1 : PlanetaryTraffic.Seen(v);
                _trailPoints[k] = p;
                _trailSkip[k] = seen <= 0;
                double heat = (s.Stage == FerryStage.Descent ? s.Heat : 0) * (1 - age);
                any |= heat > 0.02;
                (_trailWidths[k], _trailColours[k]) = ShuttleReentryPlasma.Wake(age, px, f.Pose.Heat, heat * seen * vis);
            }
            if (any)
                _light.Ribbon(_trailPoints, _trailWidths, _trailColours, _trailSkip);
        }


        // How thick the air is for a plume or a contrail at a height, 0..1.
        static double AirAt(double altitudeM, bool atmosphere, double radiusM)
            => atmosphere ? Math.Exp(-Math.Max(0, altitudeM) / (AirScaleShare * radiusM)) : 0;

        // The point `lengths` ferry lengths behind a vehicle drawn at `at`: along its nose as the 3D model is seen (foreshortened,
        // lengthPx to the ferry's length), and for what the planet zoom's rocket is drawn bigger than that (px), along its screen heading h.
        static Vector2 Behind(Camera camera, Vector2 at, Vector3 heading, Vector2 h, double lengths, double lengthPx, double px)
        {
            var seen = InFrame(camera, heading, 1);
            double cheat = Math.Max(0, px - lengthPx);
            return new Vector2(at.X - lengths * (seen.X * lengthPx + h.X * cheat), at.Y - lengths * (-seen.Y * lengthPx + h.Y * cheat));
        }

        /// <summary>How far a dropped booster is from its ferry, ferry lengths, when it starts to be drawn at its own depth instead of the
        /// ferry's, and when it wholly is.</summary>
        const double BesideLengths = 40, ApartLengths = 400;

        /// <summary>
        /// Where a dropped booster at <paramref name="atM"/> is drawn, given where it would be on its own (<paramref name="alone"/>,
        /// <see cref="FerryOnScreen"/>) and how its ferry is (at <paramref name="ferryM"/>, drawn at <paramref name="ferryScreen"/> with
        /// <paramref name="ferryPpm"/>): right by the ferry to the ferry's own scale, so it lets go without a jump, then by degrees on its own.
        /// </summary>
        public static (Vector2 Screen, double Ppm) BesideFerry(Camera camera, Vector3 atM, (Vector2 Screen, double Ppm) alone, Vector3 ferryM,
            Vector2 ferryScreen, double ferryPpm, double lengthM)
        {
            var apart = atM - ferryM;
            double w = PlanetaryTraffic.Smooth((apart.Length() / lengthM - BesideLengths) / (ApartLengths - BesideLengths));
            var off = InFrame(camera, apart, 1) * ferryPpm;
            double x = ferryScreen.X + off.X, y = ferryScreen.Y - off.Y;
            return (new Vector2(x + w * (alone.Screen.X - x), y + w * (alone.Screen.Y - y)), ferryPpm + w * (alone.Ppm - ferryPpm));
        }

        // A ferry's booster on its own: falling back to the planet with its plume dying, or flying back to its tower.
        void DrawDropped(Camera camera, in SpaceportFerry f, in FerryBooster booster, ShipIcon ship, PlanetFrame frame, Vector3 centre, double radiusM,
            Vector3 shipAt, Vector2 shipScreen, double shipPpm, Vector2 ferryScreen, double ferryPpm, bool atmosphere, double rocketPx, double own,
            double fade, double wall, MapLight? light, bool followed)
        {
            var atM = ship.FerryToWorld(booster.At);
            var origin = ship.FerryToWorld((0, 0, 0));
            var heading = ship.FerryToWorld(booster.Heading) - origin;
            var (alone, alonePpm, v) = FerryOnScreen(camera, frame, centre, radiusM, atM, shipAt, shipScreen, shipPpm);
            var (at, ppm) = BesideFerry(camera, atM, (alone, alonePpm), f.AtM, ferryScreen, ferryPpm, f.Route.LengthM);
            double seen = followed ? 1 : PlanetaryTraffic.Seen(v);
            if (seen <= 0)
                return;
            double lengthPx = f.Route.LengthM * ppm;
            double model = FerryModelShare(lengthPx);
            double px = rocketPx + (Math.Max(rocketPx, lengthPx) - rocketPx) * model;
            var h = ScreenDir(frame, v, InFrame(camera, heading, 1));
            // The planet zoom's rocket is drawn bigger than it is: the booster starts as far behind it as it was drawn under it.
            double cheat = SpaceportFerryFlight.BoosterOffset * Math.Max(0, px - lengthPx);
            at = new Vector2(at.X - h.X * cheat, at.Y - h.Y * cheat);
            if (!OnScreen(at, camera, 6 * px))
                return;
            double vis = own * seen * booster.Alpha;
            double altitude = (atM - centre).Length() - radiusM, air = AirAt(altitude, atmosphere, radiusM);
            const double tail = SpaceportShuttle.BoosterLengths / 2;
            double toGround = altitude / f.Route.LengthM - tail;
            if (model < 1)
            {
                DrawPlume(Behind(camera, at, heading, h, tail, lengthPx, px), h, booster.Thrust, air, px, vis * fade * (1 - model), wall, toGround,
                    Foreshortened(camera, heading));
                DrawBoosterBody(at, h, px, vis * fade * (1 - model), f.Route.Style);
            }
            if (model > 0)
            {
                float solid = (float)(vis * model);
                bool noseOn = InFrame(camera, heading, 1).Z > 0;
                if (noseOn)
                    AddPlumeModel(camera, heading, tail, BoosterNozzles, booster.Thrust, air, toGround, f.Route.LengthM, at, ppm, solid, wall);
                AddModel(camera, SpaceportShuttle.BoosterFor(f.Route.Style), atM, heading, ship.FerryToWorld(booster.Up) - origin, f.Route.LengthM, at, ppm,
                    solid, light);
                if (!noseOn)
                    AddPlumeModel(camera, heading, tail, BoosterNozzles, booster.Thrust, air, toGround, f.Route.LengthM, at, ppm, solid, wall);
            }
            BoostersDropped++;
        }

        // How long a thing pointing along heading looks, as a share of its length.
        static double Foreshortened(Camera camera, Vector3 heading)
        {
            var seen = InFrame(camera, heading, 1);
            return Math.Sqrt(seen.X * seen.X + seen.Y * seen.Y);
        }

        static (double X, double Y, double Z) ToVector(Vector3 v) => (v.X, v.Y, v.Z);

        /// <summary>
        /// Stitched shuttle flight 1223: moves the followed ferry <paramref name="key"/>'s vehicle on to where <paramref name="ship"/>
        /// flies it now (<see cref="ShipIcon.FlyFerries"/>, before this frame's <see cref="Update"/>), so the camera follow rides it
        /// without a frame's lag (kilometres at its speed). Leaves the list alone when it is not there.
        /// </summary>
        public void RefreshFerry(TrafficVehicleKey key, ShipIcon ship)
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
                        OffsetM = f.AtM - Flat(shipAt),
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

        // A ferry's or a booster's 3D model at its place on screen, world-turned (its nose and top in the world), lit by the star.
        void AddModel(Camera camera, Mesh3D model, Vector3 atM, Vector3 heading, Vector3 up, double lengthM, Vector2 at, double ppm, float alpha,
            MapLight? light)
        {
            if (_drawnModels == _models.Count)
                _models.Add((new ShipModelRenderer(), null, null));
            var (renderer, kept, mesh) = _models[_drawnModels];
            if (kept != model || mesh == null)
                _models[_drawnModels] = (renderer, model, mesh = SpaceportFerryFlight.Copy(model));
            _drawnModels++;
            SpaceportFerryFlight.Orient(model, mesh, ToVector(heading), ToVector(up), lengthM);
            var (lx, ly) = camera.TurnByAzimuth(light?.DirectionFrom(atM) ?? (0, 0));
            renderer.Build(mesh, camera.Azimuth, ppm, at.X, at.Y, camera.TiltRad, lx, ly, (200, 200, 200), (200, 200, 200), alpha, roll: camera.Roll);
        }

        /// <summary>How wide a ferry's and a booster's engines are together, from the middle, ferry lengths: what their plumes start as.</summary>
        const double FerryNozzles = 0.06, BoosterNozzles = 0.085;

        // The 3D plume of a vehicle drawn at `at`, out of its nozzles `tail` ferry lengths behind that and straight astern: a solid of
        // revolution to the model's own scale, the orange flame of thick air passing over into a vacuum's wide pale veil as the air
        // thins; no longer than the way down to the ground. Nothing with the engines off.
        void AddPlumeModel(Camera camera, Vector3 heading, double tail, double nozzles, double thrust, double air, double toGround, double lengthM,
            Vector2 at, double ppm, float alpha, double wall)
        {
            if (thrust <= 0.01)
                return;
            double burn = Math.Sqrt(thrust), radius = nozzles * lengthM;
            var from = heading * (-tail * lengthM);
            foreach (bool vacuum in new[] { true, false })
            {
                double glow = thrust * (vacuum ? 1 - air : air);
                if (glow <= 0.01)
                    continue;
                double reach = Math.Min((vacuum ? 26 : 17) * nozzles * burn, Math.Max(0.35, toGround)) * lengthM;
                var b = new ModelMeshBuilder();
                if (vacuum)
                    EnginePlume.AddVacuum(b, from.X, from.Y, from.Z, -heading.X, -heading.Y, -heading.Z, radius, reach);
                else
                    EnginePlume.Add(b, from.X, from.Y, from.Z, -heading.X, -heading.Y, -heading.Z, radius, reach * (1 + 0.06 * Math.Sin(wall * 47)));
                if (_drawnModels == _models.Count)
                    _models.Add((new ShipModelRenderer(), null, null));
                _models[_drawnModels++].Renderer.Build(b.ToMesh(), camera.Azimuth, ppm, at.X, at.Y, camera.TiltRad, 0, 0, (200, 200, 200), (200, 200, 200),
                    alpha, plumeGlow: (float)glow, plumeTimeSeconds: wall, propellant: EnginePlume.Propellant.Methalox, roll: camera.Roll);
            }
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

        // The climb's exhaust trail: the ferry's own path back over the last stretch of its climb, where it was then. drawnM is how long the
        // ferry is drawn, metres where it is (more than it is, for the planet zoom's rocket).
        void DrawContrail(Camera camera, PlanetFrame frame, ShipIcon ship, in SpaceportFerry f, Vector3 centre, double radiusM,
            Vector3 shipAt, Vector2 shipScreen, double shipPpm, bool atmosphere, double drawnM, double vis, bool followed)
        {
            double first = CargoShuttle.VisitorArriveShare * SpaceportFerryFlight.PadShare;
            double span = 0.3 * CargoShuttle.VisitorArriveShare * SpaceportFerryFlight.HopShare;
            bool any = false;
            for (int k = 0; k <= TrailSteps; k++)
            {
                double age = (double)k / TrailSteps;
                // Followed, the camera is right behind the ferry: the near end of the trail needs the points.
                var s = SpaceportFerryFlight.Pose(Math.Max(first, f.Phase - span * (followed ? age * age * age : age)), f.Phase, f.Route);
                var trailAt = ship.FerryToWorld(s.At);
                var (p, ppm, v) = FerryOnScreen(camera, frame, centre, radiusM, trailAt, shipAt, shipScreen, shipPpm);
                double px = drawnM * ppm;
                double seen = followed ? 1 : PlanetaryTraffic.Seen(v);
                _trailPoints[k] = p;
                _trailSkip[k] = seen <= 0;
                double airK = AirAt(s.AltitudeM, atmosphere, radiusM);
                double alpha;
                if (atmosphere)
                {
                    // Exhaust condensing in the air: thick and white low down, gone where the air is gone; spreading with age.
                    alpha = 0.5 * Math.Pow(airK, 0.6) * (1 - age) * s.Thrust * seen;
                    _trailWidths[k] = px * (0.3 + 1.6 * age) * (0.6 + 0.4 * airK);
                    _trailColours[k] = TrafficGeometry.Colour(0.93, 0.93, 0.95, alpha * vis);
                }
                else
                {
                    alpha = 0.22 * (1 - age) * s.Thrust * seen;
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

        // The planet zoom's plume of a ferry L px long out of its tail at `tail`, nose along screen direction h: narrow and fierce low in the
        // air, wider and paler as the air thins (a vacuum plume). No longer than the way down to the ground, toGround ferry lengths, and
        // shorter the more it points along the view (`seen` of its length shows).
        void DrawPlume(Vector2 tail, Vector2 h, double thrust, double air, double L, double vis, double wall, double toGround, double seen)
        {
            if (thrust <= 0.01 || L < 0.5)
                return;
            var back = new Vector2(-h.X, -h.Y);
            double flicker = 0.85 + 0.15 * Math.Sin(wall * 53) * Math.Sin(wall * 29 + 0.7);
            double t = thrust * flicker, thin = 1 - air;
            double tx = tail.X, ty = tail.Y;
            double length = L * Math.Min((1.1 + 2.2 * t) * (1 + 0.7 * thin), Math.Max(0.35, toGround)) * Math.Max(0.15, seen);
            double width = L * (0.1 + 0.05 * t) * (1 + thin);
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

        // The planet zoom's ferry: the 3D model's shape in little, L px long, a white body with a dark nose and its blue-tipped delta
        // wings (a tower's: a steel cylinder with stub flaps), so the upper stage is the same ferry at every size.
        void DrawRocketBody(Vector2 at, Vector2 h, double L, double vis, SpaceportStyle style)
        {
            if (L < 0.5 || vis <= 0)
                return;
            var n = new Vector2(-h.Y, h.X);
            if (style == SpaceportStyle.CatchTower)
            {
                var steel = TrafficGeometry.Colour(0.74, 0.76, 0.79, vis);
                var tiles = TrafficGeometry.Colour(0.24, 0.25, 0.27, vis);
                Quad(at, h, n, L, (0.3, 0.14), (0.18, 0.18), tiles);
                Quad(at, h, n, L, (-0.24, 0.13), (-0.48, 0.21), tiles);
                Quad(at, h, n, L, (0.3, 0.085), (-0.5, 0.085), steel);
                Quad(at, h, n, L, (0.5, 0.01), (0.3, 0.085), steel);
                return;
            }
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
                f[0] = P(at, h, n, L, 0.14, side * 0.09);
                f[1] = P(at, h, n, L, -0.44, side * 0.44);
                f[2] = P(at, h, n, L, -0.44, side * 0.09);
                _solid.Convex(f, fin);
            }
        }

        // The planet zoom's booster, for a ferry L px long: a white tank with a dark open top and blue fins (a tower's: steel, its fins dark).
        void DrawBoosterBody(Vector2 at, Vector2 h, double L, double vis, SpaceportStyle style)
        {
            if (L < 0.5 || vis <= 0)
                return;
            var n = new Vector2(-h.Y, h.X);
            const double half = SpaceportShuttle.BoosterLengths / 2;
            if (style == SpaceportStyle.CatchTower)
            {
                var dark = TrafficGeometry.Colour(0.36, 0.35, 0.36, vis);
                Quad(at, h, n, L, (0.58, 0.17), (0.5, 0.17), dark);
                Quad(at, h, n, L, (half - 0.12, 0.085), (-half, 0.09), TrafficGeometry.Colour(0.74, 0.76, 0.79, vis));
                Quad(at, h, n, L, (half, 0.085), (half - 0.12, 0.085), dark);
                return;
            }
            Quad(at, h, n, L, (half - 0.12, 0.11), (-half, 0.11), TrafficGeometry.Colour(0.86, 0.86, 0.84, vis));
            Quad(at, h, n, L, (half, 0.09), (half - 0.12, 0.11), TrafficGeometry.Colour(0.22, 0.24, 0.28, vis));
            for (int side = -1; side <= 1; side += 2)
            {
                Span<Vector2> f = _shape.AsSpan(0, 3);
                f[0] = P(at, h, n, L, -half + 0.3, side * 0.11);
                f[1] = P(at, h, n, L, -half - 0.03, side * 0.26);
                f[2] = P(at, h, n, L, -half, side * 0.11);
                _solid.Convex(f, TrafficGeometry.Colour(0.16, 0.38, 0.82, vis));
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

        // ---- Item 62 live: ship builds and hull launches ----

        // The design models asked of the game, by design id (fetched off the frame), and the last build pose made from one.
        readonly Dictionary<string, System.Threading.Tasks.Task<ShipMapModel?>> _designModels = new();
        (Mesh3D Model, int Step, Mesh3D Posed)? _posed;

        /// <summary>Builds and launches drawn by the last <see cref="UpdateBuilds"/>: 1 for a cradle, 1 for a launch.</summary>
        public int BuildsDrawn { get; private set; }

        ShipMapModel? DesignModel(IGameClient client, string designId)
        {
            if (!_designModels.TryGetValue(designId, out var task))
                _designModels[designId] = task = System.Threading.Tasks.Task.Run(() => client.GetDesignModel(designId));
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        /// <summary>
        /// Item 62 live, after <see cref="Update"/>: at the colony or station the camera is pinned to, the ship building there in its
        /// cradle (<see cref="ShipAssembly.Pose"/> at <see cref="ShipBuildScene.Build"/>'s progress, the clamps and lights of
        /// <see cref="ShipAssembly.Clamps"/>) on the shipyard lot next to the Spaceport or in a gantry beside the station, and a hull
        /// launching from the colony's pad on its boosters (<see cref="HullLaunchFlight"/>, <see cref="ShipBuildScene.LaunchPhase"/>).
        /// </summary>
        public void UpdateBuilds(IGameClient client, IClientSystem system, Camera camera, IReadOnlyDictionary<int, Icon> entityIcons,
            IReadOnlyDictionary<int, Icon> bodyIcons, MapLight? light)
        {
            BuildsDrawn = 0;
            if (!camera.IsPinnedToEntity || system.GetEntity(camera.PinnedEntityGuid) is not { } entity)
                return;
            double wall = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            var industry = entity.GetView<IndustryView>();
            if (entityIcons.TryGetValue(entity.Id, out var icon) && icon is ShipIcon station)
            {
                if (ShipBuildScene.Build(entity.Id, industry, true, wall) is { } build && DesignModel(client, build.DesignId) is { } model)
                    DrawStationCradle(camera, station, model.Fine, build.Progress, light);
                return;
            }
            if (entity.GetView<ColonyView>() is not { PlanetEntityId: { } planetId, SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon } site
                || !bodyIcons.TryGetValue(planetId, out var bodyIcon) || bodyIcon is not SysBodyIcon body)
                return;
            var frame = body.Frame(camera);
            double radiusM = body.WorldRadiusM;
            if (!(frame.RadiusPx > 0) || !(radiusM > 0))
                return;
            ShipBuildScene.Watch(entity.Id, industry, wall);
            var layout = entity.GetView<ColonyLayoutView>();
            var pad = ColonyGroundPatchCache.Shared.PadOf(entity.Id, layout, site.SpaceportStyle, entity.GetView<ColonyGroundView>());
            var yardPose = ShipBuildScene.YardPoseOf(layout, pad);
            var yard = yardPose.Anchor;
            var surface = body.SurfaceInWorld(lat, lon);
            var centre = Flat(body.WorldPosition_m);
            var ground = new GroundView(camera, frame, centre, radiusM);
            if (ShipBuildScene.Build(entity.Id, industry, false, wall) is { } job && DesignModel(client, job.DesignId) is { } built)
            {
                var (minX, maxX, half) = Extent(built.Fine);
                var at = centre + surface.OffsetM(yard.EastM, yard.NorthM, yard.UpM + half);
                double yc = Math.Cos(yardPose.ExitHeadingRad), ys = Math.Sin(yardPose.ExitHeadingRad);
                var yForward = surface.East * (float)yc + surface.North * (float)ys;
                var ySide = surface.East * (float)(-ys) + surface.North * (float)yc;
                DrawCradle(camera, ground, built.Fine, job.Progress, at, yForward, ySide, surface.Up, minX, maxX, half, light);
            }
            if (ShipBuildScene.LaunchPhase(entity.Id, wall) is { } launch)
            {
                var hull = DesignModel(client, launch.Run.DesignId)?.Fine;
                // Item 74: the pad the engine launched this hull from, mapped onto the drawn pads (Pad 0 outside the slipway first).
                if (ShipBuildScene.DrawnPadFor(layout, industry, launch.Run.PadKey) is { } assigned)
                    pad = new ColonyPadAnchor(assigned.Position.X, assigned.Position.Y, pad.UpM, ColonyPadSource.SpaceportPad);
                // Downrange is the pad's stored outward heading in the saved complex (over open country, away from town).
                double heading = ShipBuildScene.DownrangeOf(layout, pad, yard);
                DrawLaunch(camera, ground, hull, launch.Phase, centre, surface, yardPose, pad, heading,
                    body.PressureAtm > PlanetaryTraffic.AtmosphereMinAtm, radiusM, wall, light);
            }
        }

        /// <summary>A planet's ground as drawn: a world point to the screen and its pixels per metre there.</summary>
        readonly record struct GroundView(Camera Camera, PlanetFrame Frame, Vector3 CentreM, double RadiusM)
        {
            /// <summary>In place of the planet's drawing: a station's, at its own size.</summary>
            public Func<Vector3, (Vector2 Screen, double Ppm)>? Project { get; init; }

            public (Vector2 Screen, double Ppm) Of(Vector3 atM)
            {
                if (Project != null)
                    return Project(atM);
                var v = InFrame(Camera, atM - CentreM, RadiusM);
                return (Frame.ToScreen(v), Frame.RadiusPx / RadiusM * Frame.ScaleAt(v));
            }
        }

        static (double MinX, double MaxX, double Half) Extent(Mesh3D model)
        {
            float minX = float.MaxValue, maxX = float.MinValue, half = 0;
            var p = model.Points;
            for (int i = 0; i + 2 < p.Length; i += 3)
            {
                minX = Math.Min(minX, p[i]);
                maxX = Math.Max(maxX, p[i]);
                half = Math.Max(half, Math.Max(Math.Abs(p[i + 1]), Math.Abs(p[i + 2])));
            }
            return p.Length == 0 ? (0, 1, 0.5) : (minX, maxX, half);
        }

        Mesh3D Posed(Mesh3D model, double progress)
        {
            int step = (int)Math.Round(progress * 1000);
            if (_posed is not { } kept || kept.Model != model || kept.Step != step)
                _posed = kept = (model, step, ShipAssembly.Pose(model, step / 1000.0));
            return kept.Posed;
        }

        // The ship as built at `progress` lying in its cradle at `atM` (its nose along `forward`), and the cradle round it: rails, three
        // pairs of clamps closing on the hull, and the ship's lights coming on as the clamps retract.
        void DrawCradle(Camera camera, GroundView ground, Mesh3D model, double progress, Vector3 atM, Vector3 forward, Vector3 side,
            Vector3 up, double minX, double maxX, double half, MapLight? light)
        {
            var (screen, ppm) = ground.Of(atM);
            if (!OnScreen(screen, camera, (maxX - minX) * ppm + 50))
                return;
            var state = ShipAssembly.At(progress);
            Vector3 W(double x, double y, double z) => atM + forward * x + side * y + up * z;
            var steel = TrafficGeometry.Colour(0.55, 0.58, 0.62, 0.95);
            double width = Math.Max(1.5, 0.08 * half * ppm);
            double post = half * 1.8;
            // The rails the clamps run on, and the posts down to the ground.
            foreach (int s in new[] { 1, -1 })
            {
                var a = ground.Of(W(minX, s * post, 0)).Screen;
                var b = ground.Of(W(maxX, s * post, 0)).Screen;
                Line(_solid, a.X, a.Y, b.X, b.Y, width, steel);
                foreach (double x in new[] { minX, maxX })
                {
                    var top = ground.Of(W(x, s * post, 0)).Screen;
                    var foot = ground.Of(W(x, s * post, -half)).Screen;
                    Line(_solid, top.X, top.Y, foot.X, foot.Y, width, steel);
                }
            }
            if (Posed(model, progress) is { TriangleCount: > 0 } mesh)
                AddModel(camera, mesh, atM, forward, up, 1, screen, ppm, 1, light);
            var clamp = TrafficGeometry.Colour(0.95, 0.72, 0.2, 0.95);
            foreach (var (p, t) in ShipAssembly.Clamps(minX, maxX, half, state))
            {
                var a = ground.Of(W(p.X, p.Y, p.Z)).Screen;
                var b = ground.Of(W(t.X, t.Y, t.Z)).Screen;
                Line(_solid, a.X, a.Y, b.X, b.Y, width * 1.4, clamp);
            }
            if (state.Lights > 0)
                for (int k = 0; k < 5; k++)
                {
                    var l = ground.Of(W(minX + (maxX - minX) * (0.1 + 0.2 * k), 0, half)).Screen;
                    double r = Math.Max(3, 0.25 * half * ppm);
                    _light.Glow(l.X, l.Y, r, r, new Vector2(1, 0), TrafficGeometry.Colour(1, 0.95, 0.7, 0.9 * state.Lights),
                        TrafficGeometry.Colour(1, 0.8, 0.4, 0));
                }
            BuildsDrawn++;
        }

        // A station's yard: the cradle in its gantry beside the station, a truss back to it, all at the station's own drawn size.
        void DrawStationCradle(Camera camera, ShipIcon station, Mesh3D model, double progress, MapLight? light)
        {
            var stationAt = Flat(station.WorldPosition_m);
            var stationScreen = camera.ViewCoordinateV2_m(stationAt);
            double ppm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel) * camera.PerspectiveScale(stationAt);
            var (minX, maxX, half) = Extent(model);
            // Beside the station, square to the map's X, clear of its hull by a ship's half-width.
            double offset = station.HullLengthM / 2 + half * 2.5 + 20;
            var (forward, side, up) = ShipBuildScene.StationBasis(station.DrawnHeading);
            var atM = stationAt + side * offset;
            (Vector2 Screen, double Ppm) Of(Vector3 m)
            {
                var q = InFrame(camera, m - stationAt, 1) * ppm;
                return (new Vector2(stationScreen.X + q.X, stationScreen.Y - q.Y), ppm);
            }
            var truss = TrafficGeometry.Colour(0.5, 0.52, 0.56, 0.9);
            var a = Of(stationAt + side * (station.HullLengthM / 4)).Screen;
            var b = Of(atM - side * (half * 1.8)).Screen;
            Line(_solid, a.X, a.Y, b.X, b.Y, Math.Max(1.5, 0.12 * half * ppm), truss);
            DrawCradle(camera, new GroundView(camera, default, Vector3.Zero, 0) { Project = Of }, model, progress, atM, forward, side, up, minX, maxX, half, light);
        }

        // A hull rolling out from its shipyard slipway onto the launchpad, erecting to vertical, and launching on its strap-on boosters:
        // crawlerway bed during rollout/erect, boosters' bodies and plumes, the hull's own model and plume once they separate, and the pad cloud.
        void DrawLaunch(Camera camera, GroundView ground, Mesh3D? hull, double phase, Vector3 centre, ColonySurfaceFrame surface,
            ShipBuildScene.YardPose yardPose, ColonyPadAnchor pad, double downrangeRad, bool atmosphere, double radiusM, double wall, MapLight? light)
        {
            var (minX, maxX, half) = hull != null ? Extent(hull) : (-30, 30, 4);
            double lengthM = maxX - minX;
            var path = HullLaunchFlight.TransferPath((yardPose.Anchor.EastM, yardPose.Anchor.NorthM), yardPose.ExitHeadingRad, yardPose.ClearDistanceM,
                (pad.EastM, pad.NorthM), downrangeRad);
            var seq = HullLaunchFlight.SequencePose(phase, lengthM, half, pad.UpM, path, downrangeRad);

            var padM = centre + surface.OffsetM(pad);
            var downrange = surface.East * (float)Math.Cos(downrangeRad) + surface.North * (float)Math.Sin(downrangeRad);
            var up = surface.Up;
            var side = new Vector3(up.Y * downrange.Z - up.Z * downrange.Y, up.Z * downrange.X - up.X * downrange.Z, up.X * downrange.Y - up.Y * downrange.X);
            Vector3 WPad((double X, double Y, double Z) p) => padM + downrange * p.X + side * p.Y + up * p.Z;
            Vector3 DPad((double X, double Y, double Z) p) => downrange * p.X + side * p.Y + up * p.Z;
            Vector3 WCol((double EastM, double NorthM, double UpM) p) => centre + surface.OffsetM(p.EastM, p.NorthM, p.UpM);
            Vector3 DCol((double EastM, double NorthM, double UpM) v) => surface.East * (float)v.EastM + surface.North * (float)v.NorthM + up * (float)v.UpM;

            var (padScreen, padPpm) = ground.Of(padM);
            if (!OnScreen(padScreen, camera, HullLaunchFlight.ClimbLengths * lengthM * padPpm + 300))
                return;

            // Crawlerway highlight while rolling out or erecting.
            if (seq.Stage is HullLaunchStage.Rollout or HullLaunchStage.Erect)
            {
                var track = TrafficGeometry.Colour(0.92, 0.76, 0.28, 0.45);
                for (int i = 0; i + 1 < path.Count; i++)
                {
                    var a = ground.Of(WCol((path[i].EastM, path[i].NorthM, pad.UpM + 0.5))).Screen;
                    var b = ground.Of(WCol((path[i + 1].EastM, path[i + 1].NorthM, pad.UpM + 0.5))).Screen;
                    Line(_solid, a.X, a.Y, b.X, b.Y, Math.Max(1.5, 2.5 * padPpm), track);
                }
            }

            if (seq.Stage is HullLaunchStage.Ignition or HullLaunchStage.Climb && seq.FlightPhase < 0.25)
            {
                double fp = seq.FlightPhase;
                double strength = fp < HullLaunchFlight.IgnitionShare ? fp / HullLaunchFlight.IgnitionShare : 1 - (fp - HullLaunchFlight.IgnitionShare) / 0.17;
                double r = lengthM * padPpm * (0.6 + 1.5 * fp / 0.25);
                var (cr, cg, cb) = atmosphere ? (0.9, 0.9, 0.88) : (0.62, 0.61, 0.6);
                _smoke.Glow(padScreen.X, padScreen.Y, r, r * 0.5, new Vector2(1, 0), TrafficGeometry.Colour(cr, cg, cb, 0.6 * Math.Max(0, strength)),
                    TrafficGeometry.Colour(cr, cg, cb, 0));
            }
            double boosterM = HullLaunchFlight.BoosterLengths * lengthM;
            var bodyColour = TrafficGeometry.Colour(0.86, 0.86, 0.84, 1);
            foreach (var b in seq.Boosters)
            {
                if (b.Alpha <= 0.01)
                    continue;
                var at = WPad(b.At);
                var heading = DPad(b.Heading);
                var (s, ppm) = ground.Of(at);
                double height = b.At.Z;
                if (b.Thrust > 0)
                    AddPlumeModel(camera, heading, 0.5, HullLaunchFlight.BoosterRadiusLengths / HullLaunchFlight.BoosterLengths, b.Thrust,
                        AirAt(height, atmosphere, radiusM), height / boosterM - 0.5, boosterM, s, ppm, (float)b.Alpha, wall);
                var nose = ground.Of(at + heading * (boosterM / 2)).Screen;
                var tail = ground.Of(at - heading * (boosterM / 2)).Screen;
                Line(_solid, tail.X, tail.Y, nose.X, nose.Y, Math.Max(2, 2 * HullLaunchFlight.BoosterRadiusLengths * lengthM * ppm),
                    TrafficGeometry.Colour(0.86, 0.86, 0.84, b.Alpha));
            }
            var hullAt = WCol(seq.At);
            var hullHeading = DCol(seq.Heading);
            var hullUp = DCol(seq.Up);
            var (hs, hppm) = ground.Of(hullAt);
            if (seq.Stage == HullLaunchStage.Separated)
                AddPlumeModel(camera, hullHeading, 0.5, 0.06, seq.Thrust, AirAt(seq.At.UpM - pad.UpM, atmosphere, radiusM), (seq.At.UpM - pad.UpM) / lengthM - 0.5,
                    lengthM, hs, hppm, 1, wall);
            if (hull != null)
            {
                var origin = hullAt - hullHeading * ((minX + maxX) / 2);
                AddModel(camera, hull, origin, hullHeading, hullUp, 1, ground.Of(origin).Screen, hppm, 1, light);
            }
            else
            {
                var nose = ground.Of(hullAt + hullHeading * (lengthM / 2)).Screen;
                var tail = ground.Of(hullAt - hullHeading * (lengthM / 2)).Screen;
                Line(_solid, tail.X, tail.Y, nose.X, nose.Y, Math.Max(3, 2 * half * hppm), bodyColour);
            }
            BuildsDrawn++;
            LastDrawn++;
        }
    }
}
