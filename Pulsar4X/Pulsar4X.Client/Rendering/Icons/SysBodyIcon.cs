using System;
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
        float _viewRadius;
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
        readonly double _pressureAtm;
        readonly (byte r, byte g, byte b) _rimColour;
        SphereDrawer? _drawer;
        SpherePatch? _patch;
        float[]? _lumps;
        static readonly DateTime SpinEpoch = new(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>The level of detail drawn last frame (for the autotest and the tests).</summary>
        public BodyLod LastLod { get; private set; }

        public byte Priority { get { return 100; } }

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
            _pressureAtm = air?.PressureAtm ?? 0;
            _rimColour = RimColour(_surface, air);
            _bodyRadiusAU = bodyRadiusAU;
            _entityId = entity.Id;
            _sysId = systemId;
            _rng = new Random(_entityId); //use entity id as a seed for psudoRandomness.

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
            System.Numerics.Vector2 v = new(ViewScreenPos.X, ViewScreenPos.Y);
            return System.Numerics.Vector2.Distance(v, point.ToVector2()) <= Scale * 100;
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


        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            _viewRadius = camera.ViewDistance(_bodyRadiusAU);
            var bodyType = UserOrbitSettings.FromBodyKind(_bodyType);
            float minPixels = _state == null
                ? UserOrbitSettings.DefaultIconMinPixels(bodyType)
                : UserOrbitSettings.IconMinPixelsFor(_state.UserOrbitSettingsMtx, bodyType);
            Scale = Math.Max(_viewRadius, minPixels) * 0.01f;
            base.OnFrameUpdate(matrix, camera);
        }

        /// <summary>Above this drawn radius the disc's fan would sit far outside the window: the rows inside it are filled instead.</summary>
        public const double HugeRadiusPx = 20000;

        /// <summary>The screen direction toward the star, from its world direction (lwx, lwy) in the map plane, under the camera
        /// tilt; unit length, (0, 0) with no star. Screen Y runs down.</summary>
        static (double x, double y) LightOnScreen(double lwx, double lwy, double viewTilt)
        {
            var (vx, vy, _) = MapFrames.WorldToView(lwx, lwy, 0, viewTilt);
            double len = Math.Sqrt(vx * vx + vy * vy);
            return len > 0 ? (vx / len, -vy / len) : (0, 0);
        }

        /// <summary>Scratch rows for the filled disc. UI thread only.</summary>
        static SDL.FRect[] s_rowRects = new SDL.FRect[256];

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

        /// <summary>The body's spin now, radians, from game time and its day length; 0 with no day length.</summary>
        double Spin()
        {
            if (_daySeconds <= 0 || _state?.GameClient?.Galaxy.Time.GameDateTime is not { } now)
                return 0;
            return SpinAt(now, _daySeconds);
        }

        /// <summary>A body's spin at <paramref name="now"/>, radians, for a day of <paramref name="daySeconds"/> (positive).</summary>
        public static double SpinAt(DateTime now, double daySeconds)
        {
            double turns = (now - SpinEpoch).TotalSeconds / daySeconds;
            return 2 * Math.PI * (turns - Math.Floor(turns));
        }

        /// <summary>The colour for discs and dots: the surface's mean colour once worked out, else the colour rule's.</summary>
        (byte r, byte g, byte b) MeanColour()
            => _surface != null ? BodySurfaceCache.Shared.TryMeanColour(_surface, _maskPath) ?? _colour : _colour;

        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            if (DrawShapes == null || DrawShapes.Length == 0)
                return;

            // True pixel radius. A planet at the zoom cap is millions of pixels across: past HugeRadiusPx the fill walks only
            // the rows inside the window in one lit colour, and the circle equation stays in double (an int square overflows
            // past 46340px). Below it: a dot, a lit disc, or a textured sphere (MapLod).
            double radius = Scale * 100.0;
            double cx = ViewScreenPos.X;
            double cy = ViewScreenPos.Y;
            int viewW = (int)camera.ViewPortSize.X;
            int viewH = (int)camera.ViewPortSize.Y;
            if (radius <= 0
                || cx + radius < 0 || cy + radius < 0
                || cx - radius > viewW || cy - radius > viewH)
                return;

            var lod = MapLod.ForBody(radius);
            LastLod = lod;
            var (lwx, lwy) = _light?.DirectionFrom(WorldPosition_m) ?? (0, 0);
            double viewTilt = camera.TiltRad;

            if (radius >= HugeRadiusPx)
            {
                DrawHuge(rendererPtr, cx, cy, radius, viewW, viewH, (lwx, lwy), viewTilt);
                return;
            }

            if (lod >= BodyLod.Sphere && _surface != null && DrawSphere(rendererPtr, lod, cx, cy, radius, viewW, viewH, (lwx, lwy), viewTilt))
                return;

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
            var (lx, ly) = lod == BodyLod.Dot ? (0.0, 0.0) : LightOnScreen(lwx, lwy, viewTilt);
            LitDisc.Fill(_discVertices, cx, cy, radius, lx, ly, MeanColour());
            SDL.RenderGeometry(rendererPtr, IntPtr.Zero, _discVertices, _discVertices.Length, LitDisc.Indices, LitDisc.Indices.Length);
        }

        /// <summary>The textured sphere (and its air); false when no texture is ready yet, so the caller draws a disc.</summary>
        bool DrawSphere(IntPtr renderer, BodyLod lod, double cx, double cy, double radius, int viewW, int viewH, (double x, double y) light,
            double viewTilt)
        {
            var cache = BodySurfaceCache.Shared;
            // The premade picture when the setting allows and the file loads; until it does, or without one, the generated look.
            var texture = IntPtr.Zero;
            if (_texturePath != null && (_state?.GameSettings.MapPhotoTextures ?? true) && !cache.FileFailed(_texturePath))
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, MapLod.FineTextureWidth, _texturePath), renderer);
            if (texture == IntPtr.Zero)
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, MapLod.TextureWidth(lod), Mask: _maskPath), renderer);
            if (texture == IntPtr.Zero && lod == BodyLod.FineSphere)
                texture = cache.TryTexture(new BodySurfaceCache.Key(_surface!, MapLod.SphereTextureWidth, Mask: _maskPath), renderer);
            if (texture == IntPtr.Zero)
                return false;

            bool small = _surface!.Style == SurfaceStyle.Small;
            _drawer ??= new SphereDrawer();
            if (!small && radius >= MapLod.PatchMinPx)
            {
                _patch ??= new SpherePatch();
                _patch.Draw(renderer, texture, cx, cy, radius, viewW, viewH, Spin(), _axialTiltRad, viewTilt, (light.x, light.y, 0), (255, 255, 255));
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
                _drawer.Draw(renderer, texture, mesh, radii, cx, cy, radius, Spin(), _axialTiltRad, viewTilt, (light.x, light.y, 0), (255, 255, 255));
            }
            if (!small && _pressureAtm > RimMinPressureAtm || _surface.Style is SurfaceStyle.GasGiant or SurfaceStyle.IceGiant)
            {
                double width = Math.Max(1.5, radius * (0.02 + 0.01 * Math.Log10(1 + _pressureAtm)));
                float alpha = (float)Math.Clamp(0.35 + 0.1 * Math.Log10(Math.Max(_pressureAtm, 0.01)), 0.15, 0.6);
                _drawer.DrawRim(renderer, cx, cy, radius, width, _rimColour, alpha, viewTilt, (light.x, light.y, 0));
            }
            return true;
        }

        /// <summary>A body far wider than the window: the rows inside it, in the lit colour of the ground under the window's
        /// middle (the surface's, once built; else the mean colour).</summary>
        void DrawHuge(IntPtr renderer, double cx, double cy, double radius, int viewW, int viewH, (double x, double y) light, double viewTilt)
        {
            int y0 = (int)Math.Max(0, Math.Ceiling(cy - radius));
            int y1 = (int)Math.Min(viewH, Math.Floor(cy + radius));
            if (y0 > y1)
                return;

            // The view direction of the point under the middle of the window, then the world and body ones.
            double vx = Math.Clamp((viewW * 0.5 - cx) / radius, -1, 1);
            double vy = Math.Clamp(-(viewH * 0.5 - cy) / radius, -1, 1);
            double vz = Math.Sqrt(Math.Max(0, 1 - vx * vx - vy * vy));
            var (wx, wy, wz) = MapFrames.ViewToWorld(vx, vy, vz, viewTilt);
            var colour = MeanColour();
            if (_surface != null && BodySurfaceCache.Shared.TrySurface(_surface, _maskPath) is { } surface)
            {
                var (bx, by, bz) = MapFrames.WorldToBody(wx, wy, wz, Spin(), _axialTiltRad);
                colour = surface.Colour(surface.SampleAt(bx, by, bz));
            }
            float k = light.x == 0 && light.y == 0 ? 1 : LitDisc.Ambient + (1 - LitDisc.Ambient) * (float)Math.Max(0, wx * light.x + wy * light.y);
            SDL.SetRenderDrawColor(renderer, (byte)(colour.r * k), (byte)(colour.g * k), (byte)(colour.b * k), 255);

            // One 1px-tall rect per row (the same pixels a horizontal line from xStart to
            // xEnd covers), handed to SDL in a single call rather than a call per row.
            int rows = y1 - y0 + 1;
            if (s_rowRects.Length < rows)
                s_rowRects = new SDL.FRect[Math.Max(rows, s_rowRects.Length * 2)];
            int count = 0;
            for (int y = y0; y <= y1; y++)
            {
                double dy = y - cy;
                double spanSq = radius * radius - dy * dy;
                if (spanSq < 0)
                    continue;

                double xSpan = Math.Sqrt(spanSq);
                int xStart = (int)Math.Max(0, Math.Ceiling(cx - xSpan));
                int xEnd = (int)Math.Min(viewW, Math.Floor(cx + xSpan));
                if (xStart <= xEnd)
                    s_rowRects[count++] = new SDL.FRect { X = xStart, Y = y, W = xEnd - xStart + 1, H = 1 };
            }
            if (count > 0)
                SDL.RenderFillRects(renderer, s_rowRects, count);
        }
    }
}

