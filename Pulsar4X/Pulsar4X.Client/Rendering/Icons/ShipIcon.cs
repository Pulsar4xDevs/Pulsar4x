using System;
using System.Collections.Generic;
using System.IO;
using Pulsar4X.Api;
using Pulsar4X.Orbital;
using Pulsar4X.Client.Rendering;
using SDL3;

namespace Pulsar4X.Client
{
    public class ShipIcon : Icon
    {
        // Static texture for all ship icons
        private static IntPtr _shipTexture = IntPtr.Zero;
        private static int _textureWidth = 24;
        private static int _textureHeight = 12;
        private static bool _textureInitialized = false;


        /// <summary>
        /// Initialize the ship icon texture. Call this once during startup.
        /// </summary>
        /// <summary>
        /// Carries on the shuttle run of the icon this one replaces when the ship's snapshot was re-pushed (every clock advance
        /// for a ship with power generation): the same progress base and the same start time, so the shuttles keep flying from
        /// where they were instead of restarting from the new snapshot's progress at the drawn time, which is ahead of the
        /// snapshot's time between ticks. Only for the same transfer (same partner, fuel or cargo).
        /// </summary>
        internal void KeepShuttleRunFrom(ShipIcon old)
        {
            if (_shuttles == null || old._shuttles == null || old._shuttleSince == null)
                return;
            if (_shuttles.PartnerId != old._shuttles.PartnerId || _shuttles.PartnerPositionId != old._shuttles.PartnerPositionId
                || _shuttles.Fuel != old._shuttles.Fuel || _shuttles.FuelAlongside != old._shuttles.FuelAlongside || _shuttles.Progress.HasValue != old._shuttles.Progress.HasValue)
                return;
            _shuttles = old._shuttles;
            _shuttleSince = old._shuttleSince;
        }

        /// <summary>The shuttle progress base and start time the shuttles are drawn from; for the tests.</summary>
        internal (CargoShuttleView? View, DateTime? Since) ShuttleRun => (_shuttles, _shuttleSince);

        /// <summary>Planetary traffic 1222: the drop pods this ship has in the air, drawn at the planet zoom by the planetary layer.</summary>
        internal DropPodExitView? DropPods => _dropPods;

        public static void InitializeTexture(IntPtr renderer)
        {
            if (_textureInitialized) return;

            var path = Path.Combine(PulsarMainWindow.ResourcesPath, "ship-icons", "01.png");
            if (File.Exists(path))
            {
                _shipTexture = Image.LoadTexture(renderer, path);
                SdlTextureTracker.TrackCreate(_shipTexture, "ShipIcon");
                if (_shipTexture != IntPtr.Zero)
                {
                    SDL.GetTextureSize(_shipTexture, out float w, out float h);
                    _textureWidth = (int)w;
                    _textureHeight = (int)h;
                    _textureInitialized = true;
#if DEBUG
                    Console.WriteLine($"Ship icon texture loaded: {_textureWidth}x{_textureHeight}");
#endif
                }
                else
                {
                    Console.WriteLine($"Failed to load ship icon texture: {SDL.GetError()}");
                }
            }
            else
            {
                Console.WriteLine($"Ship icon texture not found: {path}");
            }
        }

        public ShipIcon(Vector3 position_m) : base(position_m)
        {
            Front(60, 100, 0, -110);
            Cargo(160, 160, 0, -120);
            Wings(260, 260, 80, 50, 0, 0);
            Reactors(100, 100, 0, 90);
            Engines(100, 60, 0, 130);
        }

        /// <summary>Snapshot constructor: position read through the replicated galaxy; no engine
        /// subscriptions (the icon is rebuilt when the entity's snapshot changes).</summary>
        public ShipIcon(IPosition position) : base(position)
        {
            BasicShape();
        }

        // True-scale hull outline: drawn instead of the generic icon once zoomed in far enough (see TrueScaleOutline).
        double[]? _hull;
        double _hullLengthM;

        /// <summary>The hull's length, metres; 0 without an outline.</summary>
        public double HullLengthM => _hullLengthM;

        (byte r, byte g, byte b) _tint;
        Func<double?>? _headingSource;
        double _lastHeading = Math.PI / 2;
        /// <summary>The nose heading this icon drew with on its last update (radians; matches <see cref="ShipAttitude"/>).</summary>
        internal double DrawnHeading => _lastHeading;
        double _blend;
        Shape[]? _outlineShapes;

        // The shaded hull fill, its seams and the external parts, drawn under the outline (see HullMesh, HullDetail).
        IReadOnlyList<ExternalPartShape>? _parts;
        HullMesh? _mesh;
        SDL.Vertex[]? _meshVertices;
        SDL.Vertex[][]? _partVertices;
        List<double>? _spine;
        List<double>? _ribs;
        int _ribCount;
        double _detail;
        // Armour holes and scorching (see ArmorBreachMesh): the hull trim cut round them, and a notch mesh per damaged plate.
        List<ArmorBreachMesh.TrimRun>? _trimRuns;
        ArmorBreachMesh[]? _breaches;
        SDL.Vertex[][]? _breachVertices;
        // Ship frame to screen for this frame: cos and sin of the heading, pixels per metre, centre.
        double _cos, _sin, _ppm, _cx, _cy, _yScale = 1, _rollCos = 1, _rollSin;
        // The 3D model (docs/plans/map-3d.md §2.3): asked for only once the hull is MapLod.ShipModelMinPx long on screen; it
        // fades in over the flat hull, which stops being drawn once the model is opaque.
        Func<ShipMapModel?>? _modelSource;
        MapLight? _light;
        ShipModelRenderer? _model3D;
        double _blend3D;
        // Ship textures 1224: the owner's livery and this ship's damage marks, drawn on the model's skin (ShipSkin).
        ShipLivery? _livery;
        ShipDamage? _wear;
        // Plumes job: while the engines fire (_throttle above 0, NewtonMoveView or NewtonSimpleMoveView.ThrottleFraction), a plume from each nozzle, as long
        // and bright as the thrust: flat flames from the engine parts in the plan (_flames), the 3D plumes with the model (the
        // model's mesh with them, made once per mesh). The icon is rebuilt when the snapshot changes, so the throttle is fixed here.
        double _throttle;
        // Plume upgrade 1222: what the engines burn, for the plume's tint (EnginePlume.Tint).
        EnginePlume.Propellant _propellant;
        double[][]? _flames;
        (Api.Mesh3D Source, Api.Mesh3D Plumed)? _plumedCoarse, _plumedFine;
        // Shuttle job: while the ship moves cargo, its shuttles fly between its bays and the other end (CargoShuttle), added to the
        // model's mesh each frame. The progress is the snapshot's, run on from the game time the icon was made (_shuttleSince).
        CargoShuttleView? _shuttles;
        IPosition? _shuttlePartner;
        Func<DateTime?>? _clock;
        DateTime? _shuttleSince;
        // Shuttlebay rework 1219: the partner ship's model and heading, so visiting shuttles hover at its cargo hatch or fuel tank.
        Func<(ShipMapModel? Model, double? Heading)>? _partnerDock;
        // Stitched shuttle flight 1223: the colony's pad as the map draws it now, for a Spaceport's ferries (null: none known, so
        // they fly to the planet's surface under the ship as before).
        Func<FerryGround?>? _ferryGround;
        // Prefab drop pods exit 1219: drop pods this ship dropped, falling from its cargo hatch to the colony's planet
        // (DropPodCapsule), drawn at any zoom where the fall is long enough on screen, over the ship.
        DropPodExitView? _dropPods;
        IReadOnlyList<IPosition>? _dropPodPlanets;
        ShipModelRenderer? _pods3D;
        bool _podsShown;
        // Aerobraking 1227: how hot the air burns round the hull (ShipView.ReentryHeat). The wake and the glow lie under the ship, the
        // sheath over its 3D model (ShuttleReentryPlasma).
        double _reentryHeat;
        TrafficGeometry? _wake;
        Api.Mesh3D? _sheath;
        ShipModelRenderer? _sheath3D;
        const int WakeSteps = 16, WakeLayers = 5;
        /// <summary>A ship drawn smaller than this glows as if it were this long, pixels.</summary>
        const double MinGlowPx = 14;
        // Burn orientation 1220: the drawn nose turns toward the heading source's heading at a limited rate (ShipAttitude, kept
        // per ship across rebuilds), and while it turns the RCS jets puff near the nose and the tail (RcsPuffs).
        ShipAttitude? _attitude;
        RcsPuff[]? _puffsAnticlockwise, _puffsClockwise;
        SDL.Vertex[]? _puffVertices;
        bool _puffsShown;
        static readonly int[] PuffIndices = { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };

        /// <summary>
        /// Snapshot constructor with the design's hull outline (flat x,y metres, +X nose, +Y port), tint and a nose-heading source,
        /// where to get the design's 3D model and the star's light from, and how hard the engines are firing now
        /// (<paramref name="engineThrottle"/>, share of full thrust; 0 idle: no plume), and the cargo transfer its shuttles fly for
        /// (<paramref name="shuttles"/>, to <paramref name="shuttlePartner"/>; the game time from <paramref name="clock"/>), and the
        /// ship's drawn attitude (<paramref name="attitude"/>: the nose turns smoothly to the heading source and holds while that gives none; null snaps to it), and
        /// the 3D model's faction livery (<paramref name="livery"/>) and damage marks (<paramref name="damage"/>), and how hot the air
        /// burns round it on an aerobraking pass (<paramref name="reentryHeat"/>, 0..1).
        /// </summary>
        public ShipIcon(IPosition position, double[]? hullOutlineM, (byte r, byte g, byte b) tint, Func<double?>? headingSource,
            IReadOnlyList<ExternalPartShape>? externalParts = null, IReadOnlyList<ArmorBreachSegment>? armorBreaches = null,
            Func<ShipMapModel?>? modelSource = null, MapLight? light = null, double engineThrottle = 0,
            CargoShuttleView? shuttles = null, IPosition? shuttlePartner = null, Func<DateTime?>? clock = null,
            Func<(ShipMapModel? Model, double? Heading)>? partnerDock = null,
            DropPodExitView? dropPods = null, IReadOnlyList<IPosition>? dropPodPlanets = null,
            ShipAttitude? attitude = null, string? propellant = null, Func<FerryGround?>? ferryGround = null,
            ShipLivery? livery = null, ShipDamage? damage = null, double reentryHeat = 0) : this(position)
        {
            _reentryHeat = reentryHeat;
            _livery = livery;
            _wear = damage;
            _attitude = attitude;
            _propellant = EnginePlume.PropellantOf(propellant);
            _clock = clock;
            if (dropPods != null && dropPodPlanets != null && dropPodPlanets.Count == dropPods.Streams.Count)
            {
                _dropPods = dropPods;
                _dropPodPlanets = dropPodPlanets;
            }
            if (shuttles != null && shuttlePartner != null)
            {
                _shuttles = shuttles;
                _shuttlePartner = shuttlePartner;
                _shuttleSince = clock?.Invoke();
                _partnerDock = partnerDock;
                _ferryGround = ferryGround;
            }
            _modelSource = modelSource;
            _light = light;
            _throttle = engineThrottle > 0 ? Math.Min(1, engineThrottle) : 0;
            if (_throttle > 0)
            {
                var flames = new List<double[]>();
                foreach (var nozzle in EnginePlume.FlatNozzles(externalParts))
                    if (EnginePlume.FlatFlame(nozzle, _throttle) is { } flame)
                        flames.Add(flame);
                _flames = flames.Count > 0 ? flames.ToArray() : null;
            }
            if (hullOutlineM != null && hullOutlineM.Length >= 6)
            {
                _hull = hullOutlineM;
                _hullLengthM = TrueScaleOutline.Extent(hullOutlineM).lengthM;
                _parts = externalParts;
                if (armorBreaches is { Count: > 0 })
                {
                    double width = TrueScaleOutline.Extent(hullOutlineM).widthM;
                    var meshes = new List<ArmorBreachMesh>(armorBreaches.Count);
                    foreach (var segment in armorBreaches)
                        if (ArmorBreachMesh.Build(segment, width) is { } mesh)
                            meshes.Add(mesh);
                    if (meshes.Count > 0)
                    {
                        _breaches = meshes.ToArray();
                        _trimRuns = ArmorBreachMesh.TrimRuns(hullOutlineM, armorBreaches);
                    }
                }
            }
            _tint = tint;
            _headingSource = headingSource;
        }

        void UpdateOutline(Camera camera)
        {
            ShuttlesShown.Clear();
            _outlineShapes = null;
            _blend = 0;
            _detail = 0;
            _blend3D = 0;
            _puffsShown = false;
            FerryShipShare = 0;
            FlyFerries();
            if (_hull == null)
                return;
            double ppm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel) * camera.PerspectiveScale(WorldPosition_m);
            _blend = TrueScaleOutline.Blend(_hullLengthM, ppm, TrueScaleOutline.ShipMinLengthPx);
            if (_blend <= 0)
                return;
            var centre = camera.ViewCoordinateV2_m(WorldPosition_m);
            var colour = new SDL.Color { R = _tint.r, G = _tint.g, B = _tint.b, A = TrueScaleOutline.ScaleAlpha(255, _blend) };
            if (_trimRuns == null)
            {
                _outlineShapes = new[]
                {
                    new Shape { Points = TrueScaleOutline.ToScreen(_hull, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltScaleY, camera.Roll), Color = colour }
                };
            }
            else
            {
                // The trim opens at a breach and dims over a chipped plate.
                _outlineShapes = new Shape[_trimRuns.Count];
                for (int i = 0; i < _outlineShapes.Length; i++)
                {
                    var run = _trimRuns[i];
                    var runColour = new SDL.Color { R = _tint.r, G = _tint.g, B = _tint.b, A = TrueScaleOutline.ScaleAlpha(255, _blend * run.Brightness) };
                    _outlineShapes[i] = new Shape
                    {
                        Points = TrueScaleOutline.ToScreenPolyline(run.Points, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltScaleY, camera.Roll),
                        Color = runColour,
                    };
                }
            }

            if (_flames != null)
            {
                // The flat flames, behind the engines, fading in with the hull and out as the 3D model (with its plumes) comes in;
                // the luminous plume's tint, shimmering as the 3D plume does.
                var (fr, fg, fb) = EnginePlume.Tint(_propellant);
                double flicker = EnginePlume.Shimmer(WallSeconds(), EnginePlume.PlumeLayer, 0);
                var flameColour = new SDL.Color
                {
                    R = (byte)(255 * fr), G = (byte)(255 * fg), B = (byte)(255 * fb),
                    A = TrueScaleOutline.ScaleAlpha((byte)Math.Clamp((90 + 130 * EnginePlume.Glow(_throttle)) * flicker, 0, 255), _blend),
                };
                var shapes = new Shape[_outlineShapes.Length + _flames.Length];
                _outlineShapes.CopyTo(shapes, 0);
                for (int f = 0; f < _flames.Length; f++)
                    shapes[_outlineShapes.Length + f] = new Shape
                    {
                        Points = TrueScaleOutline.ToScreen(_flames[f], _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltScaleY, camera.Roll),
                        Color = flameColour,
                    };
                _outlineShapes = shapes;
            }

            _cos = Math.Cos(_lastHeading + camera.Azimuth);
            _sin = Math.Sin(_lastHeading + camera.Azimuth);
            _ppm = ppm;
            _yScale = camera.TiltScaleY;
            (_rollSin, _rollCos) = Math.SinCos(camera.Roll);
            _cx = centre.X;
            _cy = centre.Y;
            double lengthPx = _hullLengthM * ppm;
            _detail = HullDetail.Blend(lengthPx);
            UpdatePuffs();

            _mesh ??= HullMesh.For(_hull);
            _meshVertices ??= new SDL.Vertex[_mesh.VertexCount];
            float alpha = (float)_blend;
            for (int i = 0; i < _mesh.VertexCount; i++)
            {
                var (r, g, b) = HullShading.Colour(_mesh.Shade[i], _tint);
                _meshVertices[i] = new SDL.Vertex
                {
                    Position = ToScreen(_mesh.Positions[2 * i], _mesh.Positions[2 * i + 1]),
                    Color = new SDL.FColor { R = r, G = g, B = b, A = alpha },
                };
            }

            // Only a ship on screen asks for and builds its model (the box round its hull, by its length every way).
            // One whose shuttle the camera follows is built wherever it is: its model draws the shuttle, hundreds of km off.
            if (lengthPx >= MapLod.ShipModelMinPx
                && (ShuttlesFollowed || camera.IsOnScreen((float)(centre.X - lengthPx), (float)(centre.Y - lengthPx), (float)(2 * lengthPx), (float)(2 * lengthPx), 0))
                && _modelSource?.Invoke() is { } model)
            {
                _blend3D = Math.Clamp((lengthPx - MapLod.ShipModelMinPx) / (0.25 * MapLod.ShipModelMinPx), 0, 1);
                var (lx, ly) = camera.TurnByAzimuth(_light?.DirectionFrom(WorldPosition_m) ?? (0, 0));
                _model3D ??= new ShipModelRenderer();
                bool fine = lengthPx >= MapLod.ShipFineMinPx;
                var bare = RefuelHose.WithNodes(!fine ? model.Coarse : model.Mid != null && lengthPx < MapLod.ShipDetailMinPx && ppm < MapLod.ShipDetailPpm ? model.Mid : model.Fine, model.DockingPoints);
                var mesh = fine ? Plumed(bare, model.Nozzles, ref _plumedFine) : Plumed(bare, model.Nozzles, ref _plumedCoarse);
                var size = camera.ViewPortSize;
                var shuttles = Shuttles(model, ShuttlesFollowed ? null : new CargoShuttle.ScreenFrame(centre.X, centre.Y,
                    _lastHeading + camera.Azimuth, ppm, camera.TiltRad, size.X, size.Y, camera.Roll));
                ShowShuttles();
                // Map animation sounds 1222: the shuttles' RCS purr, heard while they are drawn.
                if (_shuttlesOut > 0)
                    Audio.MapSoundScene.Shared.Report(new Audio.MapSoundEmitter(Audio.MapSoundKind.Shuttles, _shuttles!.PartnerId,
                        centre.X, centre.Y, lengthPx) { Count = _shuttlesOut, Visibility = _blend3D });
                _model3D.Build(mesh,
                    _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y,
                    camera.TiltRad, lx, ly, (model.HullR, model.HullG, model.HullB), _tint, (float)_blend3D, (float)EnginePlume.Glow(_throttle),
                    doorsOpen: _shuttles != null, plumeTimeSeconds: WallSeconds(), propellant: _propellant, with: shuttles,
                    skin: ShipTextureAtlas.Shared.Ready ? ShipSkin.For(bare) : null, livery: _livery, damage: _wear, roll: camera.Roll);
                // Map-zoom item 8: the flat plan outline does not match the 3D hull under a tilt; it fades out as the model fades in.
                TrueScaleOutline.FadeShapes(_outlineShapes, 1 - _blend3D);
            }

            if (_breaches != null)
            {
                _breachVertices ??= new SDL.Vertex[_breaches.Length][];
                for (int b = 0; b < _breaches.Length; b++)
                {
                    var breach = _breaches[b];
                    var verts = _breachVertices[b] ??= new SDL.Vertex[breach.VertexCount];
                    float breachAlpha = (float)(_blend * breach.Opacity);
                    for (int i = 0; i < verts.Length; i++)
                    {
                        var (r, g, bl) = ArmorBreachShading.Colour(breach.Breached, breach.Rim[i]);
                        verts[i] = new SDL.Vertex
                        {
                            Position = ToScreen(breach.Positions[2 * i], breach.Positions[2 * i + 1]),
                            Color = new SDL.FColor { R = r / 255f, G = g / 255f, B = bl / 255f, A = breachAlpha },
                        };
                    }
                }
            }

            if (_detail <= 0)
                return;
            _spine ??= HullDetail.Spine(_hull);
            int ribs = HullDetail.RibCount(lengthPx);
            if (_ribs == null || ribs != _ribCount)
            {
                _ribs = HullDetail.Ribs(_hull, ribs);
                _ribCount = ribs;
            }
            if (_parts == null || _parts.Count == 0)
                return;
            _partVertices ??= new SDL.Vertex[_parts.Count][];
            float partAlpha = (float)(_blend * _detail);
            for (int p = 0; p < _parts.Count; p++)
            {
                var part = _parts[p];
                var mesh = PartMesh.For(part);
                var verts = _partVertices[p] ??= new SDL.Vertex[mesh.VertexCount];
                for (int i = 0; i < verts.Length; i++)
                {
                    var (r, g, b) = ExternalPartShading.Colour(part.Kind, mesh.Shade[i], mesh.Lip[i]);
                    verts[i] = new SDL.Vertex
                    {
                        Position = ToScreen(mesh.Positions[2 * i], mesh.Positions[2 * i + 1]),
                        Color = new SDL.FColor { R = r, G = g, B = b, A = partAlpha },
                    };
                }
            }
        }

        static double WallSeconds() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        // The RCS puffs while the ship turns: a short soft cone from each jet (RcsPuffs.For), as long as a tenth of the hull and
        // flickering, fading with the jets (ShipAttitude.Puff) and with the hull's blend.
        void UpdatePuffs()
        {
            _puffsShown = false;
            if (_attitude is not { Puff: > 0.02 } attitude || _hull == null || attitude.TorqueSign == 0)
                return;
            var puffs = attitude.TorqueSign > 0
                ? _puffsAnticlockwise ??= RcsPuffs.For(_hull, 1)
                : _puffsClockwise ??= RcsPuffs.For(_hull, -1);
            if (puffs.Length != 2)
                return;
            _puffVertices ??= new SDL.Vertex[8];
            double t = WallSeconds();
            float alpha = (float)(0.8 * attitude.Puff * _blend);
            for (int k = 0; k < 2; k++)
            {
                var p = puffs[k];
                double flicker = 0.75 + 0.25 * Math.Sin(t * 47.0 + k * 2.1) * Math.Sin(t * 31.0 + k);
                double length = 0.1 * _hullLengthM * (0.6 + 0.4 * attitude.Puff) * flicker;
                double spread = 0.4 * length;
                // Across the exhaust (a quarter turn from its direction).
                double ax = -p.DirY, ay = p.DirX;
                double mx = p.X + p.DirX * 0.65 * length, my = p.Y + p.DirY * 0.65 * length;
                var core = new SDL.FColor { R = 0.92f, G = 0.95f, B = 1f, A = alpha };
                var edge = new SDL.FColor { R = 0.85f, G = 0.9f, B = 1f, A = 0.35f * alpha };
                var tip = new SDL.FColor { R = 0.85f, G = 0.9f, B = 1f, A = 0 };
                _puffVertices[4 * k] = new SDL.Vertex { Position = ToScreen(p.X, p.Y), Color = core };
                _puffVertices[4 * k + 1] = new SDL.Vertex { Position = ToScreen(mx + ax * spread, my + ay * spread), Color = edge };
                _puffVertices[4 * k + 2] = new SDL.Vertex { Position = ToScreen(p.X + p.DirX * length, p.Y + p.DirY * length), Color = tip };
                _puffVertices[4 * k + 3] = new SDL.Vertex { Position = ToScreen(mx - ax * spread, my - ay * spread), Color = edge };
            }
            _puffsShown = true;
        }

        // A ship-frame point (metres, +X nose, +Y port) on screen; the screen's Y runs down (see TrueScaleOutline.ToScreen).
        SDL.FPoint ToScreen(double x, double y)
        {
            double vx = x * _cos - y * _sin, vy = (x * _sin + y * _cos) * _yScale;
            return new SDL.FPoint
            {
                X = (float)(_cx + (vx * _rollCos - vy * _rollSin) * _ppm),
                Y = (float)(_cy - (vx * _rollSin + vy * _rollCos) * _ppm),
            };
        }

        // The model's mesh with the engines' plumes while they fire, made once per mesh (kept in cache); the mesh itself when idle.
        Api.Mesh3D Plumed(Api.Mesh3D mesh, IReadOnlyList<EngineNozzle> nozzles, ref (Api.Mesh3D Source, Api.Mesh3D Plumed)? cache)
        {
            if (_throttle <= 0 || nozzles.Count == 0)
                return mesh;
            if (cache is { } c && ReferenceEquals(c.Source, mesh))
                return c.Plumed;
            var plumed = EnginePlume.WithPlumes(mesh, nozzles, _throttle);
            cache = (mesh, plumed);
            return plumed;
        }

        // The shuttles out now, in the ship's frame, as their own small mesh drawn with the cached model (ShipModelRenderer.Build's
        // with; playtest 1223: the model is no longer copied into a new mesh each frame); null when none are out (or it moves no
        // cargo): its own shuttles out of its bays for its share of the transfer, and a colony Spaceport's shuttles visiting its
        // docking points for the colony's share (cargo lifted off Earth: only the Spaceport flies it). Shuttle travel 1220: a far
        // end off screen (the planet hundreds of km away) is brought in to just off the screen's edge (screen), so the trips are seen.
        Api.Mesh3D? Shuttles(ShipMapModel model, CargoShuttle.ScreenFrame? screen)
        {
            _shuttlesOut = 0;
            _placed.Clear();
            if (_shuttles is not { } view || _shuttlePartner == null)
                return null;
            var bays = model.ShuttleBays;
            bool lands = view.PartnerPositionId != view.PartnerId;
            bool own = bays.Count > 0 && view.OwnRateKgPerSec > 0;
            double partnerRate = view.RateKgPerSec - view.OwnRateKgPerSec;
            bool visitors = lands && partnerRate > 0;
            if (!own && !visitors)
                return null;
            var (measured, now) = ProgressNow(view);
            // With no measured progress (a top-up), the shuttles keep flying one-trip rounds by the clock.
            int TripsFor(double roundTripS) => measured.HasValue ? CargoShuttle.TripsPerShuttle(view.TotalKg, view.RateKgPerSec, roundTripS) : 1;
            double ProgressFor(int count, double roundTripS) => measured
                ?? CargoShuttle.Looping((now ?? default).Ticks / (double)TimeSpan.TicksPerSecond, roundTripS, count);
            // The other end in the ship's frame (+X nose, +Y port).
            var offset = _shuttlePartner.AbsolutePosition - WorldPosition_m;
            double c = Math.Cos(_lastHeading), s = Math.Sin(_lastHeading);
            double ox = offset.X * c + offset.Y * s, oy = -offset.X * s + offset.Y * c;
            RefreshEnvelope(model);
            var b = new ModelMeshBuilder();
            int added = 0;
            if (own)
            {
                // A partner ship: its docking points (cargo hatch, fuel tank) in this ship's frame.
                IReadOnlyList<DockingPoint> dock = Array.Empty<DockingPoint>();
                double relativeHeading = 0;
                if (!lands && _partnerDock?.Invoke() is { Model: { } partnerModel, Heading: var partnerHeading })
                {
                    dock = partnerModel.DockingPoints;
                    relativeHeading = (partnerHeading ?? _lastHeading) - _lastHeading;
                }
                double totalBay = 0;
                foreach (var bay in bays)
                    totalBay += bay.VolumeM3;
                for (int bayIndex = 0; bayIndex < bays.Count; bayIndex++)
                {
                    var bay = bays[bayIndex];
                    int count = CargoShuttle.CountFor(bay, view.OwnRateKgPerSec * (totalBay > 0 ? bay.VolumeM3 / totalBay : 1));
                    if (count == 0)
                        continue;
                    // Refuel animation 1222: with fuel going beside other cargo, every other bay (the first among them) brings the fuel.
                    bool fuel = view.Fuel || (view.FuelAlongside && bayIndex % 2 == 0);
                    var target = CargoShuttle.DockTarget(bay, dock, fuel, ox, oy, relativeHeading) ?? CargoShuttle.Target(bay, ox, oy, view.PartnerRadiusM, screen);
                    // Refuelling job: fuel goes to the partner's refuelling node, the shuttle holding belly to its hull with a hose.
                    var refuel = fuel ? RefuelHose.HoldFor(bay, dock, ox, oy, relativeHeading) : null;
                    _placedScratch.Clear();
                    added += CargoShuttle.AddFleet(b, bay, ProgressFor(count, CargoShuttle.RoundTripS), count, TripsFor(CargoShuttle.RoundTripS), refuel?.At ?? target, lands, refuel, _placedScratch,
                        _envelope);
                    foreach (var p in _placedScratch)
                        _placed.Add((bayIndex, p));
                }
            }
            if (visitors && _ferriesFlown)
            {
                // Stitched shuttle flight 1223: the Spaceport's ferries where UpdateFerries flew them, from the pad and back.
                foreach (var f in _ferries)
                {
                    // On its climb or its way down the planetary layer draws it, with its plume and its booster.
                    if (f.Pose.ShipWeight < 1)
                        continue;
                    var route = f.Route;
                    var ferry = SpaceportShuttle.ModelFor(route.Style);
                    if (f.Hold is { } hold)
                    {
                        var flown = SpaceportFerryFlight.Pose(f.Phase, route);
                        var arriving = CargoShuttle.Unit(CargoShuttle.Sub(route.Dock, SpaceportFerryFlight.Gate(route)), (1, 0, 0));
                        RefuelHose.AddHeld(b, ferry, route.LengthM, f.Phase, CargoShuttle.VisitorArriveShare, CargoShuttle.VisitorLeaveShare,
                            flown.At, flown.Heading, arriving, hold, SpaceportShuttle.BellyShare);
                    }
                    else
                        b.AddPlaced(ferry, f.Pose.At.X, f.Pose.At.Y, f.Pose.At.Z, f.Pose.Heading, f.Pose.Up, route.LengthM);
                    added++;
                }
                FerryShipShare = _ferries.Count > 0 ? _blend3D : 0;
            }
            else if (visitors)
            {
                // No pad known (the planet or the colony's site not on the map): out to the planet's surface under the ship.
                int count = CargoShuttle.VisitorCount(partnerRate);
                double halfWidth = _hull != null ? TrueScaleOutline.Extent(_hull).widthM / 2 : 0;
                _placedScratch.Clear();
                added += CargoShuttle.AddVisitors(b, model.DockingPoints, view.Fuel, ProgressFor(count, CargoShuttle.VisitorRoundTripS), count,
                    TripsFor(CargoShuttle.VisitorRoundTripS), ox, oy,
                    view.PartnerRadiusM, halfWidth, screen, _placedScratch, view.FuelAlongside, _envelope);
                foreach (var p in _placedScratch)
                    _placed.Add((-1, p));
            }
            _shuttlesOut = added;
            return added > 0 ? b.ToMesh() : null;
        }

        // The transfer's progress now, run on from the snapshot at the transfer rate (null: none measured, a top-up), and the drawn time.
        (double? Measured, DateTime? Now) ProgressNow(CargoShuttleView view)
        {
            var now = _clock?.Invoke();
            double elapsed = now.HasValue && _shuttleSince.HasValue ? (now.Value - _shuttleSince.Value).TotalSeconds : 0;
            return (CargoShuttle.ProgressNow(view.Progress, elapsed, view.RateKgPerSec, view.TotalKg), now);
        }

        // Over and under 1223: the hull the shuttles fly over and under rather than through, made once per model.
        void RefreshEnvelope(ShipMapModel model)
        {
            if (ReferenceEquals(_envelopeOf, model.Coarse))
                return;
            _envelope = HullEnvelope.Of(_hull, model.Coarse);
            _envelopeOf = model.Coarse;
        }

        /// <summary>
        /// Stitched shuttle flight 1223: a colony Spaceport's ferries flying for this ship's transfer this frame, from the colony's pad
        /// up to the ship's docking points and back (<see cref="SpaceportFerryFlight"/>), whether or not the ship is drawn; empty with
        /// no Spaceport share, or no pad known (<see cref="FerryGround"/>). The ship's own 3D model draws those between the gate and
        /// the dock while it is shown (<see cref="FerryShipShare"/>); the planetary layer draws them otherwise, and the camera follows them by their number.
        /// </summary>
        internal IReadOnlyList<SpaceportFerry> Ferries => _ferries;

        /// <summary>How strongly the ship's own 3D model drew <see cref="Ferries"/> this frame (its fade in, 0..1); the planetary layer
        /// draws them at the rest.</summary>
        internal double FerryShipShare { get; private set; }

        /// <summary>A point of this ship's frame (metres, +X nose, +Y port, +Z out of the map) in the world, on the map's plane as
        /// the ship is drawn, at the heading its ferries were flown at this frame.</summary>
        internal Vector3 FerryToWorld((double X, double Y, double Z) p)
        {
            double c = Math.Cos(_lastHeading), s = Math.Sin(_lastHeading);
            var at = WorldPosition_m;
            return new Vector3(at.X + p.X * c - p.Y * s, at.Y + p.X * s + p.Y * c, p.Z);
        }

        readonly List<SpaceportFerry> _ferries = new();
        bool _ferriesFlown;
        // The docking points the ferries stop at (CargoShuttle.VisitorDocks), for the model and the planet's side they were taken for.
        readonly List<(double X, double Y, double Z)> _ferryDocks = new();
        readonly List<RefuelHose.Hold?> _ferryHolds = new();
        Api.Mesh3D? _ferryDocksOf;
        int _ferryDocksSide;

        /// <summary>
        /// Stitched shuttle flight 1223: turns the nose to this frame's heading and flies the Spaceport's ferries (<see cref="Ferries"/>)
        /// at every zoom (the planet's and the pad's drawing show them when the ship is too small to). Called by the frame update; the
        /// map calls it first for a ship whose ferry the camera rides, so the camera is put on it now, not where it was a frame ago.
        /// </summary>
        internal void FlyFerries()
        {
            var h = _headingSource?.Invoke();
            if (_attitude != null)
                h = _attitude.Update(h, WallSeconds()) ?? h;
            if (h.HasValue)
                _lastHeading = h.Value;
            UpdateFerries();
        }

        // Flies the Spaceport's ferries for this frame (Ferries), from the pad the map gives (_ferryGround).
        void UpdateFerries()
        {
            _ferries.Clear();
            _ferriesFlown = false;
            if (_shuttles is not { } view || _shuttlePartner == null || view.PartnerPositionId == view.PartnerId)
                return;
            double partnerRate = view.RateKgPerSec - view.OwnRateKgPerSec;
            if (!(partnerRate > 0) || _ferryGround?.Invoke() is not { } ground)
                return;
            _ferriesFlown = true;
            var model = _modelSource?.Invoke();
            if (model != null)
                RefreshEnvelope(model);
            var ship = WorldPosition_m;
            double c = Math.Cos(_lastHeading), s = Math.Sin(_lastHeading);
            (double X, double Y, double Z) ToShip(double x, double y, double z) => (x * c + y * s, -x * s + y * c, z);
            var centre = ToShip(ground.CentreM.X - ship.X, ground.CentreM.Y - ship.Y, ground.CentreM.Z);
            int side = centre.Y < 0 ? -1 : 1;
            if (!ReferenceEquals(_ferryDocksOf, model?.Coarse) || side != _ferryDocksSide || _ferryDocks.Count == 0)
            {
                double halfWidth = _hull != null ? TrueScaleOutline.Extent(_hull).widthM / 2 : 0;
                CargoShuttle.VisitorDocks(model?.DockingPoints ?? Array.Empty<DockingPoint>(), view.Fuel, view.FuelAlongside, centre.Y,
                    halfWidth, _ferryDocks, _ferryHolds);
                _ferryDocksOf = model?.Coarse;
                _ferryDocksSide = side;
            }
            var pad = ToShip(ground.PadM.X - ship.X, ground.PadM.Y - ship.Y, ground.PadM.Z);
            var up = ToShip(ground.Up.X, ground.Up.Y, ground.Up.Z);
            var north = ToShip(ground.North.X, ground.North.Y, ground.North.Z);
            var velocity = ToShip(ground.ShipVelocityMps.X, ground.ShipVelocityMps.Y, ground.ShipVelocityMps.Z);
            var strip = ToShip(ground.StripM.X - ship.X, ground.StripM.Y - ship.Y, ground.StripM.Z);
            var stripAlong = ToShip(ground.StripAlong.X, ground.StripAlong.Y, ground.StripAlong.Z);
            double length = SpaceportShuttle.LengthM;

            int count = CargoShuttle.VisitorCount(partnerRate);
            var (measured, now) = ProgressNow(view);
            int trips = measured.HasValue ? CargoShuttle.TripsPerShuttle(view.TotalKg, view.RateKgPerSec, CargoShuttle.VisitorRoundTripS) : 1;
            double progress = measured ?? CargoShuttle.Looping((now ?? default).Ticks / (double)TimeSpan.TicksPerSecond,
                CargoShuttle.VisitorRoundTripS, count);
            for (int i = 0; i < count; i++)
            {
                if (CargoShuttle.Phase(progress, i, count, trips) is not { } phase)
                    continue;
                var route = new FerryRoute(centre, ground.RadiusM, pad, up, north, _ferryDocks[i % _ferryDocks.Count],
                    CargoShuttle.VisitorLaneShare * length, _envelope, length)
                {
                    GravityMps2 = ground.GravityMps2, ShipVelocityMps = velocity, Style = ground.Style, Strip = strip, StripAlong = stripAlong,
                    Atmosphere = ground.Atmosphere,
                };
                var pose = SpaceportFerryFlight.Pose(phase, route);
                var hold = _ferryHolds[i % _ferryHolds.Count];
                if (hold is { } h)
                {
                    var arriving = CargoShuttle.Unit(CargoShuttle.Sub(route.Dock, SpaceportFerryFlight.Gate(route)), (1, 0, 0));
                    var (heldAt, nose, top) = RefuelHose.Held(phase, CargoShuttle.VisitorArriveShare, CargoShuttle.VisitorLeaveShare,
                        pose.At, pose.Heading, arriving, h);
                    pose = pose with { At = heldAt, Heading = nose, Up = top };
                }
                var heading = FerryToWorld(pose.Heading) - FerryToWorld((0, 0, 0));
                var topW = FerryToWorld(pose.Up) - FerryToWorld((0, 0, 0));
                _ferries.Add(new SpaceportFerry(i, phase, pose, route, hold, FerryToWorld(pose.At), heading, topW));
            }
        }

        /// <summary>
        /// Set by the map each frame: the camera follows one of this ship's shuttles (<see cref="TrafficFollowController.FollowsShuttlesOf"/>).
        /// Their far ends are then not drawn in to the screen's edge, which moves with the followed shuttle (playtest 1223).
        /// </summary>
        internal bool ShuttlesFollowed { get; set; }

        // Shuttles drawn out this frame (for the sound).
        int _shuttlesOut;

        // The hull the shuttles route round (over and under 1223) and the model mesh it was made from.
        HullEnvelope? _envelope;
        Api.Mesh3D? _envelopeOf;

        // The shuttles Shuttles placed this frame, each with its group (the bay's number; -1 for a Spaceport's), and scratch.
        readonly List<(int Group, CargoShuttle.PlacedShuttle Shuttle)> _placed = new();
        readonly List<CargoShuttle.PlacedShuttle> _placedScratch = new();

        /// <summary>
        /// Camera follow 1222: the shuttles drawn this frame, each with its group (the bay's number; -1 for a colony Spaceport's),
        /// its number, its round trip's share flown, and where it is: world metres from the ship, its height out of the map included
        /// (<see cref="TrafficFollowController"/>).
        /// </summary>
        internal List<(int Group, int Index, Vector3 OffsetM, double Phase)> ShuttlesShown { get; } = new();

        void ShowShuttles()
        {
            var ship = FerryToWorld((0, 0, 0));
            foreach (var (group, p) in _placed)
                ShuttlesShown.Add((group, p.Index, FerryToWorld(p.At) - ship, p.Phase));
        }

        // The shaded hull fill, seams and external parts: crossing parts under the hull, surface parts over it.
        void DrawTrueScale(IntPtr renderer, Camera camera)
        {
            if (_mesh == null || _meshVertices == null)
                return;
            SDL.GetRenderDrawBlendMode(renderer, out var oldMode);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            bool flat = _blend3D < 1;
            if (flat && _detail > 0)
                DrawParts(renderer, camera, overHull: false);
            if (flat)
                SDL.RenderGeometry(renderer, IntPtr.Zero, _meshVertices, _meshVertices.Length, _mesh.Indices, _mesh.Indices.Length);
            if (flat && _detail > 0)
            {
                double a = _blend * _detail;
                DrawSegments(renderer, camera, _ribs, (28, 30, 36), TrueScaleOutline.ScaleAlpha(110, a));
                DrawSegments(renderer, camera, _spine, (190, 196, 206), TrueScaleOutline.ScaleAlpha(55, a));
            }
            if (_blend3D > 0)
                _model3D!.Draw(renderer);
            DrawBreaches(renderer, camera);
            if (flat && _detail > 0)
                DrawParts(renderer, camera, overHull: true);
            if (_puffsShown)
                SDL.RenderGeometry(renderer, IntPtr.Zero, _puffVertices!, _puffVertices!.Length, PuffIndices, PuffIndices.Length);
            SDL.SetRenderDrawBlendMode(renderer, oldMode);
        }

        // Armour holes and scorching over the hull fill: the dark cavity, then its charred rim.
        void DrawBreaches(IntPtr renderer, Camera camera)
        {
            if (_breaches == null || _breachVertices == null)
                return;
            for (int b = 0; b < _breaches.Length; b++)
            {
                var breach = _breaches[b];
                var verts = _breachVertices[b];
                if (verts == null || breach.Indices.Length == 0)
                    continue;
                SDL.RenderGeometry(renderer, IntPtr.Zero, verts, verts.Length, breach.Indices, breach.Indices.Length);
                var (r, g, bl) = breach.Breached ? ArmorBreachShading.CharredRim : ArmorBreachShading.Scorch;
                SDL.SetRenderDrawColor(renderer, r, g, bl, TrueScaleOutline.ScaleAlpha((byte)(breach.Breached ? 200 : 120), _blend * breach.Opacity));
                PolylineBatch.Begin(renderer, camera);
                var line = breach.RimLine;
                for (int i = 0; i + 3 < line.Length; i += 2)
                {
                    var u = ToScreen(line[i], line[i + 1]);
                    var v = ToScreen(line[i + 2], line[i + 3]);
                    PolylineBatch.Add(u.X, u.Y, v.X, v.Y);
                }
                PolylineBatch.Flush();
            }
        }

        void DrawParts(IntPtr renderer, Camera camera, bool overHull)
        {
            if (_parts == null || _partVertices == null)
                return;
            byte edgeAlpha = TrueScaleOutline.ScaleAlpha(200, _blend * _detail);
            for (int p = 0; p < _parts.Count; p++)
            {
                var part = _parts[p];
                var verts = _partVertices[p];
                if (part.OverHull != overHull || verts == null || verts.Length < 3)
                    continue;
                var triangles = PartMesh.For(part).Indices;
                SDL.RenderGeometry(renderer, IntPtr.Zero, verts, verts.Length, triangles, triangles.Length);
                var (r, g, b) = ExternalPartColours.Edge(part.Kind);
                SDL.SetRenderDrawColor(renderer, r, g, b, edgeAlpha);
                PolylineBatch.Begin(renderer, camera);
                var poly = part.PolygonM;
                int n = poly.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    var u = ToScreen(poly[2 * i], poly[2 * i + 1]);
                    var v = ToScreen(poly[2 * j], poly[2 * j + 1]);
                    PolylineBatch.Add(u.X, u.Y, v.X, v.Y);
                }
                PolylineBatch.Flush();
            }
        }

        // Ship-frame line segments as x0,y0,x1,y1 quads.
        void DrawSegments(IntPtr renderer, Camera camera, List<double>? segments, (byte r, byte g, byte b) colour, byte alpha)
        {
            if (segments == null || alpha == 0)
                return;
            SDL.SetRenderDrawColor(renderer, colour.r, colour.g, colour.b, alpha);
            PolylineBatch.Begin(renderer, camera);
            for (int i = 0; i + 3 < segments.Count; i += 4)
            {
                var u = ToScreen(segments[i], segments[i + 1]);
                var v = ToScreen(segments[i + 2], segments[i + 3]);
                PolylineBatch.Add(u.X, u.Y, v.X, v.Y);
            }
            PolylineBatch.Flush();
        }



        void BasicShape()
        {
            //TODO break the vertical up depending on percentage of ship dedicated to each thing.
            //Front(6, 10, 0, -11);
            //Cargo(16, 16, 0, -12);
            //Wings(26, 26, 8, 5, 0, 0);
            //Reactors(10, 10, 0, 9);
            //Engines(10, 6, 0, 13);

            //For now we're just going to use a simple cheveron to represent ships, make something fancier in the future
            //by somone who has some design mojo.
            byte r = 50;
            byte g = 50;
            byte b = 200;
            byte a = 255;
            Orbital.Vector2[] points = {
            new Orbital.Vector2() { X = 0, Y = 5 },
            new Orbital.Vector2() { X = 5, Y = -5 },
            new Orbital.Vector2() { X = 0, Y = 0 },
            new Orbital.Vector2() { X = -5, Y = -5 },
            new Orbital.Vector2() { X = 0, Y = 5 }
            };

            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
            Shapes.Add(new Shape() { Points = points, Color = colour });
        }
        void Front(int width, int height, int offsetX, int offsetY) //crew
        {

            var points = CreatePrimitiveShapes.CreateArc(offsetX, offsetY, width * 0.5 , height * 0.5, CreatePrimitiveShapes.QuarterCircle, CreatePrimitiveShapes.HalfCircle, 16);
            byte r = 0;
            byte g = 100;
            byte b = 100;
            byte a = 255;
            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
            Shapes.Add(new Shape() { Points = points, Color = colour });

        }

        void Cargo(int width, int height, int offsetX, int offsetY)//and fuel
        {
            byte r = 0;
            byte g = 0;
            byte b = 200;
            byte a = 255;
            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };

            //TODO: change numbers depending on number of cargo containing components.
            int numberofPodsX = 4;
            int numberofPodsY = 2;

            int podWidth = width / numberofPodsX;
            int offsetx1 = (int)(offsetX - width * 0.5f + podWidth * 0.5);

            int podHeight = height / numberofPodsY;
            int offsety1 = (int)(offsetY + podHeight * 0.5);

            for (int podset = 0; podset < numberofPodsY; podset++)
            {
                offsety1 += podset * podHeight;

                int offsetx2 = offsetx1 - podWidth;

                for (int i = 0; i < numberofPodsX; i++)
                {
                    offsetx2 += podWidth;
                    Shape shape = new Shape() { Color = colour, Points = CreatePrimitiveShapes.RoundedCylinder(podWidth, height / numberofPodsY, offsetx2, offsety1) };
                    Shapes.Add(shape);
                }
            }
        }

        void Wings(int width, int height, int frontWidth, int backWidth, int offsetX, int offsetY)//FTL & guns
        {
            byte r = 84;
            byte g = 84;
            byte b = 84;
            byte a = 255;
            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };


            Vector2 p0 = new Orbital.Vector2() { X = offsetX, Y = (int)(offsetY - height * 0.5) };
            Vector2 p1 = new Vector2() { X = offsetX + frontWidth, Y = (int)(offsetY - height * 0.5) };
            Vector2 p2 = new Vector2() { X = (int)(offsetX + width * 0.5), Y = (int)(offsetY - height * 0.3) };
            Vector2 p3 = new Vector2() { X = (int)(offsetX + width * 0.5), Y = -(int)(offsetY - height * 0.25) };
            Vector2 p4 = new Vector2() { X = offsetX + backWidth, Y = -(int)(offsetY - height * 0.5) };
            Vector2 p5 = new Vector2() { X = offsetX, Y = -(int)(offsetY - height * 0.5) };
            Vector2 p6 = new Vector2() { X = offsetX - backWidth, Y = (int)(offsetY + height * 0.5) };
            Vector2 p7 = new Vector2() { X = (int)(offsetX + -width * 0.5), Y = (int)(offsetY + height * 0.25) };
            Vector2 p8 = new Vector2() { X = (int)(offsetX + -width * 0.5), Y = -(int)(offsetY + height * 0.3) };
            Vector2 p9 = new Vector2() { X = offsetX - frontWidth, Y = -(int)(offsetY + height * 0.5) };
            Vector2 p10 = new Vector2() { X = offsetX, Y = -(int)(offsetY + height * 0.5) };
            var shape = new Shape() { Color = colour, Points = new Orbital.Vector2[] { p0, p1, p2, p3, p4, p5, p6, p7, p8, p9, p10 } };
            Shapes.Add(shape);


        }
        void Reactors(int width, int height, int offsetX, int offsetY)
        {
            byte r = 100;
            byte g = 0;
            byte b = 0;
            byte a = 255;
            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };

            var shape = new Shape() { Color = colour, Points = CreatePrimitiveShapes.CreateArc(offsetX, offsetY, (int)(width * 0.5), (int)(height * 0.5), 0, CreatePrimitiveShapes.PI2, 12) };

            Shapes.Add(shape);

        }
        void Engines(int width, int height, int offsetX, int offsetY)
        {
            byte r1 = 200;
            byte g1 = 200;
            byte b1 = 200;
            byte a1 = 255;
            SDL.Color colourbox = new SDL.Color() { R = r1, G = g1, B = b1, A = a1 };

            byte r2 = 100;
            byte g2 = 150;
            byte b2 = 0;
            byte a2 = 255;
            SDL.Color colourCone = new SDL.Color() { R = r2, G = g2, B = b2, A = a2 };

            int thrusterCount = 3;
            int twidth = width / thrusterCount;
            int toffset = (int)(offsetX - width * 0.5f + twidth * 0.5);

            for (int i = 0; i < thrusterCount; i++)
            {
                int boxHeight = height / 3;
                int boxWidth = twidth;
                int coneHeight = height - boxHeight;
                Shapes.Add(new Shape() { Color = colourbox, Points = CreatePrimitiveShapes.Rectangle(toffset, (int)(offsetY + boxHeight * 0.5), boxWidth, boxHeight, CreatePrimitiveShapes.PosFrom.Center) });
                Shapes.Add(new Shape() { Color = colourCone, Points = CreatePrimitiveShapes.CreateArc(toffset, offsetY + boxHeight + coneHeight, (int)(boxWidth * 0.5), coneHeight, CreatePrimitiveShapes.QuarterCircle, CreatePrimitiveShapes.HalfCircle, 8) });
                toffset += twidth;
            }
        }

        // void NewtonVectors()
        // {
        //     byte r = 100;
        //     byte g = 50;
        //     byte b = 200;
        //     byte a = 255;
        //     SDL.Color colour = new SDL.Color() { r = r, g = g, b = b, a = a };
        //     var len = 0.00001 * _newtonMoveDB.OwningEntity.GetDataBlob<NewtonThrustAbilityDB>().ThrustInNewtons;
        //     var dv = _newtonMoveDB.ManuverDeltaV;
        //     var line = Vector3.Normalise(dv) * len ;
        //     Vector2[] points = new Vector2[2];
        //     points[0]= Vector2.Zero;
        //     points[1] = new Vector2(line.X, line.Y);
        //     var shape = new Shape() { Color = colour, Points = points };

        //     Shapes.Add(shape);
        // }



        public override void OnPhysicsUpdate()
        {
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {

            var mirrorMatrix = Matrix.IDMirror(true, false);
            var scaleMatrix = Matrix.IDScale(Scale, Scale);
            var rotateMatrix = Matrix.IDRotate(Heading - Math.PI * 0.5);//because the icons were done facing up, but angles are referenced from the right

            var shipMatrix = mirrorMatrix * scaleMatrix * rotateMatrix;

            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition_m);

            DrawShapes = new Shape[this.Shapes.Count];
            for (int i = 0; i < Shapes.Count; i++)
            {
                var shape = Shapes[i];
                Vector2[] drawPoints = new Vector2[shape.Points.Length];
                for (int i2 = 0; i2 < shape.Points.Length; i2++)
                {
                    var tranlsatedPoint = shipMatrix.TransformD(shape.Points[i2].X, shape.Points[i2].Y);
                    int x = (int)(ViewScreenPos.X + tranlsatedPoint.X );
                    int y = (int)(ViewScreenPos.Y + tranlsatedPoint.Y );
                    drawPoints[i2] = new Vector2() { X = x, Y = y };
                }
                DrawShapes[i] = new Shape() { Points = drawPoints, Color = shape.Color };
            }
            UpdateOutline(camera);
            UpdateDropPods(camera);
            if (_reentryHeat > 0)
                UpdateReentry(camera);
        }

        // The plasma of an aerobraking pass: a wake straight astern and a glow at any zoom, the sheath once the 3D model shows.
        void UpdateReentry(Camera camera)
        {
            var centre = camera.ViewCoordinateV2_m(WorldPosition_m);
            double length = _hullLengthM > 0 ? _hullLengthM : 50, width = _hull != null ? TrueScaleOutline.Extent(_hull).widthM : length / 4;
            double ppm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel) * camera.PerspectiveScale(WorldPosition_m);
            double drawn = Math.Max(ppm, MinGlowPx / length), heat = ShuttleReentryPlasma.Flicker(_reentryHeat, WallSeconds());

            // From under the bow back, ship frame.
            var line = new double[2 * (WakeSteps + 1)];
            for (int k = 0; k <= WakeSteps; k++)
            {
                // Bunched up toward the bow, where the wake opens.
                double age = (double)k / WakeSteps;
                line[2 * k] = length * (0.45 - (2 + 6 * _reentryHeat) * age * age);
            }
            var points = TrueScaleOutline.ToScreenPolyline(line, _lastHeading + camera.Azimuth, drawn, centre.X, centre.Y, camera.TiltScaleY, camera.Roll);
            var widths = new double[points.Length];
            var colours = new SDL.FColor[points.Length];
            _wake ??= new TrafficGeometry();
            _wake.Clear();
            // One over the other, each narrower: hot in the middle and soft at the edges.
            for (int layer = 1; layer <= WakeLayers; layer++)
            {
                for (int k = 0; k < points.Length; k++)
                {
                    double age = (double)k / WakeSteps, open = Math.Min(1, 3 * age);
                    (widths[k], colours[k]) = ShuttleReentryPlasma.Wake(age, 2.6 * width * drawn * open * layer / WakeLayers, _reentryHeat,
                        1.6 * heat * (1 - age) * open / WakeLayers);
                }
                _wake.Ribbon(points, widths, colours, new bool[points.Length]);
            }
            var ahead = points[0] - points[^1];
            if (ahead.Length() > 1e-6)
                ShuttleReentryPlasma.Glow(_wake, centre.X, centre.Y, length * drawn, heat, Vector2.Normalise(ahead), 1 - 0.5 * _blend3D);

            if (_blend3D <= 0)
                return;
            _sheath ??= ShuttleReentryPlasma.HullSheath(length, width, _reentryHeat);
            _sheath3D ??= new ShipModelRenderer();
            _sheath3D.Build(_sheath, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltRad, 0, 0, (200, 200, 200), _tint,
                (float)_blend3D, roll: camera.Roll);
        }

        // Prefab drop pods exit 1219: the drop pods in the air now, built in the world's frame round the ship's centre (out of the
        // cargo hatch on the planet's side once the model shows, else from the ship's middle).
        void UpdateDropPods(Camera camera)
        {
            _podsShown = false;
            if (_dropPods == null || _dropPodPlanets == null || _clock?.Invoke() is not { } now)
                return;
            double ppm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel);
            double length = DropPodCapsule.DrawnLengthM(ppm);
            var model = _blend3D > 0 ? _modelSource?.Invoke() : null;
            double c = Math.Cos(_lastHeading), s = Math.Sin(_lastHeading);
            var b = new ModelMeshBuilder();
            int added = 0;
            double share = 0;
            for (int k = 0; k < _dropPods.Streams.Count; k++)
            {
                var stream = _dropPods.Streams[k];
                var offset = _dropPodPlanets[k].AbsolutePosition - WorldPosition_m;
                double distance = Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z);
                if ((distance - stream.PlanetRadiusM) * ppm < DropPodCapsule.MinFallPx)
                    continue;
                // Planetary traffic 1222: at the planet zoom the pods are drawn coming down to the colony on the planet
                // (PlanetaryTrafficLayer); out of the hatch here only zoomed in past it, crossfading.
                double streamShare = PlanetaryTraffic.ShipScaleShare(stream.PlanetRadiusM * ppm);
                if (streamShare <= 0)
                    continue;
                share = Math.Max(share, streamShare);
                var (hatch, outward) = DropPodCapsule.Hatch(model, -offset.X * s + offset.Y * c);
                var hatchW = (hatch.X * c - hatch.Y * s, hatch.X * s + hatch.Y * c, hatch.Z);
                var outwardW = (outward.X * c - outward.Y * s, outward.X * s + outward.Y * c, outward.Z);
                added += DropPodCapsule.AddStream(b, stream, (now - stream.StartedAt).TotalSeconds, hatchW, outwardW,
                    (offset.X, offset.Y, offset.Z), length);
            }
            if (added == 0)
                return;
            var centre = camera.ViewCoordinateV2_m(WorldPosition_m);
            var (lx, ly) = camera.TurnByAzimuth(_light?.DirectionFrom(WorldPosition_m) ?? (0, 0));
            _pods3D ??= new ShipModelRenderer();
            _pods3D.Build(b.ToMesh(), camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltRad, lx, ly, (200, 200, 200), _tint, (float)share, roll: camera.Roll);
            _podsShown = true;
        }

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            _wake?.Draw(rendererPtr, SDL.BlendMode.Add);
            DrawIcon(rendererPtr, camera);
            if (_outlineShapes != null)
            {
                DrawTrueScale(rendererPtr, camera);
                var iconShapes = DrawShapes;
                DrawShapes = _outlineShapes;
                base.Draw(rendererPtr, camera);
                DrawShapes = iconShapes;
            }
            if (_sheath3D != null && _blend3D > 0)
            {
                SDL.GetRenderDrawBlendMode(rendererPtr, out var oldMode);
                SDL.SetRenderDrawBlendMode(rendererPtr, SDL.BlendMode.Blend);
                _sheath3D.Draw(rendererPtr);
                SDL.SetRenderDrawBlendMode(rendererPtr, oldMode);
            }
            if (_podsShown)
            {
                SDL.GetRenderDrawBlendMode(rendererPtr, out var oldMode);
                SDL.SetRenderDrawBlendMode(rendererPtr, SDL.BlendMode.Blend);
                _pods3D!.Draw(rendererPtr);
                SDL.SetRenderDrawBlendMode(rendererPtr, oldMode);
            }
        }

        // The generic icon, fading out as the true-scale outline fades in.
        void DrawIcon(IntPtr rendererPtr, Camera camera)
        {
            if (_blend >= 1)
                return;
            if (_textureInitialized && _shipTexture != IntPtr.Zero)
            {
                if (_blend > 0)
                    SDL.SetTextureAlphaMod(_shipTexture, TrueScaleOutline.ScaleAlpha(255, 1 - _blend));
                // Calculate destination rectangle centered on the ship's position
                var dstRect = new SDL.FRect
                {
                    X = ViewScreenPos.X - (_textureWidth * Scale) / 2f,
                    Y = ViewScreenPos.Y - (_textureHeight * Scale) / 2f,
                    W = _textureWidth * Scale,
                    H = _textureHeight * Scale
                };

                // Can add rotation if needed in future
                // double angleDegrees = Angle.ToDegrees(Heading);
                double angleDegrees = 0;

                // Render the texture with rotation
                SDL.RenderTextureRotated(
                    rendererPtr,
                    _shipTexture,
                    IntPtr.Zero,      // Source rect (null = entire texture)
                    in dstRect,
                    angleDegrees,
                    IntPtr.Zero,      // Center point (null = center of dstRect)
                    SDL.FlipMode.None
                );
                if (_blend > 0)
                    SDL.SetTextureAlphaMod(_shipTexture, 255);
            }
            else
            {
                // Fall back to the base line drawing if texture not available
                base.Draw(rendererPtr, camera);
            }
        }
    }

    public class ProjectileIcon : Icon
    {
        private Shape _flame = null!;

        public ProjectileIcon(Vector3 position_m) : base(position_m)
        {
        }

        /// <summary>Snapshot constructor: rebuilt on snapshot change, so no engine subscriptions.</summary>
        public ProjectileIcon(IPosition position, bool underThrust) : base(position)
        {
            BasicShape();
            NewtonFlame();
            if (underThrust)
                Shapes.Add(_flame);
        }

        // True-scale missile, drawn like a ship's true-scale hull (see ShipIcon) once zoomed in far enough: the design's casing
        // outline (or a generic body from its size), shaded as a lit cylinder, with its section seams and outside parts (nozzle,
        // fins). Outline, seams and parts are shared per design and their meshes cached, so a frame only transforms vertices.
        double[]? _body;
        IReadOnlyList<double>? _seams;
        IReadOnlyList<ExternalPartShape>? _parts;
        double[]? _bodyFlame;
        double _bodyLengthM;
        (byte r, byte g, byte b) _tint;
        Func<double?>? _headingSource;
        double _lastHeading = Math.PI / 2;
        double _blend;
        double _detail;
        Shape[]? _outlineShapes;
        HullMesh? _mesh;
        SDL.Vertex[]? _meshVertices;
        SDL.Vertex[][]? _partVertices;
        List<double>? _spine;
        // Missile frame to screen for this frame: cos and sin of the heading, pixels per metre, centre.
        double _cos, _sin, _ppm, _cx, _cy, _yScale = 1, _rollCos = 1, _rollSin;
        // Map-zoom item 4: from MapLod.ShipModelMinPx long the missile is a 3D body (MissileModel), with its plume while the
        // engine burns, fading in over the flat drawing.
        MapLight? _light;
        double _plumeLengthM;
        Api.Mesh3D? _model;
        ShipModelRenderer? _model3D;
        double _blend3D;

        /// <summary>
        /// Snapshot constructor with the missile's body size in metres, tint, a nose-heading source and, when the snapshot has
        /// them, the design's plan outline, section seams and outside parts (see <see cref="ProjectileView"/>). Without an
        /// outline a generic body of the given size is drawn.
        /// </summary>
        public ProjectileIcon(IPosition position, bool underThrust, double bodyLengthM, double bodyDiameterM,
            (byte r, byte g, byte b) tint, Func<double?>? headingSource, double[]? bodyOutlineM = null,
            IReadOnlyList<double>? sectionSeamsM = null, IReadOnlyList<ExternalPartShape>? externalParts = null,
            double thrustN = 0, MapLight? light = null) : this(position, underThrust)
        {
            _light = light;
            if (bodyOutlineM != null && bodyOutlineM.Length >= 6)
            {
                var (length, width) = TrueScaleOutline.Extent(bodyOutlineM);
                _body = bodyOutlineM;
                _bodyLengthM = length;
                _seams = sectionSeamsM;
                _parts = externalParts;
                if (underThrust)
                    _bodyFlame = TrueScaleOutline.MissileFlame(length, width);
            }
            else if (bodyLengthM > 0 && bodyDiameterM > 0)
            {
                _bodyLengthM = bodyLengthM;
                _body = TrueScaleOutline.SharedMissileOutline(bodyLengthM, bodyDiameterM);
                if (underThrust)
                    _bodyFlame = TrueScaleOutline.MissileFlame(bodyLengthM, bodyDiameterM);
            }
            _tint = tint;
            _headingSource = headingSource;
            if (underThrust && _body != null)
                _plumeLengthM = MissileModel.PlumeLengthM(TrueScaleOutline.Extent(_body).widthM, thrustN);
        }

        void BasicShape()
        {
            byte r = 150;
            byte g = 50;
            byte b = 200;
            byte a = 255;
            Vector2[] points = {
                new Vector2 { X = 0, Y = 4 },
                new Vector2 { X = 2, Y = -4 },
                new Vector2 { X = 0, Y = 0 },
                new Vector2 { X = -2, Y = -4 },
                new Vector2 { X = 0, Y = 4 }
            };

            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
            Shapes.Add(new Shape() {Points = points, Color = colour});
        }

        void NewtonFlame()
        {
            byte r = 150;
            byte g = 50;
            byte b = 0;
            byte a = 200;
            Vector2[] points = {
                new Vector2 { X = 0, Y = 0 },
                new Vector2 { X = -2, Y = -2 },
                new Vector2 { X = 0, Y = -5 },
                new Vector2 { X = 2, Y = -2 },
                new Vector2 { X = 0, Y = 0 }
            };

            SDL.Color colour = new SDL.Color() { R = r, G = g, B = b, A = a };
            _flame = new Shape() {Points = points, Color = colour};
        }

        public override void OnPhysicsUpdate()
        {
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {

            var mirrorMatrix = Matrix.IDMirror(true, false);
            var scaleMatrix = Matrix.IDScale(Scale, Scale);
            var rotateMatrix = Matrix.IDRotate(Heading - Math.PI * 0.5);//because the icons were done facing up, but angles are referenced from the right

            var shipMatrix = mirrorMatrix * scaleMatrix * rotateMatrix;

            ViewScreenPos = camera.ViewCoordinate_m(WorldPosition_m);

            DrawShapes = new Shape[this.Shapes.Count];
            for (int i = 0; i < Shapes.Count; i++)
            {
                var shape = Shapes[i];
                Vector2[] drawPoints = new Vector2[shape.Points.Length];
                for (int i2 = 0; i2 < shape.Points.Length; i2++)
                {
                    var tranlsatedPoint = shipMatrix.TransformD(shape.Points[i2].X, shape.Points[i2].Y);
                    int x = (int)(ViewScreenPos.X + tranlsatedPoint.X );
                    int y = (int)(ViewScreenPos.Y + tranlsatedPoint.Y );
                    drawPoints[i2] = new Vector2() { X = x, Y = y };
                }
                DrawShapes[i] = new Shape() { Points = drawPoints, Color = shape.Color };
            }
            AddOutline(camera);
        }

        void AddOutline(Camera camera)
        {
            _outlineShapes = null;
            _blend = 0;
            _detail = 0;
            _blend3D = 0;
            if (_body == null)
                return;
            double ppm = TrueScaleOutline.PixelsPerMetre(camera.ZoomLevel) * camera.PerspectiveScale(WorldPosition_m);
            double blend = TrueScaleOutline.Blend(_bodyLengthM, ppm, TrueScaleOutline.MissileMinLengthPx);
            if (blend <= 0)
                return;
            _blend = blend;
            var h = _headingSource?.Invoke();
            if (h.HasValue)
                _lastHeading = h.Value;
            var centre = camera.ViewCoordinateV2_m(WorldPosition_m);

            // The generic icon fades out as the true-scale drawing fades in.
            var faded = new List<Shape>(DrawShapes.Length);
            if (blend < 1)
            {
                foreach (var s in DrawShapes)
                {
                    var c = s.Color;
                    c.A = TrueScaleOutline.ScaleAlpha(c.A, 1 - blend);
                    faded.Add(new Shape { Points = s.Points, Color = c });
                }
            }
            DrawShapes = faded.ToArray();

            var outline = new List<Shape>(2)
            {
                new Shape
                {
                    Points = TrueScaleOutline.ToScreen(_body, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltScaleY, camera.Roll),
                    Color = new SDL.Color { R = _tint.r, G = _tint.g, B = _tint.b, A = TrueScaleOutline.ScaleAlpha(255, blend) },
                },
            };
            if (_bodyFlame != null)
            {
                outline.Add(new Shape
                {
                    Points = TrueScaleOutline.ToScreen(_bodyFlame, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltScaleY, camera.Roll),
                    Color = new SDL.Color { R = 255, G = 150, B = 40, A = TrueScaleOutline.ScaleAlpha(220, blend) },
                });
            }
            _outlineShapes = outline.ToArray();

            _cos = Math.Cos(_lastHeading + camera.Azimuth);
            _sin = Math.Sin(_lastHeading + camera.Azimuth);
            _ppm = ppm;
            _yScale = camera.TiltScaleY;
            (_rollSin, _rollCos) = Math.SinCos(camera.Roll);
            _cx = centre.X;
            _cy = centre.Y;
            _detail = HullDetail.Blend(_bodyLengthM * ppm);

            double lengthPx = _bodyLengthM * ppm;
            if (lengthPx >= MapLod.MissileModelMinPx
                && camera.IsOnScreen((float)(centre.X - 2 * lengthPx), (float)(centre.Y - 2 * lengthPx), (float)(4 * lengthPx), (float)(4 * lengthPx), 0))
            {
                _blend3D = Math.Clamp((lengthPx - MapLod.MissileModelMinPx) / (0.25 * MapLod.MissileModelMinPx), 0, 1);
                _model ??= MissileModel.WithPlume(_body, _plumeLengthM);
                var (lx, ly) = camera.TurnByAzimuth(_light?.DirectionFrom(WorldPosition_m) ?? (0, 0));
                _model3D ??= new ShipModelRenderer();
                _model3D.Build(_model, _lastHeading + camera.Azimuth, ppm, centre.X, centre.Y, camera.TiltRad, lx, ly,
                    (170, 174, 182), _tint, (float)_blend3D, roll: camera.Roll);
                TrueScaleOutline.FadeShapes(_outlineShapes, 1 - _blend3D);
            }

            _mesh ??= HullMesh.For(_body);
            _meshVertices ??= new SDL.Vertex[_mesh.VertexCount];
            float alpha = (float)blend;
            for (int i = 0; i < _mesh.VertexCount; i++)
            {
                var (r, g, b) = HullShading.Colour(_mesh.Shade[i], _tint);
                _meshVertices[i] = new SDL.Vertex
                {
                    Position = ToScreen(_mesh.Positions[2 * i], _mesh.Positions[2 * i + 1]),
                    Color = new SDL.FColor { R = r, G = g, B = b, A = alpha },
                };
            }

            if (_detail <= 0)
                return;
            _spine ??= HullDetail.Spine(_body);
            if (_parts == null || _parts.Count == 0)
                return;
            _partVertices ??= new SDL.Vertex[_parts.Count][];
            float partAlpha = (float)(blend * _detail);
            for (int p = 0; p < _parts.Count; p++)
            {
                var part = _parts[p];
                var mesh = PartMesh.For(part);
                var verts = _partVertices[p] ??= new SDL.Vertex[mesh.VertexCount];
                for (int i = 0; i < verts.Length; i++)
                {
                    var (r, g, b) = ExternalPartShading.Colour(part.Kind, mesh.Shade[i], mesh.Lip[i]);
                    verts[i] = new SDL.Vertex
                    {
                        Position = ToScreen(mesh.Positions[2 * i], mesh.Positions[2 * i + 1]),
                        Color = new SDL.FColor { R = r, G = g, B = b, A = partAlpha },
                    };
                }
            }
        }

        // A missile-frame point (metres, +X nose, +Y port) on screen; the screen's Y runs down (see TrueScaleOutline.ToScreen).
        SDL.FPoint ToScreen(double x, double y)
        {
            double vx = x * _cos - y * _sin, vy = (x * _sin + y * _cos) * _yScale;
            return new SDL.FPoint
            {
                X = (float)(_cx + (vx * _rollCos - vy * _rollSin) * _ppm),
                Y = (float)(_cy - (vx * _rollSin + vy * _rollCos) * _ppm),
            };
        }

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            base.Draw(rendererPtr, camera);
            if (_outlineShapes == null)
                return;
            DrawTrueScale(rendererPtr, camera);
            var iconShapes = DrawShapes;
            DrawShapes = _outlineShapes;
            base.Draw(rendererPtr, camera);
            DrawShapes = iconShapes;
        }

        // The shaded casing, its seams and spine, and the outside parts over it, as the ship icon draws a hull.
        void DrawTrueScale(IntPtr renderer, Camera camera)
        {
            if (_mesh == null || _meshVertices == null)
                return;
            SDL.GetRenderDrawBlendMode(renderer, out var oldMode);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            if (_blend3D < 1)
            {
                SDL.RenderGeometry(renderer, IntPtr.Zero, _meshVertices, _meshVertices.Length, _mesh.Indices, _mesh.Indices.Length);
                if (_detail > 0)
                {
                    double a = _blend * _detail;
                    DrawSegments(renderer, camera, _seams, (28, 30, 36), TrueScaleOutline.ScaleAlpha(140, a));
                    DrawSegments(renderer, camera, _spine, (190, 196, 206), TrueScaleOutline.ScaleAlpha(55, a));
                    DrawParts(renderer, camera);
                }
            }
            if (_blend3D > 0)
                _model3D!.Draw(renderer);
            SDL.SetRenderDrawBlendMode(renderer, oldMode);
        }

        void DrawParts(IntPtr renderer, Camera camera)
        {
            if (_parts == null || _partVertices == null)
                return;
            byte edgeAlpha = TrueScaleOutline.ScaleAlpha(200, _blend * _detail);
            for (int p = 0; p < _parts.Count; p++)
            {
                var part = _parts[p];
                var verts = _partVertices[p];
                if (verts == null || verts.Length < 3)
                    continue;
                var triangles = PartMesh.For(part).Indices;
                SDL.RenderGeometry(renderer, IntPtr.Zero, verts, verts.Length, triangles, triangles.Length);
                var (r, g, b) = ExternalPartColours.Edge(part.Kind);
                SDL.SetRenderDrawColor(renderer, r, g, b, edgeAlpha);
                PolylineBatch.Begin(renderer, camera);
                var poly = part.PolygonM;
                int n = poly.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    var u = ToScreen(poly[2 * i], poly[2 * i + 1]);
                    var v = ToScreen(poly[2 * j], poly[2 * j + 1]);
                    PolylineBatch.Add(u.X, u.Y, v.X, v.Y);
                }
                PolylineBatch.Flush();
            }
        }

        // Missile-frame line segments as x0,y0,x1,y1 quads.
        void DrawSegments(IntPtr renderer, Camera camera, IReadOnlyList<double>? segments, (byte r, byte g, byte b) colour, byte alpha)
        {
            if (segments == null || alpha == 0)
                return;
            SDL.SetRenderDrawColor(renderer, colour.r, colour.g, colour.b, alpha);
            PolylineBatch.Begin(renderer, camera);
            for (int i = 0; i + 3 < segments.Count; i += 4)
            {
                var u = ToScreen(segments[i], segments[i + 1]);
                var v = ToScreen(segments[i + 2], segments[i + 3]);
                PolylineBatch.Add(u.X, u.Y, v.X, v.Y);
            }
            PolylineBatch.Flush();
        }

    }


    /// <summary>
    /// A burst of kinetic rounds in flight: a short tracer streak, a fixed length on screen at any zoom, trailing
    /// behind the salvo along its velocity, in the owner-relation tint. The rounds are millimetres to centimetres
    /// across, so there is no true-scale outline to grow into.
    /// </summary>
    public class KineticSalvoIcon : Icon
    {
        /// <summary>Length of the tracer on screen, pixels.</summary>
        public const double TracerLengthPx = 10;

        readonly Vector3 _velocity;
        readonly SDL.Color _colour;

        public KineticSalvoIcon(IPosition position, Pulsar4X.Api.KineticSalvoView salvo, (byte r, byte g, byte b) tint) : base(position)
        {
            _velocity = new Vector3(salvo.VelocityMs.X, salvo.VelocityMs.Y, salvo.VelocityMs.Z);
            _colour = new SDL.Color { R = tint.r, G = tint.g, B = tint.b, A = 255 };
        }

        /// <summary>
        /// The tracer's tail on screen: <paramref name="lengthPx"/> back from <paramref name="headPx"/>, away from
        /// <paramref name="aheadPx"/> (where the salvo will be a moment later). With no screen motion to go by it
        /// trails straight down.
        /// </summary>
        public static Vector2 TracerTail(Vector2 headPx, Vector2 aheadPx, double lengthPx)
        {
            double dx = aheadPx.X - headPx.X, dy = aheadPx.Y - headPx.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12 || !double.IsFinite(len))
                return new Vector2(headPx.X, headPx.Y + lengthPx);
            return new Vector2(headPx.X - dx / len * lengthPx, headPx.Y - dy / len * lengthPx);
        }

        public override void OnPhysicsUpdate()
        {
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            var position = WorldPosition_m;
            ViewScreenPos = camera.ViewCoordinate_m(position);
            var head = camera.ViewCoordinateV2_m(position);
            var ahead = camera.ViewCoordinateV2_m(position + _velocity);
            DrawShapes = new[]
            {
                new Shape { Points = new[] { TracerTail(head, ahead, TracerLengthPx), head }, Color = _colour },
            };
        }
    }

    public class BeamIcon : Icon
    {
        Vector3 _start;
        Vector3 _end;
        bool _hasEndpoints;

        /// <summary>Snapshot constructor: the endpoints travel in the BeamView and the icon is
        /// rebuilt on each per-tick push.</summary>
        public BeamIcon(Pulsar4X.Api.BeamView beam, IPosition position) : base(position)
        {
            _start = new Vector3(beam.StartPosition.X, beam.StartPosition.Y, beam.StartPosition.Z);
            _end = new Vector3(beam.EndPosition.X, beam.EndPosition.Y, beam.EndPosition.Z);
            _hasEndpoints = true;
        }

        public BeamIcon(Vector3 position_m) : base(position_m)
        {
        }

        public override void OnPhysicsUpdate()
        {
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            if (!_hasEndpoints) return;

            var p0 = camera.ViewCoordinate_m(_start);
            var p1 = camera.ViewCoordinate_m(_end);

            DrawShapes = new Shape[1];
            var s1 = new Shape();
            s1.Points = new Vector2[2];
            s1.Points[0] = new Vector2() {X = p0.X, Y = p0.Y};
            s1.Points[1] = new Vector2() {X = p1.X, Y = p1.Y};
            var clr = new SDL.Color()
            {
                R = 200,
                G = 0,
                B = 0,
                A = 255
            };
            s1.Color = clr;
            DrawShapes[0] = s1;
        }
    }
}
