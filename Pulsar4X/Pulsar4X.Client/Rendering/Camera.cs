using Pulsar4X.Orbital;
using SDL3;
using System;

using Point = SDL3.SDL.Point;
using Vector2 = Pulsar4X.Orbital.Vector2;

namespace Pulsar4X.Client
{
    public struct CameraState
    {
        public Orbital.Vector3 Position;
        public float ZoomLevel;
        public bool IsPinnedToEntity;
        public int PinnedEntityGuid;
    }

    public class Camera
    {
        float _mouseX = 0;
        float _mouseY = 0;
        // The mouse has been over the window (_mouseX, _mouseY are where it is): never for an off-screen camera, but in tests.
        bool _hasMouse;

        internal bool IsGrabbingMap = false;
        /// <summary>True when the right button's last press turned the view (a drag past the click threshold, while the pinned
        /// object was 3D): its release then opens no object menu.</summary>
        internal bool LastRightWasDrag;
        /// <summary>Set while the right button is down once a drag has turned the view.</summary>
        internal bool RightDragTurned;
        internal float MouseFrameIncrementX;
        internal float MouseFrameIncrementY;

        internal bool IsPinnedToEntity { get; private set; }
        internal int PinnedEntityGuid;
        IPosition? _entityPosDB;
        internal Orbital.Vector3 _camWorldPos_m = new Orbital.Vector3();
        public Orbital.Vector3 CameraWorldPosition_AU
        {
            get
            {
                return Distance.MToAU(CameraWorldPosition);
            }

        }

        public Orbital.Vector3 CameraWorldPosition
        {
            get
            {
                if (IsPinnedToEntity && _entityPosDB != null)
                    return _camWorldPos_m + _entityPosDB.AbsolutePosition;
                else
                    return _camWorldPos_m;
            }
            set
            {
                CancelTransition();
                if (IsPinnedToEntity)
                {
                    IsPinnedToEntity = false;
                }
                ClearFocus();
                _camWorldPos_m = value;
            }
        }

        //public ImVec2 WorldPosition { get { return _cameraWorldPosition; } }

        public Vector2 ViewPortCenter {
            get {
                if (_viewPortSize != null)
                {
                    var v = _viewPortSize();
                    return new Orbital.Vector2(v.X * 0.5, v.Y * 0.5);
                }
                var s = _viewPort.Size;
                return new Orbital.Vector2(s.Width * 0.5f, s.Height * 0.5f);
            }
        }

        public Vector2 ViewPortSize
        {
            get {
                if (_viewPortSize != null)
                    return _viewPortSize();
                var s = _viewPort.Size;
                return new Orbital.Vector2(s.Width, s.Height);
            }
        }

        // Set for an off-screen camera (one not tied to the main window), which takes its size from here instead.
        readonly Func<Vector2>? _viewPortSize;

        public float ZoomLevel { get; set; } = 200;
        public double ZoomLevel_m { get; set; } = 1.496e11 / 200;
        public float zoomSpeed { get; set; } = 1.25f;

        public SDL3Window _viewPort;

        /// <summary>Pixels per AU at maximum zoom-in (about 20 px per metre, so a small missile's true-scale outline is legible).</summary>
        public const double MaxZoomLevel = 2.992e+12;
        /// <summary>Pixels per AU at maximum zoom-out. Prevents coordinates overflowing.</summary>
        public const double MinZoomLevel = 1e-2;

        // ----- tilt and turn (docs/plans/map-3d.md §2.7; map-zoom items 1 and 2) -----

        /// <summary>The full tilt, degrees from straight down.</summary>
        public const double MaxTiltDegrees = 55;
        /// <summary>The most the player can tilt the view by dragging, degrees from straight down (90° is flat/edge-on; up to 120° looks upward from below the orbital plane).</summary>
        public const double MaxUserTiltDegrees = 120;
        /// <summary>How long the tilt takes to come in or go away when the pinned object turns 3D or stops being 3D (a pin
        /// switch, or a zoom across its render distance), seconds.</summary>
        public const double TiltEaseSeconds = 0.5;
        /// <summary>Radians of view turn (and of tilt) per pixel of right drag.</summary>
        public const double OrbitRadiansPerPixel = 0.006;

        /// <summary>When false the map stays straight top-down at every zoom (the "Tilt the map when zoomed in" setting).</summary>
        public bool AutoTilt { get; set; } = true;

        /// <summary>
        /// The zoom (pixels per AU) from which the pinned object is drawn in 3D: its render distance (<see cref="Rendering.MapLod.RenderZoom"/>);
        /// 0 when nothing is pinned or the pinned object has no 3D look. Set each frame by the map.
        /// </summary>
        public double RenderZoom { get; set; }

        /// <summary>True while the pinned object is within its render distance (drawn in 3D): the view tilts, and a right drag turns it.</summary>
        public bool PinnedIs3D => (IsPinnedToEntity || HasFocus) && RenderZoom > 0 && ZoomLevel >= (float)RenderZoom;

        // Unpinned on a colony's ground, the view stays as it is down to this zoom, its body's render distance (0: it does not).
        double _heldRenderZoom;

        // The tilt's ease: from _easeFrom to _easeTo (0: top-down, 1: the 3D view) over TiltEaseSeconds.
        double _easeFrom, _easeTo, _easeT = TiltEaseSeconds, _ease;
        // The player's turn about the map's normal and their change to the tilt (right drag), radians.
        double _azimuth, _userTilt;
        // The view's roll on the screen, radians, counter-clockwise: only a view that turns with a colony's ground has one (HoldSite).
        double _roll;

        /// <summary>How far the view is into its 3D look, 0 (top-down, north up) to 1 (tilted and turned), eased over
        /// <see cref="TiltEaseSeconds"/>.</summary>
        public double ViewBlend => AutoTilt ? _ease : 0;

        /// <summary>The 3D look's tilt before easing: <see cref="MaxTiltDegrees"/> plus the player's change, radians. Negative (the top of
        /// the map tipped toward the viewer), or past <see cref="MaxUserTiltDegrees"/>, only while the view goes by the ground under what
        /// it looks at (<see cref="SteerOverGround"/>, <see cref="KeepOverGround"/>, <see cref="HoldSite"/>).</summary>
        public double FullTiltRad => Math.Clamp(MaxTiltDegrees * Math.PI / 180 + _userTilt, MinOrbitTiltDegrees * Math.PI / 180, Math.PI);

        /// <summary>The least tilt of all, a whole turn under the most: <see cref="KeepOverGround"/> may need any.</summary>
        public const double MinOrbitTiltDegrees = MaxUserTiltDegrees - 360;

        /// <summary>The least tilt <see cref="SteerOverGround"/> needs: a site at the south pole, seen from <see cref="SteerElevationDegrees"/> up.</summary>
        public const double MinSteeredTiltDegrees = -90 - SteerElevationDegrees;

        /// <summary>How tilted the map is for drawing it far to near and leaving out what is far, radians, never negative: the tilt's
        /// size, or, looking at a point in space (<see cref="HasFocus"/>), how far the view is into 3D, as that view may pass through no tilt.</summary>
        public double DepthTiltRad => Math.Max(Math.Abs(TiltRad), HasFocus ? ViewBlend : 0);

        /// <summary>The tilt now, radians: 0 (straight down) unless the pinned object is drawn in 3D, then <see cref="FullTiltRad"/>,
        /// eased in and out over <see cref="TiltEaseSeconds"/>. A view effect only: the world stays on the z = 0 plane.</summary>
        public double TiltRad => ViewBlend * FullTiltRad;

        public double TiltDegrees => TiltRad * 180 / Math.PI;

        /// <summary>The view's turn about the map's normal, radians (counter-clockwise on screen): the player's right-drag turn,
        /// eased back to north-up with the tilt.</summary>
        public double Azimuth => ViewBlend * _azimuth;

        /// <summary>The view's roll on the screen after the turn and the tilt, radians, counter-clockwise, eased as they are. A turn and a
        /// tilt alone always leave the map's normal straight up or down the screen; ground on a body whose axis leans needs this too to
        /// hold still there as it turns (<see cref="HoldSite"/>). 0 for every other view.</summary>
        public double Roll => ViewBlend * _roll;

        /// <summary>The player's turn and tilt change before easing (for tests and the autotest).</summary>
        public (double Azimuth, double Tilt) UserOrbit => (_azimuth, _userTilt);

        /// <summary>
        /// Moves the tilt's ease on by <paramref name="dtSeconds"/> toward the 3D view when the pinned object is within its render
        /// distance (<see cref="PinnedIs3D"/>), else toward top-down. Called once a frame by the map after <see cref="RenderZoom"/>.
        /// </summary>
        public void AdvanceView(double dtSeconds)
        {
            _viewShown = true;
            if (ZoomLevel < (float)_heldRenderZoom)
                _heldRenderZoom = 0;
            // In a transition the view goes straight to the one it ends in, whatever the zoom does on the way.
            bool in3D = _flight is { } flight ? RenderZoom > 0 && flight.ToZoom >= (float)RenderZoom : PinnedIs3D || _heldRenderZoom > 0;
            // What a cancelled transition left between perspective and orthographic goes, once zoomed out to where that does not show.
            if (_flight == null && _projectionLeft != 0 && ZoomLevel <= _handoffZoom)
                _projectionLeft = Math.Sign(_projectionLeft) * Math.Max(0, Math.Abs(_projectionLeft) - Math.Max(0, dtSeconds) / TiltEaseSeconds);
            double target = in3D ? 1 : 0;
            if (target != _easeTo)
            {
                _easeFrom = _ease;
                _easeTo = target;
                _easeT = 0;
            }
            _easeT = Math.Min(TiltEaseSeconds, _easeT + Math.Max(0, dtSeconds));
            double t = _easeT / TiltEaseSeconds;
            _ease = _easeFrom + (_easeTo - _easeFrom) * t * t * (3 - 2 * t);
            _returnT = Math.Min(TiltEaseSeconds, _returnT + Math.Max(0, dtSeconds));
            // Off a colony onto a followed shuttle or pod: its view has no roll.
            if (HasFocus)
                _roll = Math.Abs(_roll) < 1e-4 ? 0 : _roll * Math.Exp(-4 * Math.Max(0, dtSeconds));
        }

        /// <summary>Sets the view straight to its eased end (no ease), as for a fresh view.</summary>
        public void SnapView()
        {
            _easeTo = _ease = PinnedIs3D ? 1 : 0;
            _easeT = TiltEaseSeconds;
        }

        /// <summary>A right drag of (dx, dy) pixels: turns the view (dx) and tilts it (dy) about the pinned object, only while it is
        /// drawn in 3D. Returns whether the view turned. Zoomed out (or not pinned) it does nothing.</summary>
        public bool Orbit(double dxPixels, double dyPixels)
        {
            if (dxPixels != 0 || dyPixels != 0)
                CancelTransition();
            if (!PinnedIs3D || !AutoTilt)
                return false;
            if (PinnedOnSurface && _focus_m == null)
            {
                if (_turnsWithSite)
                    TurnSite(dxPixels * OrbitRadiansPerPixel, -dyPixels * OrbitRadiansPerPixel);
                else
                    OrbitSite(dxPixels * OrbitRadiansPerPixel, -dyPixels * OrbitRadiansPerPixel);
                PanOccured?.Invoke(this, _camWorldPos_m);
                return true;
            }
            _azimuth = Math.IEEERemainder(_azimuth + dxPixels * OrbitRadiansPerPixel, 2 * Math.PI);
            double full = MaxTiltDegrees * Math.PI / 180;
            if (_focus_m != null && _groundRadius > 0)
            {
                // Over a planet it is the ground there that stops the view, not the map's plane.
                _userTilt -= dyPixels * OrbitRadiansPerPixel;
                KeepOverGround();
            }
            else
                // From a steered view (SteerOverGround) that is tipped past the map's own least tilt, the drag goes on from there.
                _userTilt = Math.Clamp(_userTilt - dyPixels * OrbitRadiansPerPixel, Math.Min(-full, _userTilt), MaxUserTiltDegrees * Math.PI / 180 - full);
            PanOccured?.Invoke(this, _camWorldPos_m);
            return true;
        }

        // The player's turn and tilt of a view that turns with a colony's ground: about the ground's up, then toward or away from the viewer,
        // as far as keeps LeastSiteElevationDegrees over the horizon and the ground's up not down the screen.
        void TurnSite(double turn, double tilt)
        {
            var seen = _siteView!.Value;
            double c = Math.Cos(turn), s = Math.Sin(turn);
            var (east, north) = (seen.East * c + seen.North * s, seen.North * c - seen.East * s);
            double lean = Math.Atan2(seen.Up.Y, seen.Up.Z), length = Math.Sqrt(seen.Up.Y * seen.Up.Y + seen.Up.Z * seen.Up.Z);
            double most = Math.Acos(Math.Min(1, Math.Sin(LeastSiteElevationDegrees * Math.PI / 180) / length));
            // A hair short of straight down, so rounding does not put up down the screen.
            const double Least = 1e-9;
            double by = Math.Clamp(lean + tilt, Math.Min(Least, lean), Math.Max(Math.Max(Least, most), lean)) - lean;
            Orbital.Vector3 Tipped(Orbital.Vector3 v)
            {
                var (x, y, z) = Rendering.MapFrames.WorldToView(v.X, v.Y, v.Z, by);
                return new Orbital.Vector3(x, y, z);
            }
            _siteView = new Rendering.ColonySurfaceFrame(Tipped(seen.Up), Tipped(east), Tipped(north), seen.RadiusM);
            if (_returnT >= TiltEaseSeconds && _site is { } site)
                SetOrbit(OrbitSeeing(_siteView.Value, site.Frame));
        }

        // The same seen from far out, where the view does not turn with the ground: the map's turn and tilt, each only as far as keeps the
        // ground there facing the viewer with its up not down the screen (SiteUpright), and never through edge-on.
        void OrbitSite(double turn, double tilt)
        {
            double now = Math.Cos(FullTiltRad);
            bool keep = _site is { } site && SiteUpright(site.Up, FullTiltRad, _azimuth, _roll);
            bool Allowed(double tiltTo, double azimuthTo)
                => Math.Cos(tiltTo) * Math.Sign(now) >= Math.Min(LeastSiteScaleY, Math.Abs(now))
                    && (!keep || SiteUpright(_site!.Value.Up, tiltTo, azimuthTo, _roll));
            double azimuth = Math.IEEERemainder(_azimuth + turn, 2 * Math.PI);
            if (Allowed(FullTiltRad, azimuth))
                _azimuth = azimuth;
            double to = Math.Clamp(FullTiltRad + tilt, MinOrbitTiltDegrees * Math.PI / 180, MaxUserTiltDegrees * Math.PI / 180);
            if (Allowed(to, _azimuth))
                _userTilt = to - MaxTiltDegrees * Math.PI / 180;
            // The view the player chose is the one to go back to, close in.
            if (keep && _siteView != null)
                _siteView = SeenNow(_site!.Value.Frame);
        }

        // Whether ground whose up in the world is up faces the viewer, from LeastSiteElevationDegrees over it or more, its up not down the screen.
        static bool SiteUpright(Orbital.Vector3 up, double tilt, double azimuth, double roll)
        {
            var (_, y, z) = Rendering.MapFrames.WorldToView(up.X, up.Y, up.Z, tilt, azimuth, roll);
            return z >= Math.Sin(LeastSiteElevationDegrees * Math.PI / 180) && y >= 0;
        }

        // The view's whole turn, before easing: the turn, the tilt change and the roll.
        (double Azimuth, double Tilt, double Roll) OrbitNow => (_azimuth, _userTilt, _roll);

        void SetOrbit((double Azimuth, double Tilt, double Roll) to)
            => (_azimuth, _userTilt, _roll) = (Math.IEEERemainder(to.Azimuth, 2 * Math.PI), to.Tilt, Math.IEEERemainder(to.Roll, 2 * Math.PI));

        // A site's frame as the view, before easing, shows it: its up, east and north on the screen and toward the viewer.
        Rendering.ColonySurfaceFrame SeenNow(in Rendering.ColonySurfaceFrame ground) => Seen(ground, OrbitNow);

        static Rendering.ColonySurfaceFrame Seen(in Rendering.ColonySurfaceFrame ground, (double Azimuth, double Tilt, double Roll) orbit)
        {
            Orbital.Vector3 View(Orbital.Vector3 v)
            {
                var (x, y, z) = Rendering.MapFrames.WorldToView(v.X, v.Y, v.Z, MaxTiltDegrees * Math.PI / 180 + orbit.Tilt, orbit.Azimuth, orbit.Roll);
                return new Orbital.Vector3(x, y, z);
            }
            return new Rendering.ColonySurfaceFrame(View(ground.Up), View(ground.East), View(ground.North), ground.RadiusM);
        }

        // The view that shows the ground (in the world) as seen: the inverse of Seen. Of the two ways there the one rolled 90° or less.
        static (double Azimuth, double Tilt, double Roll) OrbitSeeing(in Rendering.ColonySurfaceFrame seen, in Rendering.ColonySurfaceFrame ground)
        {
            // Where the view puts the world's axes; its Z has only the tilt and the roll in it (MapFrames.WorldToView).
            var x = seen.East * ground.East.X + seen.North * ground.North.X + seen.Up * ground.Up.X;
            var y = seen.East * ground.East.Y + seen.North * ground.North.Y + seen.Up * ground.Up.Y;
            var z = seen.East * ground.East.Z + seen.North * ground.North.Z + seen.Up * ground.Up.Z;
            double across = Math.Sqrt(z.X * z.X + z.Y * z.Y);
            int side = z.Y < 0 ? -1 : 1;
            double roll = across > 1e-12 ? Math.Atan2(-side * z.X, side * z.Y) : 0;
            double tilt = Math.Atan2(side * across, z.Z);
            // Dead on edge-on the map's plane has no point under the site (ColonyPin.CameraPoint): far less than a pixel off it.
            if (Math.Abs(Math.Cos(tilt)) < 2 * ExactScaleY)
                tilt = side * (Math.PI / 2 - 2 * ExactScaleY);
            double c = Math.Cos(roll), s = Math.Sin(roll);
            return (Math.Atan2(-(c * y.X + s * y.Y), c * x.X + s * x.Y), tilt - MaxTiltDegrees * Math.PI / 180, roll);
        }

        // The same view in the numbers nearest to those of near, whole turns or the other way there: for going from one to the next evenly.
        static (double Azimuth, double Tilt, double Roll) Nearest((double Azimuth, double Tilt, double Roll) orbit, (double Azimuth, double Tilt, double Roll) near)
        {
            const double Full = MaxTiltDegrees * Math.PI / 180;
            (double Azimuth, double Tilt, double Roll) Near(double azimuth, double tilt, double roll)
                => (near.Azimuth + Math.IEEERemainder(azimuth - near.Azimuth, 2 * Math.PI), tilt, near.Roll + Math.IEEERemainder(roll - near.Roll, 2 * Math.PI));
            double Off((double Azimuth, double Tilt, double Roll) o)
                => Math.Abs(o.Azimuth - near.Azimuth) + Math.Abs(o.Tilt - near.Tilt) + Math.Abs(o.Roll - near.Roll);
            var one = Near(orbit.Azimuth, orbit.Tilt, orbit.Roll);
            var other = Near(orbit.Azimuth + Math.PI, -(orbit.Tilt + Full) - Full, orbit.Roll + Math.PI);
            return Off(other) < Off(one) ? other : one;
        }

        static (double Azimuth, double Tilt, double Roll) Between((double Azimuth, double Tilt, double Roll) from, (double Azimuth, double Tilt, double Roll) to, double share)
            => (from.Azimuth + (to.Azimuth - from.Azimuth) * share, from.Tilt + (to.Tilt - from.Tilt) * share, from.Roll + (to.Roll - from.Roll) * share);

        /// <summary>How far above the ground at the horizon the viewer stays when the player turns the view about a followed shuttle or
        /// pod, degrees (<see cref="KeepOverGround"/>).</summary>
        public const double LeastElevationDegrees = 3;

        // How close to straight across the screen the ground's up may be turned: its part along the view's turn, at least.
        const double LeastUpright = 0.35;

        /// <summary>
        /// Holds the player's view of a followed shuttle or pod above the ground under it: anywhere from low over the horizon on the
        /// near side (<see cref="LeastElevationDegrees"/>; lower with height, as the horizon sinks) up over the top and down to the same on
        /// the far side. The view's tilt stands the viewer asin(A·cos(tilt + φ)) above the horizontal, where the local up, turned by the
        /// azimuth, is A cos φ out of the map and A sin φ up the screen; the turn too is held where A leaves room to look down from.
        /// Nothing with no focus or no ground.
        /// </summary>
        public void KeepOverGround()
        {
            if (_focus_m == null || !(_groundRadius > 0))
                return;
            var up = FocusM - _groundCentre;
            double r = up.Length();
            if (!(r > 0))
                return;
            up /= r;
            const double Deg = Math.PI / 180;
            double least = LeastElevationDegrees * Deg - Math.Acos(Math.Min(1, _groundRadius / r));
            double flat = Math.Sqrt(up.X * up.X + up.Y * up.Y);
            double upright = LeastUpright * Math.Clamp(least / (LeastElevationDegrees * Deg), 0, 1);
            if (upright > Math.Abs(up.Z) && flat > 0)
            {
                // Off the turn at which up points up the screen (or, for a viewer over the top, down it) by no more than this.
                double most = Math.Acos(Math.Min(1, Math.Sqrt(upright * upright - up.Z * up.Z) / flat));
                double straight = Math.PI / 2 - Math.Atan2(up.Y, up.X), off = Math.IEEERemainder(_azimuth - straight, 2 * Math.PI);
                if (Math.Abs(off) > Math.PI / 2)
                {
                    straight += Math.PI;
                    off = Math.IEEERemainder(_azimuth - straight, 2 * Math.PI);
                }
                _azimuth = Math.IEEERemainder(straight + Math.Clamp(off, -most, most), 2 * Math.PI);
            }
            double toward = up.X * Math.Sin(_azimuth) + up.Y * Math.Cos(_azimuth);
            double a = Math.Sqrt(up.Z * up.Z + toward * toward), phi = Math.Atan2(toward, up.Z);
            if (!(a > 0))
                return;
            double reach = Math.Acos(Math.Clamp(Math.Sin(least) / a, -1, 1)), full = MaxTiltDegrees * Deg;
            double lean = Math.IEEERemainder(full + _userTilt + phi, 2 * Math.PI);
            double held = Math.Clamp(lean, -reach, reach);
            // The same view, whole turns apart, within what FullTiltRad gives.
            double tilt = held - phi;
            if (tilt < MinOrbitTiltDegrees * Deg)
                tilt += 2 * Math.PI;
            else if (tilt > MaxUserTiltDegrees * Deg)
                tilt -= 2 * Math.PI;
            if (Math.Abs(tilt - full - _userTilt) > 1e-9)
                _userTilt = tilt - full;
        }

        /// <summary>
        /// How far toward the viewer a point in the map plane is, metres (larger is nearer; 0 for every point when not tilted):
        /// the view-frame Z of <see cref="MapFrames.WorldToView"/>, -(y turned by the azimuth)·sin(tilt), from the camera's point.
        /// The view is orthographic, so this orders the map's things for drawing: a point outside a sphere is in front of it
        /// exactly when its depth is above the sphere centre's (map-zoom item 3).
        /// </summary>
        public double ViewDepth(Orbital.Vector3 worldM)
        {
            double tilt = TiltRad;
            if (tilt == 0)
                return 0;
            var cam = CameraWorldPosition;
            double dx = worldM.X - cam.X, dy = worldM.Y - cam.Y;
            double a = Azimuth;
            double ry = a == 0 ? dy : dx * SinAzimuth(a) + dy * CosAzimuth(a);
            return -ry * SinTilt(tilt);
        }

        // The sine and cosine of the view's turn, tilt and roll, kept while each stays the same: every point projected asks for them.
        struct SinCos
        {
            double _angle, _sin, _cos;

            public SinCos() => _cos = 1;

            public (double Sin, double Cos) Of(double angle)
            {
                if (BitConverter.DoubleToInt64Bits(angle) != BitConverter.DoubleToInt64Bits(_angle))
                {
                    _angle = angle;
                    _sin = Math.Sin(angle);
                    _cos = Math.Cos(angle);
                }
                return (_sin, _cos);
            }
        }

        SinCos _azimuthTurn = new(), _tiltTurn = new(), _rollTurn = new();

        double SinAzimuth(double a) => _azimuthTurn.Of(a).Sin;
        double CosAzimuth(double a) => _azimuthTurn.Of(a).Cos;
        double SinTilt(double t) => _tiltTurn.Of(t).Sin;
        double CosTilt(double t) => _tiltTurn.Of(t).Cos;

        // ----- the eye: where a camera would stand for this view, so a sphere behind it is not drawn over the focus -----

        /// <summary>The vertical field of view the eye is placed for, degrees: the eye stands where a 60° view would show the
        /// window's height in metres.</summary>
        public const double EyeFovDegrees = 60;
        /// <summary>How far in front of the eye the near plane is, as a part of the eye distance.</summary>
        public const double NearPlaneFraction = 0.05;

        /// <summary>
        /// How far the eye stands from the camera's point toward the viewer, metres: the window's height in metres
        /// (<paramref name="viewHeightPx"/> / <paramref name="zoomLevel"/> AU) over 2·tan(<see cref="EyeFovDegrees"/>/2), about
        /// 0.87 of it. Zoomed in, the eye comes close; zoomed out, it goes far.
        /// </summary>
        public static double EyeDistance_m(double zoomLevel, double viewHeightPx)
            => Distance.AuToMt(viewHeightPx / zoomLevel) / EyeFovSpan;

        static readonly double EyeFovSpan = 2 * Math.Tan(EyeFovDegrees * Math.PI / 360);

        /// <summary>The eye distance for this camera's zoom and window, metres (<see cref="EyeDistance_m(double, double)"/>).</summary>
        public double EyeDistance_m() => EyeDistance_m(ZoomLevel, ViewPortSize.Y);

        /// <summary>
        /// Whether a sphere is hidden from the camera's point by the near plane, so it must not be drawn over it.
        /// (<paramref name="dx"/>, <paramref name="dy"/>) is its centre in the map plane from the camera's point, metres. In the
        /// view frame its centre is at X = x turned by <paramref name="azimuth"/>, Y = (y turned)·cos(tilt) and depth
        /// Z = -(y turned)·sin(tilt) toward the viewer (<see cref="ViewDepth"/>); the eye is at depth <paramref name="eye_m"/>
        /// and the near plane at P = eye·(1 - <see cref="NearPlaneFraction"/>). Seen along the view, a sphere shows only the side
        /// facing the viewer, all at depth Z or more, so it is behind the camera when
        /// <list type="bullet">
        /// <item>its centre is at or past the near plane (Z ≥ P): all of its facing side is behind the eye; or</item>
        /// <item>it covers the camera's point on screen and the side facing the viewer there, depth Z + √(R² - X² - Y²), is at or
        /// past the near plane: the camera stands between the point and the sphere (or inside the sphere).</item>
        /// </list>
        /// Never when not tilted (the map seen from straight down keeps every sphere), nor when the camera's point is inside the
        /// sphere (the camera is on that body).
        /// </summary>
        public static bool SphereBehindEye(double dx, double dy, double radius_m, double tilt, double azimuth, double eye_m)
        {
            if (tilt == 0)
                return false;
            double ca = Math.Cos(azimuth), sa = Math.Sin(azimuth);
            double x = dx * ca - dy * sa, ry = dx * sa + dy * ca;
            double y = ry * Math.Cos(tilt), z = -ry * Math.Sin(tilt);
            double r2 = radius_m * radius_m;
            if (x * x + y * y + z * z <= r2)
                return false;
            double near = eye_m * (1 - NearPlaneFraction);
            if (z >= near)
                return true;
            double across2 = x * x + y * y;
            return across2 < r2 && z + Math.Sqrt(r2 - across2) >= near;
        }

        /// <summary>Whether a sphere at <paramref name="centreM"/> of radius <paramref name="radius_m"/> is behind this camera
        /// (<see cref="SphereBehindEye"/> at this tilt, turn and <see cref="EyeDistance_m()"/>).</summary>
        public bool IsBehindCamera(Orbital.Vector3 centreM, double radius_m)
        {
            if (HasFocus)
            {
                var (x, y, z) = FromFocus(Flat(centreM));
                double share = ViewBlend * GroundShareNow(), near = EyeDistance_m() * (1 - NearPlaneFraction);
                double across2 = x * x + y * y, r2 = radius_m * radius_m;
                return share * z >= near || across2 < r2 && share * (z + Math.Sqrt(r2 - across2)) >= near;
            }
            // An orthographic view has no eye to be behind.
            if (MapPerspectiveBlend == 0)
                return false;
            var cam = CameraWorldPosition;
            // Part way to orthographic, depths count for less: the same as the eye standing farther off.
            return SphereBehindEye(centreM.X - cam.X, centreM.Y - cam.Y, radius_m, TiltRad, Azimuth, EyeDistance_m() / (1 - SurfaceShare));
        }

        /// <summary>A map-plane direction turned by the view's <see cref="Azimuth"/> (as everything on the map is drawn).</summary>
        public (double x, double y) TurnByAzimuth((double x, double y) d)
        {
            double a = Azimuth;
            if (a == 0)
                return d;
            double c = Math.Cos(a), s = Math.Sin(a);
            return (d.x * c - d.y * s, d.x * s + d.y * c);
        }

        /// <summary>Puts the player's turn and tilt change back to none.</summary>
        public void ResetOrbit()
        {
            SetOrbit(default);
            _siteView = null;
        }

        /// <summary>
        /// How much the tilt shortens the map's Y on screen: cos of the tilt. The camera looks down on the z = 0 plane at an angle
        /// with no perspective, so the plane's Y (after the turn) shrinks by this about the window's middle and X is unchanged;
        /// a sphere stays a circle of its full radius, and an orbit ring becomes an ellipse.
        /// </summary>
        public double TiltScaleY => CosTilt(TiltRad);

        /// <summary>A map-plane offset (world X, Y) as a screen offset in the same units: turned by <see cref="Azimuth"/>, Y
        /// shortened by the tilt, rolled and flipped (screen Y runs down).</summary>
        public (double x, double y) PlaneToScreen(double dx, double dy)
        {
            var (sa, ca) = _azimuthTurn.Of(Azimuth);
            var (x, y) = Rolled(dx * ca - dy * sa, (dx * sa + dy * ca) * TiltScaleY);
            return (x, -y);
        }

        // A view offset (Y up the screen) before the roll as one after it.
        (double x, double y) Rolled(double x, double y)
        {
            double r = Roll;
            if (r == 0)
                return (x, y);
            var (s, c) = _rollTurn.Of(r);
            return (x * c - y * s, x * s + y * c);
        }

        // The inverse of Rolled.
        (double x, double y) Unrolled(double x, double y)
        {
            double r = Roll;
            if (r == 0)
                return (x, y);
            double c = Math.Cos(r), s = Math.Sin(r);
            return (x * c + y * s, -x * s + y * c);
        }

        /// <summary>
        /// Colony ground patch 1223: true while the camera is pinned to a colony on a body's surface (set each frame by the map,
        /// <see cref="Rendering.ColonyPin"/>). The map plane is then orthographic (<see cref="MapPerspectiveBlend"/> 0) at any tilt, and no
        /// body is behind the eye (<see cref="IsBehindCamera"/>); the colony's ground and what stands on it are seen in perspective from
        /// an eye over it (<see cref="SurfacePerspectiveBlend"/>, <see cref="SurfaceEyeFrom"/>).
        /// </summary>
        public bool PinnedOnSurface { get; set; }

        // How far the view is from the projection PinnedOnSurface asks for: only in a transition, and after one is cancelled.
        double _projectionLeft;
        // The zoom up to which that may change (CameraPath.HandoffZoom).
        double _handoffZoom;

        /// <summary>How far the view is a colony's orthographic one, 0..1: 1 while <see cref="PinnedOnSurface"/> and 0 otherwise, in
        /// between only in a smooth transition from one to the other.</summary>
        public double SurfaceShare => Math.Clamp((PinnedOnSurface ? 1 : 0) + _projectionLeft, 0, 1);

        // ----- smooth transitions: Zoom to this, between things near each other -----

        /// <summary>A transition under way (<see cref="FlyTo(int, string, GlobalUIState, float, bool)"/>). The camera is already pinned to
        /// the target; this is where it comes from, which moves on too.</summary>
        sealed class Flight
        {
            /// <summary>What the camera was pinned to (null: free), and its point from there.</summary>
            public IPosition? From;
            public int FromId;
            /// <summary>From a colony, the place looked at in its site's frame (<see cref="_siteOffset"/>); null when it is still to be worked out.</summary>
            public Orbital.Vector3? FromOffset;
            public bool FromOnSurface;
            /// <summary>The start's last known place, world metres.</summary>
            public Orbital.Vector3 FromM;
            public float FromZoom, ToZoom;
            public double FromSurfaceShare;
            /// <summary>The view's turn, tilt and roll at the start, and at the end as it is now.</summary>
            public (double Azimuth, double Tilt, double Roll) FromOrbit, ToOrbit;
            /// <summary>The map's own turn and tilt (<see cref="_mapOrbit"/>).</summary>
            public (double Azimuth, double Tilt) MapOrbit;
            /// <summary>To a colony, how its site is to be seen (<see cref="_siteView"/>).</summary>
            public Rendering.ColonySurfaceFrame? ToView;
            /// <summary>Planned in the first frame, when the ends' places are known.</summary>
            public Rendering.CameraPath? Path;
            public double Seconds;
        }

        Flight? _flight;
        // The place the camera looks at in the pinned colony's site frame (metres east, north, up), once the player has panned or taken
        // over a transition to it (null: the site). Kept there, it stays put as the body turns, and the view turns about it.
        Orbital.Vector3? _siteOffset;
        // The pinned colony's site as the last frame had it.
        Rendering.SurfaceSite? _site;
        // The turn and tilt change the map had before the view was turned to a colony's site, for when it leaves the colony.
        (double Azimuth, double Tilt)? _mapOrbit;
        // The next frame works _siteOffset out from where the camera is.
        bool _holdPlace;
        // The next frame turns the view so the pinned colony's site faces the viewer.
        bool _faceSite;
        // How the pinned colony's site is seen, its up, east and north in the view (null: as the next frame finds it): kept as its body
        // turns, and turned by the player (TurnSite).
        Rendering.ColonySurfaceFrame? _siteView;
        // The view turns with the pinned colony's ground: not from far out, nor while a shuttle or pod is followed.
        bool _turnsWithSite;
        // Close in again, the view goes back to _siteView from _returnFrom over TiltEaseSeconds; _returnTo is where that is now. When the site
        // has gone far round meanwhile, the place looked at goes back to it too, else to the ground it was over: by _returnPlace (as
        // _siteOffset). _siteDrift is how far the body has turned the ground from under that place, seen from far out.
        (double Azimuth, double Tilt, double Roll) _returnFrom, _returnTo;
        double _returnT = TiltEaseSeconds, _returnShare = 1;
        Orbital.Vector3 _returnPlace, _siteDrift;
        // A frame of the map has been drawn from this camera since it was last put somewhere new.
        bool _viewShown;

        /// <summary>True while a smooth transition moves the camera.</summary>
        internal bool InTransition => _flight != null;

        /// <summary>Whether there is a view on screen to move from: the map has drawn a frame since the system was shown
        /// (<see cref="ForgetView"/>) and the window has a size.</summary>
        internal bool CanTransition
        {
            get
            {
                var size = ViewPortSize;
                return _viewShown && !HasFocus && size.X > 1 && size.Y > 1 && ZoomLevel > 0;
            }
        }

        /// <summary>Another system is shown: the next Zoom to this has nothing to move from until a frame of it is drawn.</summary>
        internal void ForgetView() => _viewShown = false;

        /// <summary>
        /// Pins to an entity as <see cref="PinToEntity"/> does, but moves there from the view as it is, with the zoom, over
        /// <see cref="Rendering.CameraPath.Seconds"/> (<see cref="StepTransition"/>, each frame). <paramref name="onSurface"/>: it is a
        /// colony with a site. The player's pan, zoom or turn, or another pin, ends it at once (<see cref="CancelTransition"/>).
        /// </summary>
        internal void FlyTo(int entityId, string systemId, GlobalUIState state, float zoom, bool onSurface)
            => FlyTo(entityId, new SnapshotPosition(state, systemId, entityId), zoom, onSurface);

        /// <inheritdoc cref="FlyTo(int, string, GlobalUIState, float, bool)"/>
        internal void FlyTo(int entityId, IPosition position, float zoom, bool onSurface)
        {
            CancelTransition();
            bool fromSurface = IsPinnedToEntity && PinnedOnSurface;
            var orbit = OrbitNow;
            var eyeSite = _eyeSite;
            var flight = new Flight
            {
                From = IsPinnedToEntity ? _entityPosDB : null,
                FromId = PinnedEntityGuid,
                FromOffset = !fromSurface ? _camWorldPos_m : _holdPlace ? null : _siteOffset ?? Orbital.Vector3.Zero,
                FromOnSurface = fromSurface,
                FromM = CameraWorldPosition,
                FromZoom = ZoomLevel,
                ToZoom = (float)Math.Clamp((double)zoom, MinZoomLevel, MaxZoomLevel),
                FromSurfaceShare = SurfaceShare,
            };
            Pin(entityId, position);
            // The ground's perspective goes on from where it was until the first step has the transition's ends.
            _eyeSite = eyeSite;
            flight.MapOrbit = UserOrbit;
            flight.FromOrbit = (_azimuth, _userTilt, _roll) = orbit;
            PlaceAt(flight.FromM);
            PinnedOnSurface = onSurface;
            _projectionLeft = flight.FromSurfaceShare - (onSurface ? 1 : 0);
            _flight = flight;
        }

        /// <summary>
        /// One frame of a transition: the zoom, the turn, the projection and the camera's point, after <see cref="AdvanceView"/> and
        /// before anything is placed on screen. Both ends are where they are now, so it lands on a target that moves.
        /// <paramref name="siteAt"/> gives a colony's site (null for anything else). False when there is none to step.
        /// </summary>
        internal bool StepTransition(double dtSeconds, Func<int, Rendering.SurfaceSite?> siteAt)
        {
            if (_flight is not { } f)
                return false;
            var toSite = siteAt(PinnedEntityGuid);
            var fromSite = f.FromOnSurface ? siteAt(f.FromId) : null;
            PinnedOnSurface = toSite != null;
            _eyeSite = toSite ?? fromSite ?? _eyeSite;

            if (f.Path == null)
            {
                f.ToOrbit = (f.MapOrbit.Azimuth, f.MapOrbit.Tilt, 0);
                if (toSite is { } site)
                {
                    f.ToOrbit = FacingOrbit(site.Up);
                    f.ToView = Seen(site.Frame, f.ToOrbit);
                    _mapOrbit = f.MapOrbit;
                }
                // The short way round.
                f.ToOrbit.Azimuth = f.FromOrbit.Azimuth + Math.IEEERemainder(f.ToOrbit.Azimuth - f.FromOrbit.Azimuth, 2 * Math.PI);
                f.ToOrbit.Roll = f.FromOrbit.Roll + Math.IEEERemainder(f.ToOrbit.Roll - f.FromOrbit.Roll, 2 * Math.PI);
                Orbital.Vector3 from = StartNow(f, fromSite), to = TargetNow(toSite);
                double reach = (Flat(from) - Flat(to)).Length();
                if ((toSite ?? fromSite) is { } ground && SurfaceShare != (PinnedOnSurface ? 1 : 0))
                {
                    // The body has to be in sight for the change of projection not to show; a tilted view reaches past its edge.
                    var centre = Flat(ground.BodyCentreM);
                    reach = Math.Max(Math.Max(reach, 1.75 * ground.RadiusM),
                        Math.Max((Flat(from) - centre).Length(), (Flat(to) - centre).Length()));
                }
                var size = ViewPortSize;
                f.Path = new Rendering.CameraPath(f.FromZoom, f.ToZoom, reach, Math.Min(size.X, size.Y));
                _handoffZoom = f.Path.HandoffZoom;
            }

            f.Seconds += double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0, 0.1) : 0;
            bool done = f.Seconds >= f.Path.Seconds;
            double e = done ? 1 : f.Path.Ease(f.Seconds);
            ZoomLevel = done ? f.ToZoom : (float)Math.Clamp(f.Path.ZoomAt(e), MinZoomLevel, MaxZoomLevel);
            // A colony's ground turns on the way there: it lands on the view of it as it is then.
            if (toSite is { } ground2 && f.ToView is { } view)
                f.ToOrbit = Nearest(OrbitSeeing(view, ground2.Frame), f.ToOrbit);
            SetOrbit(Between(f.FromOrbit, f.ToOrbit, e));
            _projectionLeft = done ? 0 : (f.FromSurfaceShare - (PinnedOnSurface ? 1 : 0)) * (1 - f.Path.HandoffAt(e));

            // A site's place on the map's plane is by the view's turn and tilt, so after them.
            var target = TargetNow(toSite);
            f.FromM = StartNow(f, fromSite);
            PlaceAt(done ? target : target + (f.FromM - target) * (1 - f.Path.MoveShareAt(e)));
            if (done)
            {
                _flight = null;
                _siteView = f.ToView;
                _turnsWithSite = toSite != null;
            }
            ZoomOccured?.Invoke(this, ZoomLevel);
            return true;
        }

        Orbital.Vector3 TargetNow(Rendering.SurfaceSite? site)
            => site is { } s ? Rendering.ColonyPin.CameraPoint(this, s) : _entityPosDB!.AbsolutePosition;

        // Where the transition's start is now; where it last was when a colony it started from is gone.
        Orbital.Vector3 StartNow(Flight f, Rendering.SurfaceSite? site)
        {
            if (f.FromOnSurface)
            {
                if (site is not { } s)
                    return f.FromM;
                f.FromOffset ??= OnGround(s, f.FromM - Rendering.ColonyPin.CameraPoint(this, s));
                return Rendering.ColonyPin.CameraPoint(this, s, f.FromOffset.Value);
            }
            return (f.From?.AbsolutePosition ?? Orbital.Vector3.Zero) + (f.FromOffset ?? Orbital.Vector3.Zero);
        }

        /// <summary>
        /// Ends a transition where it is, for the player to take over: the zoom, the view and the camera's point stay, and the pin
        /// stays on the target. On the way to a colony the camera then keeps its place over the ground instead of jumping to the site.
        /// Nothing when there is none.
        /// </summary>
        internal void CancelTransition()
        {
            if (_flight == null)
                return;
            _flight = null;
            _holdPlace = PinnedOnSurface;
        }

        /// <summary>
        /// The pinned colony's frame outside a transition: the camera's point on its site, or on the ground the player panned to or left it
        /// over (<see cref="CancelTransition"/>), and the view turned with that ground, so that it stays as it is on screen while its body
        /// spins (<see cref="Roll"/>). From far out, where the whole body is well inside the window, the view stands still and the body turns
        /// under it; close in again it eases back to the colony as it was seen.
        /// </summary>
        internal void HoldSite(Rendering.SurfaceSite site)
        {
            if (_faceSite)
            {
                _mapOrbit = UserOrbit;
                SetOrbit(FacingOrbit(site.Up));
                _siteView = null;
            }
            _mapOrbit ??= UserOrbit;
            _faceSite = false;
            _site = _eyeSite = site;
            // What a cancelled transition has left of its projection goes by that transition's own.
            if (_projectionLeft == 0)
            {
                var size = ViewPortSize;
                _handoffZoom = Rendering.CameraPath.PathShare * Math.Min(size.X, size.Y) / Distance.MToAU(1.75 * site.RadiusM);
            }
            bool far = ZoomLevel <= _handoffZoom;
            // Seen from far out, a place kept over the ground would swing round with the body's spin: it is kept from the body there.
            bool keepPlace = _holdPlace || _siteOffset != null && far;
            // Out from close in, with what was left of a way back.
            if (far && _turnsWithSite)
                _siteDrift = _returnPlace * (1 - _returnShare);
            if (keepPlace)
            {
                var place = OnGround(site, CameraWorldPosition - Rendering.ColonyPin.CameraPoint(this, site));
                if (!_holdPlace && _siteOffset is { } was)
                    _siteDrift += place - was;
                _siteOffset = place;
            }
            _holdPlace = false;
            if (_siteView == null)
                _siteView = SeenNow(site.Frame);
            else if (!far)
                TurnWithSite(site);
            _turnsWithSite = !far;
            if (!keepPlace)
                PlaceAt(Rendering.ColonyPin.CameraPoint(this, site, _siteOffset ?? Orbital.Vector3.Zero));
        }

        // Turns the view to see the site as _siteView has it: at once while it turned with the ground last frame, else easing back to it.
        void TurnWithSite(in Rendering.SurfaceSite site)
        {
            if (!_turnsWithSite)
            {
                // One left on its side, by a transition the player cut short, is stood up instead.
                var kept = _siteView!.Value;
                if (kept.Up.Z < Math.Sin(LeastSiteElevationDegrees * Math.PI / 180) || kept.Up.Y < 0)
                    _siteView = kept = Seen(site.Frame, FacingOrbit(site.Up));
                var now = SeenNow(site.Frame);
                double turned = (Orbital.Vector3.Dot(now.Up, kept.Up) + Orbital.Vector3.Dot(now.East, kept.East) + Orbital.Vector3.Dot(now.North, kept.North) - 1) / 2;
                _returnFrom = _returnTo = OrbitNow;
                _returnT = _returnShare = 0;
                _returnPlace = turned < Math.Cos(ReturnPlaceDegrees * Math.PI / 180) ? _siteOffset ?? Orbital.Vector3.Zero : _siteDrift;
                _siteDrift = Orbital.Vector3.Zero;
            }
            double t = _returnT / TiltEaseSeconds, share = t * t * (3 - 2 * t);
            // Less by its share each frame, so what the player pans meanwhile stays.
            if (_siteOffset is { } offset)
                _siteOffset = offset - _returnPlace * (share - _returnShare);
            _returnShare = share;
            var to = OrbitSeeing(_siteView!.Value, site.Frame);
            _returnTo = Nearest(to, _returnTo);
            SetOrbit(t < 1 ? Between(_returnFrom, _returnTo, share) : to);
        }

        // How far a colony may have turned from how it was seen, while seen from far out, for the view to go back to the ground the player had
        // in the middle (less what the body turned it by) and not to the colony itself, degrees.
        const double ReturnPlaceDegrees = 15;

        // A move of the camera's point over the map's plane (metres) as one over the ground at a site, in its frame: along the view onto
        // the ground, so it is the same on screen. Linear. Ground seen all but edge-on is not quite reached.
        Orbital.Vector3 OnGround(in Rendering.SurfaceSite site, Orbital.Vector3 planeM)
        {
            var (x, y, z) = Rendering.MapFrames.ViewToWorld(0, 0, 1, TiltRad, Azimuth, Roll);
            var toViewer = new Orbital.Vector3(x, y, z);
            var ground = site.Frame;
            double facing = Orbital.Vector3.Dot(toViewer, ground.Up);
            facing = facing < 0 ? Math.Min(facing, -0.1) : Math.Max(facing, 0.1);
            var at = planeM - toViewer * (Orbital.Vector3.Dot(planeM, ground.Up) / facing);
            return new Orbital.Vector3(Orbital.Vector3.Dot(at, ground.East), Orbital.Vector3.Dot(at, ground.North), Orbital.Vector3.Dot(at, ground.Up));
        }

        /// <summary>Has the next frame turn the view to the pinned colony's site (<see cref="FacingOrbit"/>): any pin without a transition.</summary>
        internal void FaceSite() => _faceSite = true;

        /// <summary>How high the viewer is to stand over a colony's site, at least, degrees over the horizon there: for Zoom to this to
        /// leave the view alone, and when the player turns it.</summary>
        public const double LeastSiteElevationDegrees = 15;

        // The least the map's plane may be shortened by the tilt with the camera on a colony's site: closer to edge-on it has no point under
        // the site to put the camera on (ScreenToPlane).
        const double LeastSiteScaleY = 1.2 * MinPanScaleY;

        /// <summary>
        /// The turn, tilt change (<see cref="UserOrbit"/>) and roll for a colony's site, whose ground's up in the world is
        /// <paramref name="up"/>, to face the viewer with its up up the screen, so its buildings stand upright: the ones now when they
        /// nearly do that, else the view <see cref="SteerOverGround"/> gives a followed ferry over it, with up straight up the screen
        /// from <see cref="SteerElevationDegrees"/> over the horizon. The tilt may be negative, as there.
        /// </summary>
        internal (double Azimuth, double Tilt, double Roll) FacingOrbit(Orbital.Vector3 up)
        {
            const double Deg = Math.PI / 180;
            if (SiteUpright(up, FullTiltRad, _azimuth, _roll) && Math.Abs(Math.Cos(FullTiltRad)) >= LeastSiteScaleY
                && Math.Abs(Rendering.MapFrames.WorldToView(up.X, up.Y, up.Z, FullTiltRad, _azimuth, _roll).x) <= Math.Sin(15 * Deg))
                return OrbitNow;
            double lat = Math.Asin(Math.Clamp(up.Z, -1, 1)), tilt = lat - SteerElevationDegrees * Deg;
            // Short of edge-on, from lower over the ground, as long as that is not too low.
            double edge = -Math.Acos(1.01 * LeastSiteScaleY);
            if (tilt < edge && lat - edge >= LeastSiteElevationDegrees * Deg)
                tilt = edge;
            // At a pole any turn does.
            double turn = Math.Sqrt(up.X * up.X + up.Y * up.Y) > 1e-9 ? Math.PI / 2 - Math.Atan2(up.Y, up.X) : _azimuth;
            return (Math.IEEERemainder(turn, 2 * Math.PI), tilt - MaxTiltDegrees * Deg, 0);
        }

        // ----- the focus: a point in space the camera looks at (camera follow), off the map's plane -----

        // The focus, held from the pinned entity as _camWorldPos_m is (null: the camera looks at its point on the map's plane), and
        // the ball of ground it may be near (radius 0: none).
        Orbital.Vector3? _focus_m;
        Orbital.Vector3 _groundCentre;
        double _groundRadius;

        /// <summary>
        /// True while the camera looks at a point in space (<see cref="LookAt"/>: a followed shuttle or pod) instead of a point on the
        /// map's plane. Ships are then drawn orthographically about it (<see cref="PerspectiveBlend"/> 0: a shuttle and the ship it
        /// docks at keep their true sizes and places), and stars and bodies in perspective from its real depth
        /// (<see cref="SphereOnScreen"/>).
        /// </summary>
        public bool HasFocus => _focus_m.HasValue;

        /// <summary>The point the camera looks at, world metres: the focus, else its point on the map's plane.</summary>
        public Orbital.Vector3 FocusM => _focus_m is { } f
            ? (IsPinnedToEntity && _entityPosDB != null ? Flat(_entityPosDB.AbsolutePosition) + f : f)
            : Flat(CameraWorldPosition);

        static Orbital.Vector3 Flat(Orbital.Vector3 v) => new(v.X, v.Y, 0);

        /// <summary>
        /// Looks at <paramref name="worldM"/> (its Z its height out of the map; the map's bodies and ships lie at Z 0), over the ground
        /// of the body centred at <paramref name="groundCentreM"/> of radius <paramref name="groundRadiusM"/> (0: none near). A point
        /// under the ground is brought up to it. The camera's point on the plane is put where the focus is seen, so all that is drawn
        /// from it still lines up. Keeps the pin; not a pan.
        /// </summary>
        public void LookAt(Orbital.Vector3 worldM, Orbital.Vector3 groundCentreM = default, double groundRadiusM = 0)
        {
            _groundCentre = Flat(groundCentreM);
            _groundRadius = groundRadiusM > 0 ? groundRadiusM : 0;
            if (_groundRadius > 0)
            {
                var up = worldM - _groundCentre;
                double r = up.Length();
                if (r < _groundRadius)
                    worldM = r > 0 ? _groundCentre + up * (_groundRadius / r) : _groundCentre + new Orbital.Vector3(0, 0, _groundRadius);
            }
            var pin = IsPinnedToEntity && _entityPosDB != null ? _entityPosDB.AbsolutePosition : Orbital.Vector3.Zero;
            _focus_m = worldM - Flat(pin);
            _siteOffset = null;
            _siteDrift = Orbital.Vector3.Zero;
            _turnsWithSite = false;
            var (vx, vy, _) = Rendering.MapFrames.WorldToView(0, 0, worldM.Z, TiltRad, Azimuth, Roll);
            var (x, y) = ScreenToPlane(vx, -vy);
            PlaceAt(new Orbital.Vector3(worldM.X + x, worldM.Y + y, pin.Z));
        }

        /// <summary>Back to looking at the camera's point on the map's plane.</summary>
        public void ClearFocus()
        {
            _focus_m = null;
            _groundRadius = 0;
            if (!PinnedOnSurface)
                LevelMap();
        }

        // The map's own view is never rolled, nor tipped the other way (SteerOverGround, FacingOrbit): the same viewer, the map's far side up.
        void LevelMap()
        {
            double full = MaxTiltDegrees * Math.PI / 180;
            _roll = 0;
            _userTilt = Math.Min(_userTilt, MaxUserTiltDegrees * Math.PI / 180 - full);
            if (FullTiltRad < 0)
            {
                _userTilt = Math.Min(-FullTiltRad, MaxUserTiltDegrees * Math.PI / 180) - full;
                _azimuth = Math.IEEERemainder(_azimuth + Math.PI, 2 * Math.PI);
            }
        }

        /// <summary>
        /// Turns and tilts the view so the ground under the focus lies at the bottom of the screen: the focus's direction from the
        /// ground's centre (straight up, there) points straight up the screen, seen from <see cref="SteerElevationDegrees"/> above the
        /// horizon, easing over about a third of a second of <paramref name="dtSeconds"/>. The same from the pad to orbit, so a ride has
        /// no turn of its own; a colony's site is never seen edge-on, and what flies over it is never behind its planet. It takes the
        /// view's turn and tilt alone (the tilt may go negative), so everything drawn by those two follows. Nothing with no focus or no ground.
        /// </summary>
        public void SteerOverGround(double dtSeconds)
        {
            if (_focus_m == null || !(_groundRadius > 0) || !AutoTilt)
                return;
            var up = FocusM - _groundCentre;
            double length = up.Length();
            if (!(length > 0))
                return;
            const double Deg = Math.PI / 180;
            double lat = Math.Asin(Math.Clamp(up.Z / length, -1, 1));
            // Turned by the azimuth, the up direction's part in the map's plane points up the screen. At a pole it has none and any turn does.
            double pole = Math.Clamp((Math.Abs(lat) / Deg - 80) / 8, 0, 1);
            double turn = Math.IEEERemainder(Math.PI / 2 - Math.Atan2(up.Y, up.X) - _azimuth, 2 * Math.PI) * (1 - pole);
            // Tilted by t it then stands lat - t toward the viewer (MapFrames.WorldToView): the elevation wanted.
            Ease(_azimuth + turn, lat - SteerElevationDegrees * Deg - MaxTiltDegrees * Deg, dtSeconds);
        }

        /// <summary>How far above the horizon the viewer stands over the ground under the focus, degrees (<see cref="SteerOverGround"/>):
        /// high enough that a colony's tiles keep most of their area, low enough that the planet's edge shows below the sky from orbit.</summary>
        public const double SteerElevationDegrees = 38;

        /// <summary>Eases the player's turn and tilt change (<see cref="UserOrbit"/>) toward the given ones; exactly there once near.</summary>
        public void Ease(double azimuth, double userTilt, double dtSeconds)
        {
            double k = 1 - Math.Exp(-4 * Math.Max(0, dtSeconds));
            double turn = Math.IEEERemainder(azimuth - _azimuth, 2 * Math.PI);
            _azimuth = Math.IEEERemainder(_azimuth + (Math.Abs(turn) < 1e-4 ? turn : k * turn), 2 * Math.PI);
            double full = MaxTiltDegrees * Math.PI / 180;
            double tilt = Math.Clamp(userTilt, MinSteeredTiltDegrees * Math.PI / 180 - full, MaxUserTiltDegrees * Math.PI / 180 - full) - _userTilt;
            _userTilt += Math.Abs(tilt) < 1e-4 ? tilt : k * tilt;
        }

        /// <summary>Focus heights, in radii of the ground's body, between which its drawing passes from the ground seen close
        /// (<see cref="GroundShare"/>) to the whole planet as a ship in orbit sees it.</summary>
        public const double GroundLowRadii = 2e-4, GroundHighRadii = 0.01;

        /// <summary>
        /// How much of a body's real depth its drawing takes, 0..1 (1: the plain perspective a pinned ship has). A body is drawn as one
        /// sphere in one scale; with its centre's depth (thousands of km) that scale is nothing like the ground's just under the focus.
        /// So low over the ground the sphere takes the ground's own depth behind the focus (0 on the ground: the ground is at the
        /// focus's scale), and from <see cref="GroundLowRadii"/> to <see cref="GroundHighRadii"/> up it passes over, evenly in zoom, to
        /// its centre's. A pure function of the focus's height <paramref name="heightM"/>, the depth of the ground behind it, the
        /// body's centre's depth and radius, and the eye's distance (the zoom).
        /// </summary>
        public static double GroundShare(double heightM, double groundDepthM, double centreDepthM, double radiusM, double eyeM)
        {
            double centre = Math.Max(Math.Abs(centreDepthM), 1e-3 * radiusM);
            if (!(centre > 0) || !(eyeM > 0))
                return 1;
            double t = Math.Clamp(Math.Log(Math.Max(heightM / radiusM, 1e-12) / GroundLowRadii) / Math.Log(GroundHighRadii / GroundLowRadii), 0, 1);
            double w = t * t * (3 - 2 * t);
            if (w >= 1)
                return 1;
            double near = Math.Log(eyeM + Math.Clamp(groundDepthM, 0, centre)), far = Math.Log(eyeM + centre);
            return Math.Clamp((Math.Exp(near + (far - near) * w) - eyeM) / centre, 0, 1);
        }

        // GroundShare for the focus now.
        double GroundShareNow()
        {
            if (!(_groundRadius > 0))
                return 1;
            var up = FocusM - _groundCentre;
            double r = up.Length(), height = Math.Max(0, r - _groundRadius);
            var (_, _, z) = Rendering.MapFrames.WorldToView(up.X, up.Y, up.Z, TiltRad, Azimuth, Roll);
            return GroundShare(height, height / Math.Max(0.2, z / Math.Max(r, 1e-9)), z, _groundRadius, EyeDistance_m());
        }

        /// <summary>
        /// Where a sphere (a star or a body) centred at <paramref name="centreM"/> is drawn: its centre on screen and the scale of its
        /// radius over the zoom's. With no focus the plain projection (<see cref="ViewCoordinateV2_m(Orbital.Vector3)"/>,
        /// <see cref="PerspectiveScale(Orbital.Vector3)"/>). With one, the same perspective from the focus's real depth, close to the
        /// ground by <see cref="GroundShare"/>. It depends on where the camera looks from and its zoom, never on what is followed.
        /// </summary>
        public (Orbital.Vector2 Centre, double Scale) SphereOnScreen(Orbital.Vector3 centreM)
        {
            if (!HasFocus)
                return (ViewCoordinateV2_m(centreM), PerspectiveScale(centreM));
            var (x, y, z) = FromFocus(Flat(centreM));
            double scale = FocusScale(z * GroundShareNow());
            double ppm = ZoomLevel / UniversalConstants.Units.MetersPerAu * scale;
            var c = ViewPortCenter;
            return (new Orbital.Vector2(c.X + x * ppm, c.Y - y * ppm), scale);
        }

        /// <summary>
        /// Where a point near the focus is drawn in true perspective from the focus's depth (a followed shuttle's trail, its dropped
        /// booster): screen place and the scale there over the zoom's, 1 at the focus.
        /// </summary>
        public (Orbital.Vector2 Screen, double Scale) NearFocus(Orbital.Vector3 worldM)
        {
            var (x, y, z) = FromFocus(worldM);
            double scale = FocusScale(z);
            double ppm = ZoomLevel / UniversalConstants.Units.MetersPerAu * scale;
            var c = ViewPortCenter;
            return (new Orbital.Vector2(c.X + x * ppm, c.Y - y * ppm), scale);
        }

        /// <summary>
        /// Whether a star in the sky (<see cref="InSky"/>) is in front of the viewer: in front of the plane through what the camera
        /// looks at, square to the view. One at or behind that plane is behind the viewer and is not drawn.
        /// </summary>
        public bool InSkyInFront(Orbital.Vector3 centreM) => FromFocus(Flat(centreM)).z < 0;

        /// <summary>
        /// Where a star far past everything else drawn stands in the sky behind it, whatever the view's own scale (a colony's and a
        /// followed ferry's are orthographic, which puts a star billions of pixels off): its centre on screen in its true direction from
        /// what the camera looks at, through a view <see cref="EyeFovDegrees"/> high, and the scale of its radius over the zoom's (its
        /// true angular size). In front of the viewer it is at its true perspective place, even when that is outside the window, so a
        /// star outside the view falls off screen. One behind the viewer (<see cref="InSkyInFront"/>) has no place in the view: it is
        /// put far off the window, and <see cref="StarIcon"/> does not draw it (it used to be held at the window's edge, so the Sun
        /// showed pinned to the bottom or a side when the camera was turned away from it).
        /// </summary>
        public (Orbital.Vector2 Centre, double Scale) InSky(Orbital.Vector3 centreM)
        {
            var (x, y, z) = FromFocus(Flat(centreM));
            double distance = Math.Sqrt(x * x + y * y + z * z), eye = EyeDistance_m();
            double scale = distance > 0 ? eye / distance : 1;
            if (z >= 0)
                return (new Orbital.Vector2(-1e9, -1e9), scale);
            double eyePx = eye * ZoomLevel / UniversalConstants.Units.MetersPerAu;
            double k = eyePx / -z;
            var c = ViewPortCenter;
            return (new Orbital.Vector2(c.X + x * k, c.Y - y * k), scale);
        }

        (double x, double y, double z) FromFocus(Orbital.Vector3 worldM)
        {
            var d = worldM - FocusM;
            return Rendering.MapFrames.WorldToView(d.X, d.Y, d.Z, TiltRad, Azimuth, Roll);
        }

        double FocusScale(double zView)
        {
            double eye = EyeDistance_m();
            if (!(eye > 0) || !double.IsFinite(eye))
                return 1;
            return eye / Math.Max(eye - ViewBlend * zView, eye * NearPlaneFraction);
        }

        /// <summary>How far perspective projection is blended in, 0 (strictly orthographic top-down) to 1 (full perspective in 3D): the
        /// map plane's (<see cref="MapPerspectiveBlend"/>) and a colony's ground's (<see cref="SurfacePerspectiveBlend"/>) together, one
        /// handing over to the other. 1 on a colony's ground close in; 0 looking at a point in space (<see cref="HasFocus"/>, whose
        /// stars and bodies have their own: <see cref="SphereOnScreen"/>).</summary>
        public double PerspectiveBlend => MapPerspectiveBlend + SurfacePerspectiveBlend;

        /// <summary>How far the map plane (orbits, ships, the bodies' places: <see cref="ViewCoordinateV2_m(Orbital.Vector2)"/>) is drawn in
        /// perspective about the camera's point on it: 0 while pinned to a colony (<see cref="PinnedOnSurface"/>), where its plane point is up
        /// to a body radius from the ground looked at, and the planet is drawn orthographically; 0 looking at a point in space.</summary>
        public double MapPerspectiveBlend => HasFocus ? 0 : ViewBlend * (1 - SurfaceShare);

        /// <summary>
        /// Colony surface perspective: how far what stands on a colony's ground (its patch and buildings, the traffic and armies on its
        /// planet: <see cref="SurfaceEyeFrom"/>) is drawn in true perspective from an eye over the ground in the middle of the window, 0..1.
        /// The map's tilt (<see cref="ViewBlend"/>) times <see cref="SurfaceShare"/> (a transition to or from a colony hands it over from the
        /// map plane's) times how close in the view is (<see cref="SurfaceCloseShare"/>): the planet under it is drawn orthographically, so
        /// from far out, where the whole of it shows, the ground is too.
        /// </summary>
        public double SurfacePerspectiveBlend => HasFocus || _eyeSite == null ? 0 : ViewBlend * SurfaceShare * SurfaceCloseShare(ViewHeight_m());

        /// <summary>Window heights, metres of ground, from which a colony's ground is drawn in full perspective, and up to which it is in some.</summary>
        public const double SurfacePerspectiveFullM = 4_000, SurfacePerspectiveNoneM = 40_000;

        /// <summary>How much of a colony's perspective shows with <paramref name="viewM"/> metres of ground from the top of the window to the
        /// bottom: all within <see cref="SurfacePerspectiveFullM"/>, none from <see cref="SurfacePerspectiveNoneM"/>, smoothly in the zoom between.</summary>
        public static double SurfaceCloseShare(double viewM)
        {
            if (!(viewM > 0))
                return 0;
            double t = Math.Clamp(Math.Log(SurfacePerspectiveNoneM / viewM) / Math.Log(SurfacePerspectiveNoneM / SurfacePerspectiveFullM), 0, 1);
            return t * t * (3 - 2 * t);
        }

        // The window's height in metres at the zoom now.
        double ViewHeight_m() => Distance.AuToMt(ViewPortSize.Y / ZoomLevel);

        // The colony site the surface eye stands over (SurfaceEyeFrom): the pinned one, or, in a transition, the one at either end. Kept when
        // the camera lets go, so it looks on from where it was (Unpin).
        Rendering.SurfaceSite? _eyeSite;

        /// <summary>
        /// Colony surface perspective: the eye in the view frame, metres, from the centre of the body at <paramref name="bodyCentreM"/>
        /// (drawn orthographically at its <see cref="SphereOnScreen"/> place). It looks along the view at the ground in the middle of the
        /// window (the plane of the colony's site, where the camera's point is seen on it, as <see cref="HoldSite"/> keeps it), from
        /// <see cref="EyeDistance_m()"/> (the <see cref="EyeFovDegrees"/> view of the window), farther by 1 / <see cref="SurfacePerspectiveBlend"/>
        /// part way. <see cref="SurfaceEye.None"/> (orthographic) when that blend is 0.
        /// </summary>
        public Rendering.SurfaceEye SurfaceEyeFrom(Orbital.Vector3 bodyCentreM)
        {
            double blend = SurfacePerspectiveBlend, eye = EyeDistance_m();
            if (!(blend > 0) || _eyeSite is not { } site || !(eye > 0) || !double.IsFinite(eye))
                return Rendering.SurfaceEye.None;
            var cam = Flat(CameraWorldPosition);
            var (x, y, z) = Rendering.MapFrames.WorldToView(cam.X - bodyCentreM.X, cam.Y - bodyCentreM.Y, 0, TiltRad, Azimuth, Roll);
            return new Rendering.SurfaceEye(new Orbital.Vector3(x, y, z + LookDepth(site)), eye / blend);
        }

        // How far toward the viewer from the camera's point the ground is seen there: the site's ground plane, where the line of sight
        // through the camera's point meets it (OnGround: from the point the site is seen at).
        double LookDepth(in Rendering.SurfaceSite site)
        {
            var cam = Flat(CameraWorldPosition);
            var g = OnGround(site, cam - Flat(Rendering.ColonyPin.CameraPoint(this, site)));
            var at = Flat(site.BodyCentreM) + site.Frame.OffsetM(g.X, g.Y, g.Z) - cam;
            return Rendering.MapFrames.WorldToView(at.X, at.Y, at.Z, TiltRad, Azimuth, Roll).z;
        }

        /// <summary>
        /// Colony surface perspective: the ground under the window point (<paramref name="vx"/>, <paramref name="vy"/>), by the exact inverse
        /// of the eye's projection (<see cref="Rendering.SurfaceEye.Ground"/> on the site's ground plane, the near plane's scale included),
        /// given as the map-plane point the orthographic map draws where that ground point is (as <see cref="Rendering.ColonyPin.CameraPoint"/>
        /// takes one), so a shift of the camera's point by the difference of two moves the ground from one to the other. What a zoom about
        /// the mouse and a drag go by on the ground; <see cref="WorldCoordinate_m"/> stays the inverse of the map plane's own projection.
        /// Null with no surface perspective.
        /// </summary>
        internal Orbital.Vector3? SurfaceWorldCoordinate(double vx, double vy)
        {
            if (_eyeSite is not { } site)
                return null;
            var eye = SurfaceEyeFrom(Flat(CameraWorldPosition));
            if (!eye.IsPerspective)
                return null;
            double ppm = ZoomLevel / UniversalConstants.Units.MetersPerAu;
            var c = ViewPortCenter;
            var (nx, ny, nz) = Rendering.MapFrames.WorldToView(site.Up.X, site.Up.Y, site.Up.Z, TiltRad, Azimuth, Roll);
            // Ground seen all but edge-on is taken as seen from a little higher, as OnGround takes it.
            var ground = eye.Ground((vx - c.X) / ppm, -(vy - c.Y) / ppm, new Orbital.Vector3(nx, ny, Math.Max(nz, 0.1)));
            var (dx, dy) = ScreenToPlane(ground.X, -ground.Y, PanScaleY);
            var cam = CameraWorldPosition;
            return new Orbital.Vector3(cam.X + dx, cam.Y + dy, 0);
        }

        /// <summary>Minimum |cos(tilt)| used when converting a pan drag to map-plane motion so edge-on (90°) never divides by zero.</summary>
        const double MinPanScaleY = 0.08715574274765817; // cos(85°)
        /// <summary>The same for a colony's site, exact as good as edge-on: a view that turns with the ground goes through it.</summary>
        internal const double ExactScaleY = 1e-6;

        // The one for the mouse now: at a colony it moves over the ground, seen well enough whatever the map's plane does.
        double PanScaleY => PinnedOnSurface ? ExactScaleY : MinPanScaleY;

        /// <summary>
        /// Perspective scale factor at <paramref name="worldM"/>: 1.0 on the focus plane and whenever untilted,
        /// shrinking as <c>eye / (eye - p * zView)</c> for distant points and clamped at the near plane so points
        /// behind the eye never invert.
        /// </summary>
        public double PerspectiveScale(Orbital.Vector2 worldM)
        {
            double t = TiltRad, p = MapPerspectiveBlend;
            if (t == 0 || p == 0)
                return 1.0;
            var cam = CameraWorldPosition;
            double dx = worldM.X - cam.X, dy = worldM.Y - cam.Y;
            double a = Azimuth;
            double ry = a == 0 ? dy : dx * SinAzimuth(a) + dy * CosAzimuth(a);
            double zView = -ry * SinTilt(t);
            double eye = EyeDistance_m();
            if (!(eye > 0) || !double.IsFinite(eye))
                return 1.0;
            double denom = Math.Max(eye - p * zView, eye * NearPlaneFraction);
            return eye / denom;
        }

        /// <inheritdoc cref="PerspectiveScale(Orbital.Vector2)"/>
        public double PerspectiveScale(Orbital.Vector3 worldM) => PerspectiveScale((Vector2)worldM);

        /// <summary>True when a point on the map plane lies at or behind the camera's near plane (only when tilted).</summary>
        public bool IsPointBehindCamera(Orbital.Vector2 worldM)
        {
            double t = TiltRad, p = MapPerspectiveBlend;
            if (t == 0 || p == 0)
                return false;
            var cam = CameraWorldPosition;
            double dx = worldM.X - cam.X, dy = worldM.Y - cam.Y;
            double a = Azimuth;
            double ry = a == 0 ? dy : dx * SinAzimuth(a) + dy * CosAzimuth(a);
            double zView = -ry * SinTilt(t);
            double eye = EyeDistance_m();
            if (!(eye > 0) || !double.IsFinite(eye))
                return false;
            return p * zView >= eye * (1 - NearPlaneFraction);
        }

        /// <inheritdoc cref="IsPointBehindCamera(Orbital.Vector2)"/>
        public bool IsPointBehindCamera(Orbital.Vector3 worldM) => IsPointBehindCamera((Vector2)worldM);

        /// <summary>
        /// Projects a world-space segment (<paramref name="aM"/> to <paramref name="bM"/>, metres on z = 0) to screen coordinates,
        /// clipping cleanly against the near plane when tilted. Returns false when the entire segment is behind the near plane.
        /// </summary>
        public bool TryProjectSegment_m(Orbital.Vector2 aM, Orbital.Vector2 bM, out Orbital.Vector2 screenA, out Orbital.Vector2 screenB)
            => TryProjectSegment_m(aM, bM, null, out screenA, out screenB, out _);

        /// <summary><see cref="TryProjectSegment_m(Orbital.Vector2, Orbital.Vector2, out Orbital.Vector2, out Orbital.Vector2)"/> for a line of
        /// segments: <paramref name="knownA"/> is <paramref name="aM"/> on screen when known, and <paramref name="wholeB"/> says whether
        /// <paramref name="screenB"/> is <paramref name="bM"/> itself, not cut at the near plane.</summary>
        internal bool TryProjectSegment_m(Orbital.Vector2 aM, Orbital.Vector2 bM, Orbital.Vector2? knownA, out Orbital.Vector2 screenA, out Orbital.Vector2 screenB, out bool wholeB)
        {
            wholeB = false;
            double t = TiltRad, p = MapPerspectiveBlend;
            if (t == 0 || p == 0)
            {
                screenA = ViewCoordinateV2_m(aM);
                screenB = ViewCoordinateV2_m(bM);
                return true;
            }
            var cam = CameraWorldPosition;
            var (sa, ca) = _azimuthTurn.Of(Azimuth);
            double sinT = SinTilt(t);
            double eye = EyeDistance_m();
            if (!(eye > 0) || !double.IsFinite(eye))
            {
                screenA = ViewCoordinateV2_m(aM);
                screenB = ViewCoordinateV2_m(bM);
                return true;
            }
            double near = eye * (1 - NearPlaneFraction);
            double zA = -((aM.X - cam.X) * sa + (aM.Y - cam.Y) * ca) * sinT;
            double zB = -((bM.X - cam.X) * sa + (bM.Y - cam.Y) * ca) * sinT;
            double dA = near - p * zA;
            double dB = near - p * zB;
            if (dA <= 0 && dB <= 0)
            {
                screenA = default;
                screenB = default;
                return false;
            }
            if (dA < 0)
            {
                double u = -dA / (dB - dA);
                aM = new Orbital.Vector2(aM.X + u * (bM.X - aM.X), aM.Y + u * (bM.Y - aM.Y));
            }
            else if (dB < 0)
            {
                double u = dA / (dA - dB);
                bM = new Orbital.Vector2(aM.X + u * (bM.X - aM.X), aM.Y + u * (bM.Y - aM.Y));
            }
            screenA = knownA is { } known && dA >= 0 ? known : ViewCoordinateV2_m(aM);
            screenB = ViewCoordinateV2_m(bM);
            wholeB = dB >= 0;
            return true;
        }

        /// <summary>The inverse of <see cref="PlaneToScreen"/>: a screen offset back to a map-plane offset, guarded near 90° tilt: the plane
        /// is taken as shortened to no less than <paramref name="leastScaleY"/> (for a drag of the mouse, 5° short of edge-on).</summary>
        public (double x, double y) ScreenToPlane(double sx, double sy, double leastScaleY = MinPanScaleY)
        {
            double a = Azimuth, ca = Math.Cos(a), sa = Math.Sin(a);
            double scaleY = TiltScaleY;
            if (Math.Abs(scaleY) < leastScaleY)
                scaleY = scaleY < 0 ? -leastScaleY : leastScaleY;
            var (rx, ry) = Unrolled(sx, -sy);
            ry /= scaleY;
            return (rx * ca + ry * sa, -rx * sa + ry * ca);
        }

        /// <summary>
        /// Construct a new Camera class within the Graphic Control Viewport.
        /// </summary>
        public Camera(SDL3Window viewPort)
        {
            _viewPort = viewPort;

            var mainWin = (PulsarMainWindow)viewPort;
            mainWin.MouseMoveOccured += (object? sender, SDL.Event e) => {
                _mouseX = e.Motion.X;
                _mouseY = e.Motion.Y;
                _hasMouse = true;
            };

        }

        /// <summary>
        /// A camera for an off-screen view of the given size, such as a map drawn into an image inside a window. It is
        /// not tied to the main window: no window events, and <see cref="MouseWorldCoordinate_m"/> is not tracked.
        /// </summary>
        internal Camera(Func<Vector2> viewPortSize)
        {
            _viewPort = null!;
            _viewPortSize = viewPortSize;
        }

        public bool IsInViewm(Orbital.Vector3 worldPos)
        {
            if (worldPos.X > 0 && worldPos.X < this.ViewPortSize.X && worldPos.Y > 0 && worldPos.Y < this.ViewPortSize.Y)
                return true;
            else
                return false;
        }

        /// <summary>
        /// Checks if a screen position is within the viewport bounds (with optional margin).
        /// </summary>
        /// <param name="screenX">X coordinate in screen/view space</param>
        /// <param name="screenY">Y coordinate in screen/view space</param>
        /// <param name="width">Width of the element (for right/bottom edge check)</param>
        /// <param name="height">Height of the element (for right/bottom edge check)</param>
        /// <param name="margin">Extra margin around viewport to include partially visible elements</param>
        /// <returns>True if the element is at least partially visible on screen</returns>
        public bool IsOnScreen(float screenX, float screenY, float width = 0, float height = 0, float margin = 50)
        {
            // Check if the element's bounding box intersects with the viewport
            // Element is visible if:
            // - Right edge (screenX + width) is past the left viewport edge (-margin)
            // - Left edge (screenX) is before the right viewport edge (ViewPortSize.X + margin)
            // - Bottom edge (screenY + height) is past the top viewport edge (-margin)
            // - Top edge (screenY) is before the bottom viewport edge (ViewPortSize.Y + margin)
            return screenX + width > -margin &&
                   screenX < ViewPortSize.X + margin &&
                   screenY + height > -margin &&
                   screenY < ViewPortSize.Y + margin;
        }

        /// <summary>Lets go of the pinned entity: the camera's point stays where it is on the map. On a colony's ground the view stays as
        /// it is too, orthographic, tilted and turned, until zoomed out to where the change to the map's own does not show
        /// (<see cref="AdvanceView"/>).</summary>
        public void Unpin()
        {
            var at = CameraWorldPosition;
            double share = SurfaceShare, held = PinnedOnSurface ? RenderZoom : _heldRenderZoom;
            // The eye stays where it stood over the ground, with the camera.
            var eyeSite = _eyeSite;
            EndTransition();
            _eyeSite = eyeSite;
            ClearFocus();
            _camWorldPos_m = at;
            IsPinnedToEntity = false;
            PinnedEntityGuid = -1;
            PinnedOnSurface = false;
            _projectionLeft = share;
            _heldRenderZoom = held;
        }

        // Drops a transition and all it left, for a new pin or none.
        void EndTransition()
        {
            _flight = null;
            _projectionLeft = 0;
            _siteOffset = null;
            _site = _eyeSite = null;
            _heldRenderZoom = 0;
            _holdPlace = _faceSite = false;
            _siteView = null;
            _turnsWithSite = false;
            (_returnT, _returnShare) = (TiltEaseSeconds, 1);
            _siteDrift = Orbital.Vector3.Zero;
        }

        /// <summary>Puts the mouse at (<paramref name="x"/>, <paramref name="y"/>) for a camera with no window: tests of a drag.</summary>
        internal void SetMouseForTest(float x, float y) => (_mouseX, _mouseY, _hasMouse) = (x, y, true);

        /// <summary>Marks the camera pinned (or not) without an entity to follow: tests of the pin-driven tilt.</summary>
        internal void SetPinnedForTest(bool pinned) => IsPinnedToEntity = pinned;

        /// <summary>Pins to <paramref name="position"/> as <see cref="PinToEntity"/> does to a snapshot's: tests without a galaxy.</summary>
        internal void PinToPositionForTest(int entityId, IPosition position) => Pin(entityId, position);

        void Pin(int entityId, IPosition position)
        {
            EndTransition();
            ClearFocus();
            // Off a colony, the map's own view again; a colony pinned next turns it to its site from there.
            if (_mapOrbit is { } map)
                (_azimuth, _userTilt) = map;
            _mapOrbit = null;
            LevelMap();
            _entityPosDB = position;
            _camWorldPos_m = new Orbital.Vector3(); //zero on it.
            IsPinnedToEntity = true;
            PinnedEntityGuid = entityId;
        }

        /// <summary>Pin to an entity by id, tracking its position through the replicated galaxy.</summary>
        public void PinToEntity(int entityId, string systemId, GlobalUIState state)
        {
            Pin(entityId, new SnapshotPosition(state, systemId, entityId));
            FaceSite();
        }

        /// <summary>Centres on an absolute world position (metres). Lets UI sourced from the API galaxy
        /// model centre the camera without an engine entity reference.</summary>
        public void CenterOnPosition(double xMetres, double yMetres, double zMetres)
        {
            CancelTransition();
            ClearFocus();
            _camWorldPos_m = new Vector3(xMetres, yMetres, zMetres);
        }

        /// <summary>Counts the player's pans (<see cref="WorldOffset_m"/>, a drag of the map); the traffic follow lets go when it
        /// changes (<see cref="Rendering.TrafficFollowController"/>).</summary>
        internal int ManualPans { get; private set; }

        /// <summary>Puts the camera's point on <paramref name="worldM"/> (metres) keeping its pin: the point is held from the
        /// pinned entity as before. Not a pan (no <see cref="PanOccured"/>); the traffic follow moves the camera with it.</summary>
        internal void PlaceAt(Orbital.Vector3 worldM)
        {
            _camWorldPos_m = IsPinnedToEntity && _entityPosDB != null ? worldM - _entityPosDB.AbsolutePosition : worldM;
        }

        /// <summary>Sets <see cref="ZoomLevel"/>, clamped to <see cref="MinZoomLevel"/> and
        /// <see cref="MaxZoomLevel"/>, and notifies listeners so map labels refresh.
        /// This is instant, matching <see cref="ZoomIn"/> / <see cref="ZoomOut"/>, and ends a smooth transition.</summary>
        public void SetZoomLevel(float zoom)
        {
            if (float.IsNaN(zoom) || float.IsInfinity(zoom))
                return;
            CancelTransition();
            ZoomLevel = (float)Math.Clamp((double)zoom, MinZoomLevel, MaxZoomLevel);
            ZoomOccured?.Invoke(this, ZoomLevel);
        }

        public CameraState SaveState()
        {
            // Part way through a transition: where it was going.
            return new CameraState
            {
                Position = _flight != null ? Orbital.Vector3.Zero : _camWorldPos_m,
                ZoomLevel = _flight?.ToZoom ?? ZoomLevel,
                IsPinnedToEntity = IsPinnedToEntity,
                PinnedEntityGuid = PinnedEntityGuid
            };
        }

        public void RestoreState(CameraState state, string systemId, GlobalUIState uiState)
        {
            // Off what the other system had pinned first, with nothing left of its view.
            Unpin();
            EndTransition();
            _camWorldPos_m = state.Position;
            ZoomLevel = state.ZoomLevel;

            if (state.IsPinnedToEntity
                && uiState.GameClient?.Galaxy.GetSystem(systemId)?.GetEntity(state.PinnedEntityGuid) != null)
            {
                PinToEntity(state.PinnedEntityGuid, systemId, uiState);
            }
        }

        public Orbital.Vector2 ViewCoordinateV2_m(Orbital.Vector2 worldCoord_m)
        {
            var cam = CameraWorldPosition;
            var c = ViewPortCenter;
            double t = TiltRad, p = MapPerspectiveBlend;
            if (HasFocus)
            {
                // From the focus itself: seen edge-on (90°) the map's plane has no point under it to measure from.
                var (fx, fy, _) = FromFocus(new Orbital.Vector3(worldCoord_m.X, worldCoord_m.Y, 0));
                double perM = ZoomLevel / UniversalConstants.Units.MetersPerAu;
                return new Orbital.Vector2(c.X + fx * perM, c.Y - fy * perM);
            }
            if (t == 0 || p == 0)
            {
                var (sx, sy) = PlaneToScreen(Distance.MToAU(worldCoord_m.X - cam.X) * ZoomLevel, Distance.MToAU(worldCoord_m.Y - cam.Y) * ZoomLevel);
                return new Orbital.Vector2(sx + c.X, sy + c.Y);
            }

            double dx = worldCoord_m.X - cam.X, dy = worldCoord_m.Y - cam.Y;
            var (sa, ca) = _azimuthTurn.Of(Azimuth);
            var (sinT, cosT) = _tiltTurn.Of(t);
            double rx = dx * ca - dy * sa;
            double ry = dx * sa + dy * ca;
            double zView = -ry * sinT;
            double eye = EyeDistance_m();
            double scale = (eye > 0 && double.IsFinite(eye))
                ? eye / Math.Max(eye - p * zView, eye * NearPlaneFraction)
                : 1.0;
            double ppm = ZoomLevel / UniversalConstants.Units.MetersPerAu;
            var (px, py) = Rolled(rx * ppm * scale, ry * cosT * ppm * scale);
            return new Orbital.Vector2(c.X + px, c.Y - py);
        }

        public Orbital.Vector2 ViewCoordinateV2_m(Orbital.Vector3 worldCoord_m)
        {
            return ViewCoordinateV2_m((Vector2)worldCoord_m);
        }

        /// <summary>
        /// Convert a screen-space coordinate to an <see cref="int"/> without wrapping.
        /// A raw <c>(int)</c> of a value past ±2.1e9 is implementation-defined; this saturates
        /// so a body many AU off-screen at deep zoom stays off-screen instead of landing
        /// inside the window. Non-finite values become 0.
        /// </summary>
        public static int SaturateToInt(double value)
        {
            if (!double.IsFinite(value))
                return 0;
            if (value >= int.MaxValue)
                return int.MaxValue;
            if (value <= int.MinValue)
                return int.MinValue;
            return (int)value;
        }

        public Point ViewCoordinate_m(Orbital.Vector2 worldCoord_m)
        {
            Orbital.Vector2 coordinate = ViewCoordinateV2_m(worldCoord_m);
            return new Point { X = SaturateToInt(coordinate.X), Y = SaturateToInt(coordinate.Y) };
        }

        public Point ViewCoordinate_m(Orbital.Vector3 worldCoord_m)
        {
            return ViewCoordinate_m((Vector2)worldCoord_m);
        }

        public Point ViewCoordinate_AU(Orbital.Vector3 worldCoord_AU)
        {
            // Since this method uses AU anyway, might as well return it
            return ViewCoordinate_m(Distance.AuToMt(worldCoord_AU));
        }


        public Orbital.Vector2 ViewCoordinateV2_AU(Orbital.Vector2 worldCoord_AU)
        {
            // Since this method uses AU anyway, might as well return it
            return ViewCoordinateV2_m(Distance.AuToMt(worldCoord_AU));
        }

        public Orbital.Vector2 ViewCoordinateV2_AU(Orbital.Vector3 worldCoord_AU)
        {
            // Since this method  uses AU anyway, might as well return it
			return ViewCoordinateV2_m(Distance.AuToMt(worldCoord_AU));
		}

        public Orbital.Vector3 MouseWorldCoordinate_m()
        {
            return WorldCoordinate_m(_mouseX, _mouseY);
        }

        public Orbital.Vector3 MouseWorldCoordinate_AU()
        {
            return Distance.MToAU(MouseWorldCoordinate_m());
        }

        /// <summary>
        /// returns the worldCoordinate of a given View Coordinate: the point on the map's z = 0 plane under that pixel, with the
        /// camera tilt undone.
        /// </summary>
        /// <param name="viewCoordinate"></param>
        /// <returns></returns>
        public Orbital.Vector3 WorldCoordinate_m(double viewCoordinateX, double viewCoordinateY)
        {
            var c = ViewPortCenter;
            var cam = CameraWorldPosition;
            double t = TiltRad, p = MapPerspectiveBlend;
            if (t == 0 || p == 0)
            {
                var (dx, dy) = ScreenToPlane(viewCoordinateX - c.X, viewCoordinateY - c.Y, PanScaleY);
                return new Orbital.Vector3(Distance.AuToMt(dx / ZoomLevel) + cam.X, Distance.AuToMt(dy / ZoomLevel) + cam.Y, 0);
            }

            double ppm = ZoomLevel / UniversalConstants.Units.MetersPerAu;
            var (ux, uy) = Unrolled((viewCoordinateX - c.X) / ppm, -(viewCoordinateY - c.Y) / ppm);
            uy = -uy;
            double cosT = Math.Cos(t), sinT = Math.Sin(t);
            double a = Azimuth, ca = Math.Cos(a), sa = Math.Sin(a);
            double eye = EyeDistance_m();

            // Edge-on (tilt ≈ 90°) or invalid eye: project horizontally onto the focus line so picking/zooming stays finite.
            const double minCos = 1e-4;
            if (Math.Abs(cosT) < minCos || !(eye > 0) || !double.IsFinite(eye))
                return new Orbital.Vector3(ux * ca + cam.X, -ux * sa + cam.Y, 0);

            double denom = cosT * eye + p * uy * sinT;
            // Ray points away from z = 0 (above the horizon for tilt < 90°, below for tilt > 90°) or grazes it too closely.
            if (cosT * denom <= 1e-12 * eye * eye * Math.Abs(cosT))
                return new Orbital.Vector3(ux * ca + cam.X, -ux * sa + cam.Y, 0);

            double ry = -(uy * eye) / denom;
            double rx = ux * (cosT * eye) / denom;
            double wx = rx * ca + ry * sa;
            double wy = -rx * sa + ry * ca;
            return new Orbital.Vector3(wx + cam.X, wy + cam.Y, 0);
        }

        /// <summary>
        /// Returns the size of an object in view-Coordinates
        /// </summary>
        /// <param name="worldSize"></param>
        /// <returns></returns>
        public Orbital.Vector2 ViewSize(Orbital.Vector2 worldSize)
        {
            Orbital.Vector2 viewSize = new Orbital.Vector2(worldSize.X * ZoomLevel, worldSize.Y * ZoomLevel);
            return viewSize;
        }

        /// <summary>
        /// Returns the Distance in view-Coordinates
        /// </summary>
        /// <param name="dist_AU"></param>
        /// <returns></returns>
        public float ViewDistance(double dist_AU)
        {
            return (float)(dist_AU * ZoomLevel);
        }

        /// <summary>
        /// Returns the apparent size in pixels of a world distance <paramref name="dist_AU"/> located at <paramref name="worldM"/>,
        /// applying tilted perspective foreshortening (<see cref="PerspectiveScale(Orbital.Vector3)"/>).
        /// </summary>
        public float ViewDistanceAt(double dist_AU, Orbital.Vector3 worldM)
        {
            return (float)(dist_AU * ZoomLevel * PerspectiveScale(worldM));
        }

        /// <summary>
        /// Returns the Distance in World-Coordinates
        /// </summary>
        /// <param name="dist"> in Pixels</param>
        /// <returns></returns>
        public double WorldDistance_AU(float dist)
        {
            return dist / ZoomLevel;
        }

        /// <summary>
        /// Returns the Distance in World-Coordinates
        /// </summary>
        /// <param name="dist"> in Pixels</param>
        /// <returns></returns>
        public double WorldDistance_m(float dist)
        {
            return Distance.AuToMt(dist / ZoomLevel);
        }

        /// <summary>
        /// Returns the size of an object in world-Coordinates
        /// </summary>
        /// <param name="viewSize"></param>
        /// <returns></returns>
        public Orbital.Vector2 WorldSize(Orbital.Vector2 viewSize)
        {
            return new Orbital.Vector2(viewSize.X / ZoomLevel, viewSize.Y / ZoomLevel);
        }

        internal event EventHandler<float>? ZoomOccured;
        internal event EventHandler<Vector3>? PanOccured;

        /// <summary>
        /// Offset the position of the camare i.e. Pan in world units.
        /// <param name="xOffset">Pans the camera horizontaly relative to offset</param>
        /// <param name="yOffset">Pans the camera verticaly relative to offset</param>
        /// </summary>
        public void WorldOffset_m(double xOffset, double yOffset)
        {
            if (xOffset != 0 || yOffset != 0)
                CancelTransition();
            ManualPans++;
            // On a colony's ground in perspective the ground under the mouse goes with it: far ground moves more for a pixel than near.
            // The ground is a plane, so moving the eye over it by a shift moves the ground seen at any one pixel by that shift: the shift
            // from the ground under the drag's end to that under its start takes the one to the other exactly. A camera with no mouse
            // (off screen) drags about its middle.
            var (mx, my) = _hasMouse ? ((double)_mouseX, (double)_mouseY) : (ViewPortCenter.X, ViewPortCenter.Y);
            if (SurfaceWorldCoordinate(mx + xOffset, my + yOffset) is { } from && SurfaceWorldCoordinate(mx, my) is { } to)
            {
                Shift(from.X - to.X, from.Y - to.Y);
                PanOccured?.Invoke(this, _camWorldPos_m);
                return;
            }
            var (dx, dy) = ScreenToPlane(xOffset, yOffset, PanScaleY);
            Shift(dx * UniversalConstants.Units.MetersPerAu / ZoomLevel, dy * UniversalConstants.Units.MetersPerAu / ZoomLevel);
            PanOccured?.Invoke(this, _camWorldPos_m);
        }


        /// <summary>
        /// Zoom in and keep try to keep the given pixel under the mouse.
        /// </summary>
        /// <param name="zoomCoords">The coordinates of the panel to zoom in</param>
        public void ZoomIn(int mouseX, int mouseY)
        {
            CancelTransition();
            if (ZoomLevel < MaxZoomLevel)
            {
                ZoomKeepingPixel(ZoomLevel * zoomSpeed, mouseX, mouseY);
                ZoomOccured?.Invoke(this, ZoomLevel);
            }
        }

        /// <summary>Sets the zoom and pans so the map point under (x, y) stays under it, worked out from the point itself (the
        /// view is tilted and turned).</summary>
        void ZoomKeepingPixel(float zoom, double x, double y)
        {
            // On a colony's ground in perspective it is the ground under the pixel that stays (SurfaceWorldCoordinate, before and after:
            // the eye comes in along the view, and moving it over the ground by a shift moves the ground at the pixel by that shift).
            var before = SurfaceWorldCoordinate(x, y) ?? WorldCoordinate_m(x, y);
            ZoomLevel = zoom;
            var after = SurfaceWorldCoordinate(x, y) ?? WorldCoordinate_m(x, y);
            Shift(before.X - after.X, before.Y - after.Y);
            PanOccured?.Invoke(this, _camWorldPos_m);
        }

        // Moves the camera's point over the map's plane, and what it looks at (HasFocus) with it.
        void Shift(double dx, double dy)
        {
            _camWorldPos_m.X += dx;
            _camWorldPos_m.Y += dy;
            // Pinned to a colony it moves over the ground there (a place still to be worked out, the next frame takes from the camera's point).
            if (PinnedOnSurface && !_holdPlace && _site is { } site)
                _siteOffset = (_siteOffset ?? Orbital.Vector3.Zero) + OnGround(site, new Orbital.Vector3(dx, dy, 0));
            if (_focus_m is { } f)
                _focus_m = new Orbital.Vector3(f.X + dx, f.Y + dy, f.Z);
        }


        /// <summary>
        /// Zoom out and keep try to keep the given pixel under the mouse.
        /// </summary>
        /// <param name="zoomCoords">The coordinates of the panel to soom out from</param>
        public void ZoomOut(int mouseX, int mouseY)
        {
            CancelTransition();
            if (ZoomLevel > MinZoomLevel)
            {
                ZoomKeepingPixel(ZoomLevel / zoomSpeed, mouseX, mouseY);
                ZoomOccured?.Invoke(this, ZoomLevel);
            }
        }

        /// <summary>
        /// returns a matrix scaled to zoom. is not translated to camera position.
        /// </summary>
        /// <returns>The zoom matrix.</returns>
        public Matrix GetZoomMatrix()
        {
            // A world (AU) vector to a screen offset.
            var ((xx, xy), (yx, yy)) = (PlaneToScreen(ZoomLevel, 0), PlaneToScreen(0, ZoomLevel));
            return Matrix.FromLinear(xx, xy, yx, yy);
        }

        /// <summary>
        /// The zoom matrix for points already flipped in Y (screen-style, as some move icons keep theirs): at no turn, a plain
        /// scale of zoom by zoom times <see cref="TiltScaleY"/>.
        /// </summary>
        public Matrix GetZoomMatrixFlippedY()
        {
            var ((xx, xy), (yx, yy)) = (PlaneToScreen(ZoomLevel, 0), PlaneToScreen(0, -ZoomLevel));
            return Matrix.FromLinear(xx, xy, yx, yy);
        }

        public Matrix GetPanMatrix()
        {
            var origin = ViewCoordinateV2_m(new Orbital.Vector2(0, 0));
            return Matrix.IDTranslate(origin.X, origin.Y);
        }

        /// <summary>
        /// Thhis is used to see if the camera position or zoom has changed, is there a faster way to do it? probibly.
        /// </summary>
        /// <returns></returns>
        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + _camWorldPos_m.X.GetHashCode();
                hash = hash * 23 + _camWorldPos_m.Y.GetHashCode();
                //hash = hash * 23 + _camWorldPos_m.Z.GetHashCode();
                hash = hash * 23 + ZoomLevel.GetHashCode();
                hash = hash * 23 + AutoTilt.GetHashCode();
                hash = hash * 23 + TiltRad.GetHashCode();
                hash = hash * 23 + Azimuth.GetHashCode();
                hash = hash * 23 + Roll.GetHashCode();
                hash = hash * 23 + _focus_m.GetHashCode();
                hash = hash * 23 + SurfaceShare.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Cursor crosshair.
    /// Primarily made to debug a problem with getting the world coordinate of the mouse cursor.
    /// </summary>
    class CursorCrosshair : Icon
    {
        public CursorCrosshair(Orbital.Vector3 positionM) : base(positionM)
        {
            var colour = new SDL.Color() { R = 0, G = 255, B = 0, A = 255 };

            Orbital.Vector2 point0 = new Orbital.Vector2() { X = -5, Y = 0 };
            Orbital.Vector2 point1 = new Orbital.Vector2() { X = +5, Y = 0 };
            Shape shape0 = new Shape() { Points = new Orbital.Vector2[2] { point0, point1 }, Color = colour };

            Orbital.Vector2 point2 = new Orbital.Vector2() { X = 0, Y = -5 };
            Orbital.Vector2 point3 = new Orbital.Vector2() { X = 0, Y = +5 };
            Shape shape1 = new Shape() { Points = new Orbital.Vector2[2] { point2, point3 }, Color = colour };

            this.Shapes = new System.Collections.Generic.List<Shape>() { shape0, shape1 };
        }

        public override void OnFrameUpdate(Matrix matrix, Camera camera)
        {
            WorldPosition_m = camera.MouseWorldCoordinate_m();
            base.OnFrameUpdate(matrix, camera);
        }

    }
}
