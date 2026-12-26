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
        readonly Pulsar4X.Api.StarView _star;
        readonly SDL.Vertex[] _beams = new SDL.Vertex[6];
        static readonly int[] s_beamIndices = { 0, 1, 2, 3, 4, 5 };

        /// <summary>The radius the icon is drawn at last frame, px: the true one, or the least an icon may be if that is larger.</summary>
        double DrawnRadiusPx => Scale * 100;

        /// <summary>The star's true radius on screen last frame, pixels.</summary>
        public double TrueRadiusPx => _radiusPx;
        public double WorldRadiusM => Distance.AuToMt(_bodyRadiusAU);

        /// <summary>The radius the star's disc is drawn at, px: its true one, or while that is less than an icon's least size
        /// (<see cref="UserOrbitSettings.IconMinPixelsFor"/>) so much of it that disc and glow together fill the icon.</summary>
        public double ShownRadiusPx => Math.Max(_radiusPx, DrawnRadiusPx / (1 + GlowRadii));
        /// <summary>The Sun's rotation period, used for every star (they turn slowly; the look only needs to move).</summary>
        public static readonly TimeSpan RotationPeriod = TimeSpan.FromDays(25.4);
        /// <summary>The glow's reach beyond the limb, in star radii.</summary>
        public const double GlowRadii = 0.6;
        const int GlowSegments = 96;

        public StarIcon(Pulsar4X.Api.StarView star, Pulsar4X.Api.MassVolumeView massVolume, IPosition position) : base(position)
        {
            _star = star;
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

            var (r, g, b) = StarLook.Colour(_tempK, spectralTypeIndex);
            _color = new SDL.Color { R = r, G = g, B = b, A = 255 };
        }

        /// <summary>
        /// Set by the map each frame: the star is past the distance at which it leaves other things out
        /// (<see cref="Rendering.MapDistanceCull"/>). It is then drawn in the sky behind everything (<see cref="Camera.InSky"/>), with a
        /// glow while it is only a point, growing in with the view's tilt.
        /// </summary>
        public bool InSky { get; set; }

        /// <summary>Where the star is drawn, and the scale of its radius over the zoom's.</summary>
        public (Vector2 Centre, double Scale) Place(Camera camera)
            => InSky ? camera.InSky(WorldPosition_m) : camera.SphereOnScreen(WorldPosition_m);

        protected override Vector2 ScreenAt(Camera camera) => Place(camera).Centre;

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            var viewRadius = (float)(_bodyRadiusAU * camera.ZoomLevel * Place(camera).Scale);
            _radiusPx = viewRadius;
            float minPixels = _state == null
                ? UserOrbitSettings.DefaultIconMinPixels(UserOrbitSettings.OrbitBodyType.Star)
                : UserOrbitSettings.IconMinPixelsFor(_state.UserOrbitSettingsMtx, UserOrbitSettings.OrbitBodyType.Star);
            Scale = Math.Max(viewRadius, minPixels) * 0.01f;
            if (InSky)
                Scale *= (float)camera.ViewBlend;
            base.OnFrameUpdate(matrix, camera);
        }

        /// <summary>
        /// The star itself at every size, never a sign for it: a self-lit sphere (map-zoom item 5: its own picture or a generated surface
        /// by type, limb-darkened by lighting it from the viewer, turning once per <see cref="RotationPeriod"/>; from
        /// <see cref="MapLod.BodySphereMinPx"/>, a plain lit disc under that) in a glow with faint streamers, no smaller than
        /// <see cref="ShownRadiusPx"/>. A pulsar has its beams under it. A black hole is its own drawing at
        /// every size (<see cref="DrawBlackHole"/>).
        /// </summary>
        public override void Draw(IntPtr rendererPtr, Camera camera)
        {
            // In the sky behind the viewer: outside the view, so not drawn (nor pinned to the window's edge).
            if (InSky && !camera.InSkyInFront(WorldPosition_m))
                return;
            if (_star.IsBlackHole)
            {
                DrawBlackHole(rendererPtr, camera);
                return;
            }
            if (_star.IsPulsar)
                DrawBeams(rendererPtr, camera);
            double radius = ShownRadiusPx;
            if (radius < 0.5)
                return;
            // The centre in double: ViewScreenPos saturates at int range, and zoomed right in on a ship the Sun (1.4e10 px in radius at
            // the zoom cap) drawn round a centre held at 2.1e9 px instead of its true 3e12 px filled the window.
            var (centre, _) = Place(camera);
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
            var axes = MapFrames.BodyAxesInView(spin, 0, camera.TiltRad, camera.Azimuth, roll: camera.Roll);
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
                float k = _streamers[i];
                // Starts just inside the limb so the disc's edge blends into it.
                SetRingSegment(i, cx, cy, radius * 0.98, radius * (1 + GlowRadii * k),
                    new SDL.FColor { R = r, G = g, B = b, A = 0.55f * Math.Min(1, k) }, new SDL.FColor { R = r, G = g, B = b, A = 0 });
            }
            Blend(renderer, _glow, s_glowIndices);
        }

        /// <summary>One spoke of the ring in <see cref="_glow"/>, from its inner edge to its outer.</summary>
        void SetRingSegment(int i, double cx, double cy, double inner, double outer, SDL.FColor innerColour, SDL.FColor outerColour)
        {
            double a = 2 * Math.PI * i / GlowSegments;
            double ox = Math.Cos(a), oy = Math.Sin(a);
            _glow[2 * i] = Vertex(cx + ox * inner, cy + oy * inner, innerColour);
            _glow[2 * i + 1] = Vertex(cx + ox * outer, cy + oy * outer, outerColour);
        }

        static SDL.Vertex Vertex(double x, double y, SDL.FColor colour)
            => new() { Position = new SDL.FPoint { X = (float)x, Y = (float)y }, Color = colour };

        static void Blend(IntPtr renderer, SDL.Vertex[] vertices, int[] indices)
        {
            SDL.GetRenderDrawBlendMode(renderer, out var old);
            SDL.SetRenderDrawBlendMode(renderer, SDL.BlendMode.Blend);
            SDL.RenderGeometry(renderer, IntPtr.Zero, vertices, vertices.Length, indices, indices.Length);
            SDL.SetRenderDrawBlendMode(renderer, old);
        }

        /// <summary>A pulsar's two beams, turning round the star and fading outward.</summary>
        void DrawBeams(IntPtr renderer, Camera camera)
        {
            double radius = DrawnRadiusPx;
            if (radius >= SysBodyIcon.HugeRadiusPx)
                return;
            var (centre, _) = Place(camera);
            double length = StarLook.BeamLength(radius);
            if (centre.X + length < 0 || centre.Y + length < 0 || centre.X - length > camera.ViewPortSize.X || centre.Y - length > camera.ViewPortSize.Y)
                return;
            double angle = StarLook.BeamAngle(Environment.TickCount64 / 1000.0, _star.SpinPeriodS);
            double half = StarLook.ShownBeamHalfAngle(_star.BeamHalfAngleDeg);
            var near = new SDL.FColor { R = 0.75f, G = 0.9f, B = 1, A = 0.9f };
            var far = near with { A = 0 };
            for (int beam = 0; beam < 2; beam++)
            {
                double a = angle + beam * Math.PI;
                _beams[3 * beam] = Vertex(centre.X, centre.Y, near);
                _beams[3 * beam + 1] = Vertex(centre.X + length * Math.Cos(a - half), centre.Y + length * Math.Sin(a - half), far);
                _beams[3 * beam + 2] = Vertex(centre.X + length * Math.Cos(a + half), centre.Y + length * Math.Sin(a + half), far);
            }
            Blend(renderer, _beams, s_beamIndices);
        }

        /// <summary>
        /// A black disc in a ring: hot gas, white inside to red outside and brighter on the side that turns toward the viewer, or
        /// a thin pale ring where there is no gas.
        /// </summary>
        void DrawBlackHole(IntPtr renderer, Camera camera)
        {
            var (centre, _) = Place(camera);
            double cx = centre.X, cy = centre.Y;
            double core = StarLook.CoreRadius(_radiusPx, DrawnRadiusPx);
            var (inner, outer) = StarLook.Ring(_star.HasAccretionDisk);
            double reach = core * outer;
            if (core >= SysBodyIcon.HugeRadiusPx || cx + reach < 0 || cy + reach < 0 || cx - reach > camera.ViewPortSize.X || cy - reach > camera.ViewPortSize.Y)
                return;
            LitDisc.Fill(_disc, cx, cy, core, 0, 0, (0, 0, 0));
            SDL.RenderGeometry(renderer, IntPtr.Zero, _disc, _disc.Length, LitDisc.Indices, LitDisc.Indices.Length);
            for (int i = 0; i < GlowSegments; i++)
            {
                float side = 0.7f + 0.3f * (float)Math.Cos(2 * Math.PI * i / GlowSegments - Math.PI);
                SetRingSegment(i, cx, cy, core * inner, core * outer,
                    _star.HasAccretionDisk ? new SDL.FColor { R = 1, G = 0.9f, B = 0.7f, A = side } : new SDL.FColor { R = 0.75f, G = 0.8f, B = 1, A = 0.8f },
                    _star.HasAccretionDisk ? new SDL.FColor { R = 1, G = 0.25f, B = 0.05f, A = 0.1f } : new SDL.FColor { R = 0.5f, G = 0.6f, B = 1, A = 0 });
            }
            Blend(renderer, _glow, s_glowIndices);
        }
    }
}
