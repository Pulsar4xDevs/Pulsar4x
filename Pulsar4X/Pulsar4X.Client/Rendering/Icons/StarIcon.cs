using System;
using Pulsar4X.Orbital;
using SDL3;
using System.Collections.Generic;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client
{
    class StarIcon : Icon
    {
        double _tempK;
        SDL.Color _color;
        double _bodyRadiusAU;
        double _radiusPx;
        readonly string? _texturePath;
        readonly int _seed;
        readonly int _spectralTypeIndex;
        SphereDrawer? _drawer;
        SpherePatch? _patch;
        readonly SDL.Vertex[] _disc = new SDL.Vertex[LitDisc.Segments + 1];
        readonly SDL.Vertex[] _glow = new SDL.Vertex[GlowSegments * 2];
        static readonly int[] s_glowIndices = GlowIndices();
        readonly float[] _streamers = new float[GlowSegments];

        /// <summary>The star's true radius on screen last frame, pixels.</summary>
        public double TrueRadiusPx => _radiusPx;
        public double WorldRadiusM => Distance.AuToMt(_bodyRadiusAU);

        /// <summary>Drawn radius (px) from which the star is a sphere (or disc) and glow, not the spiked icon.</summary>
        public const double SphereFromPx = 12;
        /// <summary>The Sun's rotation period, used for every star (they turn slowly; the look only needs to move).</summary>
        public static readonly TimeSpan RotationPeriod = TimeSpan.FromDays(25.4);
        /// <summary>The glow's reach beyond the limb, in star radii.</summary>
        public const double GlowRadii = 0.6;
        const int GlowSegments = 96;

        public StarIcon(Pulsar4X.Api.StarView star, Pulsar4X.Api.MassVolumeView massVolume, IPosition position) : base(position)
        {
            _texturePath = star.TexturePath;
            _seed = star.SurfaceSeed;
            _spectralTypeIndex = star.SpectralTypeIndex;
            BuildShape(star.SurfaceTemperatureC, star.SpectralTypeIndex, Distance.MToAU(massVolume.RadiusMetres));
            // Corona streamers: a seeded brightness round the limb.
            var noise = new Api.Surfaces.SphereNoise(_seed);
            for (int i = 0; i < GlowSegments; i++)
            {
                double a = 2 * Math.PI * i / GlowSegments;
                _streamers[i] = (float)Math.Clamp(0.75 + 0.6 * noise.Fbm(Math.Cos(a) * 3, Math.Sin(a) * 3, 0.5, 3), 0.3, 1.4);
            }
        }

        static int[] GlowIndices()
        {
            var idx = new int[GlowSegments * 6];
            for (int i = 0; i < GlowSegments; i++)
            {
                int a = 2 * i, b = 2 * i + 1, c = 2 * ((i + 1) % GlowSegments), d = c + 1;
                idx[6 * i] = a;
                idx[6 * i + 1] = b;
                idx[6 * i + 2] = c;
                idx[6 * i + 3] = c;
                idx[6 * i + 4] = b;
                idx[6 * i + 5] = d;
            }
            return idx;
        }

        void BuildShape(double temperatureC, int spectralTypeIndex, double bodyRadiusAU)
        {
            _tempK = temperatureC + 273.15;
            _bodyRadiusAU = bodyRadiusAU;

            double calcTemp = GeneralMath.Clamp(_tempK, 1000, 40000);
            calcTemp = calcTemp / 100;

            //Red
            if (calcTemp <= 660)
                _color.R = 255;
            else
            {
                _color.R = (byte)(329.698727446 * Math.Pow(calcTemp - 60, -0.1332047592));
            }

            //Green
            if (calcTemp <= 66)
            {
                _color.G = (byte)(99.4708025861 * Math.Log(calcTemp) - 161.1195681661);
            }
            else
            {
                _color.G = (byte)(288.1221695283 * Math.Pow(calcTemp - 60, -0.0755148492));
            }

            //Blue
            if (calcTemp >= 66)
                _color.B = 255;
            else if (calcTemp <= 19)
                _color.B = 0;
            else
            {
                _color.B = (byte)(138.5177312231 * Math.Log(calcTemp - 10) - 305.0447927307);
            }
            _color.A = 255;


            byte spikes = (byte)(spectralTypeIndex + 4);
            float spikeheight = 100;
            float spikeDepth = 50;
            double arc = (2 * Math.PI) / spikes;
            double startAngle = 1.5708 - arc / 2;
            List<Vector2> shapePoints = new List<Vector2>();
            for (int i = 0; i < spikes; i++)
            {
                var a1 = arc * i;
                double x1 = (0 * Math.Cos(a1) - spikeheight * Math.Sin(a1));
                double y1 = (0 * Math.Sin(a1) + spikeheight * Math.Cos(a1));
                var p1 = new Vector2() { X = x1, Y = y1 };

                var a2 = a1 + arc * 0.5;
                double x2 = (0 * Math.Cos(a2) - spikeDepth * Math.Sin(a2));
                double y2 = (0 * Math.Sin(a2) + spikeDepth * Math.Cos(a2));
                var p2 = new Vector2() { X = x2, Y = y2 };

                shapePoints.Add(p1);
                shapePoints.Add(p2);

                /*
                 * this was an attempt at making slightly nicer looking stars using an elipsed curve instead of just straight lines. couldnt get it working though
                 * the idea was make an arc, then rotate it.
                List<SDL.SDL_Point> points = new List<SDL.SDL_Point>();
                points.AddRange(CreatePrimitiveShapes.CreateArc(32, 0, 32 - spikeDepth, 32 + spikeDepth, startAngle, arc, 32)); //32 segments is probilby way overkill maybe adjust this by the camera zoom level?
                //rotate it at i * arc;
                var a = arc * i;
                for (int i2 = 0; i2 < points.Count; i2++)
                {
                    int x = (int)(points[i2].x * Math.Cos(a) - points[i2].y * Math.Sin(a));
                    int y = (int)(points[i2].x * Math.Sin(a) + points[i2].y * Math.Cos(a));
                    points[i2] = new SDL.SDL_Point() { x = x, y = y };
                }
                shapePoints.AddRange(points);
                startAngle += arc;
                */
            }
            shapePoints.Add(shapePoints[0]); //ensure the last point is the same as the first, so it joins up.
            List<Shape> shapes = new List<Shape>();
            shapes.Add(new Shape() { Color = _color, Points = shapePoints.ToArray() });
            Shapes.AddRange(shapes);
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            var viewRadius = camera.ViewDistanceAt(_bodyRadiusAU, WorldPosition_m);
            _radiusPx = viewRadius;
            float minPixels = _state == null
                ? UserOrbitSettings.DefaultIconMinPixels(UserOrbitSettings.OrbitBodyType.Star)
                : UserOrbitSettings.IconMinPixelsFor(_state.UserOrbitSettingsMtx, UserOrbitSettings.OrbitBodyType.Star);
            Scale = Math.Max(viewRadius, minPixels) * 0.01f;
            base.OnFrameUpdate(matrix, camera);
        }

        /// <summary>
        /// Map-zoom item 5: from <see cref="SphereFromPx"/> the star is a self-lit sphere (its own picture or a generated surface
        /// by type, limb-darkened by lighting it from the viewer, turning once per <see cref="RotationPeriod"/>) in a glow with
        /// faint streamers; smaller, the spiked icon.
        /// </summary>
        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            double radius = _radiusPx;
            if (radius < SphereFromPx)
            {
                base.Draw(rendererPtr, camera);
                return;
            }
            // The centre in double: ViewScreenPos saturates at int range, and zoomed right in on a ship the Sun (1.4e10 px in radius at
            // the zoom cap) drawn round a centre held at 2.1e9 px instead of its true 3e12 px filled the window.
            var centre = camera.ViewCoordinateV2_m(WorldPosition_m);
            double cx = centre.X, cy = centre.Y;
            int viewW = (int)camera.ViewPortSize.X, viewH = (int)camera.ViewPortSize.Y;
            double reach = radius * (1 + GlowRadii);
            if (cx + reach < 0 || cy + reach < 0 || cx - reach > viewW || cy - reach > viewH)
                return;
            // Asking for the texture from here on loads it in time, and a picture's mean colour tints the glow and small disc.
            var loaded = StarTextures.Get(rendererPtr, _texturePath, _seed, _spectralTypeIndex, (_color.R, _color.G, _color.B));
            var colour = StarTextures.MeanColour(_texturePath) ?? (_color.R, _color.G, _color.B);
            if (radius < SysBodyIcon.HugeRadiusPx)
                DrawGlow(rendererPtr, cx, cy, radius, colour);

            double spin = 0;
            if (_state?.GameClient?.Galaxy.Time is { } clock)
            {
                double turns = (Rendering.MapDisplayClock.Shared.Now(clock) - Api.Surfaces.BodySpin.Epoch).TotalSeconds / RotationPeriod.TotalSeconds;
                spin = 2 * Math.PI * (turns - Math.Floor(turns));
            }
            var axes = MapFrames.BodyAxesInView(spin, 0, camera.TiltRad, camera.Azimuth);
            var (texture, texWidth) = radius >= MapLod.BodySphereMinPx ? loaded : (IntPtr.Zero, 0);
            // Lit from the viewer: the drawers' shading falls toward the limb, which reads as limb darkening.
            var fromViewer = (0.0, 0.0, 1.0);
            if (texture != IntPtr.Zero && radius >= MapLod.PatchMinPx)
            {
                _patch ??= new SpherePatch();
                _patch.Draw(rendererPtr, texture, texWidth, cx, cy, radius, viewW, viewH, axes, fromViewer, (255, 255, 255));
            }
            else if (texture != IntPtr.Zero)
            {
                _drawer ??= new SphereDrawer();
                _drawer.Draw(rendererPtr, texture, SphereMesh.For(MapLod.MeshSegments(radius)), null, cx, cy, radius, axes, fromViewer, (255, 255, 255));
            }
            else if (radius < SysBodyIcon.HugeRadiusPx)
            {
                LitDisc.Fill(_disc, cx, cy, radius, 0, 0, colour);
                SDL.RenderGeometry(rendererPtr, IntPtr.Zero, _disc, _disc.Length, LitDisc.Indices, LitDisc.Indices.Length);
            }
        }

        void DrawGlow(IntPtr renderer, double cx, double cy, double radius, (byte r, byte g, byte b) colour)
        {
            float r = colour.r / 255f, g = colour.g / 255f, b = colour.b / 255f;
            for (int i = 0; i < GlowSegments; i++)
            {
                double a = 2 * Math.PI * i / GlowSegments;
                double ox = Math.Cos(a), oy = Math.Sin(a);
                float k = _streamers[i];
                double outer = radius * (1 + GlowRadii * k);
                // Starts just inside the limb so the disc's edge blends into it.
                _glow[2 * i] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * radius * 0.98), Y = (float)(cy + oy * radius * 0.98) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = 0.55f * Math.Min(1, k) },
                };
                _glow[2 * i + 1] = new SDL.Vertex
                {
                    Position = new SDL.FPoint { X = (float)(cx + ox * outer), Y = (float)(cy + oy * outer) },
                    Color = new SDL.FColor { R = r, G = g, B = b, A = 0 },
                };
            }
            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            SDL.RenderGeometry(renderer, IntPtr.Zero, _glow, _glow.Length, s_glowIndices, s_glowIndices.Length);
            SDL.SetRenderDrawBlendMode(renderer, old);
        }
    }
}
