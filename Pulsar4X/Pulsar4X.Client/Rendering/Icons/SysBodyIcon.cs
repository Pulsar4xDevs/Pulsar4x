using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Api.Surfaces;
using Pulsar4X.Orbital;
using SDL3;
using Pulsar4X.Input;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client
{
    class SysBodyIcon : Icon, IPointerHandler, IShape, IInteractable
    {
        BodyKind _bodyType;
        double _bodyRadiusAU;
        // The true radius on screen, pixels, and the drawn one (never under the icon's least size); in double, since at building scale
        // a planet is 1e8 px across and a float's step there moves the colony's pad by pixels (stitched shuttle flight 1223).
        double _viewRadius, _drawRadius;
        Random _rng;
        int _entityId;
        string _sysId;
        readonly MapLight? _light;
        // The body's unlit colour (BodyColour), and the lit disc's vertices, reused each frame.
        readonly (byte r, byte g, byte b) _colour;
        readonly SDL.Vertex[] _discVertices = new SDL.Vertex[LitDisc.Segments + 1];
        // The generated surface's inputs (null when the snapshot has none), the spin, and the air for the rim.
        readonly BodySurfaceParams? _surface;
        // A premade picture and land/sea mask from the body's blueprint (absolute paths), or null.
        readonly string? _texturePath;
        readonly string? _maskPath;
        readonly double _daySeconds;
        readonly double _axialTiltRad;
        readonly double _poleAzimuthRad;
        readonly double _pressureAtm;
        readonly LimbHaze _haze;
        readonly RingDrawer? _rings;
        readonly (byte r, byte g, byte b) _rimColour;
        SphereDrawer? _drawer;
        SpherePatch? _patch;
        float[]? _lumps;
        // The close-up detail tiles: of the generated look, and of the premade picture (an Earth-like body's only).
        BodyDetailTiles? _detailTiles, _photoTiles;
        // The close-up tiles of its clouds alone.
        BodyDetailTiles? _cloudTiles;
        // When the close-up detail textures were first drawn (they fade in from then), seconds on CloudClock; -1 before.
        double _groundShownAt = -1;
        // When the whole-sphere cloud texture was first drawn (it fades in from then), seconds on CloudClock; -1 before.
        double _cloudsShownAt = -1;
        static readonly System.Diagnostics.Stopwatch CloudClock = System.Diagnostics.Stopwatch.StartNew();
        // A comet's coma and tails (null for other bodies), and whether its orbit runs retrograde (the dust tail bends the other way).
        readonly CometTail? _cometTail;
        readonly bool _retrograde;

        /// <summary>The level of detail drawn last frame (for the autotest and the tests).</summary>
        public BodyLod LastLod { get; private set; }

        /// <summary>
        /// Takes over the drawn state of the icon this one replaces when the body's snapshot was re-pushed (every clock advance
        /// for a planet with a colony): the whole-sphere clouds' fade-in start and the close-up detail tiles, so the clouds and
        /// detail do not vanish and fade in again each tick. Only when the surface itself is unchanged.
        /// </summary>
        internal void KeepDrawnStateFrom(SysBodyIcon old)
        {
            _colonyPatches = old._colonyPatches;
            old._colonyPatches = new();
            if (!Equals(_surface, old._surface) || _texturePath != old._texturePath || _maskPath != old._maskPath)
                return;
            _cloudsShownAt = old._cloudsShownAt;
            _detailTiles = old._detailTiles;
            _photoTiles = old._photoTiles;
            old._detailTiles = null;
            old._photoTiles = null;
            _cloudTiles = old._cloudTiles;
            old._cloudTiles = null;
            _groundShownAt = old._groundShownAt;
            // The ground as last built, and where its water and clouds are: worked out again only where the view of it has changed.
            _patch = old._patch;
            old._patch = null;
            _waterAt = old._waterAt;
            _coverAt = old._coverAt;
        }

        /// <summary>When the whole-sphere clouds started fading in (seconds on the cloud clock), -1 before they showed; for the tests.</summary>
        internal double CloudsShownAt => _cloudsShownAt;

        /// <summary>Marks the clouds as shown since <paramref name="seconds"/> on the cloud clock; for the tests.</summary>
        internal void SetCloudsShownAt(double seconds) => _cloudsShownAt = seconds;

        public byte Priority { get { return 100; } }

        /// <summary>The body's true radius on screen last frame, pixels.</summary>
        public double TrueRadiusPx => _viewRadius;
        public double WorldRadiusM => Distance.AuToMt(_bodyRadiusAU);

        /// <summary>The surface air pressure, atm (0 airless).</summary>
        internal double PressureAtm => _pressureAtm;

        /// <summary>The body's surface gravity, m/s^2 (0 with no mass known).</summary>
        internal double GravityMps2 { get; }

        /// <summary>Planetary traffic 1222: the body as drawn now (centre and radius on screen, its axes in the view, spin and axial
        /// tilt included), for drawing things round it in its own frame (<see cref="PlanetFrame"/>), seen on a colony's ground from the
        /// camera's eye over it (<see cref="Camera.SurfaceEyeFrom"/>, in radii).</summary>
        internal PlanetFrame Frame(Camera camera)
        {
            var (centre, _) = camera.SphereOnScreen(WorldPosition_m);
            var (lwx, lwy) = _light?.DirectionFrom(WorldPosition_m) ?? (0, 0);
            double radiusM = WorldRadiusM;
            var eye = radiusM > 0 ? camera.SurfaceEyeFrom(WorldPosition_m).Scaled(1 / radiusM) : SurfaceEye.None;
            return new PlanetFrame(centre.X, centre.Y, _viewRadius, Axes(lwx, lwy, camera), eye);
        }

        public SysBodyIcon(EntitySnapshot entity, string systemId, IPosition position, double bodyRadiusAU, MapLight? light = null)
            : base(position)
        {
            _bodyType = entity.Kind;
            _light = light;
            var body = entity.GetView<BodyView>();
            var air = entity.GetView<AtmosphereView>();
            _colour = BodyColour.For(entity.Kind, body, air);
            var surfaceView = entity.GetView<BodySurfaceView>();
            _surface = surfaceView?.Params;
            _texturePath = surfaceView?.TexturePath;
            _maskPath = surfaceView?.MaskPath;
            _daySeconds = body?.DayLength.TotalSeconds ?? 0;
            _axialTiltRad = (body?.AxialTiltDegrees ?? 0) * Math.PI / 180;
            _poleAzimuthRad = (body?.PoleAzimuthDeg ?? 0) * Math.PI / 180;
            _pressureAtm = air?.PressureAtm ?? 0;
            if (entity.GetView<MassVolumeView>() is { RadiusMetres: > 0 } mass)
                GravityMps2 = UniversalConstants.Science.GravitationalConstant * mass.MassKg / (mass.RadiusMetres * mass.RadiusMetres);
            _rimColour = RimColour(_surface, air);
            _haze = HazeFor(_surface, body, _pressureAtm, Distance.AuToMt(bodyRadiusAU), _rimColour);
            if (surfaceView?.Rings is { } rings && bodyRadiusAU > 0)
                _rings = new RingDrawer(rings, Distance.AuToMt(bodyRadiusAU));
            _bodyRadiusAU = bodyRadiusAU;
            _entityId = entity.Id;
            _sysId = systemId;
            _rng = new Random(_entityId); //use entity id as a seed for psudoRandomness.
            if (_bodyType == BodyKind.Comet)
            {
                _cometTail = new CometTail();
                _retrograde = Math.Cos(entity.GetView<OrbitView>()?.InclinationRad ?? 0) < 0;
            }

            BuildShape();
        }

        void BuildShape()
        {
            switch (_bodyType)
            {
                case BodyKind.Asteroid:
                    Asteroid();
                    break;
                case BodyKind.Planet:
                    Terestrial();
                    break;
                default:
                    Unknown();
                    break;
            }

        }

        public bool OnPointerUp(SDL.Event sevent)
        {
            if (_state == null)
                return false;
            var state = _state!;

            if (sevent.Button.Button == 1)
                state.EntityClicked(_entityId, _sysId, MouseButtons.Primary);
            else if (sevent.Button.Button == 3)
            {
                state.EntityClicked(_entityId, _sysId, MouseButtons.Alt);
                state.RequestMapContextMenu(_entityId);
            }
            return true;
        }

        public bool Contains(System.Drawing.PointF point)
        {
            double dx = _screenCentre.X - point.X, dy = _screenCentre.Y - point.Y;
            return Math.Sqrt(dx * dx + dy * dy) <= Scale * 100;
        }

        void Terestrial()
        {
            short segments = 32;
            var points = CreatePrimitiveShapes.Circle(0, 0, 100, segments);


            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }

        void Asteroid()
        {
            double vertDiameter = _rng.Next(50, 100);
            double horDiameter = _rng.Next(50, 100);
            int segments = _rng.Next(8, 32);
            int jagMax = _rng.Next(5, 8);
            int jagMin = _rng.Next(4, jagMax);

            var points = CreatePrimitiveShapes.CreateArc(0, 0, horDiameter, vertDiameter, 0, Math.PI * 2, segments);
            AsteroidShape.JagTowardCenterAndClose(points, segments, () => _rng.Next(jagMin, jagMax));
            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }

        void Unknown()
        {

            short segments = 24;
            var points = CreatePrimitiveShapes.Circle(0, 0, 100, segments);
            SDL.Color colour = new SDL.Color() { R = _colour.r, G = _colour.g, B = _colour.b, A = 255 };
            Shapes.Add(new Shape() { Color = colour, Points = points });
        }


        protected override Orbital.Vector2 ScreenAt(Camera camera) => camera.SphereOnScreen(WorldPosition_m).Centre;

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            (_screenCentre, double scale) = camera.SphereOnScreen(WorldPosition_m);
            _viewRadius = _bodyRadiusAU * camera.ZoomLevel * scale;
            var bodyType = UserOrbitSettings.FromBodyKind(_bodyType);
            float minPixels = _state == null
                ? UserOrbitSettings.DefaultIconMinPixels(bodyType)
                : UserOrbitSettings.IconMinPixelsFor(_state.UserOrbitSettingsMtx, bodyType);
            _drawRadius = Math.Max(_viewRadius, minPixels);
            Scale = (float)_drawRadius * 0.01f;
            base.OnFrameUpdate(matrix, camera);
        }

        // The centre on screen last frame, in double (ViewScreenPos saturates at int range).
        Orbital.Vector2 _screenCentre;

        /// <summary>From this drawn radius a disc's fan or a mesh would lose its float precision and the air rim's 64 sides would
        /// show: every body is a <see cref="SpherePatch"/> (in its mean colour until a texture is ready), and the rim is left out.</summary>
        public const double HugeRadiusPx = 20000;

        /// <summary>The screen direction toward the star, from its world direction (lwx, lwy) in the map plane, under the camera
        /// tilt; unit length, (0, 0) with no star. Screen Y runs down.</summary>
        static (double x, double y) LightOnScreen(double lwx, double lwy, double viewTilt, double azimuth, double roll)
        {
            var (vx, vy, _) = MapFrames.WorldToView(lwx, lwy, 0, viewTilt, azimuth, roll);
            double len = Math.Sqrt(vx * vx + vy * vy);
            return len > 0 ? (vx / len, -vy / len) : (0, 0);
        }

        /// <summary>The air's colour at the limb: cloud-yellow under a very thick air (Venus), orange haze on a cold thick one
        /// (Titan), blue over a sea (Earth), pale dusty tan otherwise (Mars); a giant's is its own colour, lightened.</summary>
        static (byte r, byte g, byte b) RimColour(BodySurfaceParams? surface, AtmosphereView? air)
        {
            if (surface?.Style is SurfaceStyle.GasGiant)
                return (236, 220, 190);
            if (surface?.Style is SurfaceStyle.IceGiant)
                return (190, 230, 245);
            double p = air?.PressureAtm ?? 0;
            if (p > 10)
                return (236, 222, 170);
            if (p > 1 && (air?.SurfaceTemperatureC ?? 0) < -150)
                return (214, 156, 84);
            if (air is { Hydrosphere: true } && air.HydrosphereExtentPercent > 0)
                return (120, 170, 255);
            return (214, 180, 150);
        }

        /// <summary>Air thin enough to leave out of the rim (verify by eye).</summary>
        public const double RimMinPressureAtm = 0.01;

        /// <summary>Earth's air's scale height, km, at 288 K and 1 g; others scale by temperature over gravity.</summary>
        public const double EarthScaleHeightKm = 8.5;

        /// <summary>The air's haze at the limb for a rocky body with air enough for a rim (map-zoom item 8); none otherwise.</summary>
        static LimbHaze HazeFor(BodySurfaceParams? surface, BodyView? body, double pressureAtm, double radiusM, (byte r, byte g, byte b) colour)
        {
            if (surface == null || surface.Style is SurfaceStyle.Small or SurfaceStyle.GasGiant or SurfaceStyle.IceGiant
                || pressureAtm <= RimMinPressureAtm || body == null || !(radiusM > 0))
                return default;
            double g = body.GravityMetresPerSec2 > 0.1 ? body.GravityMetresPerSec2 : 9.81;
            double kelvin = Math.Max(30, body.SurfaceTemperatureC + 273.15);
            double heightKm = EarthScaleHeightKm * (kelvin / 288) / (g / 9.81);
            float alpha = (float)Math.Clamp(0.45 + 0.15 * Math.Log10(pressureAtm), 0.1, 0.8);
            return new LimbHaze(true, colour, heightKm * 1000 / radiusM, alpha);
        }

        /// <summary>The body's spin now, radians (<see cref="BodySpin.SpinAt"/>): its local clock against the star's direction
        /// (<paramref name="lwx"/>, <paramref name="lwy"/>); 0 with no day length, game time or star.</summary>
        double Spin(double lwx, double lwy)
        {
            if (_daySeconds <= 0 || _state?.GameClient?.Galaxy.Time is not { } clock)
                return 0;
            return BodySpin.SpinAt(Rendering.MapDisplayClock.Shared.Now(clock), _daySeconds, _axialTiltRad, _poleAzimuthRad, lwx, lwy);
        }

        /// <summary>The body's axes in the view for this frame.</summary>
        BodyAxes Axes(double lwx, double lwy, Camera camera)
            => MapFrames.BodyAxesInView(Spin(lwx, lwy), _axialTiltRad, camera.TiltRad, camera.Azimuth, _poleAzimuthRad, camera.Roll);

        /// <summary>The colour for discs and dots: the surface's mean colour once worked out, else the colour rule's.</summary>
        (byte r, byte g, byte b) MeanColour()
            => _surface != null ? BodySurfaceCache.Shared.TryMeanColour(_surface, _maskPath) ?? _colour : _colour;

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            DrawBody(rendererPtr, camera);
            _cometTail?.DrawComaOver(rendererPtr);
        }

        void DrawBody(IntPtr rendererPtr, Camera camera)
        {
            if (DrawShapes == null || DrawShapes.Length == 0)
                return;

            // True pixel radius. A planet at the zoom cap is millions of pixels across: from MapLod.PatchMinPx a round body is a
            // SpherePatch over the window only (positions stay small and in double until the end), and from HugeRadiusPx every
            // body is. Below: a dot, a lit disc, or a textured sphere (MapLod).
            double radius = _drawRadius;
            // The centre in double (ViewScreenPos saturates at int range): a far body's huge radius round a saturated centre
            // would cover the window (StarIcon.Draw).
            var (centre, _) = camera.SphereOnScreen(WorldPosition_m);
            double cx = centre.X;
            double cy = centre.Y;
            int viewW = (int)camera.ViewPortSize.X;
            int viewH = (int)camera.ViewPortSize.Y;
            // A comet's coma and tails go under the nucleus, and show even when the nucleus itself is off screen.
            if (_cometTail != null && radius < HugeRadiusPx && _light?.NearestStar(WorldPosition_m) is { } star)
                _cometTail.Draw(rendererPtr, camera, WorldPosition_m, star, _retrograde, cx, cy, radius);
            if (radius <= 0
                || cx + radius < 0 || cy + radius < 0
                || cx - radius > viewW || cy - radius > viewH)
                return;

            var lod = MapLod.ForBody(radius);
            LastLod = lod;
            var (lwx, lwy) = _light?.DirectionFrom(WorldPosition_m) ?? (0, 0);
            double viewTilt = camera.TiltRad;

            if (lod >= BodyLod.Sphere && _surface != null && DrawSphere(rendererPtr, lod, cx, cy, radius, viewW, viewH, (lwx, lwy), camera))
                return;

            if (radius >= HugeRadiusPx)
            {
                // No texture yet, or no surface: the patch in the mean colour (with the detail noise).
                _patch ??= new SpherePatch();
                var lightView = MapFrames.WorldToView(lwx, lwy, 0, viewTilt, camera.Azimuth, camera.Roll);
                var hugeAxes = Axes(lwx, lwy, camera);
                _patch.Draw(rendererPtr, IntPtr.Zero, 0, cx, cy, radius, viewW, viewH, hugeAxes, lightView, MeanColour(),
                    haze: _haze);
                DrawColonies(rendererPtr, cx, cy, radius, viewW, viewH, hugeAxes, lightView, camera);
                return;
            }

            if (_bodyType == BodyKind.Asteroid)
            {
                // Filled irregular polygon, then the outline on top. Closing the path
                // (see AsteroidShape) keeps the start and end of the ring together.
                var asteroid = DrawShapes[0];
                if (asteroid.Points != null && asteroid.Points.Length > 2)
                {
                    var (r, g, b) = MeanColour();
                    SDL.SetRenderDrawColor(rendererPtr, r, g, b, 255);
                    DrawPrimitive.FillPolygon(rendererPtr, asteroid.Points, viewW, viewH);
                }
                base.Draw(rendererPtr, camera);
                return;
            }

            // A dot under BodyDiscMinPx is not worth shading: flat, in the day side's colour.
            var (lx, ly) = lod == BodyLod.Dot ? (0.0, 0.0) : LightOnScreen(lwx, lwy, viewTilt, camera.Azimuth, camera.Roll);
            bool discRings = _rings != null && lod != BodyLod.Dot;
            if (discRings)
            {
                var ringAxes = MapFrames.BodyAxesInView(0, _axialTiltRad, viewTilt, camera.Azimuth, _poleAzimuthRad, camera.Roll);
                _rings!.Prepare(cx, cy, radius, ringAxes, MapFrames.WorldToView(lwx, lwy, 0, viewTilt, camera.Azimuth, camera.Roll));
                _rings.DrawBack(rendererPtr);
            }
            LitDisc.Fill(_discVertices, cx, cy, radius, lx, ly, MeanColour());
            SDL.RenderGeometry(rendererPtr, IntPtr.Zero, _discVertices, _discVertices.Length, LitDisc.Indices, LitDisc.Indices.Length);
            if (discRings)
                _rings!.DrawFront(rendererPtr);
        }

        /// <summary>How much of the close-up detail tile shows at a drawn radius: none while a texel of the fine texture is
        /// up to about 1.4 px, all from 4 px (map-zoom item 7).</summary>
        public static double DetailTileWeight(double radiusPx)
        {
            double t = Math.Clamp((Math.Log2(2 * Math.PI * radiusPx / MapLod.FineTextureWidth) - 0.5) / 1.5, 0, 1);
            return t * t * (3 - 2 * t);
        }

        // The detail tile's place for this view.
        static DetailBounds TileBounds(double cx, double cy, double radius, int viewW, int viewH, in BodyAxes axes, double maxHalfDeg)
        {
            var (bx, by, bz) = SpherePatch.ScreenToBody(viewW / 2.0, viewH / 2.0, cx, cy, radius, axes);
            double lat = Math.Asin(Math.Clamp(bz, -1, 1)) * 180 / Math.PI, lon = Math.Atan2(by, bx) * 180 / Math.PI;
            double halfAngle = Math.Min(60, 0.5 * Math.Sqrt((double)viewW * viewW + (double)viewH * viewH) / radius * 180 / Math.PI);
            return BodyDetailTiles.BoundsFor(lat, lon, halfAngle, maxHalfDeg);
        }

        // Map-zoom item 7: the surface's detail tile round the middle of the view, faded in with the zoom. A rocky or small body's
        // generated look only; an Earth-like body's (clouds, or a land/sea mask) also of its premade picture, with a fine coast
        // (Earth detail job).
        (DetailOverlay under, DetailOverlay over) DetailTiles(IntPtr renderer, double cx, double cy, double radius, int viewW, int viewH, in BodyAxes axes,
            bool generated)
        {
            double weight = DetailTileWeight(radius);
            if (weight <= 0 || _surface is not { Style: SurfaceStyle.Rocky or SurfaceStyle.Small } surfaceParams)
                return (default, default);
            bool earthLike = CloudField.Has(surfaceParams) || _maskPath != null;
            if (!generated && (_maskPath == null || _texturePath == null))
                return (default, default);
            var bounds = TileBounds(cx, cy, radius, viewW, viewH, axes, earthLike || !generated ? EarthDetail.MaxHalfDeg : 45);
            var coast = _maskPath != null ? EarthDetail.TryCoast(_maskPath, surfaceParams.Seed) : null;
            if (!generated)
            {
                if (coast == null || EarthDetail.TryPhoto(_texturePath!) is not { } photo)
                    return (default, default);
                _photoTiles ??= new BodyDetailTiles(EarthDetail.TileSize);
                return _photoTiles.Get(renderer, b => EarthDetail.FillPhoto(photo, coast, b), bounds, weight);
            }
            if (BodySurfaceCache.Shared.TrySurface(surfaceParams, _maskPath) is not { } surface)
                return (default, default);
            if (!earthLike)
            {
                _detailTiles ??= new BodyDetailTiles();
                return _detailTiles.Get(renderer, surface, bounds, weight);
            }
            if (_maskPath != null && coast == null)
                return (default, default);
            _detailTiles ??= new BodyDetailTiles(EarthDetail.TileSize);
            return _detailTiles.Get(renderer, b => EarthDetail.FillGenerated(surface, coast, b), bounds, weight);
        }

        /// <summary>
        /// How much of the clouds shows with <paramref name="viewM"/> metres of ground from the top of the window to the bottom: all from
        /// 150 km, none within 15 km, where the camera is down under them (a colony's pad, a ferry lifting off).
        /// </summary>
        public static double CloudShow(double viewM) => viewM > 0 ? PlanetaryTraffic.Smooth(Math.Log10(viewM / 15e3)) : 0;

        // Close-up ground detail 1224: what the patch lays its detail textures by. The kinds of ground are read from the body's own surface
        // (or its fine coast), never changed.
        Func<double, double, double, float>? _waterAt, _coverAt;

        GroundLook GroundLookFor(IntPtr renderer, double radius)
        {
            double weight = GroundDetail.Weight(radius, MapLod.FineTextureWidth);
            if (_surface is not { Style: SurfaceStyle.Rocky or SurfaceStyle.Small } surface)
                return default;
            var family = GroundDetail.FamilyOf(SurfaceKind.Rock, _pressureAtm);
            // Asked for before it shows, so it is ready when it does.
            var ground = GroundDetail.TryTexture(family, renderer);
            if (weight <= 0 || ground == IntPtr.Zero)
                return default;
            if (surface.HydroExtentPercent > 0 && _waterAt == null)
            {
                if (_maskPath != null && EarthDetail.TryCoast(_maskPath, surface.Seed) is { } coast)
                    _waterAt = (x, y, z) => coast.IsLand(x, y, z, 8) ? 0 : 1;
                else if (_maskPath == null && BodySurfaceCache.Shared.TrySurface(surface) is { } made)
                    _waterAt = (x, y, z) => GroundDetail.FamilyOf(made.SampleAt(x, y, z).Kind, _pressureAtm) == GroundFamily.Ocean ? 1 : 0;
                else
                    return default;
            }
            if (CloudField.Has(surface) && _coverAt == null)
            {
                var clouds = CloudField.For(surface.Seed);
                _coverAt = (x, y, z) => clouds.At(x, y, z, 0).cover;
            }
            if (_groundShownAt < 0)
                _groundShownAt = CloudClock.Elapsed.TotalSeconds;
            weight *= Math.Clamp((CloudClock.Elapsed.TotalSeconds - _groundShownAt) / BodyDetailTiles.FadeSeconds, 0, 1);
            return new GroundLook(ground, GroundDetail.TryTexture(GroundFamily.Ocean, renderer), GroundDetail.TryTexture(GroundFamily.Cloud, renderer),
                (float)weight, _waterAt, _coverAt);
        }

        /// <summary>The textured sphere (and its air); false when no texture is ready yet, so the caller draws a disc.</summary>
        bool DrawSphere(IntPtr renderer, BodyLod lod, double cx, double cy, double radius, int viewW, int viewH, (double x, double y) light,
            Camera camera)
        {
            var cache = BodySurfaceCache.Shared;
            // The premade picture when the setting allows and the file loads; until it does, or without one, the generated look.
            var texture = IntPtr.Zero;
            int texWidth = MapLod.FineTextureWidth;
            if (_texturePath != null && (_state?.GameSettings.MapPhotoTextures ?? true) && !cache.FileFailed(_texturePath))
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, texWidth, _texturePath), renderer);
            bool generated = texture == IntPtr.Zero;
            if (texture == IntPtr.Zero)
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, texWidth = MapLod.TextureWidth(lod), Mask: _maskPath), renderer);
            if (texture == IntPtr.Zero && lod == BodyLod.FineSphere)
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, texWidth = MapLod.SphereTextureWidth, Mask: _maskPath), renderer);
            if (texture == IntPtr.Zero)
                return false;

            bool small = _surface!.Style == SurfaceStyle.Small;
            _drawer ??= new SphereDrawer();
            var axes = Axes(light.x, light.y, camera);
            var lightView = MapFrames.WorldToView(light.x, light.y, 0, camera.TiltRad, camera.Azimuth, camera.Roll);
            // Rings (item 6): the far half under the planet, the near half over it; their shadow on the planet, its on them.
            var shade = default(SurfaceShade);
            bool rings = _rings != null && radius < HugeRadiusPx;
            if (rings)
            {
                var ringAxes = MapFrames.BodyAxesInView(0, _axialTiltRad, camera.TiltRad, camera.Azimuth, _poleAzimuthRad, camera.Roll);
                _rings!.Prepare(cx, cy, radius, ringAxes, lightView);
                _rings.DrawBack(renderer);
                if (lightView != (0, 0, 0))
                    shade = new SurfaceShade(ringAxes.Z, lightView, _rings.Profile);
            }
            // A lumpy small body keeps its mesh until it is huge on screen; then it is drawn round, a few km of ground filling the window.
            if (!small && radius >= MapLod.PatchMinPx || radius >= HugeRadiusPx)
            {
                _patch ??= new SpherePatch();
                var (under, over) = DetailTiles(renderer, cx, cy, radius, viewW, viewH, axes, generated);
                // An Earth-like body's clouds over the whole sphere, faded in with the detail tiles (whose clouds are the same, finer).
                // The texture is asked for from half the radius they start at, so it is ready when they do; the first time it
                // shows it also fades in over BodyDetailTiles.FadeSeconds.
                double cloudAlpha = CloudField.Has(_surface) ? DetailTileWeight(radius) : 0;
                var clouds = IntPtr.Zero;
                if (CloudField.Has(_surface) && DetailTileWeight(2 * radius) > 0)
                    clouds = cache.TryTexture(new BodySurfaceCache.Key(_surface, CloudField.TextureWidth, Clouds: true), renderer);
                if (clouds != IntPtr.Zero && cloudAlpha > 0)
                {
                    if (_cloudsShownAt < 0)
                        _cloudsShownAt = CloudClock.Elapsed.TotalSeconds;
                    cloudAlpha *= Math.Clamp((CloudClock.Elapsed.TotalSeconds - _cloudsShownAt) / BodyDetailTiles.FadeSeconds, 0, 1);
                }
                var layer = default(CloudLayer);
                double show = WorldRadiusM > 0 ? CloudShow(viewH / radius * WorldRadiusM) : 1;
                if (clouds != IntPtr.Zero && cloudAlpha > 0 && show > 0)
                {
                    var field = CloudField.For(_surface.Seed);
                    _cloudTiles ??= new BodyDetailTiles(EarthDetail.TileSize);
                    var (cloudUnder, cloudOver) = _cloudTiles.Get(renderer, b => EarthDetail.FillClouds(field, b),
                        TileBounds(cx, cy, radius, viewW, viewH, axes, EarthDetail.MaxHalfDeg), cloudAlpha);
                    layer = new CloudLayer(clouds, (float)cloudAlpha, cloudUnder, cloudOver, (float)show);
                }
                _patch.Draw(renderer, texture, texWidth, cx, cy, radius, viewW, viewH, axes, lightView, (255, 255, 255), shade, _haze, under, over,
                    layer, GroundLookFor(renderer, radius));
            }
            else
            {
                var mesh = SphereMesh.For(MapLod.MeshSegments(radius));
                float[]? radii = null;
                if (small)
                {
                    // Lumps on the coarse mesh only: a small body's shape does not need the finer ones.
                    mesh = SphereMesh.For(MapLod.SphereSegments);
                    if (_lumps == null && cache.TrySurface(_surface, _maskPath) is { } surface)
                        _lumps = mesh.LumpyRadii(surface);
                    radii = _lumps;
                }
                _drawer.Draw(renderer, texture, mesh, radii, cx, cy, radius, axes, lightView, (255, 255, 255), shade: shade);
            }
            if (radius < HugeRadiusPx && (!small && _pressureAtm > RimMinPressureAtm || _surface.Style is SurfaceStyle.GasGiant or SurfaceStyle.IceGiant))
            {
                double width = Math.Max(1.5, radius * (0.02 + 0.01 * Math.Log10(1 + _pressureAtm)));
                float alpha = (float)Math.Clamp(0.35 + 0.1 * Math.Log10(Math.Max(_pressureAtm, 0.01)), 0.15, 0.6);
                _drawer.DrawRim(renderer, cx, cy, radius, width, _rimColour, alpha, lightView);
            }
            if (rings)
                _rings!.DrawFront(renderer);

            DrawColonies(renderer, cx, cy, radius, viewW, viewH, axes, lightView, camera);
            return true;
        }

        // Colony ground patch 1223: each colony's drawer (its buffers), by colony id; passed on to the icon that replaces this one.
        Dictionary<int, ColonyPatchRenderer> _colonyPatches = new();

        /// <summary>Colony ground patch 1223: the ground frame of a site on this body as drawn this frame, in the view
        /// (<see cref="ColonySurfaceFrame.InView"/>); the camera pinned to a colony is put on it.</summary>
        internal ColonySurfaceFrame SurfaceInView(Camera camera, double latDeg, double lonDeg)
            => ColonySurfaceFrame.InView(Frame(camera).Axes, latDeg, lonDeg, WorldRadiusM);

        /// <summary>
        /// Colony ground patch 1223, for Phase 2's shuttles: the ground frame of a site on this body now (the map's drawn time), in the
        /// world (system frame, <see cref="ColonySurfaceFrame.InWorld"/>). With <see cref="ColonySurfaceFrame.PadInWorld"/> and the body's
        /// <see cref="Icon.WorldPosition_m"/> it gives a colony's pad in world metres and its surface normal.
        /// </summary>
        internal ColonySurfaceFrame SurfaceInWorld(double latDeg, double lonDeg)
        {
            var (lwx, lwy) = _light?.DirectionFrom(WorldPosition_m) ?? (0, 0);
            return ColonySurfaceFrame.InWorld(latDeg, lonDeg, Spin(lwx, lwy), _axialTiltRad, _poleAzimuthRad, WorldRadiusM);
        }

        /// <summary>How the body turns, radians a second about its axis, system frame; zero with no day length.</summary>
        internal Vector3 TurnRadPerS
        {
            get
            {
                if (_daySeconds <= 0)
                    return Vector3.Zero;
                var (x, y, z) = BodySpin.Pole(_axialTiltRad, _poleAzimuthRad);
                return new Vector3(x, y, z) * (2 * Math.PI / _daySeconds);
            }
        }

        /// <summary>The ground colour of a colony patch on this body:the body's mean colour, a little toward dry regolith.</summary>
        (byte r, byte g, byte b) PatchGround()
        {
            var (r, g, b) = MeanColour();
            return ((byte)(0.7 * r + 0.3 * 150), (byte)(0.7 * g + 0.3 * 140), (byte)(0.7 * b + 0.3 * 125));
        }

        /// <summary>
        /// Each colony on the body at its site, turned with the surface (spin and axial tilt), on the side facing the viewer: a small
        /// square (designer-fixes item 7) far out, and, zoomed in, its ground patch with its facilities in 3D
        /// (<see cref="ColonyGroundPatch"/>, colony ground patch 1223), the one fading in as the other fades out
        /// (<see cref="ColonyGroundPatchFade"/>). Only an owned colony has a layout sent to us; another keeps its square. On a colony's
        /// ground close in, both are seen in perspective from the camera's eye over it (<see cref="Camera.SurfaceEyeFrom"/>), and a colony
        /// under that eye's horizon is left out.
        /// </summary>
        void DrawColonies(IntPtr renderer, double cx, double cy, double radius, int viewW, int viewH, in BodyAxes axes,
            (double x, double y, double z) lightView, Camera camera)
        {
            var system = _state?.GameClient?.Galaxy.GetSystem(_sysId);
            if (system == null)
                return;
            double radiusM = WorldRadiusM;
            double ppm = radiusM > 0 ? radius / radiusM : 0;
            var eye = camera.SurfaceEyeFrom(WorldPosition_m);
            foreach (var entity in system.Entities)
            {
                if (entity.GetView<ColonyView>() is not { PlanetEntityId: { } on, SiteLatitudeDeg: { } lat, SiteLongitudeDeg: { } lon } colony || on != _entityId)
                    continue;
                var frame = ColonySurfaceFrame.InView(axes, lat, lon, radiusM);
                var site = frame.OffsetM(0, 0, 0);
                if (!eye.Faces(site, radiusM))
                    continue;
                var (seenX, seenY) = eye.Seen(site);
                double sx = cx + seenX * ppm, sy = cy - seenY * ppm;
                double patchAlpha = 0;
                if (entity.GetView<ColonyLayoutView>() is { } layout && ppm > 0)
                {
                    var patch = ColonyGroundPatchCache.Shared.Get(entity.Id, layout, colony.SpaceportStyle, entity.GetView<ColonyGroundView>());
                    // How far from the site's drawn place the patch can be drawn: its reach at the largest scale it can be seen at, and
                    // what the scale's spread over its depth moves it by, at its distance across from what the eye looks at.
                    double reachM = patch.ReachM + patch.TopM, most = eye.Scale(site.Z + reachM), least = eye.Scale(site.Z - reachM);
                    double across = Math.Sqrt((site.X - eye.Look.X) * (site.X - eye.Look.X) + (site.Y - eye.Look.Y) * (site.Y - eye.Look.Y));
                    double spanPx = patch.SpanM * ppm, reachPx = (reachM * most + across * (most - least)) * ppm;
                    patchAlpha = ColonyGroundPatchFade.Alpha(spanPx, frame.Up.Z);
                    if (patchAlpha > 0 && sx + reachPx > 0 && sy + reachPx > 0 && sx - reachPx < viewW && sy - reachPx < viewH)
                    {
                        if (!_colonyPatches.TryGetValue(entity.Id, out var drawer))
                            _colonyPatches[entity.Id] = drawer = new ColonyPatchRenderer();
                        drawer.Build(patch, frame, cx, cy, ppm, lightView, PatchGround(), (float)patchAlpha, ColonyTextureAtlas.Shared.Ready, eye, viewW, viewH);
                        drawer.Draw(renderer);
                    }
                }
                byte markerAlpha = (byte)Math.Round(255 * ColonyGroundPatchFade.MarkerAlpha(patchAlpha));
                if (markerAlpha == 0 || eye.Behind(site.Z) || sx < -10 || sy < -10 || sx > viewW + 10 || sy > viewH + 10)
                    continue;
                float fx = (float)sx, fy = (float)sy;
                SDL.GetRenderDrawBlendMode(renderer, out var oldBlend);
                SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
                SDL.SetRenderDrawColor(renderer, 20, 20, 20, markerAlpha);
                SDL.RenderFillRect(renderer, new SDL.FRect { X = fx - 4, Y = fy - 4, W = 8, H = 8 });
                SDL.SetRenderDrawColor(renderer, 255, 220, 60, markerAlpha);
                SDL.RenderFillRect(renderer, new SDL.FRect { X = fx - 3, Y = fy - 3, W = 6, H = 6 });
                SDL.SetRenderDrawBlendMode(renderer, oldBlend);
            }
        }
    }
}

