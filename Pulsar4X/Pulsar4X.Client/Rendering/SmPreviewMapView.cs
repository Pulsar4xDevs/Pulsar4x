using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Orbital;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A system map of a <see cref="SmSystemPreview"/>, drawn by the main map's own icon classes (<see cref="StarIcon"/>,
    /// <see cref="SysBodyIcon"/>, <see cref="OrbitEllipseIcon"/>, <see cref="OrbitHyperbolicIcon2"/>) with a camera of
    /// its own, into an off-screen image. The image is a software renderer on a plain SDL surface, so it never touches
    /// the main window's renderer state while the main map draws; the window copies it into a texture to show it.
    /// Everything comes from the preview's plain data: no entity, system, galaxy snapshot or game event is involved,
    /// icons get no UI state attached (so a click can never select anything in the live game), and nothing is shared
    /// with the main map but the user's orbit display settings, which are only read.
    /// </summary>
    internal sealed class SmPreviewMapView : IDisposable
    {
        public SmSystemPreview Preview { get; }
        public Camera Camera { get; }
        public IReadOnlyList<SmMapIconPlan> Plans { get; }

        readonly Dictionary<int, SmMapEntity> _entities;
        readonly List<Icon> _orbits = new();
        readonly List<Icon> _markers = new(); // jump points, bodies, then stars: drawn in that order over the orbits
        readonly Dictionary<int, Icon> _iconById = new();

        int _width, _height;
        IntPtr _surface, _renderer;
        int _renderedHash;
        bool _rendered;

        static readonly SDL.Color Background = new() { R = 8, G = 10, B = 16, A = 255 };

        public SmPreviewMapView(SmSystemPreview preview, List<List<UserOrbitSettings>> orbitSettings)
        {
            Preview = preview;
            _entities = preview.Map.ToDictionary(e => e.Id);
            Plans = SmPreviewMapModel.Plan(preview);
            Camera = new Camera(() => new Vector2(Math.Max(1, _width), Math.Max(1, _height)));

            var positions = preview.Map.ToDictionary(e => e.Id, SmPreviewMapModel.PositionOf);
            var stars = new List<Icon>();
            var bodies = new List<Icon>();
            var jumps = new List<Icon>();
            foreach (var plan in Plans)
            {
                var entity = _entities[plan.Id];
                var snapshot = SmPreviewMapModel.ToSnapshot(entity);
                var position = positions[plan.Id];
                IPosition parent = plan.OrbitParentId is int pid ? positions[pid] : position;

                if (plan.Ring == SmMapOrbitRing.Ellipse)
                    _orbits.Add(new OrbitEllipseIcon(entity.Orbit!, position, parent, plan.BodyType, orbitSettings));
                else if (plan.Ring == SmMapOrbitRing.Hyperbola)
                    _orbits.Add(new OrbitHyperbolicIcon2(entity.Orbit!, position, parent, plan.BodyType, orbitSettings));

                Icon? icon = plan.Icon switch
                {
                    SmMapIconKind.Star => new StarIcon(entity.Star!, entity.MassVolume!, position),
                    SmMapIconKind.Body => new SysBodyIcon(snapshot, Preview.ManagerId, position,
                        Distance.MToAU(entity.MassVolume!.RadiusMetres)),
                    SmMapIconKind.JumpPoint => new SmJumpPointIcon(position, entity.JumpLinked),
                    _ => null,
                };
                if (icon == null) continue;
                _iconById[plan.Id] = icon;
                (plan.Icon == SmMapIconKind.Star ? stars : plan.Icon == SmMapIconKind.Body ? bodies : jumps).Add(icon);
            }
            _markers.AddRange(jumps);
            _markers.AddRange(bodies);
            _markers.AddRange(stars);
        }

        /// <summary>Centres on the primary star and zooms so the whole system fits the current size.</summary>
        public void Fit()
        {
            var centre = SmPreviewMapModel.Centre(Preview);
            Camera.CenterOnPosition(centre.X, centre.Y, centre.Z);
            Camera.SetZoomLevel(SmPreviewMapModel.FitZoom(Preview, Math.Max(1, _width), Math.Max(1, _height)));
        }

        public SmMapEntity Entity(int id) => _entities[id];

        /// <summary>
        /// Draws the map at <paramref name="width"/> x <paramref name="height"/> when the size or the camera has changed
        /// since the last draw. Returns true when the image changed (the caller re-uploads it).
        /// </summary>
        public bool Render(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            bool resized = width != _width || height != _height || _surface == IntPtr.Zero;
            if (resized)
            {
                bool first = _width == 0;
                ReleaseSurface();
                _width = width;
                _height = height;
                _surface = SDL.CreateSurface(width, height, SDL.PixelFormat.ARGB8888);
                Rendering.SdlTextureTracker.TrackSurfaceCreate(_surface, "SmPreviewMap", width, height);
                if (_surface == IntPtr.Zero)
                    throw new InvalidOperationException("Could not create the preview map image: " + SDL.GetError());
                _renderer = SDL.CreateSoftwareRenderer(_surface);
                if (_renderer == IntPtr.Zero)
                    throw new InvalidOperationException("Could not create the preview map renderer: " + SDL.GetError());
                SDL.SetRenderDrawBlendMode(_renderer, SDL.BlendMode.Blend);
                if (first) Fit();
            }

            int hash = Camera.GetHashCode();
            if (_rendered && !resized && hash == _renderedHash)
                return false;

            var matrix = Camera.GetZoomMatrix();
            foreach (var icon in _orbits) icon.OnFrameUpdate(matrix, Camera);
            foreach (var icon in _markers) icon.OnFrameUpdate(matrix, Camera);

            SDL.SetRenderDrawColor(_renderer, Background.R, Background.G, Background.B, Background.A);
            SDL.RenderClear(_renderer);
            foreach (var icon in _orbits) icon.Draw(_renderer, Camera);
            foreach (var icon in _markers) icon.Draw(_renderer, Camera);
            SDL.FlushRenderer(_renderer);

            _renderedHash = hash;
            _rendered = true;
            return true;
        }

        /// <summary>The drawn image (an SDL surface owned by this view), or zero before the first <see cref="Render"/>.</summary>
        public IntPtr Surface => _surface;

        /// <summary>Where each icon landed in the image on the last draw, by preview entity id.</summary>
        public IEnumerable<(int Id, double X, double Y)> ScreenPoints()
            => _iconById.Select(kv => (kv.Key, (double)kv.Value.ViewScreenPos.X, (double)kv.Value.ViewScreenPos.Y));

        /// <summary>The colour of one pixel of the last draw (false outside the image or before the first draw).</summary>
        public bool TryReadPixel(int x, int y, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (_surface == IntPtr.Zero || !InView(x, y)) return false;
            return SDL.ReadSurfacePixel(_surface, x, y, out r, out g, out b, out _);
        }

        public bool InView(double x, double y) => x >= 0 && y >= 0 && x < _width && y < _height;

        void ReleaseSurface()
        {
            if (_renderer != IntPtr.Zero) SDL.DestroyRenderer(_renderer);
            if (_surface != IntPtr.Zero) { Rendering.SdlTextureTracker.TrackSurfaceDestroy(_surface); SDL.DestroySurface(_surface); }
            _renderer = IntPtr.Zero;
            _surface = IntPtr.Zero;
            _rendered = false;
        }

        public void Dispose() => ReleaseSurface();
    }

    /// <summary>
    /// A jump point marker for the preview map: a small diamond, green when the far end is built and linked, orange for a
    /// stub. The main map's own icon (<see cref="JumpPointIcon"/>) shows stabilized or not instead, which the preview does not need.
    /// </summary>
    internal sealed class SmJumpPointIcon : Icon
    {
        public SmJumpPointIcon(IPosition position, bool linked) : base(position)
        {
            var colour = linked
                ? new SDL.Color { R = 90, G = 220, B = 120, A = 255 }
                : new SDL.Color { R = 240, G = 160, B = 60, A = 255 };
            Shapes.Add(new Shape
            {
                Color = colour,
                Points = new[]
                {
                    new Vector2(0, 6), new Vector2(6, 0), new Vector2(0, -6), new Vector2(-6, 0), new Vector2(0, 6),
                },
            });
        }
    }
}
